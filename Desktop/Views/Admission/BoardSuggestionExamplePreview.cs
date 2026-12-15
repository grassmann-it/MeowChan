using System;
using System.Globalization;

namespace MeowChan;

internal static class BoardSuggestionExamplePreview
{
    private const int MaxTextElements = 256;
    private const int MaxCodeUnits = 512;

    internal static string Create(string title)
    {
        if (title.Length <= MaxTextElements)
            return title;

        int end = 0;
        // Bound both the visible preview and the shaping work for long combining sequences.
        for (int count = 0; count < MaxTextElements && end < title.Length; count++)
        {
            int length = StringInfo.GetNextTextElementLength(title.AsSpan(end));
            if (length > MaxCodeUnits - end)
                break;

            end += length;
        }

        return end == title.Length ? title : string.Concat(title.AsSpan(0, end), "…");
    }
}
