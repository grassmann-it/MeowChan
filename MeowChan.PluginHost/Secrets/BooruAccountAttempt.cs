using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace MeowChan.PluginHost.Secrets;

/// <summary>A bounded response and ephemeral material used to reject echoes before publication.</summary>
internal sealed class BooruAccountAttempt(HttpResponseMessage response, BooruCredentials? credentials) : IDisposable
{
    internal HttpResponseMessage Response { get; } = response;
    internal bool IsAuthenticated => credentials is not null;

    internal bool ContainsCredential(ReadOnlySpan<byte> bytes) => credentials?.Matches(bytes) == true;

    internal bool ContainsCredential(string? value) => ContainsCredential(value, includeUserId: true);

    private bool ContainsCredential(string? value, bool includeUserId)
    {
        if (value is null || credentials is null) return false;
        return Match(value) || Match(Uri.UnescapeDataString(value.Replace('+', ' ')));

        bool Match(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            try { return credentials.Matches(bytes, includeUserId); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }

    internal bool IsBodySafe(ReadOnlySpan<byte> body, bool gelbooruDapi = false)
    {
        if (credentials is null || body.IsEmpty) return true;
        // The key must be checked against the entire body, even when it is itself a number.
        // For Gelbooru DAPI the account ID is checked per JSON token so post numbers can coincide with it.
        if (credentials.Matches(body, includeUserId: !gelbooruDapi) || !Utf8.IsValid(body)) return false;

        if (body.StartsWith("\uFEFF"u8)) body = body[3..];
        Utf8JsonReader reader = new(body);
        GelbooruFields fields = default;
        try
        {
            while (reader.Read())
            {
                GelbooruField field = gelbooruDapi ? fields.Read(ref reader) : GelbooruField.Other;
                if (reader.TokenType == JsonTokenType.Number)
                {
                    bool ordinaryInteger = field == GelbooruField.Integer && reader.TryGetInt64(out _);
                    if (credentials.Matches(reader.ValueSpan, includeUserId: !ordinaryInteger)) return false;
                    continue;
                }
                if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName)) continue;
                if (field is GelbooruField.Integer or GelbooruField.Tags
                    || reader.ValueSpan.IndexOfAny((byte)'%', (byte)'+', (byte)'\\') >= 0 || reader.ValueIsEscaped)
                {
                    string value = reader.GetString()!;
                    bool ordinaryInteger = field == GelbooruField.Integer && IsIntegerText(value);
                    if (ContainsCredential(value, includeUserId: !ordinaryInteger)) return false;
                    // Gelbooru's tag parser decodes HTML character references before publishing the tags.
                    if (field == GelbooruField.Tags && value.Contains('&') && value.Contains(';')
                        && ContainsCredential(WebUtility.HtmlDecode(value))) return false;
                }
                else if (credentials.Matches(reader.ValueSpan)) return false;
            }
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
        return reader.TokenType != JsonTokenType.None;
    }

    private static bool IsIntegerText(string value)
    {
        ReadOnlySpan<char> digits = value.AsSpan().Trim();
        if (!digits.IsEmpty && digits[0] == '-') digits = digits[1..];
        return !digits.IsEmpty && digits.IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private enum GelbooruField { Other, Envelope, PostList, Post, Attributes, Integer, Tags }

    // DAPI accepts a bare array, a wrapped post array, or a single post object in the wrapper.
    // Only direct fields of those posts and the root's @attributes object have numeric meaning here.
    private struct GelbooruFields
    {
        private GelbooruField _root;
        private GelbooruField _child;
        private GelbooruField _grandchild;
        private GelbooruField _nextValue;

        internal GelbooruField Read(ref Utf8JsonReader reader)
        {
            GelbooruField value = _nextValue;
            _nextValue = GelbooruField.Other;
            int depth = reader.CurrentDepth;
            if (reader.TokenType == JsonTokenType.PropertyName)
                _nextValue = Property(depth switch { 1 => _root, 2 => _child, 3 => _grandchild, _ => GelbooruField.Other }, ref reader);

            if (reader.TokenType == JsonTokenType.StartArray)
            {
                if (depth == 0) _root = GelbooruField.PostList;
                if (depth == 1) _child = value == GelbooruField.PostList ? GelbooruField.PostList : GelbooruField.Other;
                if (depth == 2) _grandchild = GelbooruField.Other;
            }
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                if (depth == 0) _root = GelbooruField.Envelope;
                if (depth == 1) _child = _root == GelbooruField.PostList || value == GelbooruField.PostList
                    ? GelbooruField.Post : value;
                if (depth == 2) _grandchild = _child == GelbooruField.PostList ? GelbooruField.Post : GelbooruField.Other;
            }
            return value;
        }

        private static GelbooruField Property(GelbooruField container, ref Utf8JsonReader reader) => container switch
        {
            GelbooruField.Envelope => reader.GetString() switch
            {
                "post" => GelbooruField.PostList,
                "@attributes" => GelbooruField.Attributes,
                _ => GelbooruField.Other
            },
            GelbooruField.Attributes when reader.GetString() is "count" or "limit" or "offset" => GelbooruField.Integer,
            GelbooruField.Post => reader.GetString() switch
            {
                "id" or "width" or "height" or "score" or "created_at" or "change" or "directory" or "parent_id"
                    or "sample_width" or "sample_height" or "creator_id" or "preview_width" or "preview_height" => GelbooruField.Integer,
                "tags" => GelbooruField.Tags,
                _ => GelbooruField.Other
            },
            _ => GelbooruField.Other
        };
    }

    internal bool IsDanbooruProfile(byte[] body)
    {
        if (credentials?.Login is not string login) return false;
        try
        {
            using JsonDocument json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
                && id.TryGetInt64(out long number) && number > 0
                && json.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && string.Equals(name.GetString(), login, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    public void Dispose()
    {
        try { Response.Dispose(); }
        finally { credentials?.Dispose(); }
    }
}
