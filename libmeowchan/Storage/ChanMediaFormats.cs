namespace MeowChan.Storage;

using System;
using System.Buffers.Binary;

/// <summary>Chan's format allowlist. The destination extension opts into sniffing, but does not select the signature.</summary>
internal static class ChanMediaFormats
{
    private delegate bool Signature(ReadOnlySpan<byte> start);

    // Independent of Booru's exact MIME/brand policy. Keep extensions next to the
    // signature that admits them so adding a known extension cannot leave it unsupported.
    private static readonly (string[] Extensions, Signature Matches)[] Formats =
    [
        ([".jpg", ".jpeg"], b => b is [0xff, 0xd8, 0xff, ..]),
        ([".png", ".apng"], b => b is [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..]),
        ([".gif"], b => b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)),
        ([".webp"], b => IsRiff(b, "WEBP"u8)),
        ([".avif", ".heif", ".heic", ".mp4", ".m4v", ".m4a", ".mov"], IsIsoMedia),
        ([".bmp"], b => b.Length >= 14 && b.StartsWith("BM"u8) && b[6..10].SequenceEqual("\0\0\0\0"u8)),
        ([".tif", ".tiff"], b => b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8)
            || b.StartsWith("II+\0"u8) || b.StartsWith("MM\0+"u8)),
        ([".webm", ".mkv", ".mka"], b => b is [0x1a, 0x45, 0xdf, 0xa3, ..]),
        ([".avi"], b => IsRiff(b, "AVI "u8)),
        ([".mp3"], IsMp3),
        ([".ogg", ".oga", ".ogv", ".opus"], b => b.StartsWith("OggS\0"u8)),
        ([".flac"], b => b.StartsWith("fLaC"u8)),
        ([".wav"], b => IsRiff(b, "WAVE"u8)
            || (b.Length >= 12 && b.StartsWith("RF64"u8) && b[8..12].SequenceEqual("WAVE"u8))),
        ([".pdf"], b => b.StartsWith("%PDF-"u8)),
        ([".swf"], b => b.Length >= 8 && (b.StartsWith("FWS"u8) || b.StartsWith("CWS"u8) || b.StartsWith("ZWS"u8))
            && b[3] != 0 && BinaryPrimitives.ReadUInt32LittleEndian(b[4..]) > 8 && (b[3] < 0x20 || b[7] < 0x20)),
        ([".zip"], b => b is [0x50, 0x4b, 0x03, 0x04, ..] or [0x50, 0x4b, 0x05, 0x06, ..] or [0x50, 0x4b, 0x07, 0x08, ..]),
    ];

    internal static bool IsKnownExtension(string extension)
    {
        foreach (var (extensions, _) in Formats)
            foreach (string known in extensions)
                if (string.Equals(known, extension, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static bool HasSignature(ReadOnlySpan<byte> start)
    {
        foreach (var (_, matches) in Formats)
            if (matches(start)) return true;
        return false;
    }

    private static bool IsRiff(ReadOnlySpan<byte> start, ReadOnlySpan<byte> type)
        => start.Length >= 12 && start.StartsWith("RIFF"u8) && start[8..12].SequenceEqual(type);

    private static bool IsIsoMedia(ReadOnlySpan<byte> start)
    {
        if (start.Length < 8) return false;
        ReadOnlySpan<byte> type = start[4..8];
        uint size = BinaryPrimitives.ReadUInt32BigEndian(start);
        if (type.SequenceEqual("ftyp"u8))
            return start.Length >= 12 && start[0] == 0 && size is 1 or >= 16;
        // Older QuickTime files can start with an atom instead of a file-type box.
        return (size == 8 && type.SequenceEqual("wide"u8))
            || (start[0] < 0x20 && (size is 0 or 1 or >= 8)
                && (type.SequenceEqual("moov"u8) || type.SequenceEqual("mdat"u8)));
    }

    private static bool IsMp3(ReadOnlySpan<byte> start)
        => (start.Length >= 10 && start.StartsWith("ID3"u8) && start[3] is >= 2 and <= 4 && start[4] != 0xff
            && ((start[6] | start[7] | start[8] | start[9]) & 0x80) == 0)
            || (start.Length >= 4 && start[0] == 0xff && (start[1] & 0xe6) == 0xe2
                && (start[1] & 0x18) != 0x08 && (start[2] & 0xf0) != 0xf0 && (start[2] & 0x0c) != 0x0c);
}
