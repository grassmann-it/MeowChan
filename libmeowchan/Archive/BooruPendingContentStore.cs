using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    // Only used in this journal. A prior interrupted request may have changed the original.
    internal const BooruPostClaimPresence RecheckOriginal = (BooruPostClaimPresence)(1 << 16);
    internal const string ProcessingFile = "booru-content-processing.json";
    private const string FileName = "booru-content-pending.json";
    internal const string TemporaryFileName = "." + FileName + ".tmp";
    private const int MaximumBytes = 8 * 1024 * 1024;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
    private readonly string _processing = Path.Combine(lease.ProfileDirectory, ProcessingFile);
    private int _requests;
    private HashSet<BooruPostKey>? _savedTabs;
    private RegularProfileFileIdentity? _tabsIdentity;

    // A cached row can survive without a catalog record. Keep new evidence for that row across restart.
    internal bool HasSavedTab(BooruPostKey key)
    {
        var identity = RegularProfileFile.TryGetIdentity(Path.Combine(lease.ProfileDirectory, BooruTabDocument.FileName));
        if (identity is null || identity != _tabsIdentity || _savedTabs is null)
        {
            try { _savedTabs = BooruTabDocument.CachedContent(lease.ProfileDirectory).Select(row => row.Item1).ToHashSet(); }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                // Older or damaged tabs are preserved. Recording the new evidence is safe for any later restoration.
                _savedTabs = null;
                return true;
            }
            _tabsIdentity = identity;
        }
        return _savedTabs.Contains(key);
    }
    private int _orphan = -1;
    private readonly HashSet<BooruPostKey> _undurable = new();

    // Access under the profile lease. Before any new provider request, publish a durable indication
    // that the next response may invalidate earlier evidence even if the disk subsequently fills.
    internal bool Interrupted
    {
        get
        {
            int state = Volatile.Read(ref _orphan);
            return state < 0 ? lease.RunExclusive(() =>
            {
                if (_orphan < 0) Volatile.Write(ref _orphan, RegularProfileFile.ReadBoundedText(_processing, 64) is null ? 0 : 1);
                return _orphan != 0;
            }) : state != 0;
        }
    }

    internal void Begin(Func<IReadOnlyList<BooruPostRecord>> posts)
    {
        if (Interrupted)
        {
            var next = new Dictionary<BooruPostKey, BooruPostClaimPresence>(Load());
            foreach (var post in posts())
            {
                var fields = post.Post.Fields & (Fields & ~BooruPostClaimPresence.Media);
                if (post.HasPendingOriginal || post.Post.Media.Any(media => media.Role == BooruPostClaimMediaRole.Original))
                    fields |= RecheckOriginal;
                next[post.Identity] = next.GetValueOrDefault(post.Identity) | fields | BooruPostClaimPresence.Rating;
            }
            foreach (var (key, fields) in BooruTabDocument.CachedContent(lease.ProfileDirectory))
                next[key] = next.GetValueOrDefault(key) | fields | BooruPostClaimPresence.Rating;
            Replace(next);
            Volatile.Write(ref _orphan, 0);
        }
        if (_requests == 0)
            AtomicJsonFile.ReplaceUnderLease(_processing, "1"u8.ToArray(), lease.EnsureDirectoryIdentity,
                CancellationToken.None, flushDirectory: true);
        _requests++;
    }

    internal void End()
    {
        if (--_requests == 0 && _undurable.Count == 0)
        {
            lease.EnsureDirectoryIdentity();
            File.Delete(_processing);
        }
    }

    internal void RequireDurability(BooruPostKey key) => _undurable.Add(key);
    internal void ConfirmDurability(BooruPostKey key) => _undurable.Remove(key);

    private sealed record Entry(BooruPostKey Post, BooruPostClaimPresence Fields);
    private Dictionary<BooruPostKey, BooruPostClaimPresence>? _pending;

    internal BooruPostClaimPresence For(BooruPostKey key) =>
        (Volatile.Read(ref _pending) ?? lease.RunExclusive(Load)).GetValueOrDefault(key);

    // All changes to the map and its file run under the same profile lease as the catalog replacement.
    internal void Set(BooruPostKey key, BooruPostClaimPresence fields)
    {
        var current = Load();
        if (current.GetValueOrDefault(key) == fields) return;
        var next = new Dictionary<BooruPostKey, BooruPostClaimPresence>(current);
        if (fields == 0) next.Remove(key);
        else next[key] = fields;
        Replace(next);
    }

    private void Replace(Dictionary<BooruPostKey, BooruPostClaimPresence> next)
    {
        if (next.Count == 0) File.Delete(_path);
        else
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(next.Select(pair => new Entry(pair.Key, pair.Value)));
            if (data.Length > MaximumBytes) throw new InvalidDataException("Too many unconfirmed Booru observations.");
            AtomicJsonFile.ReplaceUnderLease(_path, data, lease.EnsureDirectoryIdentity, CancellationToken.None, flushDirectory: true);
        }
        Volatile.Write(ref _pending, next);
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
                    || entry.Fields == 0 || (entry.Fields & ~(Fields | RecheckOriginal)) != 0 || !result.TryAdd(entry.Post, entry.Fields)))
                    throw new InvalidDataException("Invalid pending Booru content observations.");
            }
            catch (JsonException error) { throw new InvalidDataException("Invalid pending Booru content observations.", error); }
        }
        Volatile.Write(ref _pending, result);
        return result;
    }
}
