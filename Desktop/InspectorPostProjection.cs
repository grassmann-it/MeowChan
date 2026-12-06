using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed record InspectorOpeningPost(CapturedPost Post, ReaderBodyDocument Body, string Metadata, string PostedFull);

internal sealed record InspectorRecentPost(string Id, string Metadata, string PostedFull, string Excerpt, string ExpandedText, string MediaCount,
    Lazy<ReaderBodyDocument>? Body = null)
{
    public string AccessibleName => string.Join(" · ", new[] { Metadata, MediaCount, Excerpt }.Where(part => part.Length != 0));
}

internal sealed record InspectorPostProjection(InspectorOpeningPost? Opening, IReadOnlyList<InspectorRecentPost> Recent)
{
    private const int PostTextLimit = 65536;

    internal static ReaderPostVerdict[]? Classify(ArchivedThreadView thread, CompiledPostFilters filters, CancellationToken token, bool mediaOnly = false)
    {
        bool applyFilters = filters.AppliesTo(thread.Summary.Id);
        if (!applyFilters && !mediaOnly) return null;
        ReaderPostVerdict[] verdicts = new ReaderPostVerdict[thread.PostCount];
        if (applyFilters)
        {
            ReaderQuoteGraph? graph = filters.SpreadsToReplies ? ReaderQuoteGraph.Build(thread, token) : null;
            filters.Classify(thread, graph, verdicts, token);
        }
        if (mediaOnly) ReaderMediaOnlyClassifier.Apply(thread, verdicts, token);
        return verdicts;
    }

    internal static bool IsShown(ReaderPostVerdict[]? verdicts, int index) =>
        index >= 0 && (verdicts == null || verdicts[index].Visibility == ReaderPostVisibility.Shown);

    internal static InspectorPostProjection Build(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts, int limit,
        ReaderDateStyle dateStyle, ReaderSpoilerMode spoilers, CancellationToken token)
    {
        string? openingId = ArchivePresentation.OpeningPostId(thread);
        int openingIndex = openingId == null ? -1 : thread.FindPostIndex(openingId);
        DateTimeOffset? openingAt = openingIndex >= 0 ? thread.Posts[openingIndex].PostedAt : null;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        InspectorOpeningPost? opening = null;
        if (IsShown(verdicts, openingIndex))
        {
            CapturedPost post = thread.Posts[openingIndex];
            ReaderBodyDocument body = BodyDocument(thread, verdicts, post);
            string metadata = string.Join(" · ", new[]
            {
                Texts.T("reader.postNumber", post.PostId), post.Author ?? string.Empty, Posted(post)
            }.Where(part => part.Length != 0));
            opening = new InspectorOpeningPost(post, body, metadata, ReaderDateText.PostedFull(post.PostedAt));
        }

        List<InspectorRecentPost> recent = new(limit);
        for (int index = thread.PostCount - 1; index >= 0 && recent.Count < limit; index--)
        {
            token.ThrowIfCancellationRequested();
            if (index == openingIndex || !IsShown(verdicts, index)) continue;
            CapturedPost post = thread.Posts[index];
            string number = Texts.T("reader.postNumber", post.PostId);
            string date = Posted(post);
            int mediaCount = post.Attachments?.Count(ThreadMediaPositions.Includes) ?? 0;
            string text = LimitText(VisibleText(post.Html, spoilers)).Trim();
            recent.Add(new InspectorRecentPost(post.PostId, date.Length == 0 ? number : number + " · " + date,
                ReaderDateText.PostedFull(post.PostedAt), ArchivePage.ShortenText(text, 2, 160), text,
                Texts.T("detail.mediaCount", mediaCount), new Lazy<ReaderBodyDocument>(() => BodyDocument(thread, verdicts, post))));
        }

        return new InspectorPostProjection(opening, recent);

        string Posted(CapturedPost post) => ReaderDateText.Posted(post.PostedAt, dateStyle, openingAt, now);
    }

    /// <summary>
    /// MR-05: a quoted post as a compact card of the opened post. Null when the post is not in this read of the thread or is hidden by
    /// the reader's filters (the click then falls back to the reader).
    /// </summary>
    internal static InspectorNestedPost? BuildNested(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts, string postId, ReaderDateStyle dateStyle)
    {
        int index = thread.FindPostIndex(postId);
        if (index < 0 || !IsShown(verdicts, index)) return null;
        CapturedPost post = thread.Posts[index];
        string? openingId = ArchivePresentation.OpeningPostId(thread);
        int openingIndex = openingId == null ? -1 : thread.FindPostIndex(openingId);
        DateTimeOffset? openingAt = openingIndex >= 0 ? thread.Posts[openingIndex].PostedAt : null;
        string metadata = string.Join(" · ", new[]
        {
            Texts.T("reader.postNumber", post.PostId), post.Author ?? string.Empty,
            ReaderDateText.Posted(post.PostedAt, dateStyle, openingAt, DateTimeOffset.UtcNow)
        }.Where(part => part.Length != 0));
        int mediaCount = post.Attachments?.Count(ThreadMediaPositions.Includes) ?? 0;
        return new InspectorNestedPost(post.PostId, metadata, ReaderDateText.PostedFull(post.PostedAt),
            mediaCount == 0 ? string.Empty : Texts.T("detail.mediaCount", mediaCount), BodyDocument(thread, verdicts, post));
    }

    // The same document the opening post and the reader show: quotes resolve to links, spoiler marks stay for the display mode.
    // A reply builds it only when it opens, so a long list costs nothing for rows nobody expands.
    private static ReaderBodyDocument BodyDocument(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts, CapturedPost post)
    {
        (string text, IReadOnlyList<ArchiveTextMark> marks) = ArchiveText.PlainTextWithMarks(post.Html);
        ResourceId id = thread.Summary.Id;
        ArchiveQuoteRow[] quotes = ArchiveQuoteParser.Parse(id, thread.Summary.Url, post, text)
            .Select(quote => new ArchiveQuoteRow(quote)
            {
                IsDead = ArchiveQuoteRow.IsUnavailable(thread, quote) || quote.Target is { } target && target.Thread == id
                    && !IsShown(verdicts, thread.FindPostIndex(target.PostId))
            }).ToArray();
        return ReaderBodyFormatting.Format(LimitText(text), quotes, marks, " " + Texts.T("reader.quoteNotCaptured"));
    }

    private static string LimitText(string text)
    {
        if (text.Length <= PostTextLimit) return text;
        int end = char.IsHighSurrogate(text[PostTextLimit - 1]) ? PostTextLimit - 1 : PostTextLimit;
        return text[..end] + "\n\n" + Texts.T("archive.displayLimit");
    }

    internal static string VisibleText(string? html, ReaderSpoilerMode spoilers)
    {
        (string text, IReadOnlyList<ArchiveTextMark> marks) = ArchiveText.PlainTextWithMarks(html);
        if (spoilers != ReaderSpoilerMode.Always && marks.Any(mark => mark.Kind == ArchiveTextMarkKind.Spoiler))
        {
            StringBuilder visible = new();
            int offset = 0;
            foreach (ArchiveTextMark mark in marks.Where(mark => mark.Kind == ArchiveTextMarkKind.Spoiler).OrderBy(mark => mark.Start))
            {
                int end = mark.Start + mark.Length;
                if (end <= offset) continue;
                if (mark.Start >= offset) visible.Append(text, offset, mark.Start - offset).Append('…');
                offset = end;
            }
            text = visible.Append(text, offset, text.Length - offset).ToString();
        }
        return text;
    }
}
