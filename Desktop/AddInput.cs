using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MeowChan.Booru;

namespace MeowChan.Desktop;

/// <summary>Resolves one Add action without reading the clipboard for explicit input.</summary>
public static class AddInput
{
    // Only q on the official search routes may contain raw commas. A comma before another
    // URL, whitespace, or the end of the token remains an entry separator.
    private static readonly Regex DerpibooruSearchSpan = new(
        @"(?<=^|[\s,])https://" + Regex.Escape(DerpibooruRules.Host) + @"(?::443)?(?-i:(?:/search|"
        + DerpibooruRules.SearchEndpoint + @")/?\?(?:[^&#,\s]+&)*q=)"
        + @"(?:[^,&#\s]|(?<comma>,)(?!https?://|[,\s&#]|$))+(?:[&#][^,\s]*)?(?=\s*(?:,|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Admits comma- or line-separated entries in order, including invalid entries and duplicates.
    /// The admission callback owns validation and per-entry error reporting; it must handle an
    /// entry's failure if the remaining entries should still be processed.
    /// </summary>
    public static async Task SubmitAsync(string? input, Func<Task<string?>> readClipboardAsync, Func<string, Task> admitAsync)
    {
        string? entries = string.IsNullOrWhiteSpace(input) ? await readClipboardAsync() : input;
        if (string.IsNullOrWhiteSpace(entries))
        {
            return;
        }

        foreach (string token in Split(entries))
        {
            await admitAsync(token);
        }
    }

    /// <summary>
    /// Splits at commas and line breaks, preserving commas inside Danbooru addresses and Derpibooru search queries.
    /// </summary>
    internal static IEnumerable<string> Split(string entries)
    {
        char[] separators = { ',', '\r', '\n' };
        const StringSplitOptions options = StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries;
        foreach (string line in entries.Split(new[] { '\r', '\n' }, options))
        {
            int position = 0;
            IEnumerable<(int Start, int Length)> derpibooru = DerpibooruSearchSpan.Matches(line)
                .Where(match => match.Groups["comma"].Success).Select(match => (match.Index, match.Length));
            foreach ((int start, int length) in DanbooruAddress.FindSpans(line).Concat(derpibooru).OrderBy(span => span.Start))
            {
                if (start < position) continue;
                foreach (string token in line[position..start].Split(separators, options)) yield return token;
                yield return line.Substring(start, length);
                position = start + length;
            }
            foreach (string token in line[position..].Split(separators, options)) yield return token;
        }
    }
}
