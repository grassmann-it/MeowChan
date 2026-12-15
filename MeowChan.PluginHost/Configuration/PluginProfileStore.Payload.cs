using System.Text.Json;
using System.Text.Json.Serialization;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration;

public sealed partial class PluginProfileStore
{
    private static readonly JsonSerializerOptions PayloadJsonOptions = CreatePayloadJsonOptions();

    private static JsonSerializerOptions CreatePayloadJsonOptions()
    {
        JsonSerializerOptions options = SdkJson.CreateOptions();
        options.Converters.Add(new StoredPluginDescriptionConverter());
        return options;
    }

    private sealed class StoredPluginDescriptionConverter : JsonConverter<PluginDescription>
    {
        private const string LegacySdk = "1.1.0";
        private const string TaggerSdk12 = "1.2.0";
        private const string DeclaredSdkProperty = "taggerSdkVersion";
        private static readonly JsonSerializerOptions Wire = SdkJson.CreateOptions();

        private static bool IsTaggerOnly(PluginDescription description) =>
            description is { Sources.Count: 0, Filters.Count: 0, Taggers.Count: > 0 };

        public override PluginDescription Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Utf8JsonReader stored = reader;
            PluginDescription description = JsonSerializer.Deserialize<PluginDescription>(ref reader, Wire)
                ?? throw new JsonException("Missing stored plugin declaration.");
            if (description.DeclarationStatus != PluginDeclarationStatus.Blocked || !IsTaggerOnly(description))
                return description;

            if (description.SdkVersion == LegacySdk)
            {
                using JsonDocument document = JsonDocument.ParseValue(ref stored);
                if (document.RootElement.TryGetProperty(DeclaredSdkProperty, out JsonElement actual))
                {
                    if (actual.ValueKind != JsonValueKind.String || actual.GetString() != TaggerSdk12)
                        throw new JsonException("Invalid stored tagger SDK version.");
                    description = description with { SdkVersion = TaggerSdk12 };
                }
            }
            return description with { DeclarationStatus = PluginDeclarationStatus.Available };
        }

        public override void Write(Utf8JsonWriter writer, PluginDescription value, JsonSerializerOptions options)
        {
            // 1.1.3 ignores taggers and can validate the capability-free declaration only as Blocked.
            if (IsTaggerOnly(value))
            {
                value = value with { DeclarationStatus = PluginDeclarationStatus.Blocked };
                if (value.SdkVersion == TaggerSdk12)
                {
                    // Retain the actual SDK independently of the version understood by the old reader.
                    JsonElement legacy = JsonSerializer.SerializeToElement(value with { SdkVersion = LegacySdk }, Wire);
                    writer.WriteStartObject();
                    foreach (JsonProperty property in legacy.EnumerateObject()) property.WriteTo(writer);
                    writer.WriteString(DeclaredSdkProperty, TaggerSdk12);
                    writer.WriteEndObject();
                    return;
                }
            }
            JsonSerializer.Serialize(writer, value, Wire);
        }
    }

    private static T ReadPayload<T>(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > SdkLimits.MaximumMetadataBytes * 2)
            throw new JsonException("The plugin profile payload exceeded its byte limit.");
        return JsonSerializer.Deserialize<T>(bytes, PayloadJsonOptions) ?? throw new JsonException("Null plugin profile payload.");
    }
}
