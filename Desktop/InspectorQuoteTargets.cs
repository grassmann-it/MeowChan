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
    internal string Excerpt { get; init; } = string.Empty;
}

/// <summary>The "Replies" line of an opened post: the first references and how many more there are.</summary>
internal sealed record InspectorReplyList(IReadOnlyList<InspectorReplyRef> Shown, int More)
{
    internal static InspectorReplyList Empty { get; } = new([], 0);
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
        ReaderDateStyle dateStyle = default, ReaderSpoilerMode spoilers = default)
    {
        int index = thread.FindPostIndex(postId);
        if (index < 0 || !graph.Matches(thread)) return InspectorReplyList.Empty;
        List<InspectorReplyRef> shown = new(System.Math.Min(limit, 16));
        int more = 0;
        int opening = thread.FindPostIndex(ArchivePresentation.OpeningPostId(thread) ?? string.Empty);
        DateTimeOffset? openingAt = opening >= 0 ? thread.Posts[opening].PostedAt : null;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (int source in graph.RepliesTo(index))
        {
            token.ThrowIfCancellationRequested();
            if (!InspectorPostProjection.IsShown(verdicts, source)) continue;
            if (shown.Count >= limit) { more++; continue; }
            var post = thread.Posts[source];
            string posted = ReaderDateText.Posted(post.PostedAt, dateStyle, openingAt, now);
            shown.Add(new(post.PostId, ">>" + post.PostId)
            {
                Metadata = string.Join(" · ", new[] { post.Author, posted }.Where(part => !string.IsNullOrEmpty(part))),
                Excerpt = ArchivePage.ShortenText(InspectorPostProjection.VisibleText(post.Html, spoilers).Trim(), 2, 256)
            });
        }
        return shown.Count == 0 ? InspectorReplyList.Empty : new(shown, more);
    }
}
