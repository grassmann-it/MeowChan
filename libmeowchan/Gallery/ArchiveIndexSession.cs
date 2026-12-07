using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

/// <summary>Shares the archive projection between the window's list, raster and background reconciliation.</summary>
internal sealed class ArchiveIndexSession
{
    private readonly object _gate = new();
    private readonly ArchiveIndexCache _cache;
    private readonly string _database;
    private readonly Func<CancellationToken, Task<ArchiveReader>> _openReader;
    private readonly Func<string> _mediaRoot;
    private readonly Func<(long Bytes, int Entries, int Threads)> _limits;
    private readonly CancellationToken _lifetime;
    private readonly MediaManifestCache _manifests;
    private ProfileDatabaseGate? _databaseGate;
    private long _databaseEpoch;
    private ArchiveIndexScope? _scope;
    private volatile MediaLibrarySnapshot? _current;
    private volatile MediaLibrarySnapshot? _firstTiles;
    private readonly TaskCompletionSource _cachePreviewReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile ArchiveIndexPreview? _cachePreview;
    private Task<MediaLibrarySnapshot>? _refresh;
    private bool _refreshForced;
    private volatile MediaLibraryIndexCacheWrite? _write;
    private MediaLibrarySnapshot? _refused;
    private (long Bytes, int Entries, int Threads) _refusedLimits;
    private MediaLibrarySnapshot? _saved;
    private (long Bytes, int Entries, int Threads) _savedLimits;

    internal ArchiveIndexSession(string profile, Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string> mediaRoot, Func<(long Bytes, int Entries, int Threads)> limits, CancellationToken lifetime,
        MediaManifestCache? manifests = null)
    {
        _cache = new(profile);
        _database = Path.Combine(Path.GetFullPath(profile), "archive.db");
        _openReader = openReader;
        _mediaRoot = mediaRoot;
        _limits = limits;
        _lifetime = lifetime;
        _manifests = manifests ?? new(profileDirectory: profile, lifetime: lifetime);
        Initial = Task.Run(Load);
    }

    internal string DatabasePath => _database;
    internal Task<MediaLibrarySnapshot?> Initial { get; }
    internal MediaLibrarySnapshot? Current => _current;
    internal MediaLibrarySnapshot? FirstTiles => _firstTiles;
    internal MediaLibraryIndexCacheWrite? CacheWrite => _write;
    internal event Action? Changed;
    internal event Action<MediaLibrarySnapshot>? FirstTilesReady;

    internal async Task<MediaLibrarySnapshot?> ReadAsync(CancellationToken token)
    {
        await Initial.WaitAsync(token).ConfigureAwait(false);
        return _current;
    }

    internal async Task<ArchiveIndexPreview?> ReadCachePreviewAsync(CancellationToken token)
    {
        await _cachePreviewReady.Task.WaitAsync(token).ConfigureAwait(false);
        return !_lifetime.IsCancellationRequested && _databaseGate?.Epoch == _databaseEpoch ? _cachePreview : null;
    }

    private MediaLibrarySnapshot? Load()
    {
        try
        {
            _lifetime.ThrowIfCancellationRequested();
            ProfileDatabaseGate gate = _databaseGate = ProfileDatabaseGate.ForDatabase(_database);
            _databaseEpoch = gate.Epoch;
            _cache.RetireLegacy();
            _scope = ReadScope();
            if (_scope == null) return null;
            var cached = _cache.Load(_scope, _limits().Bytes, _lifetime, preview =>
            {
                if (_databaseEpoch != gate.Epoch || _scope != ReadScope()) return;
                _cachePreview = preview;
                _cachePreviewReady.TrySetResult();
            });
            if (cached != null && _databaseEpoch == gate.Epoch && _scope == ReadScope()) _current = cached;
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
        finally
        {
            if (_current == null) _cachePreview = null;
            _cachePreviewReady.TrySetResult();
        }
        return _current;
    }

    /// <summary>A caller can end its wait while the window continues to warm the shared projection.</summary>
    internal Task<MediaLibrarySnapshot> RefreshAsync(bool force = false)
    {
        lock (_gate)
        {
            if (_refresh is { IsCompleted: false } running)
            {
                if (!force || _refreshForced) return running;
                _refreshForced = true;
                return _refresh = RefreshAfterAsync(running);
            }
            _refreshForced = force;
            return _refresh = Task.Run(() => RefreshCoreAsync(force), _lifetime);
        }
    }

    private async Task<MediaLibrarySnapshot> RefreshAfterAsync(Task<MediaLibrarySnapshot> running)
    {
        await ((Task)running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        _lifetime.ThrowIfCancellationRequested();
        return await Task.Run(() => RefreshCoreAsync(force: true), _lifetime).ConfigureAwait(false);
    }

    internal Task DrainAsync()
    {
        lock (_gate) return Task.WhenAll(Initial, (Task?)_refresh ?? Task.CompletedTask);
    }

    private async Task<MediaLibrarySnapshot> RefreshCoreAsync(bool force)
    {
        await Initial.ConfigureAwait(false);
        _lifetime.ThrowIfCancellationRequested();
        ProfileDatabaseGate gate = _databaseGate!;
        ArchiveIndexScope? scope = ReadScope();
        long epoch = gate.Epoch;
        MediaLibrarySnapshot? prior = _current;
        if (_scope != scope || _databaseEpoch != epoch)
        {
            _cache.Discard();
            _scope = scope;
            _databaseEpoch = epoch;
            _firstTiles = null;
            _cachePreview = null;
            _refused = null;
            _saved = null;
            _write = null;
            prior = null;
            if (_current != null) { _current = null; Changed?.Invoke(); }
        }

        _manifests.Invalidate();
        MediaLibrarySnapshot built;
        try
        {
            built = await MediaLibraryIndexBuilder.BuildAsync(_openReader, _manifests, force ? null : prior,
                cancellationToken: _lifetime, publishFirstTiles: prior == null ? PublishFirstTiles : null).ConfigureAwait(false);
        }
        catch (FileNotFoundException) { built = MediaLibrarySnapshot.Empty; }

        _lifetime.ThrowIfCancellationRequested();
        if (epoch != gate.Epoch || scope != ReadScope())
        {
            _cache.Discard();
            _scope = null;
            _firstTiles = null;
            _cachePreview = null;
            _current = null;
            Changed?.Invoke();
            return MediaLibrarySnapshot.Empty;
        }

        var limits = _limits();
        bool changed = prior == null || prior.Complete != built.Complete || !MediaLibrarySnapshot.SameContent(prior, built)
            || !prior.ArchiveThreads.SequenceEqual(built.ArchiveThreads) || !prior.Warnings.SequenceEqual(built.Warnings);
        MediaLibrarySnapshot current = changed ? built : prior!;
        if (changed && prior != null)
        {
            _firstTiles = null;
            _cachePreview = null;
        }
        _current = current;

        MediaLibraryIndexCacheWrite? previousWrite = _write;
        if (scope != null && (!ReferenceEquals(current, _refused) || limits != _refusedLimits))
        {
            if (ReferenceEquals(current, _saved) && limits == _savedLimits && _cache.IsCurrent && _write is { } saved)
                _write = saved with { Status = MediaLibraryIndexCacheWriteStatus.Unchanged };
            else
            {
                try
                {
                    var written = _cache.Save(scope, current, limits.Bytes, limits.Entries, limits.Threads, _lifetime);
                    _write = written;
                    if (written.Status is MediaLibraryIndexCacheWriteStatus.TooLarge or MediaLibraryIndexCacheWriteStatus.TooManyEntries)
                    {
                        (_refused, _refusedLimits) = (current, limits);
                        _saved = null;
                    }
                    else
                    {
                        _refused = null;
                        (_saved, _savedLimits) = (current, limits);
                    }
                }
                catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { _write = null; }
            }
        }
        bool warningChanged = (previousWrite?.NearOrOverLimit, previousWrite?.LimitBytes)
            != (_write?.NearOrOverLimit, _write?.LimitBytes);
        if (changed || warningChanged) Changed?.Invoke();
        return current;
    }

    private Task PublishFirstTiles(MediaLibrarySnapshot first)
    {
        // A window can finish warming the archive before Media is first selected.
        _firstTiles = first;
        FirstTilesReady?.Invoke(first);
        return Task.CompletedTask;
    }

    private ArchiveIndexScope? ReadScope()
    {
        if (RegularProfileFile.TryGetIdentity(_database) is not { } identity) return null;
        string root = _mediaRoot();
        return new(_database, identity.Device, identity.Inode, identity.InodeHigh, root, DownloadRootBinding.Capture(root)?.Volume);
    }
}
