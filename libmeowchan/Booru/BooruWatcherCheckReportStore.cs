using System;
using System.Collections.Generic;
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

    private sealed class CachedReports
    {
        internal bool HasDocument;
        internal RegularProfileFileIdentity ReportIdentity;
        internal RegularProfileFileIdentity InstanceIdentity;
        internal Guid ProfileId;
        internal Document? ParsedDocument;
        internal BooruCatalogSnapshot? CatalogSnapshot;
        internal IReadOnlyList<BooruWatcherRecord>? ResolvedWatchers;
        internal long FullReads;

        internal void Clear()
        {
            HasDocument = false;
            ParsedDocument = null;
            CatalogSnapshot = null;
            ResolvedWatchers = null;
        }
    }

    private static readonly ConditionalWeakTable<ProfileLease, CachedReports> Cache = new();
    internal static long FullReadsFor(ProfileLease lease) =>
        Cache.TryGetValue(lease, out CachedReports? cached) ? Interlocked.Read(ref cached.FullReads) : 0;

    /// <summary>Reads useful reports against one catalog snapshot under the same profile lease.</summary>
    internal static BooruCatalogSnapshot ReadCatalog(BooruCatalogStore catalog)
    {
        ProfileLease lease = catalog.ProfileLease;
        return lease.RunExclusive(() =>
        {
            BooruCatalogSnapshot snapshot = catalog.Read();
            CachedReports cache = Cache.GetOrCreateValue(lease);
            try
            {
                string reportPath = Path.Combine(lease.ProfileDirectory, FileName);
                string instancePath = Path.Combine(lease.ProfileDirectory, ProfileInstanceIdentity.FileName);
                RegularProfileFileIdentity? reportIdentity = RegularProfileFile.TryGetIdentity(reportPath);
                RegularProfileFileIdentity? instanceIdentity = RegularProfileFile.TryGetIdentity(instancePath);
                if (cache.HasDocument
                    && reportIdentity is { } curReport && curReport == cache.ReportIdentity
                    && instanceIdentity is { } curInstance && curInstance == cache.InstanceIdentity)
                {
                    if (ReferenceEquals(cache.CatalogSnapshot, snapshot))
                    {
                        return cache.ResolvedWatchers is { } resolved
                            ? snapshot with { Watchers = resolved }
                            : snapshot;
                    }
                    IReadOnlyList<BooruWatcherRecord>? reapplied = ApplyDocument(cache.ParsedDocument, cache.ProfileId, snapshot);
                    cache.CatalogSnapshot = snapshot;
                    cache.ResolvedWatchers = reapplied;
                    return reapplied is not null ? snapshot with { Watchers = reapplied } : snapshot;
                }
                if (reportIdentity is null && !File.Exists(reportPath))
                {
                    cache.Clear();
                    return snapshot;
                }
                Interlocked.Increment(ref cache.FullReads);
                string? data = RegularProfileFile.ReadBoundedText(reportPath, MaximumBytes);
                if (data is null || ProfileInstanceIdentity.TryRead(lease.ProfileDirectory) is not { } identity)
                {
                    cache.Clear();
                    return snapshot;
                }
                Document? document = ParseDocument(data);
                IReadOnlyList<BooruWatcherRecord>? attached = ApplyDocument(document, identity.Id, snapshot);
                if (reportIdentity is { } stableReport && instanceIdentity is { } stableInstance
                    && RegularProfileFile.TryGetIdentity(reportPath) == stableReport
                    && RegularProfileFile.TryGetIdentity(instancePath) == stableInstance)
                {
                    cache.HasDocument = true;
                    cache.ReportIdentity = stableReport;
                    cache.InstanceIdentity = stableInstance;
                    cache.ProfileId = identity.Id;
                    cache.ParsedDocument = document;
                    cache.CatalogSnapshot = snapshot;
                    cache.ResolvedWatchers = attached;
                }
                else
                {
                    cache.Clear();
                }
                return attached is not null ? snapshot with { Watchers = attached } : snapshot;
            }
            catch (Exception exception) when (IsStoreError(exception))
            {
                cache.Clear();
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
            BooruCatalogSnapshot snapshot = catalog.Read();
            BooruWatcherRecord? watcher = snapshot.Watchers.FirstOrDefault(item =>
                item.SourceId == sourceId && item.WatcherId == watcherId && item.State != "Removed");
            if (watcher is null) return false;

            Guid profileId = ProfileInstanceIdentity.ReadOrCreateAdmitted(lease, token).Id;
            string path = Path.Combine(lease.ProfileDirectory, FileName);
            string? data = RegularProfileFile.ReadBoundedText(path, MaximumBytes);
            Dictionary<string, Entry> entries = FilterEntries(ParseDocument(data), profileId, snapshot);
            entries[watcherId] = new(sourceId, Instance, watcherId, Checkpoint(profileId, watcher), report);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, profileId, entries.Values.ToArray()), Json);
            if (bytes.Length > MaximumBytes) throw new InvalidDataException("Booru watcher check reports exceed the profile limit.");
            AtomicJsonFile.ReplaceUnderLease(path, bytes, lease.EnsureDirectoryIdentity, CancellationToken.None);
            if (Cache.TryGetValue(lease, out CachedReports? cached)) cached.Clear();
            return true;
        });
    }

    private static IReadOnlyList<BooruWatcherRecord>? ApplyDocument(Document? file, Guid profileId, BooruCatalogSnapshot snapshot)
    {
        Dictionary<string, Entry> entries = FilterEntries(file, profileId, snapshot);
        if (entries.Count == 0) return null;
        return Array.AsReadOnly(snapshot.Watchers.Select(watcher =>
            entries.TryGetValue(watcher.WatcherId, out Entry? entry)
                ? watcher with { LastCheckReport = Freeze(entry.Report) }
                : watcher).ToArray());
    }

    private static Document? ParseDocument(string? data)
    {
        if (data is null) return null;
        try
        {
            using JsonDocument parsed = JsonDocument.Parse(data);
            JsonElement root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement marker)
                || marker.ValueKind != JsonValueKind.Number || !marker.TryGetInt32(out int version))
                return null;
            if (version != Version) throw new InvalidDataException("Unsupported Booru watcher check report format.");
            return root.Deserialize<Document>(Json);
        }
        catch (JsonException) { return null; }
    }

    private static Dictionary<string, Entry> FilterEntries(Document? file, Guid profileId, BooruCatalogSnapshot snapshot)
    {
        Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
        if (file is null || file.ProfileId != profileId || file.Entries is null) return entries;

        Dictionary<string, BooruWatcherRecord> watchers = snapshot.Watchers.ToDictionary(
            watcher => watcher.WatcherId, StringComparer.Ordinal);
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (Entry? entry in file.Entries)
        {
            if (entry?.WatcherId is not { } watcherId || !ids.Add(watcherId))
                return new(StringComparer.Ordinal);
            if (entry.InstanceId == Instance && watchers.TryGetValue(watcherId, out BooruWatcherRecord? watcher)
                && watcher.SourceId == entry.SourceId && watcher.State != "Removed"
                && entry.Checkpoint == Checkpoint(profileId, watcher) && IsValidReport(entry.Report))
                entries.Add(watcherId, entry);
        }
        return entries;
    }

    // Bind to the persisted observation and traversal. State-only actions such as Pause and Resume
    // have no effect on a finished check. An older reader advancing the traversal invalidates the report.
    private static string Checkpoint(Guid profileId, BooruWatcherRecord watcher) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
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

    private static bool IsValidReport(BooruWatcherCheckReport? report)
    {
        if (report is null || !Enum.IsDefined(report.Kind) || report.Kind == DanbooruWatcherCheckKind.Rejected
            || report.Posts is null || report.Posts.Count > BooruWatcherCheckReport.MaximumPosts)
            return false;
        HashSet<string> ids = new(StringComparer.Ordinal);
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
        report with { Posts = Array.AsReadOnly(report.Posts.ToArray()) };

    internal static bool IsStoreError(Exception exception) => BooruCatalogPersistenceException.IsStoreWriteFailure(exception)
        || exception is OperationCanceledException or JsonException;
}
