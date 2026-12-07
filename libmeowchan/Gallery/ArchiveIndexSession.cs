using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

internal readonly record struct ArchiveIndexWork(long FullBuilds, long CatalogPages, long ThreadReads, long ManifestChecks);

/// <summary>Shares the archive projection between the window's list, raster and background reconciliation.</summary>
internal sealed class ArchiveIndexSession
{
    internal const int ManifestChecksPerPoll = 64;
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
    private long _databaseEpoch;
    private ArchiveIndexScope? _scope;
    private string? _root;
    private CatalogStamp? _catalogStamp;
    private int _manifestOffset;
    private volatile ArchiveIndexProjection? _projection;
    private volatile MediaLibrarySnapshot? _firstTiles;
    private volatile bool _validated;
    private Task? _initial;
    private Task? _refresh;
    private RefreshKind _refreshKind;
    private bool _requestedBuild;
    private HashSet<ResourceId> _dirty = new();
    private volatile MediaLibraryIndexCacheWrite? _write;
    private (long Bytes, int Entries, int Threads) _savedLimits;
    private long _fullBuilds, _catalogPages, _threadReads, _manifestChecks;

    private enum RefreshKind { Poll, Verify, Force }

    private readonly record struct CatalogStamp(RegularProfileFileIdentity? Database, RegularProfileFileIdentity? Wal,
        bool Exists, bool Reliable);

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
    }

    internal string DatabasePath => _database;
    internal MediaLibrarySnapshot? Current => _projection?.Snapshot;
    internal MediaLibrarySnapshot? ReadValidated() => _validated && ScopeMatches() ? Current : null;
    internal MediaLibrarySnapshot? FirstTiles => _firstTiles;
    internal MediaLibraryIndexCacheWrite? CacheWrite => _write;
    internal ArchiveIndexWork Work => new(Interlocked.Read(ref _fullBuilds), Interlocked.Read(ref _catalogPages),
        Interlocked.Read(ref _threadReads), Interlocked.Read(ref _manifestChecks));
    internal event Action? Changed;
    internal event Action<MediaLibrarySnapshot>? FirstTilesReady;

    private Task StartInitial() => _initial ??= Task.Run(Load, _lifetime);

    internal async Task<MediaLibrarySnapshot?> ReadAsync(CancellationToken token)
    {
        Task ready;
        lock (_gate) ready = StartInitial();
        await ready.WaitAsync(token).ConfigureAwait(false);
        return Current;
    }

    private void Load()
    {
        ProfileDatabaseGate gate = _databaseGate = ProfileDatabaseGate.ForDatabase(_database);
        _databaseEpoch = gate.Epoch;
        _cache.RetireLegacy();
        try
        {
            _root = _mediaRoot();
            _scope = ReadScope(ReadCatalogStamp(), _root);
            if (_scope == null) return;
            var cached = _cache.Load(_scope, _limits().Bytes, _lifetime);
            if (cached != null && ScopeMatches()) _projection = cached;
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
    }

    internal bool MarkDirty(ResourceId thread)
    {
        lock (_gate)
        {
            return (_projection != null || _requestedBuild) && _dirty.Add(thread);
        }
    }

    /// <summary>A caller can end its wait while the window continues to warm the shared projection.</summary>
    internal async Task<MediaLibrarySnapshot> RefreshAsync(bool force = false)
    {
        Task work;
        lock (_gate)
        {
            _requestedBuild = true;
            work = QueueRefresh(force ? RefreshKind.Force : RefreshKind.Verify);
        }
        await work.ConfigureAwait(false);
        return Current ?? MediaLibrarySnapshot.Empty;
    }

    internal Task PollAsync()
    {
        lock (_gate) return _projection == null && !_requestedBuild ? Task.CompletedTask : QueueRefresh(RefreshKind.Poll);
    }

    private Task QueueRefresh(RefreshKind kind)
    {
        if (_refresh is { IsCompleted: false } running)
        {
            if (kind <= _refreshKind) return running;
            _refreshKind = kind;
            return _refresh = RefreshAfterAsync(running, kind);
        }
        _refreshKind = kind;
        Task initial = StartInitial();
        return _refresh = Task.Run(() => RefreshCoreAsync(initial, kind), _lifetime);
    }

    private async Task RefreshAfterAsync(Task running, RefreshKind kind)
    {
        await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        await RefreshCoreAsync(Task.CompletedTask, kind).ConfigureAwait(false);
    }

    internal Task DrainAsync()
    {
        lock (_gate) return Task.WhenAll(_initial ?? Task.CompletedTask, _refresh ?? Task.CompletedTask);
    }

    private async Task RefreshCoreAsync(Task initial, RefreshKind kind)
    {
        await initial.ConfigureAwait(false);
        _lifetime.ThrowIfCancellationRequested();
        CatalogStamp stamp = ReadCatalogStamp();
        string root = _mediaRoot();
        long epoch = _databaseGate!.Epoch;
        ArchiveIndexScope? scope = ReadScope(stamp, root);
        if (_scope != scope || _root != root || _databaseEpoch != epoch)
        {
            _cache.Discard();
            _scope = scope;
            _root = root;
            _databaseEpoch = epoch;
            _catalogStamp = null;
            _manifestOffset = 0;
            _validated = false;
            _write = null;
            if (_projection != null) { _projection = null; Changed?.Invoke(); }
        }

        HashSet<ResourceId> dirty;
        lock (_gate)
        {
            dirty = _dirty;
            _dirty = new();
        }

        ArchiveIndexProjection? prior = _projection;
        try
        {
            ArchiveIndexProjection? next = prior;
            bool reconcileCatalog = _catalogStamp != stamp || !stamp.Reliable;
            bool full = stamp.Exists && (kind == RefreshKind.Force || prior == null);
            if (stamp.Exists)
            {
                _manifests.Invalidate();
                if (full)
                {
                    Interlocked.Increment(ref _fullBuilds);
                    next = await BuildAllAsync(prior).ConfigureAwait(false);
                }
                else
                {
                    FindChangedManifests(prior!, dirty, kind != RefreshKind.Poll);
                    if (reconcileCatalog || dirty.Count != 0)
                        next = await ApplyDeltaAsync(prior!, dirty, reconcileCatalog).ConfigureAwait(false);
                }
            }
            else
            {
                next ??= new(ImmutableDictionary<ResourceId, ArchiveThreadBlock>.Empty);
            }

            _lifetime.ThrowIfCancellationRequested();
            if (!ScopeMatches())
            {
                _validated = false;
                _projection = null;
                _catalogStamp = null;
                _write = null;
                Changed?.Invoke();
                return;
            }

            // Pages and thread reads are short transactions. If a capture moved a row
            // during a pass, the next pass compares revisions against the published blocks.
            _catalogStamp = stamp;
            _projection = next;
            if (kind != RefreshKind.Poll || full) _validated = true;
            bool changed = !ReferenceEquals(prior, next);
            bool warningChanged = Save(scope, next!, changed);
            if (changed || warningChanged) Changed?.Invoke();
        }
        catch
        {
            lock (_gate) _dirty.UnionWith(dirty);
            throw;
        }
        finally { _firstTiles = null; }
    }

    private async Task<ArchiveIndexProjection> BuildAllAsync(ArchiveIndexProjection? prior)
    {
        await using ArchiveReader reader = await _openReader(_lifetime).ConfigureAwait(false);
        var blocks = ImmutableDictionary.CreateBuilder<ResourceId, ArchiveThreadBlock>();
        Queue<MediaLibraryEntry>? first = prior == null ? new(128) : null;
        int firstPresent = 0;
        ArchiveThreadCursor? cursor = null;
        while (true)
        {
            Interlocked.Increment(ref _catalogPages);
            var page = await reader.ReadArchiveIndexBuildPageAsync(cursor, _lifetime).ConfigureAwait(false);
            foreach (var (summary, _) in page)
            {
                ArchiveThreadBlock? previousBlock = prior?.ById.GetValueOrDefault(summary.Id);
                ArchiveThreadBlock? block = await ReadBlockAsync(reader, summary.Id, previousBlock, summary,
                    first != null ? ObserveFirst : null, rebuildEntries: true).ConfigureAwait(false);
                if (block != null) blocks[summary.Id] = block;
            }
            if (page.Count < ArchiveReader.MediaIndexPageSize) break;
            cursor = page[^1].Cursor;
        }
        var result = blocks.ToImmutable();
        if (prior != null && prior.ById.Count == result.Count
            && result.All(pair => ReferenceEquals(pair.Value, prior.ById.GetValueOrDefault(pair.Key)))) return prior;
        return new(result);

        void ObserveFirst(MediaLibraryEntry entry)
        {
            if (first == null || BooruMediaIdentity.IsProviderNamespace(entry.Thread)) return;
            if (first.Count == 128) first.Dequeue();
            first.Enqueue(entry);
            if (entry.Presence != MediaLibraryPresence.Present || ++firstPresent != 64) return;
            if (ScopeMatches())
            {
                MediaLibrarySnapshot snapshot = new(first, [], [], complete: false);
                _firstTiles = snapshot;
                FirstTilesReady?.Invoke(snapshot);
            }
            first = null;
        }
    }

    private void FindChangedManifests(ArchiveIndexProjection prior, HashSet<ResourceId> dirty, bool verifyAll)
    {
        int count = prior.Blocks.Count;
        if (count == 0) return;
        int checks = verifyAll ? count : Math.Min(count, ManifestChecksPerPoll);
        for (int i = 0; i < checks; i++)
        {
            _lifetime.ThrowIfCancellationRequested();
            if (_manifestOffset >= count) _manifestOffset = 0;
            var block = prior.Blocks[_manifestOffset++];
            if (dirty.Contains(block.Summary.Id)) continue;
            Interlocked.Increment(ref _manifestChecks);
            if (block.State is not { } state || !MediaLibraryIndexBuilder.ManifestsUnchanged(state, _manifests, _lifetime))
                dirty.Add(block.Summary.Id);
        }
    }

    private async Task<ArchiveIndexProjection> ApplyDeltaAsync(ArchiveIndexProjection prior, HashSet<ResourceId> dirty, bool reconcileCatalog)
    {
        await using ArchiveReader reader = await _openReader(_lifetime).ConfigureAwait(false);
        var blocks = prior.ById.ToBuilder();
        if (reconcileCatalog)
        {
            HashSet<ResourceId> missing = new(prior.ById.Keys);
            ResourceId? cursor = null;
            while (true)
            {
                Interlocked.Increment(ref _catalogPages);
                var page = await reader.ReadArchiveIndexRevisionsAsync(cursor, _lifetime).ConfigureAwait(false);
                foreach (var row in page)
                {
                    missing.Remove(row.Id);
                    if (!prior.ById.TryGetValue(row.Id, out var block) || block.Summary.Revision != row.Revision
                        || block.Summary.FirstSeenAt != row.FirstSeenAt) dirty.Add(row.Id);
                }
                if (page.Count < ArchiveReader.MediaIndexPageSize) break;
                cursor = page[^1].Id;
            }
            foreach (ResourceId id in missing)
            {
                blocks.Remove(id);
                dirty.Remove(id);
            }
        }

        foreach (ResourceId id in dirty)
        {
            _lifetime.ThrowIfCancellationRequested();
            ArchiveThreadBlock? block = await ReadBlockAsync(reader, id, prior.ById.GetValueOrDefault(id)).ConfigureAwait(false);
            if (block == null) blocks.Remove(id);
            else blocks[id] = block;
        }
        var result = blocks.ToImmutable();
        return ReferenceEquals(result, prior.ById) ? prior : new(result);
    }

    private async Task<ArchiveThreadBlock?> ReadBlockAsync(ArchiveReader reader, ResourceId id, ArchiveThreadBlock? previous,
        ArchiveThreadSummary? known = null, Action<MediaLibraryEntry>? observe = null, bool rebuildEntries = false)
    {
        try
        {
            Interlocked.Increment(ref _threadReads);
            ArchivedThreadView? view = await reader.ReadThreadMediaAsync(id, _lifetime).ConfigureAwait(false);
            if (view == null) return null;
            known = view.Summary;
            List<string> warnings = new();
            var (state, manifests) = await MediaLibraryIndexBuilder.ReadThreadManifestsAsync(known, view.MediaDirectories,
                _manifests, warnings.Add, _lifetime).ConfigureAwait(false);
            if (previous is { Complete: true, State: { } priorState } && previous.Summary == known
                && state.Complete && !rebuildEntries && MediaLibraryIndexBuilder.SameState(priorState, state))
                return (previous with { State = state }).ReuseIfEqual(previous);

            List<MediaLibraryEntry> entries = new();
            foreach (var entry in MediaLibraryIndexBuilder.EntriesOf(view, manifests, _lifetime))
            {
                entries.Add(entry);
                observe?.Invoke(entry);
            }
            return new ArchiveThreadBlock(known, state, entries.ToArray()) { Warnings = warnings.AsReadOnly() }.ReuseIfEqual(previous);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            ArchiveThreadSummary? summary = known ?? previous?.Summary;
            if (summary == null) throw;
            return new ArchiveThreadBlock(summary, null, [])
            {
                Warnings = [MediaLibraryIndexBuilder.Describe(id) + ": thread could not be read."]
            }.ReuseIfEqual(previous);
        }
    }

    private bool Save(ArchiveIndexScope? scope, ArchiveIndexProjection index, bool changed)
    {
        if (scope == null) return false;
        var limits = _limits();
        var previous = _write;
        if (!changed && limits == _savedLimits && previous != null)
        {
            if (previous.Status is MediaLibraryIndexCacheWriteStatus.TooLarge or MediaLibraryIndexCacheWriteStatus.TooManyEntries)
                return false;
            if (_cache.IsCurrent)
            {
                if (previous.Status != MediaLibraryIndexCacheWriteStatus.Unchanged)
                    _write = previous with { Status = MediaLibraryIndexCacheWriteStatus.Unchanged };
                return false;
            }
        }

        try
        {
            _write = _cache.Save(scope, index, limits.Bytes, limits.Entries, limits.Threads, _lifetime);
            _savedLimits = limits;
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { _write = null; }
        return (previous?.NearOrOverLimit, previous?.LimitBytes) != (_write?.NearOrOverLimit, _write?.LimitBytes);
    }

    private bool ScopeMatches()
    {
        string root = _mediaRoot();
        return _databaseEpoch == _databaseGate!.Epoch && _root == root && _scope == ReadScope(ReadCatalogStamp(), root);
    }

    private CatalogStamp ReadCatalogStamp()
    {
        var database = RegularProfileFile.TryGetIdentity(_database);
        var wal = RegularProfileFile.TryGetIdentity(_wal);
        bool exists = database != null || File.Exists(_database);
        bool reliable = (!exists || database != null) && (wal != null || !File.Exists(_wal));
        return new(database, wal, exists, reliable);
    }

    private ArchiveIndexScope? ReadScope(CatalogStamp stamp, string root) => stamp.Database is { } identity
        ? new(_database, identity.Device, identity.Inode, identity.InodeHigh, root, DownloadRootBinding.Capture(root)?.Volume)
        : null;
}
