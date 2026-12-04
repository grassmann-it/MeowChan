using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Archive;

/// <summary>A write-ahead fence for catalog observations. Only identities and the fields needing
/// confirmation survive a failed replacement. Readers share the last published map across stores.</summary>
internal sealed class BooruPendingContentStore(ProfileLease lease)
{
    internal const BooruPostClaimPresence Fields = BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags
        | BooruPostClaimPresence.Score | BooruPostClaimPresence.Media;
    // A previous session may have received a withdrawal, but we have no per-post evidence
    // of one. Require a fresh media observation before releasing this field.
    internal const BooruPostClaimPresence UnknownMedia = (BooruPostClaimPresence)(1 << 29);
    private const BooruPostClaimPresence InterruptedFields = (Fields & ~BooruPostClaimPresence.Media) | UnknownMedia;
    private const string FileName = "booru-content-pending.json";
    internal const string TemporaryFileName = "." + FileName + ".tmp";
    private const int MaximumBytes = 8 * 1024 * 1024;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
    private sealed record Entry(BooruPostKey Post, BooruPostClaimPresence Fields);
    private Dictionary<BooruPostKey, BooruPostClaimPresence>? _pending;

    private readonly Dictionary<(string Source, string Instance), Session> _sessions = new();
    private readonly HashSet<BooruPostKey> _unrecorded = new();
    private readonly ConcurrentDictionary<(string Source, string Instance), byte> _checkedScopes = new();
    private bool _mapNeedsSave;

    internal sealed class Session(ProfileLease owner, string marker)
    {
        internal string Marker { get; } = marker;
        private int _active;
        internal bool HasObservations => Volatile.Read(ref _active) != 0;
        internal void Enter() => owner.RunExclusive(() => Interlocked.Increment(ref _active));
        internal void Leave() => Interlocked.Decrement(ref _active);
    }

    private string Marker(string source, string instance)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\0" + instance)));
        return Path.Combine(lease.ProfileDirectory, ".booru-observations-" + id);
    }

    // Arm the scope before its provider can deliver a response. Even an ENOSPC on the
    // first per-post write leaves evidence on disk. A passive reader also honors an
    // interrupted scope before any provider queues have been constructed.
    internal Session BeginSession(string source, string instance, Func<IEnumerable<BooruPostKey>> storedPosts)
    {
        var scope = (source, instance);
        if (_sessions.TryGetValue(scope, out var active)) return active;
        string marker = Marker(source, instance);
        if (RegularProfileFile.ReadBoundedText(marker, 8) != null)
        {
            var next = new Dictionary<BooruPostKey, BooruPostClaimPresence>(Load());
            foreach (var post in storedPosts().Where(post => post.SourceId == source && post.InstanceId == instance))
                next[post] = next.GetValueOrDefault(post) | InterruptedFields;
            if (next.Count != 0)
            {
                try { Save(next); }
                catch (IOException)
                {
                    // The marker is already durable. Keep its expansion in memory
                    // until a later confirmation can save the whole map.
                    Volatile.Write(ref _pending, next);
                    _mapNeedsSave = true;
                }
            }
        }
        else AtomicJsonFile.ReplaceUnderLease(marker, "open"u8.ToArray(), lease.EnsureDirectoryIdentity,
            CancellationToken.None, flushDirectory: true);
        var session = new Session(lease, marker);
        _sessions.Add(scope, session);
        _checkedScopes.TryAdd(scope, 0);
        if (_sessions.Count == 1) lease.Closing += CloseSessions;
        return session;
    }

    private void CloseSessions()
    {
        foreach (var (scope, session) in _sessions)
        {
            if (_mapNeedsSave || session.HasObservations
                || _unrecorded.Any(post => post.SourceId == scope.Source && post.InstanceId == scope.Instance)) continue;
            try
            {
                lease.EnsureDirectoryIdentity();
                File.Delete(session.Marker);
            }
            catch (Exception error) when (BooruCatalogPersistenceException.IsStoreWriteFailure(error))
            { /* An uncertain session stays fenced across restart. */ }
        }
    }

    internal BooruPostClaimPresence For(BooruPostKey key)
    {
        var scope = (key.SourceId, key.InstanceId);
        if (_checkedScopes.ContainsKey(scope) && Volatile.Read(ref _pending) is { } known)
            return known.GetValueOrDefault(key);
        return lease.RunExclusive(() =>
        {
            if (!_checkedScopes.ContainsKey(scope))
            {
                if (RegularProfileFile.ReadBoundedText(Marker(scope.SourceId, scope.InstanceId), 8) != null)
                    return InterruptedFields;
                _checkedScopes.TryAdd(scope, 0);
            }
            return Load().GetValueOrDefault(key);
        });
    }

    internal void RecordFailure(BooruPostKey key) => _unrecorded.Add(key);

    // All changes to the map and its file run under the same profile lease as the catalog replacement.
    internal void Set(BooruPostKey key, BooruPostClaimPresence fields)
    {
        var current = Load();
        if (!_mapNeedsSave && current.GetValueOrDefault(key) == fields)
        {
            _unrecorded.Remove(key);
            return;
        }
        _unrecorded.Add(key);
        var next = new Dictionary<BooruPostKey, BooruPostClaimPresence>(current);
        if (fields == 0) next.Remove(key);
        else next[key] = fields;
        Save(next);
        _unrecorded.Remove(key);
    }

    private void Save(Dictionary<BooruPostKey, BooruPostClaimPresence> next)
    {
        if (next.Count == 0) File.Delete(_path);
        else
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(next.Select(pair => new Entry(pair.Key, pair.Value)));
            if (data.Length > MaximumBytes) throw new InvalidDataException("Too many unconfirmed Booru observations.");
            AtomicJsonFile.ReplaceUnderLease(_path, data, lease.EnsureDirectoryIdentity, CancellationToken.None, flushDirectory: true);
        }
        Volatile.Write(ref _pending, next);
        _mapNeedsSave = false;
    }

    private Dictionary<BooruPostKey, BooruPostClaimPresence> Load()
    {
        if (_pending is { } current) return current;
        Dictionary<BooruPostKey, BooruPostClaimPresence> result = new();
        if (RegularProfileFile.ReadBoundedText(_path, MaximumBytes) is { } json)
        {
            try
            {
                var entries = JsonSerializer.Deserialize<Entry[]>(json);
                if (entries is null || entries.Any(entry => entry is null || !entry.Post.IsValid
                    || entry.Fields == 0 || (entry.Fields & ~(Fields | UnknownMedia)) != 0 || !result.TryAdd(entry.Post, entry.Fields)))
                    throw new InvalidDataException("Invalid pending Booru content observations.");
            }
            catch (JsonException error) { throw new InvalidDataException("Invalid pending Booru content observations.", error); }
        }
        Volatile.Write(ref _pending, result);
        return result;
    }
}
