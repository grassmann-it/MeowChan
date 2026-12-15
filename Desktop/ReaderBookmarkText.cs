using System;
using System.Collections.Generic;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal static class ReaderBookmarkText
{
    internal static string SourceBody(string body) => body[..Math.Min(body.Length, PostBookmarkTextAnchor.MaximumBodyLength)];

    internal static (int Start, int Length)? SourceRange(ReaderBodyDocument document, int selectionStart, int selectionEnd)
    {
        int start = -1, end = -1, source = 0;
        foreach (ReaderBodySegment segment in document.Segments)
        {
            if (IsAnnotation(segment)) continue;
            int first = Math.Max(selectionStart, segment.Start);
            int last = Math.Min(selectionEnd, segment.End);
            if (first < last)
            {
                if (segment.IsSpoiler) return null;
                if (start < 0) start = source + first - segment.Start;
                end = source + last - segment.Start;
            }
            source += segment.Length;
        }
        return start < 0 ? null : (start, end - start);
    }

    internal static IReadOnlyList<(int Start, int Length)> DisplayRanges(ReaderBodyDocument document, int start, int length)
    {
        int source = 0, matched = 0;
        List<(int Start, int Length)> ranges = new();
        foreach (ReaderBodySegment segment in document.Segments)
        {
            if (IsAnnotation(segment)) continue;
            int first = Math.Max(start, source), last = Math.Min(start + length, source + segment.Length);
            if (first < last)
            {
                if (segment.IsSpoiler) return Array.Empty<(int, int)>();
                ranges.Add((segment.Start + first - source, last - first));
                matched += last - first;
            }
            source += segment.Length;
        }
        return matched == length ? ranges : Array.Empty<(int, int)>();
    }

    private static bool IsAnnotation(ReaderBodySegment segment)
        => segment.Kind is ReaderBodySegmentKind.QuoteMarker or ReaderBodySegmentKind.DeadNote;
}
