using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace MeowChan.Persistence;

/// <summary>A bounded fingerprint of a selected source-text range. No archived text is copied into the bookmark.</summary>
internal sealed record PostBookmarkTextAnchor(int Start, int Length, string BodySha256, string QuoteSha256,
    ulong QuoteFingerprint, int Before, int After, string ContextSha256, bool Repeated)
{
    internal const int MaximumBodyLength = 65_536;
    private const int MaximumSelectionLength = 4_096;
    private const int ContextLength = 24;
    private const ulong FingerprintBase = 257;
    // Older unmarked and marked documents omit this proof. Their repeated
    // selections still resolve in the exact original body.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContextWasUnique { get; init; }

    internal static PostBookmarkTextAnchor? Create(string body, int start, int end)
    {
        if (start < 0 || end <= start || end > body.Length || body.Length > MaximumBodyLength
            || end - start > MaximumSelectionLength || !IsCharacterBoundary(body, start) || !IsCharacterBoundary(body, end))
            return null;
        ReadOnlySpan<char> quote = body.AsSpan(start, end - start);
        int before = Math.Min(start, ContextLength);
        int after = Math.Min(body.Length - end, ContextLength);
        int contextStart = start - before;
        int contextLength = before + quote.Length + after;
        return new(start, quote.Length, Digest(body), Digest(quote), Fingerprint(quote), before, after,
            Digest(body.AsSpan(contextStart, contextLength)), HasAnotherOccurrence(body, start, quote.Length))
        {
            ContextWasUnique = !HasAnotherOccurrence(body, contextStart, contextLength)
        };
    }

    internal int? Locate(string body)
    {
        if (body.Length > MaximumBodyLength || body.Length < Length) return null;
        if (body.Length - Start >= Length && Digest(body) == BodySha256
            && Digest(body.AsSpan(Start, Length)) == QuoteSha256)
            return Start;

        ulong power = 1;
        for (int i = 1; i < Length; i++) power = unchecked(power * FingerprintBase);
        ulong fingerprint = Fingerprint(body.AsSpan(0, Length));
        int matches = 0;
        int? quote = null, context = null;
        bool multipleContexts = false;
        int last = body.Length - Length;
        for (int start = 0; start <= last; start++)
        {
            if (fingerprint == QuoteFingerprint && IsCharacterBoundary(body, start)
                && IsCharacterBoundary(body, start + Length) && Digest(body.AsSpan(start, Length)) == QuoteSha256)
            {
                quote = start;
                matches++;
                if (ContextWasUnique && start >= Before && last - start >= After
                    && Digest(body.AsSpan(start - Before, Before + Length + After)) == ContextSha256)
                {
                    if (context.HasValue) multipleContexts = true;
                    context = start;
                }
            }
            if (start < last)
                fingerprint = unchecked((fingerprint - body[start] * power) * FingerprintBase + body[start + Length]);
        }
        // A surviving duplicate can be the other occurrence after an edit.
        if (!Repeated && matches == 1) return quote;
        return multipleContexts ? null : context;
    }

    internal void Validate()
    {
        if (Start < 0 || Length is < 1 or > MaximumSelectionLength || Start > MaximumBodyLength - Length
            || Before is < 0 or > ContextLength || Before > Start || After is < 0 or > ContextLength
            || After > MaximumBodyLength - Start - Length || !IsDigest(BodySha256)
            || !IsDigest(QuoteSha256) || !IsDigest(ContextSha256))
            throw new InvalidDataException("Invalid bookmark text anchor.");
    }

    private static bool HasAnotherOccurrence(string body, int start, int length)
    {
        ReadOnlySpan<char> selected = body.AsSpan(start, length);
        return body.AsSpan(0, start + length - 1).IndexOf(selected, StringComparison.Ordinal) >= 0
            || body.AsSpan(start + 1).IndexOf(selected, StringComparison.Ordinal) >= 0;
    }

    private static bool IsCharacterBoundary(string text, int offset)
        => offset == 0 || offset == text.Length || !char.IsLowSurrogate(text[offset]) || !char.IsHighSurrogate(text[offset - 1]);

    private static ulong Fingerprint(ReadOnlySpan<char> text)
    {
        ulong value = 0;
        foreach (char character in text) value = unchecked(value * FingerprintBase + character);
        return value;
    }

    private static string Digest(ReadOnlySpan<char> text)
    {
        // Canonical hashing uses UTF-16LE so an anchor remains stable across machine byte orders.
        if (BitConverter.IsLittleEndian) return Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text)));
        byte[] littleEndian = new byte[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(littleEndian.AsSpan(i * 2, 2), text[i]);
        return Convert.ToHexString(SHA256.HashData(littleEndian));
    }

    private static bool IsDigest(string? text)
    {
        if (text?.Length != 64) return false;
        foreach (char c in text)
            if (c is not (>= '0' and <= '9' or >= 'A' and <= 'F')) return false;
        return true;
    }
}
