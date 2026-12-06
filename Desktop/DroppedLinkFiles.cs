using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MeowChan.Desktop;

internal enum DroppedLinkFileStatus { Links, FallbackToImport, Empty, TooLarge, Unreadable }

internal sealed record DroppedLinkFileResult(DroppedLinkFileStatus Status, string? Text = null);

/// <summary>
/// Recognizes dropped link files (.url, .webloc, .desktop, .txt) by extension without touching the file system
/// during DragOver, and reads/extracts their URLs off the UI thread up to a configurable byte limit.
/// </summary>
internal static class DroppedLinkFiles
{
    private static readonly string[] SupportedExtensions = [".url", ".webloc", ".desktop", ".txt"];

    /// <summary>
    /// Returns true when <paramref name="paths"/> is non-empty and every path has a supported link-file extension.
    /// Performs no file system checks so DragOver stays non-blocking on the UI thread.
    /// </summary>
    public static bool AreAllLinkFileCandidates(IReadOnlyList<string>? paths)
    {
        if (paths is not { Count: > 0 }) return false;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (path.EndsWith('/') || path.EndsWith('\\')) return false;
            string extension = Path.GetExtension(path);
            if (!IsSupportedExtension(extension)) return false;
        }
        return true;
    }

    /// <summary>
    /// Reads all dropped link files off the UI thread, enforcing <paramref name="maxBytes"/> per file.
    /// </summary>
    public static DroppedLinkFileResult ReadAll(IReadOnlyList<string> paths, long maxBytes)
    {
        if (paths is not { Count: > 0 }) return new(DroppedLinkFileStatus.Empty);
        if (maxBytes < 0) maxBytes = 0;

        foreach (string path in paths)
        {
            if (Directory.Exists(path))
                return new(DroppedLinkFileStatus.FallbackToImport);
        }

        var extracted = new List<string>();
        bool hadError = false;

        foreach (string path in paths)
        {
            byte[]? data;
            try
            {
                if (Directory.Exists(path))
                    return new(DroppedLinkFileStatus.FallbackToImport);

                data = ReadBounded(path, maxBytes, out bool tooLarge);
                if (tooLarge)
                    return new(DroppedLinkFileStatus.TooLarge);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                hadError = true;
                continue;
            }

            if (data == null)
            {
                hadError = true;
                continue;
            }

            string? text = ExtractLinks(Path.GetExtension(path), data);
            if (!string.IsNullOrWhiteSpace(text))
                extracted.Add(text);
        }

        if (extracted.Count > 0)
            return new(DroppedLinkFileStatus.Links, string.Join("\n", extracted));

        return hadError
            ? new(DroppedLinkFileStatus.Unreadable)
            : new(DroppedLinkFileStatus.Empty);
    }

    private static bool IsSupportedExtension(string extension)
    {
        foreach (string candidate in SupportedExtensions)
            if (string.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static byte[]? ReadBounded(string path, long maxBytes, out bool tooLarge)
    {
        tooLarge = false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        long totalRead = 0;
        while (totalRead <= maxBytes)
        {
            int toRead = (int)Math.Min(chunk.Length, (maxBytes + 1) - totalRead);
            int read = stream.Read(chunk, 0, toRead);
            if (read <= 0) break;
            buffer.Write(chunk, 0, read);
            totalRead += read;
        }
        if (totalRead > maxBytes)
        {
            tooLarge = true;
            return null;
        }
        return buffer.ToArray();
    }

    internal static string? ExtractLinks(string extension, ReadOnlySpan<byte> data)
    {
        if (string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase))
            return ParseUrlShortcut(data);
        if (string.Equals(extension, ".webloc", StringComparison.OrdinalIgnoreCase))
            return ParseWebloc(data);
        if (string.Equals(extension, ".desktop", StringComparison.OrdinalIgnoreCase))
            return ParseDesktopEntry(data);
        if (string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
            return ParseTextLinks(data);
        return null;
    }

    private static string? ParseUrlShortcut(ReadOnlySpan<byte> data)
    {
        using var reader = OpenTextReader(data);
        bool inTargetSection = true;
        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2)
            {
                string section = trimmed[1..^1].Trim();
                inTargetSection = string.Equals(section, "InternetShortcut", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inTargetSection) continue;
            int equals = trimmed.IndexOf('=');
            if (equals <= 0) continue;
            ReadOnlySpan<char> key = trimmed.AsSpan(0, equals).Trim();
            if (!key.Equals("URL", StringComparison.OrdinalIgnoreCase)) continue;
            string value = trimmed[(equals + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    private static string? ParseDesktopEntry(ReadOnlySpan<byte> data)
    {
        using var reader = OpenTextReader(data);
        bool inDesktopEntry = false;
        string? typeValue = null;
        string? urlValue = null;
        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2)
            {
                inDesktopEntry = string.Equals(trimmed, "[Desktop Entry]", StringComparison.Ordinal);
                continue;
            }
            if (!inDesktopEntry) continue;
            int equals = trimmed.IndexOf('=');
            if (equals <= 0) continue;
            ReadOnlySpan<char> key = trimmed.AsSpan(0, equals).Trim();
            string value = trimmed[(equals + 1)..].Trim();
            if (key.Equals("Type", StringComparison.OrdinalIgnoreCase))
                typeValue = value;
            else if (key.Equals("URL", StringComparison.OrdinalIgnoreCase) && urlValue == null && !string.IsNullOrWhiteSpace(value))
                urlValue = value;
        }
        if (typeValue != null && !string.Equals(typeValue, "Link", StringComparison.OrdinalIgnoreCase) && urlValue == null)
            return null;
        return urlValue;
    }

    private static string? ParseTextLinks(ReadOnlySpan<byte> data)
    {
        using var reader = OpenTextReader(data);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            lines.Add(trimmed);
        }
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    private static string? ParseWebloc(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("bplist00"u8))
            return ParseBinaryPlistUrl(data);
        return ParseXmlPlistUrl(data);
    }

    private static string? ParseXmlPlistUrl(ReadOnlySpan<byte> data)
    {
        using var reader = OpenTextReader(data);
        string text = reader.ReadToEnd();
        if (!text.AsSpan().TrimStart().StartsWith("<", StringComparison.Ordinal))
            return null;

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var stringReader = new StringReader(text);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            XDocument document = XDocument.Load(xmlReader);
            XElement? root = document.Root;
            XElement? dict = root?.Name.LocalName == "dict" ? root : root?.Element("dict");
            if (dict == null) return null;

            foreach (XElement key in dict.Elements("key"))
            {
                if (!string.Equals(key.Value, "URL", StringComparison.Ordinal))
                    continue;
                if (key.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "string" } valueElement)
                {
                    string value = valueElement.Value.Trim();
                    return string.IsNullOrWhiteSpace(value) ? null : value;
                }
            }
            return null;
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string? ParseBinaryPlistUrl(ReadOnlySpan<byte> data)
    {
        const int headerSize = 8;
        const int trailerSize = 32;
        if (data.Length < headerSize + trailerSize || !data.StartsWith("bplist00"u8))
            return null;

        int trailerOffset = data.Length - trailerSize;
        int offsetIntSize = data[trailerOffset + 6];
        int objectRefSize = data[trailerOffset + 7];
        if (offsetIntSize is < 1 or > 8 || objectRefSize is < 1 or > 8)
            return null;

        ulong numObjects = ReadBigEndianUInt(data, trailerOffset + 8, 8);
        ulong topObject = ReadBigEndianUInt(data, trailerOffset + 16, 8);
        ulong offsetTableOffset = ReadBigEndianUInt(data, trailerOffset + 24, 8);

        if (numObjects == 0 || topObject >= numObjects)
            return null;
        if (offsetTableOffset < headerSize || offsetTableOffset >= (ulong)trailerOffset)
            return null;

        ulong availableOffsetTableBytes = (ulong)trailerOffset - offsetTableOffset;
        if (numObjects > availableOffsetTableBytes / (ulong)offsetIntSize)
            return null;

        int offsetTableLimit = (int)offsetTableOffset;
        if (!TryGetObjectOffset(data, topObject, numObjects, offsetTableOffset, offsetIntSize, out int rootOffset))
            return null;

        byte rootMarker = data[rootOffset];
        if ((rootMarker >> 4) != 0xD)
            return null;

        if (!TryReadLength(data, rootOffset, rootMarker & 0x0F, offsetTableLimit, out int pairCount, out int entriesOffset))
            return null;
        if (pairCount <= 0)
            return null;

        if ((ulong)pairCount * 2 > (ulong)(offsetTableLimit - entriesOffset) / (ulong)objectRefSize)
            return null;

        for (int i = 0; i < pairCount; i++)
        {
            ulong keyRef = ReadBigEndianUInt(data, entriesOffset + i * objectRefSize, objectRefSize);
            string? key = TryReadPlistString(data, keyRef, numObjects, offsetTableOffset, offsetIntSize);
            if (!string.Equals(key, "URL", StringComparison.Ordinal))
                continue;

            ulong valueRef = ReadBigEndianUInt(data, entriesOffset + (pairCount + i) * objectRefSize, objectRefSize);
            string? url = TryReadPlistString(data, valueRef, numObjects, offsetTableOffset, offsetIntSize);
            return string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        }
        return null;
    }

    private static bool TryGetObjectOffset(ReadOnlySpan<byte> data, ulong objectRef, ulong numObjects,
        ulong offsetTableOffset, int offsetIntSize, out int objectOffset)
    {
        objectOffset = 0;
        if (objectRef >= numObjects) return false;
        ulong entryPos = offsetTableOffset + objectRef * (ulong)offsetIntSize;
        ulong rawOffset = ReadBigEndianUInt(data, (int)entryPos, offsetIntSize);
        if (rawOffset < 8 || rawOffset >= offsetTableOffset) return false;
        objectOffset = (int)rawOffset;
        return true;
    }

    private static string? TryReadPlistString(ReadOnlySpan<byte> data, ulong objectRef, ulong numObjects,
        ulong offsetTableOffset, int offsetIntSize)
    {
        if (!TryGetObjectOffset(data, objectRef, numObjects, offsetTableOffset, offsetIntSize, out int offset))
            return null;

        int limit = (int)offsetTableOffset;
        byte marker = data[offset];
        int type = marker >> 4;
        int info = marker & 0x0F;
        if (!TryReadLength(data, offset, info, limit, out int count, out int contentOffset))
            return null;

        if (type == 0x5)
        {
            if (count < 0 || count > limit - contentOffset) return null;
            return Encoding.ASCII.GetString(data.Slice(contentOffset, count));
        }
        if (type == 0x6)
        {
            if (count < 0 || (ulong)count * 2 > (ulong)(limit - contentOffset)) return null;
            return Encoding.BigEndianUnicode.GetString(data.Slice(contentOffset, count * 2));
        }
        return null;
    }

    private static bool TryReadLength(ReadOnlySpan<byte> data, int markerOffset, int info, int limit,
        out int count, out int contentOffset)
    {
        if (info < 0x0F)
        {
            count = info;
            contentOffset = markerOffset + 1;
            return contentOffset <= limit;
        }

        count = 0;
        contentOffset = 0;
        int lengthMarkerPos = markerOffset + 1;
        if (lengthMarkerPos >= limit) return false;

        byte lengthMarker = data[lengthMarkerPos];
        if ((lengthMarker & 0xF0) != 0x10) return false;

        int sizePower = lengthMarker & 0x0F;
        if (sizePower > 3) return false;

        int intBytes = 1 << sizePower;
        int intStart = lengthMarkerPos + 1;
        if (intStart > limit - intBytes) return false;

        ulong length = ReadBigEndianUInt(data, intStart, intBytes);
        if (length > int.MaxValue) return false;

        count = (int)length;
        contentOffset = intStart + intBytes;
        return contentOffset <= limit;
    }

    private static ulong ReadBigEndianUInt(ReadOnlySpan<byte> data, int offset, int length)
    {
        ulong value = 0;
        for (int i = 0; i < length; i++)
            value = (value << 8) | data[offset + i];
        return value;
    }

    private static StreamReader OpenTextReader(ReadOnlySpan<byte> data)
    {
        var stream = new MemoryStream(data.ToArray(), writable: false);
        return new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
    }
}
