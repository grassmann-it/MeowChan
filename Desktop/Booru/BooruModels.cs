using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using MeowChan.PluginSdk;
using MeowChan.Booru;
using MeowChan.PluginHost.Http;

namespace MeowChan.Desktop.Booru;

/// <summary>What the search field holds: a tag query, or a single post link/ID for a one-shot.</summary>
internal enum BooruInputMode { Tags, Post }

/// <summary>Whether a provider original can be handed to the download queue. A sample never stands in.</summary>
internal enum BooruOriginalAccess
{
    /// <summary>The original can be offered for queue admission.</summary>
    Available,
    /// <summary>The provider lists no original variant for this post.</summary>
    NotOffered,
    /// <summary>The original cannot be offered for queue admission.</summary>
    Restricted
}

internal sealed record BooruPlaybackMedia(BooruMediaRole Role, Uri Url, string Extension, long? ExpectedSize,
    int? Width, int? Height, string? ExpectedMd5)
{
    internal static BooruPlaybackMedia? From(BooruMediaVariant? variant)
    {
        if (variant?.Url is not { IsAbsoluteUri: true } url) return null;
        string pathExtension = System.IO.Path.GetExtension(url.AbsolutePath).ToLowerInvariant();
        string? declaredExtension = variant.Extension?.Trim().TrimStart('.').ToLowerInvariant();
        string extension = string.IsNullOrEmpty(declaredExtension) ? pathExtension : "." + declaredExtension;
        if (extension is not (".webm" or ".mp4" or ".gif")
            || (pathExtension.Length > 0 && pathExtension != extension)) return null;
        return new(variant.Role, url, extension, variant.ExpectedSize, variant.Width, variant.Height, variant.ExpectedMd5);
    }
}

/// <summary>
/// UI-facing, immutable projection of one validated provider post. <see cref="Post"/> keeps the
/// host-validated SDK post so the queue port can admit it without a second provider read.
/// Everything shown here is a provider claim: the rating is the provider's, never the user's.
/// </summary>
internal sealed record BooruPostView
{
    private BooruPostView(BooruPost post, string instanceId)
    {
        Post = post;
        ObservedPost = post;
        Identity = new BooruPostKey(post.Id.SourceId, instanceId, post.Id.PostId);
    }

    internal BooruPost Post { get; }
    // A projection may display fields inherited from an earlier response. Only the original
    // presence flags may advance observation stamps when the user requests this result.
    internal BooruPost ObservedPost { get; private set; }
    internal BooruPostKey Identity { get; }
    internal string SourceId => Identity.SourceId;
    internal string PostId => Identity.PostId;
    internal Uri? PostUrl { get; private init; }
    internal Uri? PreviewUrl { get; private init; }
    /// <summary>The reduced-size version the provider offers (Danbooru's large file), when it differs from the original; null otherwise.</summary>
    internal Uri? SampleUrl { get; private init; }
    internal BooruPlaybackMedia? Playback { get; private init; }
    internal BooruRating Rating { get; private init; }
    internal string? RawRating { get; private init; }
    internal int? Score { get; private init; }
    internal int? FavoriteCount { get; private init; }
    internal DateTimeOffset? CreatedAt { get; private init; }
    private static readonly ConditionalWeakTable<BooruPostView, StrongBox<long>> ObservationStamps = new();

    internal ImmutableArray<BooruTag> Tags { get; private init; } = ImmutableArray<BooruTag>.Empty;
    internal BooruMediaVariant? Original { get; private init; }
    internal BooruOriginalAccess OriginalAccess { get; private init; }
    internal bool LacksOriginalIntegrityClaims { get; private init; }
    internal bool WithdrawsOriginal => IsDeleted || IsBanned || (Post.Fields.HasFlag(BooruFieldPresence.Media)
        && Original?.Url is null);
    internal long ObservationStamp => ObservationStamps.TryGetValue(this, out StrongBox<long>? stamp) ? stamp.Value : 0L;
    internal bool IsDeleted { get; private init; }
    internal bool IsBanned { get; private init; }

    internal static BooruPostView From(BooruPost post) => From(post, BooruPostKey.DefaultInstance);

    internal static BooruPostView From(BooruPost post, string instanceId, bool cached = false)
    {
        ArgumentNullException.ThrowIfNull(post);
        BooruFieldPresence fields = post.Fields;
        BooruMediaVariant? original = post.Media?.FirstOrDefault(media => media.Role == BooruMediaRole.Original);
        BooruMediaVariant? preview = post.Media?.FirstOrDefault(media => media.Role == BooruMediaRole.Preview);
        BooruMediaVariant? sample = post.Media?.FirstOrDefault(media => media.Role == BooruMediaRole.Sample);
        bool withdrawn = post.IsDeleted || post.IsBanned;
        BooruPlaybackMedia? playback = withdrawn || original is { Url: null } ? null
            : BooruPlaybackMedia.From(DistinctVariant(sample, original?.Url))
                ?? BooruPlaybackMedia.From(DistinctVariant(preview, original?.Url))
                ?? BooruPlaybackMedia.From(original);
        BooruOriginalAccess access = withdrawn ? BooruOriginalAccess.Restricted
            : original is null ? BooruOriginalAccess.NotOffered
            : original.Url is null ? BooruOriginalAccess.Restricted
            : BooruOriginalAccess.Available;
        BooruPostView view = new(post, instanceId)
        {
            PostUrl = post.PostUrl,
            PreviewUrl = DisplayUrl(preview, original?.Url, playback?.Url),
            SampleUrl = DisplayUrl(sample, original?.Url, playback?.Url),
            Playback = playback,
            Rating = fields.HasFlag(BooruFieldPresence.Rating) ? post.Rating : BooruRating.Unknown,
            RawRating = fields.HasFlag(BooruFieldPresence.Rating) ? post.RawRating : null,
            Score = fields.HasFlag(BooruFieldPresence.Score) ? post.Score : null,
            FavoriteCount = fields.HasFlag(BooruFieldPresence.FavoriteCount) ? post.FavoriteCount : null,
            CreatedAt = fields.HasFlag(BooruFieldPresence.CreatedAt) ? post.CreatedAt : null,
            Tags = fields.HasFlag(BooruFieldPresence.Tags) && post.Tags is { } tags
                ? tags.ToImmutableArray() : ImmutableArray<BooruTag>.Empty,
            Original = original,
            OriginalAccess = access,
            IsDeleted = post.IsDeleted,
            IsBanned = post.IsBanned
        };
        if (!cached) ObservationStamps.Add(view, new StrongBox<long>(BooruObservationClock.Next()));
        return view;
    }

    internal BooruPostView WithOriginalIntegrityCheck()
    {
        // Host validation already checks the original URL and the format of any supplied claims.
        if (OriginalAccess != BooruOriginalAccess.Available || Original is { ExpectedSize: not null, ExpectedMd5: not null })
            return this;

        BooruPostView updated = this with { OriginalAccess = BooruOriginalAccess.Restricted, LacksOriginalIntegrityClaims = true };
        if (ObservationStamps.TryGetValue(this, out var stamp)) ObservationStamps.Add(updated, stamp);
        return updated;
    }

    internal BooruPostView WithContent(BooruPost metadata)
    {
        BooruPostView updated = From(metadata, Identity.InstanceId, cached: true);
        if (ObservationStamps.TryGetValue(this, out var stamp))
        {
            updated.ObservedPost = ObservedPost;
            ObservationStamps.Add(updated, stamp);
        }
        return updated;
    }

    // Keep an undated claim intact for future rule checks and tab saves while still
    // presenting a stricter known rating (including sensitive-preview treatment).
    internal BooruPostView WithPresentedRating(BooruRating rating, string? rawRating) =>
        Rating == rating && RawRating == rawRating ? this : this with { Rating = rating, RawRating = rawRating };

    private static BooruMediaVariant? DistinctVariant(BooruMediaVariant? variant, Uri? original) =>
        variant?.Url is { IsAbsoluteUri: true } url && url != original ? variant : null;

    private static Uri? DisplayUrl(BooruMediaVariant? variant, Uri? original, Uri? playback)
    {
        if (DistinctVariant(variant, original)?.Url is not { } url || url == playback) return null;
        string extension = System.IO.Path.GetExtension(url.AbsolutePath).ToLowerInvariant();
        return extension is ".webm" or ".mp4" or ".zip" or ".ugoira"
            || variant?.Extension?.ToLowerInvariant() is ".webm" or ".mp4" or ".zip" or ".ugoira" ? null : url;
    }
}

/// <summary>Where a "Load original" request comes from; the queue adapter keeps the provenance.</summary>
internal enum BooruLoadOrigin { Search, OneShot }

/// <summary>Per-row result of the explicit "Load original" action.</summary>
internal enum BooruRowLoad
{
    Idle, Handing, Queued, AlreadyQueued, AlreadyLoaded, NoOriginal, Restricted, Offline, Failed,
    DownloadFailed, LinkFailed, Interrupted, RefusalPending
}

/// <summary>What the local library/queue already knows about a provider post.</summary>
internal enum BooruLocalState
{
    Unknown, NotLoaded, Queued, Loaded, DownloadFailed, LinkFailed, Interrupted, Cancelled,
    NotAdmitted, RefusalPending, ContentBlocked, Unavailable, RetryableOriginal
}

internal readonly record struct BooruResultLocalState(BooruLocalState State, long? SavedLength = null,
    bool CanRetryStoredOriginal = false);

internal enum BooruResultMediaStatus { Unavailable, NotSaved, SavedWithoutDirectory, SavedNotPhoto, SavedPhoto }

internal sealed record BooruResultMediaEvidence(BooruResultRevision Result, BooruOriginalQueuePort Port,
    BooruContentFilter? Rules, (long Queue, long Content, long Observations) Revision,
    IReadOnlyDictionary<BooruPostView, BooruResultMediaStatus> Posts);

internal enum BooruLoadFilter { All, ToLoad, Saved }

internal enum BooruPreviewState { None, Pending, Loading, Ready, Unavailable, ByteLimit, PixelLimit }

/// <summary>Immutable row snapshot; every change produces a new row so views never see torn state.</summary>
internal sealed record BooruResultRowView(
    BooruPostView Post,
    BooruRowLoad Load = BooruRowLoad.Idle,
    string? LoadCode = null,
    BooruPreviewState Preview = BooruPreviewState.None,
    byte[]? PreviewBytes = null)
{
    internal BooruResultLocalState Local { get; init; }
    internal BooruResultMediaStatus Media { get; init; }
    internal BooruPreviewBodies.Handle StoredPreview { get; init; }
    internal bool FromSavedPreview { get; init; }
    // Keep retry eligibility when the in-memory tab snapshot is parked and restored.
    internal int PreviewFailures { get; init; }
    internal DateTimeOffset? PreviewRetryAt { get; init; }
    internal BooruLocalState LocalState => Local.State;

    internal bool MatchesLoadFilter(BooruLoadFilter filter) => filter switch
    {
        BooruLoadFilter.ToLoad => Load == BooruRowLoad.Idle && CanLoad,
        BooruLoadFilter.Saved => Load == BooruRowLoad.AlreadyLoaded,
        _ => true
    };

    internal bool CanLoad => Post.OriginalAccess == BooruOriginalAccess.Available
        && LocalState == BooruLocalState.NotLoaded
        && Load is BooruRowLoad.Idle or BooruRowLoad.Offline or BooruRowLoad.Failed;

    /// <summary>True while the queue owns a cancellable admission or download request.</summary>
    internal bool CanCancel => (Post.OriginalAccess == BooruOriginalAccess.Available || Post.LacksOriginalIntegrityClaims)
        && Load is BooruRowLoad.Handing or BooruRowLoad.Queued or BooruRowLoad.AlreadyQueued
            or BooruRowLoad.DownloadFailed or BooruRowLoad.LinkFailed or BooruRowLoad.Interrupted;

    /// <summary>True when the stored or result claim may be explicitly re-admitted after a failed attempt.</summary>
    internal bool CanRetry => Load == BooruRowLoad.RefusalPending
        || (Post.OriginalAccess == BooruOriginalAccess.Available || Local.CanRetryStoredOriginal)
        && (Load is BooruRowLoad.Offline or BooruRowLoad.Failed or BooruRowLoad.DownloadFailed
            or BooruRowLoad.LinkFailed or BooruRowLoad.Interrupted
            || Load == BooruRowLoad.Idle && LocalState == BooruLocalState.RetryableOriginal);
}

internal enum BooruNoticeKind { Info, Success, Warning, Error }

/// <summary>A localizable message: the view renders <see cref="Key"/> with <see cref="Args"/> in the live language.</summary>
internal sealed record BooruNotice(BooruNoticeKind Kind, string Key, object?[] Args)
{
    internal BooruNotice(BooruNoticeKind kind, string key) : this(kind, key, Array.Empty<object?>()) { }
}

internal enum BooruWatcherStatus { Active, Paused, Checking, Cooldown, Error, Removed }

/// <summary>
/// UI projection of one stored watcher. Mapped from the domain aggregate (or storage record) by the
/// adapter that owns the scheduler. The UI displays it and sends watcher commands through the port.
/// <paramref name="LatestPostId"/> is the newest finding allowed by the current profile content rules, if any.
/// </summary>
internal sealed record BooruWatcherView(
    string WatcherId,
    string Query,
    BooruWatcherStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastCheckedAt = null,
    DateTimeOffset? NextCheckAt = null,
    DateTimeOffset? CooldownUntil = null,
    string? ErrorCode = null,
    int HitCount = 0,
    int LocalLinkCount = 0,
    bool BaselineEstablished = false,
    bool BudgetLimited = false,
    string? LatestPostId = null)
{
    internal DateTimeOffset? PauseUntilUtc { get; init; }
    internal int HiddenCount { get; init; }
    internal DanbooruWatcherCheckSummary? LastCheck { get; init; }
    internal BooruWatcherCheckReportView? LastCheckReport { get; init; }
    internal bool? LatestPostSaved { get; init; }
    internal BooruContentFilter? FindingsFilter { get; init; }
    internal long FindingsRevision { get; init; }
}
