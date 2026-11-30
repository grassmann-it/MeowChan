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

    internal bool ContainsCredential(string? value)
    {
        if (value is null || credentials is null) return false;
        return Match(value) || Match(Uri.UnescapeDataString(value.Replace('+', ' ')));

        bool Match(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            try { return credentials.Matches(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }

    internal bool IsBodySafe(ReadOnlySpan<byte> body)
    {
        if (credentials is null || body.IsEmpty) return true;
        if (ContainsCredential(body) || !Utf8.IsValid(body)) return false;

        if (body.StartsWith("\uFEFF"u8)) body = body[3..];
        Utf8JsonReader reader = new(body);
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Number && credentials.Matches(reader.ValueSpan)) return false;
                if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName)) continue;
                if (reader.ValueSpan.IndexOfAny((byte)'%', (byte)'+', (byte)'\\') >= 0 || reader.ValueIsEscaped)
                {
                    if (ContainsCredential(reader.GetString())) return false;
                }
                else if (credentials.Matches(reader.ValueSpan)) return false;
            }
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
        return reader.TokenType != JsonTokenType.None;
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
