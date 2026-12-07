namespace MeowChan;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using MeowChan.Persistence;

// Immutable so a published snapshot cannot change while the next batch is applied.
// SQLite orders media by (media_id, variant, target) in UTF-8 BINARY order.
internal static class CompletionMedia
{
    internal static ImmutableList<MediaWork> Update(ImmutableList<MediaWork> media, MediaWork row,
        out MediaWork? previous)
    {
        int low = 0, high = media.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            MediaWork item = media[mid];
            int order = Compare(item.MediaIdentifier, row.MediaIdentifier);
            if (order == 0) order = Compare(item.Variant, row.Variant);
            if (order == 0) order = Compare(item.DestinationPath, row.DestinationPath);
            if (order == 0)
            {
                previous = item;
                return media.SetItem(mid, row);
            }
            if (order < 0) low = mid + 1;
            else high = mid;
        }
        previous = null;
        return media.Insert(low, row);
    }

    // UTF-16 ordinal order differs from UTF-8 only where a supplementary scalar
    // (a surrogate pair) is compared with a BMP scalar at or above U+E000.
    private static int Compare(string first, string second)
    {
        int length = Math.Min(first.Length, second.Length);
        for (int i = 0; i < length; i++)
        {
            char a = first[i], b = second[i];
            if (a == b) continue;
            if (char.IsHighSurrogate(a) && b >= '\uE000') return 1;
            if (char.IsHighSurrogate(b) && a >= '\uE000') return -1;
            return a.CompareTo(b);
        }
        return first.Length.CompareTo(second.Length);
    }
}

internal readonly record struct CompletionMediaCounts(int ManualPending, int Unacceptable, int NonTerminal, int Unsaved)
{
    internal static CompletionMediaCounts From(IEnumerable<MediaWork> rows)
    {
        CompletionMediaCounts counts = default;
        foreach (MediaWork row in rows) counts = counts.Replace(null, row);
        return counts;
    }

    internal CompletionMediaCounts Replace(MediaWork? previous, MediaWork next) => Adjust(previous, -1).Adjust(next, 1);

    private CompletionMediaCounts Adjust(MediaWork? row, int sign)
    {
        if (row == null) return this;
        bool unsaved = row.Status is not (MediaWorkStatus.Succeeded or MediaWorkStatus.Excluded);
        bool permanentlyMissing = row.Status == MediaWorkStatus.Expired
            && (row.FailureReason is MediaWorkFailureReason.ArchivedOriginalMissing or MediaWorkFailureReason.SourceRemoved
                || MeowChan.Storage.ArchivePreviewMedia.IsPreviewVariant(row.Variant));
        return new(ManualPending + (row.ManualAttempt && !row.RequiresTargetConfirmation ? sign : 0),
            Unacceptable + (row.Status == MediaWorkStatus.NeedsIntervention || unsaved && row.HttpStatus is not (404 or 410) ? sign : 0),
            NonTerminal + (unsaved && row.Status != MediaWorkStatus.Expired ? sign : 0),
            Unsaved + (unsaved && !permanentlyMissing ? sign : 0));
    }

    internal bool CanComplete(WorkIntent intent, DateTimeOffset? endObservedAt, DateTimeOffset now) =>
        intent == WorkIntent.Repairing ? ManualPending == 0
        : Unacceptable == 0 && NonTerminal == 0 && (Unsaved == 0
            || endObservedAt != null && now >= endObservedAt.Value.AddHours(12));
}
