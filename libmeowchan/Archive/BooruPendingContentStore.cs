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
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Archive;

/// <summary>A write-ahead fence for catalog observations. Only identities and the fields needing
/// confirmation survive a failed replacement. Readers share the last published map across stores.</summary>
internal sealed class BooruPendingContentStore(ProfileLease lease)
{
    internal const BooruPostClaimPresence Fields = BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags
        | BooruPostClaimPresence.Score | BooruPostClaimPresence.Media;
    // Only used in this journal. An interrupted observation may have changed the original.
    internal const BooruPostClaimPresence RecheckOriginal = (BooruPostClaimPresence)(1 << 16);
    internal const BooruPostClaimPresence LegacyUnknownMedia = (BooruPostClaimPresence)(1 << 29);
    private const BooruPostClaimPresence ContentFields = Fields & ~BooruPostClaimPresence.Media;
    // Legacy global marker from earlier builds; still recognized on startup and retired once materialized.
    internal const string ProcessingFile = "booru-content-processing.json";
    internal const string ObservationMarkerPrefix = ".booru-observations-";
    internal const string FileName = "booru-content-pending.json";
    internal const string TemporaryFileName = "." + FileName + ".tmp";
    private const int MaximumBytes = 8 * 1024 * 1024;
    private const int MarkerMaximumBytes = 4096;
    private const int MaximumPostScopedMarkers = 32;
    private static readonly Dictionary<BooruPostKey, BooruPostClaimPresence> EmptyPending = new();
    private static readonly HashSet<BooruPostKey> EmptySavedTabs = new();
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
    private readonly string _processing = Path.Combine(lease.ProfileDirectory, ProcessingFile);
    private readonly Dictionary<(string Source, string Instance), ScopeTracker> _scopes = new();
    private readonly ConcurrentDictionary<(string Source, string Instance), byte> _cleanScopes = new();
    private readonly HashSet<BooruPostKey> _undurable = new();
    private Dictionary<BooruPostKey, BooruPostClaimPresence>? _pending;
    private int _legacyOrphan = -1;
    private HashSet<BooruPostKey>? _savedTabs;
    private RegularProfileFileIdentity? _tabsIdentity;

    // A cached row can survive without a catalog record. Keep new evidence for that row across restart.
    internal bool HasSavedTab(BooruPostKey key)
    {
        var identity = RegularProfileFile.TryGetIdentity(Path.Combine(lease.ProfileDirectory, BooruTabDocument.FileName));
        if (identity is null || identity != _tabsIdentity || _savedTabs is null)
        {
            try
            {
                HashSet<string> interned = new(StringComparer.Ordinal) { BooruPostKey.DefaultInstance };
                HashSet<BooruPostKey>? keys = null;
                foreach (var (rowKey, _) in BooruTabDocument.CachedContent(lease.ProfileDirectory))
                    (keys ??= new HashSet<BooruPostKey>()).Add(InternKey(rowKey, interned));
                _savedTabs = keys ?? EmptySavedTabs;
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or ProfileDocumentTooLargeException)
            {
                // Older or damaged tabs are preserved. Recording the new evidence is safe for any later restoration.
                _savedTabs = null;
                return true;
            }
            _tabsIdentity = identity;
        }
        return _savedTabs.Contains(key);
    }

    /// <summary>
    /// Drops cached saved-tab keys and non-empty pending dictionaries while keeping all durability fences
    /// (<see cref="_undurable"/>, <see cref="_scopes"/>, <see cref="_legacyOrphan"/>) intact. Setting
    /// <see cref="_pending"/> to null makes <see cref="IsKnownClear"/> fail closed until the next lookup reloads disk.
    /// Caller holds the profile lease.
    /// </summary>
    internal void ReleaseHiddenCache()
    {
        _savedTabs = null;
        _tabsIdentity = null;
        if (Volatile.Read(ref _pending) is { Count: > 0 })
            Volatile.Write(ref _pending, null);
    }

    internal bool HasCachedSavedTabs => _savedTabs is not null;
    internal bool HasLoadedPendingMap => Volatile.Read(ref _pending) is not null;

    internal static string MarkerPath(string profileDirectory, string source, string instance)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\0" + instance)));
        return Path.Combine(profileDirectory, ObservationMarkerPrefix + id);
    }

    // Published markers are portable fences: the global name and the scoped hash contain no
    // profile path. Only unpublished AtomicJsonFile staging names may be dropped by snapshots.
    internal static bool IsLocalMarkerResidue(string name)
    {
        if (Path.GetFileName(name).Length != name.Length) return false;
        if (name.Equals("." + ProcessingFile + ".tmp", StringComparison.OrdinalIgnoreCase)
            || name.Equals(TemporaryFileName, StringComparison.OrdinalIgnoreCase))
            return true;
        ReadOnlySpan<char> candidate = name.AsSpan();
        return candidate.StartsWith("." + ObservationMarkerPrefix, StringComparison.OrdinalIgnoreCase)
            && candidate.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            && IsSha256Hex(candidate[(1 + ObservationMarkerPrefix.Length)..^4]);
    }

    internal static bool IsPublishedFence(string name) =>
        name.Equals(ProcessingFile, StringComparison.OrdinalIgnoreCase)
        || name.Equals(FileName, StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith(ObservationMarkerPrefix, StringComparison.OrdinalIgnoreCase)
            && IsSha256Hex(name.AsSpan(ObservationMarkerPrefix.Length)));

    private static bool IsSha256Hex(ReadOnlySpan<char> value)
    {
        if (value.Length != 64) return false;
        foreach (char ch in value)
            if (!Uri.IsHexDigit(ch)) return false;
        return true;
    }

    // Lock-free fast path once both the legacy global marker and this scope's marker are known clear.
    internal bool IsKnownClear(BooruPostKey key) =>
        Volatile.Read(ref _legacyOrphan) == 0
        && _cleanScopes.ContainsKey((key.SourceId, key.InstanceId))
        && Volatile.Read(ref _pending) is { } known
        && known.GetValueOrDefault(key) == 0;

    // Arm a durable request marker before contacting a provider, scoped to the source/instance
    // (or to the exact post for single-post reads). Idle startups and clean shutdowns leave no marker.
    internal void Begin(string source, string instance, string? postId, Func<IReadOnlyList<BooruPostRecord>> posts)
    {
        var scope = (source, instance);
        MaterializeOrphans(source, instance, posts);
        ScopeTracker tracker = GetScopeLocked(scope);
        MarkerScope desired = DesiredMarkerLocked(tracker, scope, addScopeRequest: postId is null, addPostId: postId);
        if (!tracker.OnDisk.Covers(desired) || (tracker.OnDisk.AllPosts && !desired.AllPosts && tracker.ScopeRequests == 0))
        {
            byte[] payload = EncodeMarker(desired, out desired);
            AtomicJsonFile.ReplaceUnderLease(tracker.Marker, payload, lease.EnsureDirectoryIdentity,
                CancellationToken.None, flushDirectory: true);
            tracker.OnDisk = desired;
        }
        if (postId is null) tracker.ScopeRequests++;
        else tracker.PostRequests[postId] = tracker.PostRequests.GetValueOrDefault(postId) + 1;
    }

    internal void End(string source, string instance, string? postId)
    {
        var scope = (source, instance);
        if (!_scopes.TryGetValue(scope, out ScopeTracker? tracker)) return;
        if (postId is null)
        {
            if (tracker.ScopeRequests > 0) tracker.ScopeRequests--;
        }
        else if (tracker.PostRequests.TryGetValue(postId, out int count))
        {
            if (count <= 1) tracker.PostRequests.Remove(postId);
            else tracker.PostRequests[postId] = count - 1;
        }
        ReleaseIdleMarkerLocked(tracker, scope);
    }

    internal void RequireDurability(BooruPostKey key) => _undurable.Add(key);

    internal void ConfirmDurability(BooruPostKey key)
    {
        if (!_undurable.Remove(key)) return;
        var scope = (key.SourceId, key.InstanceId);
        if (_scopes.TryGetValue(scope, out ScopeTracker? tracker))
            ReleaseIdleMarkerLocked(tracker, scope);
    }

    internal void MaterializeOrphans(string source, string instance, Func<IReadOnlyList<BooruPostRecord>> posts)
    {
        var scope = (source, instance);
        ScopeTracker tracker = GetScopeLocked(scope);
        bool legacy = HasLegacyOrphanLocked();
        MarkerScope orphan = ProbeOrphanLocked(tracker, scope);
        if (!legacy && orphan.IsEmpty) return;

        var next = new Dictionary<BooruPostKey, BooruPostClaimPresence>(Load());
        // A damaged, newer or oversized tab cache cannot be restored or shown either. Treat it as empty
        // instead of throwing before Replace(next) and leaving the pending fence jammed forever.
        IReadOnlyList<(BooruPostKey Key, BooruPostClaimPresence Fields)> savedTabs = ReadSavedTabContent();
        if (legacy)
        {
            foreach (BooruPostRecord post in posts())
                next[post.Identity] = next.GetValueOrDefault(post.Identity) | FieldsToRecheck(post);
            foreach (var (key, fields) in savedTabs)
                next[key] = next.GetValueOrDefault(key) | fields | BooruPostClaimPresence.Rating;
        }
        else
        {
            foreach (BooruPostRecord post in posts())
                if (post.Identity.SourceId == source && post.Identity.InstanceId == instance
                    && orphan.Covers(post.Identity.PostId))
                    next[post.Identity] = next.GetValueOrDefault(post.Identity) | FieldsToRecheck(post);
            foreach (var (key, fields) in savedTabs)
                if (key.SourceId == source && key.InstanceId == instance && orphan.Covers(key.PostId))
                    next[key] = next.GetValueOrDefault(key) | fields | BooruPostClaimPresence.Rating;
        }
        Replace(next);
        if (legacy)
        {
            lease.EnsureDirectoryIdentity();
            File.Delete(_processing);
            Volatile.Write(ref _legacyOrphan, 0);
        }
        if (!orphan.IsEmpty)
        {
            tracker.Orphaned = MarkerScope.None;
            _cleanScopes.TryAdd(scope, 0);
        }
    }

    private IReadOnlyList<(BooruPostKey Key, BooruPostClaimPresence Fields)> ReadSavedTabContent()
    {
        try
        {
            return BooruTabDocument.CachedContent(lease.ProfileDirectory).ToList();
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ProfileDocumentTooLargeException)
        {
            // Unreadable tabs are also unavailable to the tab view, so materializing the marker from the
            // observed posts and clearing it cannot serve a stale cached row as confirmed.
            return Array.Empty<(BooruPostKey, BooruPostClaimPresence)>();
        }
    }

    internal void ReleaseIdleMarker(string source, string instance)
    {
        var scope = (source, instance);
        if (_scopes.TryGetValue(scope, out ScopeTracker? tracker))
            ReleaseIdleMarkerLocked(tracker, scope);
    }

    private static BooruPostClaimPresence FieldsToRecheck(BooruPostRecord post)
    {
        var fields = (post.Post.Fields & ContentFields) | BooruPostClaimPresence.Rating;
        if (post.HasPendingOriginal || post.Post.Media.Any(media => media.Role == BooruPostClaimMediaRole.Original))
            fields |= RecheckOriginal;
        return fields;
    }

    private sealed record Entry(BooruPostKey Post, BooruPostClaimPresence Fields);
    private sealed record MarkerPayload(string[] Posts);

    private sealed class MarkerScope
    {
        internal static readonly MarkerScope None = new(false, null);
        internal static readonly MarkerScope All = new(true, null);

        private MarkerScope(bool allPosts, HashSet<string>? posts)
        {
            AllPosts = allPosts;
            Posts = posts;
        }

        internal bool AllPosts { get; }
        internal HashSet<string>? Posts { get; }
        internal bool IsEmpty => !AllPosts && (Posts is null || Posts.Count == 0);

        internal static MarkerScope ForPosts(IEnumerable<string> posts)
        {
            HashSet<string> set = new(posts, StringComparer.Ordinal);
            return set.Count == 0 ? None : set.Count > MaximumPostScopedMarkers ? All : new(false, set);
        }

        internal bool Covers(string postId) => AllPosts || (Posts?.Contains(postId) == true);

        internal bool Covers(MarkerScope other)
        {
            if (other.IsEmpty) return true;
            if (AllPosts) return true;
            if (other.AllPosts || Posts is null || other.Posts is null) return false;
            return other.Posts.IsSubsetOf(Posts);
        }
    }

    private sealed class ScopeTracker(string marker)
    {
        internal string Marker { get; } = marker;
        internal int ScopeRequests { get; set; }
        internal Dictionary<string, int> PostRequests { get; } = new(StringComparer.Ordinal);
        internal MarkerScope? Orphaned { get; set; }
        internal MarkerScope OnDisk { get; set; } = MarkerScope.None;
    }

    private ScopeTracker GetScopeLocked((string Source, string Instance) scope)
    {
        if (!_scopes.TryGetValue(scope, out ScopeTracker? tracker))
            _scopes[scope] = tracker = new(MarkerPath(lease.ProfileDirectory, scope.Source, scope.Instance));
        return tracker;
    }

    private static bool HasLegacyProcessingFile(string path)
    {
        try { return ReadMeteredBytes(path, 64) is not null; }
        catch (ProfileDocumentTooLargeException) { return true; }
    }

    private bool HasLegacyOrphanLocked()
    {
        if (_legacyOrphan < 0)
            Volatile.Write(ref _legacyOrphan, HasLegacyProcessingFile(_processing) ? 1 : 0);
        return _legacyOrphan != 0;
    }

    private MarkerScope ProbeOrphanLocked(ScopeTracker tracker, (string Source, string Instance) scope)
    {
        if (tracker.Orphaned is null)
        {
            MarkerScope found = ReadMarker(tracker.Marker);
            tracker.Orphaned = found;
            tracker.OnDisk = found;
            if (found.IsEmpty) _cleanScopes.TryAdd(scope, 0);
        }
        return tracker.Orphaned;
    }

    private MarkerScope DesiredMarkerLocked(ScopeTracker tracker, (string Source, string Instance) scope,
        bool addScopeRequest = false, string? addPostId = null)
    {
        if (addScopeRequest || tracker.ScopeRequests > 0) return MarkerScope.All;
        HashSet<string>? ids = null;
        if (addPostId is not null) (ids ??= new(StringComparer.Ordinal)).Add(addPostId);
        foreach (string activeId in tracker.PostRequests.Keys)
            (ids ??= new(StringComparer.Ordinal)).Add(activeId);
        foreach (BooruPostKey pending in _undurable)
            if (pending.SourceId == scope.Source && pending.InstanceId == scope.Instance)
                (ids ??= new(StringComparer.Ordinal)).Add(pending.PostId);
        return ids is null ? MarkerScope.None : MarkerScope.ForPosts(ids);
    }

    private static byte[] EncodeMarker(MarkerScope desired, out MarkerScope actual)
    {
        if (desired.AllPosts || desired.Posts is null)
        {
            actual = MarkerScope.All;
            return "open"u8.ToArray();
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new MarkerPayload(
            desired.Posts.OrderBy(id => id, StringComparer.Ordinal).ToArray()));
        if (bytes.Length > MarkerMaximumBytes)
        {
            actual = MarkerScope.All;
            return "open"u8.ToArray();
        }
        actual = desired;
        return bytes;
    }

    private static MarkerScope ReadMarker(string path)
    {
        byte[]? bytes;
        try { bytes = ReadMeteredBytes(path, MarkerMaximumBytes); }
        catch (ProfileDocumentTooLargeException) { return MarkerScope.All; }
        if (bytes is null) return MarkerScope.None;
        string text;
        using (MemoryStream input = new(bytes, writable: false))
        using (StreamReader reader = new(input, Encoding.UTF8))
            text = reader.ReadToEnd();
        if (string.Equals(text, "open", StringComparison.Ordinal)) return MarkerScope.All;
        try
        {
            MarkerPayload? payload = JsonSerializer.Deserialize<MarkerPayload>(text);
            if (payload?.Posts is { Length: > 0 } posts && posts.All(id => !string.IsNullOrWhiteSpace(id)))
                return MarkerScope.ForPosts(posts);
        }
        catch (JsonException) { }
        return MarkerScope.All;
    }

    private void ReleaseIdleMarkerLocked(ScopeTracker tracker, (string Source, string Instance) scope)
    {
        if (tracker.OnDisk.IsEmpty || tracker.Orphaned is not { IsEmpty: true }) return;
        if (!DesiredMarkerLocked(tracker, scope).IsEmpty) return;
        try
        {
            lease.EnsureDirectoryIdentity();
            File.Delete(tracker.Marker);
            tracker.OnDisk = MarkerScope.None;
        }
        catch (Exception error) when (BooruCatalogPersistenceException.IsStoreWriteFailure(error))
        { /* An uncertain marker stays fenced across restart. */ }
    }

    internal BooruPostClaimPresence For(BooruPostKey key)
    {
        if (IsKnownClear(key)) return BooruPostClaimPresence.None;
        return lease.RunExclusive(() =>
        {
            var scope = (key.SourceId, key.InstanceId);
            ScopeTracker tracker = GetScopeLocked(scope);
            bool fenced = HasLegacyOrphanLocked() || ProbeOrphanLocked(tracker, scope).Covers(key.PostId);
            BooruPostClaimPresence fields = Load().GetValueOrDefault(key);
            return fenced ? fields | ContentFields | RecheckOriginal : fields;
        });
    }

    // All changes to the map and its file run under the same profile lease as the catalog replacement.
    internal void Set(BooruPostKey key, BooruPostClaimPresence fields)
    {
        var current = Load();
        if (current.GetValueOrDefault(key) == fields) return;
        RequireDurability(key);
        var next = new Dictionary<BooruPostKey, BooruPostClaimPresence>(current);
        if (fields == 0) next.Remove(key);
        else next[key] = fields;
        Replace(next);
    }

    private void Replace(Dictionary<BooruPostKey, BooruPostClaimPresence> next)
    {
        if (next.Count == 0)
        {
            lease.EnsureDirectoryIdentity();
            File.Delete(_path);
            Volatile.Write(ref _pending, EmptyPending);
            return;
        }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(next.Select(pair => new Entry(pair.Key, pair.Value)));
        if (data.Length > MaximumBytes) throw new InvalidDataException("Too many unconfirmed Booru observations.");
        AtomicJsonFile.ReplaceUnderLease(_path, data, lease.EnsureDirectoryIdentity, CancellationToken.None, flushDirectory: true);
        Volatile.Write(ref _pending, next);
    }

    private Dictionary<BooruPostKey, BooruPostClaimPresence> Load()
    {
        if (_pending is { } current) return current;
        Dictionary<BooruPostKey, BooruPostClaimPresence> result = Read(_path);
        Volatile.Write(ref _pending, result);
        return result;
    }

    /// <summary>
    /// The fence of a profile copy whose owner holds the source or reads an immutable backup: posts with unconfirmed
    /// fields, a legacy global marker or a request marker of their scope count as unconfirmed. A damaged fence throws.
    /// </summary>
    internal static Func<BooruPostKey, bool> ReadForSnapshot(string profile)
    {
        Dictionary<BooruPostKey, BooruPostClaimPresence> pending = Read(Path.Combine(profile, FileName));
        bool legacy = HasLegacyProcessingFile(Path.Combine(profile, ProcessingFile));
        Dictionary<(string, string), MarkerScope> markers = new();
        return key =>
        {
            if (legacy || pending.ContainsKey(key)) return true;
            var scope = (key.SourceId, key.InstanceId);
            if (!markers.TryGetValue(scope, out MarkerScope? marker))
            {
                try { marker = ReadMarker(MarkerPath(profile, key.SourceId, key.InstanceId)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { marker = MarkerScope.All; }
                markers[scope] = marker;
            }
            return marker.Covers(key.PostId);
        };
    }

    private static Dictionary<BooruPostKey, BooruPostClaimPresence> Read(string path)
    {
        byte[]? bytes = ReadMeteredBytes(path, MaximumBytes);
        if (bytes is null) return EmptyPending;
        try
        {
            Entry[]? entries = JsonSerializer.Deserialize<Entry[]>(RegularProfileFile.Utf8JsonMemory(bytes).Span);
            if (entries is null)
                throw new InvalidDataException("Invalid pending Booru content observations.");
            if (entries.Length == 0) return EmptyPending;
            HashSet<string> interned = new(StringComparer.Ordinal) { BooruPostKey.DefaultInstance };
            Dictionary<BooruPostKey, BooruPostClaimPresence> result = new(entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                Entry? entry = entries[i];
                if (entry is null || !entry.Post.IsValid
                    || entry.Fields == 0 || (entry.Fields & ~(Fields | RecheckOriginal | LegacyUnknownMedia)) != 0)
                    throw new InvalidDataException("Invalid pending Booru content observations.");
                BooruPostKey key = InternKey(entry.Post, interned);
                BooruPostClaimPresence normalized = entry.Fields.HasFlag(LegacyUnknownMedia)
                    ? (entry.Fields & ~LegacyUnknownMedia) | RecheckOriginal
                    : entry.Fields;
                if (!result.TryAdd(key, normalized))
                    throw new InvalidDataException("Invalid pending Booru content observations.");
            }
            return result;
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid pending Booru content observations.", error); }
    }

    private static byte[]? ReadMeteredBytes(string path, int maximumBytes)
    {
        byte[]? bytes = RegularProfileFile.ReadBoundedBytes(path, maximumBytes);
        if (bytes is { Length: > 0 })
            Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        return bytes;
    }

    private static BooruPostKey InternKey(BooruPostKey key, HashSet<string> interned) =>
        new(InternText(key.SourceId, interned), InternText(key.InstanceId, interned), key.PostId);

    private static string InternText(string value, HashSet<string> interned)
    {
        if (interned.TryGetValue(value, out string? existing)) return existing;
        interned.Add(value);
        return value;
    }
}
