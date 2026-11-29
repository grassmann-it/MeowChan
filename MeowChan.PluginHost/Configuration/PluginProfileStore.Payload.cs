using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration;

public sealed partial class PluginProfileStore
{
    private static readonly JsonSerializerOptions PayloadJsonOptions = CreatePayloadJsonOptions();

    private static JsonSerializerOptions CreatePayloadJsonOptions()
    {
        JsonSerializerOptions options = SdkJson.CreateOptions();
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Type != typeof(PluginDescription)) return;
            JsonPropertyInfo status = type.Properties.Single(property => property.Name == "declarationStatus");
            Action<object, object?> setStatus = status.Set!;
            // 1.1.3 ignores the taggers member and accepts a declaration with no sources or
            // filters only as Blocked. Keep that representation at the store boundary.
            status.Get = value => value is PluginDescription description && IsTaggerOnly(description)
                ? PluginDeclarationStatus.Blocked : ((PluginDescription)value).DeclarationStatus;
            type.OnDeserialized = value =>
            {
                if (value is PluginDescription { DeclarationStatus: PluginDeclarationStatus.Blocked } description && IsTaggerOnly(description))
                    setStatus(value, PluginDeclarationStatus.Available);
            };
        });
        options.TypeInfoResolver = resolver;
        return options;
    }

    private static bool IsTaggerOnly(PluginDescription description) =>
        description is { Sources.Count: 0, Filters.Count: 0, Taggers.Count: > 0 };

    private static T ReadPayload<T>(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > SdkLimits.MaximumMetadataBytes * 2)
            throw new JsonException("The plugin profile payload exceeded its byte limit.");
        return JsonSerializer.Deserialize<T>(bytes, PayloadJsonOptions) ?? throw new JsonException("Null plugin profile payload.");
    }
}
