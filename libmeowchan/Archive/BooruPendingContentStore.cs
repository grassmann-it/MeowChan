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
    private const string FileName = "booru-content-pending.json";
    internal const string TemporaryFileName = "." + FileName + ".tmp";
    private const int MaximumBytes = 8 * 1024 * 1024;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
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
        if (next.Count == 0) File.Delete(_path);
        else
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(next.Select(pair => new Entry(pair.Key, pair.Value)));
            if (data.Length > MaximumBytes) throw new InvalidDataException("Too many unconfirmed Booru observations.");
            AtomicJsonFile.ReplaceUnderLease(_path, data, lease.EnsureDirectoryIdentity, CancellationToken.None);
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
                    || entry.Fields == 0 || (entry.Fields & ~Fields) != 0 || !result.TryAdd(entry.Post, entry.Fields)))
                    throw new InvalidDataException("Invalid pending Booru content observations.");
            }
            catch (JsonException error) { throw new InvalidDataException("Invalid pending Booru content observations.", error); }
        }
        Volatile.Write(ref _pending, result);
        return result;
    }
}
