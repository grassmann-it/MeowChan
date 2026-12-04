using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialSources.Philomena;

public sealed class PhilomenaPlugin : IBooruSourcePlugin
{
    private static readonly SettingsSchema EmptySettings = new("1", []);
    private static readonly SourceDescription Source = new(DerpibooruRules.SourceId, "Derpibooru",
        new Uri("https://" + DerpibooruRules.Host + "/"),
        SourceCapabilities.PostSearch | SourceCapabilities.Previews | SourceCapabilities.OriginalMedia, [],
        [new(DerpibooruRules.Host, HttpHostPurpose.Metadata),
         new(DerpibooruRules.MediaHost, HttpHostPurpose.PreviewMedia | HttpHostPurpose.OriginalMedia)],
        EmptySettings, PostOrderKind.StableOrdinal)
    {
        BooruProfile = new(
            [new(BooruEndpointKind.Search, DerpibooruRules.SearchEndpoint,
                [new("q", BooruParameterKind.TagQuery), new("page", BooruParameterKind.PageNumber, Required: true),
                 new("per_page", BooruParameterKind.Limit), new("sf", BooruParameterKind.Fixed, FixedValue: "id"),
                 new("sd", BooruParameterKind.Fixed, FixedValue: "desc")]),
             new(BooruEndpointKind.Post, DerpibooruRules.PostEndpoint + "{post}", [])],
            new(DerpibooruRules.MaximumTerms, DerpibooruRules.RatingTags),
            [BooruTagCategory.Artist],
            [BooruRating.General, BooruRating.Sensitive, BooruRating.Questionable, BooruRating.Explicit],
            DerpibooruRules.MaximumPage, DerpibooruRules.MaximumLimit),
        Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Query,
            [new("api_key", BooruAccountFieldKind.ApiKey, "API key", true, DerpibooruRules.AccountQueryParameter, new Dictionary<string, string>
            {
                ["de"] = "API-Schlüssel", ["cs"] = "Klíč API", ["es"] = "Clave de API", ["fr"] = "Clé API",
                ["it"] = "Chiave API", ["ja"] = "API キー", ["ko"] = "API 키", ["pl"] = "Klucz API",
                ["pt-BR"] = "Chave de API", ["ru"] = "Ключ API", ["zh-Hans"] = "API 密钥"
            })], BooruAccountOperations.Search | BooruAccountOperations.ReadPost,
            new Uri("https://derpibooru.org/registrations/edit"))
    };

    private static readonly PluginDescription Description = new(DerpibooruRules.PluginId, "Philomena (Derpibooru)",
        "1.0.0", SdkContract.Version, "Official read-only source for Derpibooru.",
        [Source], [], EmptySettings,
        [new("access", "Derpibooru access", InformationKind.Text,
            "Guest requests use Derpibooru's default filter. An approved API key uses the account filter. MeowChan also applies its local content settings.",
            SourceId: DerpibooruRules.SourceId),
         new("media", "Derpibooru media", InformationKind.Text,
            "Derpibooru reports the served file size and SHA-512. MeowChan's original queue requires a provider MD5. Search uses numbered pages.",
            SourceId: DerpibooruRules.SourceId)],
        Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/derpibooru/philomena/blob/master/openapi.yaml"));

    public PluginDescription Describe() => Description;

    public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        string? query = DerpibooruRules.ToWireQuery(request?.Query);
        if (request is null || query is null || SdkValidation.ValidateBooruSearchRequest(request, Source).Count != 0
            || request.Page > DerpibooruRules.MaximumPage || request.Limit > DerpibooruRules.MaximumLimit)
            return new BooruSearchFailure(request?.SourceId ?? string.Empty, InvalidRequest());

        string path = DerpibooruRules.SearchEndpoint + "?q=" + Uri.EscapeDataString(query) + "&page="
            + request.Page.ToString(CultureInfo.InvariantCulture) + "&per_page="
            + request.Limit.ToString(CultureInfo.InvariantCulture) + "&sf=id&sd=desc";
        HostHttpResult result = await SendAsync(context, path, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred wait)
            return new BooruSearchDeferred(request.SourceId, wait.RetryAt, wait.ReasonCode, wait.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruSearchFailure(request.SourceId, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        if (response.StatusCode != 200) return new BooruSearchFailure(request.SourceId, Status(response.StatusCode));
        try
        {
            using JsonDocument document = Parse(response);
            JsonElement root = PhilomenaPost.UniqueObject(document.RootElement);
            JsonElement items = root.GetProperty("images");
            JsonElement count = root.GetProperty("total");
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > request.Limit
                || count.ValueKind != JsonValueKind.Number || !count.TryGetInt64(out long total) || total < items.GetArrayLength())
                throw new JsonException();
            List<BooruPost> posts = new(items.GetArrayLength());
            HashSet<BooruPostId> ids = [];
            foreach (JsonElement image in items.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                BooruPost post = PhilomenaPost.Read(image);
                if (!ids.Add(post.Id)) throw new JsonException();
                posts.Add(post);
            }
            long consumed = (long)(request.Page - 1) * request.Limit + posts.Count;
            bool isEnd = posts.Count < request.Limit || consumed >= total || request.Page == DerpibooruRules.MaximumPage;
            return new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, posts, isEnd));
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException)
        {
            return new BooruSearchFailure(request.SourceId, Malformed());
        }
    }

    public async Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        if (request?.Post is not { } id || id.SourceId != DerpibooruRules.SourceId || !DerpibooruRules.ValidId(id.PostId))
            return new BooruPostFailure(request?.Post ?? new(string.Empty, string.Empty), InvalidRequest());

        HostHttpResult result = await SendAsync(context, DerpibooruRules.PostEndpoint + id.PostId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred wait) return new BooruPostDeferred(id, wait.RetryAt, wait.ReasonCode, wait.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruPostFailure(id, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        if (response.StatusCode == 404)
            return IsConfirmedImageAbsence(response)
                ? new BooruPostNotFound(id, 404)
                : new BooruPostFailure(id, new("http-404", "Derpibooru returned HTTP 404.", 404));
        if (response.StatusCode != 200) return new BooruPostFailure(id, Status(response.StatusCode));
        try
        {
            using JsonDocument document = Parse(response);
            BooruPost post = PhilomenaPost.Read(PhilomenaPost.UniqueObject(document.RootElement).GetProperty("image"));
            return post.Id == id ? new BooruPostSnapshot(post)
                : new BooruPostFailure(id, new("wrong-post", "The response identifies another image."));
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException)
        {
            return new BooruPostFailure(id, Malformed());
        }
    }

    private static Task<HostHttpResult> SendAsync(PluginCallContext context, string path, CancellationToken token) =>
        context.Http.SendAsync(new(Source.SourceId, HostHttpMethod.Get, new Uri(Source.BaseUri, path),
            new Dictionary<string, string> { ["Accept"] = "application/json" }), token);

    private static JsonDocument Parse(HostHttpResponse response) =>
        JsonDocument.Parse(response.Body, new JsonDocumentOptions { MaxDepth = 32 });

    private static bool IsConfirmedImageAbsence(HostHttpResponse response)
    {
        if (!IsJson(response.Headers) || response.Body is not { Length: > 0 and <= SdkLimits.MaximumMetadataBytes })
            return false;
        try
        {
            using JsonDocument document = Parse(response);
            JsonElement root = PhilomenaPost.UniqueObject(document.RootElement);
            if (root.TryGetProperty("image", out _)) return false;
            if (IsNotFoundText(root, "message") || IsNotFoundText(root, "error")) return true;
            return root.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind == JsonValueKind.Object
                && IsNotFoundText(PhilomenaPost.UniqueObject(errors), "detail");
        }
        catch (JsonException) { return false; }

        static bool IsNotFoundText(JsonElement container, string property)
        {
            if (!container.TryGetProperty(property, out JsonElement value) || value.ValueKind != JsonValueKind.String)
                return false;
            string? text = value.GetString()?.Trim().TrimEnd('.');
            return string.Equals(text, "not found", StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, "image not found", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsJson(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null) return false;
        foreach ((string key, string value) in headers)
        {
            if (!string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
            int semicolon = value.IndexOf(';');
            string mediaType = (semicolon < 0 ? value : value[..semicolon]).Trim();
            return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static FailureDetail InvalidRequest() => new("invalid-request", "The request is invalid for Derpibooru.");
    private static FailureDetail Malformed() => new("malformed", "Derpibooru returned invalid image metadata.");
    private static FailureDetail Status(int status) => status is 401 or 403
        ? new("access-denied", "Derpibooru denied the request.", status)
        : new("provider-http", "Derpibooru could not serve the request.", status);
}
