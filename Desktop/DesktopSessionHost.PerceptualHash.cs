using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    private readonly VerifiedFileMemo _photoVerified = new(capacity: 131_072);
    // Keep outstanding leases charged to the same budget when photo settings change.
    private readonly PixelDecodeAdmission _photoPixels = new(1);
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
    private long _photoStarted;
    private long _photoActivity;
    private bool _photoDropStore;
    private bool _photoDropViews;
    private bool _photoStopped;
    private Task? _photoWorker;
    // The loop creates and disposes each pass' token; this reference is only for preemption.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Non-owning reference to the using scope of the running pass.")]
    private CancellationTokenSource? _photoPass;
    private Booru.BooruWorkspaceContent? _photoContent;
    private BooruCatalogStore? _photoCatalog;

    // Frame/store replacement is serialized by _photoWork. Failure history is worker-owned.
    private MediaLibrarySnapshot? _photoSnapshot;
    private PhotoLibraryView? _photoLibraryView;
    private PerceptualHashStore? _photoStore;
    private int _photoStoreMiB;
    private ImmutableHashSet<PhotoHashKey> _photoSkipped = ImmutableHashSet<PhotoHashKey>.Empty;
    private (int Pixels, int DecodeMiB) _photoSkipPolicy;
    private readonly PhotoManifestViews _photoManifests = new();
    private VerifiedPhotoFailures _photoFailures = new();

    internal long PhotoHashContentGeneration => Interlocked.Read(ref _photoGeneration);

    /// <summary>Invalidation on an arbitrary thread; never grants permission to display or open an occurrence.</summary>
    internal event Action? PhotoHashContentChanged;

    internal Func<MediaLibraryEntry, CancellationToken, Task>? BeforePhotoOriginalForTests { get; set; }
    internal Action<MediaLibraryEntry>? PhotoOriginalOpenedForTests { get; set; }
    internal Action<int>? PhotoReadReservedForTests { get; set; }
    internal Func<MediaLibraryEntry, CancellationToken, Task>? AfterBackgroundPhotoPixelAdmissionForTests { get; set; }
    internal Action<bool>? PhotoForegroundPixelAdmissionForTests { get; set; }
    internal Action? PhotoSnapshotBuildingForTests { get; set; }
    internal Func<CancellationToken, Task>? BeforePhotoSnapshotBuildForTests { get; set; }
    internal Action? PhotoManifestParsingForTests { get; set; }
    internal Action? PhotoBackgroundPassFinishedForTests { get; set; }
    internal Action<bool>? PhotoCachesDroppedForTests { get; set; }

    internal Task<PhotoHashSearchResult> FindSimilarPhotosAsync(MediaLibraryEntry source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QueuePhotoSearch(PhotoHashOccurrence.Of(source), token);
    }

    internal Task<PhotoHashSearchResult> FindSimilarPhotosAsync(GalleryEntry source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QueuePhotoSearch(PhotoHashOccurrence.Of(source), token);
    }

    private static PhotoHashSearchResult PhotoStatus(PhotoHashSearchStatus status, long generation) => new(status, generation, [], 0, 0);

    private void ApplyPhotoHashSettings(Config config)
    {
        // The folder hasher also uses this bucket. Go through its setter if alive so it wakes on rate changes.
        lock (_folderSourceSync)
        {
            if (_folderSourceHasher is { } folder) folder.BackgroundReadMiBPerMinute = config.FolderSourceHashReadMiBPerMinute;
            else _localMediaReads.MiBPerMinute = config.FolderSourceHashReadMiBPerMinute;
        }
        bool changed;
        lock (_photoSync)
        {
            Config.PhotoHashOptions options = config.GetPhotoHashOptions();
            changed = _photoOptions != options;
            _photoOptions = options;
            if (changed)
            {
                _photoDropStore |= !options.Enabled;
                RevokePhotoHashLocked();
                _photoPixels.BudgetBytes = options.DecodeBytes;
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
            if (!_photoOptions.Enabled || _photoWorker != null) return;
        }
        // Loading the workspace content may take the profile lease. Never take that lock under the photo gate.
        Booru.BooruWorkspaceContent content = LocalMediaContent;
        BooruCatalogStore? catalog = LocalMediaCatalog;
        lock (_photoSync)
        {
            if (_photoStopped || State != DesktopSessionState.Ready || !_photoOptions.Enabled || _photoWorker != null) return;
            _photoContent = content;
            _photoContent.Changed += InvalidatePhotoHashContent;
            _photoCatalog = catalog;
            if (_photoCatalog is not null)
            {
                _photoCatalog.LocalRatingChanged += InvalidatePhotoHashContent;
                _photoCatalog.ObservedPageStarted += InvalidatePhotoHashContent;
                _photoCatalog.ObservedPageFinished += WakePhotoLibrary;
            }
            FolderSourcesChanged += WakePhotoLibrary;
            _downloadQueue.MediaManifestPublished += InvalidatePhotoManifests;
            _photoWorker = Task.Run(() => RunPhotoWorkerAsync(_startupCancellation.Token));
        }
    }

    private void InvalidatePhotoHashContent()
    {
        lock (_photoSync) RevokePhotoHashLocked();
        SignalPhotoHashRevoked();
    }

    private void DeferPhotoBackground(bool wake = false)
    {
        lock (_photoSync)
        {
            _ = _photoPass?.CancelAsync();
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
            if (_photoDropViews || _backgroundWork.DeferBackgroundWork) _ = _photoPass?.CancelAsync();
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
            WakePhotoLocked();
        }
    }

    private void RevokePhotoHashLocked()
    {
        Interlocked.Increment(ref _photoGeneration);
        _photoLibraryRevision++;
        _photoPreparation = null;
        Volatile.Write(ref _photoLibraryView, null);
        _ = _photoPass?.CancelAsync();
        foreach (CancellationTokenSource source in _photoSearchTokens) _ = source.CancelAsync();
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
        lock (_photoSync)
        {
            _photoStopped = true;
            if (_photoContent != null) _photoContent.Changed -= InvalidatePhotoHashContent;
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
        SignalPhotoHashRevoked();
        await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _photoWork.Dispose();
        _photoRead.Dispose();
        _photoWake.Dispose();
        DropPhotoCaches(dropStore: true);
    }

    private bool PhotoHashReady => State == DesktopSessionState.Ready && _profileLease.Admission.Phase == ProfileAdmissionPhase.Ready;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The queued task owns the linked source until its finally removes it from the invalidation set and disposes it.")]
    private Task<PhotoHashSearchResult> QueuePhotoSearch(PhotoHashOccurrence source, CancellationToken token)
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
                    try { return await SearchPhotosAsync(source, options, generation, linked.Token).ConfigureAwait(false); }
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
                try { return await AcquirePhotoReadStateAsync(options, generation, background: false, lifetime.Token).ConfigureAwait(false); }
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
            using var changes = WatchPhotoLibraryInputs();
            using Process process = Process.GetCurrentProcess();
            PhotoCpuGovernor cpu = new(process);
            long attempted = -1;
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
                        if (attempted != revision)
                        {
                            TimeSpan startup = TimeSpan.FromSeconds(options.StartupSeconds) - Stopwatch.GetElapsedTime(_photoStarted);
                            TimeSpan idle = PhotoIdleRemaining;
                            delay = startup > idle ? startup : idle;
                            if (delay <= TimeSpan.Zero) _photoPass = pass = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                        }
                        else delay = TimeSpan.FromMinutes(1); // reconcile unannounced external manifest edits while idle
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
                    try
                    {
                        await BuildPhotoPassAsync(options, generation, cpu, pass.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) when (PhotoReadFailure(error))
                    { _logger.Debug(error, "The photo hash index pass could not complete."); }
                    finally { lock (_photoSync) _photoPass = null; }
                    if (!pass.IsCancellationRequested)
                    {
                        attempted = revision;
                        PhotoBackgroundPassFinishedForTests?.Invoke();
                    }
                    continue;
                }
                if (!await _photoWake.WaitAsync(delay, lifetime).ConfigureAwait(false) && attempted == revision
                    && !PhotoBackgroundDeferred && Volatile.Read(ref _photoLibraryView) is { } view
                    && !SamePhotoManifests(view.Manifests, lifetime))
                    InvalidatePhotoManifests(view.Frame.ManifestRevision);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private bool PhotoBackgroundParked => _backgroundWork.DeferBackgroundWork || FolderHashingPaused;
    private TimeSpan PhotoIdleRemaining => FolderSources.FolderSourceHasher.IdleDelay
        - Stopwatch.GetElapsedTime(Interlocked.Read(ref _photoActivity));
    private bool PhotoBackgroundDeferred => PhotoBackgroundParked || PhotoIdleRemaining > TimeSpan.Zero;

    private void DropPhotoCaches(bool dropStore)
    {
        _photoSnapshot = null;
        Volatile.Write(ref _photoLibraryView, null);
        _photoManifests.Clear();
        _photoVerified.Clear();
        if (dropStore)
        {
            _photoStore = null;
            _photoStoreMiB = 0;
            lock (_photoSync) Volatile.Write(ref _photoSkipped, ImmutableHashSet<PhotoHashKey>.Empty);
            _photoFailures = new();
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

        internal void Remember((string, string, PhotoHashKey) key, PhotoFileState state)
        {
            lock (_gate)
            {
                if (!_entries.ContainsKey(key))
                {
                    if (_entries.Count >= _capacity) _entries.Remove(_order.Dequeue());
                    _order.Enqueue(key);
                }
                _entries[key] = state;
            }
        }

        // Only called outside a parallel page, under _photoWork.
        private void Clear()
        {
            _entries.Clear();
            _order.Clear();
        }
    }

    private async Task BuildPhotoPassAsync(Config.PhotoHashOptions options, long generation, PhotoCpuGovernor cpu, CancellationToken token)
    {
        await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, token).ConfigureAwait(false);
        var (store, frame) = await AcquirePhotoReadStateAsync(options, generation, background: true, token).ConfigureAwait(false);
        if (store == null || frame == null) return;
        _photoFailures.Configure(generation, options.FailureEntries);
        // Candidate pages, not an unbounded job queue. A failed/replaced occurrence doesn't
        // disqualify alternatives: only a verified key or a confirmed unsupported decode does.
        foreach (MediaLibraryEntry[] page in frame.Snapshot.Entries.Chunk(options.BatchSize))
        {
            token.ThrowIfCancellationRequested();
            if (store.Full) break;
            var groups = EnumeratePhotoGroups(page, frame, options, token);
            ConcurrentQueue<(PhotoHashKey Key, ulong Hash)> pending = new();
            try
            {
                await Parallel.ForEachAsync(groups, new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = token },
                    async (pair, cancel) =>
                {
                    if (store.Hashes.ContainsKey(pair.Key) || Volatile.Read(ref _photoSkipped).Contains(pair.Key)) return;
                    await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, cancel).ConfigureAwait(false);
                    foreach (MediaLibraryEntry occurrence in pair.Value.Entries)
                        if (await VerifyPhotoAsync(frame, occurrence, pair.Key, options, store,
                            decode: true, background: true, generation, cancel, pending.Enqueue).ConfigureAwait(false)) break;
                }).ConfigureAwait(false);
            }
            finally
            {
                // An idle-policy preemption can keep already verified work, but never
                // write an obsolete content generation or extend shutdown admission.
                if (!pending.IsEmpty && generation == PhotoHashContentGeneration && PhotoHashReady
                    && !_startupCancellation.IsCancellationRequested)
                    await CommitPhotoHashesAsync(store, pending.ToArray(), generation, _startupCancellation.Token).ConfigureAwait(false);
            }
        }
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

    private async Task ReservePhotoReadAsync(int bytes, bool background, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (background && PhotoBackgroundDeferred)
                await Task.Delay(TimeSpan.FromMilliseconds(200), token).ConfigureAwait(false);
            else if (_localMediaReads.TryTake(bytes, out TimeSpan delay))
            {
                PhotoReadReservedForTests?.Invoke(bytes);
                return;
            }
            else await Task.Delay(delay <= TimeSpan.FromMilliseconds(200) ? delay : TimeSpan.FromMilliseconds(200), token).ConfigureAwait(false);
        }
    }

    private PerceptualHashStore? LoadPhotoStore(Config.PhotoHashOptions options, CancellationToken token)
    {
        if (_photoSkipPolicy != (options.Megapixels, options.DecodeMiB))
        {
            lock (_photoSync) Volatile.Write(ref _photoSkipped, ImmutableHashSet<PhotoHashKey>.Empty);
            _photoSkipPolicy = (options.Megapixels, options.DecodeMiB);
        }
        if (_photoStoreMiB == options.CacheMiB) return _photoStore;
        using var admission = _profileLease.Admission.EnterOrdinaryWriter(token);
        _profileLease.EnsureDirectoryIdentity();
        PerceptualHashStore candidate = new(ProfileDirectory, options.CacheMiB);
        _photoStore = candidate.Initialize(token) ? candidate : null;
        _photoStoreMiB = options.CacheMiB;
        return _photoStore;
    }

    private async Task<(PerceptualHashStore?, PhotoFrame?)> AcquirePhotoReadStateAsync(Config.PhotoHashOptions options,
        long generation, bool background, CancellationToken token)
    {
        await _photoWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CheckPhotoCurrent(generation, token);
            PerceptualHashStore? store = LoadPhotoStore(options, token);
            if (store == null || background && store.Full) return (store, null);
            var published = TryReadPublishedPhotos(generation, token);
            return (store, published?.Frame ?? await BuildPhotoFrameAsync(store, options, generation, token).ConfigureAwait(false));
        }
        finally { _photoWork.Release(); }
    }

    private sealed record PhotoFrame(MediaLibrarySnapshot Snapshot, MediaContentBoundary Boundary, Dictionary<string, string?> Generations,
        PhotoHashReadView Index, long ManifestRevision, PhotoContentStamp Content);

    private sealed record PhotoLibraryView(long Generation, RegularProfileFileIdentity?[] Inputs, PerceptualHashStore Store,
        PhotoFrame Frame, MediaLibraryManifestState[] Manifests, long BuiltAt);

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
            watcher.Changed += (_, _) => WakePhotoLibrary();
            watcher.Created += (_, _) => WakePhotoLibrary();
            watcher.Deleted += (_, _) => WakePhotoLibrary();
            watcher.Renamed += (_, _) => WakePhotoLibrary();
            watcher.Error += (_, error) =>
            {
                _logger.Debug(error.GetException(), "A photo library change notification was lost.");
                WakePhotoLibrary();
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

    private static bool SamePhotoManifests(MediaLibraryManifestState[] states, CancellationToken token)
    {
        foreach (MediaLibraryManifestState state in states)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(state.Directory, MediaStore.ManifestFileName);
            if (state.Identity is { } identity)
            {
                if (PhotoManifestViews.Probe(path) != identity) return false;
            }
            else if (state.Generation != null || !PhotoManifestViews.IsMissing(path)
                || !PhotoManifestViews.IsMissing(Path.Combine(state.Directory, MediaStore.LegacyManifestFileName))) return false;
        }
        return true;
    }

    private PhotoLibraryView? TryReadPublishedPhotos(long generation, CancellationToken token)
    {
        CheckPhotoCurrent(generation, token);
        PhotoLibraryView? view = Volatile.Read(ref _photoLibraryView);
        if (view == null || view.Generation != generation || view.Frame.ManifestRevision != Interlocked.Read(ref _photoManifestRevision)
            || !view.Frame.Snapshot.Complete && Stopwatch.GetElapsedTime(view.BuiltAt) >= TimeSpan.FromSeconds(5)
            || view.Frame.Content != ReadPhotoContentStamp() || ReadPhotoLibraryInputs() is not { } inputs
            || !view.Inputs.SequenceEqual(inputs)) return null;
        CheckPhotoCurrent(generation, token);
        return view;
    }

    private async Task<PhotoFrame> BuildPhotoFrameAsync(PerceptualHashStore store, Config.PhotoHashOptions options,
        long generation, CancellationToken token)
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
            return ReadPhotoManifestAsync(directory, open => OpenCurrentPhotoFile(open, generation, cancellation), cancellation);
        }
        PhotoSnapshotBuildingForTests?.Invoke();
        if (BeforePhotoSnapshotBuildForTests is { } beforeBuild) await beforeBuild(token).ConfigureAwait(false);
        MediaManifestCache manifests = new(Open, token, identity: true, profileDirectory: ProfileDirectory);
        MediaLibrarySnapshot snapshot = await MediaLibraryIndexBuilder.BuildAsync(OpenArchiveReaderAsync, manifests, _photoSnapshot,
            cancellationToken: token, readBooruCatalog: () => catalog.Value, readImportCatalog: ReadManualImportCatalog,
            readFolderSources: ReadFolderSources, mayRead: thread => { CheckPhotoCurrent(generation, token); return boundary.Allows(thread); })
            .ConfigureAwait(false);
        CheckPhotoCurrent(generation, token);
        _photoSnapshot = snapshot;
        MediaLibraryManifestState[] states = snapshot.Threads.SelectMany(thread => thread.Manifests).Concat(snapshot.ProviderManifests).ToArray();
        Dictionary<string, string?> generations = new(StringComparer.Ordinal);
        foreach (MediaLibraryManifestState manifest in states)
            if (!generations.TryAdd(manifest.Directory, manifest.Generation) && generations[manifest.Directory] != manifest.Generation)
                generations[manifest.Directory] = null;
        PhotoHashReadView index = new(snapshot.Entries, options.MaxFileBytes,
            entry => GenerationOf(generations, entry) != null && boundary.Allows(entry), token);
        CheckPhotoCurrent(generation, token);
        var frame = new PhotoFrame(snapshot, boundary, generations, index, manifestRevision, content);
        var after = inputs != null ? ReadPhotoLibraryInputs() : null;
        Volatile.Write(ref _photoLibraryView, after != null && inputs!.SequenceEqual(after) && content == ReadPhotoContentStamp()
            && manifestRevision == Interlocked.Read(ref _photoManifestRevision)
            ? new(generation, after, store, frame, states, Stopwatch.GetTimestamp()) : null);
        return frame;
    }

    private Task<MediaAssetSnapshot> ReadPhotoManifestAsync(string directory, Func<Func<FileStream>, FileStream> guard, CancellationToken token) =>
        _photoManifests.ReadAsync(directory, ProfileDirectory, guard, PhotoManifestParsingForTests, token);

    private sealed class PhotoGroup(MediaLibraryEntry first)
    {
        private List<MediaLibraryEntry>? _others;
        internal MediaLibraryEntry First { get; } = first;
        internal IEnumerable<MediaLibraryEntry> Entries
        {
            get
            {
                yield return First;
                if (_others != null) foreach (MediaLibraryEntry entry in _others) yield return entry;
            }
        }
        internal void Add(MediaLibraryEntry entry) => (_others ??= []).Add(entry);
    }

    private static Dictionary<PhotoHashKey, PhotoGroup> EnumeratePhotoGroups(IEnumerable<MediaLibraryEntry> entries, PhotoFrame frame,
        Config.PhotoHashOptions options, CancellationToken token)
    {
        Dictionary<PhotoHashKey, PhotoGroup> groups = new();
        foreach (MediaLibraryEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (PhotoHashKey.Of(entry, options.MaxFileBytes) is not { } key || !frame.Boundary.Allows(entry)
                || GenerationOf(frame.Generations, entry) == null) continue;
            if (groups.TryGetValue(key, out PhotoGroup? group)) group.Add(entry);
            else groups.Add(key, new(entry));
        }
        return groups;
    }

    private async Task<PhotoHashSearchResult> SearchPhotosAsync(PhotoHashOccurrence source, Config.PhotoHashOptions options,
        long generation, CancellationToken token)
    {
        try
        {
            CheckPhotoCurrent(generation, token);
            if (source.Sha == null || BooruMediaIdentity.IsBooruThread(source.Thread) && !ReadLocalMediaBoundary().Allows(source.Thread))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            // Stable reads do not wait for the indexer's next SQLite transaction or a cold build.
            var published = TryReadPublishedPhotos(generation, token);
            var (store, frame) = published != null ? (published.Store, published.Frame)
                : await PrepareForegroundPhotos(options, generation, token).WaitAsync(token).ConfigureAwait(false);
            if (store == null || frame == null)
                return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            CheckPhotoFrameContent(frame, generation, token);
            if (!frame.Index.TryGetSource(source, out var found) || Volatile.Read(ref _photoSkipped).Contains(found.Key))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            var (origin, key) = found;
            if (store.Full && !store.Hashes.ContainsKey(key))
                return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            if (!await VerifyPhotoAsync(frame, origin, key, options, store,
                decode: !store.Hashes.ContainsKey(key), background: false, generation, token).ConfigureAwait(false))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            var hashes = store.Hashes;
            var skipped = Volatile.Read(ref _photoSkipped);
            if (skipped.Contains(key)) return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            if (!hashes.TryGetValue(key, out ulong hash)) return PhotoStatus(PhotoHashSearchStatus.Indexing, generation);

            var ranking = frame.Index.Rank(source, origin, key, hash, options.Distance, options.MaxResults, hashes, skipped, token);
            var ranked = ranking.Matches;
            List<PhotoHashMatch> matches = new(ranked.Count);
            async Task VerifyMatchAsync(PhotoHashMatch match)
            {
                PhotoHashKey candidate = PhotoHashKey.Of(match.Entry, options.MaxFileBytes)!.Value;
                // The DB says nothing about the path. Try each admissible occurrence of the key
                // before discarding it; an unchanged, memoized original needs no byte reads.
                foreach (MediaLibraryEntry occurrence in frame.Index.Occurrences(candidate, origin))
                {
                    if (!await VerifyPhotoAsync(frame, occurrence, candidate, options, store,
                        decode: false, background: false, generation, token).ConfigureAwait(false)) continue;
                    matches.Add(match with { Entry = occurrence });
                    break;
                }
            }
            // If a candidate (or its siblings) no longer verifies, keep the exact rank order and fill from the tail.
            foreach (PhotoHashMatch match in ranked) await VerifyMatchAsync(match).ConfigureAwait(false);
            if (ranked.Count == options.MaxResults && matches.Count < options.MaxResults)
            {
                PhotoHashMatch last = ranked[^1];
                var after = (last.Distance, PhotoHashKey.Of(last.Entry, options.MaxFileBytes)!.Value);
                foreach (PhotoHashMatch match in frame.Index.RankAfter(origin, key, hash, options.Distance, after, hashes, skipped, token))
                {
                    await VerifyMatchAsync(match).ConfigureAwait(false);
                    if (matches.Count == options.MaxResults) break;
                }
            }
            CheckPhotoFrameContent(frame, generation, token);
            return new(ranking.Indexed < ranking.Eligible || !frame.Snapshot.Complete ? PhotoHashSearchStatus.Indexing : PhotoHashSearchStatus.Ready,
                generation, matches.AsReadOnly(), ranking.Indexed, ranking.Eligible);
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
            return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
        }
    }

    private static string? GenerationOf(Dictionary<string, string?> generations, MediaLibraryEntry entry) =>
        entry.FolderItemId is { } folder ? $"folder:{folder}:{entry.Sha256}" : generations.GetValueOrDefault(entry.Directory!);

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

    private sealed class PhotoOriginalNotAdmittedException() : UnauthorizedAccessException("Photo occurrence is not admitted.");

    private async Task<bool> VerifyPhotoAsync(PhotoFrame frame, MediaLibraryEntry entry, PhotoHashKey key, Config.PhotoHashOptions options,
        PerceptualHashStore store, bool decode, bool background, long generation, CancellationToken token,
        Action<(PhotoHashKey Key, ulong Hash)>? collect = null)
    {
        bool booru = entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread);
        if (GenerationOf(frame.Generations, entry) is not { } expectedGeneration || !frame.Boundary.Allows(entry)) return false;
        bool ManifestMatches(MediaAssetSnapshot manifest)
        {
            if (manifest.Generation == expectedGeneration) return true;
            InvalidatePhotoManifests(frame.ManifestRevision);
            return false;
        }
        bool Allowed()
        {
            CheckPhotoCurrent(generation, token);
            if (booru)
            {
                BooruCatalogSnapshot? catalog = ReadBooruCatalog();
                if (!new MediaContentBoundary(catalog?.PresentationFilter, () => catalog).Allows(entry)
                    || entry.BooruIdentity is not { } post || catalog?.TryGetPost(post) is not { } current
                    || current.LocalAssetId != entry.AssetId || BooruMediaProjection.DirectoryOf(current) != entry.Directory) return false;
            }
            CheckPhotoCurrent(generation, token);
            return true;
        }
        var reserve = (int bytes, CancellationToken cancellation) => ReservePhotoReadAsync(bytes, background, cancellation);
        FileStream GuardOpen(Func<FileStream> open)
        {
            if (!booru) return OpenCurrentPhotoFile(open, generation, token);
            // Catalog/profile writes share this lease monitor. Refuse rather than queue a possibly stale
            // open behind a writer. This section does not include hashing or any native decode.
            if (!_profileLease.TryRunExclusive(() =>
            {
                if (!Allowed()) throw new PhotoOriginalNotAdmittedException();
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
        try
        {
            if (!Allowed()) return false;
            MediaAssetSnapshot manifest = await ReadPhotoManifestAsync(entry.Directory!, GuardOpen, token).ConfigureAwait(false);
            if (!Allowed() || !ManifestMatches(manifest) || AssetOf(manifest, entry, key) is not { } asset) return false;
            if (BeforePhotoOriginalForTests is { } beforeOriginal)
            {
                await beforeOriginal(entry, token).ConfigureAwait(false);
                if (!Allowed()) return false;
            }
            PhotoFileState state = PhotoFileState.Read(asset.Path);
            var failureKey = (asset.Path, expectedGeneration, key);
            if (background && _photoFailures.Contains(failureKey, state)) return false;
            if (state.NeedsRecall || state.Identity is not { } before || before.Size != key.Length)
            {
                if (background) _photoFailures.Remember(failureKey, state);
                return false;
            }
            if (!decode && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && _photoVerified.IsVerified(asset.Path, before, key.Sha256))
                manifest.RequireReadableOriginal(asset.Path);
            else
            {
                try
                {
                    await using Stream verified = await manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _photoVerified, reserve, GuardOriginalOpen, token)
                        .ConfigureAwait(false);
                    if (verified is not FileStream file || RegularProfileFile.TryGetIdentity(file) != before) return false;
                    if (decode)
                    {
                        using BudgetedMediaReadStream input = new(verified, reserve, token, nativeCallbacks: true);
                        hash = await PhotoHashDecoder.DecodeAsync(input, options.MaxPixels, options.DecodeBytes, AcquirePixels, token,
                            background && AfterBackgroundPhotoPixelAdmissionForTests is { } afterAdmission
                                ? cancellation => afterAdmission(entry, cancellation) : null)
                            .ConfigureAwait(false);
                        input.CheckRead();
                    }
                    if (RegularProfileFile.TryGetIdentity(file) != before) return false;
                }
                catch (Exception error) when (background && error is not PhotoOriginalNotAdmittedException
                    && error is (IOException or InvalidDataException or UnauthorizedAccessException))
                {
                    CheckPhotoCurrent(generation, token);
                    if (PhotoFileState.Read(asset.Path) == state) _photoFailures.Remember(failureKey, state);
                    return false;
                }
            }
            if (!Allowed()) return false;
            manifest.RequireReadableOriginal(asset.Path);
            MediaAssetSnapshot after = await ReadPhotoManifestAsync(entry.Directory!, GuardOpen, token).ConfigureAwait(false);
            if (!Allowed() || !ManifestMatches(after) || AssetOf(after, entry, key)?.Path != asset.Path
                || RegularProfileFile.TryGetIdentity(asset.Path) != before) return false;
            if (!decode) return true;
        }
        catch (Exception error) when (PhotoReadFailure(error))
        {
            CheckPhotoCurrent(generation, token);
            return false;
        }

        if (!Allowed()) return false;
        CheckPhotoCurrent(generation, token);
        if (hash is { } value)
        {
            if (collect != null) collect((key, value));
            else await CommitPhotoHashesAsync(store, [(key, value)], generation, token).ConfigureAwait(false);
        }
        else lock (_photoSync)
        {
            CheckPhotoCurrent(generation, token);
            if (_photoSkipped.Count < 131_072) Volatile.Write(ref _photoSkipped, _photoSkipped.Add(key));
        }
        return true;

        Task<IDisposable> AcquirePixels(long bytes, CancellationToken cancellation)
        {
            var admission = _photoPixels.AcquireAsync(bytes, cancellation);
            if (!background) PhotoForegroundPixelAdmissionForTests?.Invoke(admission.IsCompleted);
            return admission;
        }
    }

    private async Task CommitPhotoHashesAsync(PerceptualHashStore store, IReadOnlyList<(PhotoHashKey Key, ulong Hash)> batch,
        long generation, CancellationToken token)
    {
        await _photoWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CheckPhotoCurrent(generation, token);
            if (!ReferenceEquals(store, _photoStore)) return;
            using var admission = _profileLease.Admission.EnterOrdinaryWriter(token);
            _profileLease.EnsureDirectoryIdentity();
            CheckPhotoCurrent(generation, token);
            store.RememberBatch(batch);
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
