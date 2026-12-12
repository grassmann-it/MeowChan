using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed record InspectorOpeningPost(CapturedPost Post, ReaderBodyDocument Body, string Metadata, string PostedFull, InspectorRecentPost Row);

internal sealed record InspectorRecentPost(string Id, string Metadata, string PostedFull, string Excerpt, string ExpandedText, string MediaCount,
    Lazy<ReaderBodyDocument>? Body = null, string? Subject = null)
{
    internal string? ReplyNumber { get; init; }
    internal string? SummaryNumber { get; init; }
    internal string? SummaryAuthor { get; init; }
    internal string? SummaryDate { get; init; }

    public string AccessibleName => string.Join(" · ", new[] { ReplyNumber, Metadata, MediaCount, Subject, Excerpt }.Where(part => !string.IsNullOrEmpty(part)));
}

internal sealed record InspectorPostProjection(InspectorOpeningPost? Opening, IReadOnlyList<InspectorRecentPost> Recent)
{
    internal IReadOnlyList<InspectorRecentPost> DockPosts => Opening is { } op ? [op.Row, .. Recent] : Recent;

    private const int PostTextLimit = 65536;
    private const int ExcerptTextLimit = 2048;

    internal static ReaderPostVerdict[]? Classify(ArchivedThreadView thread, CompiledPostFilters filters, CancellationToken token, bool mediaOnly = false, ReaderQuoteGraph? graph = null)
    {
        bool applyFilters = filters.AppliesTo(thread.Summary.Id);
        if (!applyFilters && !mediaOnly) return null;
        ReaderPostVerdict[] verdicts = new ReaderPostVerdict[thread.PostCount];
        if (applyFilters)
        {
            if (filters.SpreadsToReplies && graph == null) graph = ReaderQuoteGraph.Build(thread, token);
            filters.Classify(thread, graph, verdicts, token);
        }
        if (mediaOnly) ReaderMediaOnlyClassifier.Apply(thread, verdicts, token);
        return verdicts;
    }

    internal static bool IsShown(ReaderPostVerdict[]? verdicts, int index) =>
        index >= 0 && (verdicts == null || verdicts[index].Visibility == ReaderPostVisibility.Shown);

    internal static InspectorPostProjection Build(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts, int limit,
        ReaderDateStyle dateStyle, ReaderSpoilerMode spoilers, CancellationToken token, bool complete = true, string? includePostId = null)
    {
        string? openingId = ArchivePresentation.OpeningPostId(thread);
        int openingIndex = openingId == null ? -1 : thread.FindPostIndex(openingId);
        DateTimeOffset? openingAt = openingIndex >= 0 ? thread.Posts[openingIndex].PostedAt : null;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        InspectorOpeningPost? opening = null;
        if (IsShown(verdicts, openingIndex))
        {
            CapturedPost post = thread.Posts[openingIndex];
            ReaderBodyDocument body = BodyDocument(thread, verdicts, post, complete);
            string metadata = string.Join(" · ", new[]
            {
                Texts.T("reader.postNumber", post.PostId), post.Author ?? string.Empty, Posted(post)
            }.Where(part => part.Length != 0));
            string postedFull = ReaderDateText.PostedFull(post.PostedAt);
            opening = new InspectorOpeningPost(post, body, metadata, postedFull,
                DockRow(post, metadata, () => body));
        }

        List<InspectorRecentPost> recent = new(limit);
        for (int index = thread.PostCount - 1; index >= 0 && recent.Count < limit; index--)
        {
            token.ThrowIfCancellationRequested();
            if (index == openingIndex || !IsShown(verdicts, index)) continue;
            recent.Add(RecentRow(thread.Posts[index]));
        }

        if (includePostId != null && opening?.Post.PostId != includePostId && recent.All(post => post.Id != includePostId))
        {
            int index = thread.FindPostIndex(includePostId);
            if (IsShown(verdicts, index)) recent.Add(RecentRow(thread.Posts[index]));
        }
        return new InspectorPostProjection(opening, recent);

        InspectorRecentPost RecentRow(CapturedPost post)
        {
            string number = Texts.T("reader.postNumber", post.PostId);
            string date = Posted(post);
            return DockRow(post, date.Length == 0 ? number : number + " · " + date,
                () => BodyDocument(thread, verdicts, post, complete));
        }

        InspectorRecentPost DockRow(CapturedPost post, string metadata, Func<ReaderBodyDocument> body)
        {
            int mediaCount = post.Attachments?.Count(ThreadMediaPositions.Includes) ?? 0;
            string text = LimitText(VisibleText(post.Html, spoilers)).Trim();
            return new InspectorRecentPost(post.PostId, metadata, ReaderDateText.PostedFull(post.PostedAt),
                ArchivePage.ShortenText(text, Config.InspectorExcerptLinesMaximum, ExcerptTextLimit), text, Texts.T("detail.mediaCount", mediaCount),
                new Lazy<ReaderBodyDocument>(body))
            {
                SummaryNumber = "#" + post.PostId,
                SummaryAuthor = post.Author ?? string.Empty,
                SummaryDate = post.PostedAt is { } time ? DisplayTime.Compact(time, now) : string.Empty
            };
        }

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

    internal static List<GalleryEntry> ResolveMedia(ArchivedThreadView thread, CapturedPost post,
        MediaAttachmentResolver.SnapshotSet resolver, bool unreadableDirectory, bool displaySavedVersions, CancellationToken token)
    {
        List<GalleryEntry> images = new();
        if (post.Attachments is not { Count: > 0 } attachments) return images;
        foreach (CapturedAttachment attachment in attachments.Where(ThreadMediaPositions.Includes).OrderBy(item => item.Position))
        {
            token.ThrowIfCancellationRequested();
            // A legacy match depends on comparing all roots. An explicit revision has its own receipt.
            if (unreadableDirectory && attachment.AttachmentRevisionKey == null) continue;
            ResolvedMediaAttachment? match = displaySavedVersions
                ? resolver.ResolveForDisplay(thread.Summary.Id, post.PostId, attachment, cancellationToken: token)
                : resolver.Resolve(thread.Summary.Id, post.PostId, attachment)
                    ?? resolver.ResolvePreviewFallback(thread.Summary.Id, post.PostId, attachment);
            if (match == null) continue;
            GalleryAssetKey key = new(thread.Summary.Id, match.Snapshot.Directory, match.Asset.AssetId);
            GalleryEntry entry = new(key, match.Snapshot, match.Asset, post, attachment, !match.Asset.IsCurrent, false)
            {
                ThreadUrl = thread.Summary.Url,
                AttachmentResolution = match
            };
            images.Add(entry);
        }
        return images;
    }

    internal static string FirstSentence(CapturedPost post, ReaderSpoilerMode spoilers)
    {
        string text = ThreadTitleText.FromHtml(post.Html, spoilers == ReaderSpoilerMode.Always);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '。' or '！' or '？' || (text[i] is '.' or '!' or '?'
                && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]))))
                return text[..(i + 1)];
        }
        return text;
    }

    internal static InspectorRecentPost ReplyRow(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts,
        CapturedPost post, string key, ReaderDateStyle dateStyle, ReaderSpoilerMode spoilers)
    {
        string number = "#" + post.PostId;
        string metadata = string.Join(" · ", new[] { post.Author,
            ReaderDateText.Posted(post.PostedAt, dateStyle, null, DateTimeOffset.UtcNow) }.Where(value => !string.IsNullOrEmpty(value)));
        string text = LimitText(VisibleText(post.Html, spoilers)).Trim();
        return new InspectorRecentPost(key, metadata, ReaderDateText.PostedFull(post.PostedAt),
            ArchivePage.ShortenText(text, 2, ExcerptTextLimit), text, string.Empty,
            new Lazy<ReaderBodyDocument>(() => BodyDocument(thread, verdicts, post))) { ReplyNumber = number };
    }

    // The same document the opening post and the reader show: quotes resolve to links, spoiler marks stay for the display mode.
    // A reply builds it only when it opens, so a long list costs nothing for rows nobody expands.
    private static ReaderBodyDocument BodyDocument(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts, CapturedPost post, bool complete = true)
    {
        (string text, IReadOnlyList<ArchiveTextMark> marks) = ArchiveText.PlainTextWithMarks(post.Html);
        ResourceId id = thread.Summary.Id;
        ArchiveQuoteRow[] quotes = ArchiveQuoteParser.Parse(id, thread.Summary.Url, post, text)
            .Select(quote => new ArchiveQuoteRow(quote)
            {
                IsDead = IsDead(quote)
            }).ToArray();
        return ReaderBodyFormatting.Format(LimitText(text), quotes, marks, " " + Texts.T("reader.quoteNotCaptured"));

        bool IsDead(ArchiveQuote quote)
        {
            if (quote.Target is not { } target || target.Thread != id) return ArchiveQuoteRow.IsUnavailable(thread, quote);
            int index = thread.FindPostIndex(target.PostId);
            return index < 0 ? complete : !IsShown(verdicts, index);
        }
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
