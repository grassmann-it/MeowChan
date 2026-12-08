using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop;

internal readonly record struct WindowMaterialState(WindowTransparencyLevel Level, WindowMaterialUnavailable Unavailable = default,
    WindowMaterialPause Pause = default, bool Fallback = false, bool MicaAlt = false)
{
    internal static readonly WindowMaterialState Opaque = new(None);
}

internal readonly record struct WindowMaterialSurface(WindowMaterialZones Zone, Control Control)
{
    internal IDisposable? Paint(IBrush brush) => Control switch
    {
        Border border => border.SetValue(Border.BackgroundProperty, brush, BindingPriority.Animation),
        Panel panel => panel.SetValue(Panel.BackgroundProperty, brush, BindingPriority.Animation),
        TemplatedControl control => control.SetValue(TemplatedControl.BackgroundProperty, brush, BindingPriority.Animation),
        _ => throw new InvalidOperationException("The material surface must support a background brush."),
    };
}

/// <summary>Exposes the native backdrop through the selected chrome surfaces. The client layout supplies opaque content backgrounds.</summary>
internal sealed class WindowMaterialPresentation(Window window, Grid root, Action levelChanged, params WindowMaterialSurface[] surfaces) : IDisposable
{
    private WindowMaterialPreferences _settings;
    private WindowMaterialZones _visibleZones;
    private WindowMaterialZones _windowZones;
    private WindowMaterialZones _paintedZones;
    private bool _videoVisible;
    private WindowMaterialPause _activityPause;
    private WindowMaterialCapabilities _capabilities;
    private IReadOnlyList<WindowTransparencyLevel> _windowHints = WindowMaterialPolicy.Opaque;
    private DispatcherTimer? _timer;
    private bool _observing;
    private IPlatformSettings? _platformSettings;
    private SolidColorBrush? _tint;
    private SolidColorBrush? _opaqueTint;
    private DrawingBrush? _grain;
    private WriteableBitmap? _grainBitmap;
    private IBrush? _brush;
    private byte _alpha;
    private List<IDisposable>? _surfaceOverrides;
    private bool _settingHint;
    private bool _micaAltApplied;
    private bool _micaAltFailed;
    private bool _reapplyMicaAlt;
    private WindowTransparencyLevel _reportedWindowLevel = None;

    internal WindowMaterialState State { get; private set; } = WindowMaterialState.Opaque;
    internal WindowTransparencyLevel WindowLevel { get; private set; } = None;
    /// <summary>The painted tint and why it exceeds the slider (theme hint, legibility gate). Separate from <see cref="State"/> so level equality is unchanged.</summary>
    internal WindowMaterialTint Tint { get; private set; }
    internal Func<bool, WindowMaterialEnvironment> ReadEnvironment { private get; init; } = WindowMaterialSystem.ReadEnvironment;
    internal Func<WindowMaterialCapabilities> ReadCapabilities { private get; init; } = WindowMaterialSystem.Capabilities;
    internal IWindowMaterialBackdrop Backdrop { private get; init; } = DwmWindowMaterialBackdrop.Instance;

    internal void Update(WindowMaterialPreferences settings, WindowMaterialZones visibleZones = WindowMaterialPreferences.AllZones,
        bool videoVisible = false, WindowMaterialPause activityPause = WindowMaterialPause.None)
    {
        activityPause = settings.PauseDuringActivity ? activityPause : WindowMaterialPause.None;
        if (window.PlatformImpl == null || (settings == _settings && visibleZones == _visibleZones
            && videoVisible == _videoVisible && activityPause == _activityPause)) return;
        bool settingsChanged = settings != _settings;
        if (settings.WantsBackdrop && (!_settings.WantsBackdrop || settings.Mode != _settings.Mode))
            _capabilities = settings.Mode == WindowMaterialMode.Automatic
                ? new(WindowMaterialPolicy.Platform)
                : ReadCapabilities();
        if (settings.Mode != _settings.Mode) _micaAltFailed = false;
        _settings = settings;
        _visibleZones = visibleZones;
        _videoVisible = videoVisible;
        _activityPause = activityPause;
        if (settings.WantsBackdrop && videoVisible)
        {
            Stop();
            Publish(new(None, Pause: WindowMaterialPause.Video));
            return;
        }
        _windowZones = WindowMaterialZones.None;
        foreach (WindowMaterialSurface surface in surfaces)
            _windowZones |= surface.Zone & visibleZones & settings.Zones;
        WindowMaterialUnavailable unavailable = settings.WantsBackdrop ? _capabilities.Unavailable(settings.Mode) : default;
        if (!settings.WantsBackdrop || unavailable != WindowMaterialUnavailable.None || _windowZones == WindowMaterialZones.None)
        {
            Stop();
            Publish(new(None, unavailable));
            return;
        }

        if (!_observing)
        {
            _observing = true;
            window.PropertyChanged += OnWindowPropertyChanged;
            window.ResourcesChanged += OnResourcesChanged;
            window.Activated += OnNativeWindowChanged;
            window.Deactivated += OnNativeWindowChanged;
            window.ScalingChanged += OnNativeWindowChanged;
            Theming.ThemeRuntime.Applied += OnThemeApplied;
            _platformSettings = Application.Current?.PlatformSettings;
            if (_platformSettings != null) _platformSettings.ColorValuesChanged += OnColorValuesChanged;
            if (OperatingSystem.IsWindows()) WindowMaterialSystem.WindowsMonitor.Subscribe(RefreshVisibleEnvironment);
            else
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
                _timer.Tick += OnTimerTick;
                if (window.IsVisible) _timer.Start();
            }
            UpdateTint();
        }
        else if (settingsChanged) UpdateTint();
        RefreshEnvironment();
    }

    private void RefreshEnvironment()
    {
        if (!_observing || window.PlatformImpl == null) return;
        if (_alpha == byte.MaxValue || _windowZones == WindowMaterialZones.None)
        {
            RefreshSurfaces(WindowMaterialPolicy.Opaque);
            Publish(new(None));
            return;
        }
        WindowMaterialPause pause = window.WindowState == WindowState.FullScreen ? WindowMaterialPause.Fullscreen
            : ReadEnvironment(_settings.DisableOnBatteryOrRdp).Pause(_settings, fullscreen: false);
        if (pause != WindowMaterialPause.None)
        {
            RefreshSurfaces(WindowMaterialPolicy.Opaque);
            Publish(new(None, Pause: pause));
            return;
        }
        if (_activityPause != WindowMaterialPause.None)
        {
            RefreshSurfaces(WindowMaterialPolicy.Opaque, activityPaused: true);
            Publish(new(None, Pause: _activityPause));
            return;
        }

        var hints = WindowMaterialPolicy.Hints(_settings.Mode, _capabilities);
        bool micaAlt = _settings.Mode == WindowMaterialMode.MicaAlt;
        WindowTransparencyLevel active = RefreshSurfaces(hints, micaAlt);
        bool fallback = micaAlt ? !_micaAltApplied
            : active != WindowMaterialPolicy.PreferredLevel(_settings.Mode, _capabilities.Platform, hints);
        Publish(new(active, Fallback: fallback, MicaAlt: _micaAltApplied));
    }

    private WindowTransparencyLevel RefreshSurfaces(IReadOnlyList<WindowTransparencyLevel> hints, bool micaAlt = false,
        bool activityPaused = false)
    {
        // Mica Alt falls back to Avalonia Mica when the tabbed system backdrop cannot be applied. Popups always stay opaque.
        var fallbackHints = micaAlt ? WindowMaterialPolicy.Hints(WindowMaterialMode.Mica, _capabilities) : hints;
        bool useWindow = _windowZones != WindowMaterialZones.None && (!micaAlt || window.IsVisible);
        bool tryMicaAlt = useWindow && micaAlt && !_micaAltFailed;
        var windowHints = !useWindow ? WindowMaterialPolicy.Opaque : tryMicaAlt ? hints : fallbackHints;
        if (!tryMicaAlt) ClearMicaAlt();
        if (ReferenceEquals(windowHints, WindowMaterialPolicy.Opaque) && !activityPaused) RestoreOpaqueSurfaces();
        if (activityPaused && useWindow) PaintSurfaces(_windowZones, OpaqueTint(), exposeBackdrop: false);
        SetHints(windowHints);
        WindowLevel = WindowMaterialPolicy.EffectiveLevel(windowHints, window.ActualTransparencyLevel);

        if (tryMicaAlt && !TryApplyMicaAlt())
        {
            // Keep the fallback for this selection so later refreshes do not alternate the effects.
            _micaAltFailed = true;
            ClearMicaAlt();
            SetHints(fallbackHints);
            WindowLevel = WindowMaterialPolicy.EffectiveLevel(fallbackHints, window.ActualTransparencyLevel);
        }
        if (WindowLevel != None) PaintSurfaces(_windowZones, MaterialBrush(), exposeBackdrop: true);
        else if (!activityPaused || !useWindow) RestoreOpaqueSurfaces();
        return WindowLevel;
    }

    private bool TryApplyMicaAlt()
    {
        if (WindowLevel != Transparent) return false;
        if (_micaAltApplied && !_reapplyMicaAlt) return true;

        _reapplyMicaAlt = false;
        _micaAltApplied = Backdrop.TryApplyMicaAlt(window, Theming.ThemePreference.IsDark(window.ActualThemeVariant));
        if (!_micaAltApplied)
        {
            RestoreOpaqueSurfaces();
            Backdrop.ClearMicaAlt(window); // A later native call can fail after the frame was extended.
        }
        return _micaAltApplied;
    }

    private void ClearMicaAlt()
    {
        if (!_micaAltApplied) return;
        _micaAltApplied = false;
        RestoreOpaqueSurfaces();
        Backdrop.ClearMicaAlt(window);
    }

    private void SetHints(IReadOnlyList<WindowTransparencyLevel> hints)
    {
        if (ReferenceEquals(hints, _windowHints)) return;
        _windowHints = hints;
        if (window.PlatformImpl == null) return;
        _settingHint = true;
        try { window.TransparencyLevelHint = hints; }
        finally { _settingHint = false; }
    }

    private void Publish(WindowMaterialState state)
    {
        if (window.IsVisible && (state.Level != None || state.Pause != WindowMaterialPause.None)) _timer?.Start();
        else _timer?.Stop();
        // Report a WindowLevel change even when the published state is equal.
        if (State == state && _reportedWindowLevel == WindowLevel) return;
        _reportedWindowLevel = WindowLevel;
        State = state;
        levelChanged();
    }

    private void Stop()
    {
        if (!_observing) return;
        _observing = false;
        if (OperatingSystem.IsWindows()) WindowMaterialSystem.WindowsMonitor.Unsubscribe(RefreshVisibleEnvironment);
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _timer = null;
        }
        if (_platformSettings != null) _platformSettings.ColorValuesChanged -= OnColorValuesChanged;
        _platformSettings = null;
        window.PropertyChanged -= OnWindowPropertyChanged;
        window.ResourcesChanged -= OnResourcesChanged;
        window.Activated -= OnNativeWindowChanged;
        window.Deactivated -= OnNativeWindowChanged;
        window.ScalingChanged -= OnNativeWindowChanged;
        Theming.ThemeRuntime.Applied -= OnThemeApplied;
        RestoreOpaqueSurfaces();
        ClearMicaAlt();
        SetHints(WindowMaterialPolicy.Opaque);
        WindowLevel = None;
        Tint = default;
    }

    public void Dispose()
    {
        try { Stop(); }
        finally
        {
            _grain = null;
            _grainBitmap?.Dispose();
            _grainBitmap = null;
        }
    }

    private void OnTimerTick(object? sender, EventArgs e) => RefreshEnvironment();

    private void OnNativeWindowChanged(object? sender, EventArgs e)
    {
        if (_settings.Mode == WindowMaterialMode.MicaAlt) QueueMicaAltRefresh();
    }

    private void QueueMicaAltRefresh()
    {
        _reapplyMicaAlt = true;
        // Run after Avalonia has finished updating its transparency, frame or theme.
        Dispatcher.UIThread.Post(RefreshEnvironment, DispatcherPriority.Send);
    }

    private void RefreshVisibleEnvironment()
    {
        if (window.IsVisible) RefreshEnvironment();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TopLevel.ActualTransparencyLevelProperty && !_settingHint)
        {
            if (_settings.Mode == WindowMaterialMode.MicaAlt) QueueMicaAltRefresh();
            else Dispatcher.UIThread.Post(RefreshEnvironment, DispatcherPriority.Send);
        }
        else if (change.Property == Window.WindowStateProperty)
        {
            if (_settings.Mode == WindowMaterialMode.MicaAlt) QueueMicaAltRefresh();
            else RefreshEnvironment();
        }
        else if (change.Property == TopLevel.ActualThemeVariantProperty)
        {
            OnPaletteChanged();
            if (_settings.Mode == WindowMaterialMode.MicaAlt) QueueMicaAltRefresh();
        }
        else if (change.Property == Visual.IsVisibleProperty)
        {
            if (_settings.Mode == WindowMaterialMode.MicaAlt) QueueMicaAltRefresh();
            if (window.IsVisible)
            {
                _timer?.Start();
                RefreshEnvironment();
            }
            else _timer?.Stop();
        }
    }

    private void OnColorValuesChanged(object? sender, PlatformColorValues e)
    {
        if (Dispatcher.UIThread.CheckAccess()) OnSystemColorsChanged();
        else Dispatcher.UIThread.Post(OnSystemColorsChanged);
    }

    private void OnSystemColorsChanged()
    {
        if (_settings.Mode == WindowMaterialMode.MicaAlt) QueueMicaAltRefresh();
        else RefreshEnvironment();
    }

    private void OnResourcesChanged(object? sender, ResourcesChangedEventArgs e) => OnPaletteChanged();

    private void OnThemeApplied() => OnPaletteChanged();

    private void OnPaletteChanged()
    {
        bool wasOpaque = _alpha == byte.MaxValue;
        WindowMaterialTint before = Tint;
        UpdateTint();
        if (wasOpaque != (_alpha == byte.MaxValue)) RefreshEnvironment();
        else if (before != Tint) levelChanged(); // the status line names the tint reason
    }

    private void UpdateTint()
    {
        bool dark = Theming.ThemePreference.IsDark(window.ActualThemeVariant);
        Color background = ResolveColor("Workspace.Background", dark ? Colors.Black : Colors.White);
        Color text = ResolveColor("Workspace.Text", dark ? Colors.White : Colors.Black);
        Color muted = ResolveColor("Workspace.Muted", text);
        Color accent = ResolveColor("Workspace.Accent", text);
        Color panel = ResolveColor("Workspace.Panel", background);
        // The theme's surface.tintHint is a floor above the user's slider; the worst-case gate then decides the rest.
        double? hint = Theming.ThemeRuntime.CurrentTokens(dark ? Theming.ThemeTokenTheme.Dark : Theming.ThemeTokenTheme.Light)
            ?.Elevation.SurfaceTintHint;
        WindowMaterialPreferences requested = WindowMaterialPolicy.WithThemeHint(_settings, hint);
        byte backgroundAlpha = WindowMaterialPolicy.ContrastSafeAlpha(background, requested, text, muted, accent);
        byte panelAlpha = panel != background && HasOpaqueTextContrast(panel, text, muted, accent)
            ? WindowMaterialPolicy.ContrastSafeAlpha(panel, requested, text, muted, accent)
            : backgroundAlpha;
        _alpha = Math.Max(backgroundAlpha, panelAlpha);
        _tint ??= new SolidColorBrush();
        _tint.Color = Color.FromArgb(_alpha, background.R, background.G, background.B);
        if (_opaqueTint != null) _opaqueTint.Color = Color.FromRgb(background.R, background.G, background.B);
        WindowMaterialTint tint = WindowMaterialPolicy.DescribeTint(_settings, hint, _alpha);
        Tint = tint;
    }

    private static bool HasOpaqueTextContrast(Color surface, Color text, Color muted, Color accent)
    {
        double surfaceLum = Theming.ContrastRules.Luminance(surface.R, surface.G, surface.B);
        return Ratio(surfaceLum, text) >= Theming.ContrastRules.MaterialMinimum
            && Ratio(surfaceLum, muted) >= Theming.ContrastRules.MaterialMinimum
            && Ratio(surfaceLum, accent) >= Theming.ContrastRules.MaterialMinimum;

        static double Ratio(double bgLum, Color fg)
        {
            double fgLum = Theming.ContrastRules.Luminance(fg.R, fg.G, fg.B);
            return (Math.Max(bgLum, fgLum) + 0.05) / (Math.Min(bgLum, fgLum) + 0.05);
        }
    }

    private IBrush MaterialBrush() => _settings.Grain ? _grain ??= CreateGrain(_tint!) : _tint!;

    private IBrush OpaqueTint()
    {
        Color tint = _tint!.Color;
        return _opaqueTint ??= new SolidColorBrush(Color.FromRgb(tint.R, tint.G, tint.B));
    }

    private void PaintSurfaces(WindowMaterialZones zones, IBrush brush, bool exposeBackdrop)
    {
        if (_paintedZones == zones && ReferenceEquals(_brush, brush)) return;
        RestoreOpaqueSurfaces();
        _paintedZones = zones;
        _brush = brush;
        _surfaceOverrides = [];
        if (exposeBackdrop)
        {
            Keep(window.SetValue(Window.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation));
            Keep(root.SetValue(Panel.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation));
        }
        foreach (WindowMaterialSurface surface in surfaces)
            if ((zones & surface.Zone) != 0) Keep(surface.Paint(brush));

        void Keep(IDisposable? value) { if (value != null) _surfaceOverrides.Add(value); }
    }

    private void RestoreOpaqueSurfaces()
    {
        if (_surfaceOverrides == null) return;
        // Restore the chrome colours before covering them with the opaque window backing.
        for (int i = _surfaceOverrides.Count - 1; i >= 0; i--) _surfaceOverrides[i].Dispose();
        _surfaceOverrides = null;
        _paintedZones = WindowMaterialZones.None;
        _brush = null;
    }

    private Color ResolveColor(string key, Color fallback) =>
        window.TryFindResource(key, window.ActualThemeVariant, out object? value) && value is ISolidColorBrush brush
            ? brush.Color : fallback;

    private DrawingBrush CreateGrain(IBrush tint)
    {
        var rectangle = new RectangleGeometry(new Rect(0, 0, GrainTile.Size, GrainTile.Size));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing { Geometry = rectangle, Brush = tint });
        // ImageBrush belongs to the window's Avalonia dispatcher.
        _grainBitmap ??= GrainTile.Create();
        var grain = new ImageBrush(_grainBitmap)
        {
            Stretch = Stretch.None, Opacity = WindowMaterialPolicy.GrainOpacity,
        };
        drawing.Children.Add(new GeometryDrawing { Geometry = rectangle, Brush = grain });
        return new DrawingBrush
        {
            Drawing = drawing, TileMode = TileMode.Tile, Stretch = Stretch.None,
            DestinationRect = new RelativeRect(0, 0, GrainTile.Size, GrainTile.Size, RelativeUnit.Absolute),
        };
    }

    private static class GrainTile
    {
        internal const int Size = 128;

        internal static WriteableBitmap Create()
        {
            var bitmap = new WriteableBitmap(new PixelSize(Size, Size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            try
            {
                var pixels = new int[Size];
                var random = new Random(317);
                using var buffer = bitmap.Lock();
                for (int y = 0; y < Size; y++)
                {
                    for (int x = 0; x < Size; x++) pixels[x] = random.Next(2) == 0 ? unchecked((int)0xff000000) : -1;
                    Marshal.Copy(pixels, 0, buffer.Address + y * buffer.RowBytes, Size);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
    }
}
