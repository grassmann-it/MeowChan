using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Booru;

/// <summary>Optional local evidence for the latest watcher check. Older readers use the separate catalog unchanged.</summary>
internal static class BooruWatcherCheckReportStore
{
    internal const string FileName = "booru-watcher-check-reports.json";
    internal const string TemporaryFileName = "." + FileName + ".tmp";
    private const int Version = 1;
    private const int MaximumBytes = 8 * 1024 * 1024;
    private const string Instance = BooruPostKey.DefaultInstance;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private sealed record Entry(string SourceId, string InstanceId, string WatcherId, string Checkpoint,
        BooruWatcherCheckReport Report);

    private sealed record Document(int Version, Guid ProfileId, Entry[] Entries);

    internal readonly record struct ReportCacheCounters(long DiskReads, long CacheHits, long WriterCheckpointHashes);

    private sealed class ReportCache
    {
        internal readonly object Sync = new();
        internal RegularProfileFileIdentity? FileIdentity;
        internal RegularProfileFileIdentity? ProfileIdentityFile;
        internal Guid ProfileId;
        internal bool HasDocument;
        internal Entry[]? ParsedEntries;
        internal IReadOnlyList<BooruWatcherRecord>? ResolvedInputWatchers;
        internal IReadOnlyList<BooruWatcherRecord>? ResolvedOutputWatchers;
        internal bool ResolvedHadReports;
        internal long DiskReads;
        internal long CacheHits;
        internal long WriterCheckpointHashes;

        internal void ClearLocked()
        {
            FileIdentity = null;
            ProfileIdentityFile = null;
            ProfileId = Guid.Empty;
            HasDocument = false;
            ParsedEntries = null;
            ResolvedInputWatchers = null;
            ResolvedOutputWatchers = null;
            ResolvedHadReports = false;
        }
    }

    private static readonly ConditionalWeakTable<ProfileLease, ReportCache> Caches = new();

    /// <summary>Releases cached parsed reports and resolved watcher overlays for this profile lease (e.g. hidden in tray).</summary>
    internal static void ReleaseCache(ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!Caches.TryGetValue(lease, out ReportCache? cache)) return;
        lock (cache.Sync) cache.ClearLocked();
    }

    internal static ReportCacheCounters ReadCountersForTests(ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!Caches.TryGetValue(lease, out ReportCache? cache)) return default;
        lock (cache.Sync) return new(cache.DiskReads, cache.CacheHits, Interlocked.Read(ref cache.WriterCheckpointHashes));
    }

    /// <summary>Reads useful reports against one catalog snapshot under the same profile lease.</summary>
    internal static BooruCatalogSnapshot ReadCatalog(BooruCatalogStore catalog)
    {
        ProfileLease lease = catalog.ProfileLease;
        return lease.RunExclusive(() =>
        {
            BooruCatalogSnapshot snapshot = catalog.Read();
            if (snapshot.Watchers.Count == 0) return snapshot;
            ReportCache cache = Caches.GetValue(lease, static _ => new ReportCache());
            string path = Path.Combine(lease.ProfileDirectory, FileName);
            string identityPath = Path.Combine(lease.ProfileDirectory, ProfileInstanceIdentity.FileName);
            try
            {
                RegularProfileFileIdentity? beforeReport = RegularProfileFile.TryGetIdentity(path);
                RegularProfileFileIdentity? beforeProfileId = RegularProfileFile.TryGetIdentity(identityPath);
                if (beforeReport is { } currentReport && beforeProfileId is { } currentProfileId)
                {
                    lock (cache.Sync)
                    {
                        if (cache.HasDocument && cache.FileIdentity == currentReport
                            && cache.ProfileIdentityFile == currentProfileId)
                        {
                            cache.CacheHits++;
                            if (ReferenceEquals(cache.ResolvedInputWatchers, snapshot.Watchers))
                                return cache.ResolvedHadReports
                                    ? snapshot with { Watchers = cache.ResolvedOutputWatchers! }
                                    : snapshot;
                            IReadOnlyList<BooruWatcherRecord>? cachedResolved = ResolveWatchers(
                                cache.ParsedEntries!, cache.ProfileId, snapshot.Watchers);
                            cache.ResolvedInputWatchers = snapshot.Watchers;
                            cache.ResolvedOutputWatchers = cachedResolved;
                            cache.ResolvedHadReports = cachedResolved is not null;
                            return cachedResolved is not null
                                ? snapshot with { Watchers = cachedResolved }
                                : snapshot;
                        }
                    }
                }

                byte[]? data = ReadMeteredBytes(path);
                if (data is null || ProfileInstanceIdentity.TryRead(lease.ProfileDirectory) is not { } identity)
                {
                    lock (cache.Sync) cache.ClearLocked();
                    return snapshot;
                }

                Entry[] parsed = ParseDocumentEntries(RegularProfileFile.Utf8JsonMemory(data), identity.Id);
                RegularProfileFileIdentity? afterReport = RegularProfileFile.TryGetIdentity(path);
                RegularProfileFileIdentity? afterProfileId = RegularProfileFile.TryGetIdentity(identityPath);
                RegularProfileFileIdentity? stableReport = beforeReport is { } br && afterReport == br ? br : null;
                RegularProfileFileIdentity? stableProfileId = beforeProfileId is { } bp && afterProfileId == bp ? bp : null;
                IReadOnlyList<BooruWatcherRecord>? resolved = ResolveWatchers(parsed, identity.Id, snapshot.Watchers);

                lock (cache.Sync)
                {
                    cache.DiskReads++;
                    if (stableReport is not null && stableProfileId is not null)
                    {
                        cache.FileIdentity = stableReport;
                        cache.ProfileIdentityFile = stableProfileId;
                        cache.ProfileId = identity.Id;
                        cache.HasDocument = true;
                        cache.ParsedEntries = parsed;
                        cache.ResolvedInputWatchers = snapshot.Watchers;
                        cache.ResolvedOutputWatchers = resolved;
                        cache.ResolvedHadReports = resolved is not null;
                    }
                    else cache.ClearLocked();
                }

                return resolved is not null ? snapshot with { Watchers = resolved } : snapshot;
            }
            catch (Exception exception) when (IsStoreError(exception))
            {
                lock (cache.Sync) cache.ClearLocked();
                return snapshot;
            }
        });
    }

    internal static void Record(BooruCatalogStore catalog, string sourceId, string watcherId,
        BooruWatcherCheckReport report, ProfileAdmissionToken? admission)
    {
        if (!IsValidReport(report)) throw new ArgumentException("Invalid Booru watcher check report.", nameof(report));
        ProfileLease lease = catalog.ProfileLease;
        using ProfileAdmissionToken? writer = admission is null ? lease.Admission.EnterStoreWriter() : null;
        ProfileAdmissionToken token = admission ?? writer!;
        lease.RunStoreWrite(token, () =>
        {
            IReadOnlyList<BooruWatcherRecord> watchers = catalog.ReadWatchers();
            BooruWatcherRecord? watcher = watchers.FirstOrDefault(item =>
                item.SourceId == sourceId && item.WatcherId == watcherId && item.State != "Removed");
            if (watcher is null) return false;

            Guid profileId = ProfileInstanceIdentity.ReadOrCreateAdmitted(lease, token).Id;
            string path = Path.Combine(lease.ProfileDirectory, FileName);
            string identityPath = Path.Combine(lease.ProfileDirectory, ProfileInstanceIdentity.FileName);
            ReportCache cache = Caches.GetValue(lease, static _ => new ReportCache());
            byte[]? data = ReadMeteredBytes(path);
            Entry[] existing = data is null
                ? Array.Empty<Entry>()
                : ParseDocumentEntries(RegularProfileFile.Utf8JsonMemory(data), profileId);
            string checkpoint = Checkpoint(profileId, watcher, cache);
            Dictionary<string, Entry> entries = MatchEntries(existing, profileId, watchers, (watcher, checkpoint), cache);
            entries[watcher.WatcherId] = new(watcher.SourceId, Instance, watcher.WatcherId,
                checkpoint, Freeze(report));
            Entry[] nextEntries = entries.Values.ToArray();
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, profileId, nextEntries), Json);
            if (bytes.Length > MaximumBytes) throw new InvalidDataException("Booru watcher check reports exceed the profile limit.");
            lock (cache.Sync) cache.ClearLocked();
            AtomicJsonFile.ReplaceUnderLease(path, bytes, lease.EnsureDirectoryIdentity, CancellationToken.None);
            RegularProfileFileIdentity? reportIdentity = RegularProfileFile.TryGetIdentity(path);
            RegularProfileFileIdentity? profileIdentity = RegularProfileFile.TryGetIdentity(identityPath);
            if (reportIdentity is not null && profileIdentity is not null)
            {
                lock (cache.Sync)
                {
                    cache.FileIdentity = reportIdentity;
                    cache.ProfileIdentityFile = profileIdentity;
                    cache.ProfileId = profileId;
                    cache.HasDocument = true;
                    cache.ParsedEntries = nextEntries;
                    cache.ResolvedInputWatchers = null;
                    cache.ResolvedOutputWatchers = null;
                    cache.ResolvedHadReports = false;
                }
            }
            return true;
        });
    }

    private static Entry[] ParseDocumentEntries(ReadOnlyMemory<byte> utf8, Guid profileId)
    {
        Document? file;
        try
        {
            using JsonDocument parsed = JsonDocument.Parse(utf8);
            JsonElement root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement marker)
                || marker.ValueKind != JsonValueKind.Number || !marker.TryGetInt32(out int version))
                return Array.Empty<Entry>();
            if (version != Version) throw new InvalidDataException("Unsupported Booru watcher check report format.");
            file = root.Deserialize<Document>(Json);
        }
        catch (JsonException) { return Array.Empty<Entry>(); }
        if (file is null || file.ProfileId != profileId || file.Entries is null || file.Entries.Length == 0)
            return Array.Empty<Entry>();

        HashSet<string> ids = new(file.Entries.Length, StringComparer.Ordinal);
        HashSet<string> sources = new(StringComparer.Ordinal);
        List<Entry> valid = new(file.Entries.Length);
        foreach (Entry? entry in file.Entries)
        {
            if (entry?.WatcherId is not { } watcherId || !ids.Add(watcherId))
                return Array.Empty<Entry>();
            if (entry.InstanceId == Instance && entry.SourceId is not null && IsValidReport(entry.Report))
            {
                if (!sources.TryGetValue(entry.SourceId, out string? source))
                {
                    sources.Add(entry.SourceId);
                    source = entry.SourceId;
                }
                valid.Add(new Entry(source, Instance, watcherId, entry.Checkpoint, Freeze(entry.Report)));
            }
        }
        return valid.Count == 0 ? Array.Empty<Entry>() : valid.ToArray();
    }

    private static Dictionary<string, Entry> MatchEntries(Entry[] parsedEntries, Guid profileId,
        IReadOnlyList<BooruWatcherRecord> catalogWatchers,
        (BooruWatcherRecord Watcher, string Checkpoint)? target = null, ReportCache? writer = null)
    {
        Dictionary<string, Entry> matched = new(StringComparer.Ordinal);
        if (parsedEntries.Length == 0 || catalogWatchers.Count == 0) return matched;

        Dictionary<string, BooruWatcherRecord> watchers = new(catalogWatchers.Count, StringComparer.Ordinal);
        for (int i = 0; i < catalogWatchers.Count; i++)
            watchers[catalogWatchers[i].WatcherId] = catalogWatchers[i];

        for (int i = 0; i < parsedEntries.Length; i++)
        {
            Entry entry = parsedEntries[i];
            if (watchers.TryGetValue(entry.WatcherId, out BooruWatcherRecord? watcher)
                && watcher.SourceId == entry.SourceId && watcher.State != "Removed"
                && entry.Checkpoint == (target is { } known && ReferenceEquals(watcher, known.Watcher)
                    ? known.Checkpoint : Checkpoint(profileId, watcher, writer)))
                matched.Add(entry.WatcherId, entry);
        }
        return matched;
    }

    private static IReadOnlyList<BooruWatcherRecord>? ResolveWatchers(Entry[] parsedEntries, Guid profileId,
        IReadOnlyList<BooruWatcherRecord> catalogWatchers)
    {
        Dictionary<string, Entry> entries = MatchEntries(parsedEntries, profileId, catalogWatchers);
        if (entries.Count == 0) return null;
        BooruWatcherRecord[] updated = new BooruWatcherRecord[catalogWatchers.Count];
        for (int i = 0; i < catalogWatchers.Count; i++)
        {
            BooruWatcherRecord watcher = catalogWatchers[i];
            updated[i] = entries.TryGetValue(watcher.WatcherId, out Entry? entry)
                ? watcher with { LastCheckReport = entry.Report }
                : watcher;
        }
        return Array.AsReadOnly(updated);
    }

    // Bind to the persisted observation and traversal. State-only actions such as Pause and Resume
    // have no effect on a finished check. An older reader advancing the traversal invalidates the report.
    private static string Checkpoint(Guid profileId, BooruWatcherRecord watcher, ReportCache? writer = null)
    {
        if (writer is not null) Interlocked.Increment(ref writer.WriterCheckpointHashes);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            ProfileId = profileId,
            watcher.SourceId,
            InstanceId = Instance,
            watcher.WatcherId,
            watcher.CreatedAtUtc,
            watcher.Query,
            watcher.LastCheckedAtUtc,
            watcher.HighWaterMark,
            watcher.BaselineEstablished,
            Page = watcher.CursorBeforePostId is null ? 0 : watcher.NextPage,
            watcher.CursorBeforePostId,
            Fence = watcher.CursorBeforePostId is null ? null : watcher.CheckStartHighWaterMark,
            FenceCaptured = watcher.CursorBeforePostId is not null && watcher.CheckStartHighWaterMarkCaptured
        }, Json)));
    }

    private static bool IsValidReport(BooruWatcherCheckReport? report)
    {
        if (report is null || !Enum.IsDefined(report.Kind) || report.Kind == DanbooruWatcherCheckKind.Rejected
            || report.Posts is null || report.Posts.Count > BooruWatcherCheckReport.MaximumPosts)
            return false;
        HashSet<string> ids = new(report.Posts.Count, StringComparer.Ordinal);
        foreach (BooruWatcherCheckPost? post in report.Posts)
        {
            if (post is null || !DanbooruPostReference.IsValidPostId(post.PostId) || !ids.Add(post.PostId)
                || !Enum.IsDefined(post.Admission)
                || post.Admission is DanbooruWatcherAdmissionResult.ContentBlocked or DanbooruWatcherAdmissionResult.SourceUnavailable)
                return false;
        }
        return true;
    }

    private static BooruWatcherCheckReport Freeze(BooruWatcherCheckReport report) =>
        report with
        {
            Posts = report.Posts.Count == 0
                ? ReadOnlyCollection<BooruWatcherCheckPost>.Empty
                : Array.AsReadOnly(report.Posts.ToArray())
        };

    internal static bool IsStoreError(Exception exception) => BooruCatalogPersistenceException.IsStoreWriteFailure(exception)
        || exception is OperationCanceledException or JsonException;

    private static byte[]? ReadMeteredBytes(string path)
    {
        byte[]? data = RegularProfileFile.ReadBoundedBytes(path, MaximumBytes);
        return data;
    }
}
