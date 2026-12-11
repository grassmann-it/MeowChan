using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MeowChan.Archive;

/// <summary>Display-only title derivation; never write its result as a provider subject.</summary>
internal static class ThreadTitleText
{
    internal const int MaximumTextElements = 160;

    private static readonly Regex VisibleNoise = new(@">>>?(?:/[A-Za-z0-9_]+/)?\d*|(?:https?://|www\.)\S+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    // Position zero is not proof of an OP: partial responses can start with a reply.
    // The current source contract has no separate OP identifier. Only use an exact
    // thread/post identity match; catalogs separately supply explicit OpeningText.
    internal static CapturedPost? OpeningPost(ResourceId id, IEnumerable<CapturedPost> posts) => posts
        .FirstOrDefault(post => post.PostId == id.Thread && post.Fields.HasFlag(PostFieldPresence.Html));

    internal static string? OpeningHtml(ResourceId id, IEnumerable<CapturedPost> posts) => OpeningPost(id, posts)?.Html;

    /// <summary>
    /// The display title of a thread: subject, shortened visible opening text, or the post number.
    /// </summary>
    internal static string Display(ResourceId id, string? subject, string? openingTitle = null, Func<string, string>? formatNumber = null) =>
        KnownTitle(subject, openingTitle) ?? formatNumber?.Invoke(id.Thread ?? id.Board) ?? "No. " + (id.Thread ?? id.Board);

    internal static string? KnownTitle(string? subject, string? openingTitle) =>
        !string.IsNullOrWhiteSpace(subject) ? subject : !string.IsNullOrWhiteSpace(openingTitle) ? openingTitle : null;

    // Keep the established sort and type-ahead values, including the old identity string for missing titles.
    internal static string LegacyIndexTitle(ResourceId id, string? subject, string openingTitle) =>
        KnownTitle(subject, openingTitle) ?? $"{id.Source} /{id.Board}/ {id.Thread}";

    internal static string Display(ArchivedThreadView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return Display(view.Summary.Id, view.Summary.Title, string.IsNullOrWhiteSpace(view.Summary.Title)
            ? FromHtml(view.OpeningHtmlForTitle) : null);
    }

    internal static string FromHtml(string? html, bool showSpoilers = false) =>
        FromVisiblePlainText(ArchiveText.TitlePlainText(html, showSpoilers));

    internal static string FromVisiblePlainText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return FromPlainText(string.Join(" ", text.Split(['\r', '\n'])
            .Where(line => !ArchiveText.IsGreentextLine(line.AsSpan().TrimStart()))));
    }

    internal static string FromPlainText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        // Visible quote links (">>9", ">>>/g/123") and spelled-out URLs are navigation, not a title.
        text = VisibleNoise.Replace(text, " ");
        StringBuilder line = new();
        bool space = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) { space = line.Length > 0; continue; }
            if (Rune.IsControl(rune) || rune.Value is 0x200E or 0x200F or >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069)
                continue;
            if (space) { line.Append(' '); space = false; }
            line.Append(rune.ToString());
        }
        string normalized = line.ToString();
        int[] elements = StringInfo.ParseCombiningCharacters(normalized);
        return elements.Length <= MaximumTextElements ? normalized
            : normalized[..elements[MaximumTextElements]].TrimEnd() + "…";
    }
}
