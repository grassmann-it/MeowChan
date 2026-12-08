using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace MeowChan.Desktop.Warmstart;

/// <summary>The payload is one UTF-8 JSON value. Its original bytes are hashed and stored inline.</summary>
internal static class WarmstartEnvelope
{
    internal const int Format = 1;
    internal const int MaximumHeaderBytes = 4096;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 4,
    };
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonReaderOptions PayloadOptions = new() { MaxDepth = 64 };
    internal static ReadOnlySpan<byte> Start => "{\"header\":"u8;
    internal static ReadOnlySpan<byte> Separator => ",\"payload\":"u8;
    internal static ReadOnlySpan<byte> End => "}"u8;

    internal static int Overhead => Start.Length + Separator.Length + End.Length;
    internal static byte[] Encode(WarmstartHeader header) => JsonSerializer.SerializeToUtf8Bytes(header, Json);

    internal static WarmstartHeader Decode(ReadOnlySpan<byte> bytes, out int payloadOffset)
    {
        if (!bytes.StartsWith(Start)) throw new JsonException();
        ReadOnlySpan<byte> header = bytes[Start.Length..];
        var reader = new Utf8JsonReader(header[..Math.Min(header.Length, MaximumHeaderBytes)],
            isFinalBlock: false, state: default);
        WarmstartHeader result = JsonSerializer.Deserialize<WarmstartHeader>(ref reader, Json) ?? throw new JsonException();
        int headerLength = (int)reader.BytesConsumed;
        if (!header[headerLength..].StartsWith(Separator))
            throw new JsonException();
        payloadOffset = Start.Length + headerLength + Separator.Length;
        if (result.CapturedAtUtc == default || result.CapturedAtUtc.Offset != TimeSpan.Zero
            || !ValidMetadata(result.AppVersion) || !ValidMetadata(result.SourceRevision))
            throw new JsonException();
        return result;
    }

    internal static bool ValidMetadata(string? value) => value is { Length: > 0 and <= 128 }
        && !value.AsSpan().ContainsAnyInRange('\0', '\u001f');

    internal static string Hash(ReadOnlySpan<byte> payload)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(payload, digest);
        return Convert.ToHexString(digest);
    }

    internal static bool MatchesHash(ReadOnlySpan<byte> payload, string? hash)
    {
        Span<byte> expected = stackalloc byte[32];
        if (hash?.Length != 64 || Convert.FromHexString(hash, expected, out _, out int count) != System.Buffers.OperationStatus.Done
            || count != expected.Length)
            return false;
        Span<byte> actual = stackalloc byte[32];
        SHA256.HashData(payload, actual);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    internal static void ValidatePayload(ReadOnlySpan<byte> payload, CancellationToken token)
    {
        try { StrictUtf8.GetCharCount(payload); }
        catch (DecoderFallbackException error) { throw new JsonException("Invalid UTF-8 payload.", error); }
        var reader = new Utf8JsonReader(payload, PayloadOptions);
        if (!reader.Read() || reader.TokenType == JsonTokenType.Null) throw new JsonException();
        int tokens = 0;
        while (reader.Read())
        {
            if (++tokens % 256 == 0) token.ThrowIfCancellationRequested();
        }
        token.ThrowIfCancellationRequested();
    }
}
