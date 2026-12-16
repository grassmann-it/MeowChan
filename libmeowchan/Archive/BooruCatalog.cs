using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Archive;

/// <summary>Why a local Danbooru post was admitted. Findings are retained independently of watcher lifetime.</summary>
internal enum BooruFindingKind
{
    Search,
    OneShot,
    Watcher
}

/// <summary>
/// The durable intent for an original download. A finding alone only explains why a post was observed;
/// this field records what was actually requested, so a cancelled or unavailable original is never
/// silently re-admitted after a restart, and an unavailable original is never treated as pending.
/// </summary>
internal enum BooruOriginalIntent
{
    /// <summary>No original was requested yet; a finding may still exist for observation only.</summary>
    None,
    /// <summary>
    /// The original was explicitly requested and has not completed. Written ahead of the shared queue's
    /// admission; a refusal replaces it with <see cref="NotAdmitted"/>, so a pending record is either an
    /// accepted job or one whose admission a process crash interrupted.
    /// </summary>
    Requested,
    /// <summary>The user explicitly cancelled the original; it is not recovered automatically.</summary>
    Cancelled,
    /// <summary>No acceptable original exists (missing, sample-only, forbidden host, missing claims).</summary>
    Unavailable,
    /// <summary>The shared download queue refused the job; a retry needs a new explicit request.</summary>
    NotAdmitted,
    /// <summary>The original is committed and linked to a local asset.</summary>
    Linked
}

/// <summary>Changes an intent and, when admitted, binds its download root.</summary>
internal readonly record struct BooruOriginalIntentUpdate(BooruOriginalIntent Intent, string? OutputRoot = null,
    string? OutputVolume = null, bool AwaitingAdmission = false)
{
    public static implicit operator BooruOriginalIntentUpdate(BooruOriginalIntent intent) => new(intent);
}

/// <summary>A durable local observation connecting a provider post to a search or watcher.</summary>
internal sealed record BooruFinding
{
    // When _postId is non-null, this finding is compacted: _findingIdOrSourceId holds the interned SourceId and
    // FindingId is materialized on demand instead of retaining a ~150-260 B concatenated string per finding.
    // When _postId is null (e.g. JSON deserialization before validation), _findingIdOrSourceId holds the raw FindingId verbatim.
    private readonly string? _findingIdOrSourceId;
    private readonly string? _postId;

    [JsonConstructor]
    public BooruFinding(
        string FindingId,
        BooruFindingKind Kind,
        string? WatcherId,
        string? Query,
        DateTimeOffset FoundAtUtc)
    {
        _findingIdOrSourceId = FindingId;
        _postId = null;
        this.Kind = Kind;
        this.WatcherId = WatcherId;
        this.Query = Query;
        this.FoundAtUtc = FoundAtUtc;
    }

    private BooruFinding(
        string sourceId,
        string postId,
        BooruFindingKind kind,
        string? watcherId,
        string? query,
        DateTimeOffset foundAtUtc)
    {
        _findingIdOrSourceId = sourceId;
        _postId = postId;
        Kind = kind;
        WatcherId = watcherId;
        Query = query;
        FoundAtUtc = foundAtUtc;
    }

    private BooruFinding(BooruFinding original)
    {
        _findingIdOrSourceId = original._findingIdOrSourceId;
        _postId = original._postId;
        Kind = original.Kind;
        WatcherId = original.WatcherId;
        Query = original.Query;
        FoundAtUtc = original.FoundAtUtc;
    }

    internal static BooruFinding Compact(
        string sourceId,
        string postId,
        BooruFindingKind kind,
        string? watcherId,
        string? query,
        DateTimeOffset foundAtUtc) =>
        new(sourceId, postId, kind, watcherId, query, foundAtUtc);

    public string FindingId
    {
        get => _postId is not null
            ? ComposeFindingId(_findingIdOrSourceId!, _postId, Kind, WatcherId, Query)
            : _findingIdOrSourceId!;
        init
        {
            _findingIdOrSourceId = value;
            _postId = null;
        }
    }

    public BooruFindingKind Kind { get; init; }
    public string? WatcherId { get; init; }
    public string? Query { get; init; }
    public DateTimeOffset FoundAtUtc { get; init; }

    internal bool IsCompacted() => _postId is not null;

    internal bool MatchesCompactedIdentity(BooruPostKey identity) =>
        MatchesCompactedIdentity(identity.SourceId, identity.PostId);

    internal bool MatchesCompactedIdentity(string sourceId, string postId) =>
        _postId is not null
        && string.Equals(_findingIdOrSourceId, sourceId, StringComparison.Ordinal)
        && string.Equals(_postId, postId, StringComparison.Ordinal);

    internal bool MatchesCompactedReference(string sourceId, string postId) =>
        _postId is not null
        && ReferenceEquals(_findingIdOrSourceId, sourceId)
        && ReferenceEquals(_postId, postId);

    internal bool MatchesFinding(BooruPostKey identity, BooruFindingKind kind, string? watcherId, string? query)
    {
        if (_postId is not null
            && (watcherId is null || !watcherId.Contains('|'))
            && (query is null || !query.Contains('|'))
            && (WatcherId is null || !WatcherId.Contains('|'))
            && (Query is null || !Query.Contains('|')))
        {
            return Kind == kind
                && string.Equals(_postId, identity.PostId, StringComparison.Ordinal)
                && string.Equals(_findingIdOrSourceId, identity.SourceId, StringComparison.Ordinal)
                && string.Equals(WatcherId, watcherId, StringComparison.Ordinal)
                && string.Equals(Query, query, StringComparison.Ordinal);
        }
        return string.Equals(FindingId, ComposeFindingId(identity.SourceId, identity.PostId, kind, watcherId, query),
            StringComparison.Ordinal);
    }

    internal static string ComposeFindingId(string sourceId, string postId, BooruFindingKind kind,
        string? watcherId, string? query) =>
        string.Join("|", sourceId, postId, kind.ToString(), watcherId ?? string.Empty, query ?? string.Empty);

    public bool Equals(BooruFinding? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || Kind != other.Kind || FoundAtUtc != other.FoundAtUtc
            || !string.Equals(WatcherId, other.WatcherId, StringComparison.Ordinal)
            || !string.Equals(Query, other.Query, StringComparison.Ordinal))
            return false;
        if (_postId is not null && other._postId is not null)
            return string.Equals(_findingIdOrSourceId, other._findingIdOrSourceId, StringComparison.Ordinal)
                && string.Equals(_postId, other._postId, StringComparison.Ordinal);
        return string.Equals(FindingId, other.FindingId, StringComparison.Ordinal);
    }

    public override int GetHashCode() =>
        HashCode.Combine(Kind, WatcherId, Query, FoundAtUtc);

    internal void Deconstruct(out string FindingId, out BooruFindingKind Kind, out string? WatcherId, out string? Query,
        out DateTimeOffset FoundAtUtc)
    {
        FindingId = this.FindingId;
        Kind = this.Kind;
        WatcherId = this.WatcherId;
        Query = this.Query;
        FoundAtUtc = this.FoundAtUtc;
    }
}

/// <summary>Which provider fields were present in the persisted observation.</summary>
[Flags]
internal enum BooruPostClaimPresence
{
    None = 0,
    CreatedAt = 1,
    Rating = 2,
    Score = 4,
    FavoriteCount = 8,
    Tags = 16,
    Media = 32,
    SourceClaim = 64,
    IsDeleted = 128,
    IsBanned = 256,
    All = CreatedAt | Rating | Score | FavoriteCount | Tags | Media | SourceClaim | IsDeleted | IsBanned
}

/// <summary>Normalized provider rating retained separately from any user rating.</summary>
internal enum BooruPostClaimRating
{
    Unknown,
    General,
    Sensitive,
    Questionable,
    Explicit
}

/// <summary>Provider tag categories. These are not private MeowChan tags.</summary>
internal enum BooruPostClaimTagCategory
{
    Unknown,
    General,
    Artist,
    Copyright,
    Character,
    Meta
}

/// <summary>Provider media-variant roles. A preview or sample never satisfies an original.</summary>
internal enum BooruPostClaimMediaRole
{
    Original,
    Sample,
    Preview
}

/// <summary>Exact provider spelling of a source tag; it is never a private tag.</summary>
internal sealed record BooruPostClaimTag(string Name, BooruPostClaimTagCategory Category);

/// <summary>
/// A provider media claim. URLs are inert text at this storage boundary and must be validated by
/// the download/admission layer before a request is made.
/// </summary>
internal sealed record BooruPostClaimMedia(
    BooruPostClaimMediaRole Role,
    string? Url,
    string? Extension = null,
    long? ExpectedSize = null,
    int? Width = null,
    int? Height = null,
    string? ExpectedMd5 = null);

/// <summary>
/// Provider metadata in a core-library shape. Keeping this DTO here avoids making the independently
/// consumable libmeowchan package depend on the optional PluginSdk assembly. Host code maps validated
/// SDK results into this claim before persistence.
/// </summary>
internal sealed record BooruPostClaim(
    string SourceId,
    string PostId,
    BooruPostClaimPresence Fields,
    string? PostUrl = null,
    DateTimeOffset? CreatedAtUtc = null,
    BooruPostClaimRating Rating = BooruPostClaimRating.Unknown,
    string? RawRating = null,
    int? Score = null,
    int? FavoriteCount = null,
    IReadOnlyList<BooruPostClaimTag>? Tags = null,
    IReadOnlyList<BooruPostClaimMedia>? Media = null,
    string? SourceClaim = null,
    bool IsDeleted = false,
    bool IsBanned = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstanceId = null)
{
    internal BooruPostKey Identity => new(SourceId, InstanceId ?? BooruPostKey.DefaultInstance, PostId);
    public IReadOnlyList<BooruPostClaimTag> Tags { get; init; } = Tags ?? Array.Empty<BooruPostClaimTag>();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TagsIncomplete { get; init; }
    public IReadOnlyList<BooruPostClaimMedia> Media { get; init; } = Media ?? Array.Empty<BooruPostClaimMedia>();

    internal BooruPostClaim WithContent(BooruPostClaim source, BooruPostClaimPresence fields)
    {
        fields &= BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags | BooruPostClaimPresence.Score;
        if (fields == 0) return this;
        BooruPostClaim target = this;
        if (fields.HasFlag(BooruPostClaimPresence.Rating))
            target = target with { Rating = source.Rating, RawRating = source.RawRating };
        if (fields.HasFlag(BooruPostClaimPresence.Tags))
            target = target with { Tags = source.Tags, TagsIncomplete = source.TagsIncomplete };
        if (fields.HasFlag(BooruPostClaimPresence.Score))
            target = target with { Score = source.Score };
        return target with { Fields = target.Fields | fields };
    }
}

/// <summary>
/// Durable provider claims, the original's bound target and the optional local asset link.
/// Only requests explicitly marked as not yet admitted may select a new target.
/// </summary>
internal sealed record BooruPostRecord(
    string SourceId,
    string PostId,
    BooruPostClaim Post,
    DateTimeOffset FirstSeenAtUtc,
    DateTimeOffset LastSeenAtUtc,
    [property: JsonRequired] string? LocalAssetId = null,
    [property: JsonRequired] string? LocalPath = null,
    IReadOnlyList<BooruFinding>? Findings = null,
    BooruOriginalIntent OriginalIntent = BooruOriginalIntent.None,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstanceId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OriginalOutputRoot = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OriginalOutputVolume = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OriginalAwaitingAdmission = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OriginalWasWithdrawn = false)
{
    internal BooruPostKey Identity => new(SourceId, InstanceId ?? BooruPostKey.DefaultInstance, PostId);
    internal BooruMediaKey OriginalIdentity => BooruMediaKey.Original(Identity);
    // Every schema-1 writer has written the asset link and the findings. A missing key is therefore an incomplete
    // record, not an older one, and must not silently turn a linked original back into a post to download again.
    [JsonRequired]
    public IReadOnlyList<BooruFinding> Findings { get; init; } = Findings ?? Array.Empty<BooruFinding>();

    /// <summary>True when an explicitly requested original is still awaiting a committed local asset.</summary>
    internal bool HasPendingOriginal => LocalAssetId == null && OriginalIntent == BooruOriginalIntent.Requested;
}

/// <summary>
/// Restart-safe watcher projection. The scheduler owns the domain transition; this record is the
/// storage boundary and intentionally contains no provider-specific executable state.
/// <para>
/// Restart contract (B2 MUST-2): the flat fields <see cref="NextPage"/>, <see cref="CursorBeforePostId"/>,
/// <see cref="CheckStartHighWaterMark"/>, <see cref="ResumeState"/>, <see cref="PageSize"/>,
/// <see cref="PageBudget"/>, <see cref="PagesCheckedInRun"/> and <see cref="BudgetLimited"/> carry exactly
/// the traversal state of <c>DanbooruWatcher</c> / <c>DanbooruWatcherProgress</c> under the same names.
/// <see cref="NextPage"/> is the page ordinal of the traversal (1 = the newest page); every later page is
/// requested below <see cref="CursorBeforePostId"/>, the lowest post id the traversal has seen.
/// All of them are additive: a record written before they existed (<c>NextPage == 0</c>, all new fields
/// absent) stays readable. A record that claims an in-flight traversal (<c>NextPage &gt; 0</c>) must carry
/// every field needed to resume it; otherwise the store rejects it fail-closed instead of letting a
/// rebuilt watcher silently declare a partial catch-up complete.
/// </para>
/// <para>
/// <see cref="CheckStartHighWaterMarkCaptured"/> exists because a captured fence may legitimately be
/// <c>null</c> (a watcher whose empty baseline had no high-water mark when the check began); the flag
/// separates that from a lost fence.
/// </para>
/// <para>
/// Contract boundary: <c>DanbooruWatcherRecordMapper</c> is the production projection. This type and
/// <see cref="BooruCatalogStore"/> only guarantee that a conforming mapper can store the domain state
/// losslessly and that inconsistent records are refused; they do not construct or interpret domain objects.
/// </para>
/// <para>
/// Observation state: <see cref="HighWaterMark"/>, <see cref="NextPage"/>, <see cref="BaselineEstablished"/> and
/// <see cref="KnownPostIds"/> were written by every schema-1 writer and are therefore required keys. A record
/// missing one of them is incomplete and fails closed: a lost high-water mark would make an established watcher
/// (whose known ids are compacted below the mark) treat every older post as new after a restart.
/// </para>
/// </summary>
internal sealed record BooruWatcherRecord(
    string WatcherId,
    string SourceId,
    string Query,
    string State,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastCheckedAtUtc = null,
    DateTimeOffset? CooldownUntilUtc = null,
    string? ErrorCode = null,
    [property: JsonRequired] string? HighWaterMark = null,
    [property: JsonRequired] int NextPage = 0,
    [property: JsonRequired] bool BaselineEstablished = false,
    IReadOnlyList<string>? KnownPostIds = null,
    string? CursorBeforePostId = null,
    string? CheckStartHighWaterMark = null,
    bool CheckStartHighWaterMarkCaptured = false,
    string? ResumeState = null,
    int? PageSize = null,
    int? PageBudget = null,
    int PagesCheckedInRun = 0,
    bool BudgetLimited = false)
{
    [JsonRequired]
    public IReadOnlyList<string> KnownPostIds { get; init; } = KnownPostIds ?? Array.Empty<string>();

    // Desktop-only projection from the independently committed watcher report store.
    [JsonIgnore]
    internal BooruWatcherCheckReport? LastCheckReport { get; init; }

    [JsonIgnore]
    public DateTimeOffset? PauseUntilUtc { get; init; }
}

/// <summary>Catalog links are counted even when the linked original is currently unavailable.</summary>
internal readonly record struct BooruWatcherFindings(int Hits, int LocalLinks, string? LatestPostId, bool LatestPostSaved);

/// <summary>Versioned additive Booru catalog. The file contains no private-tag data.</summary>
internal sealed record BooruCatalogSnapshot(
    int SchemaVersion,
    IReadOnlyList<BooruPostRecord> Posts,
    IReadOnlyList<BooruWatcherRecord> Watchers)
{
    [JsonIgnore]
    internal Func<BooruPostKey, bool>? ContentUnconfirmed { get; init; }

    [JsonIgnore]
    internal BooruContentFilter? PresentationFilter { get; init; }

    [JsonIgnore]
    internal BooruCatalogStore? SourceStore { get; init; }

    [JsonIgnore]
    internal long ContentRevision { get; init; }

    internal BooruContentDecision CheckContent(BooruPostClaim claim, BooruContentFilter? filter = null) =>
        BooruContentFilter.Check(claim, filter ?? PresentationFilter, ContentUnconfirmed?.Invoke(claim.Identity) == true,
            inProgress: SourceStore?.ObservationsInProgress(claim.Identity));

    internal BooruPostRecord? VisiblePost(BooruPostKey identity) =>
        TryGetPost(identity) is { } record && CheckContent(record.Post).IsAllowed ? record : null;

    /// <summary>
    /// A cached claim (a saved tab row) checked against the evidence of this catalog, including the pending fence
    /// and held observations. A cached row has no observation stamp that could establish which content fields are newer.
    /// </summary>
    internal bool AllowsCachedClaim(BooruPostClaim cached, BooruContentFilter? filter) =>
        TryGetPost(cached.Identity)?.Post is { } stored
            ? BooruContentFilter.AllowsUnsequenced(cached, stored, claim => CheckContent(claim, filter).IsAllowed)
            : CheckContent(cached, filter).IsAllowed;

    // Retain the original schema for Danbooru-only profiles until they actually contain a scoped identity.
    internal const int CurrentSchemaVersion = 1;
    internal const int ScopedIdentitySchemaVersion = 2;
    internal static BooruCatalogSnapshot Empty => new(CurrentSchemaVersion,
        Array.Empty<BooruPostRecord>(), Array.Empty<BooruWatcherRecord>());

    // Report and deadline overlays share both the immutable post list and the store's post-index dictionary.
    private static readonly ConditionalWeakTable<IReadOnlyList<BooruPostRecord>, Dictionary<BooruPostKey, int>> PostIndices = new();

    internal static void RegisterPostIndex(IReadOnlyList<BooruPostRecord> posts, Dictionary<BooruPostKey, int> index)
    {
        if (posts.Count > 0 && !PostIndices.TryGetValue(posts, out _))
            PostIndices.AddOrUpdate(posts, index);
    }

    /// <summary>One post of this snapshot by identity, or null (the first one of equal identity, as a scan would find).</summary>
    internal BooruPostRecord? TryGetPost(string sourceId, string postId) => TryGetPost(BooruPostKey.FromLegacy(sourceId, postId));

    internal BooruPostRecord? TryGetPost(BooruPostKey identity)
    {
        IReadOnlyList<BooruPostRecord> posts = Posts;
        if (posts.Count == 0) return null;
        Dictionary<BooruPostKey, int> index = PostIndices.GetValue(posts, static list =>
        {
            Dictionary<BooruPostKey, int> made = new(list.Count);
            for (int i = 0; i < list.Count; i++) made.TryAdd(list[i].Identity, i);
            return made;
        });
        return index.TryGetValue(identity, out int found) ? posts[found] : null;
    }
}

/// <summary>Current size of the catalog file against its configured write limit (for a visible warning).</summary>
internal sealed record BooruCatalogUsage(long DocumentBytes, int PostCount, int WatcherCount, long LimitBytes)
{
    /// <summary>Share of the limit at which the UI warns that the catalog is filling up.</summary>
    internal const double WarningFraction = 0.75;

    internal double Fraction => LimitBytes <= 0 ? 1 : (double)DocumentBytes / LimitBytes;
    internal bool NearLimit => Fraction >= WarningFraction;
}

/// <summary>Read/write counters of one store instance (measurement in tests; never used for decisions).</summary>
internal readonly record struct BooruCatalogStoreCounters(long FullReads, long Writes, long CachedReads);

/// <summary>
/// Profile-owned additive storage for Booru claims and watchers. The file is deliberately separate
/// from the archive/session stores so an old profile can be opened without rewriting existing data.
/// Every mutation is guarded by the exact profile lease and its store-writer admission; reads are
/// passive but still use the live lease. Invalid or newer data fails closed instead of becoming an
/// empty catalog.
/// <para>
/// Caching: the last validated, frozen (immutable) snapshot is kept together with the identity of the
/// file it came from (device, inode, size, modification and change time on Unix; volume, file id, size,
/// last-write and change time on Windows). A read reuses it only while the file on disk still has exactly
/// that identity; any other change underneath (another writer, a restored copy, damage) makes the next read
/// parse and validate the file again, failing closed as before. A same-size rewrite within the file
/// system's timestamp resolution can still go unseen: external writers while MeowChan runs are not
/// supported (the profile lease excludes a second instance, and the store itself only replaces the file
/// by rename). The store's own successful write replaces the cache with the snapshot it wrote; a failed
/// write drops it. Because the cached snapshot was validated, a mutation validates only the records it
/// changes (identity uniqueness is kept by the indexes); that is the same rule set the full validation
/// applies per record, so the written document satisfies exactly the old fail-closed checks.
/// </para>
/// <para>
/// Size: writes are bounded by <see cref="DocumentLimitBytes"/> (user setting, default
/// <see cref="DefaultDocumentLimitBytes"/>). Reads are bounded only by the technical ceiling
/// <see cref="MaximumDocumentBytes"/>, so lowering the setting below the current size never makes an
/// existing catalog unreadable; it only stops further growth.
/// </para>
/// </summary>
/// <summary>
/// One watcher's private page delta (P-066). Only a successful page commit publishes these observations and
/// intents, before any queue offer and before the watcher cursor advances. The store's write lock orders access.
/// </summary>
internal sealed class BooruCatalogPageBatch(BooruCatalogStore store)
{
    internal BooruCatalogStore Store { get; } = store;
    internal Dictionary<BooruPostKey, (BooruPostRecord? Before, BooruPostRecord After)> Posts { get; } = new();
    internal List<Func<bool>> OwnerChecks { get; } = new();
    internal HashSet<BooruPostClaimTag> Tags { get; } = new();
    internal bool IsClosed { get; private set; }
    internal bool InputPostConflicted { get; private set; }
    internal void MarkInputPostConflicted() => InputPostConflicted = true;

    private readonly TaskCompletionSource _publication = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Publication => _publication.Task;
    internal void ConfirmPublication() => _publication.SetResult();

    internal void Close()
    {
        IsClosed = true;
        Posts.Clear();
        OwnerChecks.Clear();
        Tags.Clear();
    }
}

internal sealed class BooruCatalogStore
{
    internal const string FileName = "booru-catalog.json";
    /// <summary>
    /// Technical ceiling for reading and for the configurable write limit. The whole document is held in memory
    /// and every mutation rewrites and flushes it, so a larger catalog makes each watcher page and download
    /// noticeably slower; the ceiling keeps that bounded and keeps a damaged file from exhausting memory.
    /// </summary>
    internal const int MaximumDocumentBytes = 128 * 1024 * 1024;
    /// <summary>Default write limit (the fixed limit before it became a setting).</summary>
    internal const int DefaultDocumentLimitBytes = 32 * 1024 * 1024;
    /// <summary>Smallest accepted write limit.</summary>
    internal const int MinimumDocumentLimitBytes = 8 * 1024 * 1024;
    // The remaining bounds validate provider claims and records; they are not growth limits a user can reach by
    // normal use (a post has one claim, at most a few findings per search or watcher, and watcher id lists are
    // compacted by the mapper), so they stay fixed technical limits.
    internal const int MaximumClaimTextLength = 16 * 1024;
    internal const int MaximumTags = 10_000;
    internal const int MaximumMediaVariants = 16;
    internal const int MaximumFindings = 10_000;
    internal const int MaximumKnownPostIds = 100_000;
    /// <summary>
    /// Sanity bound for <see cref="BooruWatcherRecord.NextPage"/>, the page ordinal of a traversal. It is not a
    /// paging limit: every page after the first is requested below the stored cursor, never by number, so a
    /// catch-up may span any number of checks. One million pages of 20 posts exceeds any real backlog; the
    /// bound only keeps a corrupt record from overflowing the counter. Records written before cursor paging
    /// (next page at most 6) stay valid and continue below their stored cursor.
    /// </summary>
    internal const int MaximumWatcherPage = 1_000_000;

    private static readonly ConditionalWeakTable<object, WatcherFindingCache> WatcherCounts = new();

    private sealed class CatalogChanges(ProfileLease lease)
    {
        internal BooruPendingContentStore PendingContent { get; } = new(lease);
        private long _localRatingRevision;
        private long _observationsInProgressRevision;
        internal ConcurrentDictionary<BooruPostKey, ImmutableList<BooruPostClaim>> ObservingPage { get; } = new();
        internal ConcurrentDictionary<BooruPostKey, byte> FailedContentWrites { get; } = new();
        internal event Action? LocalRatingChanged;
        internal event Action? ObservedPageStarted;
        internal event Action? ObservedPageFinished;
        internal event Action<BooruPostKey>? WatcherFindingsChanged;
        internal event Action<BooruPostKey, bool>? WatcherFindingInvalidated;
        internal event Action<string>? ProviderCooldownReset;

        internal long LocalRatingRevision => Volatile.Read(ref _localRatingRevision);
        internal long ObservationsInProgressRevision => Volatile.Read(ref _observationsInProgressRevision);
        internal void OnObservedPageStarted()
        {
            Interlocked.Increment(ref _observationsInProgressRevision);
            Publish(() => ObservedPageStarted?.Invoke());
        }
        internal void PublishLocalRating()
        {
            Interlocked.Increment(ref _localRatingRevision);
            LocalRatingChanged?.Invoke();
        }
        internal void OnObservedPageFinished() => Publish(() => ObservedPageFinished?.Invoke());
        internal void PublishWatcherFindings(BooruPostKey post, bool contentChanged)
        {
            WatcherFindingInvalidated?.Invoke(post, contentChanged);
            WatcherFindingsChanged?.Invoke(post);
        }
        internal void PublishProviderCooldownReset(string sourceId) => ProviderCooldownReset?.Invoke(sourceId);
    }

    private static readonly ConditionalWeakTable<ProfileLease, CatalogChanges> ChangesByProfile = new();

    private readonly object _sync = new();
    private readonly ProfileLease _lease;
    private readonly string _path;
    private readonly Func<string, RegularProfileFileIdentity?> _identifyCatalog;
    private readonly JsonSerializerOptions _json;
    private readonly CatalogChanges _changes;
    private Cache? _cache;
    private CatalogSummary? _summary;
    private long _documentLimitBytes = DefaultDocumentLimitBytes;
    private long _fullReads;
    private long _writes;
    private long _cachedReads;
    private bool _sweptTemporaries;

    internal BooruCatalogStore(string profileDirectory, ProfileLease lease,
        Func<string, RegularProfileFileIdentity?>? identifyCatalog = null)
    {
        ArgumentNullException.ThrowIfNull(lease);
        string directory = ProfileLease.NormalizeDirectory(profileDirectory);
        lease.EnsureMatches(directory);
        _lease = lease;
        _path = Path.Combine(lease.ProfileDirectory, FileName);
        _identifyCatalog = identifyCatalog ?? RegularProfileFile.TryGetIdentity;
        _json = CreateJsonOptions();
        _changes = ChangesByProfile.GetValue(lease, static profile => new CatalogChanges(profile));
    }

    internal string FilePath => _path;
    internal ProfileLease ProfileLease => _lease;

    /// <summary>Starts staging one watcher page (P-066); see <see cref="BooruCatalogPageBatch"/>.</summary>
    internal BooruCatalogPageBatch BeginPageBatch() => new(this);

    // Observers schedule refreshes without reading the catalog under its write lock.
    internal event Action? LocalRatingChanged
    {
        add => _changes.LocalRatingChanged += value;
        remove => _changes.LocalRatingChanged -= value;
    }

    internal event Action? ObservedPageStarted
    {
        add => _changes.ObservedPageStarted += value;
        remove => _changes.ObservedPageStarted -= value;
    }

    internal event Action? ObservedPageFinished
    {
        add => _changes.ObservedPageFinished += value;
        remove => _changes.ObservedPageFinished -= value;
    }

    internal event Action<string>? ProviderCooldownReset
    {
        add => _changes.ProviderCooldownReset += value;
        remove => _changes.ProviderCooldownReset -= value;
    }

    internal void NotifyProviderCooldownReset(string sourceId) => _changes.PublishProviderCooldownReset(sourceId);

    internal long LocalRatingRevision => _changes.LocalRatingRevision;

    internal IDisposable HoldObservedPage(IReadOnlyList<BooruPostClaim> posts) => new ObservedPage(_changes, posts);

    private sealed class ObservedPage : IDisposable
    {
        private readonly CatalogChanges _changes;
        private readonly IReadOnlyList<BooruPostClaim> _posts;

        internal ObservedPage(CatalogChanges changes, IReadOnlyList<BooruPostClaim> posts)
        {
            _changes = changes;
            _posts = posts;
            foreach (var post in posts) changes.ObservingPage.AddOrUpdate(post.Identity, ImmutableList.Create(post), (_, prior) => prior.Add(post));
            if (posts.Count > 0) changes.OnObservedPageStarted();
        }

        public void Dispose()
        {
            foreach (var post in _posts)
            {
                var remaining = _changes.ObservingPage.AddOrUpdate(post.Identity, ImmutableList<BooruPostClaim>.Empty, (_, prior) => prior.Remove(post));
                if (remaining.IsEmpty)
                    _changes.ObservingPage.TryRemove(new KeyValuePair<BooruPostKey, ImmutableList<BooruPostClaim>>(post.Identity, remaining));
            }
            if (_posts.Count > 0 && _changes.ObservingPage.IsEmpty) _changes.OnObservedPageFinished();
        }
    }

    internal bool HasObservationsInProgress => !_changes.ObservingPage.IsEmpty;
    internal long ObservationsInProgressRevision => _changes.ObservationsInProgressRevision;

    internal ImmutableList<BooruPostClaim> ObservationsInProgress(BooruPostKey key) =>
        _changes.ObservingPage.GetValueOrDefault(key) ?? ImmutableList<BooruPostClaim>.Empty;

    internal IDisposable BeginContentRequest(string sourceId, string instanceId = BooruPostKey.DefaultInstance,
        string? postId = null, ProfileAdmissionToken? admission = null)
    {
        using ProfileAdmissionToken? entered = admission is null ? _lease.Admission.EnterStoreWriter(CancellationToken.None) : null;
        ProfileAdmissionToken writer = admission ?? entered!;
        return _lease.RunStoreWrite(writer, () =>
        {
            _changes.PendingContent.Begin(sourceId, instanceId, postId, () => ReadStorageRelocationSnapshot().Posts);
            return new ContentRequest(this, sourceId, instanceId, postId);
        });
    }

    private sealed class ContentRequest(BooruCatalogStore store, string sourceId, string instanceId, string? postId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                store._lease.RunExclusive(() =>
                {
                    store._changes.PendingContent.End(sourceId, instanceId, postId);
                    return true;
                });
            }
            catch (ObjectDisposedException)
            {
                // The profile lease is already closed; the request marker stays on disk fail-closed.
            }
        }
    }

    internal bool HasSavedTab(BooruPostKey key) => _lease.RunExclusive(() => _changes.PendingContent.HasSavedTab(key));

    internal bool IsContentKnownClear(BooruPostKey key) =>
        _lease.IsHeld && !_changes.FailedContentWrites.ContainsKey(key) && _changes.PendingContent.IsKnownClear(key);

    internal bool NeedsContentConfirmation(BooruPostKey key)
    {
        if (!_lease.IsHeld || _changes.FailedContentWrites.ContainsKey(key)) return true;
        try
        {
            if (_changes.PendingContent.IsKnownClear(key)) return false;
            // A successful replacement holds the lease through removal of its temporary fence.
            return _lease.RunExclusive(() => _changes.PendingContent.For(key) != 0);
        }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception)) { return true; }
    }

    internal void MarkContentUnconfirmed(BooruPostKey key, BooruPostClaimPresence fields, ProfileAdmissionToken? admission = null)
    {
        // Preserve the request marker even if the admission domain refuses the following writer.
        bool firstFailure = _lease.RunExclusive(() =>
        {
            _changes.PendingContent.RequireDurability(key);
            return _changes.FailedContentWrites.TryAdd(key, 0);
        });
        if (firstFailure) PublishContentConfirmationChanged(key);
        // A catalog read can itself fail before the normal write-ahead fence is installed.
        using ProfileAdmissionToken? entered = admission is null ? _lease.Admission.EnterStoreWriter(CancellationToken.None) : null;
        ProfileAdmissionToken writer = admission ?? entered!;
        _lease.RunStoreWrite(writer, () =>
        {
            var pending = _changes.PendingContent;
            pending.MaterializeOrphans(key.SourceId, key.InstanceId, () => ReadStorageRelocationSnapshot().Posts);
            pending.Set(key, pending.For(key) | fields);
            pending.ConfirmDurability(key);
            pending.ReleaseIdleMarker(key.SourceId, key.InstanceId);
            return true;
        });
    }

    private void PublishContentConfirmationChanged(BooruPostKey key) => Publish(() =>
    {
        _changes.PublishLocalRating();
        _changes.PublishWatcherFindings(key, contentChanged: true);
    });

    // Observers can reenter the catalog, the scheduler or the UI synchronously. A catalog write therefore
    // queues its notifications and raises them only after both the profile lease and _sync were released.
    [ThreadStatic] private static List<Action>? t_deferredPublications;
    [ThreadStatic] private static int t_catalogWriteDepth;

    private T RunCatalogWrite<T>(ProfileAdmissionToken admission, Func<T> operation)
    {
        t_catalogWriteDepth++;
        try { return _lease.RunStoreWrite(admission, operation); }
        finally
        {
            // A durable replacement stays published even if a later step of the same write failed.
            if (--t_catalogWriteDepth == 0 && t_deferredPublications is { } pending)
            {
                t_deferredPublications = null;
                foreach (Action publish in pending) publish();
            }
        }
    }

    private static void Publish(Action publish)
    {
        if (t_catalogWriteDepth > 0) (t_deferredPublications ??= new()).Add(publish);
        else publish();
    }

    // This also covers pending originals and writes from another store for the same profile.
    internal event Action<BooruPostKey, bool>? WatcherFindingInvalidated
    {
        add => _changes.WatcherFindingInvalidated += value;
        remove => _changes.WatcherFindingInvalidated -= value;
    }

    internal event Action<BooruPostKey>? WatcherFindingsChanged
    {
        add => _changes.WatcherFindingsChanged += value;
        remove => _changes.WatcherFindingsChanged -= value;
    }

    /// <summary>Configured write limit in bytes, between <see cref="MinimumDocumentLimitBytes"/> and <see cref="MaximumDocumentBytes"/>.</summary>
    internal long DocumentLimitBytes
    {
        get => Interlocked.Read(ref _documentLimitBytes);
        set
        {
            if (value is < MinimumDocumentLimitBytes or > MaximumDocumentBytes)
                throw new ArgumentOutOfRangeException(nameof(value), "The Booru catalog limit is outside its supported range.");
            Interlocked.Exchange(ref _documentLimitBytes, value);
        }
    }

    internal BooruCatalogStoreCounters Counters => new(Interlocked.Read(ref _fullReads), Interlocked.Read(ref _writes),
        Interlocked.Read(ref _cachedReads));

    internal bool HasCachedSnapshot
    {
        get { lock (_sync) return _cache is not null; }
    }

    /// <summary>
    /// Drops the resident full catalog snapshot (posts, tags, findings, post index, vocabulary) and derived
    /// pending/saved-tab caches while keeping the lightweight <see cref="_summary"/> and all fail-closed content
    /// durability fences intact. Returns true when a cached snapshot was released.
    /// </summary>
    internal bool ReleaseCachedSnapshot()
    {
        bool released;
        lock (_sync)
        {
            released = _cache is not null;
            _cache = null;
        }
        try
        {
            _lease.TryRunExclusive(() =>
            {
                _changes.PendingContent.ReleaseHiddenCache();
                return true;
            }, out _);
        }
        catch (ObjectDisposedException) { }
        return released;
    }

    // These are instance-only test observers. They never grant authority and run while the
    // accepted store-writer token is pinned, immediately around the actual replacement.
    internal Action<ProfileAdmissionToken>? BeforeAdmittedMutationForTests { get; set; }
    internal Action<ProfileAdmissionToken>? AfterAdmittedMutationForTests { get; set; }
    internal Action? BeforeCatalogFenceReleaseFlushForTests { get; set; }

    /// <summary>
    /// Validates the catalog fail-closed at startup and caches only its lightweight summary (counts, watchers,
    /// pending/linked flags) without retaining the full post/tag graph in memory until actually needed.
    /// </summary>
    internal void ValidateOnStartup() => _lease.RunExclusive(() =>
    {
        lock (_sync)
        {
            LoadSummaryLocked(sweepTemporaries: true);
            return true;
        }
    });

    /// <summary>Reads only the frozen watcher records, using the lightweight summary when the file is unchanged.</summary>
    internal IReadOnlyList<BooruWatcherRecord> ReadWatchers(bool sweepTemporaries = true) => _lease.RunExclusive(() =>
    {
        lock (_sync) return LoadSummaryLocked(sweepTemporaries).Watchers;
    });

    /// <summary>
    /// Reads posts with pending originals matching <paramref name="predicate"/> without loading the full post graph
    /// when the validated summary shows no matching pending originals.
    /// </summary>
    internal IReadOnlyList<BooruPostRecord> ReadPendingOriginals(Func<BooruPostKey, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return _lease.RunExclusive<IReadOnlyList<BooruPostRecord>>(() =>
        {
            lock (_sync)
            {
                CatalogSummary summary = LoadSummaryLocked(sweepTemporaries: true);
                bool any = false;
                BooruPostKey[] keys = summary.PendingOriginalKeys;
                for (int i = 0; i < keys.Length; i++)
                {
                    if (predicate(keys[i])) { any = true; break; }
                }
                if (!any) return ReadOnlyCollection<BooruPostRecord>.Empty;
                Cache cache = LoadLocked(sweepTemporaries: false);
                return cache.Snapshot.Posts
                    .Where(record => record.HasPendingOriginal && predicate(record.Identity))
                    .ToArray();
            }
        });
    }

    /// <summary>True when at least one stored post links a local asset, checked via the lightweight summary.</summary>
    internal bool HasLinkedOriginals(bool sweepTemporaries = false) => _lease.RunExclusive(() =>
    {
        lock (_sync) return LoadSummaryLocked(sweepTemporaries).HasLinkedPosts;
    });

    /// <summary>Passively reads the current catalog under the live profile lease. The snapshot is immutable.</summary>
    internal BooruCatalogSnapshot Read() => Read(sweepTemporaries: true);

    internal BooruCatalogSnapshot Read(bool sweepTemporaries) => _lease.RunExclusive(() =>
    {
        lock (_sync) return LoadLocked(sweepTemporaries).ForPresentation(this);
    });

    internal BooruCatalogSnapshot ReadForTabAdmission() => _lease.RunExclusive(() =>
    {
        lock (_sync) return LoadLocked(sweepTemporaries: false, requireStrongIdentity: true).ForPresentation(this);
    });

    internal BooruCatalogSnapshot ReadStorageRelocationSnapshot() => _lease.RunExclusive(() =>
    {
        lock (_sync) return LoadLocked(sweepTemporaries: false).Snapshot;
    });

    // The relocation caller holds the profile write lock through publication of these exact bytes.
    internal Action? PrepareStoragePathSwitch(ProfileAdmissionToken admission, IReadOnlyDictionary<string, string> paths,
        IReadOnlySet<BooruPostKey> selected, string? destinationRoot, bool recovering, out bool retained)
    {
        string? normalizedRoot = NormalizeOutputRoot(destinationRoot);
        retained = false;
        lock (_sync)
        {
            Cache cache = LoadLocked(sweepTemporaries: false);
            BooruPostRecord[]? posts = null;
            for (int i = 0; i < cache.Snapshot.Posts.Count; i++)
            {
                BooruPostRecord post = cache.Snapshot.Posts[i];
                if (!selected.Contains(post.Identity) || post.LocalPath is not { } source
                    || !paths.TryGetValue(source, out string? target)) continue;
                BooruPostRecord relocated = post with
                {
                    LocalPath = target,
                    OriginalOutputRoot = post.OriginalOutputRoot is null ? null
                        : cache.Vocabulary.Intern(normalizedRoot ?? post.OriginalOutputRoot)
                };
                ValidatePostRecord(relocated);
                (posts ??= cache.Snapshot.Posts.ToArray())[i] = relocated;
            }
            if (posts == null) return null;
            BooruCatalogSnapshot next = cache.Snapshot with { Posts = Array.AsReadOnly(posts) };
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(next, _json);
            long limit = DocumentLimitBytes;
            if (bytes.Length > WriteCeiling(cache.DocumentBytes, limit, stateChangeOnly: true))
            {
                if (!recovering) throw CatalogFull(bytes.Length, limit);
                retained = true;
                return null;
            }
            return () =>
            {
                lock (_sync) PublishLocked(cache, next, bytes, null, null, admission, CancellationToken.None);
            };
        }
    }

    /// <summary>One stored post by identity (indexed lookup), or null.</summary>
    internal BooruPostRecord? TryGetPost(string sourceId, string postId) => TryGetPost(BooruPostKey.FromLegacy(sourceId, postId));

    internal BooruPostRecord? TryGetPost(BooruPostKey identity) => _lease.RunExclusive(() =>
    {
        lock (_sync)
        {
            Cache cache = LoadLocked();
            return cache.Posts.TryGetValue(identity, out int index) ? cache.Snapshot.Posts[index] : null;
        }
    });

    /// <summary>Size of the catalog file, its counts and the configured write limit.</summary>
    internal BooruCatalogUsage GetUsage(BooruContentFilter? presentationFilter = null) => _lease.RunExclusive(() =>
    {
        lock (_sync)
        {
            if (presentationFilter is null)
            {
                CatalogSummary summary = LoadSummaryLocked(sweepTemporaries: true);
                return new BooruCatalogUsage(summary.DocumentBytes, summary.PostCount, summary.Watchers.Count,
                    DocumentLimitBytes);
            }
            Cache cache = LoadLocked();
            int postCount = AllowedPostCount(cache.ForPresentation(this), presentationFilter);
            return new BooruCatalogUsage(cache.DocumentBytes, postCount, cache.Snapshot.Watchers.Count,
                DocumentLimitBytes);
        }
    });

    private static int AllowedPostCount(BooruCatalogSnapshot snapshot, BooruContentFilter filter)
    {
        if (snapshot.SourceStore is { } store && !store._changes.ObservingPage.IsEmpty)
            return new WatcherFindingCache(snapshot).AllowedPostCount(filter);
        object cacheKey = (object?)snapshot.ContentUnconfirmed ?? snapshot.Posts;
        return WatcherCounts.GetValue(cacheKey, _ => new WatcherFindingCache(snapshot with { PresentationFilter = null }))
            .AllowedPostCount(filter);
    }

    /// <summary>Visible findings, computed once per presentation revision and content filter.</summary>
    internal static IReadOnlyDictionary<(string Source, string Instance, string Watcher), BooruWatcherFindings> WatcherFindings(
        BooruCatalogSnapshot snapshot, BooruContentFilter? filter)
    {
        // The presentation fence is shared by report overlays and replaced when the local rating revision changes.
        if (snapshot.SourceStore is { } store && !store._changes.ObservingPage.IsEmpty)
            return new WatcherFindingCache(snapshot).For(filter ?? snapshot.PresentationFilter);
        object cacheKey = (object?)snapshot.ContentUnconfirmed ?? snapshot.Posts;
        return WatcherCounts.GetValue(cacheKey, _ => new WatcherFindingCache(snapshot with { PresentationFilter = null })).For(filter ?? snapshot.PresentationFilter);
    }

    private sealed class WatcherFindingCache
    {
        private readonly BooruCatalogSnapshot _snapshot;
        private readonly Lazy<Dictionary<(string, string, string), BooruWatcherFindings>> _unfiltered;
        private readonly ConditionalWeakTable<BooruContentFilter, Lazy<Dictionary<(string, string, string), BooruWatcherFindings>>>
            _filtered = new();
        private readonly ConditionalWeakTable<BooruContentFilter, Lazy<int>> _allowedPostCounts = new();

        internal WatcherFindingCache(BooruCatalogSnapshot snapshot)
        {
            _snapshot = snapshot;
            _unfiltered = new(() => Compute(null));
        }

        internal IReadOnlyDictionary<(string, string, string), BooruWatcherFindings> For(BooruContentFilter? filter) =>
            filter is null ? _unfiltered.Value : _filtered.GetValue(filter, value => new(() => Compute(value))).Value;

        internal int AllowedPostCount(BooruContentFilter filter) =>
            _allowedPostCounts.GetValue(filter, value => new(() => ComputeAllowedPostCount(value))).Value;

        private int ComputeAllowedPostCount(BooruContentFilter filter)
        {
            int count = 0;
            IReadOnlyList<BooruPostRecord> posts = _snapshot.Posts;
            for (int i = 0; i < posts.Count; i++)
                if (_snapshot.CheckContent(posts[i].Post, filter).IsAllowed) count++;
            return count;
        }

        private Dictionary<(string, string, string), BooruWatcherFindings> Compute(BooruContentFilter? filter)
        {
            Dictionary<(string, string, string), BooruWatcherFindings> counts = new();
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (BooruPostRecord post in _snapshot.Posts)
            {
                if (!post.Findings.Any(static finding => finding.Kind == BooruFindingKind.Watcher)
                    || !_snapshot.CheckContent(post.Post, filter).IsAllowed) continue;
                bool locallyLinked = post.LocalAssetId is { Length: > 0 };
                seen.Clear();
                foreach (BooruFinding finding in post.Findings)
                {
                    if (finding.Kind != BooruFindingKind.Watcher || finding.WatcherId is not { } watcherId || !seen.Add(watcherId))
                        continue;
                    var key = (post.SourceId, post.Identity.InstanceId, watcherId);
                    BooruWatcherFindings countsForWatcher = counts.GetValueOrDefault(key);
                    bool latest = DanbooruPostReference.IsValidPostId(post.PostId)
                        && (countsForWatcher.LatestPostId is not { } previous || DanbooruPostReference.ComparePostIds(post.PostId, previous) > 0);
                    counts[key] = new(countsForWatcher.Hits + 1, countsForWatcher.LocalLinks + (locallyLinked ? 1 : 0),
                        latest ? post.PostId : countsForWatcher.LatestPostId, latest ? locallyLinked : countsForWatcher.LatestPostSaved);
                }
            }
            return counts;
        }
    }

    internal BooruPostRecord UpsertPost(BooruPostClaim post, DateTimeOffset observedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        ValidatePostClaim(post);
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return UpsertPostAdmitted(post, observedAtUtc, admission, cancellationToken);
    }

    /// <summary>Upserts a claim while the caller retains the exact accepted profile reservation.</summary>
    internal BooruPostRecord UpsertPostAdmitted(BooruPostClaim post, DateTimeOffset observedAtUtc,
        ProfileAdmissionToken admission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        ValidatePostClaim(post);
        return RunCatalogWrite(admission, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                int index = IndexOf(cache, post.Identity);
                BooruPostRecord next = Merged(cache, index, FreezeClaim(post, cache.Vocabulary, cache.TagTable), observedAtUtc.ToUniversalTime());
                return WritePostLocked(cache, index, next, admission, cancellationToken);
            }
        });
    }

    /// <summary>
    /// Adds a finding without duplicating an active queue identity. The same provider post may retain
    /// a search, one-shot and any number of watcher findings.
    /// </summary>
    internal BooruPostRecord AddFinding(string sourceId, string postId, BooruFindingKind kind,
        string? watcherId, string? query, DateTimeOffset foundAtUtc,
        CancellationToken cancellationToken = default)
    {
        ValidateFindingArguments(BooruPostKey.FromLegacy(sourceId, postId), kind, watcherId, query);
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return AddFindingAdmitted(sourceId, postId, kind, watcherId, query, foundAtUtc, admission, cancellationToken);
    }

    internal BooruPostRecord AddFindingAdmitted(string sourceId, string postId, BooruFindingKind kind,
        string? watcherId, string? query, DateTimeOffset foundAtUtc, ProfileAdmissionToken admission,
        CancellationToken cancellationToken = default)
    {
        ValidateFindingArguments(BooruPostKey.FromLegacy(sourceId, postId), kind, watcherId, query);
        return RunCatalogWrite(admission, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                int index = IndexOf(cache, BooruPostKey.FromLegacy(sourceId, postId));
                if (index < 0) throw new InvalidOperationException("A provider post must be stored before its finding.");
                BooruPostRecord current = cache.Snapshot.Posts[index];
                BooruPostRecord next = WithFinding(current, kind, watcherId, query, foundAtUtc.ToUniversalTime(), cache.Vocabulary);
                // An identical finding only widens the observation range; nothing to write when that is unchanged.
                if (next.Findings.Count == current.Findings.Count && next.FirstSeenAtUtc == current.FirstSeenAtUtc
                    && next.LastSeenAtUtc == current.LastSeenAtUtc)
                    return next;
                return WritePostLocked(cache, index, next, admission, cancellationToken);
            }
        });
    }

    /// <summary>
    /// One explicit observation in a single durable write: the claim is merged (as <see cref="UpsertPost"/>), the
    /// finding is added (as <see cref="AddFinding"/>) and, if <paramref name="decideIntent"/> returns a value, the
    /// original intent is set (as <see cref="SetOriginalIntent(BooruPostKey, BooruOriginalIntentUpdate, CancellationToken)"/>) on the merged record. The callback runs inside
    /// the store's write lock: it must be fast, must not take other locks and must not call the store. A crash
    /// leaves either the previous document or all three changes, never a claim whose request is missing.
    /// </summary>
    /// <remarks>
    /// With a <paramref name="batch"/> the merged record stays private until <see cref="CommitPageBatch"/>.
    /// Nothing may be handed to the download queue before that commit.
    /// </remarks>
    internal BooruPostRecord RecordObservation(BooruPostClaim post, DateTimeOffset observedAtUtc, BooruFindingKind kind,
        string? watcherId, string? query, Func<BooruPostRecord, BooruOriginalIntentUpdate?>? decideIntent = null,
        CancellationToken cancellationToken = default, BooruCatalogPageBatch? batch = null, ProfileAdmissionToken? admission = null)
    {
        if (batch is not null && !ReferenceEquals(batch.Store, this))
            throw new ArgumentException("The page batch belongs to a different catalog store.", nameof(batch));
        ArgumentNullException.ThrowIfNull(post);
        ValidatePostClaim(post);
        ValidateFindingArguments(post.Identity, kind, watcherId, query);
        using ProfileAdmissionToken? entered = admission is null ? _lease.Admission.EnterStoreWriter(cancellationToken) : null;
        ProfileAdmissionToken writer = admission ?? entered!;
        return RunCatalogWrite(writer, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                int index = IndexOf(cache, post.Identity);
                BooruPostRecord? before = index < 0 ? null : cache.Snapshot.Posts[index];
                BooruPostRecord? current = before;
                if (batch is not null)
                {
                    if (batch.IsClosed) throw new InvalidOperationException("The Booru page batch is closed.");
                    if (batch.Posts.TryGetValue(post.Identity, out var staged))
                    {
                        if (!SamePost(staged.Before, before))
                        {
                            batch.MarkInputPostConflicted();
                            throw new PagePublicationCancelledException();
                        }
                        before = staged.Before;
                        current = staged.After;
                    }
                }
                DateTimeOffset observed = observedAtUtc.ToUniversalTime();
                BooruPostRecord next = WithFinding(MergeObservation(current, FreezeClaim(post, cache.Vocabulary, cache.TagTable, batch?.Tags), observed),
                    kind, watcherId, query, observed, cache.Vocabulary);
                if (decideIntent?.Invoke(next) is BooruOriginalIntentUpdate update)
                    next = WithOriginalIntent(next, update);
                if (batch is null) return WritePostLocked(cache, index, next, writer, cancellationToken);

                BooruPostRecord frozen = FreezePostRecord(next, cache.Vocabulary, cache.TagTable, batch.Tags, existing: current);
                ValidatePostRecord(frozen);
                batch.Posts[post.Identity] = (before, frozen);
                return frozen;
            }
        });
    }

    /// <summary>Fences changed fields before replacing the catalog and releases only confirmed fields afterward.</summary>
    internal bool SaveObservedContent(BooruPostKey identity, DateTimeOffset observed, CancellationToken cancellationToken,
        BooruPostClaim? content, bool withdraw, BooruPostClaimPresence confirmed, BooruPostClaim? observedMedia = null,
        ProfileAdmissionToken? admission = null)
    {
        ValidateIdentity(identity);
        DateTimeOffset observedAtUtc = observed.ToUniversalTime();
        using ProfileAdmissionToken? entered = admission is null ? _lease.Admission.EnterStoreWriter(cancellationToken) : null;
        ProfileAdmissionToken writer = admission ?? entered!;
        return RunCatalogWrite(writer, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                int index = IndexOf(cache, identity);
                var pending = _changes.PendingContent;
                pending.MaterializeOrphans(identity.SourceId, identity.InstanceId, () => cache.Snapshot.Posts);
                var before = pending.For(identity);
                // A failed withdrawal must retire the old original before a fresh affirmative response can admit it.
                withdraw |= before.HasFlag(BooruPostClaimPresence.Media);
                if (before.HasFlag(BooruPendingContentStore.RecheckOriginal) && (withdraw || observedMedia is not null))
                {
                    var previous = index < 0 ? null : cache.Snapshot.Posts[index].Post.Media
                        .FirstOrDefault(media => media.Role == BooruPostClaimMediaRole.Original);
                    var current = observedMedia?.Media.FirstOrDefault(media => media.Role == BooruPostClaimMediaRole.Original);
                    withdraw |= previous != current;
                    confirmed |= BooruPendingContentStore.RecheckOriginal;
                }
                var required = before | (content?.Fields ?? 0) | (withdraw ? BooruPostClaimPresence.Media : 0);
                pending.Set(identity, required);
                bool changed = false;
                if (withdraw)
                {
                    changed = WriteWithdrawalLocked(cache, index, identity, observedAtUtc, content, writer, cancellationToken);
                    confirmed |= BooruPostClaimPresence.Media;
                }
                else if (content is not null)
                {
                    var next = Merged(cache, index, FreezeClaim(content, cache.Vocabulary, cache.TagTable), observedAtUtc);
                    WritePostLocked(cache, index, next, writer, cancellationToken);
                    changed = true;
                }
                var remaining = required & ~confirmed;
                // Make the catalog rename durable *before* replacing or deleting the pending
                // evidence. Flushing after both namespace changes would leave a crash window.
                if (remaining != required) MakeCatalogPublicationDurableLocked();
                pending.Set(identity, remaining);
                pending.ConfirmDurability(identity);
                pending.ReleaseIdleMarker(identity.SourceId, identity.InstanceId);
                bool clearedFailure = remaining == 0 && _changes.FailedContentWrites.TryRemove(identity, out _);
                if (clearedFailure || (before == 0) != (remaining == 0))
                    PublishContentConfirmationChanged(identity);
                return changed || before != 0;
            }
        });
    }

    /// <summary>A rename is only crash-durable once its directory entry has been flushed.</summary>
    private void MakeCatalogPublicationDurableLocked()
    {
        // Match the platform boundary of AtomicJsonFile's directory flush: POSIX needs
        // an explicit fsync of the parent. Windows keeps its native replacement path.
        if (OperatingSystem.IsWindows()) return;
        BeforeCatalogFenceReleaseFlushForTests?.Invoke();
        string directory = Path.GetDirectoryName(_path)!;
        ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(directory);
        using var handle = identity.OpenMatchingDirectory(directory);
        _lease.EnsureDirectoryIdentity(handle);
        ProfileDirectoryIdentity.FlushPosixDirectory(handle);
        _lease.EnsureDirectoryIdentity();
    }

    private bool WriteWithdrawalLocked(Cache cache, int index, BooruPostKey identity, DateTimeOffset observedAtUtc,
        BooruPostClaim? content, ProfileAdmissionToken admission, CancellationToken cancellationToken)
    {
        if (index < 0)
        {
            string? instance = identity.InstanceId == BooruPostKey.DefaultInstance ? null : identity.InstanceId;
            BooruPostClaim claim = content ?? new(identity.SourceId, identity.PostId, BooruPostClaimPresence.None,
                InstanceId: instance);
            WritePostLocked(cache, index, new(identity.SourceId, identity.PostId, claim, observedAtUtc, observedAtUtc,
                OriginalIntent: BooruOriginalIntent.Unavailable, InstanceId: instance, OriginalWasWithdrawn: true),
                admission, cancellationToken);
            return true;
        }
        BooruPostRecord current = cache.Snapshot.Posts[index];
        var media = current.Post.Media;
        if (content is null && current.OriginalWasWithdrawn && !current.HasPendingOriginal
            && !media.Any(item => item.Role == BooruPostClaimMediaRole.Original && item.Url != null)) return false;
        BooruPostRecord next = current with
        {
            Post = (content is null ? current.Post : MergeClaims(current.Post, content)) with
            {
                Media = media.Select(item => item.Role == BooruPostClaimMediaRole.Original
                    ? item with { Url = null } : item).ToArray()
            },
            LastSeenAtUtc = Latest(current.LastSeenAtUtc, observedAtUtc),
            OriginalWasWithdrawn = true
        };
        // Preserve both a committed receipt and an explicit cancellation (including its watcher semantics).
        if (current.LocalAssetId is null && current.OriginalIntent != BooruOriginalIntent.Cancelled)
            next = WithOriginalIntent(next, BooruOriginalIntent.Unavailable);
        WritePostLocked(cache, index, next, admission, cancellationToken, stateChangeOnly: true);
        return true;
    }

    internal BooruPostRecord LinkLocalAsset(string sourceId, string postId, string assetId,
        string? localPath = null, CancellationToken cancellationToken = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return LinkLocalAssetAdmitted(BooruPostKey.FromLegacy(sourceId, postId), assetId, localPath, admission, cancellationToken);
    }

    internal BooruPostRecord LinkLocalAssetAdmitted(string sourceId, string postId, string assetId,
        string? localPath, ProfileAdmissionToken admission, CancellationToken cancellationToken = default) =>
        LinkLocalAssetAdmitted(BooruPostKey.FromLegacy(sourceId, postId), assetId, localPath, admission, cancellationToken);

    internal BooruPostRecord LinkLocalAssetAdmitted(BooruPostKey identity, string assetId,
        string? localPath, ProfileAdmissionToken admission, CancellationToken cancellationToken = default,
        Action<BooruPostClaim>? authorizeClaim = null, string? outputRoot = null)
    {
        ValidateIdentity(identity);
        ValidateRequiredText(assetId, nameof(assetId), 512);
        ValidateOptionalText(localPath, nameof(localPath), 4096);
        string? normalizedRoot = NormalizeOutputRoot(outputRoot);
        return RunCatalogWrite(admission, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                int index = IndexOf(cache, identity);
                if (index < 0) throw new InvalidOperationException("A provider post must be stored before its asset link.");
                // A committed link is a terminal intent; anything else would look pending after a restart.
                BooruPostRecord current = cache.Snapshot.Posts[index];
                authorizeClaim?.Invoke(current.Post);
                BooruPostRecord next = current with
                {
                    LocalAssetId = assetId,
                    LocalPath = localPath,
                    OriginalIntent = BooruOriginalIntent.Linked,
                    OriginalOutputRoot = current.OriginalOutputRoot ?? normalizedRoot,
                    OriginalOutputVolume = null,
                    OriginalAwaitingAdmission = false
                };
                return WritePostLocked(cache, index, next, admission, cancellationToken);
            }
        });
    }

    /// <summary>
    /// Records the durable intent for an original download. A cancelled or unavailable original must
    /// survive a restart so it is never silently re-admitted, and a queue refusal stays visible.
    /// </summary>
    internal BooruPostRecord SetOriginalIntent(string sourceId, string postId, BooruOriginalIntent intent,
        CancellationToken cancellationToken = default) =>
        SetOriginalIntent(BooruPostKey.FromLegacy(sourceId, postId), intent, cancellationToken);

    internal BooruPostRecord SetOriginalIntent(BooruPostKey identity, BooruOriginalIntentUpdate update,
        CancellationToken cancellationToken = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return SetOriginalIntentAdmitted(identity, update, admission, cancellationToken);
    }

    internal BooruPostRecord SetOriginalIntentAdmitted(string sourceId, string postId, BooruOriginalIntent intent,
        ProfileAdmissionToken admission, CancellationToken cancellationToken = default) =>
        SetOriginalIntentAdmitted(BooruPostKey.FromLegacy(sourceId, postId), intent, admission, cancellationToken);

    internal BooruPostRecord SetOriginalIntentAdmitted(BooruPostKey identity, BooruOriginalIntentUpdate update,
        ProfileAdmissionToken admission, CancellationToken cancellationToken = default,
        Action<BooruPostRecord>? authorizeUpdate = null)
    {
        ValidateIdentity(identity);
        return RunCatalogWrite(admission, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                int index = IndexOf(cache, identity);
                if (index < 0) throw new InvalidOperationException("A provider post must be stored before its download intent.");
                BooruPostRecord current = cache.Snapshot.Posts[index];
                authorizeUpdate?.Invoke(current);
                BooruPostRecord next = WithOriginalIntent(current, update);
                if (next == current) return current;
                // First-time binding of an output root adds data and must respect the configured catalog size limit.
                bool stateChangeOnly = !(current.OriginalOutputRoot is null && next.OriginalOutputRoot is not null);
                return WritePostLocked(cache, index, next, admission, cancellationToken,
                    stateChangeOnly: stateChangeOnly);
            }
        });
    }

    internal BooruWatcherRecord UpsertWatcher(BooruWatcherRecord watcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        ValidateWatcher(watcher);
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return UpsertWatcherAdmitted(watcher, admission, cancellationToken);
    }

    internal BooruWatcherRecord UpsertWatcherAdmitted(BooruWatcherRecord watcher,
        ProfileAdmissionToken admission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        ValidateWatcher(watcher);
        return RunCatalogWrite(admission, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                BooruWatcherRecord canonical = FreezeWatcher(watcher, cache.Vocabulary);
                int index = cache.Watchers.TryGetValue(canonical.WatcherId, out int found) ? found : -1;
                if (index >= 0) EnsureWatcherSuccessor(cache.Snapshot.Watchers[index], canonical);
                return WriteWatcherLocked(cache, index, canonical, admission, cancellationToken);
            }
        });
    }

    /// <summary>Marks a watcher removed; its post findings and local assets remain untouched.</summary>
    internal bool MarkWatcherRemoved(string watcherId, CancellationToken cancellationToken = default)
    {
        ValidateRequiredText(watcherId, nameof(watcherId), 128);
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return MarkWatcherRemovedAdmitted(watcherId, admission, cancellationToken);
    }

    internal bool MarkWatcherRemovedAdmitted(string watcherId, ProfileAdmissionToken admission,
        CancellationToken cancellationToken = default)
    {
        ValidateRequiredText(watcherId, nameof(watcherId), 128);
        return RunCatalogWrite(admission, () =>
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cache cache = LoadLocked();
                if (!cache.Watchers.TryGetValue(watcherId, out int index)) return false;
                BooruWatcherRecord removed = FreezeWatcher(cache.Snapshot.Watchers[index] with
                {
                    State = "Removed",
                    CooldownUntilUtc = null,
                    PauseUntilUtc = null,
                    ErrorCode = null,
                    // Mirrors DanbooruWatcher.Remove: observation stops and traversal progress is dropped;
                    // known ids, high-water mark and the watcher's configured limits remain.
                    NextPage = 0,
                    CursorBeforePostId = null,
                    CheckStartHighWaterMark = null,
                    CheckStartHighWaterMarkCaptured = false,
                    PagesCheckedInRun = 0,
                    BudgetLimited = false
                }, cache.Vocabulary);
                WriteWatcherLocked(cache, index, removed, admission, cancellationToken);
                return true;
            }
        });
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            // Ambiguous schema, intent or claim values must not be silently accepted and rewritten.
            AllowDuplicateProperties = false,
            MaxDepth = 64,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            // Constructor parameters without a default (identities, timestamps, collections, media URLs) must be
            // present; a missing key is an incomplete record and fails closed instead of binding a default. Keys
            // added later (the watcher restart fields, the original intent) have defaults and stay optional.
            // Repeated keys are also refused in raw JSON, including members the serializer does not visit.
            RespectRequiredConstructorParameters = true,
            // P-066: compact documents. Indented catalogs from older versions read unchanged and are rewritten
            // compactly by their first real commit.
            WriteIndented = false
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }

    /// <summary>
    /// A validated, frozen snapshot plus its lookup indexes. The indexes belong to exactly one live cache entry; a
    /// successful write extends them for the next entry. Publication invalidates the old entry before changing the
    /// catalog or its pause journal; a failure while only writing the temporary file leaves the old entry usable.
    /// </summary>
    private sealed class Cache
    {
        internal Cache(BooruCatalogSnapshot snapshot, long documentBytes, RegularProfileFileIdentity? identity,
            BooruWatcherPauseFile.Generation? timedPauses = null, BooruCatalogVocabulary? vocabulary = null,
            BooruTagTable? tagTable = null)
        {
            Snapshot = snapshot;
            DocumentBytes = documentBytes;
            Identity = identity;
            TimedPauses = timedPauses;
            Vocabulary = vocabulary ?? new BooruCatalogVocabulary();
            TagTable = tagTable;
            Posts = new Dictionary<BooruPostKey, int>(snapshot.Posts.Count);
            for (int index = 0; index < snapshot.Posts.Count; index++)
                Posts[snapshot.Posts[index].Identity] = index;
            BooruCatalogSnapshot.RegisterPostIndex(snapshot.Posts, Posts);
            Watchers = new Dictionary<string, int>(snapshot.Watchers.Count, StringComparer.Ordinal);
            for (int index = 0; index < snapshot.Watchers.Count; index++)
                Watchers[snapshot.Watchers[index].WatcherId] = index;
        }

        private Cache(BooruCatalogSnapshot snapshot, long documentBytes, RegularProfileFileIdentity? identity,
            Dictionary<BooruPostKey, int> posts, Dictionary<string, int> watchers,
            BooruWatcherPauseFile.Generation? timedPauses, BooruCatalogVocabulary vocabulary, BooruTagTable? tagTable)
        {
            Snapshot = snapshot;
            DocumentBytes = documentBytes;
            Identity = identity;
            TimedPauses = timedPauses;
            Vocabulary = vocabulary;
            TagTable = tagTable;
            Posts = posts;
            Watchers = watchers;
        }

        private BooruCatalogSnapshot? _presentation;
        private long _presentationRevision;

        internal BooruCatalogSnapshot ForPresentation(BooruCatalogStore store)
        {
            long revision = store.LocalRatingRevision;
            if (_presentation is null || _presentationRevision != revision)
            {
                _presentationRevision = revision;
                _presentation = Snapshot with { SourceStore = store, ContentRevision = revision, ContentUnconfirmed = key =>
                    store.LocalRatingRevision != revision || store.NeedsContentConfirmation(key) };
            }
            return _presentation;
        }

        internal BooruCatalogSnapshot Snapshot { get; }
        internal long DocumentBytes { get; }
        /// <summary>Null: this entry is not reusable (missing file, or the file changed while it was read).</summary>
        internal RegularProfileFileIdentity? Identity { get; }
        /// <summary>Immutable once registered in <see cref="BooruCatalogSnapshot"/>; cloned on post append.</summary>
        internal Dictionary<BooruPostKey, int> Posts { get; }
        internal Dictionary<string, int> Watchers { get; }
        internal BooruWatcherPauseFile.Generation? TimedPauses { get; }
        internal BooruCatalogVocabulary Vocabulary { get; }
        internal BooruTagTable? TagTable { get; }

        /// <summary>The entry after a successful write; this entry is no longer used afterwards.</summary>
        internal Cache Next(BooruCatalogSnapshot snapshot, long documentBytes, RegularProfileFileIdentity? identity,
            BooruPostKey? addedPostKey, string? addedWatcherId, BooruWatcherPauseFile.Generation? timedPauses)
        {
            Dictionary<BooruPostKey, int> posts = Posts;
            if (addedPostKey is { } key)
            {
                // Never mutate a PostIndex dictionary already shared with an earlier live BooruCatalogSnapshot.
                posts = new Dictionary<BooruPostKey, int>(Posts);
                posts.Add(key, snapshot.Posts.Count - 1);
            }
            BooruCatalogSnapshot.RegisterPostIndex(snapshot.Posts, posts);
            if (addedWatcherId is not null) Watchers.Add(addedWatcherId, snapshot.Watchers.Count - 1);
            return new Cache(snapshot, documentBytes, identity, posts, Watchers, timedPauses, Vocabulary, TagTable);
        }
    }

    /// <summary>
    /// Lightweight validated projection of the catalog (watchers, counts, pending/linked flags) retained across
    /// startup validation and hidden-window release so metadata checks avoid pinning the full post/tag graph.
    /// </summary>
    private sealed record CatalogSummary(
        RegularProfileFileIdentity? Identity,
        long DocumentBytes,
        int PostCount,
        IReadOnlyList<BooruWatcherRecord> Watchers,
        BooruPostKey[] PendingOriginalKeys,
        bool HasLinkedPosts);

    private static CatalogSummary BuildSummary(IReadOnlyList<BooruPostRecord> posts, IReadOnlyList<BooruWatcherRecord> watchers,
        long documentBytes, RegularProfileFileIdentity? identity)
    {
        List<BooruPostKey>? pending = null;
        bool hasLinked = false;
        for (int i = 0; i < posts.Count; i++)
        {
            BooruPostRecord post = posts[i];
            if (post.HasPendingOriginal) (pending ??= new List<BooruPostKey>()).Add(post.Identity);
            if (!hasLinked && post.LocalAssetId is { Length: > 0 }) hasLinked = true;
        }
        BooruPostKey[] pendingKeys = pending is null ? Array.Empty<BooruPostKey>() : pending.ToArray();
        return new CatalogSummary(identity, documentBytes, posts.Count, watchers, pendingKeys, hasLinked);
    }

    /// <summary>Caller holds the lease monitor and <see cref="_sync"/>.</summary>
    private CatalogSummary LoadSummaryLocked(bool sweepTemporaries = true)
    {
        if (sweepTemporaries && !_sweptTemporaries)
        {
            _sweptTemporaries = true;
            SweepOrphanedTemporaries();
        }
        RegularProfileFileIdentity? before = RegularProfileFile.TryGetIdentity(_path);
        if (before is { } current)
        {
            if (_cache is { Identity: { } cached } hit && cached == current)
            {
                Interlocked.Increment(ref _cachedReads);
                return _summary is { Identity: { } summaryId } existingSummary && summaryId == current
                    ? existingSummary
                    : (_summary = BuildSummary(hit.Snapshot.Posts, hit.Snapshot.Watchers, hit.DocumentBytes, cached));
            }
            if (_summary is { Identity: { } summaryIdentity } summaryHit && summaryIdentity == current)
            {
                Interlocked.Increment(ref _cachedReads);
                return summaryHit;
            }
        }

        _cache = null;
        _summary = null;
        byte[] bytes;
        RegularProfileFileIdentity? opened;
        try { bytes = ReadBounded(_path, out opened); }
        catch (FileNotFoundException)
        {
            return new CatalogSummary(null, 0, 0, ReadOnlyCollection<BooruWatcherRecord>.Empty,
                Array.Empty<BooruPostKey>(), HasLinkedPosts: false);
        }
        Interlocked.Increment(ref _fullReads);
        RegularProfileFileIdentity? after = RegularProfileFile.TryGetIdentity(_path);
        RegularProfileFileIdentity? identity = before is { } stable && after == stable
            && (opened == stable || stable is { Inode: 0, InodeHigh: 0 }) ? stable : null;
        BooruCatalogSnapshot validated = ParseForLease(bytes, opened == identity ? opened : null);
        IReadOnlyList<BooruWatcherRecord> watchers = FreezeWatchers(validated.Watchers, new BooruCatalogVocabulary());
        BooruWatcherPauseFile.Generation? timedPauses = BooruWatcherPauseFile.Read(_path, bytes, identity);
        if (timedPauses is not null)
            watchers = RestorePauseDeadlines(watchers, timedPauses.Deadlines);
        CatalogSummary summary = BuildSummary(validated.Posts, watchers, bytes.Length, identity);
        if (identity is not null) _summary = summary;
        return summary;
    }

    /// <summary>Caller holds the lease monitor and <see cref="_sync"/>.</summary>
    private Cache LoadLocked(bool sweepTemporaries = true, bool requireStrongIdentity = false)
    {
        if (sweepTemporaries && !_sweptTemporaries)
        {
            _sweptTemporaries = true;
            SweepOrphanedTemporaries();
        }
        RegularProfileFileIdentity? before = _identifyCatalog(_path);
        if (before is { } current && (!requireStrongIdentity || RegularProfileFile.IsStableWindowsHandleIdentity(current))
            && _cache is { Identity: { } cached } hit && cached == current)
        {
            Interlocked.Increment(ref _cachedReads);
            return hit;
        }

        _cache = null;
        _summary = null;
        byte[] bytes;
        RegularProfileFileIdentity? opened;
        try { bytes = ReadBounded(_path, out opened); }
        catch (FileNotFoundException) { return new Cache(BooruCatalogSnapshot.Empty, 0, null); }
        Interlocked.Increment(ref _fullReads);
        RegularProfileFileIdentity? after = _identifyCatalog(_path);
        RegularProfileFileIdentity? identity = before is { } stable && after == stable
            && (opened == stable || stable is { Inode: 0, InodeHigh: 0 }) ? stable : null;
        if (requireStrongIdentity && identity is { } candidate && !RegularProfileFile.IsStableWindowsHandleIdentity(candidate))
            identity = null;
        BooruCatalogSnapshot snapshot = FreezeSnapshot(ParseForLease(bytes, opened == identity ? opened : null),
            out BooruCatalogVocabulary vocabulary, out BooruTagTable? tagTable);
        BooruWatcherPauseFile.Generation? timedPauses = BooruWatcherPauseFile.Read(_path, bytes, identity);
        if (timedPauses is not null)
            snapshot = snapshot with { Watchers = RestorePauseDeadlines(snapshot.Watchers, timedPauses.Deadlines) };
        // Only an entry whose file did not change while it was read may be reused.
        Cache loaded = new(snapshot, bytes.Length, identity, timedPauses, vocabulary, tagTable);
        if (loaded.Identity is not null)
        {
            _cache = loaded;
            _summary = BuildSummary(snapshot.Posts, snapshot.Watchers, bytes.Length, identity);
        }
        return loaded;
    }

    private static IReadOnlyList<BooruWatcherRecord> RestorePauseDeadlines(IReadOnlyList<BooruWatcherRecord> watchers,
        Dictionary<string, DateTimeOffset> deadlines)
    {
        if (watchers.Count == 0) return ReadOnlyCollection<BooruWatcherRecord>.Empty;
        return Array.AsReadOnly(watchers.Select(watcher =>
            watcher.ResumeState == nameof(DanbooruWatcherState.Paused)
            && watcher.State is not ("Active" or "Removed")
            && deadlines.TryGetValue(watcher.WatcherId, out DateTimeOffset until)
                ? watcher with { PauseUntilUtc = until.ToUniversalTime() } : watcher).ToArray());
    }

    private static int IndexOf(Cache cache, BooruPostKey identity) =>
        cache.Posts.TryGetValue(identity, out int index) ? index : -1;

    /// <summary>The stored record with <paramref name="claim"/> merged in, or a new record (index -1).</summary>
    private static BooruPostRecord Merged(Cache cache, int index, BooruPostClaim claim, DateTimeOffset observed) =>
        MergeObservation(index < 0 ? null : cache.Snapshot.Posts[index], claim, observed);

    private static BooruPostRecord MergeObservation(BooruPostRecord? current, BooruPostClaim claim, DateTimeOffset observed)
    {
        if (current is null) return new(claim.SourceId, claim.PostId, claim, observed, observed, InstanceId: claim.InstanceId);
        return current with
        {
            // Provider search and single-post responses may expose different
            // presence subsets. Do not let a less complete later observation
            // erase fields already retained from a richer claim.
            Post = MergeClaims(current.Post, claim),
            FirstSeenAtUtc = Earliest(current.FirstSeenAtUtc, observed),
            LastSeenAtUtc = Latest(current.LastSeenAtUtc, observed)
        };
    }

    private static BooruPostRecord WithFinding(BooruPostRecord current, BooruFindingKind kind, string? watcherId,
        string? query, DateTimeOffset observed, BooruCatalogVocabulary? vocabulary = null)
    {
        BooruPostRecord widened = current with
        {
            FirstSeenAtUtc = Earliest(current.FirstSeenAtUtc, observed),
            LastSeenAtUtc = Latest(current.LastSeenAtUtc, observed)
        };
        for (int i = 0; i < current.Findings.Count; i++)
            if (current.Findings[i].MatchesFinding(current.Identity, kind, watcherId, query))
                return widened;
        if (current.Findings.Count >= MaximumFindings)
            throw new InvalidDataException("The Booru post has too many findings.");
        string sourceId = vocabulary?.Intern(current.SourceId) ?? current.SourceId;
        string? internedWatcherId = vocabulary?.InternOptional(watcherId) ?? watcherId;
        string? internedQuery = vocabulary?.InternExistingOnly(query) ?? query;
        BooruFinding added = BooruFinding.Compact(sourceId, current.PostId, kind, internedWatcherId, internedQuery, observed);
        BooruFinding[] nextFindings = new BooruFinding[current.Findings.Count + 1];
        for (int i = 0; i < current.Findings.Count; i++) nextFindings[i] = current.Findings[i];
        nextFindings[^1] = added;
        return widened with { Findings = Array.AsReadOnly(nextFindings) };
    }

    private static BooruPostRecord WithOriginalIntent(BooruPostRecord record, BooruOriginalIntentUpdate update)
    {
        BooruOriginalIntent intent = update.Intent;
        if (!Enum.IsDefined(intent)) throw new ArgumentOutOfRangeException(nameof(intent));
        // Linked is only ever reached through LinkLocalAssetAdmitted, which records the committed asset in the
        // same write. Claiming it here without an asset is a caller error, not corrupt storage.
        if (intent == BooruOriginalIntent.Linked && record.LocalAssetId == null)
            throw new ArgumentException("A linked original needs a committed local asset; use LinkLocalAsset.", nameof(intent));
        string? root = intent is BooruOriginalIntent.Requested or BooruOriginalIntent.Linked
            ? record.OriginalOutputRoot ?? NormalizeOutputRoot(update.OutputRoot)
            : null;
        return record with
        {
            OriginalIntent = intent,
            OriginalOutputRoot = root,
            OriginalOutputVolume = intent == BooruOriginalIntent.Requested && root != null
                ? record.OriginalOutputVolume ?? update.OutputVolume : null,
            OriginalAwaitingAdmission = intent == BooruOriginalIntent.Requested && root == null
                && (record.OriginalAwaitingAdmission || update.AwaitingAdmission)
        };
    }

    private static string? NormalizeOutputRoot(string? outputRoot)
    {
        if (outputRoot is null) return null;
        ValidateOptionalText(outputRoot, nameof(outputRoot), 4096);
        if (!Path.IsPathFullyQualified(outputRoot))
            throw new ArgumentException("The original download root must be an absolute path.", nameof(outputRoot));
        return ProfileLease.NormalizeDirectory(outputRoot);
    }

    /// <summary>Replaces (or appends, index -1) one post and writes the document. Caller holds the write lock.</summary>
    private BooruPostRecord WritePostLocked(Cache cache, int index, BooruPostRecord next, ProfileAdmissionToken admission,
        CancellationToken cancellationToken, bool stateChangeOnly = false)
    {
        BooruPostRecord? existing = index >= 0 ? cache.Snapshot.Posts[index] : null;
        BooruPostRecord frozen = FreezePostRecord(next, cache.Vocabulary, cache.TagTable, existing: existing);
        // The cached snapshot is validated; the changed record is validated by the same per-record rules, and the
        // index keeps the identity unique (a new identity is appended, a known one replaced in place).
        ValidatePostRecord(frozen);
        BooruPostRecord[] posts = CopyWith(cache.Snapshot.Posts, index, frozen);
        int schema = frozen.Identity.IsLegacyDanbooru ? cache.Snapshot.SchemaVersion : BooruCatalogSnapshot.ScopedIdentitySchemaVersion;
        WriteLocked(cache, cache.Snapshot with { SchemaVersion = schema, Posts = Array.AsReadOnly(posts) },
            index < 0 ? frozen.Identity : null, null, admission, cancellationToken, stateChangeOnly);
        PublishPostChanges(existing, frozen);
        return frozen;
    }

    private void PublishPostChanges(BooruPostRecord? previous, BooruPostRecord next)
    {
        bool findings = next.Findings.Any(static finding => finding.Kind == BooruFindingKind.Watcher)
            && (previous is null || AffectsWatcherFindings(previous, next));
        bool content = previous is not null && ContentFieldsChanged(previous.Post, next.Post);
        if (!findings && !content) return;
        Publish(() =>
        {
            if (findings) _changes.PublishWatcherFindings(next.Identity, content);
            if (content) _changes.PublishLocalRating();
        });
    }

    // A different catalog writer (or an unavailable file identity) can force a reparse of unchanged records.
    private static bool SamePost(BooruPostRecord? before, BooruPostRecord? current) =>
        ReferenceEquals(before, current) || (before is not null && current is not null
            && (before with { Post = current.Post, Findings = current.Findings }) == current
            && (before.Post with { Tags = current.Post.Tags, Media = current.Post.Media }) == current.Post
            && before.Post.Tags.SequenceEqual(current.Post.Tags)
            && before.Post.Media.SequenceEqual(current.Post.Media)
            && before.Findings.SequenceEqual(current.Findings));

    internal sealed class PagePublicationCancelledException : OperationCanceledException { }

    /// <summary>
    /// Applies one private page in one compact write. Unrelated writes are preserved; a changed input post
    /// invalidates the whole page because the staged queue decision must not overwrite a newer decision.
    /// The optional publication predicate must not acquire the scheduler monitor.
    /// </summary>
    internal bool CommitPageBatch(BooruCatalogPageBatch batch, ProfileAdmissionToken? admission,
        CancellationToken cancellationToken = default, string? checkingWatcherId = null, Func<bool>? canPublish = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (!ReferenceEquals(batch.Store, this))
            throw new ArgumentException("The page batch belongs to a different catalog store.", nameof(batch));
        using ProfileAdmissionToken? entered = admission is null ? _lease.Admission.EnterStoreWriter(cancellationToken) : null;
        ProfileAdmissionToken writer = admission ?? entered!;
        (BooruPostRecord? Before, BooruPostRecord After)[]? published = null;
        bool committed = RunCatalogWrite(writer, () =>
        {
            lock (_sync)
            {
                if (batch.IsClosed) throw new InvalidOperationException("The Booru page batch is closed.");
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Cache cache = LoadLocked();
                    if (checkingWatcherId is not null && (!cache.Watchers.TryGetValue(checkingWatcherId, out int watcher)
                        || cache.Snapshot.Watchers[watcher].State != nameof(DanbooruWatcherState.Checking)))
                        throw new PagePublicationCancelledException();
                    void CheckPublication()
                    {
                        if (canPublish?.Invoke() == false || batch.OwnerChecks.Any(static check => !check()))
                            throw new PagePublicationCancelledException();
                    }
                    CheckPublication();
                    if (batch.Posts.Count == 0) return false;
                    int count = cache.Snapshot.Posts.Count;
                    int added = batch.Posts.Values.Count(delta => delta.Before is null);
                    BooruPostRecord[] posts = new BooruPostRecord[count + added];
                    for (int i = 0; i < count; i++) posts[i] = cache.Snapshot.Posts[i];
                    int schema = cache.Snapshot.SchemaVersion;
                    foreach (var (key, (before, after)) in batch.Posts)
                    {
                        int index = IndexOf(cache, key);
                        if (!SamePost(before, index < 0 ? null : posts[index]))
                        {
                            batch.MarkInputPostConflicted();
                            throw new IOException("A Booru post changed before its watcher page could be committed.");
                        }
                        posts[index < 0 ? count++ : index] = after;
                        if (!key.IsLegacyDanbooru) schema = BooruCatalogSnapshot.ScopedIdentitySchemaVersion;
                    }
                    published = batch.Posts.Values.ToArray();
                    WriteLocked(cache, cache.Snapshot with { SchemaVersion = schema, Posts = Array.AsReadOnly(posts) },
                        null, null, writer, cancellationToken, rebuildIndexes: added > 0, checkPublication: CheckPublication);
                    batch.ConfirmPublication();
                    return true;
                }
                finally { batch.Close(); }
            }
        });
        // Observers can reenter the scheduler; neither its monitor nor the lease may be held here.
        if (published is not null)
            foreach (var (before, after) in published) PublishPostChanges(before, after);
        return committed;
    }

    private static bool ContentFieldsChanged(BooruPostClaim previous, BooruPostClaim next) =>
        previous.Rating != next.Rating || previous.RawRating != next.RawRating
        || previous.Fields.HasFlag(BooruPostClaimPresence.Rating) != next.Fields.HasFlag(BooruPostClaimPresence.Rating)
        || previous.Score != next.Score
        || previous.Fields.HasFlag(BooruPostClaimPresence.Score) != next.Fields.HasFlag(BooruPostClaimPresence.Score)
        || previous.Fields.HasFlag(BooruPostClaimPresence.Tags) != next.Fields.HasFlag(BooruPostClaimPresence.Tags)
        || previous.TagsIncomplete != next.TagsIncomplete || !previous.Tags.SequenceEqual(next.Tags);

    private static bool AffectsWatcherFindings(BooruPostRecord previous, BooruPostRecord next) =>
        ContentFieldsChanged(previous.Post, next.Post)
        || previous.LocalAssetId != next.LocalAssetId || previous.LocalPath != next.LocalPath
        || previous.OriginalIntent != next.OriginalIntent || !previous.Findings.SequenceEqual(next.Findings);

    /// <summary>Replaces (or appends, index -1) one watcher and writes the document. Caller holds the write lock.</summary>
    private BooruWatcherRecord WriteWatcherLocked(Cache cache, int index, BooruWatcherRecord canonical,
        ProfileAdmissionToken admission, CancellationToken cancellationToken)
    {
        ValidateStoredWatcher(canonical);
        BooruWatcherRecord[] watchers = CopyWith(cache.Snapshot.Watchers, index, canonical);
        int schema = canonical.SourceId == DanbooruPostReference.ProviderId
            ? cache.Snapshot.SchemaVersion : BooruCatalogSnapshot.ScopedIdentitySchemaVersion;
        WriteLocked(cache, cache.Snapshot with { SchemaVersion = schema, Watchers = Array.AsReadOnly(watchers) },
            null, index < 0 ? canonical.WatcherId : null, admission, cancellationToken,
            // Removing a watcher only swaps its state and drops traversal progress.
            stateChangeOnly: index >= 0 && canonical.State == "Removed");
        return canonical;
    }

    internal const string FullMessage = "The Booru catalog has reached its configured size limit.";

    /// <summary>
    /// A write that would grow the catalog past its configured size limit; nothing was written. The type stays
    /// <see cref="InvalidDataException"/> (existing callers report it as a persistence failure); the sizes are in Data.
    /// </summary>
    private static InvalidDataException CatalogFull(long documentBytes, long limitBytes)
    {
        InvalidDataException full = new(FullMessage);
        full.Data["documentBytes"] = documentBytes;
        full.Data["limitBytes"] = limitBytes;
        return full;
    }

    private static T[] CopyWith<T>(IReadOnlyList<T> current, int index, T value)
    {
        T[] result = new T[index < 0 ? current.Count + 1 : current.Count];
        for (int item = 0; item < current.Count; item++) result[item] = current[item];
        result[index < 0 ? current.Count : index] = value;
        return result;
    }

    /// <summary>
    /// A write that only changes the state of an existing record (cancel a download, remove a watcher) may exceed the
    /// previous document size by the few bytes a longer state name takes, even above the limit; it cannot add content.
    /// </summary>
    internal const int StateChangeSlackBytes = 4096;

    // Neither a lowered-limit exception nor state-change slack may produce a file that ReadBounded cannot reopen.
    internal static long WriteCeiling(long previousDocumentBytes, long configuredLimitBytes, bool stateChangeOnly) =>
        Math.Min(MaximumDocumentBytes,
            Math.Max(configuredLimitBytes, previousDocumentBytes) + (stateChangeOnly ? StateChangeSlackBytes : 0));

    private void WriteLocked(Cache previous, BooruCatalogSnapshot snapshot, BooruPostKey? addedPostKey, string? addedWatcherId,
        ProfileAdmissionToken admission, CancellationToken cancellationToken, bool stateChangeOnly = false,
        bool rebuildIndexes = false, Action? checkPublication = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PublishLocked(previous, snapshot, null, addedPostKey, addedWatcherId, admission, cancellationToken,
            stateChangeOnly, rebuildIndexes, checkPublication);
    }

    private void PublishLocked(Cache previous, BooruCatalogSnapshot snapshot, byte[]? prepared, BooruPostKey? addedPostKey,
        string? addedWatcherId, ProfileAdmissionToken admission, CancellationToken cancellationToken,
        bool stateChangeOnly = false, bool rebuildIndexes = false, Action? checkPublication = null)
    {
        long limit = DocumentLimitBytes;
        // A relocation callback already preflighted its exact bytes while holding the profile lock.
        long allowed = prepared?.LongLength ?? WriteCeiling(previous.DocumentBytes, limit, stateChangeOnly);
        var deadlines = snapshot.Watchers.Where(watcher => watcher.PauseUntilUtc.HasValue)
            .ToDictionary(watcher => watcher.WatcherId, watcher => watcher.PauseUntilUtc!.Value, StringComparer.Ordinal);
        string directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            long length;
            string? digest;
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (IncrementalHash? hash = deadlines.Count == 0 ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (BooruCatalogOutput output = new(stream, allowed, hash, cancellationToken))
            {
                if (prepared != null) output.Write(prepared);
                else JsonSerializer.Serialize(output, snapshot, _json);
                length = output.Length;
                if (length > allowed) throw CatalogFull(length, limit);
                digest = hash == null ? null : Convert.ToHexString(hash.GetHashAndReset());
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // From here publication can change the catalog or its pause journal. Private page deltas never live in this cache.
            _cache = null;
            _summary = null;
            BooruWatcherPauseFile.Generation? timedPauses = digest == null ? null
                : BooruWatcherPauseFile.Prepare(_path, temporary, previous.TimedPauses, digest, deadlines, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            BeforeAdmittedMutationForTests?.Invoke(admission);
            checkPublication?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (previous.DocumentBytes != 0 && previous.Snapshot.SchemaVersion < snapshot.SchemaVersion)
            {
                string backup = _path + ".pre-scoped-" + Guid.NewGuid().ToString("N");
                if (!OperatingSystem.IsWindows() || !WindowsProfileCopyAccess.TryReplaceWithEquivalentAcl(temporary, _path, backup))
                    File.Replace(temporary, _path, backup);
            }
            else File.Move(temporary, _path, overwrite: true);
            Interlocked.Increment(ref _writes);
            if (timedPauses is null && previous.TimedPauses is not null) BooruWatcherPauseFile.Remove(_path);
            AfterAdmittedMutationForTests?.Invoke(admission);
            var identity = RegularProfileFile.TryGetIdentity(_path);
            _cache = rebuildIndexes
                ? new Cache(snapshot, length, identity, timedPauses, previous.Vocabulary, previous.TagTable)
                : previous.Next(snapshot, length, identity, addedPostKey, addedWatcherId, timedPauses);
            _summary = identity is not null
                ? BuildSummary(snapshot.Posts, snapshot.Watchers, length, identity)
                : null;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Deletes temporary catalog files that a crash between creating the temporary and moving it over the catalog left
    /// behind (up to one document each). Runs once per store on its first load, under the lease monitor, so no write of
    /// this profile is in flight. Only the exact <c>.booru-catalog.json.&lt;32 hex&gt;.tmp</c> regular files are removed.
    /// </summary>
    private void SweepOrphanedTemporaries()
    {
        string directory = Path.GetDirectoryName(_path)!;
        string prefix = $".{FileName}.";
        try
        {
            foreach (string candidate in Directory.EnumerateFiles(directory, prefix + "*.tmp"))
            {
                string name = Path.GetFileName(candidate);
                if (!IsTemporaryName(name, prefix)) continue;
                try
                {
                    if ((File.GetAttributes(candidate) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                        File.Delete(candidate);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsTemporaryName(string name, string prefix)
    {
        const string suffix = ".tmp";
        if (name.Length != prefix.Length + 32 + suffix.Length
            || !name.StartsWith(prefix, StringComparison.Ordinal)
            || !name.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        foreach (char value in name.AsSpan(prefix.Length, 32))
            if (!char.IsAsciiHexDigitLower(value) && !char.IsAsciiDigit(value)) return false;
        return true;
    }

    private static readonly JsonSerializerOptions SnapshotJson = CreateJsonOptions();

    /// <summary>
    /// The catalog of a profile copy whose owner already holds or never needs the lease (snapshot capture and restore).
    /// A missing file is the empty catalog; damage throws <see cref="InvalidDataException"/>.
    /// </summary>
    internal static BooruCatalogSnapshot ReadForSnapshot(string profile)
    {
        byte[] bytes;
        try { bytes = ReadBounded(Path.Combine(profile, FileName), out _); }
        catch (FileNotFoundException) { return BooruCatalogSnapshot.Empty; }
        return FreezeSnapshot(ParseValidated(bytes, SnapshotJson, BooruCatalogJsonInspection.Read(bytes)), out _, out _);
    }

    private BooruCatalogSnapshot ParseForLease(byte[] bytes, RegularProfileFileIdentity? inspectedIdentity)
    {
        ValidatedProfileDocuments documents = ValidatedProfileDocuments.ForLease(_lease);
        if (!documents.TryGetSnapshot(_path, inspectedIdentity, out BooruCatalogJsonInspection inspection))
        {
            inspection = BooruCatalogJsonInspection.Read(bytes);
            documents.RememberSnapshot(_path, inspectedIdentity, inspection);
        }
        return ParseValidated(bytes, _json, inspection);
    }

    private static BooruCatalogSnapshot ParseValidated(byte[] bytes, JsonSerializerOptions json, BooruCatalogJsonInspection inspection)
    {
        if (bytes.Length > MaximumDocumentBytes)
            throw new InvalidDataException("The Booru catalog exceeds its bounded size.");
        try
        {
            if (inspection.Malformed || inspection.UndecodableProperty)
                throw new InvalidDataException("The Booru catalog is malformed.");
            if (inspection.RepeatedProperty)
                throw new InvalidDataException("The Booru catalog repeats a property.");
            if (inspection.InvalidMarker)
                throw new InvalidDataException("The Booru catalog has an invalid format marker.");
            // The DTOs retain caller-friendly null-to-empty normalization for programmatic construction. That
            // initializer runs before the serializer's object is validated, however, so an explicit JSON null in
            // one of the schema collections would otherwise look exactly like a valid empty array. Inspect the raw
            // document first; missing keys keep their existing required/additive-key semantics below.
            if (inspection.NullCollection)
                throw new InvalidDataException("The Booru catalog contains an explicit null collection.");
            BooruCatalogSnapshot value = JsonSerializer.Deserialize<BooruCatalogSnapshot>(bytes, json)
                ?? throw new InvalidDataException("The Booru catalog is empty.");
            ValidateSnapshot(value);
            return value;
        }
        catch (InvalidDataException) { throw; }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or ArgumentException
            or OverflowException or FormatException)
        {
            throw new InvalidDataException("The Booru catalog is malformed.", exception);
        }
    }

    private sealed class ValidationScratch
    {
        internal HashSet<string> TagNames { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Findings { get; } = new(StringComparer.Ordinal);
    }

    private static void ValidateSnapshot(BooruCatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion is not (BooruCatalogSnapshot.CurrentSchemaVersion or BooruCatalogSnapshot.ScopedIdentitySchemaVersion))
            throw new InvalidDataException("The Booru catalog schema is not supported.");
        if (snapshot.Posts is null || snapshot.Watchers is null)
            throw new InvalidDataException("The Booru catalog collections are missing.");

        ValidationScratch scratch = new();
        HashSet<BooruPostKey> postKeys = new(snapshot.Posts.Count);
        foreach (BooruPostRecord? post in snapshot.Posts)
        {
            if (post is null) throw new InvalidDataException("The Booru catalog contains a null post.");
            ValidatePostRecord(post, scratch);
            if (!postKeys.Add(post.Identity) || snapshot.SchemaVersion == BooruCatalogSnapshot.CurrentSchemaVersion && !post.Identity.IsLegacyDanbooru)
                throw new InvalidDataException("The Booru catalog contains an invalid or duplicate post identity.");
        }

        HashSet<string> watcherKeys = new(snapshot.Watchers.Count, StringComparer.Ordinal);
        foreach (BooruWatcherRecord? watcher in snapshot.Watchers)
        {
            if (watcher is null) throw new InvalidDataException("The Booru catalog contains a null watcher.");
            ValidateStoredWatcher(watcher);
            if (snapshot.SchemaVersion == BooruCatalogSnapshot.CurrentSchemaVersion && watcher.SourceId != DanbooruPostReference.ProviderId)
                throw new InvalidDataException("The Booru catalog contains a scoped watcher in schema 1.");
            if (!watcherKeys.Add(watcher.WatcherId))
                throw new InvalidDataException("The Booru catalog contains duplicate watchers.");
        }
    }

    /// <summary>The per-record watcher rules of <see cref="ValidateSnapshot"/> (identity uniqueness is checked by the caller).</summary>
    private static void ValidateStoredWatcher(BooruWatcherRecord watcher)
    {
        ValidateWatcher(watcher);
        string[] canonical = CanonicalIds(watcher.KnownPostIds);
        if (!watcher.KnownPostIds.SequenceEqual(canonical, StringComparer.Ordinal))
            throw new InvalidDataException("The Booru catalog contains non-canonical watcher post ids.");
    }

    private static void ValidatePostRecord(BooruPostRecord post, ValidationScratch? scratch = null)
    {
        if (post.Post is null) throw new InvalidDataException("The Booru catalog contains a post without a claim.");
        ValidateIdentity(post.Identity);
        ValidatePostClaim(post.Post, scratch);
        if (post.Identity != post.Post.Identity)
            throw new InvalidDataException("The Booru catalog contains a mismatched post identity.");
        if (post.FirstSeenAtUtc > post.LastSeenAtUtc)
            throw new InvalidDataException("The Booru catalog contains an invalid observation range.");
        ValidateOptionalText(post.LocalAssetId, nameof(post.LocalAssetId), 512);
        ValidateOptionalText(post.LocalPath, nameof(post.LocalPath), 4096);
        ValidateOptionalText(post.OriginalOutputRoot, nameof(post.OriginalOutputRoot), 4096);
        ValidateOptionalText(post.OriginalOutputVolume, nameof(post.OriginalOutputVolume), 128);
        if (post.OriginalOutputVolume != null &&
            (post.OriginalIntent != BooruOriginalIntent.Requested || post.OriginalOutputRoot == null))
            throw new InvalidDataException("A Booru original volume requires a pending request with a bound root.");
        if (post.OriginalAwaitingAdmission &&
            (post.OriginalIntent != BooruOriginalIntent.Requested || post.OriginalOutputRoot != null))
            throw new InvalidDataException("Only a pending, unbound Booru original can await first admission.");
        if (post.OriginalOutputRoot is { } root)
        {
            if (!Path.IsPathFullyQualified(root) || root != ProfileLease.NormalizeDirectory(root))
                throw new InvalidDataException("The Booru catalog contains a non-canonical original download root.");
            if (post.OriginalIntent is not (BooruOriginalIntent.Requested or BooruOriginalIntent.Linked))
                throw new InvalidDataException("The Booru catalog retains an original download root without a requested or linked original.");
        }
        if (post.LocalAssetId is null && post.LocalPath is not null)
            throw new InvalidDataException("The Booru catalog contains a local path without an asset identity.");
        if (!Enum.IsDefined(post.OriginalIntent))
            throw new InvalidDataException("The Booru catalog contains an invalid original download intent.");
        if (post.OriginalIntent == BooruOriginalIntent.Linked && post.LocalAssetId is null)
            throw new InvalidDataException("The Booru catalog claims a linked original without an asset identity.");
        if (post.OriginalIntent is not (BooruOriginalIntent.Linked or BooruOriginalIntent.None)
            && post.LocalAssetId is not null)
            throw new InvalidDataException("The Booru catalog keeps a completed link with an unfinished intent.");
        if (post.Findings is null || post.Findings.Count > MaximumFindings)
            throw new InvalidDataException("The Booru catalog contains invalid post findings.");
        if (post.Findings.Count == 1)
        {
            BooruFinding? finding = post.Findings[0];
            if (finding is null) throw new InvalidDataException("The Booru catalog contains a null finding.");
            ValidateFindingArguments(post.Identity, finding.Kind, finding.WatcherId, finding.Query);
            if (finding.IsCompacted())
            {
                if (!finding.MatchesCompactedIdentity(post.Identity))
                    throw new InvalidDataException("The Booru catalog contains duplicate or invalid findings.");
            }
            else
            {
                string expected = FindingIdentity(post.Identity, finding.Kind, finding.WatcherId, finding.Query);
                if (finding.FindingId != expected)
                    throw new InvalidDataException("The Booru catalog contains duplicate or invalid findings.");
            }
        }
        else if (post.Findings.Count > 1)
        {
            HashSet<string> findings = scratch?.Findings ?? new HashSet<string>(post.Findings.Count, StringComparer.Ordinal);
            findings.Clear();
            foreach (BooruFinding? finding in post.Findings)
            {
                if (finding is null) throw new InvalidDataException("The Booru catalog contains a null finding.");
                ValidateFindingArguments(post.Identity, finding.Kind, finding.WatcherId, finding.Query);
                string expected = FindingIdentity(post.Identity, finding.Kind, finding.WatcherId, finding.Query);
                if (!findings.Add(finding.FindingId) || finding.FindingId != expected)
                    throw new InvalidDataException("The Booru catalog contains duplicate or invalid findings.");
            }
        }
    }

    private static void ValidatePostClaim(BooruPostClaim post, ValidationScratch? scratch = null)
    {
        ArgumentNullException.ThrowIfNull(post);
        ValidateIdentity(post.Identity);
        if ((post.Fields & ~BooruPostClaimPresence.All) != 0)
            throw new ArgumentException("The Booru post claim contains unknown fields.", nameof(post));
        if (post.Identity.IsLegacyDanbooru)
        {
            ValidateOptionalText(post.PostUrl, nameof(post.PostUrl), MaximumClaimTextLength);
            if (post.PostUrl is not null && (!DanbooruPostReference.TryParse(post.PostUrl, out DanbooruPostReference? reference, out _)
                || reference is null || reference.PostId != post.PostId))
                throw new ArgumentException("The Booru post URL does not match its provider identity.", nameof(post));
        }
        else ValidateMediaUrl(post.PostUrl);
        ValidateProviderText(post.RawRating, nameof(post.RawRating), 128);
        ValidateProviderText(post.SourceClaim, nameof(post.SourceClaim), MaximumClaimTextLength);
        if (!Enum.IsDefined(post.Rating)) throw new ArgumentException("The Booru post rating is invalid.", nameof(post));
        if (post.Score is < 0 || post.FavoriteCount is < 0)
            throw new ArgumentException("The Booru post counters are invalid.", nameof(post));
        if (post.Tags is null || post.Tags.Count > MaximumTags || post.Media is null || post.Media.Count > MaximumMediaVariants)
            throw new ArgumentException("The Booru post claims exceed their bounds.", nameof(post));

        BooruPostClaimPresence fields = post.Fields;
        if (!Has(fields, BooruPostClaimPresence.CreatedAt) && post.CreatedAtUtc is not null
            || !Has(fields, BooruPostClaimPresence.Rating) && (post.Rating != BooruPostClaimRating.Unknown || post.RawRating is not null)
            || !Has(fields, BooruPostClaimPresence.Score) && post.Score is not null
            || !Has(fields, BooruPostClaimPresence.FavoriteCount) && post.FavoriteCount is not null
            || !Has(fields, BooruPostClaimPresence.Tags) && (post.Tags.Count != 0 || post.TagsIncomplete)
            || !Has(fields, BooruPostClaimPresence.Media) && post.Media.Count != 0
            || !Has(fields, BooruPostClaimPresence.SourceClaim) && post.SourceClaim is not null
            || !Has(fields, BooruPostClaimPresence.IsDeleted) && post.IsDeleted
            || !Has(fields, BooruPostClaimPresence.IsBanned) && post.IsBanned)
            throw new ArgumentException("The Booru post claim has values without corresponding presence fields.", nameof(post));

        if (post.Tags.Count == 1)
        {
            BooruPostClaimTag? tag = post.Tags[0];
            if (tag is null || !Enum.IsDefined(tag.Category))
                throw new ArgumentException("The Booru post contains an invalid tag.", nameof(post));
            ValidateRequiredTag(tag.Name, nameof(tag.Name));
        }
        else if (post.Tags.Count > 1)
        {
            HashSet<string> tagNames = scratch?.TagNames ?? new HashSet<string>(post.Tags.Count, StringComparer.Ordinal);
            tagNames.Clear();
            foreach (BooruPostClaimTag? tag in post.Tags)
            {
                if (tag is null || !Enum.IsDefined(tag.Category))
                    throw new ArgumentException("The Booru post contains an invalid tag.", nameof(post));
                ValidateRequiredTag(tag.Name, nameof(tag.Name));
                if (!tagNames.Add(tag.Name))
                    throw new ArgumentException("The Booru post contains duplicate tags.", nameof(post));
            }
        }

        int mediaRoleMask = 0;
        Span<byte> decodedMd5 = stackalloc byte[16];
        foreach (BooruPostClaimMedia? media in post.Media)
        {
            if (media is null || !Enum.IsDefined(media.Role))
                throw new ArgumentException("The Booru post contains invalid or duplicate media variants.", nameof(post));
            int roleBit = 1 << (int)media.Role;
            if ((mediaRoleMask & roleBit) != 0)
                throw new ArgumentException("The Booru post contains invalid or duplicate media variants.", nameof(post));
            mediaRoleMask |= roleBit;
            ValidateMediaUrl(media.Url);
            ValidateOptionalText(media.Extension, nameof(media.Extension), 32);
            if (media.Extension is not null)
            {
                if (!media.Extension.StartsWith(".", StringComparison.Ordinal) || media.Extension.Length == 1)
                    throw new ArgumentException("The Booru media extension is invalid.", nameof(post));
                for (int i = 1; i < media.Extension.Length; i++)
                    if (!char.IsAsciiLetterOrDigit(media.Extension[i]))
                        throw new ArgumentException("The Booru media extension is invalid.", nameof(post));
            }
            ValidateOptionalText(media.ExpectedMd5, nameof(media.ExpectedMd5), 128);
            if (media.ExpectedMd5 is not null
                && (!Convert.TryFromBase64String(media.ExpectedMd5, decodedMd5, out int written) || written != 16))
                throw new ArgumentException("The Booru media checksum is invalid.", nameof(post), new FormatException());
            if (media.ExpectedSize is < 0 || media.Width is < 0 || media.Height is < 0)
                throw new ArgumentException("The Booru media claim dimensions are invalid.", nameof(post));
        }
    }

    private static void ValidateWatcher(BooruWatcherRecord watcher)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        ValidateRequiredText(watcher.WatcherId, nameof(watcher.WatcherId), 128);
        if (ContainsControl(watcher.WatcherId) || !BooruPostKey.IsToken(watcher.SourceId))
            throw new ArgumentException("The Booru watcher record is invalid.", nameof(watcher));
        ValidateRequiredText(watcher.Query, nameof(watcher.Query), 1024);
        if (!BooruProfileQuery.TryNormalizeStored(watcher.SourceId, watcher.Query, out string query) || query != watcher.Query)
            throw new ArgumentException("The Booru watcher query is not canonical.", nameof(watcher));
        // Enum.TryParse also accepts numeric strings, whitespace and comma lists for non-flags enums.
        // Durable names must be exact: successor checks rely on the canonical Removed spelling.
        if (!Enum.TryParse(watcher.State, ignoreCase: false, out DanbooruWatcherState state)
            || !Enum.IsDefined(state) || watcher.State != state.ToString())
            throw new ArgumentException("The Booru watcher state is invalid.", nameof(watcher));
        ValidateOptionalText(watcher.ErrorCode, nameof(watcher.ErrorCode), 128);
        ValidateOptionalText(watcher.HighWaterMark, nameof(watcher.HighWaterMark), 18);
        if (watcher.HighWaterMark is not null && !IsValidPostId(watcher.HighWaterMark))
            throw new ArgumentException("The Booru watcher high-water mark is invalid.", nameof(watcher));
        if (watcher.NextPage is < 0 or > MaximumWatcherPage || watcher.KnownPostIds is null
            || watcher.KnownPostIds.Count > MaximumKnownPostIds)
            throw new ArgumentException("The Booru watcher record is invalid.", nameof(watcher));
        ValidateWatcherObservationState(watcher, CanonicalIds(watcher.KnownPostIds));
        ValidateWatcherRestartState(watcher, state);
        if (state == DanbooruWatcherState.Cooldown && watcher.CooldownUntilUtc is null
            || state != DanbooruWatcherState.Cooldown && watcher.CooldownUntilUtc is not null)
            throw new ArgumentException("The Booru watcher cooldown state is invalid.", nameof(watcher));
        if (state is DanbooruWatcherState.Error or DanbooruWatcherState.Cooldown
            && string.IsNullOrWhiteSpace(watcher.ErrorCode)
            || state is not (DanbooruWatcherState.Error or DanbooruWatcherState.Cooldown)
            && watcher.ErrorCode is not null)
            throw new ArgumentException("The Booru watcher error state is invalid.", nameof(watcher));
    }

    /// <summary>
    /// The high-water mark is the highest post id any applied page contained, and only an applied page establishes
    /// the baseline (<c>DanbooruWatcher.ApplyPage</c>). Known ids therefore never exceed the mark and never exist
    /// without it, and a mark implies an established baseline. A record breaking this has lost or corrupted its
    /// fence and must not be resumed.
    /// </summary>
    private static void ValidateWatcherObservationState(BooruWatcherRecord watcher, string[] canonicalKnownIds)
    {
        if (watcher.HighWaterMark is not null && !watcher.BaselineEstablished)
            throw new ArgumentException("The Booru watcher has a high-water mark without a baseline.", nameof(watcher));
        if (canonicalKnownIds.Length == 0) return;
        if (!watcher.BaselineEstablished || watcher.HighWaterMark is null
            || DanbooruPostReference.ComparePostIds(canonicalKnownIds[^1], watcher.HighWaterMark) > 0)
            throw new ArgumentException("The Booru watcher known ids exceed its high-water mark.", nameof(watcher));
    }

    /// <summary>
    /// Guard for replacing a stored watcher. Watcher ids are unique per creation, so identity is immutable;
    /// <c>Removed</c> is terminal in the domain; and the observation fence only moves forward. A regressing write
    /// (stale in-memory copy, mapper defect, reused id) is refused, so a durable high-water mark is never lowered or
    /// erased by a later write. Caller holds the write lock; nothing is written when this throws.
    /// </summary>
    private static void EnsureWatcherSuccessor(BooruWatcherRecord current, BooruWatcherRecord next)
    {
        if (current.SourceId != next.SourceId || current.Query != next.Query || current.CreatedAtUtc != next.CreatedAtUtc)
            throw new InvalidOperationException("The Booru watcher identity cannot change.");
        if (current.State == nameof(DanbooruWatcherState.Removed) && next.State != nameof(DanbooruWatcherState.Removed))
            throw new InvalidOperationException("A removed Booru watcher cannot be revived.");
        if (current.BaselineEstablished && !next.BaselineEstablished)
            throw new InvalidOperationException("The Booru watcher baseline cannot be dropped.");
        if (current.HighWaterMark is not null && (next.HighWaterMark is null
            || DanbooruPostReference.ComparePostIds(next.HighWaterMark, current.HighWaterMark) < 0))
            throw new InvalidOperationException("The Booru watcher high-water mark cannot move backwards.");
    }

    /// <summary>
    /// Validates the restart-critical traversal fields against the invariants of the watcher domain
    /// (bounded pages/budget, descending cursor, fixed check-start fence, resume target). The rules are
    /// stated on the storage fields only; no domain object is built or consulted.
    /// </summary>
    private static void ValidateWatcherRestartState(BooruWatcherRecord watcher, DanbooruWatcherState state)
    {
        static ArgumentException Invalid(string reason, string parameterName) =>
            new($"The Booru watcher restart state is invalid: {reason}.", parameterName);
        const string name = "watcher";

        DanbooruWatcherState? resume = null;
        if (watcher.ResumeState is not null)
        {
            if (!Enum.TryParse(watcher.ResumeState, ignoreCase: false, out DanbooruWatcherState parsed)
                || parsed is not (DanbooruWatcherState.Active or DanbooruWatcherState.Paused)
                || watcher.ResumeState != parsed.ToString())
                throw Invalid("resume state", name);
            resume = parsed;
        }
        if (watcher.PauseUntilUtc is not null &&
            (resume != DanbooruWatcherState.Paused || state is DanbooruWatcherState.Active or DanbooruWatcherState.Removed))
            throw Invalid("pause deadline", name);
        if (watcher.PageSize is < 1 or > DanbooruWatcher.MaximumPageSize)
            throw Invalid("page size", name);
        if (watcher.PageBudget is < 1 or > DanbooruWatcher.MaximumPageBudget)
            throw Invalid("page budget", name);
        if (watcher.PagesCheckedInRun < 0)
            throw Invalid("pages checked", name);
        ValidateOptionalText(watcher.CursorBeforePostId, nameof(watcher.CursorBeforePostId), 18);
        ValidateOptionalText(watcher.CheckStartHighWaterMark, nameof(watcher.CheckStartHighWaterMark), 18);
        if (watcher.CursorBeforePostId is not null && !IsValidPostId(watcher.CursorBeforePostId))
            throw Invalid("cursor", name);
        if (watcher.CheckStartHighWaterMark is not null && !IsValidPostId(watcher.CheckStartHighWaterMark))
            throw Invalid("check-start fence", name);
        if (watcher.CheckStartHighWaterMark is not null && !watcher.CheckStartHighWaterMarkCaptured)
            throw Invalid("check-start fence without capture flag", name);

        // A resume target is only meaningful as Active or Paused and must agree with those states.
        if (resume is { } target && (state == DanbooruWatcherState.Active && target != DanbooruWatcherState.Active
            || state == DanbooruWatcherState.Paused && target != DanbooruWatcherState.Paused))
            throw Invalid("state and resume state disagree", name);

        if (state == DanbooruWatcherState.Removed || watcher.NextPage == 0)
        {
            // No traversal in flight (the domain clears all of it on completion and on Remove).
            if (state == DanbooruWatcherState.Checking)
                throw Invalid("a checking watcher always has a requested page", name);
            if (watcher.NextPage != 0 || watcher.CursorBeforePostId is not null
                || watcher.CheckStartHighWaterMark is not null || watcher.CheckStartHighWaterMarkCaptured
                || watcher.PagesCheckedInRun != 0 || watcher.BudgetLimited)
                throw Invalid("traversal fields without an in-flight traversal", name);
            return;
        }

        // NextPage > 0: every field required to resume the traversal must be present.
        if (resume is null || watcher.PageSize is null || watcher.PageBudget is null
            || !watcher.CheckStartHighWaterMarkCaptured)
            throw Invalid("in-flight traversal is missing resume state, limits or check-start fence", name);
        int pageBudget = watcher.PageBudget.Value;
        if (watcher.PagesCheckedInRun >= pageBudget || watcher.PagesCheckedInRun > watcher.NextPage - 1)
            throw Invalid("pages checked exceed the page budget or the traversed pages", name);
        if (watcher.PagesCheckedInRun > 0 && state != DanbooruWatcherState.Checking)
            throw Invalid("a run counter outside a running check", name);

        if (watcher.NextPage == 1)
        {
            // Check begun, but no page applied yet: nothing to continue below.
            if (watcher.CursorBeforePostId is not null || watcher.BudgetLimited)
                throw Invalid("cursor or budget limit before any page was applied", name);
            // BeginCheck captures the current high-water mark. Until the first page is applied neither
            // value can change; accepting a lost or older fence would misclassify already observed posts.
            if (watcher.CheckStartHighWaterMark != watcher.HighWaterMark)
                throw Invalid("first-page check-start fence differs from the high-water mark", name);
        }
        else
        {
            if (!watcher.BaselineEstablished)
                throw Invalid("continuation page before the baseline was established", name);
            if (watcher.CursorBeforePostId is null)
                throw Invalid("continuation page without a cursor", name);
            if (watcher.HighWaterMark is null
                || DanbooruPostReference.ComparePostIds(watcher.CursorBeforePostId, watcher.HighWaterMark) > 0)
                throw Invalid("cursor above the high-water mark", name);
        }

        if (watcher.CheckStartHighWaterMark is not null)
        {
            if (watcher.HighWaterMark is null
                || DanbooruPostReference.ComparePostIds(watcher.CheckStartHighWaterMark, watcher.HighWaterMark) > 0)
                throw Invalid("check-start fence above the high-water mark", name);
            // A page reaching the fence completes the traversal, so a partial cursor is still above it.
            if (watcher.CursorBeforePostId is not null
                && DanbooruPostReference.ComparePostIds(watcher.CursorBeforePostId, watcher.CheckStartHighWaterMark) <= 0)
                throw Invalid("cursor at or below the check-start fence", name);
        }

        if (watcher.BudgetLimited
            && (watcher.NextPage < pageBudget + 1 || watcher.PagesCheckedInRun != 0
                || state is not (DanbooruWatcherState.Active or DanbooruWatcherState.Paused)
                || resume != state))
            throw Invalid("inconsistent budget limit", name);
    }

    private static void ValidateFindingArguments(BooruPostKey identity, BooruFindingKind kind,
        string? watcherId, string? query)
    {
        ValidateIdentity(identity);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (kind == BooruFindingKind.Watcher)
        {
            ValidateRequiredText(watcherId!, nameof(watcherId), 128);
            if (ContainsControl(watcherId!)) throw new ArgumentException("The watcher identity is invalid.", nameof(watcherId));
        }
        else if (watcherId is not null)
            throw new ArgumentException("Only watcher findings may carry a watcher identity.", nameof(watcherId));

        if (identity.IsLegacyDanbooru) ValidateOptionalQuery(query);
        else ValidateOptionalText(query, nameof(query), 1024);
    }

    private static void ValidateOptionalQuery(string? query)
    {
        if (query is null) return;
        ValidateRequiredText(query, nameof(query), 1024);
        if (!DanbooruTagQuery.TryParse(query, out DanbooruTagQuery? parsed, out _)
            || parsed is null || parsed.ProviderQuery != query)
            throw new ArgumentException("The Booru finding query is not canonical.", nameof(query));
    }

    private static string[] CanonicalIds(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        List<string> values = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string? id in ids)
        {
            ValidateRequiredText(id!, nameof(ids), 18);
            if (!IsValidPostId(id) || !seen.Add(id!))
                throw new ArgumentException("The Booru watcher contains an invalid or duplicate post id.", nameof(ids));
            values.Add(id!);
        }
        values.Sort(Comparer<string>.Create(DanbooruPostReference.ComparePostIds));
        return values.ToArray();
    }

    private static void ValidateIdentity(BooruPostKey identity)
    {
        if (!identity.IsValid) throw new ArgumentException("The Booru post identity is invalid.", nameof(identity));
    }

    private static bool IsValidPostId(string? postId) => DanbooruPostReference.IsValidPostId(postId);

    private static void ValidateMediaUrl(string? url)
    {
        ValidateOptionalText(url, nameof(url), MaximumClaimTextLength);
        if (url is null) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0
            || !uri.IsDefaultPort || uri.Fragment.Length != 0)
            throw new ArgumentException("The Booru media URL is invalid.", nameof(url));
    }

    private static void ValidateRequiredTag(string value, string parameterName)
    {
        ValidateRequiredText(value, parameterName, MaximumClaimTextLength);
        if (ContainsWhiteSpace(value))
            throw new ArgumentException("The Booru tag contains whitespace.", parameterName);
    }

    private static void ValidateRequiredText(string value, string parameterName, int maximumLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > maximumLength || ContainsControl(value))
            throw new ArgumentException("The supplied text is invalid or exceeds its bound.", parameterName);
    }

    private static void ValidateOptionalText(string? value, string parameterName, int maximumLength)
    {
        if (value is not null) ValidateRequiredText(value, parameterName, maximumLength);
    }

    // Provider free text is inert metadata, not an identity. A flagged empty value is a real observation and
    // must remain distinct from null and from an absent field (including when it clears an earlier claim).
    private static void ValidateProviderText(string? value, string parameterName, int maximumLength)
    {
        if (value is not null && (value.Length > maximumLength || ContainsControl(value)))
            throw new ArgumentException("The provider text is invalid or exceeds its bound.", parameterName);
    }

    private static bool ContainsWhiteSpace(string value)
    {
        foreach (char ch in value)
            if (char.IsWhiteSpace(ch)) return true;
        return false;
    }

    private static bool ContainsControl(string value)
    {
        foreach (char ch in value)
            if (char.IsControl(ch)) return true;
        return false;
    }

    private static bool Has(BooruPostClaimPresence value, BooruPostClaimPresence flag) => (value & flag) != 0;

    private static BooruPostClaim MergeClaims(BooruPostClaim previous, BooruPostClaim incoming) =>
        new(
            previous.SourceId,
            previous.PostId,
            previous.Fields | incoming.Fields,
            incoming.PostUrl ?? previous.PostUrl,
            Has(incoming.Fields, BooruPostClaimPresence.CreatedAt) ? incoming.CreatedAtUtc : previous.CreatedAtUtc,
            Has(incoming.Fields, BooruPostClaimPresence.Rating) ? incoming.Rating : previous.Rating,
            Has(incoming.Fields, BooruPostClaimPresence.Rating) ? incoming.RawRating : previous.RawRating,
            Has(incoming.Fields, BooruPostClaimPresence.Score) ? incoming.Score : previous.Score,
            Has(incoming.Fields, BooruPostClaimPresence.FavoriteCount) ? incoming.FavoriteCount : previous.FavoriteCount,
            Has(incoming.Fields, BooruPostClaimPresence.Tags)
                && !(incoming.TagsIncomplete && Has(previous.Fields, BooruPostClaimPresence.Tags)) ? incoming.Tags : previous.Tags,
            Has(incoming.Fields, BooruPostClaimPresence.Media) ? incoming.Media : previous.Media,
            Has(incoming.Fields, BooruPostClaimPresence.SourceClaim) ? incoming.SourceClaim : previous.SourceClaim,
            Has(incoming.Fields, BooruPostClaimPresence.IsDeleted) ? incoming.IsDeleted : previous.IsDeleted,
            Has(incoming.Fields, BooruPostClaimPresence.IsBanned) ? incoming.IsBanned : previous.IsBanned,
            previous.InstanceId)
        {
            TagsIncomplete = Has(incoming.Fields, BooruPostClaimPresence.Tags) ? incoming.TagsIncomplete : previous.TagsIncomplete
        };

    private static DateTimeOffset Earliest(DateTimeOffset left, DateTimeOffset right) =>
        left <= right ? left : right;

    private static DateTimeOffset Latest(DateTimeOffset left, DateTimeOffset right) =>
        left >= right ? left : right;

    private static string FindingIdentity(BooruPostKey identity, BooruFindingKind kind, string? watcherId, string? query) =>
        BooruFinding.ComposeFindingId(identity.SourceId, identity.PostId, kind, watcherId, query);

    private static BooruPostClaim FreezeClaim(BooruPostClaim post, BooruCatalogVocabulary? vocabulary = null,
        BooruTagTable? tagTable = null, HashSet<BooruPostClaimTag>? batchTags = null,
        IReadOnlyList<BooruPostClaimTag>? compactTags = null, BooruPostClaim? existing = null,
        string? sharedPostId = null)
    {
        string sourceId = vocabulary?.InternOptional(post.SourceId) ?? post.SourceId;
        string? instanceId = post.InstanceId == BooruPostKey.DefaultInstance
            ? null
            : (vocabulary?.InternOptional(post.InstanceId) ?? post.InstanceId);
        string postId = sharedPostId is not null && string.Equals(post.PostId, sharedPostId, StringComparison.Ordinal)
            ? sharedPostId
            : post.PostId;
        string? rawRating = vocabulary?.InternOptional(post.RawRating) ?? post.RawRating;
        string? sourceClaim = post.SourceClaim is { Length: 0 } ? string.Empty : post.SourceClaim;
        IReadOnlyList<BooruPostClaimTag> tags = compactTags ?? FreezeTags(post.Tags, tagTable, batchTags, existing?.Tags);
        IReadOnlyList<BooruPostClaimMedia> media = FreezeMedia(post.Media, vocabulary, existing?.Media);
        return post with
        {
            SourceId = sourceId,
            PostId = postId,
            InstanceId = instanceId,
            RawRating = rawRating,
            SourceClaim = sourceClaim,
            Tags = tags,
            Media = media
        };
    }

    private static IReadOnlyList<BooruPostClaimTag> FreezeTags(IReadOnlyList<BooruPostClaimTag> tags,
        BooruTagTable? tagTable, HashSet<BooruPostClaimTag>? batchTags, IReadOnlyList<BooruPostClaimTag>? existingFrozen)
    {
        if (tags.Count == 0) return ReadOnlyCollection<BooruPostClaimTag>.Empty;
        if (tags is BooruCompactTagList || ReferenceEquals(tags, existingFrozen)) return tags;
        BooruPostClaimTag[] copy = new BooruPostClaimTag[tags.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            BooruPostClaimTag tag = tags[i];
            if (tagTable is not null && tagTable.TryGetExisting(tag, out BooruPostClaimTag existing))
                tag = existing;
            else if (batchTags is not null)
            {
                if (batchTags.TryGetValue(tag, out BooruPostClaimTag? pooled)) tag = pooled;
                else batchTags.Add(tag);
            }
            copy[i] = tag;
        }
        return Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<BooruPostClaimMedia> FreezeMedia(IReadOnlyList<BooruPostClaimMedia> media,
        BooruCatalogVocabulary? vocabulary, IReadOnlyList<BooruPostClaimMedia>? existingFrozen)
    {
        if (media.Count == 0) return ReadOnlyCollection<BooruPostClaimMedia>.Empty;
        if (ReferenceEquals(media, existingFrozen)) return media;
        BooruPostClaimMedia[] copy = new BooruPostClaimMedia[media.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            BooruPostClaimMedia item = media[i];
            string? extension = vocabulary?.InternOptional(item.Extension) ?? item.Extension;
            copy[i] = ReferenceEquals(extension, item.Extension) ? item : item with { Extension = extension };
        }
        return Array.AsReadOnly(copy);
    }

    private static BooruPostRecord FreezePostRecord(BooruPostRecord post, BooruCatalogVocabulary? vocabulary = null,
        BooruTagTable? tagTable = null, HashSet<BooruPostClaimTag>? batchTags = null,
        IReadOnlyList<BooruPostClaimTag>? compactTags = null, HashSet<string>? queryPool = null,
        BooruPostRecord? existing = null)
    {
        string sourceId = vocabulary?.InternOptional(post.SourceId) ?? post.SourceId;
        string? instanceId = post.InstanceId == BooruPostKey.DefaultInstance
            ? null
            : (vocabulary?.InternOptional(post.InstanceId) ?? post.InstanceId);
        string postId = existing is not null && string.Equals(post.PostId, existing.PostId, StringComparison.Ordinal)
            ? existing.PostId
            : post.PostId;
        string? outputRoot = vocabulary?.InternOptional(post.OriginalOutputRoot) ?? post.OriginalOutputRoot;
        string? outputVolume = vocabulary?.InternOptional(post.OriginalOutputVolume) ?? post.OriginalOutputVolume;
        return post with
        {
            SourceId = sourceId,
            PostId = postId,
            InstanceId = instanceId,
            OriginalOutputRoot = outputRoot,
            OriginalOutputVolume = outputVolume,
            Post = FreezeClaim(post.Post, vocabulary, tagTable, batchTags, compactTags, existing?.Post, sharedPostId: postId),
            Findings = FreezeFindings(post.Findings, sourceId, postId, vocabulary, queryPool, existing?.Findings)
        };
    }

    private static IReadOnlyList<BooruFinding> FreezeFindings(IReadOnlyList<BooruFinding> findings, string sourceId,
        string postId, BooruCatalogVocabulary? vocabulary, HashSet<string>? queryPool,
        IReadOnlyList<BooruFinding>? existingFrozen)
    {
        if (findings.Count == 0) return ReadOnlyCollection<BooruFinding>.Empty;
        if (ReferenceEquals(findings, existingFrozen)) return findings;
        BooruFinding[] copy = new BooruFinding[findings.Count];
        for (int i = 0; i < copy.Length; i++)
            copy[i] = FreezeFinding(findings[i], sourceId, postId, vocabulary, queryPool);
        return Array.AsReadOnly(copy);
    }

    private static BooruFinding FreezeFinding(BooruFinding finding, string sourceId, string postId,
        BooruCatalogVocabulary? vocabulary, HashSet<string>? queryPool)
    {
        string? watcherId = vocabulary?.InternOptional(finding.WatcherId) ?? finding.WatcherId;
        string? query = InternFindingQuery(finding.Query, vocabulary, queryPool);
        if (finding.IsCompacted())
        {
            if (!finding.MatchesCompactedIdentity(sourceId, postId)) return finding;
            if (ReferenceEquals(watcherId, finding.WatcherId) && ReferenceEquals(query, finding.Query)
                && finding.MatchesCompactedReference(sourceId, postId))
                return finding;
            return BooruFinding.Compact(sourceId, postId, finding.Kind, watcherId, query, finding.FoundAtUtc);
        }
        if (string.Equals(finding.FindingId,
            BooruFinding.ComposeFindingId(sourceId, postId, finding.Kind, watcherId, query), StringComparison.Ordinal))
            return BooruFinding.Compact(sourceId, postId, finding.Kind, watcherId, query, finding.FoundAtUtc);
        // Preserve an unexpected FindingId verbatim so ValidatePostRecord fails closed on it.
        return finding;
    }

    private static string? InternFindingQuery(string? query, BooruCatalogVocabulary? vocabulary, HashSet<string>? queryPool)
    {
        if (query is null) return null;
        if (vocabulary is not null && vocabulary.TryGetExisting(query, out string existing)) return existing;
        if (queryPool is not null)
        {
            if (queryPool.TryGetValue(query, out string? pooled)) return pooled;
            queryPool.Add(query);
        }
        return query;
    }

    private static IReadOnlyList<BooruPostRecord> FreezePosts(IReadOnlyList<BooruPostRecord> posts,
        BooruCatalogVocabulary vocabulary, out BooruTagTable? tagTable)
    {
        if (posts.Count == 0)
        {
            tagTable = null;
            return ReadOnlyCollection<BooruPostRecord>.Empty;
        }
        BooruTagTable.Build(posts, out tagTable, out IReadOnlyList<BooruPostClaimTag>[] compactTagLists);
        // Temporary pool for non-watcher search queries; dies with the load.
        HashSet<string> queryPool = new(StringComparer.Ordinal);
        BooruPostRecord[] frozen = new BooruPostRecord[posts.Count];
        for (int i = 0; i < posts.Count; i++)
            frozen[i] = FreezePostRecord(posts[i], vocabulary, compactTags: compactTagLists[i], queryPool: queryPool);
        return Array.AsReadOnly(frozen);
    }

    private static BooruWatcherRecord FreezeWatcher(BooruWatcherRecord watcher, BooruCatalogVocabulary? vocabulary = null)
    {
        string[] canonical = CanonicalIds(watcher.KnownPostIds);
        return watcher with
        {
            WatcherId = vocabulary?.InternOptional(watcher.WatcherId) ?? watcher.WatcherId,
            SourceId = vocabulary?.InternOptional(watcher.SourceId) ?? watcher.SourceId,
            Query = vocabulary?.InternOptional(watcher.Query) ?? watcher.Query,
            State = vocabulary?.InternOptional(watcher.State) ?? watcher.State,
            ResumeState = vocabulary?.InternOptional(watcher.ResumeState) ?? watcher.ResumeState,
            ErrorCode = vocabulary?.InternOptional(watcher.ErrorCode) ?? watcher.ErrorCode,
            KnownPostIds = canonical.Length == 0 ? ReadOnlyCollection<string>.Empty : Array.AsReadOnly(canonical)
        };
    }

    private static IReadOnlyList<BooruWatcherRecord> FreezeWatchers(IReadOnlyList<BooruWatcherRecord> watchers,
        BooruCatalogVocabulary vocabulary)
    {
        if (watchers.Count == 0) return ReadOnlyCollection<BooruWatcherRecord>.Empty;
        BooruWatcherRecord[] frozen = new BooruWatcherRecord[watchers.Count];
        for (int i = 0; i < watchers.Count; i++)
            frozen[i] = FreezeWatcher(watchers[i], vocabulary);
        return Array.AsReadOnly(frozen);
    }

    private static BooruCatalogSnapshot FreezeSnapshot(BooruCatalogSnapshot snapshot,
        out BooruCatalogVocabulary vocabulary, out BooruTagTable? tagTable)
    {
        vocabulary = new BooruCatalogVocabulary();
        // Freeze watchers first so watcher ids, source ids and watcher queries seed the vocabulary before posts/findings.
        IReadOnlyList<BooruWatcherRecord> watchers = FreezeWatchers(snapshot.Watchers, vocabulary);
        IReadOnlyList<BooruPostRecord> posts = FreezePosts(snapshot.Posts, vocabulary, out tagTable);
        return new(snapshot.SchemaVersion, posts, watchers);
    }

    private static byte[] ReadBounded(string path, out RegularProfileFileIdentity? identity)
    {
        using FileStream stream = RegularProfileFile.OpenRead(path);
        RegularProfileFileIdentity? before = BooruCatalogJsonInspection.FileIdentity(stream);
        long length = stream.Length;
        ProfileBooruCatalogReadStream.CheckLength(length);
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
        stream.ReadExactly(bytes);
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        if (stream.ReadByte() != -1) throw new InvalidDataException("The Booru catalog grew during the read.");
        identity = before is { } stable && BooruCatalogJsonInspection.FileIdentity(stream) == stable ? stable : null;
        return bytes;
    }
}
