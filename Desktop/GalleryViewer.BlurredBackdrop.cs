using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using Serilog;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private readonly Image _blurredBackdropImage = new()
    {
        Name = "GalleryBlurredBackdropImage",
        Stretch = Stretch.UniformToFill,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        IsHitTestVisible = false
    };

    private readonly Border _blurredBackdropScrim = new()
    {
        Name = "GalleryBlurredBackdropScrim",
        IsHitTestVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.ViewerBackdrop.Scrim")
    };

    private readonly Grid _blurredBackdropHost = new()
    {
        Name = "GalleryBlurredBackdrop",
        IsHitTestVisible = false,
        ClipToBounds = true,
        IsVisible = false
    };

    private ViewerBackdropSettings _viewerBackdropSettings = ViewerBackdropSettings.Default;
    private EffectsEnvironmentSnapshot _effectsEnvironment = EffectsEnvironmentSnapshot.Normal;
    private bool _effectsEnvironmentRead;
    private IPlatformSettings? _backdropPlatformSettings;
    private ViewerBlurredBackdropCache<Bitmap> _backdropCache = ViewerBlurredBackdropCache.Shared;
    private ViewerBlurredBackdropCache<Bitmap>? _blurredBackdropOwner;
    private Bitmap? _blurredBackdropBitmap;
    private string? _blurredBackdropKey;
    private string? _blurredBackdropMode;
    // The async backdrop worker owns its CancellationTokenSource; the viewer keeps only its cancel callback.
    private Action? _cancelBackdropLoad;
    private int _backdropGeneration;
    private Task _pendingBackdropWork = Task.CompletedTask;

    /// <summary>Optional video poster cache directory supplied by the owning shell.</summary>
    internal string? PosterCacheDirectory { get; set; }

    /// <summary>Test seam replacing verified video poster PNG loading without requiring native LibVLC.</summary>
    internal Func<GalleryEntry, CancellationToken, Task<byte[]?>>? LoadVideoBackdropPosterPngAsync { get; set; }

    /// <summary>Test seam isolating blurred backdrop caching per test.</summary>
    internal ViewerBlurredBackdropCache<Bitmap> BackdropCacheForTests
    {
        get => _backdropCache;
        set => _backdropCache = value ?? ViewerBlurredBackdropCache.Shared;
    }

    /// <summary>Test seam invoked only when a cache miss starts real blur/poster work.</summary>
    internal Action? BlurredBackdropWorkStartedForTests { get; set; }

    /// <summary>Latest evaluated backdrop decision (tests and diagnostics).</summary>
    internal ViewerBackdropDecision CurrentBlurredBackdropDecision { get; private set; } =
        ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.ModeSolid);

    /// <summary>Observed background task for the latest blurred backdrop generation (tests).</summary>
    internal Task PendingBlurredBackdropForTests => _pendingBackdropWork;

    private bool IsLightBackdropTheme => !ThemePreference.IsDark(ActualThemeVariant);

    private void InitializeBlurredBackdrop()
    {
        RenderOptions.SetBitmapInterpolationMode(_blurredBackdropImage, BitmapInterpolationMode.LowQuality);
        AutomationProperties.SetAccessibilityView(_blurredBackdropHost, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_blurredBackdropImage, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_blurredBackdropScrim, AccessibilityView.Raw);
        _blurredBackdropHost.Children.Add(_blurredBackdropImage);
        _blurredBackdropHost.Children.Add(_blurredBackdropScrim);
        // Sits above the opaque viewport matte (_viewport.Background / _themeBackdrop) and strictly
        // below _image, _spreadStage, _video, _statusPlate and _fileOnlyPlate: viewer and video remain opaque.
        _viewport.Children.Add(_blurredBackdropHost);
        ActualThemeVariantChanged += (_, _) => UpdateBlurredBackdropAppearance();
    }

    internal void ConfigureViewerBackdrop(ViewerBackdropSettings settings)
    {
        ViewerBackdropSettings normalized = settings.Normalize();
        if (normalized == _viewerBackdropSettings) return;
        _viewerBackdropSettings = normalized;
        if (!ViewerBackdropPolicy.IsConfiguredEnabled(normalized))
        {
            ClearBlurredBackdrop();
            CurrentBlurredBackdropDecision = ViewerBackdropPolicy.Evaluate(
                normalized, EffectsEnvironmentSnapshot.Normal, IsLightBackdropTheme, mediaEligible: false);
            return;
        }
        _effectsEnvironment = EffectsEnvironment.ReadCurrent();
        _effectsEnvironmentRead = true;
        RefreshBlurredBackdropForCurrentMedia();
    }

    private void AttachBlurredBackdropEnvironment()
    {
        DetachBlurredBackdropEnvironment();
        _backdropPlatformSettings = Application.Current?.PlatformSettings;
        if (_backdropPlatformSettings != null)
            _backdropPlatformSettings.ColorValuesChanged += OnBackdropPlatformColorValuesChanged;
        if (ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings))
            RefreshBlurredBackdropEnvironment();
    }

    private void DetachBlurredBackdropEnvironment()
    {
        if (_backdropPlatformSettings != null)
        {
            _backdropPlatformSettings.ColorValuesChanged -= OnBackdropPlatformColorValuesChanged;
            _backdropPlatformSettings = null;
        }
    }

    private void OnBackdropPlatformColorValuesChanged(object? sender, PlatformColorValues e)
    {
        if (_terminalRetirement || !ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings)) return;
        if (Dispatcher.UIThread.CheckAccess()) RefreshBlurredBackdropEnvironment();
        else Dispatcher.UIThread.Post(RefreshBlurredBackdropEnvironment);
    }

    /// <summary>
    /// Re-reads power/RDP/high-contrast signals when the blurred backdrop is configured on.
    /// Zero work when configured Solid (1.2.0 default) or Intensity 0 %.
    /// </summary>
    internal void RefreshBlurredBackdropEnvironment()
    {
        if (_terminalRetirement || !ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings)) return;
        EffectsEnvironmentSnapshot now = EffectsEnvironment.ReadCurrent();
        bool changed = !_effectsEnvironmentRead || now != _effectsEnvironment;
        _effectsEnvironment = now;
        _effectsEnvironmentRead = true;
        if (changed) RefreshBlurredBackdropForCurrentMedia();
    }

    private EffectsEnvironmentSnapshot CurrentEffectsEnvironment()
    {
        if (!_effectsEnvironmentRead)
        {
            _effectsEnvironment = EffectsEnvironment.ReadCurrent();
            _effectsEnvironmentRead = true;
        }
        return _effectsEnvironment;
    }

    private void ApplyBackdropPresentation(ViewerBackdropDecision decision)
    {
        _blurredBackdropImage.Stretch = decision.IsAmbient ? Stretch.Fill : Stretch.UniformToFill;
        _blurredBackdropHost.Opacity = decision.BackdropOpacity;
        _blurredBackdropScrim.Opacity = decision.ScrimOpacity;
        _blurredBackdropScrim.IsVisible = decision.ScrimOpacity > 0;
    }

    private void UpdateBlurredBackdropAppearance()
    {
        if (!ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings)) return;
        bool eligible = IsCurrentEntryBackdropEligible();
        ViewerBackdropDecision decision = ViewerBackdropPolicy.Evaluate(
            _viewerBackdropSettings, CurrentEffectsEnvironment(), IsLightBackdropTheme, eligible);
        CurrentBlurredBackdropDecision = decision;
        if (!decision.Active)
        {
            ClearBlurredBackdrop();
            return;
        }
        if (_blurredBackdropBitmap != null && string.Equals(_blurredBackdropMode, decision.Mode, StringComparison.Ordinal))
        {
            ApplyBackdropPresentation(decision);
            _blurredBackdropHost.IsVisible = true;
        }
    }

    private bool IsCurrentEntryBackdropEligible() =>
        !_terminalRetirement && !_mediaFailed && _entry is { } entry
        && (entry.Kind is SavedMediaKind.Image or SavedMediaKind.Unknown && _image.Source is Bitmap
            || entry.Kind == SavedMediaKind.Video);

    private void RefreshBlurredBackdropForCurrentMedia()
    {
        if (!ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings))
        {
            ClearBlurredBackdrop();
            CurrentBlurredBackdropDecision = ViewerBackdropPolicy.Evaluate(
                _viewerBackdropSettings, EffectsEnvironmentSnapshot.Normal, IsLightBackdropTheme, mediaEligible: false);
            return;
        }
        if (_entry?.Kind == SavedMediaKind.Video) UpdateBlurredBackdropForCurrentVideo();
        else UpdateBlurredBackdropForCurrentImage();
    }

    private void UpdateBlurredBackdropForCurrentImage()
    {
        if (!ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings))
        {
            if (_blurredBackdropHost.IsVisible || _blurredBackdropBitmap != null || _cancelBackdropLoad != null)
                ClearBlurredBackdrop();
            CurrentBlurredBackdropDecision = ViewerBackdropPolicy.Evaluate(
                _viewerBackdropSettings, EffectsEnvironmentSnapshot.Normal, IsLightBackdropTheme, mediaEligible: false);
            return;
        }
        bool eligible = !_terminalRetirement && !_mediaFailed && _entry is { Kind: SavedMediaKind.Image or SavedMediaKind.Unknown }
            && _image.Source is Bitmap;
        ViewerBackdropDecision decision = ViewerBackdropPolicy.Evaluate(
            _viewerBackdropSettings, CurrentEffectsEnvironment(), IsLightBackdropTheme, eligible);
        CurrentBlurredBackdropDecision = decision;
        if (!decision.Active || _entry is not { } entry || _image.Source is not Bitmap source)
        {
            ClearBlurredBackdrop();
            return;
        }

        string mode = decision.Mode;
        int rotation = _rotation;
        bool flipped = _flipped;
        string? key = ViewerBlurredBackdropCache.KeyFor(entry.Asset, rotation, flipped, mode);
        if (key != null
            && string.Equals(key, _blurredBackdropKey, StringComparison.Ordinal)
            && string.Equals(mode, _blurredBackdropMode, StringComparison.Ordinal)
            && _blurredBackdropBitmap != null)
        {
            ApplyBackdropPresentation(decision);
            _blurredBackdropHost.IsVisible = true;
            return;
        }

        CancelBlurredBackdropLoad();
        if (key != null && _backdropCache.TryAcquire(key) is { } cached)
        {
            AdoptBlurredBackdropBitmap(cached, key, mode, decision, _backdropCache);
            return;
        }

        if (_blurredBackdropMode != null && !string.Equals(_blurredBackdropMode, mode, StringComparison.Ordinal))
            ClearBlurredBackdrop();

        GalleryFramePixels? tiny;
        try
        {
            BlurredBackdropWorkStartedForTests?.Invoke();
            tiny = ViewerBlurredBackdropRenderer.CaptureDownscaledPixels(source);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not snapshot image pixels for viewer backdrop {AssetId}", entry.Asset.AssetId);
            ClearBlurredBackdrop();
            return;
        }
        if (tiny == null)
        {
            ClearBlurredBackdrop();
            return;
        }

        int requestId = _request;
        int generation = ++_backdropGeneration;
        ViewerBlurredBackdropCache<Bitmap> cache = _backdropCache;
        _pendingBackdropWork = OpenActions.StartObserved(
            () => GenerateImageBlurredBackdropAsync(entry, tiny, rotation, flipped, mode, key, requestId, generation, cache),
            "gallery.viewer-backdrop.image");
    }

    private void UpdateBlurredBackdropForCurrentVideo()
    {
        if (!ViewerBackdropPolicy.IsConfiguredEnabled(_viewerBackdropSettings))
        {
            if (_blurredBackdropHost.IsVisible || _blurredBackdropBitmap != null || _cancelBackdropLoad != null)
                ClearBlurredBackdrop();
            CurrentBlurredBackdropDecision = ViewerBackdropPolicy.Evaluate(
                _viewerBackdropSettings, EffectsEnvironmentSnapshot.Normal, IsLightBackdropTheme, mediaEligible: false);
            return;
        }
        bool eligible = !_terminalRetirement && !_mediaFailed && _entry is { Kind: SavedMediaKind.Video };
        ViewerBackdropDecision decision = ViewerBackdropPolicy.Evaluate(
            _viewerBackdropSettings, CurrentEffectsEnvironment(), IsLightBackdropTheme, eligible);
        CurrentBlurredBackdropDecision = decision;
        if (!decision.Active || _entry is not { } entry)
        {
            ClearBlurredBackdrop();
            return;
        }

        string mode = decision.Mode;
        int rotation = _rotation;
        bool flipped = _flipped;
        string? key = ViewerBlurredBackdropCache.KeyFor(entry.Asset, rotation, flipped, mode);
        if (key != null
            && string.Equals(key, _blurredBackdropKey, StringComparison.Ordinal)
            && string.Equals(mode, _blurredBackdropMode, StringComparison.Ordinal)
            && _blurredBackdropBitmap != null)
        {
            ApplyBackdropPresentation(decision);
            _blurredBackdropHost.IsVisible = true;
            return;
        }

        CancelBlurredBackdropLoad();
        if (key != null && _backdropCache.TryAcquire(key) is { } cached)
        {
            AdoptBlurredBackdropBitmap(cached, key, mode, decision, _backdropCache);
            return;
        }

        if (_blurredBackdropMode != null && !string.Equals(_blurredBackdropMode, mode, StringComparison.Ordinal))
            ClearBlurredBackdrop();

        BlurredBackdropWorkStartedForTests?.Invoke();
        int requestId = _request;
        int generation = ++_backdropGeneration;
        ViewerBlurredBackdropCache<Bitmap> cache = _backdropCache;
        string? posterDirectory = PosterCacheDirectory ?? _filmstrip.PosterCacheDirectory;
        Func<GalleryEntry, CancellationToken, Task<byte[]?>>? customPosterLoader = LoadVideoBackdropPosterPngAsync;
        _pendingBackdropWork = OpenActions.StartObserved(
            () => GenerateVideoBlurredBackdropAsync(entry, posterDirectory, customPosterLoader, rotation, flipped, mode, key, requestId, generation, cache),
            "gallery.viewer-backdrop.video");
    }

    private static Bitmap? RenderBackdropPixels(string mode, GalleryFramePixels tinyPixels, int rotation, bool flipped) =>
        string.Equals(mode, Config.ViewerBackdropModeAmbient, StringComparison.Ordinal)
            ? ViewerAmbientGlowRenderer.RenderPixels(tinyPixels, rotation, flipped)
            : ViewerBlurredBackdropRenderer.BlurPixels(tinyPixels, rotation, flipped);

    private static Bitmap? RenderBackdropEncoded(string mode, byte[] encodedBytes, int rotation, bool flipped) =>
        string.Equals(mode, Config.ViewerBackdropModeAmbient, StringComparison.Ordinal)
            ? ViewerAmbientGlowRenderer.RenderEncodedImage(encodedBytes, rotation, flipped)
            : ViewerBlurredBackdropRenderer.BlurEncodedImage(encodedBytes, rotation, flipped);

    private async Task GenerateImageBlurredBackdropAsync(
        GalleryEntry entry,
        GalleryFramePixels tinyPixels,
        int rotation,
        bool flipped,
        string mode,
        string? key,
        int requestId,
        int generation,
        ViewerBlurredBackdropCache<Bitmap> cache)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation);
        Action cancel = linked.Cancel;
        _cancelBackdropLoad = cancel;
        bool IsStillCurrent() =>
            !_terminalRetirement && ReferenceEquals(_cancelBackdropLoad, cancel)
            && !linked.IsCancellationRequested && requestId == _request && generation == _backdropGeneration
            && ReferenceEquals(_entry, entry) && !_mediaFailed
            && AllowsMedia?.Invoke(entry) != false
            && string.Equals(Config.NormalizeViewerBackdropMode(_viewerBackdropSettings.Mode), mode, StringComparison.Ordinal)
            && ViewerBackdropPolicy.WantsBackdrop(_viewerBackdropSettings, CurrentEffectsEnvironment());

        try
        {
            Bitmap? rendered = await Task.Run(() => RenderBackdropPixels(mode, tinyPixels, rotation, flipped), linked.Token);
            if (rendered == null)
            {
                if (IsStillCurrent()) ClearBlurredBackdrop();
                return;
            }
            Bitmap? leased = null;
            try
            {
                if (!IsStillCurrent()) return;
                leased = key != null ? cache.Add(key, rendered) : rendered;
                rendered = null;
                if (!IsStillCurrent()) return;
                ViewerBackdropDecision liveDecision = ViewerBackdropPolicy.Evaluate(
                    _viewerBackdropSettings, CurrentEffectsEnvironment(), IsLightBackdropTheme, IsCurrentEntryBackdropEligible());
                if (!liveDecision.Active || !string.Equals(liveDecision.Mode, mode, StringComparison.Ordinal))
                    return;
                AdoptBlurredBackdropBitmap(leased, key, mode, liveDecision, cache);
                leased = null;
            }
            finally
            {
                rendered?.Dispose();
                if (leased != null) cache.Release(leased);
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not generate viewer backdrop ({Mode}) for image {AssetId}", mode, entry.Asset.AssetId);
        }
        finally
        {
            if (ReferenceEquals(_cancelBackdropLoad, cancel)) _cancelBackdropLoad = null;
        }
    }

    private async Task GenerateVideoBlurredBackdropAsync(
        GalleryEntry entry,
        string? posterDirectory,
        Func<GalleryEntry, CancellationToken, Task<byte[]?>>? customPosterLoader,
        int rotation,
        bool flipped,
        string mode,
        string? key,
        int requestId,
        int generation,
        ViewerBlurredBackdropCache<Bitmap> cache)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation);
        Action cancel = linked.Cancel;
        _cancelBackdropLoad = cancel;
        bool IsStillCurrent() =>
            !_terminalRetirement && ReferenceEquals(_cancelBackdropLoad, cancel)
            && !linked.IsCancellationRequested && requestId == _request && generation == _backdropGeneration
            && ReferenceEquals(_entry, entry) && !_mediaFailed
            && AllowsMedia?.Invoke(entry) != false
            && string.Equals(Config.NormalizeViewerBackdropMode(_viewerBackdropSettings.Mode), mode, StringComparison.Ordinal)
            && ViewerBackdropPolicy.WantsBackdrop(_viewerBackdropSettings, CurrentEffectsEnvironment());

        try
        {
            if (AllowsMedia?.Invoke(entry) == false) return;
            byte[]? posterPng = customPosterLoader != null
                ? await customPosterLoader(entry, linked.Token)
                : await VideoPosterCache.GetPngAsync(entry.Manifest, entry.Asset, posterDirectory, linked.Token, MediaTileThumbnails.Verified);
            if (posterPng == null || posterPng.Length == 0)
            {
                if (IsStillCurrent()) ClearBlurredBackdrop();
                return;
            }
            if (!IsStillCurrent()) return;
            Bitmap? rendered = await Task.Run(() => RenderBackdropEncoded(mode, posterPng, rotation, flipped), linked.Token);
            if (rendered == null)
            {
                if (IsStillCurrent()) ClearBlurredBackdrop();
                return;
            }
            Bitmap? leased = null;
            try
            {
                if (!IsStillCurrent()) return;
                leased = key != null ? cache.Add(key, rendered) : rendered;
                rendered = null;
                if (!IsStillCurrent()) return;
                ViewerBackdropDecision liveDecision = ViewerBackdropPolicy.Evaluate(
                    _viewerBackdropSettings, CurrentEffectsEnvironment(), IsLightBackdropTheme, IsCurrentEntryBackdropEligible());
                if (!liveDecision.Active || !string.Equals(liveDecision.Mode, mode, StringComparison.Ordinal))
                    return;
                AdoptBlurredBackdropBitmap(leased, key, mode, liveDecision, cache);
                leased = null;
            }
            finally
            {
                rendered?.Dispose();
                if (leased != null) cache.Release(leased);
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not generate viewer backdrop ({Mode}) for video {AssetId}", mode, entry.Asset.AssetId);
        }
        finally
        {
            if (ReferenceEquals(_cancelBackdropLoad, cancel)) _cancelBackdropLoad = null;
        }
    }

    private void AdoptBlurredBackdropBitmap(
        Bitmap bitmap,
        string? key,
        string mode,
        ViewerBackdropDecision decision,
        ViewerBlurredBackdropCache<Bitmap> owner)
    {
        Bitmap? previous = _blurredBackdropBitmap;
        ViewerBlurredBackdropCache<Bitmap>? previousOwner = _blurredBackdropOwner;
        _blurredBackdropBitmap = bitmap;
        _blurredBackdropOwner = owner;
        _blurredBackdropKey = key;
        _blurredBackdropMode = mode;
        _blurredBackdropImage.Source = bitmap;
        CurrentBlurredBackdropDecision = decision;
        ApplyBackdropPresentation(decision);
        _blurredBackdropHost.IsVisible = true;
        if (previous != null)
            (previousOwner ?? _backdropCache).Release(previous);
    }

    private void CancelBlurredBackdropLoad()
    {
        ++_backdropGeneration;
        Action? cancel = _cancelBackdropLoad;
        _cancelBackdropLoad = null;
        cancel?.Invoke();
    }

    private void ClearBlurredBackdrop()
    {
        if (_cancelBackdropLoad == null && _blurredBackdropBitmap == null && _blurredBackdropKey == null && _blurredBackdropMode == null && !_blurredBackdropHost.IsVisible)
            return;
        CancelBlurredBackdropLoad();
        _blurredBackdropHost.IsVisible = false;
        _blurredBackdropImage.Source = null;
        _blurredBackdropScrim.Opacity = 0;
        _blurredBackdropScrim.IsVisible = false;
        Bitmap? previous = _blurredBackdropBitmap;
        ViewerBlurredBackdropCache<Bitmap>? previousOwner = _blurredBackdropOwner;
        _blurredBackdropBitmap = null;
        _blurredBackdropOwner = null;
        _blurredBackdropKey = null;
        _blurredBackdropMode = null;
        if (previous != null) (previousOwner ?? _backdropCache).Release(previous);
    }

    private void DisposeBlurredBackdrop()
    {
        DetachBlurredBackdropEnvironment();
        ClearBlurredBackdrop();
    }
}
