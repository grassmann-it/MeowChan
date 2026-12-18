using System;
using System.Collections.Generic;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Desktop;

[Flags]
internal enum ReaderChangedText { None = 0, Subject = 1, Body = 2 }

internal sealed record ReaderPostChange(string PostId, bool New, ReaderChangedText Text = ReaderChangedText.None);

internal static class ReaderThreadChanges
{
    internal static IReadOnlyList<ReaderPostChange> Compare(ArchivedThreadView baseline, ArchivedThreadView current,
        CancellationToken token = default)
    {
        if (baseline.Summary.Id != current.Summary.Id || current.Summary.Revision <= baseline.Summary.Revision)
            return Array.Empty<ReaderPostChange>();

        List<ReaderPostChange> changes = new();
        foreach (CapturedPost post in current.Posts)
        {
            token.ThrowIfCancellationRequested();
            int previousIndex = baseline.FindPostIndex(post.PostId);
            if (previousIndex < 0)
            {
                changes.Add(new(post.PostId, New: true));
                continue;
            }

            CapturedPost previous = baseline.Posts[previousIndex];
            if (previous.IsDeleted || post.IsDeleted) continue;
            // The archive merge preserves old text for fields a capture omits.
            // A newly learned field therefore cannot prove an edit to the earlier post.
            PostFieldPresence known = previous.Fields & post.Fields;
            ReaderChangedText changed = ReaderChangedText.None;
            if (known.HasFlag(PostFieldPresence.Subject) && (previous.Subject ?? "") != (post.Subject ?? ""))
                changed |= ReaderChangedText.Subject;
            if (known.HasFlag(PostFieldPresence.Html) && previous.Html != post.Html
                && ArchiveText.PlainText(previous.Html ?? "") != ArchiveText.PlainText(post.Html ?? ""))
                changed |= ReaderChangedText.Body;
            if (changed != ReaderChangedText.None) changes.Add(new(post.PostId, New: false, changed));
        }
        return changes.AsReadOnly();
    }

    internal static string? NewPostForRefresh(ArchivedThreadView previous, ArchivedThreadView current, bool latest, out int lookups)
    {
        lookups = 0;
        string? target = null;
        foreach (CapturedPost post in current.Posts)
        {
            lookups++;
            if (previous.FindPostIndex(post.PostId) >= 0) continue;
            target = post.PostId;
            if (!latest) break;
        }
        return target;
    }
}
