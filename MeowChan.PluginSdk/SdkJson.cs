using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan.PluginSdk;

/// <summary>DTO JSON only; framing, correlation and protocol-major negotiation remain private.</summary>
public static class SdkJson
{
    // One option set per process for the SDK's own Serialize/Deserialize. It never leaves this type, so no
    // caller can change it; CreateOptions keeps returning an independent, still mutable instance.
    private static readonly JsonSerializerOptions Shared = CreateOptions();

    public static JsonSerializerOptions CreateOptions()
    {
        JsonSerializerOptions options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            MaxDepth = 64,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Shared);

    /// <summary>Deserialize and then validate against the expected request/description before use.</summary>
    public static T Deserialize<T>(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > SdkLimits.MaximumMetadataBytes * 2)
            throw new JsonException("The SDK JSON document exceeded its byte limit.");
        return JsonSerializer.Deserialize<T>(utf8Json, Shared)
            ?? throw new JsonException("An SDK document must not be null.");
    }
}
