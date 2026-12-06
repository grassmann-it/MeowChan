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

internal static class AboutReleaseNotes
{
    internal static string? ReadBundled(string version)
    {
        IReadOnlyList<AboutReleaseNoteSpan>? spans = ParseBundled(version);
        return spans == null ? null : string.Concat(spans.Select(span => span.Text));
    }

    internal static IReadOnlyList<AboutReleaseNoteSpan>? ParseBundled(string version)
    {
        using Stream? stream = typeof(AboutReleaseNotes).Assembly.GetManifestResourceStream("MeowChan.CHANGELOG.md");
        if (stream == null) return null;
        using StreamReader reader = new(stream);
        return ParseSection(reader, version);
    }

    internal static string? ReadSection(TextReader reader, string version)
    {
        IReadOnlyList<AboutReleaseNoteSpan>? spans = ParseSection(reader, version);
        return spans == null ? null : string.Concat(spans.Select(span => span.Text));
    }

    internal static IReadOnlyList<AboutReleaseNoteSpan>? ParseSection(TextReader reader, string version)
    {
        bool inVersion = false;
        List<AboutReleaseNoteSpan> spans = new();
        StringBuilder currentBlock = new();
        bool hasBlocks = false;
        bool blankPending = false;

        void FlushBlock()
        {
            if (currentBlock.Length == 0) return;
            if (hasBlocks)
                AddSpan(spans, blankPending ? "\n\n" : "\n", AboutReleaseNoteStyle.Plain);
            ParseInline(currentBlock.ToString(), spans);
            currentBlock.Clear();
            hasBlocks = true;
            blankPending = false;
        }

        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (inVersion) break;
                string heading = line[3..].TrimStart();
                string token = heading.Split(' ', 2)[0].Trim('[', ']');
                inVersion = token == version || token == "v" + version;
                continue;
            }
            if (!inVersion) continue;

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushBlock();
                if (hasBlocks) blankPending = true;
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushBlock();
                string subheading = line[4..].Trim();
                if (subheading.Length > 0)
                {
                    if (hasBlocks)
                        AddSpan(spans, blankPending ? "\n\n" : "\n", AboutReleaseNoteStyle.Plain);
                    AddSpan(spans, subheading, AboutReleaseNoteStyle.Bold);
                    hasBlocks = true;
                    blankPending = false;
                }
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushBlock();
                currentBlock.Append("• ");
                currentBlock.Append(line[2..].Trim());
                continue;
            }

            if (line.StartsWith('#'))
            {
                FlushBlock();
                currentBlock.Append(line.Trim());
                continue;
            }

            string trimmed = line.Trim();
            if (currentBlock.Length > 0)
            {
                if (currentBlock[^1] != ' ')
                    currentBlock.Append(' ');
                currentBlock.Append(trimmed);
            }
            else
            {
                currentBlock.Append(trimmed);
            }
        }

        FlushBlock();
        return spans.Count == 0 ? null : spans;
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
