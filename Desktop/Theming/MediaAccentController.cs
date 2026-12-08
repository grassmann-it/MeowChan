using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    private readonly record struct PowerProbeOutcome(long Epoch, MediaAccentPowerEnvironment Power, long Timestamp);

    private readonly MediaAccentCache _cache;
    private readonly Func<MediaAccentEffectsEnvironment>? _readEnvironment;
    private readonly Func<bool> _readHighContrast;
    private readonly Func<CancellationToken, Task<MediaAccentPowerEnvironment>> _readPowerAndRemoteAsync;
    private readonly Func<long> _timestamp;
    private readonly int _powerCacheTtlMs;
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
    private CancellationTokenSource? _powerProbeCts;
    private Task _pendingWork = Task.CompletedTask;
    private Task<PowerProbeOutcome?>? _inflightPowerProbe;
    private long _inflightPowerEpoch;
    private long _powerEpoch;
    private long _powerRefreshScheduledEpoch;
    private bool _hasCachedPower;
    private MediaAccentPowerEnvironment _cachedPower;
    private long _cachedPowerTimestamp;
    private long _cachedPowerEpoch;
    private int _powerProbeCount;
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
        bool enableTransitionTimer = true,
        Func<bool>? readHighContrast = null,
        Func<CancellationToken, Task<MediaAccentPowerEnvironment>>? readPowerAndRemoteAsync = null,
        int powerCacheTtlMs = MediaAccentEffectsPolicy.PowerProbeCacheTtlMsDefault)
    {
        _getBaseOverrides = getBaseOverrides ?? throw new ArgumentNullException(nameof(getBaseOverrides));
        _cache = cache ?? MediaAccentCache.Shared;
        _readEnvironment = readEnvironment;
        _readHighContrast = readHighContrast ?? MediaAccentEffectsPolicy.ReadHighContrast;
        _readPowerAndRemoteAsync = readPowerAndRemoteAsync ?? DefaultReadPowerAndRemoteAsync;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
        _powerCacheTtlMs = MediaAccentEffectsPolicy.ClampPowerProbeCacheTtlMs(powerCacheTtlMs);
        _isMotionReduced = isMotionReduced ?? (() => Motion.MotionPolicy.IsOff);
        _getBasePalette = getBasePalette ?? (theme => ThemeRuntime.BaseOf(ThemeRuntime.Variant(theme)));
        _getBaseApplied = getBaseApplied ?? (theme => ThemeRuntime.BaseApplied(ThemeRuntime.Variant(theme)));
        _getCurrentPalette = getCurrentPalette ?? (theme => ThemeRuntime.Current(ThemeRuntime.Variant(theme)));
        _readVideoPosterAsync = readVideoPosterAsync ?? ((entry, dir, token) =>
            VideoPosterCache.TryGetCachedPngAsync(entry.Manifest, entry.Asset, dir, token, MediaTileThumbnails.Verified));
        _applyFrame = applyFrame ?? ((theme, colors) => ThemeRuntime.UpdateDynamicAccentFrame(theme, colors));
        _commitFinal = commitFinal ?? (palette => ThemeRuntime.CommitDynamicAccentPalette(palette));
        _dispatchToUi = dispatchToUi ?? DefaultDispatchAsync;
        _animator = new MediaAccentTransition.Animator(_applyFrame, _commitFinal, _timestamp, enableTransitionTimer);
    }

    internal bool HasDynamicAccent => _dynamicAccentTheme.HasValue;
    internal bool IsTransitionRunning => _animator.IsRunning;
    internal Color? ActiveSeed => _activeSeed;
    internal Task PendingWork => _pendingWork;
    internal int PowerProbeCount => Volatile.Read(ref _powerProbeCount);
    internal void StepTransitionAt(long nowTimestamp) => _animator.StepAt(nowTimestamp);

    internal void Configure(string? mode, bool disableOnBatteryOrRdp, int transitionMs, int cacheEntries, ThemeVariant activeVariant)
    {
        if (_disposed) return;
        string nextMode = AccentColorMode.Normalize(mode);
        bool modeChanged = _mode != nextMode;
        bool ruleChanged = _disableOnBatteryOrRdp != disableOnBatteryOrRdp;
        _mode = nextMode;
        _disableOnBatteryOrRdp = disableOnBatteryOrRdp;
        _transitionMs = Math.Clamp(transitionMs, Config.MediaAccentTransitionMsMinimum, Config.MediaAccentTransitionMsMaximum);
        _activeVariant = activeVariant ?? ThemeVariant.Dark;
        _cache.Configure(cacheEntries);

        if (!AccentColorMode.IsFromMedia(_mode))
        {
            InvalidatePowerCache();
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }

        if (modeChanged || ruleChanged)
            InvalidatePowerCache();

        ReevaluateActiveAccent(immediate: true, refreshPower: modeChanged || ruleChanged);
    }

    internal void OnEnvironmentOrThemeChanged(ThemeVariant activeVariant, bool refreshPower = true)
    {
        if (_disposed) return;
        _activeVariant = activeVariant ?? ThemeVariant.Dark;
        if (!AccentColorMode.IsFromMedia(_mode)) return;
        ReevaluateActiveAccent(immediate: true, refreshPower: refreshPower);
    }

    internal void OnMediaImageShown(string? cacheKey, Bitmap bitmap)
    {
        if (_disposed || bitmap == null || !AccentColorMode.IsFromMedia(_mode)) return;
        if (!IsUiGateAllowed())
        {
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }

        bool hasFreshPower = false;
        if (NeedsOffUiPowerCheck)
        {
            hasFreshPower = TryGetFreshCachedPower(out MediaAccentPowerEnvironment freshPower);
            if (hasFreshPower && freshPower.BlocksEffects)
            {
                CancelPending();
                _activeSeed = null;
                RestoreBasePalette(immediate: true);
                return;
            }
        }

        if (!string.IsNullOrEmpty(cacheKey) && _cache.TryGet(cacheKey, out Color? cached))
        {
            if (!NeedsOffUiPowerCheck || hasFreshPower)
            {
                CancelPending();
                ApplyExtractedSeed(cached);
                return;
            }

            (int cachedGeneration, CancellationToken cachedToken) = BeginPending();
            Task<PowerProbeOutcome?> cachedProbe = EnsureInflightPowerProbe();
            TrackPendingWork(OpenActions.StartObserved(
                () => RunCachedAccentWithPowerProbeAsync(cachedGeneration, cached, cachedProbe, cachedToken),
                "theme.mediaAccent.cached"));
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
            if (!NeedsOffUiPowerCheck || hasFreshPower)
            {
                CancelPending();
                ApplyExtractedSeed(null);
                return;
            }

            (int emptyGeneration, CancellationToken emptyToken) = BeginPending();
            Task<PowerProbeOutcome?> emptyProbe = EnsureInflightPowerProbe();
            TrackPendingWork(OpenActions.StartObserved(
                () => RunCachedAccentWithPowerProbeAsync(emptyGeneration, null, emptyProbe, emptyToken),
                "theme.mediaAccent.cached"));
            return;
        }

        (int generation, CancellationToken token) = BeginPending();
        Task<PowerProbeOutcome?>? powerProbe = NeedsOffUiPowerCheck && !hasFreshPower ? EnsureInflightPowerProbe() : null;
        TrackPendingWork(OpenActions.StartObserved(
            () => RunImageQuantizationAsync(generation, cacheKey, sample, powerProbe, token),
            "theme.mediaAccent.image"));
    }

    internal void OnMediaVideoShown(GalleryEntry entry, string? posterCacheDirectory = null)
    {
        if (_disposed || entry == null || !AccentColorMode.IsFromMedia(_mode)) return;
        if (!IsUiGateAllowed())
        {
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }

        bool hasFreshPower = false;
        if (NeedsOffUiPowerCheck)
        {
            hasFreshPower = TryGetFreshCachedPower(out MediaAccentPowerEnvironment freshPower);
            if (hasFreshPower && freshPower.BlocksEffects)
            {
                CancelPending();
                _activeSeed = null;
                RestoreBasePalette(immediate: true);
                return;
            }
        }

        string? cacheKey = entry.Asset.Sha256;
        if (!string.IsNullOrEmpty(cacheKey) && _cache.TryGet(cacheKey, out Color? cached))
        {
            if (!NeedsOffUiPowerCheck || hasFreshPower)
            {
                CancelPending();
                ApplyExtractedSeed(cached);
                return;
            }

            (int cachedGeneration, CancellationToken cachedToken) = BeginPending();
            Task<PowerProbeOutcome?> cachedProbe = EnsureInflightPowerProbe();
            TrackPendingWork(OpenActions.StartObserved(
                () => RunCachedAccentWithPowerProbeAsync(cachedGeneration, cached, cachedProbe, cachedToken),
                "theme.mediaAccent.cached"));
            return;
        }

        (int generation, CancellationToken token) = BeginPending();
        Task<PowerProbeOutcome?>? powerProbe = NeedsOffUiPowerCheck && !hasFreshPower ? EnsureInflightPowerProbe() : null;
        TrackPendingWork(OpenActions.StartObserved(
            () => RunVideoPosterQuantizationAsync(generation, entry, cacheKey, posterCacheDirectory, powerProbe, token),
            "theme.mediaAccent.video"));
    }

    internal void OnMediaCleared(bool immediate = false)
    {
        if (_disposed) return;
        CancelPending();
        _activeSeed = null;
        RestoreBasePalette(immediate: immediate);
    }

    private async Task RunCachedAccentWithPowerProbeAsync(
        int generation, Color? cached, Task<PowerProbeOutcome?> powerProbe, CancellationToken token)
    {
        PowerProbeOutcome? outcome;
        try
        {
            outcome = await powerProbe.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        await _dispatchToUi(() => ApplyOnUiThread(generation, cached, outcome)).ConfigureAwait(false);
    }

    private async Task RunImageQuantizationAsync(
        int generation, string? cacheKey, MediaAccentPixelSample sample,
        Task<PowerProbeOutcome?>? powerProbe, CancellationToken token)
    {
        PowerProbeOutcome? outcome = null;
        Color? extracted;
        try
        {
            if (powerProbe != null)
            {
                outcome = await powerProbe.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (outcome is { } resolved && resolved.Power.BlocksEffects)
                {
                    await _dispatchToUi(() => ApplyPowerBlockedOnUiThread(generation, resolved)).ConfigureAwait(false);
                    return;
                }
            }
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

        await _dispatchToUi(() => ApplyOnUiThread(generation, extracted, outcome)).ConfigureAwait(false);
    }

    private async Task RunVideoPosterQuantizationAsync(
        int generation, GalleryEntry entry, string? cacheKey, string? posterCacheDirectory,
        Task<PowerProbeOutcome?>? powerProbe, CancellationToken token)
    {
        PowerProbeOutcome? outcome = null;
        Color? extracted = null;
        bool posterFound = false;
        try
        {
            if (powerProbe != null)
            {
                outcome = await powerProbe.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (outcome == null)
                {
                    await _dispatchToUi(() => RetryVideoAfterSupersededPowerProbeOnUiThread(
                        generation, entry, cacheKey, posterCacheDirectory)).ConfigureAwait(false);
                    return;
                }
                if (outcome.Value.Power.BlocksEffects)
                {
                    await _dispatchToUi(() => ApplyPowerBlockedOnUiThread(generation, outcome.Value)).ConfigureAwait(false);
                    return;
                }
            }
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

        await _dispatchToUi(() => ApplyOnUiThread(generation, extracted, outcome)).ConfigureAwait(false);
    }

    private static Task<MediaAccentPowerEnvironment> DefaultReadPowerAndRemoteAsync(CancellationToken token) =>
        Task.Run(MediaAccentEffectsPolicy.ReadPowerAndRemoteEnvironment, token);

    private static async Task DefaultDispatchAsync(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }
        await Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Background);
    }

    private void RetryVideoAfterSupersededPowerProbeOnUiThread(
        int generation, GalleryEntry entry, string? cacheKey, string? posterCacheDirectory)
    {
        if (_disposed || generation != _generation) return;
        if (!IsUiGateAllowed())
        {
            CancelPending();
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }
        bool hasFreshPower = false;
        if (NeedsOffUiPowerCheck)
        {
            hasFreshPower = TryGetFreshCachedPower(out MediaAccentPowerEnvironment freshPower);
            if (hasFreshPower && freshPower.BlocksEffects)
            {
                CancelPending();
                _activeSeed = null;
                RestoreBasePalette(immediate: true);
                return;
            }
        }
        (int nextGeneration, CancellationToken token) = BeginPending();
        Task<PowerProbeOutcome?>? nextProbe = NeedsOffUiPowerCheck && !hasFreshPower ? EnsureInflightPowerProbe() : null;
        TrackPendingWork(OpenActions.StartObserved(
            () => RunVideoPosterQuantizationAsync(nextGeneration, entry, cacheKey, posterCacheDirectory, nextProbe, token),
            "theme.mediaAccent.video"));
    }

    private void ApplyPowerBlockedOnUiThread(int generation, PowerProbeOutcome outcome)
    {
        if (_disposed) return;
        CommitPowerOutcomeOnUiThread(outcome);
        if (generation != _generation) return;
        ClearCompletedPendingCts(generation);
        if (!NeedsOffUiPowerCheck) return;
        if (outcome.Epoch != _powerEpoch)
        {
            StartPowerRefreshEvaluation(immediate: true);
            return;
        }
        _activeSeed = null;
        RestoreBasePalette(immediate: true);
    }

    private void ApplyOnUiThread(int generation, Color? extracted, PowerProbeOutcome? outcome)
    {
        if (_disposed) return;
        CommitPowerOutcomeOnUiThread(outcome);
        if (generation != _generation) return;
        ClearCompletedPendingCts(generation);
        if (!IsUiGateAllowed())
        {
            _activeSeed = null;
            RestoreBasePalette(immediate: true);
            return;
        }
        if (NeedsOffUiPowerCheck)
        {
            if (_hasCachedPower && _cachedPowerEpoch == _powerEpoch)
            {
                if (_cachedPower.BlocksEffects)
                {
                    _activeSeed = null;
                    RestoreBasePalette(immediate: true);
                    return;
                }
            }
            else
            {
                // Power state was invalidated while this extraction ran; retain the extracted seed
                // without applying until the current epoch's off-UI power probe resolves.
                _activeSeed = extracted;
                StartPowerRefreshEvaluation(immediate: false);
                return;
            }
        }
        ApplyExtractedSeed(extracted);
    }

    private void ReevaluateActiveAccent(bool immediate, bool refreshPower)
    {
        if (!IsUiGateAllowed())
        {
            CancelPending();
            RestoreBasePalette(immediate: immediate);
            return;
        }
        if (!NeedsOffUiPowerCheck)
        {
            if (_activeSeed is { } seed)
                ApplySeedToActiveTheme(seed, immediate);
            return;
        }

        if (!refreshPower && TryGetFreshCachedPower(out MediaAccentPowerEnvironment cachedPower))
        {
            if (cachedPower.BlocksEffects)
            {
                CancelPending();
                RestoreBasePalette(immediate: immediate);
                return;
            }
            if (_activeSeed is { } seed)
                ApplySeedToActiveTheme(seed, immediate);
            return;
        }

        if (refreshPower)
            InvalidatePowerCache();

        if (_dynamicAccentTheme is { } previousTheme
            && (!TryResolveTheme(out ThemeTokenTheme nextTheme) || previousTheme != nextTheme))
        {
            RestoreThemeBaseImmediately(previousTheme);
        }

        if (_activeSeed == null && !_dynamicAccentTheme.HasValue && _pendingCts == null)
            return;

        StartPowerRefreshEvaluation(immediate);
    }

    private void StartPowerRefreshEvaluation(bool immediate)
    {
        long epoch = _powerEpoch;
        if (_powerRefreshScheduledEpoch == epoch && _inflightPowerProbe is { IsCompleted: false } && _inflightPowerEpoch == epoch)
            return;
        _powerRefreshScheduledEpoch = epoch;
        Task<PowerProbeOutcome?> probeTask = EnsureInflightPowerProbe();
        TrackPendingWork(OpenActions.StartObserved(
            () => RunPowerRefreshEvaluationAsync(epoch, probeTask, immediate),
            "theme.mediaAccent.power"));
    }

    private async Task RunPowerRefreshEvaluationAsync(long epoch, Task<PowerProbeOutcome?> probeTask, bool immediate)
    {
        PowerProbeOutcome? outcome = await probeTask.ConfigureAwait(false);
        if (outcome == null) return;
        await _dispatchToUi(() => ApplyPowerRefreshOnUiThread(epoch, outcome.Value, immediate)).ConfigureAwait(false);
    }

    private void ApplyPowerRefreshOnUiThread(long epoch, PowerProbeOutcome outcome, bool immediate)
    {
        if (_disposed || epoch != _powerEpoch) return;
        if (_powerRefreshScheduledEpoch == epoch) _powerRefreshScheduledEpoch = 0;
        CommitPowerOutcomeOnUiThread(outcome);
        if (!IsUiGateAllowed())
        {
            CancelPending();
            RestoreBasePalette(immediate: true);
            return;
        }
        if (!_disableOnBatteryOrRdp)
        {
            if (_pendingCts == null && _activeSeed is { } unrestrictedSeed)
                ApplySeedToActiveTheme(unrestrictedSeed, immediate);
            return;
        }
        if (outcome.Power.BlocksEffects)
        {
            CancelPending();
            RestoreBasePalette(immediate: immediate);
            return;
        }
        if (_pendingCts == null && _activeSeed is { } seed)
            ApplySeedToActiveTheme(seed, immediate);
    }

    private bool NeedsOffUiPowerCheck => _readEnvironment == null && _disableOnBatteryOrRdp;

    private bool IsUiGateAllowed()
    {
        if (!AccentColorMode.IsFromMedia(_mode)) return false;
        if (_activeVariant == ThemePreference.SepiaVariant) return false;
        if (_readEnvironment != null)
            return MediaAccentEffectsPolicy.Evaluate(_mode, _disableOnBatteryOrRdp, isSepiaTheme: false, _readEnvironment()).Allowed;
        return !_readHighContrast();
    }

    private bool TryGetFreshCachedPower(out MediaAccentPowerEnvironment power)
    {
        if (!_hasCachedPower || _cachedPowerEpoch != _powerEpoch || _powerCacheTtlMs <= 0)
        {
            power = default;
            return false;
        }
        TimeSpan age = Stopwatch.GetElapsedTime(_cachedPowerTimestamp, _timestamp());
        if (age < TimeSpan.Zero || age >= TimeSpan.FromMilliseconds(_powerCacheTtlMs))
        {
            power = default;
            return false;
        }
        power = _cachedPower;
        return true;
    }

    private void InvalidatePowerCache()
    {
        _powerEpoch++;
        _powerRefreshScheduledEpoch = 0;
        _hasCachedPower = false;
        CancelPowerProbe();
    }

    private void CancelPowerProbe()
    {
        _inflightPowerProbe = null;
        _inflightPowerEpoch = 0;
        CancellationTokenSource? cts = _powerProbeCts;
        _powerProbeCts = null;
        if (cts == null) return;
        try { cts.Cancel(); }
        finally { cts.Dispose(); }
    }

    private Task<PowerProbeOutcome?> EnsureInflightPowerProbe()
    {
        if (_inflightPowerProbe is { } existing && _inflightPowerEpoch == _powerEpoch && !existing.IsCompleted)
            return existing;

        CancelPowerProbe();
        long epoch = _powerEpoch;
        CancellationTokenSource cts = new();
        _powerProbeCts = cts;
        Task<PowerProbeOutcome?> task = RunPowerProbeAsync(epoch, cts.Token);
        _inflightPowerProbe = task;
        _inflightPowerEpoch = epoch;
        return task;
    }

    private async Task<PowerProbeOutcome?> RunPowerProbeAsync(long epoch, CancellationToken token)
    {
        Interlocked.Increment(ref _powerProbeCount);
        try
        {
            MediaAccentPowerEnvironment power = await _readPowerAndRemoteAsync(token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return null;
            return new PowerProbeOutcome(epoch, power, _timestamp());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Background media accent power probe failed.");
            return token.IsCancellationRequested ? null : new PowerProbeOutcome(epoch, MediaAccentPowerEnvironment.Normal, _timestamp());
        }
    }

    private void CommitPowerOutcomeOnUiThread(PowerProbeOutcome? outcome)
    {
        if (_disposed || outcome is not { } result || result.Epoch != _powerEpoch) return;
        _cachedPower = result.Power;
        _cachedPowerTimestamp = result.Timestamp;
        _cachedPowerEpoch = result.Epoch;
        _hasCachedPower = true;
        if (_inflightPowerEpoch == result.Epoch && _inflightPowerProbe is { IsCompleted: true })
            CancelPowerProbe();
    }

    private void TrackPendingWork(Task task) =>
        _pendingWork = _pendingWork.IsCompleted ? task : Task.WhenAll(_pendingWork, task);

    private void ClearCompletedPendingCts(int generation)
    {
        if (generation != _generation) return;
        CancellationTokenSource? cts = _pendingCts;
        _pendingCts = null;
        cts?.Dispose();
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
        _powerEpoch++;
        _powerRefreshScheduledEpoch = 0;
        _hasCachedPower = false;
        CancelPowerProbe();
        CancelPending();
        _activeSeed = null;
        _animator.Dispose();
    }
}
