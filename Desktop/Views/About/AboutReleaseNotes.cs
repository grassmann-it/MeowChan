using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MeowChan.Desktop;

internal enum AboutReleaseNoteStyle
{
    Plain,
    Bold,
    Code
}

internal readonly record struct AboutReleaseNoteSpan(string Text, AboutReleaseNoteStyle Style);

internal sealed record AboutReleaseNoteEntry(string? Title, IReadOnlyList<AboutReleaseNoteSpan> Summary,
    IReadOnlyList<IReadOnlyList<AboutReleaseNoteSpan>> Details, bool IsListItem);

internal sealed record AboutReleaseNoteSection(string? Heading, IReadOnlyList<AboutReleaseNoteEntry> Entries);

internal static class AboutReleaseNotes
{
    internal static IReadOnlyList<AboutReleaseNoteSection>? ReadBundled(string version)
    {
        using Stream? stream = typeof(AboutReleaseNotes).Assembly.GetManifestResourceStream("MeowChan.CHANGELOG.md");
        if (stream == null) return null;
        using StreamReader reader = new(stream);
        return ReadSection(reader, version);
    }

    // The changelog uses version headings, optional section headings and hyphen list items.
    // A standalone bold label on the list marker introduces a titled entry. Its first
    // indented paragraph is the summary. Further paragraphs are the expandable details.
    internal static IReadOnlyList<AboutReleaseNoteSection>? ReadSection(TextReader reader, string version)
    {
        List<AboutReleaseNoteSection> sections = new();
        List<AboutReleaseNoteEntry> entries = new();
        List<IReadOnlyList<AboutReleaseNoteSpan>> paragraphs = new();
        StringBuilder paragraph = new();
        string? heading = null;
        string? title = null;
        bool inVersion = false;
        bool isListItem = false;

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            List<AboutReleaseNoteSpan> spans = new();
            ParseInline(paragraph.ToString(), spans);
            paragraphs.Add(spans);
            paragraph.Clear();
        }

        void FlushEntry()
        {
            FlushParagraph();
            if (title != null || paragraphs.Count > 0)
                entries.Add(new(title, paragraphs.FirstOrDefault() ?? [], paragraphs.Skip(1).ToArray(), isListItem));
            paragraphs.Clear();
            title = null;
            isListItem = false;
        }

        void FlushSection()
        {
            FlushEntry();
            if (heading == null && entries.Count == 0) return;
            sections.Add(new(heading, entries));
            entries = new();
        }

        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (inVersion) break;
                string token = line[3..].TrimStart().Split(' ', 2)[0].Trim('[', ']');
                inVersion = token == version || token == "v" + version;
                continue;
            }
            if (!inVersion) continue;

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                string subheading = line[4..].Trim();
                if (subheading.Length == 0) continue;
                FlushSection();
                heading = subheading;
                continue;
            }

            string trimmed = line.Trim();
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushEntry();
                isListItem = true;
                string label = line[2..].Trim();
                if (label.Length > 4 && label.StartsWith("**", StringComparison.Ordinal)
                    && label.IndexOf("**", 2, StringComparison.Ordinal) == label.Length - 2)
                    title = label[2..^2];
                else
                    paragraph.Append(label);
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                if (title == null)
                    FlushEntry();
                continue;
            }

            // At a paragraph boundary, an unindented line belongs to the section.
            if (paragraph.Length == 0 && !char.IsWhiteSpace(line[0]))
                FlushEntry();
            if (paragraph.Length > 0)
                paragraph.Append(' ');
            paragraph.Append(trimmed);
        }

        FlushSection();
        return sections.Count == 0 ? null : sections;
    }

    private static void ParseInline(string text, List<AboutReleaseNoteSpan> spans)
    {
        StringBuilder plain = new();
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                int close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    if (plain.Length > 0)
                    {
                        AddSpan(spans, plain.ToString(), AboutReleaseNoteStyle.Plain);
                        plain.Clear();
                    }
                    AddSpan(spans, text[(i + 1)..close], AboutReleaseNoteStyle.Code);
                    i = close + 1;
                    continue;
                }
            }
            else if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                int close = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    if (plain.Length > 0)
                    {
                        AddSpan(spans, plain.ToString(), AboutReleaseNoteStyle.Plain);
                        plain.Clear();
                    }
                    AddSpan(spans, text[(i + 2)..close], AboutReleaseNoteStyle.Bold);
                    i = close + 2;
                    continue;
                }
            }

            if (text[i] == '[')
            {
                int labelEnd = text.IndexOf("](", i + 1, StringComparison.Ordinal);
                int targetEnd = labelEnd < 0 ? -1 : text.IndexOf(')', labelEnd + 2);
                if (labelEnd > i + 1 && targetEnd > labelEnd + 2)
                {
                    AddSpan(spans, plain.ToString(), AboutReleaseNoteStyle.Plain);
                    plain.Clear();
                    ParseInline(text[(i + 1)..labelEnd], spans);
                    AddSpan(spans, " (", AboutReleaseNoteStyle.Plain);
                    AddSpan(spans, text[(labelEnd + 2)..targetEnd], AboutReleaseNoteStyle.Code);
                    AddSpan(spans, ")", AboutReleaseNoteStyle.Plain);
                    i = targetEnd + 1;
                    continue;
                }
            }

            plain.Append(text[i]);
            i++;
        }

        if (plain.Length > 0)
            AddSpan(spans, plain.ToString(), AboutReleaseNoteStyle.Plain);
    }

    private static void AddSpan(List<AboutReleaseNoteSpan> spans, string text, AboutReleaseNoteStyle style)
    {
        if (text.Length == 0) return;
        if (style == AboutReleaseNoteStyle.Plain && spans.Count > 0 && spans[^1].Style == AboutReleaseNoteStyle.Plain)
        {
            spans[^1] = new AboutReleaseNoteSpan(spans[^1].Text + text, AboutReleaseNoteStyle.Plain);
            return;
        }
        spans.Add(new AboutReleaseNoteSpan(text, style));
    }
}
