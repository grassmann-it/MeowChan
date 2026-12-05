using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using MeowChan.PluginSdk;

namespace MeowChan.PluginProtocol;

internal static class ProtocolVersion
{
    public const int Major = 1;
    public const int MaximumFrameBytes = 16 * 1024 * 1024;
    internal const string TaggerBatch = "tagger.batch";
    internal const string VerifiedAssemblyLoad = "verified-assembly-load";
    internal const string MultiplexedSlots = "multiplexed-slots";
    internal const string UnloadOperation = "unload";
    public static readonly string[] Operations = ["describe", "catalog", "thread", "booru.search", "booru.post", "filter", "settings", "http", "image", "cancel"];
    internal static readonly string[] SupportedOperations = [.. Operations, TaggerBatch, VerifiedAssemblyLoad, MultiplexedSlots, UnloadOperation];
}

internal sealed record WireEnvelope(int Version, string Direction, string Operation, string RequestId,
    string WorkerInstance, string BuildRevision, string ConfigurationRevision,
    string? ResourceId, long? Generation, string? RuleRevision, string? GrantRevision,
    string? ParentRequestId, JsonElement Payload)
{
    internal WireEnvelope<TPayload> WithPayload<TPayload>(string direction, TPayload payload) =>
        new(Version, direction, Operation, RequestId, WorkerInstance, BuildRevision, ConfigurationRevision,
            ResourceId, Generation, RuleRevision, GrantRevision, ParentRequestId, payload);
}

internal sealed record WireEnvelope<TPayload>(int Version, string Direction, string Operation, string RequestId,
    string WorkerInstance, string BuildRevision, string ConfigurationRevision,
    string? ResourceId, long? Generation, string? RuleRevision, string? GrantRevision,
    string? ParentRequestId, TPayload Payload);

internal sealed record HelloRequest(string[] RequiredOperations);
internal sealed record HelloResponse(string[] Operations);
internal sealed record InitializeRequest(string AssemblyPath, Dictionary<string, string> ResourcePaths,
    PluginConfiguration Configuration, bool ValidateConfiguration = true, string? RequiredAssemblySha256 = null);
internal sealed record UnloadSlotRequest;
internal sealed record UnloadSlotResponse(bool Unloaded);
internal sealed record WireFailure(string Code, string Message);
internal sealed record ImageReadRequest(string AssetToken, long Offset, int Count);

internal static class WireJson
{
    // Frame size only: SdkJson bytes elsewhere are hashed and compared, so they keep the default escaping.
    // Reading does not depend on the escape form; plugins are trusted code and frames are never HTML.
    public static readonly JsonSerializerOptions Options = CreateOptions();
    public static readonly JsonElement NullElement = CreateNullElement();
    private static JsonSerializerOptions CreateOptions()
    {
        JsonSerializerOptions options = SdkJson.CreateOptions();
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        return options;
    }
    private static JsonElement CreateNullElement()
    {
        using JsonDocument document = JsonDocument.Parse("null");
        return document.RootElement.Clone();
    }
    public static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value, Options);
    public static T Read<T>(JsonElement value) => value.Deserialize<T>(Options)
        ?? throw new JsonException("A protocol payload must not be null.");

    public static int PayloadSizeHint<T>(T value) => value switch
    {
        HostHttpResponse { Body.Length: > 0 } response => Base64Hint(response.Body.Length, 1024),
        ImageAssetChunk { Bytes.Length: > 0 } chunk => Base64Hint(chunk.Bytes.Length, 512),
        _ => 0
    };

    private static int Base64Hint(int byteLength, int overhead)
    {
        long estimated = ((long)byteLength + 2) / 3 * 4 + overhead;
        return (int)Math.Min(estimated, ProtocolVersion.MaximumFrameBytes);
    }
}
