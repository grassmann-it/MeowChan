using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop.Theming;
using Serilog;

namespace MeowChan.Desktop.Effects;

/// <summary>Follows a dock's existing still image or video poster. No decode is started by the background.</summary>
[SuppressMessage("Design", "CA1001", Justification = "Hiding or detaching the stage cancels the request through the visibility callback. UpdateAsync disposes its own cancellation source in finally.")]
internal sealed class DockViewerBackdrop
{
    private readonly Panel _stage;
    private readonly Func<bool> _privacyActive;
    private readonly DispatcherTimer _environmentCheck = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private EffectsEnvironmentSnapshot _environment = EffectsEnvironmentSnapshot.Normal;
    private bool _visible;
    private IPlatformSettings? _platform;
    private ViewerBackdropSettings _settings = ViewerBackdropSettings.Default;
    private ViewerBackdropLayer? _layer;
    private Bitmap? _source, _displayed;
    private string? _target, _shownTarget, _shownMode, _cacheIdentity;
    private CancellationTokenSource? _pending;

    internal bool IsWatchingEnvironment => _environmentCheck.IsEnabled;

    internal DockViewerBackdrop(Panel stage, Func<bool> privacyActive)
    {
        _stage = stage;
        _privacyActive = privacyActive;
        _environmentCheck.Tick += (_, _) => ReadEnvironment();
        _ = new VideoPlaybackHost(stage, OnVisibilityChanged);
        stage.ActualThemeVariantChanged += (_, _) => Refresh();
        stage.SizeChanged += (_, e) => { if (e.WidthChanged) Refresh(); };
        ThemeRuntime.FollowApplied(stage, Refresh);
    }

    internal void Configure(ViewerBackdropSettings settings)
    {
        if (_settings == settings)
        {
            Refresh();
            return;
        }
        if (_settings.Mode != settings.Mode) Clear();
        _settings = settings;
        WatchEnvironment();
        Refresh();
    }

    private void OnVisibilityChanged(bool visible)
    {
        _visible = visible;
        WatchEnvironment();
        Refresh();
    }

    private void WatchEnvironment()
    {
        bool enabled = _visible && _target != null && ViewerBackdropPolicy.IsConfiguredEnabled(_settings);
        if (enabled)
        {
            _environment = EffectsEnvironment.ReadCurrent();
            _environmentCheck.Start();
        }
        else _environmentCheck.Stop();
        IPlatformSettings? platform = enabled ? Application.Current?.PlatformSettings : null;
        if (_platform == platform) return;
        if (_platform != null) _platform.ColorValuesChanged -= OnColorValuesChanged;
        _platform = platform;
        if (_platform != null) _platform.ColorValuesChanged += OnColorValuesChanged;
    }

    private void OnColorValuesChanged(object? sender, PlatformColorValues values)
    {
        if (Dispatcher.UIThread.CheckAccess()) ReadEnvironment();
        else Dispatcher.UIThread.Post(ReadEnvironment, DispatcherPriority.Send);
    }

    private void ReadEnvironment()
    {
        if (!_visible || !ViewerBackdropPolicy.IsConfiguredEnabled(_settings)) return;
        EffectsEnvironmentSnapshot environment = EffectsEnvironment.ReadCurrent();
        if (environment == _environment) return;
        _environment = environment;
        Refresh();
    }

    internal void Present(string? target, Bitmap? source, string? cacheIdentity = null)
    {
        if (_target == target && ReferenceEquals(_source, source) && _cacheIdentity == cacheIdentity)
        {
            if (_privacyActive()) Clear();
            return;
        }
        Cancel();
        bool hadTarget = _target != null;
        _target = target;
        if (hadTarget != (target != null)) WatchEnvironment();
        _source = source;
        _cacheIdentity = cacheIdentity;
        Refresh();
    }

    private ViewerBackdropDecision Decide()
    {
        if (_privacyActive() || !_visible || _target == null)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.MediaUnsupported);
        var decision = ViewerBackdropPolicy.Evaluate(_settings, _environment,
            !ThemePreference.IsDark(_stage.ActualThemeVariant), mediaEligible: true);
        return decision with { BackdropOpacity = SmallStageOpacity(decision.BackdropOpacity, _stage.Bounds.Width,
            Metric("Workspace.ViewerBackdrop.SmallStageMaxWidth", 480), Metric("Workspace.ViewerBackdrop.SmallStageFactor", 0.75)) };
    }

    internal static double SmallStageOpacity(double opacity, double width, double threshold, double factor) =>
        width < threshold ? opacity * factor : opacity;

    private double Metric(string name, double fallback) =>
        _stage.TryFindResource(name, _stage.ActualThemeVariant, out var value) && value is double number ? number : fallback;

    internal void Refresh()
    {
        ViewerBackdropDecision decision = Decide();
        if (!decision.Active)
        {
            Clear();
            return;
        }
        if (_shownMode != null && _shownMode != decision.Mode) Clear();
        _layer?.Apply(decision);
        if (_pending != null || _source == null && _displayed == null
            || _source != null && _displayed != null && _shownTarget == _target) return;
        CancellationTokenSource request = _pending = new();
        OpenActions.Start(() => UpdateAsync(request, decision.Mode), "dock.viewer-backdrop");
    }

    private async Task UpdateAsync(CancellationTokenSource request, string mode)
    {
        CancellationToken token = request.Token;
        Bitmap? bitmap = null;
        var cache = ViewerBlurredBackdropCache.Shared;
        try
        {
            double milliseconds = Metric("Workspace.Motion.NormalMs", 150);
            await Task.Delay(TimeSpan.FromMilliseconds(milliseconds), token);
            ReadEnvironment();
            if (token.IsCancellationRequested || !Decide().Active) return;
            if (_source is not { } source)
            {
                Clear();
                return;
            }
            string? key = _cacheIdentity == null ? null : ViewerBlurredBackdropCache.WithMode(_cacheIdentity, mode);
            bitmap = key == null ? null : cache.TryAcquire(key);
            if (bitmap == null && ViewerBlurredBackdropRenderer.CaptureDownscaledPixels(source) is { } pixels)
            {
                bitmap = await Task.Run(() => ViewerBackdropLayer.RenderPixels(mode, pixels), token);
                ReadEnvironment();
                if (bitmap != null && key != null && !token.IsCancellationRequested && Decide().Active)
                    bitmap = cache.Add(key, bitmap);
            }
            if (bitmap == null || token.IsCancellationRequested || !ReferenceEquals(_pending, request)) return;
            ViewerBackdropDecision decision = Decide();
            if (!decision.Active || decision.Mode != mode) return;
            if (_layer == null)
            {
                _layer = new ViewerBackdropLayer();
                _stage.Children.Insert(0, _layer);
            }
            _layer.Picture.Source = bitmap;
            _layer.Apply(decision);
            _layer.IsVisible = true;
            if (_displayed != null) cache.Release(_displayed);
            _displayed = bitmap;
            _shownTarget = _target;
            _shownMode = mode;
            bitmap = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not render the dock viewer backdrop");
        }
        finally
        {
            if (bitmap != null) cache.Release(bitmap);
            if (ReferenceEquals(_pending, request)) _pending = null;
            request.Dispose();
        }
    }

    private void Cancel()
    {
        _pending?.Cancel();
        _pending = null;
    }

    private void Clear()
    {
        Cancel();
        if (_layer != null)
        {
            _layer.IsVisible = false;
            _layer.Picture.Source = null;
        }
        if (_displayed != null) ViewerBlurredBackdropCache.Shared.Release(_displayed);
        _displayed = null;
        _shownTarget = _shownMode = null;
    }
}
