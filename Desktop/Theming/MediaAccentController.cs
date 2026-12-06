using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Gallery;
using Serilog;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Coordinates FX-06 (“Accent color: From medium”) for one window/viewer lifecycle:
/// quantizes 32×32 miniatures on a background thread (with bounded LRU caching), contrast-clamps against the
/// active theme palette, smoothly transitions brushes over the configured duration, respects High Contrast,
/// Battery/Power Saver/RDP, MotionPolicy and Sepia fallbacks, and incurs zero cost when disabled.
/// </summary>
internal sealed class MediaAccentController : IDisposable
{
    private readonly MediaAccentCache _cache;
    private readonly Func<MediaAccentEffectsEnvironment> _readEnvironment;
    private readonly Func<bool> _isMotionReduced;
    private readonly Func<ThemeTokenTheme, ThemePaletteBase?> _getBasePalette;
    private readonly Func<ThemeTokenTheme, ThemePalette?> _getBaseApplied;
    private readonly Func<ThemeTokenTheme, ThemePalette?> _getCurrentPalette;
    private readonly Func<ThemeTokenTheme, IReadOnlyDictionary<string, Color>> _getBaseOverrides;
    private readonly Func<GalleryEntry, string?, CancellationToken, Task<byte[]?>> _readVideoPosterAsync;
    private readonly Action<ThemeTokenTheme, IReadOnlyDictionary<string, Color>> _applyFrame;
    private readonly Action<ThemePalette> _commitFinal;
    private readonly Func<Action, Task> _dispatchToUi;
    private readonly MediaAccentTransition.Animator _animator;

    private CancellationTokenSource? _pendingCts;
    private Task _pendingWork = Task.CompletedTask;
    private int _generation;
    private string _mode = AccentColorMode.System;
    private bool _disableOnBatteryOrRdp = true;
    private int _transitionMs = Config.MediaAccentTransitionMsDefault;
    private ThemeVariant _activeVariant = ThemeVariant.Dark;
    private Color? _activeSeed;
    private ThemeTokenTheme? _dynamicAccentTheme;
    private bool _disposed;

    internal MediaAccentController(
        Func<ThemeTokenTheme, IReadOnlyDictionary<string, Color>> getBaseOverrides,
        MediaAccentCache? cache = null,
        Func<MediaAccentEffectsEnvironment>? readEnvironment = null,
        Func<bool>? isMotionReduced = null,
        Func<ThemeTokenTheme, ThemePaletteBase?>? getBasePalette = null,
        Func<ThemeTokenTheme, ThemePalette?>? getBaseApplied = null,
        Func<ThemeTokenTheme, ThemePalette?>? getCurrentPalette = null,
        Func<GalleryEntry, string?, CancellationToken, Task<byte[]?>>? readVideoPosterAsync = null,
        Action<ThemeTokenTheme, IReadOnlyDictionary<string, Color>>? applyFrame = null,
        Action<ThemePalette>? commitFinal = null,
        Func<long>? timestamp = null,
        Func<Action, Task>? dispatchToUi = null,
        bool enableTransitionTimer = true)
    {
        _getBaseOverrides = getBaseOverrides ?? throw new ArgumentNullException(nameof(getBaseOverrides));
        _cache = cache ?? MediaAccentCache.Shared;
        _readEnvironment = readEnvironment ?? MediaAccentEffectsPolicy.ReadEnvironment;
        _isMotionReduced = isMotionReduced ?? (() => Motion.MotionPolicy.IsOff);
        _getBasePalette = getBasePalette ?? (theme => ThemeRuntime.BaseOf(ThemeRuntime.Variant(theme)));
        _getBaseApplied = getBaseApplied ?? (theme => ThemeRuntime.BaseApplied(ThemeRuntime.Variant(theme)));
        _getCurrentPalette = getCurrentPalette ?? (theme => ThemeRuntime.Current(ThemeRuntime.Variant(theme)));
        _readVideoPosterAsync = readVideoPosterAsync ?? ((entry, dir, token) =>
            VideoPosterCache.TryGetCachedPngAsync(entry.Manifest, entry.Asset, dir, token, MediaTileThumbnails.Verified));
        _applyFrame = applyFrame ?? ((theme, colors) => ThemeRuntime.UpdateDynamicAccentFrame(theme, colors));
        _commitFinal = commitFinal ?? (palette => ThemeRuntime.CommitDynamicAccentPalette(palette));
        _dispatchToUi = dispatchToUi ?? DefaultDispatchAsync;
        _animator = new MediaAccentTransition.Animator(_applyFrame, _commitFinal, timestamp, enableTransitionTimer);
    }

    internal bool HasDynamicAccent => _dynamicAccentTheme.HasValue;
    internal bool IsTransitionRunning => _animator.IsRunning;
    internal Color? ActiveSeed => _activeSeed;
    internal Task PendingWork => _pendingWork;
    internal void StepTransitionAt(long nowTimestamp) => _animator.StepAt(nowTimestamp);

    internal void Configure(string? mode, bool disableOnBatteryOrRdp, int transitionMs, int cacheEntries, ThemeVariant activeVariant)
    {
        if (_disposed) return;
        _mode = AccentColorMode.Normalize(mode);
        _disableOnBatteryOrRdp = disableOnBatteryOrRdp;
        _transitionMs = Math.Clamp(transitionMs, Config.MediaAccentTransitionMsMinimum, Config.MediaAccentTransitionMsMaximum);
        _activeVariant = activeVariant ?? ThemeVariant.Dark;
        _cache.Configure(cacheEntries);

        if (!AccentColorMode.IsFromMedia(_mode))
        {
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }

        ReevaluateActiveAccent(immediate: true);
    }

    internal void OnEnvironmentOrThemeChanged(ThemeVariant activeVariant)
    {
        if (_disposed) return;
        _activeVariant = activeVariant ?? ThemeVariant.Dark;
        if (!AccentColorMode.IsFromMedia(_mode)) return;
        ReevaluateActiveAccent(immediate: true);
    }

    internal void OnMediaImageShown(string? cacheKey, Bitmap bitmap)
    {
        if (_disposed || bitmap == null || !AccentColorMode.IsFromMedia(_mode)) return;
        if (!IsAllowedNow())
        {
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }

        if (!string.IsNullOrEmpty(cacheKey) && _cache.TryGet(cacheKey, out Color? cached))
        {
            CancelPending();
            ApplyExtractedSeed(cached);
            return;
        }

        MediaAccentPixelSample? sample;
        try { sample = MediaAccentQuantizer.CaptureSample(bitmap); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Media accent pixel sample could not be captured.");
            return;
        }
        if (sample == null)
        {
            CancelPending();
            ApplyExtractedSeed(null);
            return;
        }

        (int generation, CancellationToken token) = BeginPending();
        _pendingWork = OpenActions.StartObserved(
            () => RunImageQuantizationAsync(generation, cacheKey, sample, token),
            "theme.mediaAccent.image");
    }

    internal void OnMediaVideoShown(GalleryEntry entry, string? posterCacheDirectory = null)
    {
        if (_disposed || entry == null || !AccentColorMode.IsFromMedia(_mode)) return;
        if (!IsAllowedNow())
        {
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }

        string? cacheKey = entry.Asset.Sha256;
        if (!string.IsNullOrEmpty(cacheKey) && _cache.TryGet(cacheKey, out Color? cached))
        {
            CancelPending();
            ApplyExtractedSeed(cached);
            return;
        }

        (int generation, CancellationToken token) = BeginPending();
        _pendingWork = OpenActions.StartObserved(
            () => RunVideoPosterQuantizationAsync(generation, entry, cacheKey, posterCacheDirectory, token),
            "theme.mediaAccent.video");
    }

    internal void OnMediaCleared(bool immediate = false)
    {
        if (_disposed) return;
        CancelPending();
        _activeSeed = null;
        RestoreBasePalette(immediate: immediate);
    }

    private async Task RunImageQuantizationAsync(int generation, string? cacheKey, MediaAccentPixelSample sample, CancellationToken token)
    {
        Color? extracted;
        try
        {
            extracted = await Task.Run(() => MediaAccentQuantizer.QuantizeSample(sample, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Background media accent quantization failed.");
            return;
        }

        if (!string.IsNullOrEmpty(cacheKey))
            _cache.Set(cacheKey, extracted);

        await _dispatchToUi(() => ApplyOnUiThread(generation, extracted)).ConfigureAwait(false);
    }

    private async Task RunVideoPosterQuantizationAsync(int generation, GalleryEntry entry, string? cacheKey, string? posterCacheDirectory, CancellationToken token)
    {
        Color? extracted = null;
        bool posterFound = false;
        try
        {
            byte[]? png = await _readVideoPosterAsync(entry, posterCacheDirectory, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (png is { Length: > 0 })
            {
                posterFound = true;
                extracted = await Task.Run(() => MediaAccentQuantizer.QuantizeEncoded(png, token), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Background video poster accent quantization failed.");
            return;
        }

        // Only cache when a poster actually existed; a video whose poster arrives later can still supply an accent.
        if (posterFound && !string.IsNullOrEmpty(cacheKey))
            _cache.Set(cacheKey, extracted);

        await _dispatchToUi(() => ApplyOnUiThread(generation, extracted)).ConfigureAwait(false);
    }

    private static async Task DefaultDispatchAsync(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }
        await Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Background);
    }

    private void ApplyOnUiThread(int generation, Color? extracted)
    {
        if (_disposed || generation != _generation) return;
        if (!IsAllowedNow())
        {
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }
        ApplyExtractedSeed(extracted);
    }

    private void ReevaluateActiveAccent(bool immediate)
    {
        if (!IsAllowedNow())
        {
            CancelPending();
            RestoreBasePalette(immediate: immediate);
            return;
        }
        if (_activeSeed is { } seed)
            ApplySeedToActiveTheme(seed, immediate);
    }

    private void ApplyExtractedSeed(Color? seed)
    {
        _activeSeed = seed;
        if (seed is not { } color)
        {
            RestoreBasePalette(immediate: false);
            return;
        }
        ApplySeedToActiveTheme(color, immediate: false);
    }

    private void ApplySeedToActiveTheme(Color seed, bool immediate)
    {
        if (!TryResolveTheme(out ThemeTokenTheme theme))
        {
            RestoreBasePalette(immediate: true);
            return;
        }
        if (_dynamicAccentTheme is { } previousTheme && previousTheme != theme)
            RestoreThemeBaseImmediately(previousTheme);

        ThemePaletteBase? basePalette = _getBasePalette(theme);
        ThemePalette? current = _getCurrentPalette(theme) ?? _getBaseApplied(theme);
        if (basePalette == null || current == null) return;

        IReadOnlyDictionary<string, Color> baseOverrides = _getBaseOverrides(theme);
        MediaAccentClampResult? clamped = MediaAccentContrastClamp.Clamp(basePalette, baseOverrides, seed);
        if (clamped == null)
        {
            RestoreBasePalette(immediate: immediate);
            return;
        }

        _dynamicAccentTheme = theme;
        _animator.TransitionTo(current, clamped.Palette, _transitionMs, reducedMotion: immediate || _isMotionReduced());
    }

    private void RestoreBasePalette(bool immediate)
    {
        if (_dynamicAccentTheme is not { } theme)
        {
            _animator.Stop();
            return;
        }
        _dynamicAccentTheme = null;
        ThemePalette? baseApplied = _getBaseApplied(theme);
        ThemePalette? current = _getCurrentPalette(theme);
        if (baseApplied == null)
        {
            _animator.Stop();
            return;
        }
        bool differentActiveTheme = !TryResolveTheme(out ThemeTokenTheme active) || active != theme;
        if (current == null || immediate || differentActiveTheme || _isMotionReduced() || _transitionMs <= 0)
        {
            _animator.Stop();
            _commitFinal(baseApplied);
            return;
        }
        _animator.TransitionTo(current, baseApplied, _transitionMs, reducedMotion: false);
    }

    private void RestoreThemeBaseImmediately(ThemeTokenTheme theme)
    {
        _animator.Stop();
        if (_getBaseApplied(theme) is { } baseApplied)
            _commitFinal(baseApplied);
        if (_dynamicAccentTheme == theme) _dynamicAccentTheme = null;
    }

    private bool IsAllowedNow()
    {
        bool isSepia = _activeVariant == ThemePreference.SepiaVariant;
        MediaAccentEffectsEnvironment env = _readEnvironment();
        return MediaAccentEffectsPolicy.Evaluate(_mode, _disableOnBatteryOrRdp, isSepia, env).Allowed;
    }

    private bool TryResolveTheme(out ThemeTokenTheme theme)
    {
        if (_activeVariant == ThemePreference.SepiaVariant || _activeVariant == ThemeVariant.Default)
        {
            theme = ThemeTokenTheme.Dark;
            return false;
        }
        try
        {
            theme = ThemeRuntime.Base(_activeVariant);
            return true;
        }
        catch (ArgumentException)
        {
            theme = ThemeTokenTheme.Dark;
            return false;
        }
    }

    private (int Generation, CancellationToken Token) BeginPending()
    {
        CancelPending();
        int generation = ++_generation;
        CancellationTokenSource cts = new();
        _pendingCts = cts;
        return (generation, cts.Token);
    }

    private void CancelPending()
    {
        ++_generation;
        CancellationTokenSource? cts = _pendingCts;
        _pendingCts = null;
        if (cts == null) return;
        try { cts.Cancel(); }
        finally { cts.Dispose(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPending();
        _activeSeed = null;
        _animator.Dispose();
    }
}
