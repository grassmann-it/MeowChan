using System;
using System.IO;
using System.Text;

namespace MeowChan.Desktop;

internal static class AboutReleaseNotes
{
    internal static string? ReadBundled(string version)
    {
        using Stream? stream = typeof(AboutReleaseNotes).Assembly.GetManifestResourceStream("MeowChan.CHANGELOG.md");
        if (stream == null) return null;
        using StreamReader reader = new(stream);
        return ReadSection(reader, version);
    }

    internal static string? ReadSection(TextReader reader, string version)
    {
        bool inVersion = false;
        StringBuilder text = new();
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
            if (inVersion) text.AppendLine(line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line);
        }
        string body = text.ToString().Trim();
        return body.Length == 0 ? null : body;
    }
}
