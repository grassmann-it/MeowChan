using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Desktop;

/// <summary>Where a click on a <c>&gt;&gt;N</c> in an opened details post leads (MR-05).</summary>
internal enum InspectorQuoteRoute
{
    /// <summary>The quote has no live target (not captured, hidden by a filter): the click does nothing.</summary>
    Dead,
    /// <summary>The target lies in another thread: the reader handles it, as before.</summary>
    Reader,
    /// <summary>The target belongs to this thread and can be found in the Mini-Reader's list or the large Reader.</summary>
    Inline
}

/// <summary>A quoted post as the opened post shows it: a compact card with the reader's own body document (one level only).</summary>
internal sealed record InspectorNestedPost(string Id, string Metadata, string PostedFull, string MediaCount, ReaderBodyDocument Body);

internal sealed record InspectorReplyRef(string Id, string Label)
{
    internal string Metadata { get; init; } = string.Empty;
    internal string Posted { get; init; } = string.Empty;
    internal string PostedFull { get; init; } = string.Empty;
    internal string Excerpt { get; init; } = string.Empty;
    internal string FullText { get; init; } = string.Empty;
    internal bool ExcerptShortened { get; init; }
}

/// <summary>The "Replies" line of an opened post: the first references and how many more there are.</summary>
internal sealed record InspectorReplyList(IReadOnlyList<InspectorReplyRef> Shown, int More)
{
    internal static InspectorReplyList Empty { get; } = new([], 0);
    internal int TotalCount => Shown.Count + More;
}

internal static class InspectorQuoteTargets
{
    /// <summary>Decides the route of a quote. Only the quote row is needed: it carries the target and whether that is unavailable.</summary>
    internal static InspectorQuoteRoute Route(ArchiveQuoteRow quote)
    {
        if (quote.IsDead || quote.Quote.Target is not { } target) return InspectorQuoteRoute.Dead;
        return target.Thread == quote.Quote.Origin.Thread ? InspectorQuoteRoute.Inline : InspectorQuoteRoute.Reader;
    }

    /// <summary>
    /// The shown posts that quote <paramref name="postId"/>, oldest first. At most <paramref name="limit"/> are listed, the rest is counted.
    /// Empty when the graph is of another thread state or the post is unknown.
    /// </summary>
    internal static InspectorReplyList Replies(ArchivedThreadView thread, ReaderQuoteGraph graph, ReaderPostVerdict[]? verdicts,
        string postId, int limit, CancellationToken token = default,
        ReaderSpoilerMode spoilers = default, ReaderDateStyle dateStyle = ReaderDateStyle.System)
    {
        int index = thread.FindPostIndex(postId);
        if (index < 0 || !graph.Matches(thread)) return InspectorReplyList.Empty;
        List<InspectorReplyRef> shown = new(System.Math.Min(limit, 16));
        int more = 0;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int opening = ArchivePresentation.OpeningPostId(thread) is { } id ? thread.FindPostIndex(id) : -1;
        DateTimeOffset? openingAt = opening >= 0 ? thread.Posts[opening].PostedAt : null;
        foreach (int source in graph.RepliesTo(index))
        {
            token.ThrowIfCancellationRequested();
            if (!InspectorPostProjection.IsShown(verdicts, source)) continue;
            if (shown.Count >= limit) { more++; continue; }
            var post = thread.Posts[source];
            string text = InspectorPostProjection.VisibleText(post.Html, spoilers).Trim();
            string excerpt = ArchivePage.ShortenText(text, 3, 384);
            string fullText = text.Length <= 4096 ? text : text[..4096] + "…";
            shown.Add(new(post.PostId, ">>" + post.PostId)
            {
                Metadata = post.Author ?? string.Empty,
                Posted = ReaderDateText.Summary(post.PostedAt, dateStyle, openingAt, now),
                PostedFull = ReaderDateText.PostedFull(post.PostedAt),
                Excerpt = excerpt,
                FullText = fullText,
                ExcerptShortened = !string.Equals(text, excerpt, StringComparison.Ordinal)
            });
        }
        return shown.Count == 0 ? InspectorReplyList.Empty : new(shown, more);
    }
}
