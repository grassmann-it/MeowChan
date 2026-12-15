using System;
using System.Collections.Generic;

namespace MeowChan.Desktop.Controls;

/// <summary>Resolves from the outer row width and the natural width of each labelled variant.</summary>
internal static class ToolbarLabelTiers
{
    internal const double LabelReturnRoom = 16;
    internal const double OverflowReturnRoom = 8;

    // Needs are ordered from widest to narrowest. The implicit last tier is the fallback
    // when even the narrowest measured variant cannot fit.
    internal static int Resolve(double width, int current, IReadOnlyList<double> needs, int minimum = 0)
    {
        current = Math.Clamp(current, minimum, needs.Count);
        for (int tier = minimum; tier < needs.Count; tier++)
        {
            double required = needs[tier] + (tier < current ? LabelReturnRoom : 0);
            if (width >= required) return tier;
        }
        return needs.Count;
    }
}
