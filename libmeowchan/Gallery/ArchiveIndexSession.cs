using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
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
    private ProfileDatabaseGate? _databaseGate;
    private IndexContext? _context;
    private volatile MediaLibrarySnapshot? _firstTiles;
    private volatile ArchiveIndexProjection? _projection;
    private readonly TaskCompletionSource _cachePreviewReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile ArchiveIndexPreview? _cachePreview;
    private Task<MediaLibrarySnapshot>? _refresh;
    private Request _refreshRequest;
    private bool _indexRequested;
    private volatile MediaLibraryIndexCacheWrite? _write;
    private ArchiveIndexProjection? _refused;
    private (long Bytes, int Entries, int Threads) _refusedLimits;
    private ArchiveIndexProjection? _saved;
    private (long Bytes, int Entries, int Threads) _savedLimits;

    private enum Request { Dirty, External, Ensure, Force }

    private sealed record IndexContext(string Root, ArchiveIndexScope? Scope, long Epoch, bool DatabaseExists);
    private readonly record struct CatalogVersion(RegularProfileFileIdentity? Database, RegularProfileFileIdentity? Wal, bool WalExists)
    {
        internal bool CanVerify => Database != null && (!WalExists || Wal != null);
    }

    internal ArchiveIndexSession(string profile, Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string> mediaRoot, Func<(long Bytes, int Entries, int Threads)> limits, CancellationToken lifetime,
        MediaManifestCache? manifests = null)
    {
        _cache = new(profile);
        _database = Path.Combine(Path.GetFullPath(profile), "archive.db");
        _wal = _database + "-wal";
        _openReader = openReader;
        _mediaRoot = mediaRoot;
        _limits = limits;
        _lifetime = lifetime;
        _manifests = manifests ?? new(profileDirectory: profile, lifetime: lifetime);
        Initial = Task.Run(Load, lifetime);
    }

    internal string DatabasePath => _database;
    private Task Initial { get; }
    internal MediaLibrarySnapshot? Current => _projection?.Snapshot;
    internal MediaLibrarySnapshot? FirstTiles => _firstTiles;
    internal MediaLibraryIndexCacheWrite? CacheWrite => _write;
    internal event Action? Changed;
    internal event Action<MediaLibrarySnapshot>? FirstTilesReady;

    internal async Task<MediaLibrarySnapshot?> ReadAsync(CancellationToken token)
    {
        await Initial.WaitAsync(token).ConfigureAwait(false);
        if (_projection == null) return null;
        IndexContext? context = Volatile.Read(ref _context);
        return await Task.Run(() => context == ReadContext(out _) && ReferenceEquals(context, Volatile.Read(ref _context))
            ? Current : null, token).ConfigureAwait(false);
    }

    internal async Task<ArchiveIndexPreview?> ReadCachePreviewAsync(CancellationToken token)
    {
        await _cachePreviewReady.Task.WaitAsync(token).ConfigureAwait(false);
        var context = Volatile.Read(ref _context);
        var preview = _cachePreview;
        return preview != null && !_lifetime.IsCancellationRequested && context == ReadContext(out _)
            && ReferenceEquals(context, Volatile.Read(ref _context)) ? preview : null;
    }

    private void Load()
    {
        try
        {
            _lifetime.ThrowIfCancellationRequested();
            _databaseGate = ProfileDatabaseGate.ForDatabase(_database);
            _cache.RetireLegacy();
            IndexContext context = _context = ReadContext(out _);
            if (context.Scope is not { } scope) return;
            var limits = _limits();
            ArchiveIndexProjection? cached = _cache.Load(scope, limits.Bytes, _lifetime, preview =>
            {
                if (context != ReadContext(out _)) return;
                _cachePreview = preview;
                _cachePreviewReady.TrySetResult();
            });
            if (cached == null || context != ReadContext(out _)) return;
            _projection = cached;
            _indexRequested = true;
            _write = _cache.LoadedWrite(limits.Bytes);
            if (cached.Snapshot.Entries.Count <= limits.Entries && cached.Blocks.Count <= limits.Threads)
                (_saved, _savedLimits) = (cached, limits);
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
        finally
        {
            if (_projection == null) _cachePreview = null;
            _cachePreviewReady.TrySetResult();
        }
    }

    /// <summary>A caller can end its wait while the window continues to warm the shared projection.</summary>
    internal Task<MediaLibrarySnapshot> RefreshAsync(bool force = false) => Schedule(force ? Request.Force : Request.Ensure);

    private Task<MediaLibrarySnapshot> Schedule(Request request)
    {
        lock (_gate)
        {
            if (_refresh is { IsCompleted: false } running)
            {
                if (request <= _refreshRequest || request <= Request.External) return running;
                _refreshRequest = request;
                return _refresh = RefreshAfterAsync(running, request);
            }
            _refreshRequest = request;
            return _refresh = Task.Run(() => RefreshCoreAsync(request), _lifetime);
        }
    }

    private async Task<MediaLibrarySnapshot> RefreshAfterAsync(Task<MediaLibrarySnapshot> running, Request request)
    {
        await ((Task)running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        return await Task.Run(() => RefreshCoreAsync(request), _lifetime).ConfigureAwait(false);
    }

    internal Task DrainAsync()
    {
        lock (_gate) return Task.WhenAll(Initial, _worker, (Task?)_refresh ?? Task.CompletedTask);
    }

    private async Task<MediaLibrarySnapshot> RefreshCoreAsync(Request request)
    {
        await Initial.ConfigureAwait(false);
        _lifetime.ThrowIfCancellationRequested();
        IndexContext context = ReadContext(out CatalogVersion version);
        if (_context != context) Reset(context);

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
            if (after != context) { Reset(after); return MediaLibrarySnapshot.Empty; }

            built ??= new(ImmutableDictionary<ResourceId, ArchiveThreadBlock>.Empty);
            _catalogSweep = null;
            _checkedVersion = built.Snapshot.Complete && version.CanVerify && version == afterVersion ? version : null;
            _lastCatalogCheck = Stopwatch.GetTimestamp();
            Publish(built, context);
        }
        else if (request <= Request.External)
            await ReconcileCoreAsync(request == Request.External, context, version).ConfigureAwait(false);
        else if (_projection is { } current) PersistAndNotify(current, context.Scope, changed: false);

        return Current ?? MediaLibrarySnapshot.Empty;
    }

    private async Task<ArchiveIndexProjection> BuildAllAsync(ArchiveIndexProjection? previous, IndexContext context)
    {
        await using ArchiveReader reader = await _openReader(_lifetime).ConfigureAwait(false);
        var blocks = ImmutableDictionary.CreateBuilder<ResourceId, ArchiveThreadBlock>();
        Queue<MediaLibraryEntry>? first = previous == null ? new(128) : null;
        int firstPresent = 0;
        string? cutoff = await ReadPagesAsync(null).ConfigureAwait(false);
        if (cutoff != null) await ReadPagesAsync(cutoff).ConfigureAwait(false);

        if (previous != null && previous.ById.Count == blocks.Count
            && blocks.All(pair => previous.ById.TryGetValue(pair.Key, out var block)
                && ReferenceEquals(pair.Value, block))) return previous;
        return new(blocks.ToImmutable());

        async Task<string?> ReadPagesAsync(string? newerThan)
        {
            ArchiveThreadCursor? cursor = null;
            string? firstOrderKey = null;
            while (true)
            {
                var page = await reader.ReadArchiveIndexBuildPageAsync(cursor, newerThan, _lifetime).ConfigureAwait(false);
                if (page.Count == 0) return firstOrderKey;
                firstOrderKey ??= page[0].Cursor.OrderKey;
                foreach (var (summary, _) in page)
                {
                    ArchiveThreadBlock? prior = previous?.ById.GetValueOrDefault(summary.Id);
                    var block = await ReadBlockAsync(reader, summary, prior, first != null ? ObserveFirst : null).ConfigureAwait(false);
                    if (block != null) blocks[summary.Id] = block;
                    else blocks.Remove(summary.Id);
                }
                if (page.Count < ArchiveReader.MediaIndexPageSize) return firstOrderKey;
                cursor = page[^1].Cursor;
            }
        }

        void ObserveFirst(MediaLibraryEntry entry)
        {
            if (first == null || BooruMediaIdentity.IsProviderNamespace(entry.Thread)) return;
            if (first.Count == 128) first.Dequeue();
            first.Enqueue(entry);
            if (entry.Presence != MediaLibraryPresence.Present || ++firstPresent != 64) return;
            if (context == ReadContext(out _))
            {
                MediaLibrarySnapshot snapshot = new(first, [], [], complete: false);
                _firstTiles = snapshot;
                FirstTilesReady?.Invoke(snapshot);
            }
            first = null;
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
        _cache.Discard();
        Volatile.Write(ref _context, context);
        _catalogSweep = null;
        _checkedVersion = null;
        _manifestOffset = 0;
        _firstTiles = null;
        _refused = null;
        _saved = null;
        _write = null;
        if (_projection == null) return;
        _projection = null;
        Changed?.Invoke();
    }

    private void Publish(ArchiveIndexProjection current, IndexContext context)
    {
        bool changed = !ReferenceEquals(current, _projection);
        if (changed) _cachePreview = null;
        _projection = current;
        _firstTiles = null;
        PersistAndNotify(current, context.Scope, changed);
    }

    private void PersistAndNotify(ArchiveIndexProjection current, ArchiveIndexScope? scope, bool changed)
    {
        var limits = _limits();
        MediaLibraryIndexCacheWrite? previous = _write;
        if (scope != null && (!ReferenceEquals(current, _refused) || limits != _refusedLimits)
            && (!ReferenceEquals(current, _saved) || limits != _savedLimits || !_cache.IsCurrent))
        {
            _refused = null;
            _saved = null;
            try
            {
                var written = _cache.Save(scope, current, limits.Bytes, limits.Entries, limits.Threads, _lifetime);
                _write = written;
                if (written.Status is MediaLibraryIndexCacheWriteStatus.TooLarge or MediaLibraryIndexCacheWriteStatus.TooManyEntries)
                    (_refused, _refusedLimits) = (current, limits);
                else
                    (_saved, _savedLimits) = (current, limits);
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
