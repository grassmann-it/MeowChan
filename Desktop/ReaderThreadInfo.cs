using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Interfaces;

namespace MeowChan.Desktop;

internal sealed record ReaderThreadDay(DateOnly? Day, int Count, string PostId);
internal sealed record ReaderThreadAttachment(string Name, SavedMediaKind Kind, string PostId);
internal sealed record ReaderThreadLink(Uri Address, IReadOnlyList<string> PostIds);

internal sealed record ReaderThreadInfo(
    IReadOnlyList<ReaderThreadDay> Days,
    IReadOnlyList<ReaderThreadAttachment> Media,
    IReadOnlyList<ReaderThreadLink> Links)
{
    internal static ReaderThreadInfo Create(ReaderPostProjection projection, bool hideMedia,
        ReaderSpoilerMode spoilerMode, IReadOnlySet<string> revealedSpoilers, CancellationToken cancellationToken, bool includeContent = true)
    {
        Dictionary<DateOnly, ReaderThreadDay> days = new();
        ReaderThreadDay? undated = null;
        List<ReaderThreadAttachment> media = new();
        Dictionary<string, (Uri Address, List<string> PostIds)> links = new(StringComparer.Ordinal);
        for (int position = 0; position < projection.Count; position++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReaderPostEntry entry = projection[position];
            if (entry.Verdict.Visibility != ReaderPostVisibility.Shown) continue;
            CapturedPost post = entry.Post;
            if (post.PostedAt is { } posted)
            {
                DateOnly day = DateOnly.FromDateTime(posted.ToLocalTime().Date);
                days[day] = days.TryGetValue(day, out ReaderThreadDay? first)
                    ? first with { Count = first.Count + 1 }
                    : new(day, 1, post.PostId);
            }
            else
            {
                undated = undated == null ? new(null, 1, post.PostId) : undated with { Count = undated.Count + 1 };
            }

            if (!includeContent) continue;
            if (!hideMedia && post.Attachments is { } attachments)
            {
                foreach (CapturedAttachment attachment in attachments)
                {
                    if ((attachment.OriginalFileName ?? attachment.MediaId) is { Length: > 0 } name)
                        media.Add(new(name, SavedMediaTypes.Classify(attachment.OriginalFileName ?? attachment.PlannedPath ?? name), post.PostId));
                }
            }

            (string text, IReadOnlyList<ArchiveTextMark> marks) = ArchiveText.PlainTextWithMarks(post.Html);
            bool textClipped = text.Length > ReaderBodyFormatting.DisplayTextLimit;
            if (textClipped) text = text[..ReaderBodyFormatting.DisplayTextLimit];
            bool spoilersShown = ReaderSpoilerPolicy.Shown(spoilerMode, revealedSpoilers.Contains(post.PostId), hovered: false);
            foreach (Uri address in ReaderBodyFormatting.VisibleLinks(text, marks, spoilersShown, textClipped))
            {
                if (!links.TryGetValue(address.AbsoluteUri, out var item))
                {
                    item = (address, new List<string>());
                    links.Add(address.AbsoluteUri, item);
                }
                item.PostIds.Add(post.PostId);
            }
        }

        List<ReaderThreadDay> orderedDays = days.Values.OrderBy(day => day.Day).ToList();
        if (undated != null) orderedDays.Add(undated);
        return new(orderedDays, media,
            links.Values.OrderBy(link => link.Address.IdnHost, StringComparer.OrdinalIgnoreCase)
                .ThenBy(link => link.Address.AbsoluteUri, StringComparer.Ordinal)
                .Select(link => new ReaderThreadLink(link.Address, link.PostIds)).ToArray());
    }
}

/// <summary>One stored media file of the open thread (kind and size only; the paths stay with the page).</summary>
internal readonly record struct ReaderThreadStoredFile(SavedMediaKind Kind, long Length);

/// <summary>What the page already knows about the open thread without reading anything: the toggles and the user's own tags.</summary>
internal sealed record ReaderThreadStatus(bool? Watched, bool? Favorite, IReadOnlyList<string> OwnTags, int? BookmarkCount = null)
{
    internal static readonly ReaderThreadStatus Unknown = new(null, null, Array.Empty<string>());
}

/// <summary>
/// The thread overview of the reader's thread-info popover: identity, state, time span and plain counts. Pure: it is computed from the
/// thread read the reader already holds (<see cref="ReaderPostProjection"/>), the content index (<see cref="ReaderThreadInfo"/>) and
/// what the page hands in. It reads no file and touches no UI, so it may run on any thread.
/// </summary>
internal sealed record ReaderThreadOverview(
    ResourceId Id, string Title, ThreadSourceState SourceState, bool CaptureEnabled, bool? Watched, bool? Favorite,
    DateTimeOffset? FirstPostAt, DateTimeOffset? LastPostAt, int ActiveDays, DateTimeOffset? LastCapturedAt, long Revision,
    int TotalPosts, int ShownPosts, int HiddenPosts, int StubPosts,
    int MediaCount, int ImageCount, int VideoCount, long? MediaBytes,
    int LinkCount, int DomainCount, int? AuthorCount,
    IReadOnlyList<string> OwnTags, int? BookmarkCount)
{
    /// <summary>
    /// <paramref name="files"/> is the thread's stored media (null while the inventory is not loaded: the counts then fall back to the captured
    /// attachments of <paramref name="info"/> and the size stays unknown).
    /// </summary>
    internal static ReaderThreadOverview Create(ReaderPostProjection projection, ReaderThreadInfo info,
        IReadOnlyList<ReaderThreadStoredFile>? files, ReaderThreadStatus status, CancellationToken cancellationToken)
    {
        ArchivedThreadView thread = projection.Thread;
        ArchiveThreadSummary summary = thread.Summary;
        DateTimeOffset? first = null, last = null;
        HashSet<string> authors = new(StringComparer.Ordinal);
        bool authorKnown = false;
        IReadOnlyList<CapturedPost> posts = thread.Posts;
        for (int index = 0; index < posts.Count; index++)
        {
            if ((index & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            CapturedPost post = posts[index];
            if (post.PostedAt is { } posted)
            {
                if (first == null || posted < first) first = posted;
                if (last == null || posted > last) last = posted;
            }
            if (post.Fields.HasFlag(PostFieldPresence.Author))
            {
                authorKnown = true;
                if (!string.IsNullOrWhiteSpace(post.Author)) authors.Add(post.Author.Trim());
            }
        }

        int images, videos, total;
        long? bytes;
        if (files != null)
        {
            images = files.Count(file => file.Kind == SavedMediaKind.Image);
            videos = files.Count(file => file.Kind == SavedMediaKind.Video);
            total = files.Count;
            bytes = files.Sum(file => file.Length);
        }
        else
        {
            images = info.Media.Count(item => item.Kind == SavedMediaKind.Image);
            videos = info.Media.Count(item => item.Kind == SavedMediaKind.Video);
            total = info.Media.Count;
            bytes = null;
        }

        int shown = projection.Count;
        return new(summary.Id, summary.Title, summary.SourceState, summary.CaptureEnabled, status.Watched, status.Favorite,
            first, last, info.Days.Count(day => day.Day != null), summary.LastCapturedAt, summary.Revision,
            summary.PostCount, shown, projection.HiddenCount, projection.StubCount,
            total, images, videos, bytes,
            info.Links.Count, info.Links.Select(link => link.Address.IdnHost).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            authorKnown ? authors.Count : null, status.OwnTags, status.BookmarkCount);
    }
}
