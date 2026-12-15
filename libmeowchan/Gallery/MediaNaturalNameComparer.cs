using System;
using System.Collections.Generic;

namespace MeowChan.Gallery;

/// <summary>Compares ASCII digit runs by value without parsing or imposing a numeric length limit.</summary>
internal sealed class MediaNaturalNameComparer : IComparer<string?>
{
    internal static readonly MediaNaturalNameComparer Instance = new();

    public int Compare(string? first, string? second)
    {
        if (first == null || second == null) return string.CompareOrdinal(first, second);

        int left = 0, right = 0;
        while (left < first.Length && right < second.Length)
        {
            bool leftDigit = char.IsAsciiDigit(first[left]);
            bool rightDigit = char.IsAsciiDigit(second[right]);
            if (leftDigit != rightDigit) return leftDigit ? -1 : 1;

            int leftEnd = EndOfRun(first, left, leftDigit);
            int rightEnd = EndOfRun(second, right, rightDigit);
            int result = leftDigit
                ? CompareDigits(first.AsSpan(left, leftEnd - left), second.AsSpan(right, rightEnd - right))
                : first.AsSpan(left, leftEnd - left).CompareTo(second.AsSpan(right, rightEnd - right), StringComparison.OrdinalIgnoreCase);
            if (result != 0) return result;
            left = leftEnd;
            right = rightEnd;
        }

        int remaining = (first.Length - left).CompareTo(second.Length - right);
        return remaining != 0 ? remaining : string.CompareOrdinal(first, second);
    }

    private static int EndOfRun(string name, int start, bool digit)
    {
        int end = start + 1;
        while (end < name.Length && char.IsAsciiDigit(name[end]) == digit) end++;
        return end;
    }

    private static int CompareDigits(ReadOnlySpan<char> first, ReadOnlySpan<char> second)
    {
        while (!first.IsEmpty && first[0] == '0') first = first[1..];
        while (!second.IsEmpty && second[0] == '0') second = second[1..];
        int length = first.Length.CompareTo(second.Length);
        return length != 0 ? length : first.SequenceCompareTo(second);
    }
}
