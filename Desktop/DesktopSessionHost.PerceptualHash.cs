using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private readonly LocalMediaReadBudget _localMediaReads = new(TimeProvider.System);
    private readonly object _photoSync = new();
    private readonly VerifiedFileMemo _photoVerified = new(capacity: Config.PhotoHashMemoEntriesDefault);
    // Keep outstanding leases charged to the same budget when photo settings change.
    private readonly PixelDecodeAdmission _photoPixels = new(1);
    private readonly VerifiedFileMemo _posterVerified = new(capacity: Config.PhotoHashPosterMemoEntriesDefault);
    private readonly PixelDecodeAdmission _photoPosterBuffer = new(Config.PhotoHashPosterBufferMiBDefault * 1048576L);
    private readonly HashSet<CancellationTokenSource> _photoSearchTokens = [];
    private readonly HashSet<Task> _photoSearches = [];
    private Task<(PerceptualHashStore?, PhotoFrame?)>? _photoPreparation;
    // Only view acquisition, publication and SQLite writes share this gate. Never hold it while verifying or decoding originals.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Released after draining the photo worker and searches in engine shutdown.")]
    private readonly SemaphoreSlim _photoWork = new(1, 1);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Released after draining searches in engine shutdown.")]
    private readonly SemaphoreSlim _photoRead = new(1, 1);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Released in StopPhotoHashAsync after draining the worker.")]
    private readonly SemaphoreSlim _photoWake = new(0, 1);
    private Config.PhotoHashOptions _photoOptions;
    private long _photoGeneration;
    private long _photoLibraryRevision;
    private long _photoManifestRevision;
    private long _photoPosterRevision;
    private long _photoStarted;
    private long _photoActivity;
    private long _photoIndexRevision;
    private volatile bool _photoIndexRequested;

    internal long PhotoIndexRevision => Interlocked.Read(ref _photoIndexRevision);

    internal void SetPhotoIndexRequested(bool requested)
    {
        lock (_photoSync)
        {
            if (_photoIndexRequested == requested || _photoStopped) return;
            _photoIndexRequested = requested;
            if (requested) _photoLibraryRevision++;
            WakePhotoLocked();
        }
        if (!requested) DeferPhotoBackground();
    }
    private bool _photoDropStore;
    private bool _photoDropViews;
    private bool _photoStopped;
    private Task? _photoWorker;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Detached and disposed in StopPhotoHashAsync.")]
    private FileSystemWatcher? _photoLibraryWatcher;
    private RegularProfileFileIdentity? _watchedPhotoProfile;
    // The loop creates and disposes each pass' token; this reference is only for preemption.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Non-owning reference to the using scope of the running pass.")]
    private CancellationTokenSource? _photoPass;
    private Booru.BooruWorkspaceContent? _photoContent;
    private BooruCatalogStore? _photoCatalog;

    // Frame/store replacement is serialized by _photoWork. Failure history is worker-owned.
    private long _photoProjectionRevision;
    private (long Projection, long CacheRevision) _photoPostersCompleted;
    private PhotoLibraryView? _photoLibraryView;
    private PerceptualHashStore? _photoStore;
    private (int DiskMiB, int WarmMiB) _photoStoreBudget;
    private readonly BoundedPhotoSkipMemo _photoSkipped = new();
    private readonly BoundedPhotoSkipMemo _photoUnreadable = new(Config.PhotoHashFailuresDefault);
    private (int Pixels, int DecodeMiB) _photoSkipPolicy;
    private readonly PhotoManifestViews _photoManifests = new();
    private VerifiedPhotoFailures _photoFailures = new();

    internal long PhotoHashContentGeneration => Interlocked.Read(ref _photoGeneration);

    /// <summary>Invalidation on an arbitrary thread; never grants permission to display or open an occurrence.</summary>
    internal event Action? PhotoHashContentChanged;

    internal PixelDecodeAdmission PhotoPixelsForTests => _photoPixels;
    internal long PhotoPosterBytesForTests => _photoPosterBuffer.BytesInUse;
    internal readonly record struct PhotoPreviewContent(long Generation, RegularProfileFileIdentity Profile,
        RegularProfileFileIdentity Catalog, RegularProfileFileIdentity? Pending, long RatingRevision, long ObservationRevision);

    internal PhotoPreviewContent? ReadPhotoPreviewContent()
    {
        long generation = PhotoHashContentGeneration;
        if (!PhotoHashReady || Volatile.Read(ref _photoLibraryWatcher) == null
            || LocalMediaCatalog is not { HasObservationsInProgress: false } catalog) return null;
        if (PhotoPreviewIdentity(BooruCatalogStore.FileName) is not { } catalogFile) return null;
        var pending = PhotoPreviewIdentity(BooruPendingContentStore.FileName);
        if (pending == null && !PhotoManifestViews.IsMissing(Path.Combine(ProfileDirectory, BooruPendingContentStore.FileName)))
            return null;
        if (PhotoPreviewIdentity(BooruContentProfileStore.FileName) is not { } profile
            || generation != PhotoHashContentGeneration) return null;
        return new(generation, profile, catalogFile, pending, catalog.LocalRatingRevision, catalog.ObservationsInProgressRevision);
    }

    private RegularProfileFileIdentity? PhotoPreviewIdentity(string name)
    {
        string path = Path.Combine(ProfileDirectory, name);
        var identity = PhotoManifestViews.Probe(path);
        if (!OperatingSystem.IsWindows() || identity == null) return identity;

        // Windows change times can lag while a writer has the file open. Refuse an
        // active writer and require a usable identity on the same regular-file handle.
        try
        {
            using FileStream file = RegularProfileFile.OpenRead(path);
            return RegularProfileFile.TryGetIdentity(file) is { } opened
                && RegularProfileFile.IsStableWindowsHandleIdentity(opened) && opened == identity ? opened : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal Func<MediaLibraryEntry, CancellationToken, Task>? BeforePhotoOriginalForTests { get; set; }
    internal Action<MediaLibraryEntry>? PhotoOriginalOpenedForTests { get; set; }
    internal Func<MediaLibraryEntry, CancellationToken, Task>? BeforePhotoPosterForTests { get; set; }
    internal Action<MediaLibraryEntry>? PhotoPosterOpenedForTests { get; set; }
    internal Action? PhotoPosterProbingForTests { get; set; }
    internal Func<CancellationToken, Task>? AfterPhotoBackgroundPassForTests { get; set; }
    internal Action<int>? PhotoReadReservedForTests { get; set; }
    internal Func<MediaLibraryEntry, CancellationToken, Task>? AfterBackgroundPhotoPixelAdmissionForTests { get; set; }
    internal Action<bool>? PhotoForegroundPixelAdmissionForTests { get; set; }
    internal Action? PhotoSnapshotBuildingForTests { get; set; }
    internal Func<CancellationToken, Task>? BeforePhotoSnapshotBuildForTests { get; set; }
    internal Action? PhotoManifestParsingForTests { get; set; }
    internal Action? PhotoBackgroundPassFinishedForTests { get; set; }
    internal int PhotoManifestCacheMaxViewsForTests => _photoManifests.MaxViews;
    internal long PhotoManifestCacheMaxBytesForTests => _photoManifests.MaxBytes;
    internal int PhotoVerifiedCapacityForTests => _photoVerified.Capacity;
    internal int PhotoSkippedCapacityForTests => _photoSkipped.Capacity;
    internal Action<bool>? PhotoCachesDroppedForTests { get; set; }

    internal Task<PhotoHashSearchResult> FindSimilarPhotosAsync(MediaLibraryEntry source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QueuePhotoSearch(PhotoHashOccurrence.Of(source), token);
    }

    internal Task<PhotoHashSearchResult> FindSimilarPhotosAsync(GalleryEntry source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QueuePhotoSearch(PhotoHashOccurrence.Of(source), token, allowGalleryAlias: true);
    }

    private static PhotoHashSearchResult PhotoStatus(PhotoHashSearchStatus status, long generation) => new(status, generation, [], 0, 0);

    private void ApplyPhotoHashSettings(Config config)
    {
        // The folder hasher also uses this bucket; rate changes wake its FIFO head.
        lock (_folderSourceSync)
        {
            if (_folderSourceHasher is { } folder) folder.BackgroundReadMiBPerMinute = config.FolderSourceHashReadMiBPerMinute;
            else _localMediaReads.MiBPerMinute = config.FolderSourceHashReadMiBPerMinute;
        }
        bool changed;
        lock (_photoSync)
        {
            Config.PhotoHashOptions options = config.GetPhotoHashOptions().Clamped();
            changed = _photoOptions != options;
            _photoOptions = options;
            if (changed)
            {
                _photoDropStore |= !options.Enabled;
                RevokePhotoHashLocked();
                _photoPixels.BudgetBytes = options.DecodeBytes;
                _photoPosterBuffer.BudgetBytes = options.PosterBufferMiB * 1048576L;
                _posterVerified.Capacity = options.PosterMemoEntries;
                if (!options.Enabled || !options.VideoPostersEnabled) _posterVerified.Clear();
                _photoManifests.Configure(options.ManifestCacheViews, options.ManifestCacheBytes);
                _photoVerified.Capacity = options.MemoEntries;
                _photoSkipped.Capacity = options.MemoEntries;
                _photoUnreadable.Capacity = options.FailureEntries;
            }
        }
        if (changed) SignalPhotoHashRevoked();
        StartPhotoHash();
    }

    private void StartPhotoHash()
    {
        lock (_photoSync)
        {
            if (_photoStopped || State != DesktopSessionState.Ready) return;
            if (_photoStarted == 0)
            {
                _photoStarted = Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref _photoActivity, _photoStarted);
            }
            if (_photoContent != null && (!_photoOptions.Enabled || _photoWorker != null)) return;
        }
        // Loading the workspace content may take the profile lease. Never take that lock under the photo gate.
        Booru.BooruWorkspaceContent content = LocalMediaContent;
        BooruCatalogStore? catalog = LocalMediaCatalog;
        lock (_photoSync)
        {
            if (_photoStopped || State != DesktopSessionState.Ready) return;
            // Even a disabled search window can display a Booru source name that must be withdrawn.
            if (_photoContent == null)
            {
                _photoContent = content;
                _photoContent.Changed += OnPhotoContentProfileChanged;
                _watchedPhotoProfile = PhotoPreviewIdentity(BooruContentProfileStore.FileName);
                _photoLibraryWatcher = WatchPhotoLibraryInputs();
                _photoCatalog = catalog;
                if (_photoCatalog is not null)
                {
                    _photoCatalog.LocalRatingChanged += InvalidatePhotoHashContent;
                    _photoCatalog.ObservedPageStarted += InvalidatePhotoHashContent;
                    _photoCatalog.ObservedPageFinished += WakePhotoLibrary;
                }
            }
            if (!_photoOptions.Enabled || _photoWorker != null) return;
            FolderSourcesChanged += WakePhotoLibrary;
            _downloadQueue.MediaManifestPublished += InvalidatePhotoManifests;
            VideoPosterCache.CacheChanged += OnPhotoPosterCacheChanged;
            _photoWorker = Task.Run(() => RunPhotoWorkerAsync(_startupCancellation.Token));
        }
    }

    private void InvalidatePhotoHashContent()
    {
        lock (_photoSync)
        {
            if (_photoStopped) return;
            RevokePhotoHashLocked();
        }
        SignalPhotoHashRevoked();
    }

    private void OnPhotoContentProfileChanged()
    {
        lock (_photoSync)
        {
            if (_photoStopped) return;
            _watchedPhotoProfile = PhotoPreviewIdentity(BooruContentProfileStore.FileName);
            RevokePhotoHashLocked();
        }
        SignalPhotoHashRevoked();
    }

    private void DeferPhotoBackground(bool wake = false)
    {
        lock (_photoSync)
        {
            OpenActions.Start(() => _photoPass?.CancelAsync() ?? Task.CompletedTask, "photo-hash.cancel-pass");
            // Activity can only extend the idle deadline. A timer already waiting for
            // that deadline recomputes it when it expires; don't wake on every input.
            if (wake && _photoOptions.Enabled) WakePhotoLocked();
        }
    }

    private void OnPhotoBackgroundPolicyChanged()
    {
        lock (_photoSync)
        {
            _photoDropViews |= _backgroundWork.WindowHidden;
            if (_photoDropViews || _backgroundWork.DeferBackgroundWork) OpenActions.Start(() => _photoPass?.CancelAsync() ?? Task.CompletedTask, "photo-hash.cancel-pass");
            WakePhotoLocked();
        }
    }

    private void WakePhotoLocked()
    {
        if (!_photoStopped && _photoWake.CurrentCount == 0) _photoWake.Release();
    }

    private void WakePhotoLibrary()
    {
        lock (_photoSync)
        {
            if (_photoStopped || !_photoOptions.Enabled) return;
            _photoLibraryRevision++;
            WakePhotoLocked();
        }
    }

    private void InvalidatePhotoManifests() => InvalidatePhotoManifests(expectedRevision: null);

    private void InvalidatePhotoManifests(long? expectedRevision)
    {
        lock (_photoSync)
        {
            if (_photoStopped || !_photoOptions.Enabled || (expectedRevision != null && expectedRevision != _photoManifestRevision)) return;
            Interlocked.Increment(ref _photoManifestRevision);
            _photoLibraryRevision++;
            _photoUnreadable.Clear();
            WakePhotoLocked();
        }
    }

    private void OnPhotoPosterCacheChanged(string directory)
    {
        if (!string.Equals(directory, Path.GetFullPath(SavedPhotoPoster.CacheDirectory(ProfileDirectory)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
        lock (_photoSync)
        {
            if (_photoStopped || !_photoOptions.Enabled || !_photoOptions.VideoPostersEnabled) return;
            Interlocked.Increment(ref _photoPosterRevision);
            _photoLibraryRevision++;
            WakePhotoLocked();
        }
    }

    private void RevokePhotoHashLocked()
    {
        Interlocked.Increment(ref _photoGeneration);
        _photoLibraryRevision++;
        _photoPreparation = null;
        _photoUnreadable.Clear();
        DropPhotoProjection();
        OpenActions.Start(() => _photoPass?.CancelAsync() ?? Task.CompletedTask, "photo-hash.cancel-pass");
        foreach (CancellationTokenSource source in _photoSearchTokens) OpenActions.Start(source.CancelAsync, "photo-hash.cancel-search");
        WakePhotoLocked();
    }

    private void SignalPhotoHashRevoked()
    {
        if (PhotoHashContentChanged is not { } changed) return;
        foreach (Action listener in changed.GetInvocationList().Cast<Action>())
        {
            try { listener(); }
            catch (Exception error) { _logger.Warning(error, "A photo index invalidation observer failed."); }
        }
    }

    private async Task StopPhotoHashAsync()
    {
        Task[] pending;
        FileSystemWatcher? watcher;
        lock (_photoSync)
        {
            _photoStopped = true;
            VideoPosterCache.CacheChanged -= OnPhotoPosterCacheChanged;
            watcher = _photoLibraryWatcher;
            _photoLibraryWatcher = null;
            if (_photoContent != null) _photoContent.Changed -= OnPhotoContentProfileChanged;
            if (_photoCatalog != null)
            {
                _photoCatalog.LocalRatingChanged -= InvalidatePhotoHashContent;
                _photoCatalog.ObservedPageStarted -= InvalidatePhotoHashContent;
                _photoCatalog.ObservedPageFinished -= WakePhotoLibrary;
            }
            FolderSourcesChanged -= WakePhotoLibrary;
            _downloadQueue.MediaManifestPublished -= InvalidatePhotoManifests;
            RevokePhotoHashLocked();
            pending = [.. _photoSearches, _photoWorker ?? Task.CompletedTask];
        }
        watcher?.Dispose();
        SignalPhotoHashRevoked();
        await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _photoWork.Dispose();
        _photoRead.Dispose();
        _photoWake.Dispose();
        DropPhotoCaches(dropStore: true);
    }

    private bool PhotoHashReady => State == DesktopSessionState.Ready && _profileLease.Admission.Phase == ProfileAdmissionPhase.Ready;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The queued task owns the linked source until its finally removes it from the invalidation set and disposes it.")]
    private Task<PhotoHashSearchResult> QueuePhotoSearch(PhotoHashOccurrence source, CancellationToken token, bool allowGalleryAlias = false)
    {
        token.ThrowIfCancellationRequested();
        lock (_photoSync)
        {
            long generation = PhotoHashContentGeneration;
            Config.PhotoHashOptions options = _photoOptions;
            if (_photoStopped || !PhotoHashReady || !options.Enabled || _photoWorker == null)
                return Task.FromResult(PhotoStatus(PhotoHashSearchStatus.Disabled, generation));
            var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _startupCancellation.Token);
            _photoSearchTokens.Add(linked);
            Task<PhotoHashSearchResult> search = Task.Run(async () =>
            {
                try
                {
                    await _photoRead.WaitAsync(linked.Token).ConfigureAwait(false);
                    try { return await SearchPhotosAsync(source, options, generation, linked.Token, allowGalleryAlias).ConfigureAwait(false); }
                    finally
                    {
                        _photoRead.Release();
                    }
                }
                finally
                {
                    lock (_photoSync)
                    {
                        _photoSearchTokens.Remove(linked);
                        DropHiddenPhotoViewsWhenIdleLocked();
                    }
                    linked.Dispose();
                }
            }, CancellationToken.None); // The delegate must run its finally even if the request was already cancelled.
            TrackPhotoTaskLocked(search);
            return search;
        }
    }

    private void TrackPhotoTaskLocked(Task task)
    {
        _photoSearches.Add(task);
        _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception; // Preparation may outlive its last cancelled reader.
            lock (_photoSync)
            {
                _photoSearches.Remove(completed);
                if (ReferenceEquals(_photoPreparation, completed)) _photoPreparation = null;
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The tracked preparation task removes and disposes its token in finally.")]
    private Task<(PerceptualHashStore?, PhotoFrame?)> PrepareForegroundPhotos(Config.PhotoHashOptions options, long generation,
        CancellationToken token)
    {
        lock (_photoSync)
        {
            CheckPhotoCurrent(generation, token);
            if (_photoPreparation is { IsCompleted: false } pending) return pending;
            // A newer picture can cancel its predecessor without restarting an in-flight
            // cold build. Content revocation, unlike caller cancellation, stops the build.
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_startupCancellation.Token);
            _photoSearchTokens.Add(lifetime);
            var preparation = Task.Run(async () =>
            {
                try { return await AcquirePhotoReadStateAsync(options, generation, cpu: null, lifetime.Token).ConfigureAwait(false); }
                finally
                {
                    lock (_photoSync)
                    {
                        _photoSearchTokens.Remove(lifetime);
                        DropHiddenPhotoViewsWhenIdleLocked();
                    }
                    lifetime.Dispose();
                }
            }, CancellationToken.None);
            _photoPreparation = preparation;
            TrackPhotoTaskLocked(preparation);
            return preparation;
        }
    }

    private void DropHiddenPhotoViewsWhenIdleLocked()
    {
        if (_photoSearchTokens.Count != 0 || !_backgroundWork.WindowHidden) return;
        _photoDropViews = true;
        WakePhotoLocked();
    }

    private async Task RunPhotoWorkerAsync(CancellationToken lifetime)
    {
        try
        {
            using Process process = Process.GetCurrentProcess();
            PhotoCpuGovernor cpu = new(process);
            long attempted = -1;
            long retryRevision = -1;
            long failedAt = 0;
            while (true)
            {
                lifetime.ThrowIfCancellationRequested();
                Config.PhotoHashOptions options;
                long generation, revision;
                CancellationTokenSource? pass = null;
                bool dropStore, dropViews;
                TimeSpan delay = Timeout.InfiniteTimeSpan;
                lock (_photoSync)
                {
                    if (_photoStopped) return;
                    options = _photoOptions;
                    generation = PhotoHashContentGeneration;
                    revision = _photoLibraryRevision;
                    dropStore = _photoDropStore;
                    dropViews = _photoDropViews;
                    _photoDropStore = _photoDropViews = false;
                    if (!dropStore && !dropViews && PhotoHashReady && options.Enabled
                        && !PhotoBackgroundParked && _photoCatalog?.HasObservationsInProgress != true)
                    {
                        if (attempted != revision || AfterPhotoBackgroundPassForTests != null)
                        {
                            TimeSpan startup = _photoIndexRequested ? TimeSpan.Zero
                                : TimeSpan.FromSeconds(options.StartupSeconds) - Stopwatch.GetElapsedTime(_photoStarted);
                            TimeSpan idle = PhotoIdleRemaining;
                            delay = startup > idle ? startup : idle;
                            if (retryRevision == revision)
                            {
                                TimeSpan retry = TimeSpan.FromSeconds(options.PassIntervalSeconds) - Stopwatch.GetElapsedTime(failedAt);
                                if (retry > delay) delay = retry;
                            }
                            if (delay <= TimeSpan.Zero) _photoPass = pass = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                        }
                        else delay = TimeSpan.FromSeconds(options.PassIntervalSeconds); // reconcile unannounced external manifest edits while idle
                    }
                }
                if (dropStore || dropViews)
                {
                    await _photoWork.WaitAsync(lifetime).ConfigureAwait(false);
                    try { DropPhotoCaches(dropStore); }
                    finally { _photoWork.Release(); }
                    continue;
                }
                if (pass != null)
                {
                    using var disposePass = pass;
                    bool complete;
                    try
                    {
                        complete = await BuildPhotoPassAsync(options, generation, cpu, pass.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { continue; }
                    catch (Exception error) when (PhotoReadFailure(error))
                    {
                        _logger.Debug(error, "The photo hash index pass could not complete.");
                        complete = false;
                    }
                    catch (Exception error) when (!lifetime.IsCancellationRequested)
                    {
                        _logger.Error(error, "The photo hash index pass failed unexpectedly.");
                        complete = false;
                    }
                    finally { lock (_photoSync) _photoPass = null; }
                    if (!pass.IsCancellationRequested)
                    {
                        if (complete || retryRevision == revision) attempted = revision;
                        else
                        {
                            // One delayed retry for unchanged inputs. A library change or explicit
                            // search with incomplete coverage can request another attempt.
                            retryRevision = revision;
                            failedAt = Stopwatch.GetTimestamp();
                        }
                        PhotoBackgroundPassFinishedForTests?.Invoke();
                        if (AfterPhotoBackgroundPassForTests is { } afterPass)
                            await afterPass(lifetime).ConfigureAwait(false);
                    }
                    continue;
                }
                if (!await _photoWake.WaitAsync(delay, lifetime).ConfigureAwait(false) && attempted == revision
                    && !PhotoBackgroundDeferred && Volatile.Read(ref _photoLibraryView) is { } view
                    && !SamePhotoManifests(view.Frame.Index, options.CandidateBatchSize, lifetime))
                    InvalidatePhotoManifests(view.Frame.ManifestRevision);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private bool PhotoBackgroundParked => _backgroundWork.DeferBackgroundWork || FolderHashingPaused;
    private TimeSpan PhotoIdleRemaining => _photoIndexRequested ? TimeSpan.Zero : FolderSources.FolderSourceHasher.IdleDelay
        - Stopwatch.GetElapsedTime(Interlocked.Read(ref _photoActivity));
    private bool PhotoBackgroundDeferred => PhotoBackgroundParked || PhotoIdleRemaining > TimeSpan.Zero;

    private void DropPhotoCaches(bool dropStore)
    {
        lock (_photoSync)
        {
            // A search in the tray can be starting just as the worker handles the hide.
            // Its finally queues the drop again when all readers have gone.
            if (!dropStore && _photoSearchTokens.Count != 0) return;
            _photoPostersCompleted = default;
            DropPhotoProjection();
            _photoManifests.Clear();
            _photoVerified.Clear();
            _photoStore?.ClearWarm();
            _photoSkipped.Clear();
            _photoUnreadable.Clear();
            _photoFailures = new();
            if (dropStore)
            {
                _posterVerified.Clear();
                _photoStore = null;
                _photoStoreBudget = default;
            }
        }
        PhotoCachesDroppedForTests?.Invoke(dropStore);
    }

    private readonly record struct PhotoFileState(RegularProfileFileIdentity? Identity, bool NeedsRecall)
    {
        internal static PhotoFileState Read(string path)
        {
            try
            {
                bool recall = FolderSources.FolderSourceEntries.NeedsRecall(RegularProfileFile.GetEntryAttributes(path));
                return new(recall ? null : RegularProfileFile.TryGetIdentity(path), recall);
            }
            catch (FileNotFoundException) { return default; }
            catch (DirectoryNotFoundException) { return default; }
        }
    }

    private sealed class VerifiedPhotoFailures
    {
        private readonly object _gate = new();
        private readonly Dictionary<(string Path, string Manifest, PhotoHashKey Key), PhotoFileState> _entries = new();
        private readonly Queue<(string Path, string Manifest, PhotoHashKey Key)> _order = new();
        private long _generation;
        private int _capacity;

        internal void Configure(long generation, int capacity)
        {
            if (_generation != generation || _capacity != capacity) Clear();
            _generation = generation;
            _capacity = capacity;
        }

        internal bool Contains((string, string, PhotoHashKey) key, PhotoFileState state)
        {
            lock (_gate) return _entries.TryGetValue(key, out var prior) && prior == state;
        }

        internal bool Remember((string, string, PhotoHashKey) key, PhotoFileState state)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var prior) && prior == state) return false;
                if (!_entries.ContainsKey(key))
                {
                    if (_entries.Count >= _capacity) _entries.Remove(_order.Dequeue());
                    _order.Enqueue(key);
                }
                _entries[key] = state;
                return true;
            }
        }

        // Only called outside a parallel page, under _photoWork.
        private void Clear()
        {
            _entries.Clear();
            _entries.TrimExcess();
            _order.Clear();
            _order.TrimExcess();
        }
    }

    private async Task<bool> BuildPhotoPassAsync(Config.PhotoHashOptions options, long generation, PhotoCpuGovernor cpu, CancellationToken token)
    {
        await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, token).ConfigureAwait(false);
        long posterRevision = Interlocked.Read(ref _photoPosterRevision);
        var (store, frame) = await AcquirePhotoReadStateAsync(options, generation, cpu, token).ConfigureAwait(false);
        if (store == null || frame == null) return true;
        _photoFailures.Configure(generation, options.FailureEntries);
        using var projection = frame.Index.TryRetain();
        if (projection == null) return false;
        using var activeManifest = _photoManifests.BeginUse();
        var posterPass = (frame.Revision, posterRevision);
        bool scanPosters = options.VideoPostersEnabled && _photoPostersCompleted != posterPass;
        bool probePosters = scanPosters && SavedPhotoPoster.HasCacheDirectory(ProfileDirectory);
        int pageSize = _photoIndexRequested ? Math.Min(32, options.CandidateBatchSize) : options.CandidateBatchSize;
        long after = 0;
        while (!store.Full)
        {
            await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, token).ConfigureAwait(false);
            var page = frame.Index.ReadPage(after, pageSize, probePosters, token);
            if (page.Count == 0) break;
            after = page[^1].Row;
            // Keep duplicate fallbacks within this page. Later pages retry any
            // key that still has no committed hash or confirmed skip.
            Dictionary<PhotoInput, List<PhotoLibraryOccurrence>> groups = new();
            using (var lookup = store.OpenLookup())
                foreach (var occurrence in page)
                {
                    token.ThrowIfCancellationRequested();
                    if (PhotoInputFor(occurrence.Entry, options, probePosters) is not { } input) continue;
                    if (FindPhotoKey(frame.Index, input) is { } known && (lookup.TryGet(known, out _) || _photoSkipped.Contains(known))) continue;
                    if (!groups.TryGetValue(input, out var occurrences)) groups.Add(input, occurrences = []);
                    occurrences.Add(occurrence);
                }
            ConcurrentQueue<(PhotoHashKey Key, ulong Hash)> pending = new();
            try
            {
                await Parallel.ForEachAsync(groups, new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = token },
                    async (pair, cancel) =>
                    {
                        if (FindPhotoKey(frame.Index, pair.Key) is { } known && (store.TryGet(known, out _) || _photoSkipped.Contains(known))) return;
                        await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, cancel).ConfigureAwait(false);
                        Action<(PhotoHashKey Key, ulong Hash)>? collect = _photoIndexRequested ? null : pending.Enqueue;
                        bool verified = false;
                        bool sawTransient = false;
                        foreach (var occurrence in pair.Value)
                        {
                            PhotoVerifyOutcome outcome = await VerifyPhotoAsync(frame, occurrence, pair.Key, options, store,
                                decode: true, background: true, generation, cancel, collect).ConfigureAwait(false);
                            if (outcome == PhotoVerifyOutcome.Verified) { verified = true; break; }
                            if (outcome == PhotoVerifyOutcome.TransientFailure) sawTransient = true;
                        }
                        if (!verified && !sawTransient && pair.Value.Count > 0 && pair.Key.Poster == null)
                        {
                            lock (_photoSync)
                            {
                                if (generation == PhotoHashContentGeneration && PhotoHashReady
                                    && _photoUnreadable.TryAdd(pair.Key.Original))
                                    Interlocked.Increment(ref _photoIndexRevision);
                            }
                        }
                    }).ConfigureAwait(false);
            }
            finally
            {
                // Idle preemption can keep verified work from the current content generation.
                if (!pending.IsEmpty && generation == PhotoHashContentGeneration && PhotoHashReady
                    && !_startupCancellation.IsCancellationRequested)
                {
                    foreach (var batch in pending.Chunk(options.BatchSize))
                        if (!await CommitPhotoHashesAsync(store, batch, generation, _startupCancellation.Token).ConfigureAwait(false)) break;
                }
            }
        }
        CheckPhotoCurrent(generation, token);
        if (scanPosters && !store.Full && frame.Complete) _photoPostersCompleted = posterPass;
        return frame.Complete || store.Full;
    }

    private async Task WaitForPhotoBackgroundAsync(PhotoCpuGovernor cpu, int target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (PhotoBackgroundDeferred || !cpu.Below(target))
            await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
    }

    private sealed class PhotoCpuGovernor(Process process)
    {
        private readonly object _gate = new();
        private TimeSpan _cpu = process.TotalProcessorTime;
        private long _last = Stopwatch.GetTimestamp();
        private double _average;

        internal bool Below(int percent)
        {
            lock (_gate)
            {
                TimeSpan elapsed = Stopwatch.GetElapsedTime(_last);
                if (elapsed >= TimeSpan.FromMilliseconds(250))
                {
                    TimeSpan next = process.TotalProcessorTime;
                    double weight = 1 - Math.Exp(-elapsed.TotalSeconds / 2);
                    _average += weight * ((next - _cpu).TotalMilliseconds * 100 / elapsed.TotalMilliseconds - _average);
                    _cpu = next;
                    _last = Stopwatch.GetTimestamp();
                }
                return _average < percent;
            }
        }
    }

    private async Task ReservePhotoReadAsync(int bytes, bool background, CancellationToken token, bool originalOrPoster = true)
    {
        do
        {
            while (background && PhotoBackgroundDeferred)
                await Task.Delay(TimeSpan.FromMilliseconds(200), token).ConfigureAwait(false);
            await _localMediaReads.ReserveAsync(bytes, token).ConfigureAwait(false);
        } while (background && PhotoBackgroundDeferred);
        token.ThrowIfCancellationRequested();
        if (originalOrPoster) PhotoReadReservedForTests?.Invoke(bytes);
    }

    private PerceptualHashStore? LoadPhotoStore(Config.PhotoHashOptions options, CancellationToken token)
    {
        if (_photoSkipPolicy != (options.Megapixels, options.DecodeMiB))
        {
            lock (_photoSync) _photoSkipped.Clear();
            _photoSkipPolicy = (options.Megapixels, options.DecodeMiB);
        }
        var budget = (options.CacheMiB, options.WarmCacheMiB);
        if (_photoStoreBudget == budget) return _photoStore;
        _photoStore?.ClearWarm();
        using var admission = _profileLease.Admission.EnterOrdinaryWriter(token);
        _profileLease.EnsureDirectoryIdentity();
        PerceptualHashStore candidate = new(ProfileDirectory, options.CacheMiB, options.WarmCacheMiB * 1048576L);
        _photoStore = candidate.Initialize(token) ? candidate : null;
        _photoStoreBudget = budget;
        return _photoStore;
    }

    private async Task<(PerceptualHashStore?, PhotoFrame?)> AcquirePhotoReadStateAsync(Config.PhotoHashOptions options,
        long generation, PhotoCpuGovernor? cpu, CancellationToken token)
    {
        await _photoWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CheckPhotoCurrent(generation, token);
            PerceptualHashStore? store = LoadPhotoStore(options, token);
            if (store == null || cpu != null && store.Full) return (store, null);
            var published = TryReadPublishedPhotos(generation, token);
            return (store, published?.Frame ?? await BuildPhotoFrameAsync(store, options, generation, cpu, token).ConfigureAwait(false));
        }
        finally { _photoWork.Release(); }
    }

    private sealed record PhotoFrame(PhotoLibraryProjection Index, bool Complete, long Revision,
        long ManifestRevision, PhotoContentStamp Content);

    private sealed record PhotoLibraryView(long Generation, RegularProfileFileIdentity?[]? Inputs, PerceptualHashStore Store,
        PhotoFrame Frame, long BuiltAt);

    private void DropPhotoProjection() => Interlocked.Exchange(ref _photoLibraryView, null)?.Frame.Index.Dispose();

    private readonly record struct PhotoContentStamp(RegularProfileFileIdentity? Catalog, RegularProfileFileIdentity? Profile,
        RegularProfileFileIdentity? Pending, long Rating, long Observation, bool Observing);

    private PhotoContentStamp ReadPhotoContentStamp() => new(
        PhotoManifestViews.Probe(Path.Combine(ProfileDirectory, BooruCatalogStore.FileName)),
        PhotoManifestViews.Probe(Path.Combine(ProfileDirectory, BooruContentProfileStore.FileName)),
        PhotoManifestViews.Probe(Path.Combine(ProfileDirectory, BooruPendingContentStore.FileName)),
        _photoCatalog?.LocalRatingRevision ?? 0, _photoCatalog?.ObservationsInProgressRevision ?? 0,
        _photoCatalog?.HasObservationsInProgress == true);

    // Include the WALs: a catalog can change before SQLite checkpoints it into the main file.
    private static readonly string[] PhotoLibraryInputs =
    [
        "archive.db", "archive.db-wal", BooruCatalogStore.FileName, BooruContentProfileStore.FileName, BooruPendingContentStore.FileName,
        Import.ManualImportCatalogStore.FileName, FolderSources.FolderSourceCatalog.FileName, FolderSources.FolderSourceCatalog.FileName + "-wal",
        LegacyTrashStore.FileName, LegacyTrashStore.FileName + "-wal"
    ];

    // Watch only the profile root, not the full download tree. Download publication and folder
    // inventory have their own signals. The original verifier checks touched manifests;
    // the idle worker reconciles other external edits without a per-search directory scan.
    private FileSystemWatcher? WatchPhotoLibraryInputs()
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new(ProfileDirectory) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            foreach (string name in PhotoLibraryInputs) watcher.Filters.Add(name);
            watcher.Changed += (_, change) => OnPhotoLibraryInputChanged(change.Name);
            watcher.Created += (_, change) => OnPhotoLibraryInputChanged(change.Name);
            watcher.Deleted += (_, change) => OnPhotoLibraryInputChanged(change.Name);
            watcher.Renamed += (_, change) => OnPhotoLibraryInputChanged(
                IsPhotoContentProfile(change.OldName) ? change.OldName : change.Name);
            watcher.Error += (_, error) =>
            {
                _logger.Debug(error.GetException(), "A photo library change notification was lost.");
                InvalidatePhotoHashContent();
            };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
        {
            watcher?.Dispose();
            _logger.Debug(error, "Could not watch the photo library inputs; on-demand searches still validate the library.");
            return null;
        }
    }

    private static bool IsPhotoContentProfile(string? name) =>
        string.Equals(name, BooruContentProfileStore.FileName, StringComparison.OrdinalIgnoreCase);

    private void OnPhotoLibraryInputChanged(string? name)
    {
        if (!IsPhotoContentProfile(name))
        {
            WakePhotoLibrary();
            return;
        }
        lock (_photoSync)
        {
            if (_photoStopped) return;
            var identity = PhotoPreviewIdentity(BooruContentProfileStore.FileName);
            if (identity == _watchedPhotoProfile) return;
            _watchedPhotoProfile = identity;
            RevokePhotoHashLocked();
        }
        SignalPhotoHashRevoked();
    }

    private RegularProfileFileIdentity?[]? ReadPhotoLibraryInputs()
    {
        if (_photoCatalog?.HasObservationsInProgress == true) return null;
        var inputs = new RegularProfileFileIdentity?[PhotoLibraryInputs.Length];
        for (int i = 0; i < inputs.Length; ++i)
        {
            string path = Path.Combine(ProfileDirectory, PhotoLibraryInputs[i]);
            inputs[i] = PhotoManifestViews.Probe(path);
            if (inputs[i] == null && !PhotoManifestViews.IsMissing(path)) return null;
        }
        return inputs;
    }

    private static bool SamePhotoManifests(PhotoLibraryProjection index, int pageSize, CancellationToken token)
    {
        using var lease = index.TryRetain();
        if (lease == null) return true;
        long after = 0;
        while (true)
        {
            var page = index.ReadManifests(after, pageSize, token);
            if (page.Count == 0) return true;
            foreach (var (row, state) in page)
            {
                token.ThrowIfCancellationRequested();
                after = row;
                string path = Path.Combine(state.Directory, MediaStore.ManifestFileName);
                if (state.Identity is { } identity)
                {
                    if (PhotoManifestViews.Probe(path) != identity) return false;
                }
                else if (state.Generation != null || !PhotoManifestViews.IsMissing(path)
                    || !PhotoManifestViews.IsMissing(Path.Combine(state.Directory, MediaStore.LegacyManifestFileName))) return false;
            }
        }
    }

    private PhotoLibraryView? TryReadPublishedPhotos(long generation, CancellationToken token)
    {
        CheckPhotoCurrent(generation, token);
        PhotoLibraryView? view = Volatile.Read(ref _photoLibraryView);
        if (view == null || view.Generation != generation || view.Frame.ManifestRevision != Interlocked.Read(ref _photoManifestRevision)
            || !view.Frame.Complete && Stopwatch.GetElapsedTime(view.BuiltAt) >= TimeSpan.FromSeconds(5)
            || view.Frame.Content != ReadPhotoContentStamp() || view.Inputs is not { } expected
            || ReadPhotoLibraryInputs() is not { } inputs || !expected.SequenceEqual(inputs)) return null;
        CheckPhotoCurrent(generation, token);
        return view;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The published view owns the projection; the finally closes it if publication fails.")]
    private async Task<PhotoFrame> BuildPhotoFrameAsync(PerceptualHashStore store, Config.PhotoHashOptions options,
        long generation, PhotoCpuGovernor? cpu, CancellationToken token)
    {
        long manifestRevision = Interlocked.Read(ref _photoManifestRevision);
        PhotoContentStamp content = ReadPhotoContentStamp();
        RegularProfileFileIdentity?[]? inputs = ReadPhotoLibraryInputs();
        BooruContentProfileSnapshot profile = ReadLocalMediaContentProfile();
        var catalog = new Lazy<BooruCatalogSnapshot?>(ReadBooruCatalog);
        MediaContentBoundary boundary = new(profile.Filter, () => catalog.Value);
        Task<MediaAssetSnapshot> Open(string directory, CancellationToken cancellation)
        {
            CheckPhotoCurrent(generation, cancellation);
            return ReadPhotoManifestAsync(directory, open => OpenCurrentPhotoFile(open, generation, cancellation), cpu != null, cancellation);
        }
        PhotoSnapshotBuildingForTests?.Invoke();
        if (BeforePhotoSnapshotBuildForTests is { } beforeBuild) await beforeBuild(token).ConfigureAwait(false);
        MediaManifestCache manifests = new(Open, token, identity: true, profileDirectory: ProfileDirectory);
        using var activeManifest = _photoManifests.BeginUse();
        PhotoLibraryProjection index = new(options.MaxFileBytes);
        bool published = false;
        try
        {
            bool complete = await MediaLibraryIndexBuilder.ProjectAsync(OpenArchiveReaderAsync, manifests, token,
                () => catalog.Value, ReadManualImportCatalog, ReadFolderSources,
                thread => { CheckPhotoCurrent(generation, token); return boundary.Allows(thread); },
                entry => { if (boundary.Allows(entry)) index.Add(entry); }, index.AddManifest, options.CandidateBatchSize,
                cpu == null ? null : cancel => WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, cancel)).ConfigureAwait(false);
            index.Seal();
            var after = ReadPhotoLibraryInputs();
            lock (_photoSync)
            {
                CheckPhotoCurrent(generation, token);
                if (content != ReadPhotoContentStamp() || manifestRevision != _photoManifestRevision)
                    throw new IOException("The photo library changed during projection.");
                // A filesystem may not expose all catalog identities. Its sealed view
                // can still serve this request with exact occurrence verification,
                // but subsequent requests must project their own catalog revision.
                bool stable = after != null && inputs != null && inputs.SequenceEqual(after);
                var frame = new PhotoFrame(index, complete && stable, ++_photoProjectionRevision, manifestRevision, content);
                var view = new PhotoLibraryView(generation, stable ? after : null, store, frame, Stopwatch.GetTimestamp());
                Interlocked.Exchange(ref _photoLibraryView, view)?.Frame.Index.Dispose();
                published = true;
                Interlocked.Increment(ref _photoIndexRevision);
                return frame;
            }
        }
        finally { if (!published) index.Dispose(); }
    }

    private Task<MediaAssetSnapshot> ReadPhotoManifestAsync(string directory, Func<Func<FileStream>, FileStream> guard,
        bool background, CancellationToken token) =>
        _photoManifests.ReadAsync(directory, ProfileDirectory, guard, PhotoManifestParsingForTests, token,
            (bytes, cancel) => ReservePhotoReadAsync(bytes, background, cancel, originalOrPoster: false));

    private readonly record struct PhotoInput(PhotoHashKey Original, SavedPhotoPoster? Poster = null);

    private PhotoHashKey? FindPhotoKey(PhotoLibraryProjection index, PhotoInput input)
    {
        if (input.Poster is not { } poster) return input.Original;
        // The tray can release the projection between searches. The bounded session memo
        // carries the checksum forward only when a fresh probe finds the same file identity.
        string? sha = _posterVerified.FindSha256(poster.FilePath, poster.Identity) ?? index.FindPoster(poster.FilePath, poster.Identity);
        return sha == null ? null : input.Original with { PosterSha256 = sha };
    }

    private SavedPhotoPoster? ProbePhotoPoster(PhotoHashKey original, bool canProbe)
    {
        if (!canProbe || original.Length > VideoPosterCache.MaximumVideoBytes) return null;
        PhotoPosterProbingForTests?.Invoke();
        return SavedPhotoPoster.Probe(ProfileDirectory, original.Sha256);
    }

    private PhotoInput? PhotoInputFor(MediaLibraryEntry entry, Config.PhotoHashOptions options, bool probePosters)
    {
        if (entry.Kind == SavedMediaKind.Image && PhotoHashKey.Of(entry, options.MaxFileBytes) is { } photo) return new(photo);
        if (probePosters && PhotoHashKey.Of(entry, long.MaxValue, SavedMediaKind.Video) is { } video
            && ProbePhotoPoster(video, probePosters) is { } poster && poster.Identity.Size <= options.MaxFileBytes)
            return new(video, poster);
        return null;
    }

    private readonly record struct RankedPhoto(PhotoInput Input, PhotoHashKey Key, int Distance, int Occurrences)
    {
        internal (int Distance, PhotoHashKey Key) Order => (Distance, Key);
    }

    private async Task<PhotoHashSearchResult> SearchPhotosAsync(PhotoHashOccurrence source, Config.PhotoHashOptions options,
        long generation, CancellationToken token, bool allowGalleryAlias)
    {
        try
        {
            CheckPhotoCurrent(generation, token);
            if (source.Sha == null || BooruMediaIdentity.IsBooruThread(source.Thread) && !ReadLocalMediaBoundary().Allows(source.Thread))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            var published = TryReadPublishedPhotos(generation, token);
            using var publishedLease = published?.Frame.Index.TryRetain();
            var (store, frame) = publishedLease != null ? (published!.Store, published.Frame)
                : await PrepareForegroundPhotos(options, generation, token).WaitAsync(token).ConfigureAwait(false);
            if (store == null || frame == null) return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            using var preparedLease = publishedLease == null ? frame.Index.TryRetain() : null;
            if (publishedLease == null && preparedLease == null)
            {
                CheckPhotoCurrent(generation, token);
                return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            }
            using var activeManifest = _photoManifests.BeginUse();
            CheckPhotoFrameContent(frame, generation, token);
            var occurrence = frame.Index.Find(source, allowGalleryAlias);
            if (occurrence is not { } origin)
                return PhotoStatus(frame.Complete ? PhotoHashSearchStatus.SourceUnavailable : PhotoHashSearchStatus.Indexing, generation);
            if (IsPhotoBooruOccurrence(origin.Entry) && !AllowsCurrentPhotoBooruOccurrence(origin.Entry))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            bool video = origin.Entry.Kind == SavedMediaKind.Video;
            if (video && !options.VideoPostersEnabled) return PhotoStatus(PhotoHashSearchStatus.VideoPostersDisabled, generation);
            if (PhotoHashKey.Of(origin.Entry, video ? long.MaxValue : options.MaxFileBytes,
                video ? SavedMediaKind.Video : SavedMediaKind.Image) is not { } original)
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);

            bool probePosters = options.VideoPostersEnabled && SavedPhotoPoster.HasCacheDirectory(ProfileDirectory);
            SavedPhotoPoster? poster = video ? ProbePhotoPoster(original, probePosters) : null;
            if (video && poster == null)
            {
                var missing = RankCandidates(frame.Index, store, origin, original, null, null, options, probePosters, token);
                CheckPhotoFrameContent(frame, generation, token);
                return PhotoStatus(PhotoHashSearchStatus.NoPoster, generation) with { VideoPosters = missing.Coverage };
            }
            if (poster is { } saved && saved.Identity.Size > options.MaxFileBytes)
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);

            PhotoInput input = new(original, poster);
            PhotoHashKey? before = FindPhotoKey(frame.Index, input);
            if (before is { } known && _photoSkipped.Contains(known))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            bool decode = before is not { } existing || !store.TryGet(existing, out _);
            if (store.Full && decode && (!video || before != null))
                return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            if (await VerifyPhotoAsync(frame, origin, input, options, store, decode, background: false, generation, token).ConfigureAwait(false)
                != PhotoVerifyOutcome.Verified)
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            if (FindPhotoKey(frame.Index, input) is not { } key || _photoSkipped.Contains(key) || !store.TryGet(key, out ulong hash))
                return PhotoStatus(store.Full ? PhotoHashSearchStatus.IndexUnavailable : PhotoHashSearchStatus.SourceUnavailable, generation);

            var rank = RankCandidates(frame.Index, store, origin, original, hash, null, options, probePosters, token);
            var page = rank.Matches;
            List<PhotoHashMatch> matches = new(options.MaxResults);
            List<SavedPhotoPoster?> matchedPosters = new(options.MaxResults);
            while (page.Count != 0)
            {
                foreach (var match in page)
                {
                    if (await VerifyRankedPhotoAsync(frame, origin.Row, match, options, store, generation, token).ConfigureAwait(false)
                        is not { } entry) continue;
                    matches.Add(new(entry, match.Distance, match.Occurrences) { Key = match.Key });
                    matchedPosters.Add(match.Input.Poster);
                    if (matches.Count == options.MaxResults) break;
                }
                if (matches.Count == options.MaxResults || page.Count < options.MaxResults) break;
                page = RankCandidates(frame.Index, store, origin, original, hash, page[^1].Order, options, probePosters, token).Matches;
            }
            for (int i = matches.Count - 1; i >= 0; i--)
                if (matchedPosters[i] is { IsCurrent: false }) matches.RemoveAt(i);

            CheckPhotoFrameContent(frame, generation, token);
            if (poster is { IsCurrent: false })
                return PhotoStatus(SavedPhotoPoster.Probe(ProfileDirectory, original.Sha256) == null
                    ? PhotoHashSearchStatus.NoPoster : PhotoHashSearchStatus.Indexing, generation) with { VideoPosters = rank.Coverage };
            bool incomplete = rank.Indexed + rank.Skipped < rank.Eligible || rank.HasPendingPoster || !frame.Complete;
            if (incomplete && !store.Full) WakePhotoLibrary();
            return new(incomplete ? PhotoHashSearchStatus.Indexing : PhotoHashSearchStatus.Ready,
                generation, matches.AsReadOnly(), rank.Indexed, rank.Eligible, rank.Coverage, rank.Skipped);
        }
        catch (FileNotFoundException)
        {
            CheckPhotoCurrent(generation, token);
            return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
        }
        catch (Exception error) when (PhotoReadFailure(error))
        {
            CheckPhotoCurrent(generation, token);
            _logger.Debug(error, "The photo hash search could not complete.");
            WakePhotoLibrary();
            return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
        }
    }

    private sealed record PhotoRanking(List<RankedPhoto> Matches, int Indexed, int Eligible, int Skipped,
        VideoPosterCoverage? Coverage, bool HasPendingPoster);

    private PhotoRanking RankCandidates(PhotoLibraryProjection index, PerceptualHashStore store, PhotoLibraryOccurrence origin,
        PhotoHashKey originKey, ulong? sourceHash, (int, PhotoHashKey)? after, Config.PhotoHashOptions options,
        bool probePosters, CancellationToken token)
    {
        var best = new PhotoHashTopMatches<RankedPhoto>(sourceHash.GetValueOrDefault(), options.Distance, options.MaxResults, after);
        int eligible = 0, indexed = 0, skipped = 0, withPoster = 0, withoutPoster = 0, indexedPosters = 0;
        bool pendingPoster = false;
        using var lookup = store.OpenLookup();
        if (sourceHash.HasValue)
        {
            Scan(video: false);
            if (after == null)
            {
                int projectionSkipped = index.CountSkippedPhotos(origin.Row, token);
                eligible += projectionSkipped;
                skipped += projectionSkipped;
            }
        }
        if (options.VideoPostersEnabled) Scan(video: true);
        return new(best.Ordered(), indexed, eligible, skipped, options.VideoPostersEnabled ? new(indexedPosters, withPoster, withoutPoster) : null, pendingPoster);

        void Scan(bool video)
        {
            using var photos = video ? null : store.ReadPhotos(options.CandidateBatchSize, token).GetEnumerator();
            bool moreHashes = photos?.MoveNext() == true;
            PhotoHashKey cursor = new("", 0);
            long exclude = video ? 0 : origin.Row; // Include the source video in coverage.
            while (true)
            {
                var groups = index.ReadGroups(video, cursor, exclude, options.CandidateBatchSize, token);
                if (groups.Count == 0) return;
                cursor = groups[^1].Key;
                foreach (var (original, count) in groups)
                {
                    token.ThrowIfCancellationRequested();
                    SavedPhotoPoster? poster = video ? ProbePhotoPoster(original, probePosters) : null;
                    if (video)
                    {
                        if (poster == null) { withoutPoster++; continue; }
                        withPoster++;
                        if (poster.Identity.Size > options.MaxFileBytes) continue;
                    }

                    PhotoInput input = new(original, poster);
                    PhotoHashKey? key = FindPhotoKey(index, input);
                    if (key is { } skippedKey && _photoSkipped.Contains(skippedKey))
                    {
                        if (!video)
                        {
                            eligible++;
                            skipped++;
                        }
                        continue;
                    }
                    ulong hash = 0;
                    bool hasHash;
                    if (photos != null)
                    {
                        while (moreHashes && photos.Current.Key.CompareTo(original) < 0) moreHashes = photos.MoveNext();
                        hasHash = moreHashes && photos.Current.Key == original;
                        if (hasHash) hash = photos.Current.Hash;
                    }
                    else hasHash = key is { } known && lookup.TryGet(known, out hash);
                    int occurrences = count;
                    if (video)
                    {
                        if (hasHash) indexedPosters++;
                        if (origin.Entry.Kind == SavedMediaKind.Video && original == originKey) occurrences--;
                        if (occurrences > 0 && !hasHash) pendingPoster = true;
                    }
                    else
                    {
                        eligible++;
                        if (hasHash) indexed++;
                        else if (_photoUnreadable.Contains(original)) skipped++;
                    }

                    if (!hasHash || occurrences == 0 || !sourceHash.HasValue) continue;
                    var rankedKey = key!.Value;
                    best.Add(rankedKey, hash, (input, rankedKey, occurrences), static (candidate, distance) =>
                        new(candidate.input, candidate.rankedKey, distance, candidate.occurrences));
                }
            }
        }
    }

    private async Task<MediaLibraryEntry?> VerifyRankedPhotoAsync(PhotoFrame frame, long exclude, RankedPhoto match,
        Config.PhotoHashOptions options, PerceptualHashStore store, long generation, CancellationToken token)
    {
        long after = 0;
        while (true)
        {
            var siblings = frame.Index.ReadSiblings(match.Input.Original, match.Input.Poster != null,
                after, exclude, options.CandidateBatchSize, token);
            if (siblings.Count == 0) return null;
            after = siblings[^1].Row;
            foreach (var occurrence in siblings)
                if (await VerifyPhotoAsync(frame, occurrence, match.Input, options, store, decode: false,
                    background: false, generation, token).ConfigureAwait(false) == PhotoVerifyOutcome.Verified) return occurrence.Entry;
        }
    }

    private void CheckPhotoFrameContent(PhotoFrame frame, long generation, CancellationToken token)
    {
        CheckPhotoCurrent(generation, token);
        if (frame.Content != ReadPhotoContentStamp())
        {
            // An external write or a publication not yet delivered to our observer. Do not
            // return the old rank's counts even if every displayed match individually verifies.
            bool revoked;
            lock (_photoSync)
            {
                revoked = generation == PhotoHashContentGeneration;
                if (revoked) RevokePhotoHashLocked();
            }
            if (revoked) SignalPhotoHashRevoked();
        }
        CheckPhotoCurrent(generation, token);
    }

    private static bool IsPhotoBooruOccurrence(MediaLibraryEntry entry) =>
        entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread);

    internal bool AllowsCurrentPhotoBooruOccurrence(MediaLibraryEntry entry)
    {
        BooruCatalogSnapshot? catalog = ReadBooruCatalog();
        return new MediaContentBoundary(catalog?.PresentationFilter, () => catalog).Allows(entry)
            && entry.BooruIdentity is { } post && catalog?.TryGetPost(post) is { } current
            && current.LocalAssetId == entry.AssetId && BooruMediaProjection.DirectoryOf(current) == entry.Directory;
    }

    private sealed class PhotoOriginalNotAdmittedException() : UnauthorizedAccessException("Photo occurrence is not admitted.");

    private enum PhotoVerifyOutcome { Verified, PermanentFailure, TransientFailure }

    private void RememberPhotoFailure((string Path, string Manifest, PhotoHashKey Key) failureKey, PhotoFileState state,
        string fileLabel, string reason)
    {
        if (_photoFailures.Remember(failureKey, state))
            _logger.Information("Skipping photo hash for {File} ({Reason}).", fileLabel, reason);
    }

    private async Task<PhotoVerifyOutcome> VerifyPhotoAsync(PhotoFrame frame, PhotoLibraryOccurrence occurrence, PhotoInput input, Config.PhotoHashOptions options,
        PerceptualHashStore store, bool decode, bool background, long generation, CancellationToken token,
        Action<(PhotoHashKey Key, ulong Hash)>? collect = null)
    {
        MediaLibraryEntry entry = occurrence.Entry;
        string expectedGeneration = occurrence.Generation;
        PhotoHashKey key = input.Original;
        bool booru = IsPhotoBooruOccurrence(entry);
        bool ManifestMatches(MediaAssetSnapshot manifest)
        {
            if (manifest.Generation == expectedGeneration) return true;
            InvalidatePhotoManifests(frame.ManifestRevision);
            return false;
        }
        bool Allowed()
        {
            CheckPhotoCurrent(generation, token);
            if (booru && !AllowsCurrentPhotoBooruOccurrence(entry)) return false;
            CheckPhotoCurrent(generation, token);
            return true;
        }
        var reserve = (int bytes, CancellationToken cancellation) => ReservePhotoReadAsync(bytes, background, cancellation);
        Func<CancellationToken, Task>? afterPixelAdmission = background && AfterBackgroundPhotoPixelAdmissionForTests is { } afterAdmission
            ? cancellation => afterAdmission(entry, cancellation) : null;
        FileStream GuardOpen(Func<FileStream> open) => GuardFile(open, poster: false);
        FileStream GuardFile(Func<FileStream> open, bool poster)
        {
            if (!booru && !poster) return OpenCurrentPhotoFile(open, generation, token);
            // Catalog/profile writes share this lease monitor. Refuse rather than queue a possibly stale
            // open behind a writer. This section does not include hashing or any native decode.
            if (!_profileLease.TryRunExclusive(() =>
            {
                if (!Allowed()) throw new PhotoOriginalNotAdmittedException();
                if (poster) _profileLease.EnsureDirectoryIdentity();
                return OpenCurrentPhotoFile(open, generation, token);
            }, out FileStream allowed)) throw new PhotoOriginalNotAdmittedException();
            return allowed;
        }
        FileStream GuardOriginalOpen(Func<FileStream> open)
        {
            FileStream file = GuardOpen(open);
            try { PhotoOriginalOpenedForTests?.Invoke(entry); return file; }
            catch { file.Dispose(); throw; }
        }
        ulong? hash = null;
        string? skipReason = null;
        string? assetPath = null;
        bool attemptedDecode = false;
        try
        {
            if (!Allowed()) return PhotoVerifyOutcome.TransientFailure;
            MediaAssetSnapshot manifest = await ReadPhotoManifestAsync(entry.Directory!, GuardOpen, background, token).ConfigureAwait(false);
            if (!Allowed() || !ManifestMatches(manifest) || AssetOf(manifest, entry, key) is not { } asset)
                return PhotoVerifyOutcome.TransientFailure;
            assetPath = asset.Path;
            if (BeforePhotoOriginalForTests is { } beforeOriginal)
            {
                await beforeOriginal(entry, token).ConfigureAwait(false);
                if (!Allowed()) return PhotoVerifyOutcome.TransientFailure;
            }
            PhotoFileState state = PhotoFileState.Read(asset.Path);
            var failureKey = (asset.Path, expectedGeneration, key);
            if (background && _photoFailures.Contains(failureKey, state)) return PhotoVerifyOutcome.PermanentFailure;
            if (state.NeedsRecall || state.Identity is not { } before || before.Size != key.Length)
            {
                if (background)
                {
                    string reason = state.NeedsRecall ? "needs-recall"
                        : state.Identity == null ? "file-missing"
                        : $"size-mismatch({state.Identity.Value.Size}!={key.Length})";
                    RememberPhotoFailure(failureKey, state, entry.Name ?? Path.GetFileName(asset.Path), reason);
                }
                return PhotoVerifyOutcome.PermanentFailure;
            }
            if (!decode && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && _photoVerified.IsVerified(asset.Path, before, key.Sha256))
                manifest.RequireReadableOriginal(asset.Path);
            else
            {
                try
                {
                    await using Stream verified = await manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _photoVerified, reserve, GuardOriginalOpen, token)
                        .ConfigureAwait(false);
                    if (verified is not FileStream file || RegularProfileFile.TryGetIdentity(file) != before)
                        return PhotoVerifyOutcome.TransientFailure;
                    if (decode && input.Poster == null)
                    {
                        using BudgetedMediaReadStream image = new(verified, reserve, token, nativeCallbacks: true,
                            lane: MediaReadLane.FolderAndPhotoHash);
                        PhotoHashDecodeResult decoded = await PhotoHashDecoder.DecodeWithReasonAsync(image, options.MaxPixels, options.DecodeBytes, AcquirePixels, token, afterPixelAdmission, foreground: !background)
                            .ConfigureAwait(false);
                        hash = decoded.Hash;
                        skipReason = decoded.SkipReason;
                        image.CheckRead();
                        attemptedDecode = true;
                    }
                    if (RegularProfileFile.TryGetIdentity(file) != before) return PhotoVerifyOutcome.TransientFailure;
                }
                catch (InvalidDataException) when (background)
                {
                    CheckPhotoCurrent(generation, token);
                    if (PhotoFileState.Read(asset.Path) == state)
                    {
                        RememberPhotoFailure(failureKey, state, entry.Name ?? Path.GetFileName(asset.Path), "checksum-mismatch");
                        return PhotoVerifyOutcome.PermanentFailure;
                    }
                    return PhotoVerifyOutcome.TransientFailure;
                }
            }
            if (!Allowed()) return PhotoVerifyOutcome.TransientFailure;
            if (input.Poster is { } poster)
            {
                // Open only the already published file, under the same current-video guard as the original.
                if (BeforePhotoPosterForTests is { } beforePoster)
                    await beforePoster(entry, token).ConfigureAwait(false);
                using FileStream file = GuardFile(poster.Open, poster: true);
                PhotoPosterOpenedForTests?.Invoke(entry);
                if (decode)
                {
                    using IDisposable? buffer = await _photoPosterBuffer.AcquireWithinBudgetAsync(poster.Identity.Size, token).ConfigureAwait(false);
                    if (buffer == null) return PhotoVerifyOutcome.TransientFailure;
                    byte[] png = await poster.ReadAsync(file, reserve, token).ConfigureAwait(false);
                    if (!Allowed()) return PhotoVerifyOutcome.TransientFailure;
                    key = key with { PosterSha256 = Convert.ToHexStringLower(SHA256.HashData(png)) };
                    if (!store.Full && !store.TryGet(key, out _) && !_photoSkipped.Contains(key))
                    {
                        attemptedDecode = true;
                        if (VideoPosterCache.ValidStored(png))
                        {
                            // The immutable bytes have already been charged once at the file read.
                            using MemoryStream memory = new(png, writable: false);
                            using BudgetedMediaReadStream image = new(memory, static (_, _) => Task.CompletedTask, token, nativeCallbacks: true);
                            PhotoHashDecodeResult decoded = await PhotoHashDecoder.DecodeWithReasonAsync(image, options.MaxPixels, options.DecodeBytes, AcquirePixels, token, afterPixelAdmission, foreground: !background)
                                .ConfigureAwait(false);
                            hash = decoded.Hash;
                            skipReason = decoded.SkipReason;
                            image.CheckRead();
                        }
                        else skipReason = "invalid-poster";
                    }
                }
                if (RegularProfileFile.TryGetIdentity(file) != poster.Identity) return PhotoVerifyOutcome.TransientFailure;
            }
            if (!Allowed()) return PhotoVerifyOutcome.TransientFailure;
            manifest.RequireReadableOriginal(asset.Path);
            MediaAssetSnapshot after = await ReadPhotoManifestAsync(entry.Directory!, GuardOpen, background, token).ConfigureAwait(false);
            if (!Allowed() || !ManifestMatches(after) || AssetOf(after, entry, input.Original)?.Path != asset.Path
                || RegularProfileFile.TryGetIdentity(asset.Path) != before || input.Poster is { IsCurrent: false })
                return PhotoVerifyOutcome.TransientFailure;
            if (!decode) return PhotoVerifyOutcome.Verified;
        }
        catch (Exception error) when (PhotoReadFailure(error))
        {
            CheckPhotoCurrent(generation, token);
            if (background)
                _logger.Debug(error, "Deferring photo hash for {File} after transient read error.",
                    entry.Name ?? Path.GetFileName(assetPath ?? string.Empty));
            return PhotoVerifyOutcome.TransientFailure;
        }

        if (!Allowed()) return PhotoVerifyOutcome.TransientFailure;
        CheckPhotoCurrent(generation, token);
        if (hash is { } value)
        {
            if (input.Poster is { } publishing)
            {
                // Commit video posters under the current occurrence and cache-file checks.
                if (!await CommitPhotoHashesAsync(store, [(key, value)], generation, token,
                    () => Allowed() && publishing.IsCurrent).ConfigureAwait(false)) return PhotoVerifyOutcome.TransientFailure;
            }
            else if (collect != null) collect((key, value));
            else await CommitPhotoHashesAsync(store, [(key, value)], generation, token).ConfigureAwait(false);
        }
        else if (attemptedDecode)
        {
            bool added;
            lock (_photoSync)
            {
                CheckPhotoCurrent(generation, token);
                added = _photoSkipped.TryAdd(key);
                _photoUnreadable.Remove(key);
                if (added) Interlocked.Increment(ref _photoIndexRevision);
            }
            if (added)
                _logger.Information("Skipping photo hash for {File} ({Reason}).",
                    entry.Name ?? Path.GetFileName(assetPath ?? string.Empty), skipReason ?? "unsupported");
        }
        if (input.Poster is { } saved && key.PosterSha256 is { } sha)
        {
            frame.Index.RememberPoster(saved.FilePath, saved.Identity, sha);
            lock (_photoSync)
            {
                CheckPhotoCurrent(generation, token);
                _posterVerified.Remember(saved.FilePath, saved.Identity, sha);
            }
        }
        return PhotoVerifyOutcome.Verified;

        Task<IDisposable> AcquirePixels(long bytes, CancellationToken cancellation)
        {
            var admission = _photoPixels.AcquireAsync(bytes, cancellation);
            if (!background) PhotoForegroundPixelAdmissionForTests?.Invoke(admission.IsCompleted);
            return admission;
        }
    }

    private async Task<bool> CommitPhotoHashesAsync(PerceptualHashStore store, IReadOnlyList<(PhotoHashKey Key, ulong Hash)> batch,
        long generation, CancellationToken token, Func<bool>? stillCurrent = null)
    {
        await _photoWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CheckPhotoCurrent(generation, token);
            if (!ReferenceEquals(store, _photoStore)) return false;
            using var admission = _profileLease.Admission.EnterOrdinaryWriter(token);
            _profileLease.EnsureDirectoryIdentity();
            CheckPhotoCurrent(generation, token);
            if (stillCurrent?.Invoke() == false) return false;
            store.RememberBatch(batch);
            lock (_photoSync)
                foreach (var (committedKey, _) in batch) _photoUnreadable.Remove(committedKey);
            Interlocked.Increment(ref _photoIndexRevision);
            return true;
        }
        finally { _photoWork.Release(); }
    }

    private FileStream OpenCurrentPhotoFile(Func<FileStream> open, long generation, CancellationToken token)
    {
        lock (_photoSync)
        {
            CheckPhotoCurrent(generation, token);
            return open();
        }
    }

    private static MediaAssetReference? AssetOf(MediaAssetSnapshot manifest, MediaLibraryEntry entry, PhotoHashKey key) =>
        manifest.Status == MediaManifestStatus.Available && manifest.FindById(entry.AssetId!) is { IsCurrent: true, PreviewOnly: false, Variant: "original" } asset
            && asset.Length == key.Length && string.Equals(asset.Sha256, key.Sha256, StringComparison.OrdinalIgnoreCase) ? asset : null;

    private void CheckPhotoCurrent(long generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (generation != PhotoHashContentGeneration || !PhotoHashReady) throw new OperationCanceledException(token);
    }

    private static bool PhotoReadFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or InvalidOperationException;
}
