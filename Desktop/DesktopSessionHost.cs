using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Admission;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Favorites;
using MeowChan.Persistence;
using Serilog;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Rules;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.PluginHost.Sources;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal enum DesktopSessionState { Starting, Ready, RecoveryFailed, Stopping, Stopped }

/// <summary>A passive desktop projection. WatchId identifies this watch lifetime, not just its URL.</summary>
public sealed record DesktopThreadEntry(long WatchId, ThreadSnapshot Snapshot, string HostName, string BoardName)
{
    internal long WorkGeneration { get; init; }
}
public sealed record DesktopBoardEntry(long WatchId, BoardSnapshot Snapshot, string HostName, string BoardName)
{
    internal long WorkGeneration { get; init; }
    internal int? WatchedThreads { get; init; }
    internal int? IntervalSeconds { get; init; }
}

internal enum EarlyDownloadPause { None, Requested, Confirmed, SessionOnly }

internal sealed record DesktopAdmissionResult(AdmissionStatus Status, long? WatchId = null);
internal sealed record DesktopSessionView(IReadOnlyList<DesktopThreadEntry> Threads,
    IReadOnlyList<DesktopBoardEntry> Boards, IReadOnlyList<string> Warnings,
    DesktopSessionState State, string? StartupError);

/// <summary>
/// Owns one desktop session and its profile. Observers receive invalidations on arbitrary threads;
/// the presentation layer dispatches a fresh GetView read and never receives live provider objects.
/// StopAsync drains the engine; DisposeAsync releases the profile after native UI cleanup.
/// </summary>
internal sealed partial class DesktopSessionHost : IAsyncDisposable
{
    private sealed record WatchIdentity(long Id, string HostName);

    private readonly object _lifecycle = new object();
    private readonly object _projection = new object();
    private readonly SemaphoreSlim _commands = new SemaphoreSlim(1, 1);
    private readonly ProfileLease _profileLease;
    private readonly Action? _databaseTrimCallback;
    private readonly Registry _registry;
    private readonly ThreadContentRuntime _content;
    private readonly ILogger _logger;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Engine shutdown awaits disposal of the download queue, and DisposeAsync joins that shutdown. Constructor failure disposes the local queue.")]
    private readonly DownloadQueue _downloadQueue;
    private readonly CancellationTokenSource _startupCancellation = new CancellationTokenSource();
    internal PluginSession? Plugins { get; }
    internal DesktopStartup? Startup { get; }
    internal UpdateSession Updates { get; }
    private readonly Dictionary<IThread, WatchIdentity> _threads = new Dictionary<IThread, WatchIdentity>(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IBoard, WatchIdentity> _boards = new Dictionary<IBoard, WatchIdentity>(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, IThread> _threadHandles = new Dictionary<long, IThread>();
    private readonly Dictionary<long, IBoard> _boardHandles = new Dictionary<long, IBoard>();
    private static long s_nextWatchId;
    private volatile DesktopSessionState _state = DesktopSessionState.Starting;
    private string? _startupError;
    private Task? _startTask;
    private Task? _stopTask;
    private Task? _disposeTask;
    private volatile bool _disposed;

    public Config Config { get; }
    // The journal coordinator of this profile's work store (P-072 dirty budget).
    private WorkStateAccess? _workStateAccess;
    internal int WorkStateDirtyBudget => _workStateAccess?.DirtyResourceBudget ?? 0;
    internal ProfileSqliteTuning SqliteTuning => _profileLease.SqliteTuning;

    private void ApplySqliteTuning(Config config, bool trimWhenChanged = false)
    {
        long before = _profileLease.SqliteTuning.Version;
        _profileLease.SqliteTuning.Configure(
            config.SqliteArchiveCacheMiB,
            config.SqliteWorkCacheMiB,
            config.SqliteMmapMiB,
            config.SqliteWalCheckpointMiB);
        if (trimWhenChanged && _profileLease.SqliteTuning.Version != before)
            _profileLease.TryTrimDatabaseMemory();
    }

    // P53-PERF-V3 operating limits; applied at startup and after each saved settings change.
    private void ApplyOperatingLimits(Config config)
    {
        ApplySqliteTuning(config, trimWhenChanged: true);
        if (_workStateAccess is { } access) access.DirtyResourceBudget = config.DirtyResourceBudget;
        // One profile per process: every session policy without its own value follows this profile's setting (P-075).
        MeowChan.Http.RequestPolicyState.DefaultRecoveryQuietPeriod = TimeSpan.FromSeconds(config.HostRecoverySeconds);
        MeowChan.Http.HttpDeadlineSettings.Current = config.GetHttpDeadlines();
        if (_backgroundWork.SetEnabled(config.BackgroundProfileEnabled)) ApplyBackgroundWork();
        ApplyPhotoHashSettings(config);
    }

    // P-096: the opt-in background profile, driven by the window's tray state.
    private readonly BackgroundWorkPolicy _backgroundWork = new();
    internal BackgroundWorkPolicy BackgroundWork => _backgroundWork;

    /// <summary>The main window went to the tray or was minimized; deferrable background work follows the profile.</summary>
    internal void SetWindowHiddenInTray(bool hidden)
    {
        // Tom 05.12.: work keeps running in the tray. Only the opt-in background profile (P-096) defers the
        // receipt renewal lane; otherwise it continues at its configured rate.
        _backgroundWork.SetWindowHidden(hidden);
        _downloadQueue.DeferCompletedMediaVerification = _backgroundWork.DeferBackgroundWork;
        // Apply even when the opt-in profile is off: the folder-source rescan uses the hidden state independently and
        // must run its pending catch-up on release.
        ApplyBackgroundWork();
    }

    private void ApplyBackgroundWork()
    {
        bool catchUpRescan;
        // Same lock as the hasher's creation, which reads the current state when it is built.
        lock (_folderSourceSync)
        {
            _downloadQueue.DeferCompletedMediaVerification = _backgroundWork.DeferBackgroundWork;
            if (_folderSourceHasher is { } hasher) hasher.BackgroundDeferred = _backgroundWork.DeferBackgroundWork;
            // A timer rescan that fell into a hidden window runs once on release instead of being lost.
            catchUpRescan = !_backgroundWork.DeferBackgroundWork && _folderSourceRescanPending;
            if (catchUpRescan) _folderSourceRescanPending = false;
        }
        OnPhotoBackgroundPolicyChanged();
        if (catchUpRescan) _ = Task.Run(RescanAllFolderSourcesOnTimerAsync);
    }
    internal long ReceivedMediaBytes => _registry.ReceivedMediaBytes;
    internal int ActiveDownloadCount => _downloadQueue.PublishedActiveDownloads;
    internal (int Active, long Finished) GetDownloadMemoryTrimProgress() => _downloadQueue.GetMemoryTrimProgress();
    internal ExportHistoryStore ExportHistory { get; }
    internal CollectionExportHistoryStore CollectionExportHistory { get; }
    internal IReadOnlyList<ThreadWorkSnapshot> GetThreadWorkSnapshots() => _registry.GetWorkSnapshots();
    internal VideoDecodingSession VideoDecoding { get; }
    public string ProfileDirectory => _profileLease.ProfileDirectory;

    internal void EnableProfileActivation(Func<CancellationToken, Task<bool>> activate,
        Func<UrlCommand[], CancellationToken, Task<UrlResult[]>> dispatch) => _profileLease.RunExclusive(() =>
    {
#pragma warning disable CA2000 // The lease's Closing event owns the listener and closes it before the OS lock is released.
        if (ProfileActivation.TryListen(ProfileDirectory, activate, () => Config.GetProfileUrlLimits(), dispatch) is { } listener)
            _profileLease.Closing += listener.Dispose;
#pragma warning restore CA2000
        return true;
    });

    public DesktopSessionState State => _state;
    public string? StartupError => Volatile.Read(ref _startupError);
    public event Action? StateChanged;

    private int _pluginsReady;
    internal bool PluginsReady => Volatile.Read(ref _pluginsReady) == 1
        && State is DesktopSessionState.Starting or DesktopSessionState.Ready;
    internal event Action? PluginsReadyChanged;

    partial void StartEarlyLocalReads();
    partial void OnPluginsRegistered();

    private void PublishPluginsReady()
    {
        lock (_lifecycle)
        {
            if (_state != DesktopSessionState.Starting) return;
            if (Interlocked.Exchange(ref _pluginsReady, 1) != 0) return;
        }
        Startup?.Mark("plugins-ready");
        foreach (Delegate observer in PluginsReadyChanged?.GetInvocationList() ?? Array.Empty<Delegate>())
            try { ((Action)observer)(); } catch (Exception error) { _logger.Debug(error, "Plugins ready observer failed."); }
    }

    public DesktopSessionHost() : this(global::MeowChan.Config.GetConfigDirectory(), admitProfileUpgrade: true,
        temporaryProfile: ProfileStartup.FolderSession != null, acceptBundledPlugins: ProfileStartup.AcceptBundledPlugins)
    { ReadKnownTrashProfiles = ReadLocalProfileRegistry; }

    internal string? PreUpgradeSnapshot { get; }
    internal bool OfferProfileReturnAtStartup { get; }
    internal bool LegacyProfileSourceChanged { get; }
    internal bool ProfileBackupDeferred { get; }
    internal int UpgradeMediaLinksSkipped { get; }
    private readonly bool _admitProfileUpgrade;

    internal readonly record struct StartupProfile(ProfileLease Lease, string? Snapshot, bool OfferReturn,
        bool LegacySourceChanged, bool BackupDeferred, int MediaLinksSkipped);

    // Injectable providers and storage keep lifecycle and admission tests independent of the network.
    internal DesktopSessionHost(string profileDirectory, IEnumerable<IImageBoard>? providers = null,
        Func<string, ProfileLease, ISessionStore>? sessionStoreFactory = null, ILogger? logger = null,
        Func<string, Config, UpdateSession>? updateSessionFactory = null, Func<System.Net.Http.HttpClient>? pluginTransportFactory = null,
        Func<string, ProfileLease, IWorkStateStore>? workStoreFactory = null, Stats.IoStatsHub? ioStats = null,
        string? readOnlyStartupSource = null, bool admitProfileUpgrade = false, bool temporaryProfile = false,
        Action<string, long>? upgradeProgress = null, CancellationToken upgradeCancellation = default,
        bool acceptBundledPlugins = false, TimeProvider? downloadClock = null, MediaStore? mediaStore = null,
        DesktopStartup? startup = null, Action? afterDownloadsWarmstartReadForTests = null)
    {
        using var preparation = startup?.Measure("host-prepare");
        Startup = startup;
        AfterDownloadsWarmstartReadForTests = afterDownloadsWarmstartReadForTests;
        _admitProfileUpgrade = admitProfileUpgrade;
        _logger = logger ?? Log.Logger;
        _ioStats = ioStats ?? Stats.IoStatsHub.Shared;
        DownloadQueue? queue = null;
        try
        {
            if (_admitProfileUpgrade)
            {
                using var opening = startup?.Measure("profile-open");
                StartupProfile opened = OpenProfileForStartup(profileDirectory, _logger, temporaryProfile,
                    upgradeProgress, upgradeCancellation);
                _profileLease = opened.Lease;
                LegacyProfileSourceChanged = opened.LegacySourceChanged;
                PreUpgradeSnapshot = opened.Snapshot;
                OfferProfileReturnAtStartup = opened.OfferReturn;
                ProfileBackupDeferred = opened.BackupDeferred;
                UpgradeMediaLinksSkipped = opened.MediaLinksSkipped;
            }
            else _profileLease = ProfileLease.Acquire(profileDirectory);
            _databaseTrimCallback = _profileLease.TryTrimDatabaseMemory;
            HiddenMemoryTrim.RegisterDatabaseTrim(_databaseTrimCallback);
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.host.ctor", "lease");
            _profileStartupAdmission = _profileLease.Admission.EnterStartupWriter(upgradeCancellation);
            startup?.ReportPhase("profile.startup.loadingSettings");
            Config = global::MeowChan.Config.LoadConfig(_profileLease.ProfileDirectory, _profileLease);
            // Fail closed: nothing may write into a profile whose settings were not read as they are. The startup
            // window explains the files and the way out (SettingsRecoveryRequiredException.LocalizedMessage).
            if (!Config.AllowsOrdinaryWrites) throw SettingsRecoveryRequiredException.For(Config, _profileLease.ProfileDirectory);
            Config.PersistNumericRepair(_profileLease, _profileStartupAdmission!);
            StartDownloadsWarmstartRead(_profileStartupAdmission!, _startupCancellation.Token);
            FavoriteExportPendingJournal.RecoverAtStartup(_profileLease.ProfileDirectory);
            ApplySqliteTuning(Config);
            VideoDecoding = new VideoDecodingSession(_profileLease.ProfileDirectory, Config.VideoHardwareDecoding);
            ApplyArchivePersistenceLimits();
            _boardAdmission = OpenBoardAdmissionStore();
            _confirmedConfig = Config.Clone();
            if (Config.BooruPreviewPrivacy) LocalMediaContent.SetPreviewPrivacy(true);
            Commands.ShortcutService.Publish(Config.ShortcutBindings);
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.host.ctor", "config-done");
            startup?.ReportPhase("profile.startup.preparingSession");
            ExportHistory = new ExportHistoryStore(_profileLease.ProfileDirectory, _profileLease);
            CollectionExportHistory = new CollectionExportHistoryStore(_profileLease.ProfileDirectory, _profileLease);
            _content = new ThreadContentRuntime(_profileLease.ProfileDirectory, _profileLease);
            queue = new DownloadQueue(Config.MaxParallelDownloads, Config.BandwidthLimiter, mediaStore, timeProvider: downloadClock, logger: _logger);
            queue.AdaptiveRecheck = Config.GetAdaptiveRecheckSettings();
            queue.CheckInactiveMediaOnlyOnChange = Config.CheckInactiveMediaOnlyOnChange;
            queue.DownloadArchivedThumbnailsOnMissingOriginals = Config.SaveArchiveThumbnailsWhenOriginalMissing;
            queue.UpdateHostBackoffSettings(Config.HostBackoffStartSeconds, Config.HostBackoffCapSeconds, Config.HostBackoffQuietMinutes);
            queue.CompletedMediaVerificationHours = Config.CompletedMediaVerificationHours;
            queue.CompletedMediaVerificationsPerMinute = Config.CompletedMediaVerificationsPerMinute;
            queue.CompletedMediaVerificationBacklog = Config.CompletedMediaVerificationBacklog;
            queue.CompletedMediaVerificationReadMiBPerMinute = Config.CompletedMediaVerificationReadMiBPerMinute;
            // Start-time setting. A supplied test clock keeps the immediate recheck, like the restore stagger below.
            queue.CompletedMediaVerificationStartDelay = downloadClock == null
                ? TimeSpan.FromSeconds(Config.CompletedMediaVerificationStartDelaySeconds) : TimeSpan.Zero;
            // Restore hands migrated completions without a confirmed target to the throttled background lane, which
            // starts once the session is ready.
            queue.DeferLegacyTargetChecks = true;
            queue.SessionVerifiedOriginalHours = Config.SessionVerifiedMediaHours;
            queue.UpdateConcurrencyLimits(Config.MaxParallelDownloads, Config.ParallelDownloadsSafetyLimit, Config.ParallelDownloadsPerSource);
            queue.SetDownloadRetryPolicy(Config.GetDownloadRetryPolicy());
            _downloadQueue = queue;
            queue.UpdateMinimumFreeSpaceBytes((long)Config.MinimumFreeSpaceGiB * 1024 * 1024 * 1024);
            Config.TargetGateLimitOptions targetGate = Config.GetTargetGateLimitOptions().Clamped();
            queue.UpdateTargetGateLimits(TimeSpan.FromSeconds(targetGate.RecheckSeconds), targetGate.MaximumTargets);
            ApplyPrivateTagLimits();
            ApplyStoreLimits();
            queue.PrivateTagLimits = _privateTagLimits;
            queue.SetPaused(Config.DownloadsPaused);
            if (providers == null)
            {
                Plugins = new PluginSession(_profileLease.ProfileDirectory, _profileLease, Config, queue, _logger,
                    pluginTransportFactory, GetOrCreateSourceMediaIntegrityPolicy, _commands, acceptBundledPlugins: acceptBundledPlugins);
                Plugins.ConfigureBooruAccounts(_profileLease);
                // Standalone hosts can overlap the read-only probe with construction. A desktop launch
                // with a progress dialog starts it behind the shell handoff, alongside catalog preparation.
                if (startup is null) Plugins.BeginProbe(_startupCancellation.Token);
            }
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.host.ctor", "plugin-session-done");
            IImageBoard[] sources = providers?.ToArray() ?? Array.Empty<IImageBoard>();
            ISessionStore store = sessionStoreFactory?.Invoke(_profileLease.ProfileDirectory, _profileLease)
                ?? new SessionStore(_profileLease.ProfileDirectory, _profileLease);
            IWorkStateStore workStore = workStoreFactory?.Invoke(_profileLease.ProfileDirectory, _profileLease)
                ?? new WorkStateStore(_profileLease.ProfileDirectory, _profileLease, _profileStartupAdmission);
            _booruWatcherVisits = workStore as WorkStateStore;
            _workStateAccess = WorkStateAccess.For(workStore);
            ApplyOperatingLimits(Config);
            if (readOnlyStartupSource != null)
                ValidateReadOnlyStartupSource(readOnlyStartupSource, store, workStore);
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.host.ctor", "stores-done");
            _registry = new Registry(sources, queue, Config.CanonicalDownloadPath,
                TimeSpan.FromSeconds(Config.RecheckTimer), Config.RecheckTimer, store, Config.SaveUrlsOnExit, _logger, _content, workStore)
            {
                ConfirmedDownloadRoot = Config.ConfirmedDownloadRoot,
                JournalStartupCacheMiB = Config.JournalStartupCacheMiB,
                // Restored watches start staggered on the real clock; a supplied test clock keeps the immediate start.
                RestoreStartWindow = downloadClock == null ? TimeSpan.FromSeconds(Config.RestoreStartWindowSeconds) : TimeSpan.Zero
            };
            _registry.SetCompletionScanSpacing(Config.CompletionScanVisibleMilliseconds, Config.CompletionScanTrayMilliseconds);
            _registry.PrepareProfileProducers(_profileLease);
            ApplyBooruCatalogLimit();
            _booruProducers = new MeowChan.Booru.BooruProducerLifecycle(_profileLease.Admission);
            _hostFinalWriteParticipant = new HostFinalWriteParticipant(this);
            _registry.RegisterProfileFinalWriteParticipant(_hostFinalWriteParticipant);
            _registry.ConfigureBoardAdmission(_boardAdmission);
            _registry.StateChanged += OnRegistryChanged;
            queue.MediaTagsCarriedOver += OnMediaTagsCarriedOver;
            UpdateSession? suppliedUpdates = updateSessionFactory?.Invoke(_profileLease.ProfileDirectory, Config);
            if (suppliedUpdates == null)
                Updates = new UpdateSession(_profileLease.ProfileDirectory, Config);
            else
                Updates = suppliedUpdates;
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.host.ctor", "updates-done");
            upgradeCancellation.ThrowIfCancellationRequested();
            StartIoStats();
            _booruHiddenRelease = PixelBufferRelease.Shared.RegisterHiddenRelease(ReleaseHiddenBooruCaches);
            StartPerformanceMinutes();
            StartPerformanceMonitor();
        }
        catch
        {
            try
            {
                TryCleanup("download wave memory coordinator", () => _downloadWaveMemory?.Dispose());
                TryCleanup("booru hidden release", () => _booruHiddenRelease?.Dispose());
                TryCleanup("performance monitor", StopPerformanceMonitor);
                TryCleanup("I/O statistics", StopIoStats);
                TryCleanup("download queue", () => queue?.DisposeAsync().AsTask().GetAwaiter().GetResult());
                TryCleanup("folder sources", () => StopFolderSourcesAsync().GetAwaiter().GetResult());
                TryCleanup("photo work gate", _photoWork.Dispose);
                // The probe may already be running describe workers and writing its cache.
                TryCleanup("startup cancellation", _startupCancellation.Cancel);
                TryCleanup("downloads warmstart read", () => _downloadsWarmstartRead.GetAwaiter().GetResult());
                TryCleanup("performance minutes", () => _performanceMinutesTask.GetAwaiter().GetResult());
                TryCleanup("plugin session", () => Plugins?.DisposeAsync().AsTask().GetAwaiter().GetResult());
                TryCleanup("update session", () => Updates?.DisposeAsync().AsTask().GetAwaiter().GetResult());
                TryCleanup("registry", () => _registry?.DisposeAsync().AsTask().GetAwaiter().GetResult());
                TryCleanup("content runtime", () => _content?.DisposeAsync().AsTask().GetAwaiter().GetResult());
                if (_profileLease != null)
                {
                    TryCleanup("profile startup admission", () => FinishProfileStartup(succeeded: false));
                    TryCleanup("profile shutdown", () =>
                    {
                        _profileLease.Admission.BeginShutdown();
                        _profileLease.Admission.CompleteShutdown();
                    });
                }
            }
            finally
            {
                if (_databaseTrimCallback != null) HiddenMemoryTrim.UnregisterDatabaseTrim(_databaseTrimCallback);
                _startupCancellation.Dispose();
                _commands.Dispose();
                _profileLease?.Dispose();
            }
            throw;
        }

        void TryCleanup(string resource, Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error) { _logger.Error(error, "Failed to release {Resource} after a failed session construction.", resource); }
        }
    }

    internal static StartupProfile OpenProfileForStartup(string profile, ILogger logger, bool temporary,
        Action<string, long>? progress, CancellationToken token)
    {
        string legacyDownloads = Path.Combine(Path.GetDirectoryName(global::MeowChan.Config.GetDefaultDownloadPath())!, "oChan");
        bool backupDeferred = false;
        int mediaLinksSkipped = 0;
        ProfileLease? lease = null;
        try
        {
            lease = ProfileUpgrade.Open(profile, legacyDownloads, out bool legacySourceChanged, temporary, progress: progress,
                backupFailed: error =>
                {
                    backupDeferred = true;
                    logger.Warning(error, "The scheduled profile backup failed and will be retried on the next startup.");
                }, mediaLinksSkipped: paths =>
                {
                    mediaLinksSkipped = paths.Length;
                    logger.Warning("Profile upgrade left {Count} linked media entries unchanged. Paths: {LinkedPaths}",
                        mediaLinksSkipped, paths);
                }, token: token);
            token.ThrowIfCancellationRequested();
            string? snapshot = ProfileUpgrade.SnapshotFor(lease.ProfileDirectory);
            bool offerReturn = snapshot is not null && ProfileManifest.Read(lease.ProfileDirectory)?.State == ProfileManifest.Preparing;
            StartupProfile opened = new(lease, snapshot, offerReturn, legacySourceChanged, backupDeferred, mediaLinksSkipped);
            lease = null;
            return opened;
        }
        finally { lease?.Dispose(); }
    }

    /// <summary>Runs restoration once. A recovery failure is retained in State/StartupError and keeps commands disabled.</summary>
    public Task StartAsync()
    {
        TaskCompletionSource completion;
        lock (_lifecycle)
        {
            if (_startTask != null) return _startTask;
            if (_state != DesktopSessionState.Starting)
                throw new InvalidOperationException("The desktop session is stopping or stopped.");
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _startTask = completion.Task;
        }
        _ = Task.Run(() => StartCoreAsync(completion));
        return completion.Task;
    }

    // Deterministic startup/stop race seams, all outside product monitors.
    // They observe existing ownership only, never grant authority or complete work.
    internal Func<Task>? BeforeStartupInitialSaveForTests { get; set; }
    internal Action<bool>? AfterStartupFinalWriteCleanupClaimForTests { get; set; }
    internal Action? AfterFinalWriteSealForTests { get; set; }

    /// <summary>
    /// UI decision for native transfers that stopped before their commit; true discards them. Without a
    /// decision (or on false) startup keeps failing with the recovery error, as before.
    /// </summary>
    internal Func<IReadOnlyList<MeowChan.Archive.InterruptedNativeMediaOperation>, CancellationToken, Task<bool>>? InterruptedTransferDecision { get; set; }

    // Still under the startup admission and before the recovery guard: no producer exists yet.
    private async Task ResolveInterruptedTransfersAsync(CancellationToken token)
    {
        if (InterruptedTransferDecision is not { } decide) return;
        IReadOnlyList<MeowChan.Archive.InterruptedNativeMediaOperation> interrupted =
            await _content.Catalog.ReadInterruptedNativeMediaOperationsAsync(token).ConfigureAwait(false);
        if (interrupted.Count == 0 || !await decide(interrupted, token).ConfigureAwait(false)) return;
        int discarded = await _content.Catalog.DiscardInterruptedNativeMediaOperationsAdmittedAsync(_profileStartupAdmission
            ?? throw new InvalidOperationException("No profile startup admission."), token).ConfigureAwait(false);
        _logger.Warning("Discarded {Count} interrupted native transfer operation(s) on user confirmation: {Operations}",
            discarded, string.Join(", ", interrupted.Select(item => (item.Merge ? "merge " : "import ") + item.OperationId.ToString("D"))));
    }

    private async Task StartCoreAsync(TaskCompletionSource completion)
    {
        using var restore = Startup?.Measure("session-restore");
        try
        {
            Config.EnsureOrdinaryWritesAllowed();
            if (Startup is { } startup) Plugins?.BeginProbe(_startupCancellation.Token, startup);
            StartEarlyLocalReads();
            BooruContentProfileStore booruContent = new(_profileLease);
            if (!booruContent.TryRedactSavedTabsAdmitted(_profileStartupAdmission
                ?? throw new InvalidOperationException("No profile startup admission."), _startupCancellation.Token))
                _logger.Warning("Saved Booru tabs are unavailable until their content restrictions can be applied.");
            using (Startup?.Measure("session-preview-cache"))
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.startup.preview", epoch: _epoch))
                await LoadStartupPreviewAsync(_startupCancellation.Token).ConfigureAwait(false);
            // Local catalog preparation needs no plugin: it runs first so the archive is readable while
            // the (much slower) plugin and registry phases continue. Order within it is unchanged.
            using (Startup?.Measure("archive-catalog"))
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.startup.content", epoch: _epoch))
                await _content.InitializeAdmittedAsync(_profileStartupAdmission
                    ?? throw new InvalidOperationException("No profile startup admission."), _startupCancellation.Token).ConfigureAwait(false);
            // Startup ownership is still held. An interrupted transfer must not be
            // bypassed by restarting the ordinary producer/queue epoch.
            using (_downloadQueue.MeasureVerificationReads())
            {
                await ResolveInterruptedTransfersAsync(_startupCancellation.Token).ConfigureAwait(false);
                await _content.Catalog.EnsureNativeMediaRecoveryClearAsync(_startupCancellation.Token).ConfigureAwait(false);
            }
            await PrepareStorageRelocationAsync(_profileStartupAdmission
                ?? throw new InvalidOperationException("No profile startup admission."), _startupCancellation.Token).ConfigureAwait(false);
            // Thread marks belong to the readable archive, not plugin/registry readiness. Read only
            // this bounded profile index on the existing startup worker before admitting reader views.
            _startupCancellation.Token.ThrowIfCancellationRequested();
            GetThreadFavoriteSnapshot();
            _startupCancellation.Token.ThrowIfCancellationRequested();
            PublishCatalogReadable();
            Startup?.Mark("archive-readable");
            if (AfterCatalogReadableForTests is { } readableHold) await readableHold(_startupCancellation.Token).ConfigureAwait(false);
            if (Plugins != null)
            {
                using var plugins = Startup?.Measure("plugin-activation-and-registration");
                PluginStartupDiagnostics.RecordResources("host.startup.plugins", "begin", Plugins.Runtime);
                using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.startup.plugins", epoch: _epoch))
                    await Plugins.StartAsync(_startupCancellation.Token).ConfigureAwait(false);
                PluginStartupDiagnostics.RecordResources("host.startup.plugins", "end", Plugins.Runtime);
                await PluginRegistryAdapter.RegisterBeforeRestoreAsync(_registry, Plugins.Sources, _startupCancellation.Token).ConfigureAwait(false);
            }
            Plugins?.AttachContent(_content);
            OnPluginsRegistered();
            PublishPluginsReady();
            using IDisposable? sharedJournal = _booruWatcherVisits?.ShareValidatedPayloads(_registry.JournalStartupCacheMiB);
            using (Startup?.Measure("registry-restore"))
            using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.startup.registry", epoch: _epoch))
                await _registry.RestoreAdmittedAsync(_profileStartupAdmission, _startupCancellation.Token).ConfigureAwait(false);
            InitializePassiveMetadata();
            await CloseStartupPauseAdmissionAsync().ConfigureAwait(false);
            if (_earlyPauseFenceError is { } fenceError)
                throw new InvalidOperationException("The startup download producers could not be paused.", fenceError);
            lock (_lifecycle)
            {
                if (_state == DesktopSessionState.Starting)
                {
                    // Lifecycle serialization prevents a late Ready after shutdown.
                    if (_admitProfileUpgrade)
                    {
                        string[] previous = ProfileManifest.Read(ProfileDirectory)?.ExternalMediaRoots ?? [];
                        ProfileUpgrade.Complete(_profileLease,
                            ProfileMediaRelocation.CurrentRoots(ProfileDirectory, Config.DownloadPath, previous));
                    }
                    FinishProfileStartup(succeeded: true);
                    InstallReadyFinalWriteEpoch();
                    _registry.InstallReadyProfileEpoch();
                }
            }
            // No external/async activation under _lifecycle. Stop synchronously
            // closes Registry ingress and wins before late Ready publication.
            if (_profileLease.Admission.Phase == ProfileAdmissionPhase.Ready)
                await _registry.ActivatePreparedProfileProducersAsync(
                    sealBeforeFailureDrain: _profileLease.Admission.BeginShutdown,
                    notifyBeforeFailureDrain: _hostFinalWriteParticipant.FailTransition).ConfigureAwait(false);
            sharedJournal?.Dispose();
            // Open outside _lifecycle: family observers may inspect/cancel the host. Shutdown marks the family
            // stopped before taking that monitor, so no late generation can survive a concurrent stop.
            if (State == DesktopSessionState.Starting) OpenBooruProducers();
            lock (_lifecycle)
                if (_state == DesktopSessionState.Starting)
                {
                    OpenFinalWriteEpoch();
                    _state = DesktopSessionState.Ready;
                    // Startup drafts now own real uses. Publish their worker-ready
                    // state before shutdown can win; never reject/drop these uses
                    // in the small Ready-to-CompleteStartup continuation gap.
                    CompleteStartupFinalWrites(permittedReady: true);
                }
            CompleteStartupFinalWrites(State == DesktopSessionState.Ready);
            if (State == DesktopSessionState.Ready && Config.Origin == ProfileOrigin.ConfirmedNew)
            {
                if (BeforeStartupInitialSaveForTests is { } beforeSave) await beforeSave().ConfigureAwait(false);
                await SaveViewPreferencesAsync(candidate => candidate.FirstRunSetupPending = true).ConfigureAwait(false);
            }
            if (State == DesktopSessionState.Ready) Updates.Start();
            if (State == DesktopSessionState.Ready) StartMediaTagReconcile();
            if (State == DesktopSessionState.Ready) StartFolderSources();
            // In the background: recovering pending originals may wait for queue admission (paused queue, space gate).
            if (State == DesktopSessionState.Ready) StartBooruInBackground();
            if (State == DesktopSessionState.Ready) StartMediaInventory();
            if (State == DesktopSessionState.Ready) _downloadQueue.DeferLegacyTargetChecks = false;
            StorageRelocation?.StartFollowUp();
            if (State == DesktopSessionState.Ready) StartPhotoHash();
        }
        catch (Exception exception)
        {
            await CloseStartupPauseAdmissionAsync().ConfigureAwait(false);
            _logger.Error(exception, "Failed to restore the desktop session.");
            // Startup can fail after its first Booru generation opened. Close ingress before sealing the profile,
            // and release the generation below even when Registry rollback itself fails.
            _booruProducers.BeginStop();
            lock (_lifecycle)
            {
                if (_state is DesktopSessionState.Starting or DesktopSessionState.Ready)
                {
                    if (_profileLease.Admission.Phase == ProfileAdmissionPhase.Starting)
                        FinishProfileStartup(succeeded: false);
                    else if (_profileLease.Admission.Phase == ProfileAdmissionPhase.Ready)
                        // CompleteStartup already happened, but activation/installation
                        // failed before Host Ready. Seal before draining the subtree;
                        // FailStartup is deliberately not a valid Ready transition.
                        _profileLease.Admission.BeginShutdown();
                }
            }
            FailFinalWriteTransition(exception); // Notify drafts BEFORE any potentially blocking rollback.
            try
            {
                await _registry.StopAsync().ConfigureAwait(false);
                await DrainFailedStartupFinalWritesAsync().ConfigureAwait(false);
            }
            catch (Exception drainError) { _logger.Error(drainError, "Failed to drain the startup producer subtree."); }
            try { await _booruProducers.StopAsync().ConfigureAwait(false); }
            catch (Exception drainError) { _logger.Error(drainError, "Failed to drain the startup Danbooru producer family."); }
            lock (_lifecycle)
            {
                _startupError = exception is StorageRelocationTargetRecoveryException relocation
                    ? Texts.T("downloadStorage.startupDestinationUnavailable", relocation.DestinationRoot)
                    : exception.Message;
                if (_state is DesktopSessionState.Starting or DesktopSessionState.Ready)
                {
                    if (_profileLease.Admission.Phase == ProfileAdmissionPhase.Starting)
                        FinishProfileStartup(succeeded: false);
                    _state = DesktopSessionState.RecoveryFailed;
                }
            }
        }
        finally
        {
            // Shutdown may have failed/sealed startup while restoration was in flight.
            // Its token still belongs to that work until it has actually returned.
            lock (_lifecycle) ReleaseProfileStartupAdmission();
            CompleteStartupFinalWrites(State == DesktopSessionState.Ready);
            SignalChanged();
            // Publish the final startup state before callers observe completion; the capture runs off the caller's thread.
            try { await CaptureProjectionAsync().ConfigureAwait(false); }
            catch (Exception exception) { _logger.Error(exception, "Startup projection capture failed."); }
            Startup?.Mark(State == DesktopSessionState.Ready ? "session-ready" : "session-not-ready");
            completion.TrySetResult();
            if (State == DesktopSessionState.Ready) _ = _registry.ScheduleStartupJournalPrune();
        }
    }

    /// <summary>The latest complete passive view. Forced refreshes also use the bounded capture coordinator.</summary>
    public DesktopSessionView GetView() => Projection.View;

    // Caller holds _viewCapture. The registry is read before _projection is taken, so handle-map lookups
    // made from the UI (CanRequestCheck, command resolution) never wait for engine reads.
    private DesktopSessionView GetViewCore(DownloadCompletionTracker? downloadTracking, out DesktopWatchActivity activity)
    {
        activity = default;
        DesktopThreadEntry[] threads;
        DesktopBoardEntry[] boards;
        IReadOnlyList<string> warnings;
        // _viewCapture serializes captures with their handle maps so an older concurrent read cannot resurrect a stale ID.
        RegistryView view = _registry.GetView();
        lock (_projection)
        {
            downloadTracking?.BeginCapture(_threadHandles);
            foreach (IThread thread in _threads.Keys.Where(thread => !view.Threads.ContainsKey(thread)).ToArray())
            {
                long watchId = _threads[thread].Id;
                downloadTracking?.Forget(watchId);
                _threadHandles.Remove(watchId);
                _threads.Remove(thread);
            }
            foreach (IBoard board in _boards.Keys.Where(board => !view.Boards.ContainsKey(board)).ToArray())
            {
                _boardHandles.Remove(_boards[board].Id);
                _boards.Remove(board);
            }

            List<DesktopThreadEntry> threadEntries = new List<DesktopThreadEntry>(view.Threads.Count);
            Dictionary<(string Source, string Board), int>? counts = view.Boards.Count == 0 ? null : new();
            foreach (KeyValuePair<IThread, ThreadSnapshot> item in view.Threads)
            {
                if (!_threads.TryGetValue(item.Key, out WatchIdentity? identity))
                {
                    identity = new WatchIdentity(Interlocked.Increment(ref s_nextWatchId), item.Key.Board.ImageBoard.NiceName);
                    _threads.Add(item.Key, identity);
                    _threadHandles.Add(identity.Id, item.Key);
                }
                threadEntries.Add(new DesktopThreadEntry(identity.Id, item.Value, identity.HostName, item.Key.Board.NiceName)
                {
                    WorkGeneration = item.Key is MeowChan.Boards.Base.BaseThread thread ? thread.WatchGeneration : 0
                });
                downloadTracking?.Observe(identity.Id, item.Value);
                if (counts != null)
                {
                    var key = (item.Value.Id.Source, item.Value.Id.Board);
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
                activity = activity.Add(item.Value);
            }
            List<DesktopBoardEntry> boardEntries = new List<DesktopBoardEntry>(view.Boards.Count);
            foreach (KeyValuePair<IBoard, BoardSnapshot> item in view.Boards)
            {
                if (!_boards.TryGetValue(item.Key, out WatchIdentity? identity))
                {
                    identity = new WatchIdentity(Interlocked.Increment(ref s_nextWatchId), item.Key.ImageBoard.NiceName);
                    _boards.Add(item.Key, identity);
                    _boardHandles.Add(identity.Id, item.Key);
                }
                boardEntries.Add(new DesktopBoardEntry(identity.Id, item.Value, identity.HostName, item.Key.NiceName)
                {
                    WatchedThreads = counts!.GetValueOrDefault((item.Value.Id.Source, item.Value.Id.Board)),
                    WorkGeneration = item.Key is MeowChan.Boards.Base.BaseBoard board ? board.WatchGeneration : 0
                });
                activity = activity.Add(item.Value);
            }
            threads = threadEntries.ToArray();
            boards = boardEntries.ToArray();
            warnings = _content.LoadWarning is string warning ? view.Warnings.Append(warning).ToArray() : view.Warnings;
            if (Plugins != null) warnings = warnings.Concat(Plugins.Warnings).ToArray();
        }
        lock (_lifecycle)
        {
            return new DesktopSessionView(Array.AsReadOnly(threads), Array.AsReadOnly(boards), warnings, _state, _startupError);
        }
    }

    public Task<DesktopAdmissionResult> AddAsync(string url)
        => RunInteractiveWithAdmissionAsync(nameof(AddAsync), url.Trim(), admission => AddAdmittedCoreAsync(url, admission));

    internal Task<DesktopAdmissionResult> ArchiveThreadOnceAsync(string url)
        => RunInteractiveWithAdmissionAsync(nameof(ArchiveThreadOnceAsync), url.Trim(),
            admission => AddAdmittedCoreAsync(url, admission, archiveOnce: true));

    private async Task<DesktopAdmissionResult> AddAdmittedCoreAsync(string url, ProfileAdmissionToken admission, bool archiveOnce = false)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            AdmissionResult result = await _registry.AddAdmittedAsync(url, admission, archiveOnce).ConfigureAwait(false);
            await CaptureProjectionAsync().ConfigureAwait(false);
            long? watchId = null;
            lock (_projection)
            {
                if (result.Thread != null && _threads.TryGetValue(result.Thread, out WatchIdentity? thread)) watchId = thread.Id;
                if (result.Board != null && _boards.TryGetValue(result.Board, out WatchIdentity? board)) watchId = board.Id;
            }
            return new DesktopAdmissionResult(result.Status, watchId);
        }
        finally { _commands.Release(); }
    }

    internal bool CanRequestCheck(DiagnosticTarget target) => CanRequestCheck(Projection, target);

    internal static bool CanRequestCheck(DesktopSessionProjection frame, DiagnosticTarget target) =>
        frame.View.State == DesktopSessionState.Ready && !frame.IsPaused
        && !frame.IsStale && frame.CheckableTargets.Contains(target);

    internal Task<CheckRequestStatus> RequestCheckAsync(DiagnosticTarget target)
        => RunInteractiveAsync(nameof(RequestCheckAsync), target.ToString(), () => RequestCheckAdmittedCoreAsync(target));

    private async Task<CheckRequestStatus> RequestCheckAdmittedCoreAsync(DiagnosticTarget target)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            IThread? thread;
            IBoard? board;
            lock (_projection)
            {
                _threadHandles.TryGetValue(target.WatchId, out thread);
                _boardHandles.TryGetValue(target.WatchId, out board);
            }
            if (Projection.IsStale) return CheckRequestStatus.Stale;
            if (target.Kind == DiagnosticTargetKind.Thread)
                return thread == null || thread.Board.ImageBoard is PluginSourceImageBoard { Enabled: false }
                    ? CheckRequestStatus.Stale : _registry.RequestCheck(thread);
            return board == null || board.ImageBoard is PluginSourceImageBoard { Enabled: false }
                ? CheckRequestStatus.Stale : _registry.RequestCheck(board);
        }
        finally { _commands.Release(); }
    }

    internal (int Done, int Total)? AutomaticStorageProgress => _downloadQueue.AutomaticStorageProgress;
    internal Task CancelAutomaticStorageCheckAsync() => Task.Run(() => _downloadQueue.ResetAutomaticStorageChecks(cancel: true));
    private Task<StorageConfirmationResult>? _storageConfirmation;

    internal Task<StorageConfirmationResult> ConfirmStorageAsync(DownloadRootBinding root, IReadOnlyDictionary<string, long> generations,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken token = default)
    {
        lock (_lifecycle)
        {
            EnsureReady();
            if (_storageConfirmation is { IsCompleted: false })
                throw new InvalidOperationException("A storage check is already running.");
            return _storageConfirmation = Task.Run(async () =>
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _startupCancellation.Token);
                await _commands.WaitAsync(lifetime.Token).ConfigureAwait(false);
                try
                {
                    using var admission = _profileLease.Admission.EnterOrdinaryWriter();
                    Config candidate = Config.Clone();
                    candidate.StoredDownloadRoot = root;
                    if (candidate.ConfirmedDownloadRoot != root)
                        throw new DriveNotFoundException("The configured download folder changed.");
                    await _registry.BindStorageRootAsync(root, () =>
                    {
                        candidate.SaveConfigAdmitted(_profileLease.ProfileDirectory, admission);
                        PublishConfig(candidate);
                    }, admission, lifetime.Token).ConfigureAwait(false);
                }
                finally { _commands.Release(); }
                return await _registry.ConfirmStorageAsync(root, generations, progress, lifetime.Token).ConfigureAwait(false);
            }, token);
        }
    }

    internal bool CanRetryMissingMedia(long watchId)
    {
        DesktopSessionProjection frame = Projection;
        return frame.View.State == DesktopSessionState.Ready && !frame.IsStale
            && HasRetriableMedia(frame.View.Threads.FirstOrDefault(entry => entry.WatchId == watchId)?.Snapshot.Work);
    }

    internal static bool HasRetriableMedia(ThreadWorkSnapshot? work, string? mediaIdentifier = null) =>
        work != null && work.Intent != WorkIntent.Suppressed && work.Media.Any(media =>
            (mediaIdentifier == null || media.MediaIdentifier == mediaIdentifier) && media.CanRequestRetry);

    internal Task<int> RetryMissingMediaAsync(long watchId, string? mediaIdentifier = null,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets = null, MediaWork? selectedFile = null)
        => RunInteractiveWithAdmissionAsync(nameof(RetryMissingMediaAsync), watchId.ToString(),
            admission => RetryMissingMediaAdmittedCoreAsync(watchId, mediaIdentifier, admission, confirmedTargets, selectedFile));

    private async Task<int> RetryMissingMediaAdmittedCoreAsync(long watchId, string? mediaIdentifier, ProfileAdmissionToken admission,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets, MediaWork? selectedFile)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            IThread? thread;
            lock (_projection) { _threadHandles.TryGetValue(watchId, out thread); }
            if (thread == null || Projection.IsStale || thread.Board.ImageBoard is PluginSourceImageBoard { Enabled: false }) return 0;
            // Recheck live work after command admission, never trust a visible row predicate.
            ThreadWorkSnapshot? work = _registry.GetWorkSnapshots().FirstOrDefault(item => item.Url == thread.Url);
            if (!HasRetriableMedia(work, mediaIdentifier)) return 0;
            // Registry/queue retain lifetime, cooldown, cleanup fences and final manual-attempt authority.
            // A manual retry may record intent while globally paused; it never unpauses transfer.
            return _registry.RetryMissingMediaAdmitted(thread, mediaIdentifier, admission, confirmedTargets, selectedFile);
        }
        finally { _commands.Release(); }
    }

    internal Task<int> RetryCompletedMediaAsync(string threadUrl, string? mediaIdentifier = null,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets = null)
        => RunInteractiveWithAdmissionAsync(nameof(RetryCompletedMediaAsync), threadUrl,
            admission => RetryCompletedMediaAdmittedCoreAsync(threadUrl, mediaIdentifier, admission, confirmedTargets));

    private async Task<int> RetryCompletedMediaAdmittedCoreAsync(string threadUrl, string? mediaIdentifier, ProfileAdmissionToken admission,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try { EnsureReady(); return await _registry.RetryCompletedMediaAdmittedAsync(threadUrl, mediaIdentifier, admission, confirmedTargets).ConfigureAwait(false); }
        finally { _commands.Release(); }
    }

    public Task RemoveThreadAsync(long watchId)
        => RunInteractiveWithAdmissionAsync(nameof(RemoveThreadAsync), watchId.ToString(), admission => RemoveThreadAdmittedCoreAsync(watchId, admission));

    private async Task RemoveThreadAdmittedCoreAsync(long watchId, ProfileAdmissionToken admission)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            IThread? thread;
            lock (_projection) { _threadHandles.TryGetValue(watchId, out thread); }
            if (thread != null)
            {
                await _registry.RemoveThreadAdmittedAsync(thread, admission).ConfigureAwait(false);
                lock (_projection)
                {
                    _threadHandles.Remove(watchId);
                    _threads.Remove(thread);
                }
            }
        }
        finally { _commands.Release(); }
    }

    public Task RemoveBoardAsync(long watchId)
        => RunInteractiveWithAdmissionAsync(nameof(RemoveBoardAsync), watchId.ToString(), admission => RemoveBoardAdmittedCoreAsync(watchId, admission));

    private async Task RemoveBoardAdmittedCoreAsync(long watchId, ProfileAdmissionToken admission)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            IBoard? board;
            lock (_projection) { _boardHandles.TryGetValue(watchId, out board); }
            if (board != null)
            {
                await _registry.RemoveBoardAdmittedAsync(board, admission).ConfigureAwait(false);
                lock (_projection)
                {
                    _boardHandles.Remove(watchId);
                    _boards.Remove(board);
                }
            }
        }
        finally { _commands.Release(); }
    }

    // False means the settings were committed and reading-file deletion can be retried.
    public Task<bool> ApplySettingsAsync(Config settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Config frozen = settings.Clone();
        settings.ImportedSettings?.Apply(settings, frozen);
        // Clone starts a new editing baseline. Admission freezes an existing draft instead:
        // retain its original merge baseline, independently of later caller edits.
        frozen.SettingsBaselineCompactDensity = settings.SettingsBaselineCompactDensity;
        frozen.SettingsBaselineDownloadPath = settings.SettingsBaselineDownloadPath;
        frozen.PendingDownloadRootBinding = settings.PendingDownloadRootBinding;
        frozen.SettingsBaselineReadingFontSize = settings.SettingsBaselineReadingFontSize;
        frozen.SettingsBaselinePersonalAppearance = settings.SettingsBaselinePersonalAppearance;
        frozen.SettingsBaselineReaderColorScheme = settings.SettingsBaselineReaderColorScheme;
        frozen.SettingsBaselineTheme = settings.SettingsBaselineTheme;
        frozen.PendingThemePack = settings.PendingThemePack;
        frozen.SettingsBaselineWorkspaceMode = settings.SettingsBaselineWorkspaceMode;
        frozen.SettingsBaselineVideoVolume = settings.SettingsBaselineVideoVolume;
        frozen.SettingsBaselineGalleryPlayback = settings.SettingsBaselineGalleryPlayback;
        frozen.SettingsBaselineGalleryFilmstrip = settings.SettingsBaselineGalleryFilmstrip;
        frozen.SettingsBaselineMediaTagListWidth = settings.SettingsBaselineMediaTagListWidth;
        frozen.SettingsBaselineMediaTagListHeight = settings.SettingsBaselineMediaTagListHeight;
        frozen.SettingsBaselineMediaPanelWidth = settings.SettingsBaselineMediaPanelWidth;
        frozen.SettingsBaselineBooruDockHeight = settings.SettingsBaselineBooruDockHeight;
        frozen.SettingsBaselineBooruDockOpen = settings.SettingsBaselineBooruDockOpen;
        frozen.SettingsBaselineBooruDockView = settings.SettingsBaselineBooruDockView;
        frozen.SettingsBaselineMediaTileGap = settings.SettingsBaselineMediaTileGap;
        frozen.GalleryLayoutResetRequested = settings.GalleryLayoutResetRequested;
        frozen.WideSidebarResetRequested = settings.WideSidebarResetRequested;
        frozen.SettingsBaselineProfiles = settings.SettingsBaselineProfiles?.ToDictionary(
            pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
        frozen.Validate();
        Commands.ShortcutService.ValidateForCommit(frozen.ShortcutBindings);
        var flush = new FinalWriteFlushRegistration(0);
        return RunInteractiveWithAdmissionAsync<bool>(nameof(ApplySettingsAsync), "settings",
            admission => ApplySettingsAdmittedCoreAsync(frozen, admission, flush), finalWriteFlush: flush);
    }

    private async Task<bool> ApplySettingsAdmittedCoreAsync(Config settings, ProfileAdmissionToken admission, FinalWriteFlushRegistration flush)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await FlushCommandPreferencesAsync(flush).ConfigureAwait(false);
        settings.Validate();
        Commands.ShortcutService.ValidateForCommit(settings.ShortcutBindings);
        bool readingFilesCleanedUp;
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            // Merge the edited fields into the latest live configuration. Layout,
            // density, gallery context and pause are direct preferences and may have
            // changed while a settings draft was open.
            Config candidate = Config.Clone();
            candidate.CopySettingsFieldsFrom(settings);
            candidate.MergeThemeSettings(Config, settings.SettingsBaselineTheme);
            candidate.PendingThemePack = settings.PendingThemePack;
            // Use the settings check's evidence even if the mount changes before the write.
            // A direct path change can only establish a binding for a directory that exists now.
            if (settings.PendingDownloadRootBinding is { } verifiedRoot)
            {
                candidate.StoredDownloadRoot = verifiedRoot;
                if (candidate.ConfirmedDownloadRoot == null)
                    throw new DriveNotFoundException("The selected download volume could not be verified.");
            }
            else if (!ProfileSnapshot.PathComparer.Equals(Config.CanonicalDownloadPath, candidate.CanonicalDownloadPath))
                candidate.StoredDownloadRoot = DownloadRootBinding.Capture(candidate.CanonicalDownloadPath);
            candidate.Validate();
            if (candidate.BoardAdmissionSizeMiB != Config.BoardAdmissionSizeMiB)
                CheckBoardAdmissionSizeLimit(candidate.BoardAdmissionSizeMiB);
            SessionOptions options = new SessionOptions
            {
                DownloadPath = candidate.CanonicalDownloadPath, ConfirmedDownloadRoot = candidate.ConfirmedDownloadRoot,
                RecheckInterval = TimeSpan.FromSeconds(candidate.RecheckTimer),
                MaxParallelDownloads = candidate.MaxParallelDownloads,
                ParallelDownloadsSafetyLimit = candidate.ParallelDownloadsSafetyLimit,
                ParallelDownloadsPerSource = candidate.ParallelDownloadsPerSource,
                DownloadAttemptsPerFile = candidate.DownloadAttemptsPerFile,
                DownloadFirstRetryMinutes = candidate.DownloadFirstRetryMinutes,
                DownloadLaterRetryMinutes = candidate.DownloadLaterRetryMinutes,
                DownloadNotFoundRetries = candidate.DownloadNotFoundRetries,
                BandwidthBytesPerSecond = candidate.BandwidthLimiter
            };
            await _registry.ApplyOptionsAdmittedAsync(options, candidate.SaveUrlsOnExit,
                () => CommitWithRelocationCheck(candidate, () => CommitDownloadsSettings(candidate, admission)),
                admission, reconfirmedRoot: settings.PendingDownloadRootBinding != null).ConfigureAwait(false);
            if (settings.ImportedSettings?.Contains(nameof(Config.BooruPreviewPrivacy)) == true)
                LocalMediaContent.SetPreviewPrivacy(Config.BooruPreviewPrivacy);
            _registry.SetCompletionScanSpacing(candidate.CompletionScanVisibleMilliseconds, candidate.CompletionScanTrayMilliseconds);
            _downloadQueue.AdaptiveRecheck = candidate.GetAdaptiveRecheckSettings();
            _downloadQueue.CheckInactiveMediaOnlyOnChange = candidate.CheckInactiveMediaOnlyOnChange;
            _downloadQueue.DownloadArchivedThumbnailsOnMissingOriginals = candidate.SaveArchiveThumbnailsWhenOriginalMissing;
            _downloadQueue.UpdateHostBackoffSettings(candidate.HostBackoffStartSeconds, candidate.HostBackoffCapSeconds, candidate.HostBackoffQuietMinutes);
            _downloadQueue.CompletedMediaVerificationHours = candidate.CompletedMediaVerificationHours;
            _downloadQueue.CompletedMediaVerificationsPerMinute = candidate.CompletedMediaVerificationsPerMinute;
            _downloadQueue.CompletedMediaVerificationBacklog = candidate.CompletedMediaVerificationBacklog;
            _downloadQueue.CompletedMediaVerificationReadMiBPerMinute = candidate.CompletedMediaVerificationReadMiBPerMinute;
            _downloadQueue.SessionVerifiedOriginalHours = candidate.SessionVerifiedMediaHours;
            if (!candidate.RememberReadingPosition) InvalidateReadingPositionWrites();
            readingFilesCleanedUp = candidate.TryCleanUpReadingPositionAfterOptOut();
            Commands.ShortcutService.Publish(Config.ShortcutBindings);
            _downloadQueue.UpdateMinimumFreeSpaceBytes((long)Config.MinimumFreeSpaceGiB * 1024 * 1024 * 1024);
            Config.TargetGateLimitOptions targetGate = Config.GetTargetGateLimitOptions().Clamped();
            _downloadQueue.UpdateTargetGateLimits(TimeSpan.FromSeconds(targetGate.RecheckSeconds), targetGate.MaximumTargets);
            ApplyBooruCatalogLimit();
            ApplyBooruWatcherInterval();
            ApplyOperatingLimits(candidate);
            ApplyPrivateTagLimits();
            ApplyStoreLimits();
            ApplyArchivePersistenceLimits();
            ApplyIoStatsOptions();
            ApplyPerformanceMonitorOptions();
            ApplyFolderSourceSettings();
            await Updates.ConfigureAsync(Config).ConfigureAwait(false);
        }
        finally { _commands.Release(); }
        SignalChanged();
        return readingFilesCleanedUp;
    }

    internal Task<FirstRunSetupCommitResult> CompleteFirstRunSetupAsync(FirstRunSetupValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var flush = new FinalWriteFlushRegistration(1);
        return RunInteractiveWithAdmissionAsync<FirstRunSetupCommitResult>(nameof(CompleteFirstRunSetupAsync), "first-run",
            admission => CompleteFirstRunSetupAdmittedCoreAsync(values, admission, flush), finalWriteFlush: flush);
    }

    private async Task<FirstRunSetupCommitResult> CompleteFirstRunSetupAdmittedCoreAsync(FirstRunSetupValues values, ProfileAdmissionToken admission, FinalWriteFlushRegistration flush)
    {
        await FlushCommandPreferencesAsync(flush).ConfigureAwait(false);
        await _commands.WaitAsync().ConfigureAwait(false);
        bool persisted = false;
        try
        {
            EnsureReady();
            if (!FirstRunSetupCoordinator.CanOffer(Config, State) || !Config.FirstRunSetupPending)
                throw new InvalidOperationException("First-run setup is no longer pending for this profile.");
            FirstRunSetupCoordinator.ValidateValues(values, Config.DownloadPathBaseDirectory);
            Config candidate = Config.Clone();
            candidate.DownloadPath = values.DownloadPath;
            candidate.StoredDownloadRoot = values.VerifiedRoot ?? DownloadRootBinding.Capture(candidate.CanonicalDownloadPath);
            if (candidate.ConfirmedDownloadRoot == null)
                throw new DriveNotFoundException("The selected download volume could not be verified.");
            candidate.BandwidthLimiter = values.BandwidthBytesPerSecond;
            candidate.MaxParallelDownloads = values.ParallelDownloads;
            candidate.FirstRunSetupPending = false;
            candidate.FirstRunSetupVersion = 1;
            candidate.Validate();
            SessionOptions options = new()
            {
                DownloadPath = candidate.CanonicalDownloadPath, ConfirmedDownloadRoot = candidate.ConfirmedDownloadRoot,
                RecheckInterval = TimeSpan.FromSeconds(candidate.RecheckTimer),
                MaxParallelDownloads = candidate.MaxParallelDownloads,
                ParallelDownloadsSafetyLimit = candidate.ParallelDownloadsSafetyLimit,
                ParallelDownloadsPerSource = candidate.ParallelDownloadsPerSource,
                DownloadAttemptsPerFile = candidate.DownloadAttemptsPerFile,
                DownloadFirstRetryMinutes = candidate.DownloadFirstRetryMinutes,
                DownloadLaterRetryMinutes = candidate.DownloadLaterRetryMinutes,
                DownloadNotFoundRetries = candidate.DownloadNotFoundRetries,
                BandwidthBytesPerSecond = candidate.BandwidthLimiter
            };
            await _registry.ApplyOptionsAdmittedAsync(options, candidate.SaveUrlsOnExit, () => CommitWithRelocationCheck(candidate, () =>
            {
                candidate.SaveConfigAdmitted(_profileLease.ProfileDirectory, admission);
                persisted = true;
            }), admission).ConfigureAwait(false);
            string? sourceWarning = null;
            if (values.SourceChoices is { Count: > 0 } choices && Plugins is { } plugins)
            {
                List<string> warnings = new();
                foreach (FirstRunSourceChoice choice in choices)
                {
                    SourceToggleResult toggle = await ApplySourceToggleCoreAsync(plugins, choice.PluginId, choice.SourceId,
                        choice.Enabled, _logger, CancellationToken.None).ConfigureAwait(false);
                    if (!toggle.Succeeded && !string.IsNullOrWhiteSpace(toggle.ErrorMessage))
                        warnings.Add(toggle.ErrorMessage);
                }
                if (warnings.Count > 0) sourceWarning = string.Join(" ", warnings.Distinct(StringComparer.Ordinal));
            }
            SignalChanged();
            return new(true, sourceWarning);
        }
        catch (Exception error) when (persisted)
        {
            _logger.Warning(error, "First-run settings were durably saved, but activation reported a failure.");
            SignalChanged();
            return new(true, error.Message);
        }
        finally { _commands.Release(); }
    }

    public bool IsPaused => Projection.IsPaused;
    private volatile bool _pauseTransitioning;
    private bool _startupPauseAdmissionClosed;
    private Task? _earlyPauseRequest;
    private Exception? _earlyPauseFenceError;
    private volatile EarlyDownloadPause _earlyPause;
    internal EarlyDownloadPause EarlyPause => _earlyPause;
    public bool IsPauseTransitioning => _pauseTransitioning || _earlyPause == EarlyDownloadPause.Requested;

    internal bool CanPauseBeforeReady
    {
        get
        {
            lock (_lifecycle)
                return _state == DesktopSessionState.Starting && !_startupPauseAdmissionClosed
                    && _earlyPause == EarlyDownloadPause.None && !ConfirmedStartupPause;
        }
    }

    private bool ConfirmedStartupPause => Volatile.Read(ref _confirmedConfig)?.DownloadsPaused == true;
    internal Action<ProfileAdmissionToken>? BeforeEarlyPauseReplaceForTests { get; set; }
    internal Action<ProfileAdmissionToken>? AfterEarlyPauseReplaceForTests { get; set; }

    internal Task PauseBeforeReadyAsync()
    {
        Task request;
        lock (_lifecycle)
        {
            if (_earlyPauseRequest != null) return _earlyPauseRequest;
            if (!CanPauseBeforeReady || _profileStartupAdmission is not { } admission)
                return Task.FromException(new InvalidOperationException("Startup pause admission is closed."));

            // Publishing the request and closing admission use the same monitor. Registry/queue
            // activation cannot pass the cut until this request has set pause and settled its write.
            _earlyPause = EarlyDownloadPause.Requested;
            request = _earlyPauseRequest = Task.Run(() => PersistEarlyPauseAsync(admission));
        }
        SignalChanged();
        return request;
    }

    private async Task PersistEarlyPauseAsync(ProfileAdmissionToken admission)
    {
        try
        {
            try { await _downloadQueue.SetPausedAsync(true).ConfigureAwait(false); }
            catch (Exception error)
            {
                _earlyPauseFenceError = error;
                _earlyPause = EarlyDownloadPause.None;
                _logger.Warning(error, "Startup download pause could not close queue admission.");
                return;
            }
            Config candidate = (Volatile.Read(ref _confirmedConfig) ?? Config).Clone();
            candidate.DownloadsPaused = true;
            candidate.BeforeAdmittedSaveMutationForTests = BeforeEarlyPauseReplaceForTests;
            _profileLease.RunStoreWrite(admission, () =>
            {
                candidate.SaveConfigAdmitted(ProfileDirectory, admission);
                StartupPreviewStore.FlushProfileDirectory(_profileLease);
                AfterEarlyPauseReplaceForTests?.Invoke(admission);
                return true;
            });
            candidate.BeforeAdmittedSaveMutationForTests = null;
            Config.DownloadsPaused = true;
            Volatile.Write(ref _confirmedConfig, candidate);
            _earlyPause = EarlyDownloadPause.Confirmed;
        }
        catch (Exception error)
        {
            _logger.Warning(error, "Startup pause could not be saved.");
            _earlyPause = EarlyDownloadPause.SessionOnly;
        }
        finally { SignalChanged(); }
    }

    private Task CloseStartupPauseAdmissionAsync()
    {
        lock (_lifecycle)
        {
            _startupPauseAdmissionClosed = true;
            return _earlyPauseRequest ?? Task.CompletedTask;
        }
    }

    /// <summary>
    /// Runs on the thread pool from the first instruction: even when the command gate is free, the synchronous
    /// configuration write must never execute on the dispatcher that accepted the click.
    /// </summary>
    public Task SetPausedAsync(bool paused) => RunControlWithAdmissionAsync("pause", paused.ToString(), admission => SetPausedCoreAsync(paused, admission));

    private async Task SetPausedCoreAsync(bool paused, ProfileAdmissionToken admission)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            Config candidate = Config.Clone();
            candidate.DownloadsPaused = paused;
            candidate.SaveConfigAdmitted(_profileLease.ProfileDirectory, admission);
            _pauseTransitioning = true;
            SignalChanged();
            try
            {
                await _registry.SetPausedAdmittedAsync(paused, admission).ConfigureAwait(false);
                PublishConfig(candidate);
                _earlyPause = EarlyDownloadPause.None;
            }
            finally
            {
                // Follow the queue's actual state even if the registry transition failed after changing it.
                try { SyncBooruSessionPause(); }
                finally { _pauseTransitioning = false; SignalChanged(); }
            }
        }
        finally { _commands.Release(); }
        SignalChanged();
        // The caller resumes with the confirmed pause state already published.
        await CaptureProjectionAsync().ConfigureAwait(false);
    }

    internal IReadOnlyList<ProviderDescriptor> GetProviderDescriptors() => GetEarlyOrLiveProviderDescriptors();
    internal IReadOnlyList<DownloadTargetWaitState> GetTargetWaitStates() => Projection.TargetWaitStates;
    internal Task CheckTargetsAsync(CancellationToken cancellationToken = default)
        => RunControlAsync("check-targets", "all", () => _downloadQueue.CheckTargetsAsync(cancellationToken));

    internal MediaRuleSet MediaRules => _content.Rules.Current;
    internal EffectiveMediaRule ResolveRules(MediaRuleScope scope) => _content.Rules.Resolve(scope);
    internal Task<Storage.MediaAssetSnapshot> OpenMediaManifestAsync(string directory, CancellationToken token) =>
        Storage.MediaAssetReader.OpenAsync(directory, ProfileDirectory, token);

    internal Task<ArchiveReader> OpenArchiveReaderAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => _content.OpenReaderAsync(cancellationToken), cancellationToken);

    internal Action<ProfileAdmissionToken>? BeforeMediaRuleAdmittedSaveMutationForTests { get; set; }
    internal Action<ProfileAdmissionToken>? AfterMediaRuleAdmittedSaveMutationForTests { get; set; }
    internal Task<MediaRuleSet> SaveRulesAsync(IEnumerable<MediaRule> rules, string expectedRevision)
    {
        MediaRuleSet frozen = new(expectedRevision, rules);
        return RunInteractiveWithAdmissionAsync(nameof(SaveRulesAsync), "rules",
            admission => SaveRulesAdmittedCoreAsync(frozen.Rules, expectedRevision, admission));
    }

    private async Task<MediaRuleSet> SaveRulesAdmittedCoreAsync(IEnumerable<MediaRule> rules, string expectedRevision,
        ProfileAdmissionToken admission)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            _content.Rules.BeforeAdmittedSaveMutationForTests = BeforeMediaRuleAdmittedSaveMutationForTests;
            _content.Rules.AfterAdmittedSaveMutationForTests = AfterMediaRuleAdmittedSaveMutationForTests;
            MediaRuleSet result = await _content.Rules.SaveAdmittedAsync(rules, expectedRevision, admission).ConfigureAwait(false);
            SignalChanged();
            return result;
        }
        finally { _commands.Release(); }
    }

    internal Task SetCaptureEnabledAsync(ResourceId id, bool enabled)
        => RunInteractiveWithAdmissionAsync(nameof(SetCaptureEnabledAsync), id.ToString(),
            admission => SetCaptureEnabledAdmittedCoreAsync(id, enabled, admission));

    private async Task SetCaptureEnabledAdmittedCoreAsync(ResourceId id, bool enabled, ProfileAdmissionToken admission)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            BaseThread? active;
            lock (_projection)
                active = _threadHandles.Values.OfType<BaseThread>().FirstOrDefault(thread => thread.SupportsContent
                    && thread.Board.ImageBoard.Name == id.Source && thread.Board.BoardCode == id.Board && thread.ThreadId == id.Thread);
            if (active != null) await active.SetCaptureEnabledAdmittedAsync(admission, enabled).ConfigureAwait(false);
            else await _content.Catalog.SetCaptureEnabledAdmittedAsync(admission, id, enabled).ConfigureAwait(false);
            SignalChanged();
        }
        finally { _commands.Release(); }
    }

    private void EnsureReady()
    {
        lock (_lifecycle)
        {
            Config.EnsureOrdinaryWritesAllowed();
            if (_state != DesktopSessionState.Ready)
                throw new InvalidOperationException("The desktop session is not ready to change watches or settings.");
        }
    }

    private Task? _engineStopTask;
    private TaskCompletionSource? _engineStopCompletion, _stopCompletion;
    private FinalWriteShutdownPlan? _finalWriteShutdownPlan;
    private int _engineStopLaunchClaimed, _stopLaunchClaimed;
    private Task _acceptedDrain = Task.CompletedTask;

    // Every caller settles the same immutable plan outside ALL outer monitors.
    // A published promise/launch claim is deliberately not a settlement claim.
    internal Task BeginShutdown()
    {
        FinalWriteShutdownPlan plan;
        OpenActions.Start(() => Plugins?.Runtime.StopAutomaticRestartsAsync() ?? Task.CompletedTask, "plugins.stop-automatic-restarts");
        // Terminal cut before profile seal. Already accepted work retains its generation until physical drain.
        // Changed callbacks must never execute under the outer host monitor.
        _booruProducers.BeginStop();
        lock (_lifecycle)
        {
            if (_finalWriteShutdownPlan == null)
            {
                CaptureStartupPreviewCheckpoint();
                Task startup = _startTask ?? Task.CompletedTask;
                plan = BeginFinalWriteShutdown(Task.WhenAll(startup, _downloadsWarmstartRead,
                    DrainEarlyLocalReadsForShutdownAsync(startup), CloseStartupPauseAdmissionAsync()));
                _state = DesktopSessionState.Stopping;
                _acceptedDrain = CloseInteractiveAdmission();
                _registry.CloseProducerIngress();
                BeginProfileShutdown();
                _engineStopCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _engineStopTask = _engineStopCompletion.Task;
                _finalWriteShutdownPlan = plan;
            }
            plan = _finalWriteShutdownPlan;
        }
        // Revoke escaped Booru handles before scheduling engine shutdown. Cancellation callbacks
        // run outside the outer lifecycle monitor; physical drain still belongs to StopAsync.
        CloseBooruPortIngress();
        SettleTerminalFinalWriteObservers(plan);
        StartEngineShutdownOnce(plan);
        return _engineStopTask!;
    }

    private async Task DrainEarlyLocalReadsForShutdownAsync(Task startup)
    {
        // Stop can win between the startup worker's state check and publication
        // of the combined read task. Join the publisher before taking the snapshot.
        // The enclosing WhenAll already observes any startup failure.
        await startup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Task earlyReads = WaitForEarlyLocalReadsAsync();
        try { await earlyReads.ConfigureAwait(false); }
        catch (NotSupportedException error) when (earlyReads.Exception?.InnerExceptions.Count == 1)
        {
            // Unsupported media rules can fail both the optional preload and required startup.
            // Startup logs and publishes that failure. Preserve any distinct shutdown failure.
            if (!string.Equals(StartupError, error.Message, StringComparison.Ordinal)) throw;
        }
    }

    private void StartEngineShutdownOnce(FinalWriteShutdownPlan plan)
    {
        if (Interlocked.CompareExchange(ref _engineStopLaunchClaimed, 1, 0) != 0) return;
        try
        {
            _ = Task.Run(async () =>
            {
                try { await RunEngineShutdownAsync(plan.Restoration).ConfigureAwait(false); _engineStopCompletion!.TrySetResult(); }
                catch (Exception error) { _engineStopCompletion!.TrySetException(error); }
            });
            PublishLifecycleState(notifyOnWorker: true);
        }
        catch (Exception error) { _engineStopCompletion!.TrySetException(error); }
    }
    private async Task RunEngineShutdownAsync(Task restoration)
    {
        using var measurement = MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.shutdown.engine", epoch: _epoch);
        lock (_lifecycle) { _booruHiddenRelease?.Dispose(); _booruHiddenRelease = null; }
        Task startupCanceled = _startupCancellation.CancelAsync();
        Task photoStopped = StopPhotoHashAsync();
        // Danbooru watchers stop first, while the shared queue still runs and the profile still accepts writes.
        if (_storageConfirmation is { } storage)
        {
            // The caller observes the result. Shutdown only joins the profile user before closing its stores.
            await ((Task)storage).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        Task booruStopped = await StopBooruBeforeQueueAsync().ConfigureAwait(false);
        Task queueStopped = _downloadQueue.DisposeAsync().AsTask();
        RetireSourceMediaIntegrityPolicies();
        List<Exception> errors = new();
        async Task Drain(Task task)
        { try { await task.ConfigureAwait(false); } catch (Exception error) { errors.Add(error); } }
        await Drain(startupCanceled).ConfigureAwait(false);
        await Drain(_performanceMinutesTask).ConfigureAwait(false);
        await Drain(restoration).ConfigureAwait(false);
        RetireStartupDownloadsWarmstart();
        await Drain(photoStopped).ConfigureAwait(false);
        await Drain(_mediaInventoryTask).ConfigureAwait(false);
        if (_storageRelocation is { } relocation)
            await Drain(relocation.DisposeAsync().AsTask()).ConfigureAwait(false);
        await Drain(_mediaTagReconcile ?? Task.CompletedTask).ConfigureAwait(false);
        await Drain(StopFolderSourcesAsync()).ConfigureAwait(false);
        Task registryStopped = _registry.StopAsync();
        await Drain(Task.WhenAll(queueStopped, registryStopped)).ConfigureAwait(false);
        // An unpublished start may still own a transport: drain its cleanup before releasing all owners.
        await Drain(booruStopped).ConfigureAwait(false);
        await Drain(_booruProducers.StopAsync()).ConfigureAwait(false);
        ReleaseBooruAfterQueue();
        try { await Updates.DisposeAsync().ConfigureAwait(false); _updatesQuiescent = true; } catch (Exception error) { errors.Add(error); }
        if (errors.Count != 0) throw new AggregateException("Engine shutdown reported failures.", errors);
    }
    public Task StopAsync()
    {
        BeginShutdown(); // Never inside StopAsync's reentrant lifecycle lock.
        lock (_lifecycle)
        {
            if (_stopTask == null)
            {
                _stopCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _stopTask = _stopCompletion.Task;
            }
        }
        StartStopCoreOnce();
        return _stopTask;
    }
    private void StartStopCoreOnce()
    {
        if (Interlocked.CompareExchange(ref _stopLaunchClaimed, 1, 0) != 0) return;
        try
        {
            _ = Task.Run(async () =>
            {
                try { await CloseAsync().ConfigureAwait(false); _stopCompletion!.TrySetResult(); }
                catch (Exception error) { _stopCompletion!.TrySetException(error); }
            });
        }
        catch (Exception error) { _stopCompletion!.TrySetException(error); }
    }

    private async Task CloseAsync()
    {
        using var measurement = MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.shutdown.drain", epoch: _epoch);
        // Command/profile admission is already sealed. Seal the separate final writers now;
        // already accepted work is drained even if the engine is still stopping.
        Task finalWrites = SealFinalWritesAsync();
        List<Exception> errors = new();
        bool quiescent = true;
        async Task Observe(Func<Task> action, bool ownsLifetime = false)
        {
            try { await action().ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); if (ownsLifetime) quiescent = false; }
        }
        await Observe(() => Task.WhenAll(_engineStopTask!, _acceptedDrain, finalWrites)).ConfigureAwait(false);
        await Observe(() => { StopIoStats(); return Task.CompletedTask; }).ConfigureAwait(false);
        await Observe(() => { StopPerformanceMonitor(); return Task.CompletedTask; }).ConfigureAwait(false);
        // The optional cache belongs to the existing TerminalOpen authority, before
        // releasing the host family and BEFORE the kernel's final admission drain.
        ProfileProducerEpoch.Use? terminalUse;
        lock (_finalWrites) { terminalUse = _terminalFinalWriteUse; _terminalFinalWriteUse = null; }
        try
        {
            if (terminalUse != null)
            {
                await _commands.WaitAsync().ConfigureAwait(false);
                try { await FlushDownloadsWarmstartAsync(terminalUse.Admission!).ConfigureAwait(false); }
                finally { _commands.Release(); }
            }
        }
        catch (Exception error) { errors.Add(error); }
        finally { terminalUse?.Dispose(); }
        await CloseFinalWriteEpochAsync().ConfigureAwait(false);
        await _registry.ReleaseStoppedHostFinalWritesAsync().ConfigureAwait(false);
        // Observer faults never substitute for the real use/engine/command drain.
        await _profileLease.Admission.DrainAsync().ConfigureAwait(false);
        _profileLease.Admission.CompleteShutdown();
        quiescent &= _updatesQuiescent;
        await Observe(CloseProjectionAsync, ownsLifetime: true).ConfigureAwait(false);
        await Observe(() => _lifecycleNotification).ConfigureAwait(false);
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_storageRelocation != null)
            {
                try { await _storageRelocation.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) { errors.Add(error); quiescent = false; }
            }
            try { await _registry.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); quiescent = false; }
            try { await _content.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); quiescent = false; }
            if (Plugins != null) await Observe(() => Plugins.DisposeAsync().AsTask(), ownsLifetime: true).ConfigureAwait(false);
            _registry.StateChanged -= OnRegistryChanged;
            _downloadQueue.MediaTagsCarriedOver -= OnMediaTagsCarriedOver;
            _ownersQuiescent = quiescent;
            lock (_lifecycle) { if (quiescent) _state = DesktopSessionState.Stopped; }
        }
        finally { _commands.Release(); }
        PublishLifecycleState();
        lock (_lifecycle) _projectionClosed = true;
        if (errors.Count != 0) throw new AggregateException("Session shutdown reported failures.", errors);
    }

    private bool _ownersQuiescent;
    private volatile bool _updatesQuiescent;
    private bool _externalOwnershipBlocked;
    internal bool IsProfileReleased { get { lock (_lifecycle) return _disposed; } }
    internal void RetainProfileForExternalCleanupFailure()
    { lock (_lifecycle) _externalOwnershipBlocked = true; }

    private void EnsureFinalWriteAllowed()
    {
        lock (_lifecycle)
        {
            Config.EnsureOrdinaryWritesAllowed();
            if (_finalWriteStartupState != 1 || (_state != DesktopSessionState.Ready && _state != DesktopSessionState.Stopping))
                throw new InvalidOperationException("The desktop session is not ready to save preferences.");
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycle) return new(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try { await StopAsync().ConfigureAwait(false); }
        finally
        {
            lock (_lifecycle)
            {
                if (!_disposed && _ownersQuiescent && !_externalOwnershipBlocked)
                {
                    _disposed = true;
                    _projectionClosed = true;
                    ProjectionPublished = null;
                    _startupCancellation.Dispose();
                    _commands.Dispose();
                    _booruGate.Dispose();
                    _booruHiddenRelease?.Dispose();
                    _booruHiddenRelease = null;
                    _profileStartupAdmission?.Dispose();
                    _profileStartupAdmission = null;
                    lock (_ratingsSync)
                    {
                        _ratingsStore = null; _ratingEntries = null; _ratingValues = null; _ratingLoadError = null;
                    }
                    if (_databaseTrimCallback != null) HiddenMemoryTrim.UnregisterDatabaseTrim(_databaseTrimCallback);
                    _profileLease.Dispose();
                    StateChanged = null;
                }
            }
        }
    }

    private void OnRegistryChanged() { QueueIoActivityRefresh(); SignalChanged(); }

    private void SignalChanged() => RequestProjection();

    // Invalidations now follow complete publication, so background/test observers also read the passive GetView.
    private void NotifyStateObservers()
    {
        Action? observers = StateChanged;
        if (observers == null) return;
        foreach (Action observer in observers.GetInvocationList())
        {
            try { observer(); }
            catch (Exception exception) { _logger.Error(exception, "Desktop session observer failed."); }
        }
    }
}
