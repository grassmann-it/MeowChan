using System;
using System.IO;
using System.Security.Cryptography;

namespace MeowChan.FolderSources;

/// <summary>
/// How a file of a read-only folder source (PLAN-POWER-TAGGEN §2.2, E3) is named inside the media library. A folder
/// source is no archived thread: like a manual import batch it only borrows the <see cref="ResourceId"/> shape
/// (source <c>meowchan-folder</c>, board and thread = the root id) so favorites, ratings, the media index, the gallery
/// and loose-file tags can key it. The identity is never written into the archive catalog, and nothing is ever written
/// into the user's folder: the shadow catalog lives in the profile.
/// <para>
/// Every item has a virtual media folder <c>&lt;profile&gt;/folder-sources/&lt;root&gt;/&lt;item&gt;</c> that never
/// exists on disk. Its manifest is answered from the shadow catalog (<see cref="FolderSourceManifests"/>), so every view
/// that opens manifests (thumbnails, gallery, export, revalidation) reads the user's file through the same verified path.
/// </para>
/// </summary>
internal static class FolderSourceIdentity
{
    internal const string Source = "meowchan-folder";
    /// <summary>The folder below the profile that names the virtual media folders (never created).</summary>
    internal const string VirtualFolderName = "folder-sources";
    /// <summary>Variant of every folder item: the user's file itself.</summary>
    internal const string Variant = "original";

    internal static ResourceId Thread(Guid root)
    {
        string id = Format(root);
        return new ResourceId(Source, id, id);
    }

    internal static string Format(Guid id) => id.ToString("N");

    /// <summary>Strict id syntax: 32 lowercase hex digits, never the empty GUID.</summary>
    internal static bool TryParseId(string? text, out Guid id)
    {
        id = Guid.Empty;
        return text is { Length: 32 } && IsLowerHex(text)
            && Guid.TryParseExact(text, "N", out id) && id != Guid.Empty;
    }

    internal static bool IsLowerHex(string text)
    {
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        }
        return true;
    }

    internal static bool IsFolderThread(ResourceId? thread) => TryGetRootId(thread, out _);

    internal static bool TryGetRootId(ResourceId? thread, out Guid root)
    {
        root = Guid.Empty;
        return thread is { Source: Source } && thread.Board == thread.Thread && TryParseId(thread.Board, out root);
    }

    private static ReadOnlySpan<byte> AssetIdPrefix => "meowchan-folder-item/"u8;

    /// <summary>
    /// The asset id of an item in its virtual manifest: 64 lowercase hex digits derived from the item id only, so it is
    /// known before the bytes are hashed and never names a path.
    /// </summary>
    internal static string AssetId(Guid item)
    {
        Span<char> formatted = stackalloc char[32];
        item.TryFormat(formatted, out _, "N");
        return AssetIdCore(formatted);
    }

    internal static string AssetIdFromFormatted(string formattedItemId) =>
        formattedItemId.Length == 32 ? AssetIdCore(formattedItemId.AsSpan()) : AssetId(Guid.ParseExact(formattedItemId, "N"));

    private static string AssetIdCore(ReadOnlySpan<char> formattedItemId)
    {
        Span<byte> input = stackalloc byte[21 + 32];
        AssetIdPrefix.CopyTo(input);
        for (int index = 0; index < 32; index++) input[21 + index] = (byte)formattedItemId[index];
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>The media identifier of an item.</summary>
    internal static string MediaIdentifier(Guid item) => Format(item);

    /// <summary>The requested (slot) file name of an item: its id plus the lowercase extension of the user's file.</summary>
    internal static string RequestedFileName(Guid item, string relativePath) =>
        RequestedFileNameFromFormatted(Format(item), relativePath);

    internal static string RequestedFileNameFromFormatted(string formattedItemId, string relativePath)
    {
        ReadOnlySpan<char> extension = Path.GetExtension(relativePath.AsSpan());
        if (extension.IsEmpty) return formattedItemId;
        for (int index = 0; index < extension.Length; index++)
        {
            char c = extension[index];
            if (c > 0x7F || (c is >= 'A' and <= 'Z'))
                return string.Concat(formattedItemId, extension.ToString().ToLowerInvariant());
        }
        return string.Concat(formattedItemId.AsSpan(), extension);
    }

    /// <summary>The root of all virtual item folders of a profile.</summary>
    internal static string VirtualRoot(string profileDirectory) =>
        Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileDirectory)), VirtualFolderName);

    /// <summary>The virtual media folder of one item (never created on disk).</summary>
    internal static string VirtualDirectory(string profileDirectory, Guid root, Guid item) =>
        Path.Combine(VirtualRoot(profileDirectory), Format(root), Format(item));

    /// <summary>Parses a virtual item folder of <paramref name="virtualRoot"/>; false for every other path.</summary>
    internal static bool TryParseVirtualDirectory(string virtualRoot, string? directory, out Guid root, out Guid item)
    {
        root = item = Guid.Empty;
        if (string.IsNullOrEmpty(directory)) return false;
        string prefix = virtualRoot + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!directory.StartsWith(prefix, comparison)) return false;
        string rest = directory.Substring(prefix.Length);
        string[] parts = rest.Split(Path.DirectorySeparatorChar);
        return parts.Length == 2 && TryParseId(parts[0], out root) && TryParseId(parts[1], out item);
    }

    /// <summary>The relative path as stored: forward slashes, no leading or trailing separator, no "." or ".." segment.</summary>
    internal static bool TryNormalizeRelative(string relative, out string normalized)
    {
        if (relative.Length > 0 && relative[0] != '/' && relative[0] != '\\'
            && relative[^1] != '/' && relative[^1] != '\\'
            && relative.IndexOf('\\') < 0)
        {
            normalized = relative;
            return IsValidNormalizedRelative(relative);
        }
        normalized = relative.Replace('\\', '/').Trim('/');
        return IsValidNormalizedRelative(normalized);
    }

    private static bool IsValidNormalizedRelative(string candidate)
    {
        int length = candidate.Length;
        if (length == 0 || length > FolderSourceCatalog.MaximumPathLength) return false;
        int segmentStart = 0;
        for (int index = 0; index <= length; index++)
        {
            if (index == length || candidate[index] == '/')
            {
                int segmentLength = index - segmentStart;
                if (segmentLength == 0) return false;
                if (segmentLength == 1 && candidate[segmentStart] == '.') return false;
                if (segmentLength == 2 && candidate[segmentStart] == '.' && candidate[segmentStart + 1] == '.') return false;
                segmentStart = index + 1;
            }
            else if (char.IsControl(candidate[index]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The absolute path of an item below its root folder.</summary>
    internal static string AbsolutePath(string rootPath, string relativePath) =>
        Path.Combine(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
}
