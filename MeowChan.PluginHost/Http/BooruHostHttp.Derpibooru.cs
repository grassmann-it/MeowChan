using System.Text.Json;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Http;

public sealed partial class BooruHostHttp
{
    private static bool IsDerpibooruChallenge(int status, HttpResponseMessage response) =>
        status == 501 && IsHtml(response.Content.Headers.ContentType?.MediaType);

    private HostHttpResult PauseDerpibooru(SourceState state, int status, Func<bool>? isCurrent = null)
    {
        // The documented waits are provider requirements. A manual cooldown reset cannot clear them.
        DateTimeOffset until = AddSaturating(_clock.GetUtcNow(), status == 501 ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(15));
        lock (state.Gate)
        lock (_sourceAdmission?.Gate ?? state.Gate)
        {
            if (isCurrent?.Invoke() == false) return StaleSource();
            if (state.ProviderPauseUntil < until)
            {
                state.ProviderPauseUntil = until;
                state.ProviderPauseStatus = status;
            }
            return new HostHttpDeferred(state.ProviderPauseUntil, "provider-challenge", state.ProviderPauseStatus);
        }
    }

    private static async Task<bool> HasEmptyBodyAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength is long length) return length == 0;
        await using Stream stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) == 0;
    }

    private static bool IsDerpibooruAccountProof(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("filters", out JsonElement filters) && filters.ValueKind == JsonValueKind.Array
                && root.TryGetProperty("total", out JsonElement total) && total.ValueKind == JsonValueKind.Number
                && total.TryGetInt64(out long count) && count >= filters.GetArrayLength();
        }
        catch (JsonException) { return false; }
    }

    private static byte[] PublicDerpibooruResponse(byte[] body, bool search)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            // The account's votes, favorites and hidden images are private data.
            foreach (JsonProperty property in root.EnumerateObject())
                if (search ? property.Name is "images" or "total" : property.Name == "image")
                    property.WriteTo(writer);
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }
}
