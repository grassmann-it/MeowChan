using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace MeowChan.Archive;

public sealed record ArchivePostId(ResourceId Thread, string PostId);
/// <summary>A source reference. A target identity does not assert that its post was captured.</summary>
public sealed record ArchiveQuote(ArchivePostId Origin, ArchivePostId? Target, string Label, string? Url)
{
    public bool IsExternal { get; init; }
}
public enum ArchiveQuoteState { Captured, MissingPost, MissingThread, External, Unresolved }
public sealed record ArchiveQuoteResolution(ArchiveQuote Quote, ArchiveQuoteState State,
    ArchiveThreadSummary? Thread = null, CapturedPost? Post = null, int? PostIndex = null)
{
    /// <summary>The same immutable read that supplied PostIndex; subsequent captures cannot shift its pages.</summary>
    public ArchivedThreadView? View { get; init; }
}
public sealed record ArchiveQuotePage(IReadOnlyList<ArchiveQuote> Items, int TotalCount, int Offset);

/// <summary>Recognizes quote anchors and falls back to numeric references in the decoded post body.</summary>
public static class ArchiveQuoteParser
{
    private static readonly Regex Anchors = new Regex("""<a\b(?<attributes>(?:[^>"']|"[^"]*"|'[^']*')*)>(?<label>[\s\S]*?)</a\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(2));
    private static readonly Regex ThreadPath = new Regex(@"^/(?<board>[^/]+)/(?:thread/(?<thread>[0-9]+)(?:\.html|/[^/]*)?|(?:(?:arch/(?:[0-9]{4}-[0-9]{2}-[0-9]{2}/)?|archive/)?res/(?<thread>[0-9]+)\.html))/?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
    private static readonly Regex TextReferences = new Regex(@">>(?:>/(?<board>[^/<>\s]+)/)?(?<post>[0-9]+)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(2));

    public static IReadOnlyList<ArchiveQuote> Parse(ResourceId thread, string threadUrl, CapturedPost post) =>
        Parse(thread, threadUrl, post, null);

    internal static IReadOnlyList<ArchiveQuote> Parse(ResourceId thread, string threadUrl, CapturedPost post, string? plainText)
    {
        ArchiveValidation.ValidateId(thread);
        ArgumentNullException.ThrowIfNull(post);
        if (!Uri.TryCreate(threadUrl, UriKind.Absolute, out Uri? source)
            || source.Scheme is not ("http" or "https")) throw new ArgumentException("A thread URL must use HTTP(S).", nameof(threadUrl));
        plainText ??= ArchiveText.PlainText(post.Html);
        if (!plainText.Contains(">>", StringComparison.Ordinal)) return Array.Empty<ArchiveQuote>();

        ArchivePostId origin = new ArchivePostId(thread, post.PostId);
        List<ArchiveQuote> result = new List<ArchiveQuote>();
        HashSet<string> linkedLabels = new(StringComparer.Ordinal);
        foreach (Match anchor in Anchors.Matches(ArchiveText.WithoutActiveContent(post.Html)))
        {
            string? attribute = HrefAttribute(anchor.Groups["attributes"].Value);
            if (attribute == null) continue;
            string href = WebUtility.HtmlDecode(attribute).Trim();
            string label = ArchiveText.PlainText(anchor.Groups["label"].Value);
            if (!label.StartsWith(">>", StringComparison.Ordinal)) continue;
            Match reference = TextReferences.Match(label);
            bool numeric = reference.Success && reference.Index == 0 && HasTextBoundary(label, reference);
            Uri? url = Uri.TryCreate(source, href, out Uri? resolved) && resolved.Scheme is "http" or "https" ? resolved : null;
            // Some engines use a placeholder href and attach their own click handler.
            if (numeric && (url == null || href is "" or "#")) continue;
            if (numeric) linkedLabels.Add(reference.Value);
            ArchivePostId? target = null;
            if (url != null && url.Fragment.Length > 1)
            {
                string postId = Uri.UnescapeDataString(url.Fragment[1..]);
                if (postId.StartsWith('p') && postId.Length > 1 && postId.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0
                    && (thread.Source is "4chan" or "8kun" || numeric && postId.AsSpan(1).SequenceEqual(reference.Groups["post"].Value)))
                    postId = postId[1..];
                bool validPost = postId.Length is > 0 and <= 256 && !postId.Any(char.IsControl);
                bool samePage = url.Host.Equals(source.Host, StringComparison.OrdinalIgnoreCase) && url.AbsolutePath == source.AbsolutePath;
                if (validPost && samePage) target = new ArchivePostId(thread, postId);
                else if (validPost && IsSourceHost(thread.Source, url.Host, source.Host))
                {
                    string pathText = url.AbsolutePath;
                    if (thread.Source == "dobrochan" && pathText.StartsWith("/vichan/", StringComparison.Ordinal))
                        pathText = pathText[7..];
                    Match path = ThreadPath.Match(pathText);
                    if (path.Success) target = new ArchivePostId(new ResourceId(thread.Source,
                        Uri.UnescapeDataString(path.Groups["board"].Value), path.Groups["thread"].Value), postId);
                }
            }
            if (target != null)
            {
                try { ArchiveValidation.ValidateId(target.Thread); }
                catch (ArgumentException) { target = null; }
            }
            result.Add(new ArchiveQuote(origin, target, label, url?.AbsoluteUri)
            { IsExternal = url != null && !IsSourceHost(thread.Source, url.Host, source.Host) });
        }
        foreach (Match reference in TextReferences.Matches(plainText))
        {
            if (!HasTextBoundary(plainText, reference) || !linkedLabels.Add(reference.Value)) continue;
            Group board = reference.Groups["board"], postId = reference.Groups["post"];
            // Text alone supplies the post number, but only the current thread is an available thread identity.
            ArchivePostId? target = postId.Length <= 256 && (!board.Success || board.Value == thread.Board)
                ? new ArchivePostId(thread, postId.Value) : null;
            result.Add(new ArchiveQuote(origin, target, reference.Value, null));
        }
        return Array.AsReadOnly(result.Distinct().ToArray());
    }

    internal static int NumericReferenceLength(string label)
    {
        Match reference = TextReferences.Match(label);
        return reference.Success && reference.Index == 0 && HasTextBoundary(label, reference) ? reference.Length : 0;
    }

    private static bool HasTextBoundary(string text, Match reference)
    {
        int end = reference.Index + reference.Length;
        return (reference.Index == 0 || text[reference.Index - 1] != '>')
            && (end == text.Length || !char.IsLetterOrDigit(text[end]));
    }

    private static string? HrefAttribute(string attributes)
    {
        int index = 0;
        while (index < attributes.Length)
        {
            while (index < attributes.Length && char.IsWhiteSpace(attributes[index])) index++;
            int nameStart = index;
            while (index < attributes.Length && !char.IsWhiteSpace(attributes[index]) && attributes[index] is not ('=' or '/')) index++;
            string name = attributes[nameStart..index];
            while (index < attributes.Length && char.IsWhiteSpace(attributes[index])) index++;
            if (index >= attributes.Length || attributes[index] != '=') { if (index == nameStart) index++; continue; }
            index++;
            while (index < attributes.Length && char.IsWhiteSpace(attributes[index])) index++;
            char quote = index < attributes.Length && attributes[index] is '\'' or '"' ? attributes[index++] : '\0';
            int valueStart = index;
            while (index < attributes.Length && (quote != '\0' ? attributes[index] != quote : !char.IsWhiteSpace(attributes[index]))) index++;
            string value = attributes[valueStart..index];
            if (index < attributes.Length && quote != '\0') index++;
            if (name.Equals("href", StringComparison.OrdinalIgnoreCase)) return value;
        }
        return null;
    }

    private static bool IsSourceHost(string source, string host, string currentHost) => host.Equals(currentHost, StringComparison.OrdinalIgnoreCase) || source switch
    {
        "4chan" => host is "boards.4chan.org" or "boards.4channel.org",
        "8kun" => host is "8kun.top" or "www.8kun.top",
        "2ch" => host is "2ch.su" or "2ch.hk" or "2ch.life" or "2ch.org",
        "endchan" => host is "endchan.net" or "endchan.org",
        "magrathea" => host is "magrathea.endchan.net" or "magrathea.endchan.org",
        _ => false
    };
}
