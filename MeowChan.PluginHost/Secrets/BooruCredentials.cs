using System.Buffers;
using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.PluginHost.Secrets;

/// <summary>Credential material lives only inside the host's storage and transport paths.</summary>
internal sealed class BooruCredentials : IDisposable
{
    private readonly BooruAccountDescriptor? _descriptor;
    private readonly IReadOnlyDictionary<string, string> _values;
    private readonly List<(byte[] Bytes, bool MatchAnywhere, bool Encoded, bool UserId)> _markers = [];
    private readonly string? _basic;

    private BooruCredentials(BooruAccountDescriptor? descriptor, IReadOnlyDictionary<string, string> values,
        string? basic)
    {
        _descriptor = descriptor;
        _values = values;
        _basic = basic;
        foreach ((string id, string value) in values)
        {
            bool secret = descriptor is null ? id == "key"
                : descriptor.Fields.Any(field => field.Id == id && field.Kind == BooruAccountFieldKind.ApiKey);
            bool userId = !secret && descriptor?.Fields.Any(field => field.Id == id && field.Kind == BooruAccountFieldKind.UserId) == true;
            AddMarkers(value, secret, userId);
        }
        if (basic is not null)
        {
            AddMarkers(basic, matchAnywhere: true);
            string pair = ConvertBasic(basic);
            AddMarkers(pair, matchAnywhere: true);
        }
    }

    internal string? Login => _descriptor?.Fields.SingleOrDefault(accountField => accountField.Kind == BooruAccountFieldKind.LoginName)
        is { } login ? _values.GetValueOrDefault(login.Id) : null;

    internal static byte[] Encode(BooruAccountScope scope, BooruAccountDescriptor descriptor,
        IReadOnlyDictionary<string, string> values)
    {
        if (!Valid(descriptor, values)) throw new ArgumentException("The Booru account fields are invalid.");
        byte[] fields = JsonSerializer.SerializeToUtf8Bytes(values);
        try
        {
            if (fields.Length + BooruAccountBinding.ScopeFingerprintBytes > SecretStoreRead.MaximumBytes)
                throw new ArgumentException("The Booru account fields are too large.");
            byte[] payload = new byte[BooruAccountBinding.ScopeFingerprintBytes + fields.Length];
            scope.Fingerprint(descriptor).CopyTo(payload, 0);
            fields.CopyTo(payload, BooruAccountBinding.ScopeFingerprintBytes);
            return payload;
        }
        finally { CryptographicOperations.ZeroMemory(fields); }
    }

    internal static BooruCredentials? Open(BooruAccountDescriptor? descriptor, ReadOnlySpan<byte> payload)
    {
        if (descriptor is null)
        {
            int split = payload.IndexOf((byte)':');
            if (split <= 0 || !ValidApiKey(Encoding.UTF8.GetString(payload[(split + 1)..]))) return null;
            return new(null, new Dictionary<string, string>
            {
                ["login"] = Encoding.UTF8.GetString(payload[..split]),
                ["key"] = Encoding.ASCII.GetString(payload[(split + 1)..])
            }, Convert.ToBase64String(payload));
        }

        Dictionary<string, string>? values;
        try { values = JsonSerializer.Deserialize<Dictionary<string, string>>(payload); }
        catch (JsonException) { return null; }
        if (values is null || !Valid(descriptor, values)) return null;
        if (descriptor.Scheme == BooruAccountScheme.Query) return new(descriptor, values, null);

        string login = values[descriptor.Fields.Single(field => field.Kind == BooruAccountFieldKind.LoginName).Id];
        string key = values[descriptor.Fields.Single(field => field.Kind == BooruAccountFieldKind.ApiKey).Id];
        byte[] pair = Encoding.UTF8.GetBytes(login + ":" + key);
        try { return new(descriptor, values, Convert.ToBase64String(pair)); }
        finally { CryptographicOperations.ZeroMemory(pair); }
    }

    internal string? Basic => _basic;

    internal string AppendQuery(string target, bool hasQuery)
    {
        if (_basic is not null) return target;
        var fields = _descriptor!.Fields.Where(field => _values.ContainsKey(field.Id))
            .Select(field => field.QueryParameter + "=" + Uri.EscapeDataString(_values[field.Id]));
        return target + (hasQuery ? "&" : "?") + string.Join("&", fields);
    }

    internal void Apply(HttpRequestMessage message)
    {
        if (_basic is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Basic", _basic);
            return;
        }

        Uri uri = message.RequestUri!;
        message.RequestUri = new Uri(AppendQuery(uri.AbsoluteUri, uri.Query.Length != 0));
    }

    internal bool Matches(ReadOnlySpan<byte> bytes, bool includeUserId = true)
    {
        if (MatchesMarkers(bytes, decoded: false, includeUserId)) return true;
        while (!bytes.IsEmpty)
        {
            int start = 0;
            while (start < bytes.Length && !IsBase64Byte(bytes[start])) start++;
            bytes = bytes[start..];
            int end = 0;
            while (end < bytes.Length && IsBase64Byte(bytes[end])) end++;
            int padded = end;
            while (padded < bytes.Length && padded - end < 2 && bytes[padded] == '=') padded++;
            if (end >= 16 && MatchesEncodedText(bytes[..padded], includeUserId)) return true;
            bytes = bytes[padded..];
        }
        return false;
    }

    private static bool IsBase64Byte(byte value) => char.IsAsciiLetterOrDigit((char)value)
        || value is (byte)'+' or (byte)'/' or (byte)'-' or (byte)'_';

    private bool MatchesEncodedText(ReadOnlySpan<byte> encoded, bool includeUserId)
    {
        // A complete diagnostic may put the key at any alignment within the encoded text.
        // Convert the alphabet to Base64Url so padded and unpadded variants share a decoder.
        encoded = encoded.TrimEnd((byte)'=');
        int maximumDecoded = Base64Url.GetMaxDecodedLength(encoded.Length);
        byte[] decoded = ArrayPool<byte>.Shared.Rent(maximumDecoded);
        byte[]? normalized = null;
        try
        {
            if (encoded.IndexOfAny((byte)'+', (byte)'/') >= 0)
            {
                normalized = ArrayPool<byte>.Shared.Rent(encoded.Length);
                for (int index = 0; index < encoded.Length; index++)
                    normalized[index] = encoded[index] switch { (byte)'+' => (byte)'-', (byte)'/' => (byte)'_', _ => encoded[index] };
                encoded = normalized.AsSpan(0, encoded.Length);
            }
            return Base64Url.DecodeFromUtf8(encoded, decoded, out _, out int written) == OperationStatus.Done
                && Utf8.IsValid(decoded.AsSpan(0, written)) && MatchesMarkers(decoded.AsSpan(0, written), decoded: true, includeUserId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded.AsSpan(0, maximumDecoded));
            ArrayPool<byte>.Shared.Return(decoded);
            if (normalized is not null)
            {
                CryptographicOperations.ZeroMemory(normalized.AsSpan(0, encoded.Length));
                ArrayPool<byte>.Shared.Return(normalized);
            }
        }
    }

    private bool MatchesMarkers(ReadOnlySpan<byte> bytes, bool decoded, bool includeUserId)
    {
        foreach (var (marker, matchAnywhere, encoded, userId) in _markers)
        {
            if ((!includeUserId && userId) || (decoded && encoded)) continue;
            if (matchAnywhere ? bytes.IndexOf(marker) >= 0 : ContainsToken(bytes, marker)) return true;
        }
        return false;
    }

    private static bool ContainsToken(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> marker)
    {
        int offset = 0;
        while (bytes[offset..].IndexOf(marker) is int match && match >= 0)
        {
            int start = offset + match;
            int end = start + marker.Length;
            if ((start == 0 || !IsWordByte(bytes[start - 1])) && (end == bytes.Length || !IsWordByte(bytes[end])))
                return true;
            offset = start + 1;
        }
        return false;
    }

    private static bool IsWordByte(byte value) => value >= 128 || char.IsAsciiLetterOrDigit((char)value)
        || value is (byte)'_' or (byte)'-' or (byte)'.';

    private void AddMarkers(string value, bool matchAnywhere, bool userId = false)
    {
        Add(value);
        Add(Uri.EscapeDataString(value));
        Add(System.Net.WebUtility.UrlEncode(value));
        byte[] raw = Encoding.UTF8.GetBytes(value);
        try
        {
            string encoded = Convert.ToBase64String(raw).TrimEnd('=');
            Add(encoded, encoded: true);
            Add(encoded.Replace('+', '-').Replace('/', '_'), encoded: true);
        }
        finally { CryptographicOperations.ZeroMemory(raw); }

        void Add(string marker, bool encoded = false)
        {
            if (marker.Length != 0) _markers.Add((Encoding.UTF8.GetBytes(marker), matchAnywhere || marker.Length >= 8, encoded, userId));
        }
    }

    private static string ConvertBasic(string value)
    {
        byte[] decoded = Convert.FromBase64String(value);
        try { return Encoding.UTF8.GetString(decoded); }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    private static bool Valid(BooruAccountDescriptor descriptor, IReadOnlyDictionary<string, string> values)
    {
        if (values.Count > descriptor.Fields.Count || values.Keys.Any(id => descriptor.Fields.All(field => field.Id != id)))
            return false;
        return descriptor.Fields.All(field => values.TryGetValue(field.Id, out string? value)
            ? value is not null && Valid(field.Kind, value) : !field.Required);
    }

    private static bool Valid(BooruAccountFieldKind kind, string value) => kind switch
    {
        BooruAccountFieldKind.ApiKey => ValidApiKey(value),
        BooruAccountFieldKind.UserId => value.Length is > 0 and <= 24 && value[0] != '0' && value.All(char.IsAsciiDigit),
        BooruAccountFieldKind.LoginName => value.Length is > 0 and <= 256 && !string.IsNullOrWhiteSpace(value)
            && !value.Contains(':') && !value.Any(char.IsControl),
        _ => false
    };

    private static bool ValidApiKey(string value) =>
        value.Length is > 0 and <= 512 && value.All(character => character is >= '!' and <= '~');

    public void Dispose()
    {
        foreach (var (marker, _, _, _) in _markers) CryptographicOperations.ZeroMemory(marker);
    }
}
