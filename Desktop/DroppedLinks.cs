using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Input;

namespace MeowChan.Desktop;

internal enum DroppedContentKind { Empty, Links, Files, FileLimit, UnreadableFiles }

/// <summary>
/// What a drag over the main window carries. <see cref="Text"/> is set only for links; <see cref="Paths"/> only for
/// files: the local paths of the dropped files and folders, in memory only (never logged or stored).
/// </summary>
internal sealed record DroppedContent(DroppedContentKind Kind, string? Text = null, int FileCount = 0)
{
    public static readonly DroppedContent Empty = new(DroppedContentKind.Empty);
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    internal bool HasCompleteFilePaths => Kind == DroppedContentKind.Files && FileCount > 0 && Paths.Count == FileCount;
}

/// <summary>
/// Chooses the dropped text that goes to the Add line's admission path. Splitting, validation
/// and per-entry feedback stay with <see cref="AddInput"/> and the host, exactly as for typed text.
/// Reads are synchronous: the platform may dispose the transfer when the drop handler returns.
/// </summary>
internal static class DroppedLinks
{
    // URL-only formats that some sources offer without plain text. Avalonia on X11 maps
    // text/uri-list to DataFormat.File and keeps only its file: entries, so browser links reach us
    // there as the text/plain or UTF8_STRING copy browsers add; other backends may expose these raw.
    private static readonly (string Identifier, Encoding Encoding, bool UriList)[] UrlFormats =
    [
        ("text/uri-list", Encoding.UTF8, true),
        ("public.url", Encoding.UTF8, false),
        ("UniformResourceLocatorW", Encoding.Unicode, false),
        ("UniformResourceLocator", Encoding.UTF8, false)
    ];
    private static readonly char[] LineSeparators = ['\r', '\n'];
    private const StringSplitOptions EntryOptions = StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries;

    public static DroppedContent Read(IDataTransfer transfer, int maximumFileRoots = int.MaxValue)
    {
        bool offersFiles = transfer.Contains(DataFormat.File);
        int offered = offersFiles ? transfer.Items.Count(item => item.Formats.Contains(DataFormat.File)) : 0;
        if (offered > maximumFileRoots)
            return new(DroppedContentKind.FileLimit);
        Uri[] items = offersFiles
            ? (transfer.TryGetFiles() ?? []).Select(item => item.Path).ToArray() : [];
        if (items.Length > maximumFileRoots) return new(DroppedContentKind.FileLimit);
        // Prefer native file items without asking the platform for text aliases (which can block on X11).
        if (items.Any(uri => !uri.IsAbsoluteUri || uri.IsFile))
            return Classify(null, items) with { FileCount = Math.Max(offered, items.Length) };
        string? text = transfer.Contains(DataFormat.Text) ? transfer.TryGetText() : null;
        if (string.IsNullOrWhiteSpace(text)) text = ReadUrlFormat(transfer);
        DroppedContent result = Classify(text, items);
        if (result.Kind == DroppedContentKind.Files)
        {
            if (result.FileCount > maximumFileRoots) return new(DroppedContentKind.FileLimit);
            if (offered > 0 && result.FileCount != offered)
                return new(DroppedContentKind.Files, FileCount: offered);
        }
        if (result.Kind == DroppedContentKind.Empty && offered > 0)
            return new(DroppedContentKind.Files, FileCount: offered);
        return result;
    }

    /// <summary>
    /// Local files or folders win over text, because file managers also offer their paths as text.
    /// Text whose every entry is a local path or file: URI counts as files too.
    /// </summary>
    public static DroppedContent Classify(string? text, IReadOnlyList<Uri> items) =>
        Classify(text, items, path => File.Exists(path) || Directory.Exists(path));

    internal static DroppedContent Classify(string? text, IReadOnlyList<Uri> items, Func<string, bool> pathExists)
    {
        Uri[] local = items.Where(uri => !uri.IsAbsoluteUri || uri.IsFile).ToArray();
        if (local.Length > 0)
            return new(DroppedContentKind.Files, FileCount: local.Length) { Paths = local.Select(LocalPath).Where(path => path != null).Select(path => path!).ToArray() };
        string[] entries = (text ?? string.Empty).Split(LineSeparators, EntryOptions)
            .SelectMany(line => SplitLine(line, pathExists))
            .ToArray();
        if (entries.Length > 0 && entries.All(entry => IsLocalPath(entry, pathExists)))
            return new(DroppedContentKind.Files, FileCount: entries.Length)
            { Paths = entries.Select(entry => Uri.TryCreate(entry, UriKind.Absolute, out Uri? uri) ? LocalPath(uri) : null).Where(path => path != null).Select(path => path!).ToArray() };
        if (!string.IsNullOrWhiteSpace(text)) return new(DroppedContentKind.Links, text);
        string[] remote = items.Select(uri => uri.AbsoluteUri).ToArray();
        return remote.Length > 0 ? new(DroppedContentKind.Links, string.Join("\n", remote)) : DroppedContent.Empty;
    }

    private static IEnumerable<string> SplitLine(string line, Func<string, bool> pathExists)
    {
        int start = 0;
        int comma = line.IndexOf(',');
        while (comma >= 0)
        {
            if (!IsUncTarget(line.AsSpan(start, comma - start)))
            {
                // A comma can belong to an existing local path or file URI. Only this
                // fallback needs the entire remainder, and it finishes processing the line.
                string remainder = line[start..];
                if (IsExistingPath(remainder, pathExists) || IsExistingFileUri(remainder, pathExists))
                    yield return remainder;
                else
                    foreach (string entry in remainder.Split(',', EntryOptions)) yield return entry;
                yield break;
            }

            // DragOver runs on the UI thread: never probe a share. For UNC targets a comma
            // stays in the name unless it introduces another explicit path or URI.
            int separator = FindUncListSeparator(line, comma, out int nextStart, out comma);
            if (separator < 0) break;
            yield return line.AsSpan(start, separator - start).TrimEnd().ToString();
            start = nextStart;
        }
        yield return line[start..];
    }

    private static int FindUncListSeparator(string line, int comma, out int nextStart, out int nextComma)
    {
        nextStart = line.Length;
        nextComma = -1;
        while (comma >= 0)
        {
            int start = comma + 1;
            nextComma = line.IndexOf(',', start);
            int end = nextComma < 0 ? line.Length : nextComma;
            // Inspect only the next fragment, not the rest of the line, even for URI syntax.
            ReadOnlySpan<char> fragment = line.AsSpan(start, end - start);
            ReadOnlySpan<char> next = fragment.TrimStart();
            if (IsWindowsDrivePath(next) || IsUncPath(next)
                || (next.Length < fragment.Length && Path.IsPathFullyQualified(next))
                || HasExplicitUriScheme(next) && Uri.TryCreate(next.ToString(), UriKind.Absolute, out Uri? uri)
                    && (!uri.IsFile || HasFileScheme(next)))
            {
                nextStart = end - next.Length;
                return comma;
            }
            comma = nextComma;
        }
        return -1;
    }

    // Avoid materializing ordinary filename fragments for Uri.TryCreate (which takes a string).
    private static bool HasExplicitUriScheme(ReadOnlySpan<char> entry) =>
        !entry.IsEmpty && char.IsAsciiLetter(entry[0]) && entry.IndexOf(':') > 0;

    /// <summary>A drop adds links but never moves them: Move could delete the source's text.</summary>
    public static DragDropEffects AcceptedEffect(DragDropEffects requested) =>
        requested.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy
        : requested.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link
        // X11 reports only the source's suggested action; answering Copy to a Move suggestion is allowed.
        : DragDropEffects.Copy;

    // .NET on Unix reads any string that starts with '/' ("/g/", "/rpt/") as an implicit file:// URI, so Uri alone cannot
    // tell a dragged board name from a path. Text counts as a local path only when it says so (a file: URI, a Windows
    // drive or UNC path) or names something that exists here.
    private static bool IsLocalPath(string entry, Func<string, bool> pathExists)
    {
        if (HasFileScheme(entry))
            return Uri.TryCreate(entry, UriKind.Absolute, out Uri? uri) && uri.IsFile;
        if (IsWindowsDrivePath(entry) || IsUncPath(entry)) return true;
        return IsExistingPath(entry, pathExists);
    }

    private static bool HasFileScheme(ReadOnlySpan<char> entry) => entry.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    private static bool IsUncTarget(ReadOnlySpan<char> entry) =>
        IsUncPath(entry)
        || HasFileScheme(entry)
        && Uri.TryCreate(entry.ToString(), UriKind.Absolute, out Uri? uri) && uri.IsFile
        && (uri.IsUnc || uri.Host.Length > 0 || LocalPath(uri) is { } path && IsUncPath(path));

    private static bool IsExistingFileUri(string entry, Func<string, bool> pathExists) =>
        HasFileScheme(entry)
        && Uri.TryCreate(entry, UriKind.Absolute, out Uri? uri) && uri.IsFile
        && LocalPath(uri) is { } path && IsExistingPath(path, pathExists);

    private static bool IsExistingPath(string entry, Func<string, bool> pathExists) =>
        !IsUncPath(entry) && Path.IsPathRooted(entry) && pathExists(entry);

    private static bool IsUncPath(ReadOnlySpan<char> entry) =>
        entry.StartsWith(@"\\", StringComparison.Ordinal)
        || OperatingSystem.IsWindows() && entry.Length >= 2 && (entry[0] is '/' or '\\') && (entry[1] is '/' or '\\');

    private static bool IsWindowsDrivePath(ReadOnlySpan<char> entry) =>
        entry.Length >= 3 && char.IsAsciiLetter(entry[0]) && entry[1] == ':' && (entry[2] == '\\' || entry[2] == '/');

    /// <summary>The local file system path of a dropped item; null when it names none (a relative or empty reference).</summary>
    private static string? LocalPath(Uri uri)
    {
        try
        {
            string? path = uri.IsAbsoluteUri ? uri.LocalPath : null;
            return !string.IsNullOrWhiteSpace(path) && System.IO.Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    private static string? ReadUrlFormat(IDataTransfer transfer)
    {
        foreach (DataFormat format in transfer.Formats)
        {
            if (format.Kind != DataFormatKind.Platform) continue;
            int index = Array.FindIndex(UrlFormats, candidate => candidate.Identifier == format.Identifier);
            if (index < 0) continue;
            string? value = format switch
            {
                DataFormat<string> text => transfer.TryGetValue(text),
                DataFormat<byte[]> bytes => transfer.TryGetValue(bytes) is { } data ? UrlFormats[index].Encoding.GetString(data) : null,
                _ => null
            };
            value = value?.TrimEnd('\0');
            // RFC 2483: one URI per line; lines starting with '#' are comments.
            if (value != null && UrlFormats[index].UriList)
                value = string.Join("\n", value.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Where(line => !line.StartsWith('#')));
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }
}
