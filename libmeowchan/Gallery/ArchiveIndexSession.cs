using System;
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
    private volatile MediaLibrarySnapshot? _current;
    private volatile MediaLibrarySnapshot? _firstTiles;
    private ArchiveIndexDelta? _projection;
    private Task<MediaLibrarySnapshot>? _refresh;
    private Request _refreshRequest;
    private bool _indexRequested;
    private volatile MediaLibraryIndexCacheWrite? _write;
    private MediaLibrarySnapshot? _refused;
    private (long Bytes, int Entries, int Threads) _refusedLimits;
    private MediaLibrarySnapshot? _saved;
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
    internal MediaLibrarySnapshot? Current => _current;
    internal MediaLibrarySnapshot? FirstTiles => _firstTiles;
    internal MediaLibraryIndexCacheWrite? CacheWrite => _write;
    internal event Action? Changed;
    internal event Action<MediaLibrarySnapshot>? FirstTilesReady;

    internal async Task<MediaLibrarySnapshot?> ReadAsync(CancellationToken token)
    {
        await Initial.WaitAsync(token).ConfigureAwait(false);
        if (_current == null) return null;
        IndexContext? context = Volatile.Read(ref _context);
        return await Task.Run(() => context == ReadContext(out _) && ReferenceEquals(context, Volatile.Read(ref _context))
            ? _current : null, token).ConfigureAwait(false);
    }

    private void Load()
    {
        _databaseGate = ProfileDatabaseGate.ForDatabase(_database);
        _cache.RetireLegacy();
        try
        {
            _context = ReadContext(out _);
            if (_context.Scope is not { } scope) return;
            var limits = _limits();
            MediaLibrarySnapshot? cached = _cache.Load(scope, limits.Bytes, _lifetime);
            if (cached == null || _context != ReadContext(out _)) return;
            SetCurrent(cached);
            _write = _cache.LoadedWrite(limits.Bytes);
            if (cached.Entries.Count <= limits.Entries && cached.ArchiveThreads.Count <= limits.Threads)
                (_saved, _savedLimits) = (cached, limits);
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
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

        if (request == Request.Force || _current == null && (request == Request.Ensure || _indexRequested))
        {
            _indexRequested = true;
            _manifests.Invalidate();
            MediaLibrarySnapshot built = MediaLibrarySnapshot.Empty;
            if (context.DatabaseExists)
            {
                Interlocked.Increment(ref _fullBuilds);
                try
                {
                    built = await MediaLibraryIndexBuilder.BuildAsync(_openReader, _manifests,
                        cancellationToken: _lifetime, publishFirstTiles: _current == null ? PublishFirstTiles : null)
                        .ConfigureAwait(false);
                }
                catch (FileNotFoundException) { }
            }

            _lifetime.ThrowIfCancellationRequested();
            IndexContext after = ReadContext(out CatalogVersion afterVersion);
            if (after != context) { Reset(after); return MediaLibrarySnapshot.Empty; }

            _catalogSweep = null;
            _checkedVersion = built.Complete && version.CanVerify && version == afterVersion ? version : null;
            _lastCatalogCheck = Stopwatch.GetTimestamp();
            bool changed = _current is not { } previous || previous.Complete != built.Complete
                || !MediaLibrarySnapshot.SameContent(previous, built)
                || !previous.ArchiveThreads.SequenceEqual(built.ArchiveThreads) || !previous.Warnings.SequenceEqual(built.Warnings);
            Publish(changed ? built : _current!, context);
        }
        else if (request <= Request.External)
            await ReconcileCoreAsync(request == Request.External, context, version).ConfigureAwait(false);
        else if (_current != null) PersistAndNotify(_current, context.Scope, changed: false);

        return _current ?? MediaLibrarySnapshot.Empty;
    }

    private void Reset(IndexContext context)
    {
        _cache.Discard();
        _context = context;
        _catalogSweep = null;
        _checkedVersion = null;
        _manifestOffset = 0;
        _firstTiles = null;
        _refused = null;
        _saved = null;
        _write = null;
        if (_current == null) return;
        _projection = null;
        _current = null;
        Changed?.Invoke();
    }

    private void SetCurrent(MediaLibrarySnapshot current)
    {
        _indexRequested = true;
        _projection = new(current);
        _current = current;
    }

    private void Publish(MediaLibrarySnapshot current, IndexContext context)
    {
        bool changed = !ReferenceEquals(current, _current);
        if (changed) SetCurrent(current);
        _firstTiles = null;
        PersistAndNotify(current, context.Scope, changed);
    }

    private void PersistAndNotify(MediaLibrarySnapshot current, ArchiveIndexScope? scope, bool changed)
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

    private Task PublishFirstTiles(MediaLibrarySnapshot first)
    {
        _firstTiles = first;
        FirstTilesReady?.Invoke(first);
        return Task.CompletedTask;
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
