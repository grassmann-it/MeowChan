using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    private VerifiedFileMemo _photoVerified = new(capacity: 131_072);
    private readonly HashSet<CancellationTokenSource> _photoSearchTokens = [];
    private readonly HashSet<Task<PhotoHashSearchResult>> _photoSearches = [];
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Released after draining the photo worker and searches in engine shutdown.")]
    private readonly SemaphoreSlim _photoWork = new(1, 1);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Released in StopPhotoHashAsync after draining the worker.")]
    private readonly SemaphoreSlim _photoWake = new(0, 1);
    private Config.PhotoHashOptions _photoOptions;
    private long _photoGeneration;
    private long _photoLibraryRevision;
    private long _photoStarted;
    private long _photoActivity;
    private bool _photoDropStore;
    private bool _photoDropViews;
    private bool _photoStopped;
    private Task? _photoWorker;
    private static readonly TimeSpan PhotoPassRetryDelay = TimeSpan.FromSeconds(5);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Detached and disposed in StopPhotoHashAsync.")]
    private FileSystemWatcher? _photoLibraryWatcher;
    private RegularProfileFileIdentity? _watchedPhotoProfile;
    // The loop creates and disposes each pass' token; this reference is only for preemption.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Non-owning reference to the using scope of the running pass.")]
    private CancellationTokenSource? _photoPass;
    private Booru.BooruWorkspaceContent? _photoContent;
    private BooruCatalogStore? _photoCatalog;

    // Access to these is serialized by _photoWork. Parallel decoders write only to the current batch.
    private MediaLibrarySnapshot? _photoSnapshot;
    private PhotoLibraryView? _photoLibraryView;
    private PerceptualHashStore? _photoStore;
    private int _photoStoreMiB;
    private readonly ConcurrentDictionary<PhotoHashKey, byte> _photoSkipped = new();
    private (int Pixels, int DecodeMiB) _photoSkipPolicy;
    private PhotoManifestViews _photoManifests = new();
    private VerifiedPhotoFailures _photoFailures = new();

    internal long PhotoHashContentGeneration => Interlocked.Read(ref _photoGeneration);

    /// <summary>Invalidation on an arbitrary thread; never grants permission to display or open an occurrence.</summary>
    internal event Action? PhotoHashContentChanged;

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
    internal Action<int>? PhotoReadReservedForTests { get; set; }
    internal Func<CancellationToken, Task>? AfterBackgroundPhotoPixelAdmissionForTests { get; set; }
    internal Action? PhotoSnapshotBuildingForTests { get; set; }
    internal Action? PhotoManifestParsingForTests { get; set; }
    internal Action? PhotoBackgroundPassFinishedForTests { get; set; }
    internal Action<bool>? PhotoCachesDroppedForTests { get; set; }

    internal Task<PhotoHashSearchResult> FindSimilarPhotosAsync(MediaLibraryEntry source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QueuePhotoSearch(source.Thread, PhotoOccurrence.Of(source), token);
    }

    internal Task<PhotoHashSearchResult> FindSimilarPhotosAsync(GalleryEntry source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QueuePhotoSearch(source.Key.Thread, PhotoOccurrence.Of(source), token);
    }

    private readonly record struct PhotoOccurrence(ResourceId Thread, string? Directory, string? AssetId, string? Sha,
        long? Length, string? Post, int? Position, string? Revision)
    {
        internal static PhotoOccurrence Of(MediaLibraryEntry entry) => new(entry.Thread, entry.Directory, entry.AssetId,
            entry.Sha256?.ToLowerInvariant(), entry.Length, entry.PostId, entry.Position, entry.AttachmentRevisionKey);
        internal static PhotoOccurrence Of(GalleryEntry entry) => new(entry.Key.Thread, entry.Manifest.Directory, entry.Asset.AssetId,
            entry.Asset.Sha256.ToLowerInvariant(), entry.Asset.Length, entry.Post?.PostId, entry.Attachment?.Position,
            entry.AttachmentResolution?.Binding?.Reference.RevisionKey);

        internal bool Matches(MediaLibraryEntry entry) =>
            Thread == entry.Thread && Directory == entry.Directory && AssetId == entry.AssetId && Length == entry.Length
            && string.Equals(Sha, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            && Post == entry.PostId && Position == entry.Position && Revision == entry.AttachmentRevisionKey;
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
            Config.PhotoHashOptions options = config.GetPhotoHashOptions();
            changed = _photoOptions != options;
            _photoOptions = options;
            if (changed)
            {
                _photoDropStore |= !options.Enabled;
                RevokePhotoHashLocked();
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
            _downloadQueue.MediaManifestPublished += WakePhotoLibrary;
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

    private void RevokePhotoHashLocked()
    {
        Interlocked.Increment(ref _photoGeneration);
        _photoLibraryRevision++;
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
        FileSystemWatcher? watcher;
        lock (_photoSync)
        {
            _photoStopped = true;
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
            _downloadQueue.MediaManifestPublished -= WakePhotoLibrary;
            RevokePhotoHashLocked();
            pending = [.. _photoSearches, _photoWorker ?? Task.CompletedTask];
        }
        watcher?.Dispose();
        SignalPhotoHashRevoked();
        await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _photoWork.Dispose();
        _photoWake.Dispose();
        DropPhotoCaches(dropStore: true);
    }

    private bool PhotoHashReady => State == DesktopSessionState.Ready && _profileLease.Admission.Phase == ProfileAdmissionPhase.Ready;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The queued task owns the linked source until its finally removes it from the invalidation set and disposes it.")]
    private Task<PhotoHashSearchResult> QueuePhotoSearch(ResourceId thread, PhotoOccurrence source, CancellationToken token)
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
            _ = _photoPass?.CancelAsync();
            Task<PhotoHashSearchResult> search = Task.Run(async () =>
            {
                try
                {
                    await _photoWork.WaitAsync(linked.Token).ConfigureAwait(false);
                    try { return await SearchPhotosAsync(thread, source, options, generation, linked.Token).ConfigureAwait(false); }
                    finally
                    {
                        if (_backgroundWork.WindowHidden) DropPhotoCaches(dropStore: false);
                        _photoWork.Release();
                    }
                }
                finally
                {
                    lock (_photoSync)
                    {
                        _photoSearchTokens.Remove(linked);
                        WakePhotoLocked();
                    }
                    linked.Dispose();
                }
            }, CancellationToken.None); // The delegate must run its finally even if the request was already cancelled.
            _photoSearches.Add(search);
            _ = search.ContinueWith(completed =>
            {
                lock (_photoSync) _photoSearches.Remove(completed);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return search;
        }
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
                    if (!dropStore && !dropViews && attempted != revision && PhotoHashReady && options.Enabled
                        && _photoSearchTokens.Count == 0 && !PhotoBackgroundParked && _photoCatalog?.HasObservationsInProgress != true)
                    {
                        TimeSpan startup = TimeSpan.FromSeconds(options.StartupSeconds) - Stopwatch.GetElapsedTime(_photoStarted);
                        TimeSpan idle = PhotoIdleRemaining;
                        delay = startup > idle ? startup : idle;
                        if (retryRevision == revision)
                        {
                            TimeSpan retry = PhotoPassRetryDelay - Stopwatch.GetElapsedTime(failedAt);
                            if (retry > delay) delay = retry;
                        }
                        if (delay <= TimeSpan.Zero) _photoPass = pass = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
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
                        await _photoWork.WaitAsync(pass.Token).ConfigureAwait(false);
                        try { complete = await BuildPhotoPassAsync(options, generation, cpu, pass.Token).ConfigureAwait(false); }
                        finally
                        {
                            if (_backgroundWork.WindowHidden) DropPhotoCaches(dropStore: false);
                            _photoWork.Release();
                        }
                    }
                    catch (OperationCanceledException) { continue; }
                    catch (Exception error) when (PhotoReadFailure(error))
                    {
                        _logger.Debug(error, "The photo hash index pass could not complete.");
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
                    }
                    continue;
                }
                await _photoWake.WaitAsync(delay, lifetime).ConfigureAwait(false);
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
        _photoLibraryView = null;
        _photoManifests = new();
        _photoVerified = new(capacity: 131_072);
        if (dropStore)
        {
            _photoStore = null;
            _photoStoreMiB = 0;
            _photoSkipped.Clear();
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

    private async Task<bool> BuildPhotoPassAsync(Config.PhotoHashOptions options, long generation, PhotoCpuGovernor cpu, CancellationToken token)
    {
        await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, token).ConfigureAwait(false);
        if (LoadPhotoStore(options, token) is not { Full: false } store) return true;
        PhotoFrame frame = await ReadPhotoFrameAsync(generation, token).ConfigureAwait(false);
        _photoFailures.Configure(generation, options.FailureEntries);
        var pixelBudget = new PixelDecodeAdmission(options.DecodeBytes);
        // Candidate pages, not an unbounded job queue. A failed/replaced occurrence doesn't
        // disqualify alternatives: only a verified key or a confirmed unsupported decode does.
        foreach (MediaLibraryEntry[] page in frame.Snapshot.Entries.Chunk(options.BatchSize))
        {
            token.ThrowIfCancellationRequested();
            if (store.Full) break;
            var groups = EnumeratePhotoGroups(page, frame, options, exclude: null, token);
            ConcurrentQueue<(PhotoHashKey Key, ulong Hash)> pending = new();
            try
            {
                await Parallel.ForEachAsync(groups, new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = token },
                    async (pair, cancel) =>
                {
                    if (store.Hashes.ContainsKey(pair.Key) || _photoSkipped.ContainsKey(pair.Key)) return;
                    await WaitForPhotoBackgroundAsync(cpu, options.CpuPercent, cancel).ConfigureAwait(false);
                    foreach (MediaLibraryEntry occurrence in pair.Value.Entries)
                        if (await VerifyPhotoAsync(frame, occurrence, pair.Key, options, store, pixelBudget,
                            decode: true, background: true, generation, cancel, pending.Enqueue).ConfigureAwait(false)) break;
                }).ConfigureAwait(false);
            }
            finally
            {
                // An idle/user-search preemption can keep already verified work, but never
                // write an obsolete content generation or extend shutdown admission.
                if (!pending.IsEmpty && generation == PhotoHashContentGeneration && PhotoHashReady
                    && !_startupCancellation.IsCancellationRequested)
                    CommitPhotoHashes(store, pending.ToArray(), generation, _startupCancellation.Token);
            }
        }
        return frame.Snapshot.Complete || store.Full;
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
        do
        {
            while (background && PhotoBackgroundDeferred)
                await Task.Delay(TimeSpan.FromMilliseconds(200), token).ConfigureAwait(false);
            await _localMediaReads.ReserveAsync(bytes, token).ConfigureAwait(false);
        } while (background && PhotoBackgroundDeferred);
        token.ThrowIfCancellationRequested();
        PhotoReadReservedForTests?.Invoke(bytes);
    }

    private PerceptualHashStore? LoadPhotoStore(Config.PhotoHashOptions options, CancellationToken token)
    {
        if (_photoSkipPolicy != (options.Megapixels, options.DecodeMiB))
        {
            _photoSkipped.Clear();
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

    private sealed record PhotoFrame(MediaLibrarySnapshot Snapshot, MediaContentBoundary Boundary, Dictionary<string, string?> Generations);

    private sealed record PhotoLibraryView(long Generation, RegularProfileFileIdentity?[] Inputs, MediaLibrarySnapshot Snapshot,
        Dictionary<string, string?> ManifestGenerations, MediaLibraryManifestState[] Manifests);

    // Include the WALs: a catalog can change before SQLite checkpoints it into the main file.
    private static readonly string[] PhotoLibraryInputs =
    [
        "archive.db", "archive.db-wal", BooruCatalogStore.FileName, BooruContentProfileStore.FileName, BooruPendingContentStore.FileName,
        Import.ManualImportCatalogStore.FileName, FolderSources.FolderSourceCatalog.FileName, FolderSources.FolderSourceCatalog.FileName + "-wal",
        LegacyTrashStore.FileName, LegacyTrashStore.FileName + "-wal"
    ];

    // Watch only the profile root, not the full download tree. Download publication and folder
    // inventory have their own signals. On-demand search also probes manifests changed externally.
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

    private async Task<PhotoFrame> ReadPhotoFrameAsync(long generation, CancellationToken token)
    {
        CheckPhotoCurrent(generation, token);
        RegularProfileFileIdentity?[]? inputs = ReadPhotoLibraryInputs();
        BooruContentProfileSnapshot profile = ReadLocalMediaContentProfile();
        var catalog = new Lazy<BooruCatalogSnapshot?>(ReadBooruCatalog);
        MediaContentBoundary boundary = new(profile.Filter, () => catalog.Value);
        if (_photoLibraryView is { } view && view.Generation == generation && inputs != null
            && view.Inputs.SequenceEqual(inputs) && SamePhotoManifests(view.Manifests, token))
        {
            CheckPhotoCurrent(generation, token);
            return new(view.Snapshot, boundary, view.ManifestGenerations);
        }
        Task<MediaAssetSnapshot> Open(string directory, CancellationToken cancellation)
        {
            CheckPhotoCurrent(generation, cancellation);
            return ReadPhotoManifestAsync(directory, open => OpenCurrentPhotoFile(open, generation, cancellation), cancellation);
        }
        PhotoSnapshotBuildingForTests?.Invoke();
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
        var after = snapshot.Complete && inputs != null ? ReadPhotoLibraryInputs() : null;
        _photoLibraryView = after != null && inputs!.SequenceEqual(after)
            ? new(generation, after, snapshot, generations, states) : null;
        return new(snapshot, boundary, generations);
    }

    private Task<MediaAssetSnapshot> ReadPhotoManifestAsync(string directory, Func<Func<FileStream>, FileStream> guard, CancellationToken token) =>
        _photoManifests.ReadAsync(directory, ProfileDirectory, guard, PhotoManifestParsingForTests, token);

    private sealed class PhotoGroup(MediaLibraryEntry first)
    {
        private List<MediaLibraryEntry>? _others;
        internal MediaLibraryEntry First { get; } = first;
        internal int Count => 1 + (_others?.Count ?? 0);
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

    private Dictionary<PhotoHashKey, PhotoGroup> EnumeratePhotoGroups(IEnumerable<MediaLibraryEntry> entries, PhotoFrame frame, Config.PhotoHashOptions options,
        PhotoOccurrence? exclude, CancellationToken token)
    {
        Dictionary<PhotoHashKey, PhotoGroup> groups = new();
        foreach (MediaLibraryEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (PhotoHashKey.Of(entry, options.MaxFileBytes) is not { } key || !frame.Boundary.Allows(entry)
                || GenerationOf(frame, entry) == null || _photoSkipped.ContainsKey(key)
                || exclude is { } chosen && chosen.Matches(entry)) continue;
            if (groups.TryGetValue(key, out PhotoGroup? group)) group.Add(entry);
            else groups.Add(key, new(entry));
        }
        return groups;
    }

    private async Task<PhotoHashSearchResult> SearchPhotosAsync(ResourceId thread, PhotoOccurrence source, Config.PhotoHashOptions options,
        long generation, CancellationToken token)
    {
        try
        {
            CheckPhotoCurrent(generation, token);
            if (source.Sha == null || !ReadLocalMediaBoundary().Allows(thread))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            if (LoadPhotoStore(options, token) is not { } store)
                return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            PhotoFrame frame = await ReadPhotoFrameAsync(generation, token).ConfigureAwait(false);
            MediaLibraryEntry? origin = frame.Snapshot.Entries.FirstOrDefault(source.Matches);
            if (origin == null || PhotoHashKey.Of(origin, options.MaxFileBytes) is not { } key
                || !frame.Boundary.Allows(origin) || _photoSkipped.ContainsKey(key))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            if (store.Full && !store.Hashes.ContainsKey(key))
                return PhotoStatus(PhotoHashSearchStatus.IndexUnavailable, generation);
            var pixelBudget = new PixelDecodeAdmission(options.DecodeBytes);
            if (!await VerifyPhotoAsync(frame, origin, key, options, store, pixelBudget,
                decode: !store.Hashes.ContainsKey(key), background: false, generation, token).ConfigureAwait(false))
                return PhotoStatus(PhotoHashSearchStatus.SourceUnavailable, generation);
            if (!store.Hashes.TryGetValue(key, out ulong hash))
                return PhotoStatus(store.Full ? PhotoHashSearchStatus.IndexUnavailable : PhotoHashSearchStatus.SourceUnavailable, generation);

            Dictionary<PhotoHashKey, PhotoGroup> groups = EnumeratePhotoGroups(frame.Snapshot.Entries, frame, options, source, token);
            int indexed = 0;
            IEnumerable<(PhotoHashKey, ulong, MediaLibraryEntry, int)> Candidates(bool countIndexed)
            {
                foreach (var (candidate, group) in groups)
                {
                    token.ThrowIfCancellationRequested();
                    if (!store.Hashes.TryGetValue(candidate, out ulong stored)) continue;
                    if (countIndexed) indexed++;
                    yield return (candidate, stored, group.First, group.Count);
                }
            }
            IReadOnlyList<PhotoHashMatch> ranked = PerceptualHash.Rank(hash, options.Distance, options.MaxResults,
                Candidates(countIndexed: true), token);
            List<PhotoHashMatch> matches = new(ranked.Count);
            async Task VerifyMatchAsync(PhotoHashMatch match)
            {
                PhotoHashKey candidate = PhotoHashKey.Of(match.Entry, options.MaxFileBytes)!.Value;
                // The DB says nothing about the path. Try each admissible occurrence of the key
                // before discarding it; an unchanged, memoized original needs no byte reads.
                foreach (MediaLibraryEntry occurrence in groups[candidate].Entries)
                {
                    if (!await VerifyPhotoAsync(frame, occurrence, candidate, options, store, pixelBudget,
                        decode: false, background: false, generation, token).ConfigureAwait(false)) continue;
                    matches.Add(match with { Entry = occurrence });
                    break;
                }
            }
            foreach (PhotoHashMatch match in ranked) await VerifyMatchAsync(match).ConfigureAwait(false);
            if (ranked.Count == options.MaxResults && matches.Count < options.MaxResults)
            {
                PhotoHashMatch last = ranked[^1];
                var after = (last.Distance, PhotoHashKey.Of(last.Entry, options.MaxFileBytes)!.Value);
                foreach (PhotoHashMatch match in PerceptualHash.RankAfter(hash, options.Distance, after, Candidates(countIndexed: false), token))
                {
                    await VerifyMatchAsync(match).ConfigureAwait(false);
                    if (matches.Count == options.MaxResults) break;
                }
            }
            CheckPhotoCurrent(generation, token);
            bool incomplete = indexed < groups.Count || !frame.Snapshot.Complete;
            if (incomplete && !store.Full) WakePhotoLibrary();
            return new(incomplete ? PhotoHashSearchStatus.Indexing : PhotoHashSearchStatus.Ready,
                generation, matches.AsReadOnly(), indexed, groups.Count);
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

    private static string? GenerationOf(PhotoFrame frame, MediaLibraryEntry entry) =>
        entry.FolderItemId is { } folder ? $"folder:{folder}:{entry.Sha256}" : frame.Generations.GetValueOrDefault(entry.Directory!);

    private sealed class PhotoOriginalNotAdmittedException() : UnauthorizedAccessException("Photo occurrence is not admitted.");

    private async Task<bool> VerifyPhotoAsync(PhotoFrame frame, MediaLibraryEntry entry, PhotoHashKey key, Config.PhotoHashOptions options,
        PerceptualHashStore store, PixelDecodeAdmission pixels, bool decode, bool background, long generation, CancellationToken token,
        Action<(PhotoHashKey Key, ulong Hash)>? collect = null)
    {
        bool booru = entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread);
        if (GenerationOf(frame, entry) is not { } expectedGeneration || !frame.Boundary.Allows(entry)) return false;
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
            if (!Allowed() || manifest.Generation != expectedGeneration || AssetOf(manifest, entry, key) is not { } asset) return false;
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
                        hash = await PhotoHashDecoder.DecodeAsync(input, options.MaxPixels, options.DecodeBytes, pixels.AcquireAsync, token,
                            background ? AfterBackgroundPhotoPixelAdmissionForTests : null)
                            .ConfigureAwait(false);
                        input.CheckRead();
                    }
                    if (RegularProfileFile.TryGetIdentity(file) != before) return false;
                }
                catch (InvalidDataException) when (background)
                {
                    CheckPhotoCurrent(generation, token);
                    if (PhotoFileState.Read(asset.Path) == state) _photoFailures.Remember(failureKey, state);
                    return false;
                }
            }
            if (!Allowed()) return false;
            manifest.RequireReadableOriginal(asset.Path);
            MediaAssetSnapshot after = await ReadPhotoManifestAsync(entry.Directory!, GuardOpen, token).ConfigureAwait(false);
            if (!Allowed() || after.Generation != expectedGeneration || AssetOf(after, entry, key)?.Path != asset.Path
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
            else CommitPhotoHashes(store, [(key, value)], generation, token);
        }
        else if (_photoSkipped.Count < 131_072) _photoSkipped.TryAdd(key, 0);
        return true;
    }

    private void CommitPhotoHashes(PerceptualHashStore store, IReadOnlyList<(PhotoHashKey Key, ulong Hash)> batch,
        long generation, CancellationToken token)
    {
        CheckPhotoCurrent(generation, token);
        using var admission = _profileLease.Admission.EnterOrdinaryWriter(token);
        _profileLease.EnsureDirectoryIdentity();
        CheckPhotoCurrent(generation, token);
        store.RememberBatch(batch);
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
