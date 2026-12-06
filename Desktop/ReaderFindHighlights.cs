using System;
using System.Collections.Generic;

namespace MeowChan.Desktop;

/// <summary>
/// Maps the hits of one searched text to the ranges of the displayed post body. Inert: no UI. The mapper turns the index's
/// plain-text offsets into display ranges (a hit can cross formatting segments, a hidden spoiler yields none).
/// </summary>
internal static class ReaderFindHighlights
{
    internal const int MaximumRanges = 400;

    /// <returns>
    /// All ranges of the hits that share the active hit's text, and the index of the active hit's first range
    /// (-1 when the active hit has no displayable range).
    /// </returns>
    internal static (IReadOnlyList<(int Start, int Length)> Ranges, int Active) ForText(IReadOnlyList<ReaderFindHit> hits,
        int activeHit, Func<int, int, IReadOnlyList<(int Start, int Length)>> toDisplay)
    {
        ArgumentNullException.ThrowIfNull(hits);
        ArgumentNullException.ThrowIfNull(toDisplay);
        if ((uint)activeHit >= (uint)hits.Count) return (Array.Empty<(int, int)>(), -1);
        int textIndex = hits[activeHit].TextIndex;
        int first = activeHit, last = activeHit;
        while (first > 0 && hits[first - 1].TextIndex == textIndex) first--;
        while (last < hits.Count - 1 && hits[last + 1].TextIndex == textIndex) last++;
        // Keep the active hit inside the cap when a text has very many hits.
        if (last - first + 1 > MaximumRanges)
        {
            first = Math.Max(first, activeHit - MaximumRanges / 2);
            last = Math.Min(last, first + MaximumRanges - 1);
        }
        List<(int Start, int Length)> ranges = new();
        int active = -1;
        for (int index = first; index <= last; index++)
        {
            ReaderFindHit hit = hits[index];
            if (hit.Kind != ReaderFindHitKind.Text || hit.Length < 1) continue;
            IReadOnlyList<(int Start, int Length)> mapped = toDisplay(hit.Offset, hit.Length);
            if (mapped.Count == 0) continue;
            if (index == activeHit) active = ranges.Count;
            ranges.AddRange(mapped);
        }
        return (ranges, active);
    }
}
