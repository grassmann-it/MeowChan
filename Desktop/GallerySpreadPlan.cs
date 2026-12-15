using System;
using System.Collections.Generic;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>Pairs adjacent images in gallery order and turns between the resulting spreads.</summary>
internal static class GallerySpreadPlan
{
    internal static int? PartnerIndex(IReadOnlyList<GalleryEntry> entries, int index, bool singleCover, Func<int, int?>? sourcePosition = null)
    {
        int firstPairableIndex = singleCover ? 1 : 0;
        if (index < 0 || index >= entries.Count || entries[index].Kind != SavedMediaKind.Image)
            return null;

        // The thread's captured numbering can include files that are absent from this gallery.
        // Keep its pairing across gaps instead of shifting all subsequent pages to fill one.
        if (sourcePosition?.Invoke(index) is int number)
        {
            int firstPairableNumber = firstPairableIndex + 1;
            if (number < firstPairableNumber) return null;
            int adjacent = (number - firstPairableNumber) % 2 == 0 ? 1 : -1;
            int candidate = index + adjacent;
            return candidate >= 0 && candidate < entries.Count && entries[candidate].Kind == SavedMediaKind.Image
                && sourcePosition(candidate) == number + adjacent ? candidate : null;
        }

        if (index < firstPairableIndex) return null;
        int runStart = index;
        while (runStart > firstPairableIndex && entries[runStart - 1].Kind == SavedMediaKind.Image)
            runStart--;

        if ((index - runStart) % 2 != 0) return index - 1;
        return index + 1 < entries.Count && entries[index + 1].Kind == SavedMediaKind.Image ? index + 1 : null;
    }

    /// <summary>
    /// Returns the entry offset for one logical turn. For a forward turn past the last spread,
    /// the destination is one past the list so the gallery owner can load its continuation.
    /// </summary>
    internal static int TurnDelta(IReadOnlyList<GalleryEntry> entries, int index, bool singleCover, int direction,
        Func<int, int?>? sourcePosition = null)
    {
        if (index < 0 || index >= entries.Count || direction == 0) return 0;

        int partner = PartnerIndex(entries, index, singleCover, sourcePosition) ?? index;
        if (direction > 0) return Math.Max(index, partner) + 1 - index;

        int previous = Math.Min(index, partner) - 1;
        if (previous < 0) return 0;
        int previousPartner = PartnerIndex(entries, previous, singleCover, sourcePosition) ?? previous;
        return Math.Min(previous, previousPartner) - index;
    }
}
