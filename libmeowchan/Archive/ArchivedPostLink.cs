using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace MeowChan.Archive;

/// <summary>Parses an explicit source post anchor for an archive-only lookup.</summary>
internal static class ArchivedPostLink
{
    private static readonly Regex FourChan = new(
        @"\A(?i:https?://boards\.4chan(?:nel)?\.org)/(?<board>[a-zA-Z0-9_]+)/thread/(?<thread>[0-9]+)(?:/[^/?#\s\\]+)?/?(?:\?[^#\s]*)?#p(?<post>[0-9]+)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex EightKun = new(
        @"\A(?i:https?://(?:www\.)?8kun\.top)/(?<board>[a-zA-Z0-9_]+)/res/(?<thread>[0-9]+)\.html/?(?:\?[^#\s]*)?#p?(?<post>[0-9]+)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool TryParse(string? input, [NotNullWhen(true)] out ArchivePostId? target)
    {
        target = null;
        if (input == null || input.Length > 4096) return false;
        string link = input.Trim();
        string source = "4chan";
        Match match = FourChan.Match(link);
        if (!match.Success)
        {
            source = "8kun";
            match = EightKun.Match(link);
        }
        if (!match.Success) return false;

        string board = match.Groups["board"].Value;
        string thread = match.Groups["thread"].Value;
        string post = match.Groups["post"].Value;
        if (board.Length > 256 || thread.Length > 256 || post.Length > 256) return false;
        target = new ArchivePostId(new ResourceId(source, board.ToLowerInvariant(), thread), post);
        return true;
    }
}
