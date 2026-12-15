using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MeowChan.Desktop.Updates;

namespace MeowChan.Desktop;

internal enum AboutReleaseNoteStyle
{
    Plain,
    Bold,
    Code
}

internal readonly record struct AboutReleaseNoteSpan(string Text, AboutReleaseNoteStyle Style, Uri? Link = null);

internal sealed record AboutReleaseNoteEntry(string? Title, IReadOnlyList<AboutReleaseNoteSpan> Summary,
    IReadOnlyList<IReadOnlyList<AboutReleaseNoteSpan>> Details, bool IsListItem);

internal sealed record AboutReleaseNoteSection(string? Heading, IReadOnlyList<AboutReleaseNoteEntry> Entries,
    bool IsPlainText = false);

internal static class AboutReleaseNotes
{
    internal static IReadOnlyList<AboutReleaseNoteSection>? ReadBundled(string version, string? sourceRevision = null)
    {
        using Stream? stream = typeof(AboutReleaseNotes).Assembly.GetManifestResourceStream("MeowChan.CHANGELOG.md");
        if (stream == null) return null;
        using StreamReader reader = new(stream);
        return ReadSection(reader, version, sourceRevision);
    }

    internal static string? HeadingKey(string? heading) => heading switch
    {
        "Highlights" => "about.whatsNew.highlights",
        "Added" or "New" => "about.whatsNew.added",
        "Improved" => "about.whatsNew.improved",
        "Fixed" => "about.whatsNew.fixed",
        "Platforms" => "about.whatsNew.platforms",
        _ => null
    };

    internal static IReadOnlyList<AboutReleaseNoteSection>? ReadSection(TextReader reader, string version,
        string? sourceRevision = null)
    {
        string revision = sourceRevision is { Length: 40 } && sourceRevision.All(Uri.IsHexDigit)
            ? sourceRevision : "v" + version.TrimStart('v');
        Uri linkBase = new("https://github.com/grassmann-it/MeowChan/blob/" + Uri.EscapeDataString(revision) + "/CHANGELOG.md");
        List<AboutReleaseNoteSection> sections = new();
        List<string> lines = new();
        string? heading = null;
        bool inVersion = false;
        string? fence = null;

        void FlushSection()
        {
            if (heading != null || lines.Any(line => !string.IsNullOrWhiteSpace(line)))
                sections.Add(ParseSection(heading, lines, linkBase));
            lines.Clear();
        }

        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (fence != null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.All(character => character == fence[0]))
                    fence = null;
            }
            else if (FenceMarker(trimmed) is { } marker)
                fence = marker;
            else if (VersionHeading(line) is { } token)
            {
                if (inVersion) break;
                inVersion = token.TrimStart('v') == version.TrimStart('v');
                continue;
            }
            else if (inVersion && line.StartsWith("### ", StringComparison.Ordinal) && trimmed.Length > 3)
            {
                FlushSection();
                heading = trimmed[4..].Trim();
                continue;
            }

            if (inVersion) lines.Add(line);
        }

        FlushSection();
        return sections.Count == 0 ? null : sections.OrderBy(section => section.Heading != "Highlights").ToArray();
    }

    private static string? VersionHeading(string line)
    {
        if (!line.StartsWith("## ", StringComparison.Ordinal)) return null;
        string title = line[3..].TrimStart();
        int bracket = title.StartsWith('[') ? title.IndexOf(']') : -1;
        string token = bracket > 0 ? title[1..bracket] : title.Split((char[]?)null, 2)[0];
        return token.Equals("Unreleased", StringComparison.OrdinalIgnoreCase) || SemanticVersion.TryParse(token, out _)
            ? token : null;
    }

    private static string? FenceMarker(string line)
    {
        if (!line.StartsWith("```", StringComparison.Ordinal) && !line.StartsWith("~~~", StringComparison.Ordinal)) return null;
        int length = 3;
        while (length < line.Length && line[length] == line[0]) length++;
        return line[..length];
    }

    // In the two-column highlights, a long single paragraph can fill the whole viewport.
    // Use its first sentence as the summary without cutting through a link or styled span.
    private static void SplitHighlight(List<IReadOnlyList<AboutReleaseNoteSpan>> paragraphs)
    {
        if (paragraphs.Count != 1) return;
        var spans = paragraphs[0];
        for (int i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.Style != AboutReleaseNoteStyle.Plain || span.Link != null) continue;
            int stop = span.Text.IndexOf(". ", StringComparison.Ordinal);
            if (stop < 0) continue;
            var summary = spans.Take(i).ToList();
            summary.Add(span with { Text = span.Text[..(stop + 1)] });
            var detail = spans.Skip(i + 1).ToList();
            if (stop + 2 < span.Text.Length)
                detail.Insert(0, span with { Text = span.Text[(stop + 2)..] });
            if (detail.Count == 0) return;
            paragraphs[0] = summary;
            paragraphs.Add(detail);
            return;
        }
    }

    // In a known section, the opening bold label is the entry title. The first
    // paragraph is its summary and subsequent paragraphs belong to the disclosure.
    private static AboutReleaseNoteSection ParseSection(string? heading, List<string> lines, Uri linkBase)
    {
        AboutReleaseNoteSection PlainSection()
        {
            string text = string.Join('\n', lines).Trim('\n', '\r');
            string? plainHeading = heading;
            if (heading?.Contains("](", StringComparison.Ordinal) == true)
            {
                text = $"### {heading}\n{text}";
                plainHeading = null;
            }
            return new(plainHeading, text.Length == 0 ? [] : [new(null, ParseInline(text, linkBase, formatText: false), [], false)],
                IsPlainText: true);
        }

        if (HeadingKey(heading) == null) return PlainSection();

        List<AboutReleaseNoteEntry> entries = new();
        List<IReadOnlyList<AboutReleaseNoteSpan>> paragraphs = new();
        StringBuilder paragraph = new();
        string? title = null;
        bool inItem = false;

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            paragraphs.Add(ParseInline(paragraph.ToString(), linkBase));
            paragraph.Clear();
        }

        void FlushEntry()
        {
            FlushParagraph();
            if (heading == "Highlights" && title != null) SplitHighlight(paragraphs);
            if (inItem)
                entries.Add(new(title, paragraphs.FirstOrDefault() ?? [], paragraphs.Skip(1).ToArray(), true));
            paragraphs.Clear();
            title = null;
        }

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushEntry();
                inItem = true;
                string label = line[2..].Trim();
                if (label.Length > 4 && label.StartsWith("**", StringComparison.Ordinal)
                    && label.IndexOf("**", 2, StringComparison.Ordinal) == label.Length - 2)
                {
                    title = label[2..^2];
                    if (title.Contains("](", StringComparison.Ordinal)) return PlainSection();
                }
                else
                    paragraph.Append(label);
                continue;
            }

            if (!inItem || !char.IsWhiteSpace(line[0]) || FenceMarker(trimmed) != null)
                return PlainSection();
            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }

        FlushEntry();
        return new(heading, entries);
    }

    private static IReadOnlyList<AboutReleaseNoteSpan> ParseInline(string text, Uri linkBase, bool formatText = true)
    {
        List<AboutReleaseNoteSpan> spans = new();
        int plainStart = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int codeEnd = formatText && text[i] == '`' ? text.IndexOf('`', i + 1) : -1;
            int boldEnd = formatText && text.AsSpan(i).StartsWith("**", StringComparison.Ordinal)
                ? text.IndexOf("**", i + 2, StringComparison.Ordinal) : -1;
            if (codeEnd > i + 1)
            {
                AddPlain(i);
                spans.Add(new(text[(i + 1)..codeEnd], AboutReleaseNoteStyle.Code));
                i = codeEnd;
                plainStart = i + 1;
            }
            else if (text[i] == '[' && TryReadLink(text, i, out int labelEnd, out int targetEnd))
            {
                AddPlain(i);
                string label = string.Concat(ParseInline(text[(i + 1)..labelEnd], linkBase).Select(span => span.Text));
                Uri? uri = ResolveLink(linkBase, text[(labelEnd + 2)..targetEnd]);
                spans.Add(new(label, AboutReleaseNoteStyle.Plain, uri));
                i = targetEnd;
                plainStart = i + 1;
            }
            else if (boldEnd > i + 2)
            {
                AddPlain(i);
                spans.AddRange(ParseInline(text[(i + 2)..boldEnd], linkBase)
                    .Select(span => span.Style == AboutReleaseNoteStyle.Plain ? span with { Style = AboutReleaseNoteStyle.Bold } : span));
                i = boldEnd + 1;
                plainStart = i + 1;
            }
        }
        AddPlain(text.Length);
        return spans;

        void AddPlain(int end)
        {
            if (end > plainStart) spans.Add(new(text[plainStart..end], AboutReleaseNoteStyle.Plain));
        }
    }

    private static bool TryReadLink(string text, int start, out int labelEnd, out int targetEnd)
    {
        labelEnd = text.IndexOfAny([']', '[', '\r', '\n'], start + 1);
        targetEnd = -1;
        if (labelEnd <= start + 1 || labelEnd + 1 >= text.Length || text[labelEnd] != ']' || text[labelEnd + 1] != '(') return false;

        int depth = 1;
        for (int i = labelEnd + 2; i < text.Length && text[i] != '\n'; i++)
        {
            if (text[i] == '(') depth++;
            if (text[i] == ')' && --depth == 0)
            {
                targetEnd = i;
                return i > labelEnd + 2;
            }
        }
        return false;
    }

    private static Uri? ResolveLink(Uri linkBase, string target)
    {
        target = target.Trim();
        if (target.StartsWith('<') && target.EndsWith('>')) target = target[1..^1];
        if (Uri.TryCreate(target, UriKind.Absolute, out Uri? absolute) && !target.StartsWith('/'))
            return absolute.Scheme is "https" or "http" ? absolute : null;
        if (target.Length == 0 || target.StartsWith("//", StringComparison.Ordinal) || target.Contains('\\')) return null;

        // The changelog lives at the repository root. Normalize the file and fragment there before adding the revision.
        Uri repositoryRoot = new("https://github.com/");
        if (!Uri.TryCreate(repositoryRoot, target, out Uri? relative) || relative.Host != repositoryRoot.Host) return null;
        string destination = target.StartsWith('#') || target.StartsWith('?') ? target
            : relative.PathAndQuery.TrimStart('/') + relative.Fragment;
        return Uri.TryCreate(linkBase, destination, out Uri? uri) ? uri : null;
    }
}
