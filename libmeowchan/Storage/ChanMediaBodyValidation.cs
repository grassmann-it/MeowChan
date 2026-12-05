namespace MeowChan.Storage;

using System;
using System.IO;
using System.Text;

/// <summary>Sniffs the logical start of a Chan download, not the start of its latest HTTP response.</summary>
internal sealed class ChanMediaBodyValidation(bool expectBinaryWithHtmlHeader, long? rangeValidatedLength)
{
    private readonly byte[] _start = new byte[512];
    private int _length;
    private bool _accepted;

    internal void AppendPrefix(ReadOnlySpan<byte> bytes)
    {
        int copy = Math.Min(bytes.Length, _start.Length - _length);
        bytes[..copy].CopyTo(_start.AsSpan(_length));
        _length += copy;
    }

    internal void ValidateRead(ReadOnlySpan<byte> bytes, bool endOfStream)
    {
        if (_accepted) return;
        AppendPrefix(bytes);
        ReadOnlySpan<byte> start = _start.AsSpan(0, _length);
        if (MediaMimeValidation.HasKnownMediaSignature(start))
        {
            _accepted = true;
            return;
        }

        // A short read of a range-validated object is still a retryable transport
        // failure. Let the store diagnose it before passing judgment on a short prefix.
        if (_length < _start.Length && (!endOfStream || rangeValidatedLength is long length && _length < length)) return;
        // Unknown attachments are not subject to a closed format allowlist. Retain the
        // old HTML-header guard for known binary extensions only when magic is absent.
        if (start.IsEmpty || StartsWithHtml(start) || expectBinaryWithHtmlHeader)
            throw new InvalidDataException();
        _accepted = true;
    }

    private static bool StartsWithHtml(ReadOnlySpan<byte> start)
    {
        Encoding encoding = start is [0xff, 0xfe, ..] ? Encoding.Unicode
            : start is [0xfe, 0xff, ..] ? Encoding.BigEndianUnicode : Encoding.UTF8;
        ReadOnlySpan<char> text = encoding.GetString(start).AsSpan();
        if (!text.IsEmpty && text[0] == '\ufeff') text = text[1..];
        text = text.TrimStart();
        if (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            int end = text.IndexOf("?>", StringComparison.Ordinal);
            if (end < 0) return false;
            text = text[(end + 2)..].TrimStart();
        }
        while (text.StartsWith("<!--", StringComparison.Ordinal))
        {
            int end = text.IndexOf("-->", StringComparison.Ordinal);
            if (end < 0) return false;
            text = text[(end + 3)..].TrimStart();
        }
        if (text.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase)
            && text.Length > 9 && char.IsWhiteSpace(text[9]))
            return StartsWithTag(text[9..].TrimStart(), "html");
        return StartsWithTag(text, "<html") || StartsWithTag(text, "<head")
            || StartsWithTag(text, "<body") || StartsWithTag(text, "<title")
            || StartsWithTag(text, "<h1") || StartsWithTag(text, "<meta");
    }

    private static bool StartsWithTag(ReadOnlySpan<char> text, string name)
        => text.StartsWith(name, StringComparison.OrdinalIgnoreCase) && text.Length > name.Length
            && (text[name.Length] is '>' or '/' || char.IsWhiteSpace(text[name.Length]));
}
