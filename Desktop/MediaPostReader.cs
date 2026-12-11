using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed record MediaPostReadingOptions(CompiledPostFilters Filters, ReaderDateStyle Dates, ReaderSpoilerMode Spoilers);

internal sealed record MediaPostCapture(ArchivedThreadView Thread, CapturedPost Post, ReaderPostVerdict[]? Verdicts);

internal sealed record MediaPostReplies(MediaPostCapture Post, IReadOnlyList<InspectorRecentPost> Rows,
    IReadOnlyDictionary<string, MediaPostCapture> Targets, IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>> Media);

/// <summary>Local reads for the Media and Gallery post panels. It owns neither a reader session nor any view state.</summary>
internal sealed class MediaPostReader(
    Func<CancellationToken, Task<ArchiveReader>> openReader,
    Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
    Func<ResourceId, bool> allowsThread)
{
    internal async Task<(int Count, string Excerpt, string? OpeningTitle)> SummaryAsync(
        ArchivePostId target, MediaPostReadingOptions options, CancellationToken token)
    {
        if (!allowsThread(target.Thread)) return (0, string.Empty, null);
        await using ArchiveReader reader = await openReader(token);
        var thread = await ReadThreadAsync(reader, target.Thread, options, token);
        MediaPostCapture? capture = Find(thread, target.PostId);
        int count = capture == null ? 0 : await reader.GetDistinctReplyCountAsync(target, token);
        return await Task.Run(() =>
        {
            string excerpt = capture == null ? string.Empty : InspectorPostProjection.FirstSentence(capture.Post, options.Spoilers);
            string? title = thread is { } read && string.IsNullOrWhiteSpace(read.View.Summary.Title)
                ? ThreadTitlePresentation.OpeningText(read.View, read.Verdicts, options.Spoilers) : null;
            return (count, excerpt, title);
        }, token);
    }

    internal async Task<MediaPostReplies?> ReadAsync(ArchivePostId target, MediaPostReadingOptions options, CancellationToken token)
    {
        if (!allowsThread(target.Thread)) return null;
        await using ArchiveReader reader = await openReader(token);
        Dictionary<ResourceId, (ArchivedThreadView View, ReaderPostVerdict[]? Verdicts)?> threads = new();
        if (await FindAsync(target) is not { } post) return null;

        Dictionary<string, MediaPostCapture> targets = new(StringComparer.Ordinal);
        HashSet<ArchivePostId> seen = new() { target };
        const int pageSize = 100;
        for (int offset = 0; ; offset += pageSize)
        {
            ArchiveQuotePage page = await reader.GetBacklinksAsync(target, offset, pageSize, token);
            foreach (ArchiveQuote reply in page.Items)
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(reply.Origin) || await FindAsync(reply.Origin) is not { } capture) continue;
                // Post numbers can repeat across sources. The list needs a unique row key.
                string key = targets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                targets.Add(key, capture);
            }
            if (page.Items.Count < pageSize || offset + pageSize >= page.TotalCount) break;
        }

        InspectorRecentPost[] rows = await Task.Run(() => targets.Select(pair =>
        {
            token.ThrowIfCancellationRequested();
            MediaPostCapture reply = pair.Value;
            return InspectorPostProjection.ReplyRow(reply.Thread, reply.Verdicts, reply.Post, pair.Key, options.Dates, options.Spoilers);
        }).ToArray(), token);

        Dictionary<string, IReadOnlyList<GalleryEntry>> media = new(StringComparer.Ordinal);
        foreach (var group in targets.Where(pair => pair.Value.Post.Attachments is { Count: > 0 }).GroupBy(pair => pair.Value.Thread))
        {
            token.ThrowIfCancellationRequested();
            ArchivedThreadView view = group.Key;
            InspectorManifestSet set = await ReadManifestsAsync(view, token);
            var resolved = await Task.Run(() =>
            {
                var resolver = new MediaAttachmentResolver.SnapshotSet(set.Manifests, token);
                return group.Select(pair => (pair.Key, Entries: InspectorPostProjection.ResolveMedia(view, pair.Value.Post, resolver,
                    set.Failure != null, pair.Value.Verdicts?.All(verdict => verdict.Visibility == ReaderPostVisibility.Shown) != false, token)))
                    .ToArray();
            }, token);
            foreach (var (key, entries) in resolved)
                if (entries.Count > 0) media.Add(key, entries);
        }
        return new(post, rows, targets, media);

        async Task<MediaPostCapture?> FindAsync(ArchivePostId id)
        {
            if (!allowsThread(id.Thread)) return null;
            if (!threads.TryGetValue(id.Thread, out var capture))
            {
                capture = await ReadThreadAsync(reader, id.Thread, options, token);
                threads.Add(id.Thread, capture);
            }
            return Find(capture, id.PostId);
        }
    }

    internal async Task<MediaPostCapture?> FindAsync(ArchivePostId id, MediaPostReadingOptions options, CancellationToken token)
    {
        if (!allowsThread(id.Thread)) return null;
        await using ArchiveReader reader = await openReader(token);
        return Find(await ReadThreadAsync(reader, id.Thread, options, token), id.PostId);
    }

    private static MediaPostCapture? Find((ArchivedThreadView View, ReaderPostVerdict[]? Verdicts)? read, string postId)
    {
        if (read is not { } capture) return null;
        int index = capture.View.FindPostIndex(postId);
        return InspectorPostProjection.IsShown(capture.Verdicts, index)
            ? new(capture.View, capture.View.Posts[index], capture.Verdicts) : null;
    }

    private static async Task<(ArchivedThreadView View, ReaderPostVerdict[]? Verdicts)?> ReadThreadAsync(
        ArchiveReader reader, ResourceId thread, MediaPostReadingOptions options, CancellationToken token)
    {
        if (await reader.ReadThreadAsync(thread, token) is not { } view) return null;
        var verdicts = await Task.Run(() => InspectorPostProjection.Classify(view, options.Filters, token), token);
        return (view, verdicts);
    }

    internal async Task<MiniReaderQuoteContent?> PreviewAsync(ArchivePostId id, MediaPostReadingOptions options,
        int lines, ThumbnailDecodeGate gate, CancellationToken token)
    {
        if (await FindAsync(id, options, token) is not { } capture) return null;
        CapturedPost post = capture.Post;
        ArchiveAttachmentRow? medium = QuotePreviewMediaRules.FirstMedium(post.Attachments) is { } first
            ? MiniReaderQuoteContent.SavedMedium(capture.Thread, post, first, gate,
                ct => ReadManifestsAsync(capture.Thread, ct),
                capture.Verdicts?.All(verdict => verdict.Visibility == ReaderPostVisibility.Shown) != false)
            : null;
        return MiniReaderQuoteContent.FromPost(capture.Thread, post, lines, options.Dates, options.Spoilers, medium);
    }

    private Task<InspectorManifestSet> ReadManifestsAsync(ArchivedThreadView view, CancellationToken token) =>
        InspectorThreadReads.ReadManifestSetAsync(view.MediaDirectories, view.ProfileDirectory,
            (directory, _, ct) => openManifest(directory, ct), token);
}
