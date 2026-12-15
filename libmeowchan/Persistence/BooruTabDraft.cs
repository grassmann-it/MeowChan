using System;
using System.Linq;
using System.Text.Json.Serialization;
using MeowChan.Booru;

namespace MeowChan.Persistence;

internal enum BooruTabDraftKind { Empty = 0, Tags = 1, Post = 2 }

/// <summary>A saved field edit. A null draft leaves the executed search as the field's fallback.</summary>
internal sealed record BooruTabDraft(BooruTabDraftKind Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Query = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PostId = null)
{
    private const int MaximumAddressLength = 4096;
    private static readonly string[] DanbooruRatings = ["g", "s", "q", "e"];
    private static readonly string[] E621Ratings = ["s", "safe", "q", "questionable", "e", "explicit"];
    private static readonly string[] E926Ratings = ["s", "safe"];
    private static readonly string[] MoebooruRatings = ["s", "q", "e"];
    private static readonly string[] SafebooruRatings = ["safe", "questionable", "explicit"];
    private static readonly string[] GelbooruRatings = ["g", "general", "s", "sensitive", "q", "questionable", "e", "explicit"];

    internal static BooruTabDraft? FromInput(string source, string instance, bool postMode, string? input)
    {
        if (input is null || input.Length > MaximumAddressLength) return null;
        if (input.All(c => c is ' ' or '\t' or '\r' or '\n') || postMode && string.IsNullOrWhiteSpace(input))
            return new(BooruTabDraftKind.Empty);
        string value = input.Trim(' ', '\t', '\r', '\n');
        int scheme = value.IndexOf("://", StringComparison.Ordinal);
        if (postMode || scheme >= 0)
        {
            // Only a single complete address can name a post. The live reader can extract IDs
            // from more liberal URI spellings, including Philomena links with a query component.
            if (scheme >= 0 && (value.IndexOf("://", scheme + 3, StringComparison.Ordinal) >= 0
                || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '"' or '<' or '>')))
                return null;
            string? id = BooruPostInput.ReadId(source, value);
            return IsPost(source, instance, postMode, id) ? new(BooruTabDraftKind.Post, PostId: id) : null;
        }

        return TryCanonicalQuery(source, input, out string query) ? new(BooruTabDraftKind.Tags, Query: query) : null;
    }

    internal bool IsValidFor(string source, string instance, bool postMode) => Kind switch
    {
        BooruTabDraftKind.Empty => Query is null && PostId is null,
        BooruTabDraftKind.Tags => !postMode && PostId is null && Query is not null
            && TryCanonicalQuery(source, Query, out string canonical) && canonical == Query,
        BooruTabDraftKind.Post => Query is null && IsPost(source, instance, postMode, PostId),
        _ => false
    };

    internal string ToInput(string source, bool postMode) => Kind switch
    {
        BooruTabDraftKind.Tags => Query!,
        BooruTabDraftKind.Post => postMode ? PostId! : BooruPostInput.CanonicalUrl(source, PostId!)!,
        _ => string.Empty
    };

    private static bool IsPost(string source, string instance, bool postMode, string? id) =>
        id is not null && DanbooruPostReference.IsValidPostId(id) && new BooruPostKey(source, instance, id).IsValid
        && (postMode || BooruPostInput.Host(source) is not null);

    private static bool TryCanonicalQuery(string source, string input, out string query)
    {
        // These are the published profiles. An unbound third-party source is limited to the
        // SDK's literal tag grammar and its bounded rating-token syntax until its profile is available.
        (int maximumTerms, string[]? ratings) = source switch
        {
            AIBooruSource.Id => (2, DanbooruRatings),
            "e621" => (2, E621Ratings),
            "e926" => (2, E926Ratings),
            "konachan" or "yandere" => (6, MoebooruRatings),
            "safebooruorg" => (8, SafebooruRatings),
            "gelbooru" => (8, GelbooruRatings),
            _ => (0, null)
        };
        bool valid = ratings is null ? BooruProfileQuery.TryNormalizeStored(source, input, out query)
            : BooruProfileQuery.Parse(input, maximumTerms, true, ratings, null, out query) == DanbooruTagQueryError.None;
        if (!valid) return false;

        // Hostnames entered as partial links are indistinguishable from dotted tags until a path
        // is typed. Reserve known Booru hostnames, including their common www spellings.
        return !query.Split(' ').Any(IsHostToken);
    }

    private static bool IsHostToken(string term)
    {
        string host = term.TrimStart('-').TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        return host is
            DanbooruPostReference.MetadataHost or DanbooruPostReference.SafebooruHost or AIBooruSource.MetadataHost
            or DerpibooruRules.Host or "e621.net" or "e926.net" or "safebooru.org" or "gelbooru.com"
            or "konachan.com" or "konachan.net" or "yande.re";
    }
}
