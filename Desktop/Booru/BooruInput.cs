using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Booru;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal enum BooruInputKind { Empty, Tags, Post, Invalid }

/// <summary>Why an input was refused, mapped one-to-one to a localized sentence. Never echoes the input.</summary>
internal enum BooruInputIssue
{
    None,
    TooManyTags,
    TooManyTerms,
    Unsupported,
    MetaTag,
    Rating,
    TooLong,
    Characters,
    Negative,
    PostId,
    PostLink,
    Md5
}

/// <summary>Result of reading the search field. Pure; it never requests anything.</summary>
internal sealed record BooruParsedInput(BooruInputKind Kind, string? Canonical = null, string? PostId = null,
    BooruInputIssue Issue = BooruInputIssue.None)
{
    internal bool IsValid => Kind is BooruInputKind.Tags or BooruInputKind.Post;
}

/// <summary>
/// Reads the search field with the host's own parsers, so what the UI shows as the query is exactly
/// what the host would send. No term (in particular no rating term) is ever added or removed.
/// </summary>
internal static class BooruInput
{
    internal static BooruParsedInput Parse(BooruInputMode mode, string? text, string sourceId = DanbooruPostReference.ProviderId,
        BooruSourceProfile? profile = null)
    {
        // A full link can never be a tag query (':' and '/' are outside the tag subset), so a pasted
        // post link is recognized in either mode instead of failing with a tag error.
        if (mode == BooruInputMode.Post || text?.Contains("://", System.StringComparison.Ordinal) == true)
        {
            if (string.IsNullOrWhiteSpace(text)) return new BooruParsedInput(BooruInputKind.Empty);
            return sourceId == DanbooruPostReference.ProviderId ? ParsePost(text) : ParseScopedPost(text, sourceId);
        }
        DanbooruTagQueryError error = BooruEndpointPolicy.ParseQuery(sourceId, profile, text ?? string.Empty, out string query);
        if (error == DanbooruTagQueryError.None) return new BooruParsedInput(BooruInputKind.Tags, query);
        BooruInputIssue issue = TagIssue(error);
        return issue == BooruInputIssue.None ? new BooruParsedInput(BooruInputKind.Empty)
            : new BooruParsedInput(BooruInputKind.Invalid, Issue: issue);
    }

    private static BooruParsedInput ParseScopedPost(string text, string sourceId)
    {
        string id = text.Trim();
        if (BooruPostLinks.Host(sourceId) is { } host && Uri.TryCreate(id, UriKind.Absolute, out Uri? uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.Host == host && uri.IsDefaultPort
            && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0)
        {
            if (sourceId == DerpibooruRules.SourceId && BooruSourceAddress.TryParseDerpibooruPost(uri.AbsolutePath.TrimEnd('/'), out string imageId))
                id = imageId;
            else if (sourceId is "safebooruorg" or "gelbooru" && uri.AbsolutePath == BooruPostLinks.SafebooruPostPath
                && uri.Query.StartsWith(BooruPostLinks.SafebooruPostQuery, StringComparison.Ordinal))
                id = uri.Query[BooruPostLinks.SafebooruPostQuery.Length..];
            else if (uri.Query.Length == 0 && sourceId != DerpibooruRules.SourceId)
            {
                const string prefix = "/posts/";
                if ((sourceId is "konachan" or "yandere")
                    && uri.AbsolutePath.StartsWith(BooruPostLinks.MoebooruPostPath, StringComparison.Ordinal))
                    id = uri.AbsolutePath[BooruPostLinks.MoebooruPostPath.Length..].TrimEnd('/');
                else if (uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                {
                    id = uri.AbsolutePath[prefix.Length..];
                    if (id.EndsWith('/')) id = id[..^1];
                    if (id.EndsWith(".json", StringComparison.Ordinal)) id = id[..^5];
                }
            }
        }
        if (id.StartsWith('#')) id = id[1..];
        if (DanbooruPostReference.IsValidPostId(id))
            return new BooruParsedInput(BooruInputKind.Post, PostId: id);
        return new BooruParsedInput(BooruInputKind.Invalid,
            Issue: text.Contains("://", System.StringComparison.Ordinal) ? BooruInputIssue.PostLink : BooruInputIssue.PostId);
    }

    private static BooruParsedInput ParsePost(string text)
    {
        if (DanbooruPostReference.TryParseUserInput(text, out DanbooruPostReference? reference, out DanbooruPostReferenceError error)
            && reference is not null)
            return new BooruParsedInput(BooruInputKind.Post, PostId: reference.PostId);
        BooruInputIssue issue = error == DanbooruPostReferenceError.InvalidId ? BooruInputIssue.PostId : BooruInputIssue.PostLink;
        return new BooruParsedInput(BooruInputKind.Invalid, Issue: issue);
    }

    internal static IReadOnlyList<DanbooruTagTerm>? ReadTagDraft(string? text, out BooruInputIssue issue,
        string sourceId = DanbooruPostReference.ProviderId, BooruSourceProfile? profile = null)
    {
        if (sourceId != DanbooruPostReference.ProviderId)
        {
            DanbooruTagQueryError result = BooruEndpointPolicy.ParseQuery(sourceId, profile, text, out string canonical);
            issue = TagIssue(result);
            return result == DanbooruTagQueryError.None ? canonical.Split(' ').Select(term => new DanbooruTagTerm(term,
                term.Contains(':') ? DanbooruTagTermKind.Rating : DanbooruTagTermKind.Tag, term.StartsWith('-'))).ToArray() : null;
        }
        if (DanbooruTagQuery.TryParse(text ?? string.Empty, out DanbooruTagQuery? query, out DanbooruTagQueryError error))
        {
            issue = BooruInputIssue.None;
            return query!.Terms;
        }
        issue = TagIssue(error);
        return null;
    }

    private static BooruInputIssue TagIssue(DanbooruTagQueryError error) => error switch
        {
            DanbooruTagQueryError.None or DanbooruTagQueryError.Empty => BooruInputIssue.None,
            DanbooruTagQueryError.TooManyTagTerms => BooruInputIssue.TooManyTags,
            DanbooruTagQueryError.TooManyTerms => BooruInputIssue.TooManyTerms,
            DanbooruTagQueryError.UnsupportedExpression => BooruInputIssue.Unsupported,
            DanbooruTagQueryError.UnsupportedMetaTag => BooruInputIssue.MetaTag,
            DanbooruTagQueryError.InvalidMd5 => BooruInputIssue.Md5,
            DanbooruTagQueryError.InvalidRating or DanbooruTagQueryError.DuplicateRating => BooruInputIssue.Rating,
            DanbooruTagQueryError.InputTooLong or DanbooruTagQueryError.TermTooLong => BooruInputIssue.TooLong,
            DanbooruTagQueryError.InvalidNegativeTerm => BooruInputIssue.Negative,
            _ => BooruInputIssue.Characters
        };
}
