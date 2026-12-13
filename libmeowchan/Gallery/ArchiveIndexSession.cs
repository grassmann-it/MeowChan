using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

/// <summary>Shares the archive projection between the window's list, raster and background reconciliation.</summary>
internal sealed partial class ArchiveIndexSession
{
    private readonly object _gate = new();
    private readonly ArchiveIndexCache _cache;
    private readonly string _database;
    private readonly string _wal;
    private readonly Func<CancellationToken, Task<ArchiveReader>> _openReader;
    private readonly Func<string> _mediaRoot;
    private readonly Func<(long Bytes, int Entries, int Threads)> _limits;
    private readonly CancellationToken _lifetime;
    private readonly MediaManifestCache _manifests;
    private readonly ArchiveIndexPreviewLimits _previewLimits;
    private ProfileDatabaseGate? _databaseGate;
    private readonly Action<CancellationToken>? _beforeCacheBody;
    private readonly Func<int> _retryLimitSeconds;
    private readonly TimeProvider _retryClock;
    private IndexContext? _context;
    private volatile MediaLibrarySnapshot? _firstTiles;
    private volatile ArchiveIndexProjection? _projection;
    private bool _cacheBodyTried;
    private volatile ArchiveIndexPreview? _cachePreview;
    private Task? _cacheLoad;
    private Task<MediaLibrarySnapshot>? _refresh;
    private Request _refreshRequest;
    private bool _indexRequested;
    private volatile MediaLibraryProgress? _buildProgress;
    private volatile MediaLibraryIndexCacheWrite? _write;
    private long _generation;
    private long _lastResultGeneration;
    private long _refusedGeneration;
    private (long Bytes, int Entries, int Threads) _refusedLimits;
    private long _savedGeneration;
    private (long Bytes, int Entries, int Threads) _savedLimits;

    private enum Request { Dirty, External, Cache, Ensure, Force }

    private sealed record IndexContext(string Root, ArchiveIndexScope? Scope, long Epoch, bool DatabaseExists);
    private readonly record struct CatalogVersion(RegularProfileFileIdentity? Database, RegularProfileFileIdentity? Wal, bool WalExists)
    {
        internal bool CanVerify => Database != null && (!WalExists || Wal != null);
    }

    internal ArchiveIndexSession(string profile, Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string> mediaRoot, Func<(long Bytes, int Entries, int Threads)> limits, CancellationToken lifetime,
        MediaManifestCache? manifests = null, ArchiveIndexPreviewLimits? previewLimits = null,
        Action<CancellationToken>? beforeCacheBody = null, Func<int>? retryLimitSeconds = null, TimeProvider? retryClock = null)
    {
        _previewLimits = previewLimits ?? ArchiveIndexPreviewLimits.Default;
        _cache = new(profile, _previewLimits);
        _database = Path.Combine(Path.GetFullPath(profile), "archive.db");
        _wal = _database + "-wal";
        _openReader = openReader;
        _mediaRoot = mediaRoot;
        _limits = limits;
        _lifetime = lifetime;
        _manifests = manifests ?? new(profileDirectory: profile, lifetime: lifetime);
        _beforeCacheBody = beforeCacheBody;
        _retryLimitSeconds = retryLimitSeconds ?? (static () => RetryDefaultSeconds);
        _retryClock = retryClock ?? TimeProvider.System;
        // The full cache read can block. Running it inline as the first continuation
        // of LoadPreview would delay the other waiters, including the first-page UI.
        Initial = Task.Factory.StartNew(LoadPreview, CancellationToken.None,
            TaskCreationOptions.DenyChildAttach | TaskCreationOptions.RunContinuationsAsynchronously,
            TaskScheduler.Default);
    }

    internal string DatabasePath => _database;
    private Task Initial { get; }
    internal MediaLibrarySnapshot? Current => _projection?.Snapshot;
    internal IReadOnlyList<MediaLibraryEntry>? CachedOrCurrentEntries =>
        (_projection?.Snapshot ?? _cachePreview?.Snapshot)?.Entries;
    internal MediaLibrarySnapshot? FirstTiles => _firstTiles;
    internal MediaLibraryProgress? Progress => _buildProgress;
    internal MediaLibraryIndexCacheWrite? CacheWrite => _write;
    internal event Action? Changed;
    internal event Action<MediaLibrarySnapshot>? FirstTilesReady;
    internal event Action<MediaLibraryProgress?>? ProgressChanged;

    private void ReportProgress(MediaLibraryProgress? progress)
    {
        _buildProgress = progress;
        ProgressChanged?.Invoke(progress);
    }

    // Sample after DrainAsync for a stable view of the session's last completed work.
    internal (long Current, long Saved, long Refused, long LastResult) Generations =>
        (_generation, _savedGeneration, _refusedGeneration, _lastResultGeneration);

    internal async Task<MediaLibrarySnapshot?> ReadAsync(CancellationToken token)
    {
        if (_projection == null) await LoadCacheBodyOnceAsync().WaitAsync(token).ConfigureAwait(false);
        if (_projection == null) return null;
        IndexContext? context = Volatile.Read(ref _context);
        return await Task.Run(() => context == ReadContext(out _) && ReferenceEquals(context, Volatile.Read(ref _context))
            ? Current : null, token).ConfigureAwait(false);
    }

    private Task LoadCacheBodyOnceAsync()
    {
        lock (_gate)
        {
            if (_projection != null) return Task.CompletedTask;
            if (_cacheLoad != null) return _cacheLoad;
            TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _cacheLoad = completion.Task;
            Task work = Task.Run(LoadCacheBodyCoreAsync, _lifetime);
            _ = work.ContinueWith(finished => CompleteCacheLoad(finished, completion), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            return completion.Task;
        }
    }

    private void CompleteCacheLoad(Task work, TaskCompletionSource completion)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_cacheLoad, completion.Task)) _cacheLoad = null;
            try
            {
                work.GetAwaiter().GetResult();
                completion.SetResult();
            }
            catch (OperationCanceledException error) { completion.SetCanceled(error.CancellationToken); }
            catch (Exception error) { completion.SetException(error); }
        }
    }

    private async Task LoadCacheBodyCoreAsync()
    {
        await Initial.ConfigureAwait(false);
        _lifetime.ThrowIfCancellationRequested();
        IndexContext context = ReadContext(out _);
        bool shouldLoad;
        lock (_gate)
        {
            if (_context != context) Reset(context);
            shouldLoad = _projection == null && !_cacheBodyTried;
            if (shouldLoad) _cacheBodyTried = true;
        }
        if (shouldLoad) LoadBody(context);
    }

    internal async Task<ArchiveIndexPreview?> ReadCachePreviewAsync(CancellationToken token)
    {
        await Initial.WaitAsync(token).ConfigureAwait(false);
        if (_cachePreview == null) return null;
        return await Task.Run(() =>
        {
            using var phase = PerformanceDiagnostics.Measure("archive.index.cache.read-preview");
            var context = Volatile.Read(ref _context);
            var preview = _cachePreview;
            if (preview == null || _lifetime.IsCancellationRequested || context != ReadContext(out _)
                || !_cache.IsPreviewCurrent(preview) || !ReferenceEquals(context, Volatile.Read(ref _context))
                || !IsPublishedCachePreview(preview)) return null;
            PerformanceDiagnostics.Record("archive.index.cache.read-preview", "verified", value: preview.Snapshot.ArchiveThreads.Count);
            return preview;
        }, token).ConfigureAwait(false);
    }

    internal bool IsPublishedCachePreview(ArchiveIndexPreview preview) =>
        !_lifetime.IsCancellationRequested && ReferenceEquals(preview, _cachePreview);

    private void LoadPreview()
    {
        using var phase = PerformanceDiagnostics.Measure("archive.index.cache.load-preview");
        try
        {
            _lifetime.ThrowIfCancellationRequested();
            _databaseGate = ProfileDatabaseGate.ForDatabase(_database);
            _cache.RetireLegacy();
            IndexContext context = _context = ReadContext(out _);
            if (context.Scope is not { } scope) return;
            ArchiveIndexPreview? preview = _cache.LoadPreview(scope, _lifetime);
            if (preview == null || context != ReadContext(out _)) return;
            _cachePreview = preview;
            PerformanceDiagnostics.Record("archive.index.cache.preview",
                revision: preview.Snapshot.Entries.Count, value: preview.DecodedBytes);
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
    }

    private void LoadBody(IndexContext context)
    {
        using var phase = PerformanceDiagnostics.Measure("archive.index.cache.load");
        _cacheBodyTried = true;
        if (context.Scope is not { } scope) return;
        var limits = _limits();
        bool hadPreview = _cachePreview != null;
        var loaded = _cache.LoadBody(scope, _lifetime, _cachePreview, _beforeCacheBody);
        if (_projection != null) return;
        if (loaded?.Projection is not { } cached || context != ReadContext(out _))
        {
            bool clearPreview;
            lock (_gate)
            {
                clearPreview = _projection == null;
                if (clearPreview) _cachePreview = null;
            }
            if (clearPreview && hadPreview) Changed?.Invoke();
            return;
        }
        lock (_gate)
        {
            if (_projection != null || _context != context) return;
            _cachePreview = loaded.Value.Preview;
            _generation = PerformanceDiagnostics.NextId();
            if (_refresh == null) _lastResultGeneration = _generation;
            _projection = cached;
            _indexRequested = true;
            _write = _cache.LoadedWrite(limits.Bytes);
            if (_write?.Status == MediaLibraryIndexCacheWriteStatus.TooLarge)
                (_refusedGeneration, _refusedLimits) = (_generation, limits);
            else if (cached.Snapshot.Entries.Count <= limits.Entries && cached.Blocks.Count <= limits.Threads)
                (_savedGeneration, _savedLimits) = (_generation, limits);
        }
        PerformanceDiagnostics.Record("archive.index.cache.complete",
            revision: cached.Snapshot.Entries.Count, value: loaded.Value.DecodedBytes);
        WakePendingThreads();
    }

    /// <summary>A caller can end its wait while the window continues to warm the shared projection.</summary>
    internal Task<MediaLibrarySnapshot> RefreshAsync(bool force = false) => Schedule(force ? Request.Force : Request.Ensure);

    private Task<MediaLibrarySnapshot> Schedule(Request request)
    {
        lock (_gate)
        {
            Task<MediaLibrarySnapshot>? running = _refresh;
            if (running != null && (request <= _refreshRequest || request <= Request.External)) return running;
            _refreshRequest = request;
            TaskCompletionSource<MediaLibrarySnapshot> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _refresh = completion.Task;
            Task work = Task.Run(() => RefreshAfterAsync(running, request), _lifetime);
            // The producer has a signal-only task. Release its slot before callers can inspect the completed result.
            _ = work.ContinueWith(finished => CompleteRefresh(finished, completion), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            return completion.Task;
        }
    }

    private async Task RefreshAfterAsync(Task? running, Request request)
    {
        if (running != null) await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await RefreshCoreAsync(request).ConfigureAwait(false);
    }

    private void CompleteRefresh(Task work, TaskCompletionSource<MediaLibrarySnapshot> completion)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_refresh, completion.Task)) _refresh = null;
            try
            {
                work.GetAwaiter().GetResult();
                _lastResultGeneration = _generation;
                completion.SetResult(Current ?? MediaLibrarySnapshot.Empty);
            }
            catch (OperationCanceledException error) { completion.SetCanceled(error.CancellationToken); }
            catch (Exception error) { completion.SetException(error); }
        }
    }

    internal Task DrainAsync()
    {
        lock (_gate) return Task.WhenAll(Initial, _worker, _cacheLoad ?? Task.CompletedTask, (Task?)_refresh ?? Task.CompletedTask);
    }

    private async Task RefreshCoreAsync(Request request)
    {
        await Initial.ConfigureAwait(false);
        _lifetime.ThrowIfCancellationRequested();
        if ((request is Request.Cache or Request.Ensure) && _projection == null)
            await LoadCacheBodyOnceAsync().ConfigureAwait(false);
        IndexContext context = ReadContext(out CatalogVersion version);
        lock (_gate)
        {
            if (_context != context) Reset(context);
        }
        if (request == Request.Cache) return;

        if (request == Request.Force || _projection == null && (request == Request.Ensure || _indexRequested))
        {
            _indexRequested = true;
            _manifests.Invalidate();
            ArchiveIndexProjection? built = null;
            if (context.DatabaseExists)
            {
                Interlocked.Increment(ref _fullBuilds);
                try
                {
                    built = await BuildAllAsync(_projection, context).ConfigureAwait(false);
                }
                catch (FileNotFoundException) { }
            }

            _lifetime.ThrowIfCancellationRequested();
            IndexContext after = ReadContext(out CatalogVersion afterVersion);
            if (after != context) { Reset(after); return; }

            built ??= new(ImmutableDictionary<ResourceId, ArchiveThreadBlock>.Empty);
            _catalogSweep = null;
            _blockRetries.Clear();
            _checkedVersion = built.Snapshot.Complete && version.CanVerify && version == afterVersion ? version : null;
            _lastCatalogCheck = Stopwatch.GetTimestamp();
            Publish(built, context);
        }
        else if (request <= Request.External)
            await ReconcileCoreAsync(request == Request.External, context, version).ConfigureAwait(false);
        else if (_projection is { } current) PersistAndNotify(current, context.Scope, changed: false);
    }

    private async Task<ArchiveIndexProjection> BuildAllAsync(ArchiveIndexProjection? previous, IndexContext context)
    {
        await using ArchiveReader reader = await _openReader(_lifetime).ConfigureAwait(false);
        var blocks = ImmutableDictionary.CreateBuilder<ResourceId, ArchiveThreadBlock>();
        List<MediaLibraryEntry>? first = previous == null ? new(_previewLimits.EntryLimit) : null;
        Action<MediaLibraryEntry> observeFirst = ObserveFirst;
        int totalThreads = previous?.ById.Count ?? _cachePreview?.ThreadCount ?? 0;
        bool countedCatalog = false;
        int done = 0, reused = 0;
        long lastProgressTick = 0;
        try
        {
            if (totalThreads > 0) ReportProgress(new(0, totalThreads, 0));
            string? cutoff = await ReadPagesAsync(null).ConfigureAwait(false);
            if (cutoff != null) await ReadPagesAsync(cutoff).ConfigureAwait(false);

            if (previous != null && previous.ById.Count == blocks.Count
                && blocks.All(pair => previous.ById.TryGetValue(pair.Key, out var block)
                    && ReferenceEquals(pair.Value, block))) return previous;
            return new(blocks.ToImmutable());
        }
        finally
        {
            ReportProgress(null);
        }

        async Task<string?> ReadPagesAsync(string? newerThan)
        {
            ArchiveThreadCursor? cursor = null;
            string? firstOrderKey = null;
            int pageSize = first != null ? _previewLimits.ColdPageSize : ArchiveReader.MediaIndexPageSize;
            while (true)
            {
                IReadOnlyList<(ArchiveThreadSummary Summary, ArchiveThreadCursor Cursor)> page;
                using (first != null && cursor == null && newerThan == null
                    ? PerformanceDiagnostics.Measure("archive.index.catalog.first-page") : default)
                {
                    page = await reader.ReadArchiveIndexBuildPageAsync(cursor, newerThan, pageSize, _lifetime).ConfigureAwait(false);
                }
                if (page.Count == 0) return firstOrderKey;
                if (newerThan == null && cursor == null && !countedCatalog)
                {
                    if (page.Count < pageSize)
                    {
                        totalThreads = page.Count;
                        countedCatalog = true;
                        ReportProgress(new(done, totalThreads, reused));
                    }
                    else if (first == null)
                    {
                        totalThreads = await reader.CountArchiveIndexThreadsAsync(_lifetime).ConfigureAwait(false);
                        countedCatalog = true;
                        ReportProgress(new(done, Math.Max(done, totalThreads), reused));
                    }
                }
                firstOrderKey ??= page[0].Cursor.OrderKey;
                foreach (var (summary, _) in page)
                {
                    ArchiveThreadBlock? prior = previous?.ById.GetValueOrDefault(summary.Id);
                    var block = await ReadBlockAsync(reader, summary, prior, first != null ? observeFirst : null).ConfigureAwait(false);
                    if (block != null) blocks[summary.Id] = block;
                    else blocks.Remove(summary.Id);
                    if (first is { Count: > 0 }) PublishFirst();
                    if (newerThan == null)
                    {
                        done++;
                        if (block != null && ReferenceEquals(block, prior)) reused++;
                        if (totalThreads > 0)
                        {
                            long now = Stopwatch.GetTimestamp();
                            if (done == 1 || done >= totalThreads || lastProgressTick == 0
                                || Stopwatch.GetElapsedTime(lastProgressTick, now) >= TimeSpan.FromMilliseconds(100))
                            {
                                lastProgressTick = now;
                                ReportProgress(new(Math.Min(done, totalThreads), totalThreads, reused));
                            }
                        }
                    }
                }
                if (newerThan == null && !countedCatalog && first == null)
                {
                    totalThreads = await reader.CountArchiveIndexThreadsAsync(_lifetime).ConfigureAwait(false);
                    countedCatalog = true;
                    lastProgressTick = Stopwatch.GetTimestamp();
                    ReportProgress(new(Math.Min(done, totalThreads), Math.Max(done, totalThreads), reused));
                }
                if (page.Count < pageSize) return firstOrderKey;
                cursor = page[^1].Cursor;
                pageSize = first == null ? ArchiveReader.MediaIndexPageSize : Math.Min(pageSize * 2, ArchiveReader.MediaIndexPageSize);
            }
        }

        void ObserveFirst(MediaLibraryEntry entry)
        {
            if (first == null || entry.Presence != MediaLibraryPresence.Present || entry.IsCatalogMedium || entry.ManagedImageId != null
                || BooruMediaIdentity.IsProviderNamespace(entry.Thread)) return;
            first.Add(entry);
            if (first.Count == _previewLimits.EntryLimit) PublishFirst();
        }

        void PublishFirst()
        {
            var entries = first!;
            first = null;
            if (!_lifetime.IsCancellationRequested && context == ReadContext(out _))
            {
                MediaLibrarySnapshot snapshot = new(entries, [], [], complete: false);
                _firstTiles = snapshot;
                PerformanceDiagnostics.Record("archive.index.catalog.preview", value: entries.Count);
                FirstTilesReady?.Invoke(snapshot);
            }
        }
    }

    private async Task<ArchiveThreadBlock?> ReadBlockAsync(ArchiveReader reader, ArchiveThreadSummary summary,
        ArchiveThreadBlock? previous, Action<MediaLibraryEntry>? observe = null)
    {
        try
        {
            ArchivedThreadView? view = await reader.ReadThreadMediaAsync(summary.Id, _lifetime).ConfigureAwait(false);
            if (view == null) return null;
            List<string> warnings = new();
            var (state, manifests) = await MediaLibraryIndexBuilder.ReadThreadManifestsAsync(view.Summary, view.MediaDirectories,
                _manifests, warnings.Add, _lifetime).ConfigureAwait(false);
            List<MediaLibraryEntry> entries = new();
            foreach (var entry in MediaLibraryIndexBuilder.EntriesOf(view, manifests, _lifetime))
            {
                entries.Add(entry);
                observe?.Invoke(entry);
            }
            return new ArchiveThreadBlock(view.Summary, state, entries.ToArray())
            {
                Warnings = warnings.AsReadOnly()
            }.ReuseIfEqual(previous);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return new ArchiveThreadBlock(summary, null, [])
            {
                Warnings = [MediaLibraryIndexBuilder.Describe(summary.Id) + ": thread could not be read."]
            }.ReuseIfEqual(previous);
        }
    }

    private void Reset(IndexContext context)
    {
        _cachePreview = null;
        _cacheBodyTried = false;
        _cache.Discard();
        Volatile.Write(ref _context, context);
        _catalogSweep = null;
        _checkedVersion = null;
        _manifestOffset = 0;
        _blockRetries.Clear();
        _firstTiles = null;
        _refusedGeneration = 0;
        _savedGeneration = 0;
        _write = null;
        if (_projection == null) return;
        _generation = 0;
        _projection = null;
        Changed?.Invoke();
    }

    private void Publish(ArchiveIndexProjection current, IndexContext context)
    {
        bool firstProjection = _projection == null;
        bool changed = !ReferenceEquals(current, _projection);
        if (changed)
        {
            _cachePreview = null;
            _generation = PerformanceDiagnostics.NextId();
        }
        _projection = current;
        _firstTiles = null;
        PersistAndNotify(current, context.Scope, changed);
        if (firstProjection) WakePendingThreads();
    }

    private void PersistAndNotify(ArchiveIndexProjection current, ArchiveIndexScope? scope, bool changed)
    {
        var limits = _limits();
        MediaLibraryIndexCacheWrite? previous = _write;
        if (scope != null && (_generation != _refusedGeneration || limits != _refusedLimits)
            && (_generation != _savedGeneration || limits != _savedLimits || !_cache.IsCurrent))
        {
            _refusedGeneration = 0;
            _savedGeneration = 0;
            try
            {
                var written = _cache.Save(scope, current, limits.Bytes, limits.Entries, limits.Threads, _lifetime);
                _write = written;
                if (written.Status is MediaLibraryIndexCacheWriteStatus.TooLarge or MediaLibraryIndexCacheWriteStatus.TooManyEntries)
                    (_refusedGeneration, _refusedLimits) = (_generation, limits);
                else
                    (_savedGeneration, _savedLimits) = (_generation, limits);
            }
            catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { _write = null; }
        }
        bool warningChanged = (previous?.NearOrOverLimit, previous?.LimitBytes)
            != (_write?.NearOrOverLimit, _write?.LimitBytes);
        if (changed || warningChanged) Changed?.Invoke();
    }

    private IndexContext ReadContext(out CatalogVersion version)
    {
        var database = RegularProfileFile.TryGetIdentity(_database);
        var wal = RegularProfileFile.TryGetIdentity(_wal);
        version = new(database, wal, wal != null || File.Exists(_wal));
        string root = _mediaRoot();
        ArchiveIndexScope? scope = database is { } identity
            ? new(_database, identity.Device, identity.Inode, identity.InodeHigh, root, DownloadRootBinding.Capture(root)?.Volume)
            : null;
        return new(root, scope, _databaseGate!.Epoch, database != null || File.Exists(_database));
    }
}
