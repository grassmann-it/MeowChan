using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Gallery;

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
