using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using MeowChan.Archive;

namespace MeowChan.Booru;

internal sealed record BooruContentSourceBlacklist(
    [property: JsonRequired] string SourceId,
    [property: JsonRequired] string InstanceId,
    [property: JsonRequired] string Blacklist);

internal enum BooruPreviewTreatment { Show, Blur, Hide }

internal sealed record BooruContentSettings(
    [property: JsonRequired] BooruPostClaimRating? MaximumRating,
    [property: JsonRequired] string GlobalBlacklist,
    [property: JsonRequired] IReadOnlyList<BooruContentSourceBlacklist> SourceBlacklists)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public BooruPreviewTreatment SensitivePreviewTreatment { get; init; }
}

internal enum BooruContentReason
{
    Allowed,
    PageBlacklistException,
    ChoiceRequired,
    ProfileUnavailable,
    InvalidPostIdentity,
    UnknownRating,
    AboveRatingCeiling,
    InvalidRules,
    InsufficientMetadata,
    Blacklisted
}

internal sealed record BooruContentRuleLocation(int Line, string? SourceId, string? InstanceId);

internal sealed record BooruContentDecision(long Revision, BooruContentReason Reason, BooruContentRuleLocation? Rule = null)
{
    internal bool IsAllowed => Reason is BooruContentReason.Allowed or BooruContentReason.PageBlacklistException;
}

/// <summary>Immutable decision for one profile revision, shared by all consumers of provider claims.</summary>
internal sealed class BooruContentFilter
{
    private readonly BooruPostClaimRating? _maximumRating;
    private readonly bool _profileAvailable;
    private readonly BooruContentBlacklist _global;
    private readonly Dictionary<(string SourceId, string InstanceId), BooruContentBlacklist> _sources = new();

    internal BooruContentFilter(long revision, BooruContentSettings settings, bool profileAvailable = true)
    {
        Revision = revision;
        _profileAvailable = profileAvailable;
        _maximumRating = settings.MaximumRating;
        _global = BooruContentBlacklist.Parse(settings.GlobalBlacklist);
        foreach (BooruContentSourceBlacklist rules in settings.SourceBlacklists)
            _sources.Add((rules.SourceId, rules.InstanceId), BooruContentBlacklist.Parse(rules.Blacklist, rules));
    }

    internal long Revision { get; }

    internal BooruContentRuleLocation? FirstInvalidRule =>
        _global.Error ?? _sources.Values.Select(rules => rules.Error).FirstOrDefault(error => error is not null);

    internal BooruContentDecision Evaluate(BooruPostClaim post) => Check(post, this);

    internal static bool AllowsUnsequenced(BooruPostClaim cached, BooruPostClaim stored, Func<BooruPostClaim, bool> allows)
    {
        // Fill gaps in either claim, but neither source may override conflicting evidence
        // from the other. In particular, observed Unknown and observed empty tags are not gaps.
        return allows(cached.WithContent(stored, stored.Fields & ~cached.Fields))
            && allows(stored.WithContent(cached, cached.Fields & ~stored.Fields));
    }

    /// <summary>One decision for current evidence, shared by live results, saved media and original requests.</summary>
    internal static BooruContentDecision Check(BooruPostClaim post, BooruContentFilter? filter, bool unconfirmed = false, long? pageExceptionRevision = null,
        IReadOnlyList<BooruPostClaim>? inProgress = null)
    {
        long revision = filter?.Revision ?? 0;
        if (!post.Identity.IsValid) return new(revision, BooruContentReason.InvalidPostIdentity);
        if (unconfirmed) return new(revision, BooruContentReason.InsufficientMetadata);
        if (filter is null) return new(revision, BooruContentReason.Allowed);
        bool bypassBlacklist = pageExceptionRevision == revision;
        var decision = filter.EvaluateCore(post, bypassBlacklist);
        if (!decision.IsAllowed || inProgress is not { Count: > 0 }) return decision;
        foreach (var incoming in inProgress)
        {
            var next = filter.EvaluateCore(post.WithContent(incoming, incoming.Fields), bypassBlacklist);
            if (!next.IsAllowed) return next;
        }
        return decision;
    }

    /// <summary>The caller binds the exception to its current page and discards it when that page changes.</summary>
    internal BooruContentDecision EvaluateForPage(BooruPostClaim post, long blacklistExceptionRevision) =>
        Check(post, this, pageExceptionRevision: blacklistExceptionRevision);

    private BooruContentDecision EvaluateCore(BooruPostClaim post, bool bypassBlacklist)
    {
        if (!_profileAvailable) return new(Revision, BooruContentReason.ProfileUnavailable);
        if (!_maximumRating.HasValue) return new(Revision, BooruContentReason.ChoiceRequired);
        BooruPostKey identity = post.Identity;
        if (!identity.IsValid) return new(Revision, BooruContentReason.InvalidPostIdentity);

        bool derpibooru = post.SourceId == DerpibooruRules.SourceId;
        bool szurubooru = SzurubooruSource.Host(post.SourceId) is not null;
        bool requiresRawRating = derpibooru || szurubooru
            || post.SourceId is AIBooruSource.Id or "safebooruorg" or "gelbooru" or "konachan" or "yandere";
        if (!post.Fields.HasFlag(BooruPostClaimPresence.Rating) || !IsKnownRating(post.Rating) ||
            (requiresRawRating || post.RawRating is not null) && ReadRawRating(post.SourceId, post.RawRating, szurubooru) != post.Rating)
            return new(Revision, BooruContentReason.UnknownRating);

        if (derpibooru && (!post.Fields.HasFlag(BooruPostClaimPresence.Tags) || post.Tags is null
            || DerpibooruRules.RatingOf(post.Tags.Select(tag => tag.Name)) != post.RawRating))
            return new(Revision, BooruContentReason.UnknownRating);

        if (!IsKnownRating(_maximumRating.Value) || post.Rating > _maximumRating.Value)
            return new(Revision, BooruContentReason.AboveRatingCeiling);

        _sources.TryGetValue((identity.SourceId, identity.InstanceId), out BooruContentBlacklist? source);
        BooruContentRuleLocation? invalidRule = _global.Error ?? source?.Error;
        if (invalidRule is not null) return new(Revision, BooruContentReason.InvalidRules, invalidRule);

        if (_global.Rules.Count == 0 && (source is null || source.Rules.Count == 0))
            return new(Revision, BooruContentReason.Allowed);

        HashSet<string>? tags = !post.TagsIncomplete && post.Fields.HasFlag(BooruPostClaimPresence.Tags) && post.Tags is not null
            ? new(post.Tags.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase) : null;
        BooruContentRuleLocation? matched = null;
        BooruContentRuleLocation? uncertain = null;
        IEnumerable<BooruContentBlacklist.Rule> rules = source is null ? _global.Rules : _global.Rules.Concat(source.Rules);
        foreach (BooruContentBlacklist.Rule rule in rules)
        {
            switch (rule.Matches(post, tags))
            {
                case true when !bypassBlacklist:
                    return new(Revision, BooruContentReason.Blacklisted, rule.Location);
                case true:
                    matched ??= rule.Location;
                    break;
                case null:
                    uncertain ??= rule.Location;
                    break;
            }
        }

        if (uncertain is not null) return new(Revision, BooruContentReason.InsufficientMetadata, uncertain);
        return matched is null ? new(Revision, BooruContentReason.Allowed)
            : new(Revision, BooruContentReason.PageBlacklistException, matched);
    }

    internal static bool IsKnownRating(BooruPostClaimRating rating) =>
        rating is >= BooruPostClaimRating.General and <= BooruPostClaimRating.Explicit;

    private static BooruPostClaimRating ReadRawRating(string sourceId, string? raw, bool szurubooru) =>
        szurubooru ? raw switch
        {
            "safe" => BooruPostClaimRating.General,
            "sketchy" => BooruPostClaimRating.Questionable,
            "unsafe" => BooruPostClaimRating.Explicit,
            _ => BooruPostClaimRating.Unknown
        } : sourceId == DerpibooruRules.SourceId ? DerpibooruRules.RatingRank(raw) switch
        {
            1 => BooruPostClaimRating.General,
            2 => BooruPostClaimRating.Sensitive,
            3 => BooruPostClaimRating.Questionable,
            4 => BooruPostClaimRating.Explicit,
            _ => BooruPostClaimRating.Unknown
        } : (sourceId, sourceId is "safebooruorg" or "gelbooru" ? raw?.ToLowerInvariant() : raw) switch
    {
        (DanbooruPostReference.ProviderId or AIBooruSource.Id, "g") or ("e621" or "e926", "s" or "safe") or ("konachan" or "yandere", "s")
            or ("safebooruorg", "safe") or ("safebooruorg" or "gelbooru", "general" or "g") => BooruPostClaimRating.General,
        (DanbooruPostReference.ProviderId or AIBooruSource.Id or "gelbooru", "s")
            or ("safebooruorg" or "gelbooru", "sensitive") => BooruPostClaimRating.Sensitive,
        (DanbooruPostReference.ProviderId or AIBooruSource.Id or "e621" or "e926" or "konachan" or "yandere", "q")
            or ("safebooruorg" or "gelbooru", "questionable" or "q") => BooruPostClaimRating.Questionable,
        (DanbooruPostReference.ProviderId or AIBooruSource.Id or "e621" or "e926" or "konachan" or "yandere", "e")
            or ("safebooruorg" or "gelbooru", "explicit" or "e") => BooruPostClaimRating.Explicit,
        _ => BooruPostClaimRating.Unknown
    };
}
