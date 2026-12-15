// Fixed Gelbooru 0.2 DAPI instances with separate identities, origins and media hosts. Safebooru.org is
// anonymous. Gelbooru.com uses a host-managed account; the plugin only constructs credential-free requests.
// The host owns pacing, retries and media access.
//
// Gelbooru.com offers NO automatic watcher in 1.2.0: the operator's approval for hourly authenticated requests
// with automatic intake is still open, so the account descriptor declares Search and ReadPost only (no Watcher
// operation). The host derives from that gap that this source withholds watchers: manual search, previews,
// downloads and local findings stay, stored watchers are kept but never scheduled or checked.
//
// What this software family does NOT offer (so these sources are marked experimental):
//  - no file size: the original has an unknown size (ExpectedSize null) and is verified by MD5 only where
//    the provider supplies a usable hash. A missing or malformed hash is a missing claim, never an error;
//  - no tag categories: every tag is Unknown (no per-tag DAPI lookup is made);
//  - numbered paging uses zero-based pid. Gelbooru.com also supports an exclusive id:<N cursor.
//  - two response generations: old sites answer with a bare JSON array (and an empty body when nothing
//    matches), newer ones with {"@attributes":{limit,offset,count},"post":[...]}. Both are read.
//  - older sites list directory/image/hash and no file_url: the original and preview address are then built
//    from the site's documented layout (/images/<directory>/<image>, /thumbnails/<directory>/thumbnail_<hash>.jpg)
//    on the declared media host only, and only from strictly validated path segments.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialSources.Gelbooru02;

/// <summary>One vetted site of the family. The table is code, so adding a site is a reviewed source change.</summary>
/// <param name="SourceId">Stable lower-case identity, never reused for another site.</param>
/// <param name="MetadataHost">Exact host that serves index.php (dapi).</param>
/// <param name="MediaHosts">Exact hosts the original, sample and preview files come from.</param>
/// <param name="AliasHosts">Exact further hosts that name the same site and the same post ids (URL recognition only).</param>
/// <param name="PostUrlTemplate">Canonical post address relative to the metadata host; {post} is the decimal post id.</param>
/// <param name="Experimental">Weak data (see the file header): the source is declared SourceMaturity.Experimental.</param>
/// <param name="DefaultEnabled">The host should leave a new source of this table disabled until the user enables it.</param>
/// <param name="ContentNote">Plain statement about the content scope, shown with the source.</param>
internal sealed record Gelbooru02Instance(string SourceId, string DisplayName, string MetadataHost,
    IReadOnlyList<string> MediaHosts, IReadOnlyList<string> AliasHosts, string PostUrlTemplate, bool Experimental,
    bool DefaultEnabled, string ContentNote, bool UsesGelbooruAccount = false)
{
    internal Uri BaseUri => new($"https://{MetadataHost}/");
    internal Uri PostUrl(string postId) => new($"https://{MetadataHost}/" + PostUrlTemplate.Replace("{post}", postId, StringComparison.Ordinal));
    internal bool IsMediaHost(string host) => MediaHosts.Any(candidate => string.Equals(candidate, host, StringComparison.OrdinalIgnoreCase));
}

internal static class Gelbooru02Instances
{
    internal const string PostTemplate = "index.php?page=post&s=view&id={post}";

    internal static readonly IReadOnlyList<Gelbooru02Instance> All = new Gelbooru02Instance[]
    {
        new("safebooruorg", "Safebooru (safebooru.org)", "safebooru.org", new[] { "safebooru.org" }, Array.Empty<string>(),
            PostTemplate, Experimental: true, DefaultEnabled: false,
            ContentNote: "MeowChan checks the provider's rating before showing posts or requesting media."),
        new("gelbooru", "Gelbooru (gelbooru.com)", "gelbooru.com",
            ["img3.gelbooru.com", "img4.gelbooru.com", "simg3.gelbooru.com", "video-cdn1.gelbooru.com"], [],
            PostTemplate, Experimental: true, DefaultEnabled: false,
            ContentNote: "Gelbooru has mixed ratings. Use Settings → Sources / Accounts to approve account use for search and single posts. " +
                "Automatic watchers are not available for this source in 1.2.0.",
            UsesGelbooruAccount: true)
    };

    internal static Gelbooru02Instance? Find(string? sourceId)
        => All.FirstOrDefault(instance => string.Equals(instance.SourceId, sourceId, StringComparison.Ordinal));
}

public sealed class Gelbooru02Plugin : IBooruSourcePlugin
{
    private const string BeforeIdPrefix = "id:<";
    private static readonly SettingsSchema EmptySettings = new("1", Array.Empty<SettingDefinition>());
    private static readonly BooruQueryParameter[] DapiParameters =
    [
        new("page", BooruParameterKind.Fixed, FixedValue: "dapi"),
        new("s", BooruParameterKind.Fixed, FixedValue: "post"),
        new("q", BooruParameterKind.Fixed, FixedValue: "index"),
        new("json", BooruParameterKind.Fixed, FixedValue: "1")
    ];
    // TagCategories retains the shipped declaration for bundled migration compatibility; flat DAPI tags emit Unknown.
    private static readonly BooruSourceProfile SafebooruProfile = new(
    [
        new(BooruEndpointKind.Search, "/index.php", [.. DapiParameters,
            new("tags", BooruParameterKind.TagQuery), new("limit", BooruParameterKind.Limit),
            new("pid", BooruParameterKind.PageIndex, Required: true)]),
        new(BooruEndpointKind.Post, "/index.php", [.. DapiParameters,
            new("id", BooruParameterKind.PostId), new("limit", BooruParameterKind.Fixed, FixedValue: "1")])
    ], new(8, ["safe", "questionable", "explicit"]), [BooruTagCategory.General],
        [BooruRating.General, BooruRating.Sensitive, BooruRating.Questionable, BooruRating.Explicit], 1000, 100);
    private static readonly BooruSourceProfile GelbooruProfile = SafebooruProfile with
    {
        Query = new(8, ["general", "g", "sensitive", "s", "questionable", "q", "explicit", "e"], BeforeCursorPrefix: BeforeIdPrefix)
    };
    private static readonly BooruAccountDescriptor GelbooruAccount = new(BooruAccountAccess.Required, BooruAccountScheme.Query,
        [new("api_key", BooruAccountFieldKind.ApiKey, "API key", true, "api_key"),
            new("user_id", BooruAccountFieldKind.UserId, "User ID", true, "user_id")],
        BooruAccountOperations.Search | BooruAccountOperations.ReadPost,
        new Uri("https://gelbooru.com/index.php?page=account&s=options"));
    private static readonly PluginDescription Description = BuildDescription();

    private static PluginDescription BuildDescription()
    {
        List<SourceDescription> sources = new();
        List<InformationEntry> information = new()
        {
            new("access", "Access and tags", InformationKind.Text,
                "Safebooru.org uses anonymous access. Gelbooru.com requires an approved account. " +
                "Provider tags carry no category. Ratings and scores are provider claims."),
            new("limits", "Known limits of this software family", InformationKind.List, Items: new[]
            {
                "The DAPI omits file size. MeowChan requires size and MD5 before queuing an original.",
                "Both sources support numbered pages and single posts. Gelbooru.com also supports an exclusive post-ID cursor.",
                "A site may refuse deep pages or answer slowly; an overloaded answer is reported as a wait, not as an empty page.",
                "Gelbooru.com has no automatic watcher in 1.2.0 (the operator's approval for hourly authenticated checks is pending). Manual search, previews, downloads and local findings are unaffected."
            })
        };
        foreach (Gelbooru02Instance instance in Gelbooru02Instances.All)
        {
            // One declaration per exact host; a host that serves metadata and media merges its purposes.
            Dictionary<string, HttpHostPurpose> hosts = new(StringComparer.OrdinalIgnoreCase) { [instance.MetadataHost] = HttpHostPurpose.Metadata };
            foreach (string media in instance.MediaHosts)
                hosts[media] = hosts.GetValueOrDefault(media) | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia;
            sources.Add(new SourceDescription(instance.SourceId, instance.DisplayName, instance.BaseUri,
                SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews,
                Array.Empty<UrlRoute>(), hosts.Select(pair => new HttpHostDeclaration(pair.Key, pair.Value)).ToArray(), EmptySettings,
                instance.UsesGelbooruAccount ? PostOrderKind.DecimalPostId : PostOrderKind.StableOrdinal)
            {
                Maturity = instance.Experimental ? SourceMaturity.Experimental : SourceMaturity.Unspecified,
                BooruProfile = instance.UsesGelbooruAccount ? GelbooruProfile : SafebooruProfile,
                Account = instance.UsesGelbooruAccount ? GelbooruAccount : null
            });
            information.Add(new($"{instance.SourceId}.scope", instance.DisplayName + ": content and defaults", InformationKind.Text,
                instance.ContentNote + (instance.DefaultEnabled ? string.Empty : " A new source of this plugin starts disabled until you enable it."),
                SourceId: instance.SourceId));
        }
        return new PluginDescription("meowchan.official.gelbooru02", "Gelbooru 0.2 family", "1.1.0", SdkContract.Version,
            "Official sources for Safebooru.org and Gelbooru.com, with DAPI post search, single posts and media claims. " +
            "Experimental: the DAPI omits file size and tag categories.",
            sources, Array.Empty<FilterDescription>(), EmptySettings, information,
            Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/grassmann-it/MeowChan"));
    }

    public PluginDescription Describe() => Description;

    private static SourceDescription SourceOf(Gelbooru02Instance instance) => Description.Sources.Single(source => source.SourceId == instance.SourceId);

    public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        Gelbooru02Instance? instance = Gelbooru02Instances.Find(request?.SourceId);
        if (request is null || instance is null || SdkValidation.ValidateBooruSearchRequest(request, SourceOf(instance)).Count != 0)
            return new BooruSearchFailure(request?.SourceId ?? string.Empty, new FailureDetail("invalid-request", "The search request is not valid for this source."));
        // The DAPI uses zero-based pid. A cursor selects a new first page below its exclusive bound.
        string pid = (request.Page - 1).ToString(CultureInfo.InvariantCulture);
        string tags = request.BeforePostId is string before ? request.Query + " " + BeforeIdPrefix + before : request.Query;
        HostHttpResult result = await context.Http.SendAsync(Get(instance, new Uri(
            $"https://{instance.MetadataHost}/index.php?page=dapi&s=post&q=index&json=1&tags={Uri.EscapeDataString(tags)}&limit={request.Limit.ToString(CultureInfo.InvariantCulture)}&pid={pid}")),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruSearchDeferred(request.SourceId, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruSearchFailure(request.SourceId, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        Gelbooru02Parser.Outcome outcome = Gelbooru02Parser.Classify(response, isPostLookup: false);
        if (outcome.Deferred is not null) return new BooruSearchDeferred(request.SourceId, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.Failure is not null) return new BooruSearchFailure(request.SourceId, outcome.Failure);
        try
        {
            Gelbooru02Parser.Parsed parsed = Gelbooru02Parser.ParsePosts(instance, response.Body, request.Limit, cancellationToken);
            if (instance.UsesGelbooruAccount)
            {
                if (parsed.EmptyBody)
                    return new BooruSearchFailure(request.SourceId, new FailureDetail("empty-response", "The provider answered with an empty body.", 200));
                if (!Gelbooru02Parser.StrictlyDescending(parsed.Posts, request.BeforePostId))
                    return new BooruSearchFailure(request.SourceId, new FailureDetail("unexpected-order", "Gelbooru did not list posts in descending order below the requested bound."));

                // A wrapper count can describe a different window. Continue a full page below its lowest ID.
                bool end = parsed.Posts.Count < request.Limit;
                return new BooruSearchSnapshot(new BooruSearchPage(request.SourceId, request.Query, request.Page,
                    parsed.Posts, end, end ? null : parsed.Posts[^1].Id.PostId));
            }

            long consumed = (long)(request.Page - 1) * request.Limit + parsed.Posts.Count;
            bool isEnd = parsed.Posts.Count < request.Limit || (parsed.Count is long total && consumed >= total);
            return new BooruSearchSnapshot(new BooruSearchPage(request.SourceId, request.Query, request.Page, parsed.Posts, isEnd));
        }
        catch (Gelbooru02Parser.ResponseException exception)
        {
            return exception.Unavailable
                ? new BooruSearchDeferred(request.SourceId, Gelbooru02Parser.UnavailableRetry(), "provider-unavailable")
                : new BooruSearchFailure(request.SourceId, exception.Detail);
        }
    }

    public async Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        Gelbooru02Instance? instance = Gelbooru02Instances.Find(request?.Post?.SourceId);
        if (request?.Post is null || instance is null)
            return new BooruPostFailure(request?.Post ?? new BooruPostId(string.Empty, string.Empty), new FailureDetail("invalid-request", "The post request is not valid for this source."));
        if (!Gelbooru02Parser.ValidPostId(request.Post.PostId))
            return new BooruPostFailure(request.Post, new FailureDetail("post-id", "A post id is a positive decimal number without leading zeros."));
        // limit=1 keeps a site that ignored "id" from answering with a whole page: a different post is rejected below.
        HostHttpResult result = await context.Http.SendAsync(Get(instance, new Uri(
            $"https://{instance.MetadataHost}/index.php?page=dapi&s=post&q=index&json=1&id={request.Post.PostId}&limit=1")), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruPostDeferred(request.Post, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure)
        {
            // The host can reject an authenticated HTML 404 before making the response available to the parser.
            FailureDetail detail = failure.Failure;
            return new BooruPostFailure(request.Post, detail.HttpStatusCode == 404 ? detail with { Code = "http-404" } : detail);
        }
        HostHttpResponse response = (HostHttpResponse)result;
        Gelbooru02Parser.Outcome outcome = Gelbooru02Parser.Classify(response, isPostLookup: true);
        if (outcome.Deferred is not null) return new BooruPostDeferred(request.Post, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.Failure is not null) return new BooruPostFailure(request.Post, outcome.Failure);
        try
        {
            Gelbooru02Parser.Parsed parsed = Gelbooru02Parser.ParsePosts(instance, response.Body, 1, cancellationToken);
            // dapi answers 200 for an id it does not list. Only a well-formed empty answer (an empty array, or an
            // object without posts) is taken as absence; a bare empty body can be an overload artifact, so the host
            // keeps what it knows instead of being told the post is gone.
            if (parsed.Posts.Count == 0)
                return parsed.EmptyBody ? new BooruPostFailure(request.Post, new FailureDetail("empty-response", "The provider answered with an empty body.", 200))
                    : new BooruPostNotFound(request.Post);
            BooruPost post = parsed.Posts[0];
            return post.Id == request.Post ? new BooruPostSnapshot(post)
                : new BooruPostFailure(request.Post, new FailureDetail("wrong-post", "The response describes another post."));
        }
        catch (Gelbooru02Parser.ResponseException exception)
        {
            return exception.Unavailable
                ? new BooruPostDeferred(request.Post, Gelbooru02Parser.UnavailableRetry(), "provider-unavailable")
                : new BooruPostFailure(request.Post, exception.Detail);
        }
    }

    private static HostHttpRequest Get(Gelbooru02Instance instance, Uri url) => new(instance.SourceId, HostHttpMethod.Get, url,
        new Dictionary<string, string> { ["Accept"] = "application/json" });
}

// Passive framework-only mapping of the dapi JSON field names onto SDK booru records. A structurally malformed
// post makes the whole response malformed: nothing is dropped, truncated or repaired silently. Weak optional
// claims are the exception that defines this family: a missing or unusable hash, a zero dimension or an unreadable
// date is simply not claimed.
internal static class Gelbooru02Parser
{
    private const int MaximumTags = 4096;
    private const int DefaultThrottleSeconds = 60;
    private const int DefaultUnavailableSeconds = 5;
    private static readonly TimeSpan MaximumRetryAfter = TimeSpan.FromHours(24);

    internal sealed class ResponseException(FailureDetail detail, bool unavailable = false) : Exception("The dapi response is unusable.")
    {
        internal FailureDetail Detail { get; } = detail;
        internal bool Unavailable { get; } = unavailable;
    }

    internal sealed record Outcome(HostHttpDeferred? Deferred, FailureDetail? Failure);

    /// <param name="Count">The provider's total "count" when it gave one; absent in the bare-array generation.</param>
    /// <param name="EmptyBody">The body was empty (old sites answer so when nothing matches).</param>
    internal sealed record Parsed(IReadOnlyList<BooruPost> Posts, long? Count, bool EmptyBody);

    // Positive decimal without leading zeros, small enough to fit a 64-bit integer.
    internal static bool ValidPostId(string? id) => id is { Length: > 0 and <= 18 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    internal static bool StrictlyDescending(IReadOnlyList<BooruPost> posts, string? before)
    {
        long previous = before is null ? long.MaxValue : long.Parse(before, NumberStyles.None, CultureInfo.InvariantCulture);
        foreach (BooruPost post in posts)
        {
            long id = long.Parse(post.Id.PostId, NumberStyles.None, CultureInfo.InvariantCulture);
            if (id >= previous) return false;
            previous = id;
        }
        return true;
    }

    private static DateTimeOffset Now() => TimeProvider.System.GetUtcNow();
    internal static DateTimeOffset UnavailableRetry() => Now().AddSeconds(DefaultUnavailableSeconds);

    private static FailureDetail Failed(string code, string message, int? status = null) => new(code, message, status);
    private static ResponseException Malformed() => new(Failed("malformed", "The dapi response is not the expected post data."));

    private static readonly string[] AcceptedMediaTypes = { "application/json", "text/json", "text/plain", "text/html" };

    // Maps the HTTP status and content type. With no failure or deferral, parse the JSON body.
    // Old PHP sites label JSON as text/html or text/plain, so the body, not the label, decides below; an HTML or
    // XML page is rejected there.
    internal static Outcome Classify(HostHttpResponse response, bool isPostLookup)
    {
        int status = response.StatusCode;
        if (status == 200)
        {
            if (response.Body is null || response.Body.Length > SdkLimits.MaximumMetadataBytes)
                return new Outcome(null, Failed("too-large", "The response exceeds the metadata size limit.", status));
            string? mediaType = MediaType(response.Headers);
            if (mediaType is not null && !AcceptedMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
                return new Outcome(null, Failed("not-json", "The response is not JSON.", status));
            ReadOnlySpan<byte> body = Trim(response.Body);
            if (body.Length > 0 && body[0] != (byte)'[' && body[0] != (byte)'{')
            {
                // An XML error page from a site that wants authentication is an access problem, any other page is not JSON.
                if (Encoding.UTF8.GetString(body[..Math.Min(body.Length, 4096)]).Contains("missing authentication", StringComparison.OrdinalIgnoreCase))
                    return new Outcome(null, Failed("access-denied", "The provider requires authentication.", status));
                return new Outcome(null, Failed("not-json", "The response is not JSON.", status));
            }
            return new Outcome(null, null);
        }
        switch (status)
        {
            // A successful empty DAPI result establishes absence. Single-post 404s fall through to http-404.
            case 404 when !isPostLookup:
                return new Outcome(null, Failed("not-found", "The provider did not find the requested resource.", status));
            case 410:
                return isPostLookup ? new Outcome(null, Failed("http-410", "The provider returned HTTP 410.", status))
                    : new Outcome(null, Failed("page-limit", "The provider does not serve this page.", status));
            case 429:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultThrottleSeconds), "provider-throttled", status), null);
            case 502:
            case 503:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultUnavailableSeconds), "provider-unavailable", status), null);
            case 401:
            case 403:
                return new Outcome(null, Failed("access-denied", "The provider denied access to this request.", status));
            case >= 300 and < 400:
                return new Outcome(null, Failed("redirect", "The provider answered with a redirect, which is not followed.", status));
            default:
                return new Outcome(null, Failed("http-" + status.ToString(CultureInfo.InvariantCulture), "The provider returned an unexpected HTTP status.", status));
        }
    }

    private static string? Header(IReadOnlyDictionary<string, string>? headers, string name)
    {
        if (headers is null) return null;
        foreach ((string key, string value) in headers)
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return value;
        return null;
    }

    private static string? MediaType(IReadOnlyDictionary<string, string>? headers)
    {
        string? contentType = Header(headers, "Content-Type");
        if (contentType is null) return null;
        int semicolon = contentType.IndexOf(';');
        return (semicolon < 0 ? contentType : contentType[..semicolon]).Trim();
    }

    private static DateTimeOffset RetryAt(IReadOnlyDictionary<string, string>? headers, int defaultSeconds)
    {
        DateTimeOffset now = Now();
        string? value = Header(headers, "Retry-After")?.Trim();
        if (!string.IsNullOrEmpty(value))
        {
            if (value.All(char.IsAsciiDigit))
            {
                bool parsed = long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds);
                return now + (!parsed || seconds >= MaximumRetryAfter.TotalSeconds ? MaximumRetryAfter : TimeSpan.FromSeconds(seconds));
            }
            else if (DateTimeOffset.TryParseExact(value, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date))
            {
                DateTimeOffset due = date.ToUniversalTime();
                return due <= now ? now : due - now > MaximumRetryAfter ? now + MaximumRetryAfter : due;
            }
        }
        return now.AddSeconds(defaultSeconds);
    }

    // Leading UTF-8 BOM and surrounding ASCII whitespace never reach the JSON reader.
    private static ReadOnlySpan<byte> Trim(byte[] body)
    {
        ReadOnlySpan<byte> span = body;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) span = span[3..];
        while (span.Length > 0 && span[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') span = span[1..];
        while (span.Length > 0 && span[^1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') span = span[..^1];
        return span;
    }

    internal static Parsed ParsePosts(Gelbooru02Instance instance, byte[] body, int limit, CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> trimmed = Trim(body);
        if (trimmed.Length == 0) return new Parsed(Array.Empty<BooruPost>(), null, true);
        JsonDocument document;
        try { document = JsonDocument.Parse(trimmed.ToArray(), new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException) { throw Malformed(); }
        using (document)
        {
            JsonElement root = document.RootElement;
            long? count = null;
            JsonElement list;
            bool single = false;
            if (root.ValueKind == JsonValueKind.Array) list = root;
            else if (root.ValueKind == JsonValueKind.Object)
            {
                RejectProviderError(root);
                bool hasAttributes = root.TryGetProperty("@attributes", out JsonElement attributes);
                bool hasPost = root.TryGetProperty("post", out JsonElement post);
                if (!hasAttributes && !hasPost) throw Malformed();
                if (hasAttributes) count = Count(attributes);
                if (!hasPost || post.ValueKind == JsonValueKind.Null)
                {
                    if (instance.UsesGelbooruAccount && count != 0) throw Malformed();
                    return new Parsed(Array.Empty<BooruPost>(), count, false);
                }
                list = post;
                // A page of exactly one post is a single object on some generations.
                single = post.ValueKind == JsonValueKind.Object;
                if (!single && post.ValueKind != JsonValueKind.Array) throw Malformed();
            }
            else throw Malformed();

            int length = single ? 1 : list.GetArrayLength();
            if (length > limit) throw new ResponseException(Failed("too-many-posts", "The response holds more posts than the requested limit."));
            List<BooruPost> posts = new(length);
            HashSet<string> ids = new(StringComparer.Ordinal);
            try
            {
                foreach (JsonElement element in single ? new List<JsonElement> { list } : list.EnumerateArray().ToList())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    BooruPost parsed = ParsePost(instance, element);
                    if (!ids.Add(parsed.Id.PostId)) throw Malformed();
                    posts.Add(parsed);
                }
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or InvalidDataException)
            { throw Malformed(); }
            return new Parsed(posts, count, false);
        }
    }

    // The documented error shape: an object with success false and a message ("search down", an overload) is
    // a wait. An authentication message is an access problem. The message text is never echoed.
    private static void RejectProviderError(JsonElement root)
    {
        if (!root.TryGetProperty("success", out JsonElement success)) return;
        bool failed = success.ValueKind == JsonValueKind.False
            || (success.ValueKind == JsonValueKind.String && string.Equals(success.GetString(), "false", StringComparison.OrdinalIgnoreCase));
        if (!failed) return;
        string message = root.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? string.Empty : string.Empty;
        if (message.Contains("authentication", StringComparison.OrdinalIgnoreCase))
            throw new ResponseException(Failed("access-denied", "The provider requires authentication.", 200));
        if (message.Contains("too deep", StringComparison.OrdinalIgnoreCase) || message.Contains("this deep", StringComparison.OrdinalIgnoreCase))
            throw new ResponseException(Failed("page-limit", "The provider does not serve this page.", 200));
        throw new ResponseException(Failed("provider-unavailable", "The provider reported that search is unavailable."), unavailable: true);
    }

    private static long? Count(JsonElement attributes)
    {
        if (attributes.ValueKind != JsonValueKind.Object) throw Malformed();
        if (!attributes.TryGetProperty("count", out JsonElement value)) return null;
        long? count = Flexible(value);
        if (count < 0) throw Malformed();
        return count;
    }

    private static BooruPost ParsePost(Gelbooru02Instance instance, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Malformed();
        if (!element.TryGetProperty("id", out JsonElement idElement)
            || element.EnumerateObject().Count(property => property.NameEquals("id")) != 1) throw Malformed();
        string postId = idElement.ValueKind switch
        {
            JsonValueKind.String => idElement.GetString()!,
            JsonValueKind.Number => idElement.GetRawText(),
            _ => throw Malformed()
        };
        if (!ValidPostId(postId)) throw Malformed();
        BooruFieldPresence fields = BooruFieldPresence.None;

        // "change" is the last-change time, not the creation time, and is deliberately not mapped.
        DateTimeOffset? createdAt = element.TryGetProperty("created_at", out JsonElement created) ? ParseCreated(created) : null;
        if (createdAt is not null) fields |= BooruFieldPresence.CreatedAt;

        BooruRating rating = BooruRating.Unknown;
        string? rawRating = null;
        if (element.TryGetProperty("rating", out JsonElement ratingElement))
        {
            fields |= BooruFieldPresence.Rating;
            string? text = element.EnumerateObject().Count(property => property.NameEquals("rating")) == 1
                ? StringOrNull(ratingElement)?.Trim() : null;
            if (!string.IsNullOrEmpty(text))
            {
                rating = text.ToLowerInvariant() switch
                {
                    "general" or "g" => BooruRating.General,
                    "safe" when !instance.UsesGelbooruAccount => BooruRating.General,
                    "s" when instance.UsesGelbooruAccount => BooruRating.Sensitive,
                    "sensitive" => BooruRating.Sensitive,
                    "questionable" or "q" => BooruRating.Questionable,
                    "explicit" or "e" => BooruRating.Explicit,
                    _ => BooruRating.Unknown
                };
                if (text.Length <= 16) rawRating = text;
            }
        }

        int? score = null;
        if (element.TryGetProperty("score", out JsonElement scoreElement)) { fields |= BooruFieldPresence.Score; score = IntOrNull(scoreElement); }

        IReadOnlyList<BooruTag>? tags = null;
        if (element.TryGetProperty("tags", out JsonElement tagsElement) && tagsElement.ValueKind == JsonValueKind.String
            && element.EnumerateObject().Count(property => property.NameEquals("tags")) == 1)
        {
            fields |= BooruFieldPresence.Tags;
            tags = ParseTags(tagsElement.GetString()!);
        }

        string? sourceClaim = null;
        if (element.TryGetProperty("source", out JsonElement sourceElement))
        {
            fields |= BooruFieldPresence.SourceClaim;
            sourceClaim = StringOrNull(sourceElement);
            if (sourceClaim?.Length > 4096) throw Malformed();
        }

        bool isDeleted = false;
        if (element.TryGetProperty("status", out JsonElement statusElement))
        {
            bool conflictingStatus = element.EnumerateObject().Any(property => property.NameEquals("status")
                && !JsonElement.DeepEquals(property.Value, statusElement));
            if (conflictingStatus || statusElement.ValueKind == JsonValueKind.String)
            {
                fields |= BooruFieldPresence.IsDeleted;
                isDeleted = conflictingStatus || string.Equals(statusElement.GetString(), "deleted", StringComparison.OrdinalIgnoreCase);
            }
        }

        IReadOnlyList<BooruMediaVariant>? media = ParseMedia(instance, element, ref fields);
        return new BooruPost(new BooruPostId(instance.SourceId, postId), fields, instance.PostUrl(postId), createdAt, rating, rawRating,
            score, null, tags, media, sourceClaim, isDeleted, false);
    }

    private static readonly string[] MediaProperties =
    {
        "file_url", "sample_url", "preview_url", "directory", "image", "hash", "md5", "width", "height"
    };

    private static IReadOnlyList<BooruMediaVariant>? ParseMedia(Gelbooru02Instance instance, JsonElement element, ref BooruFieldPresence fields)
    {
        if (!MediaProperties.Any(property => element.TryGetProperty(property, out _))) return null;
        fields |= BooruFieldPresence.Media;
        List<BooruMediaVariant> variants = new();

        string? fileUrl = FlexText(element, "file_url");
        string? sampleUrl = FlexText(element, "sample_url");
        string? previewUrl = FlexText(element, "preview_url");
        string? directory = SafeSegment(FlexText(element, "directory"), 32, allowDot: false);
        string? image = SafeSegment(FlexText(element, "image"), 200, allowDot: true);
        // md5 (0.2.5) or hash (older). Not 32 hex digits is a broken hash: no integrity claim, never an error.
        string? md5 = Md5(FlexText(element, "md5")) ?? Md5(FlexText(element, "hash"));
        int? width = Positive(element, "width");
        int? height = Positive(element, "height");

        Uri? original = MediaUri(instance, fileUrl);
        if (!instance.UsesGelbooruAccount && original is null && directory is not null && image is not null)
            original = MediaUri(instance, $"https://{instance.MediaHosts[0]}/images/{directory}/{image}");
        string? extension = Extension(image) ?? (original is null ? null : Extension(Path.GetFileName(original.AbsolutePath)));
        if (original is not null || extension is not null || width is not null || height is not null || md5 is not null)
            variants.Add(new BooruMediaVariant(BooruMediaRole.Original, original, extension, null, width, height, md5));

        Uri? sample = MediaUri(instance, sampleUrl);
        // A repeated original address is not a sample.
        if (sample is not null && !string.Equals(sample.AbsoluteUri, original?.AbsoluteUri, StringComparison.Ordinal))
            variants.Add(new BooruMediaVariant(BooruMediaRole.Sample, sample));

        Uri? preview = MediaUri(instance, previewUrl);
        if (!instance.UsesGelbooruAccount && preview is null && directory is not null && md5 is not null)
        {
            // Thumbnails are named after the hash, which is only trusted here when it is a well-formed MD5.
            string hex = Convert.ToHexString(Convert.FromBase64String(md5)).ToLowerInvariant();
            preview = MediaUri(instance, $"https://{instance.MediaHosts[0]}/thumbnails/{directory}/thumbnail_{hex}.jpg");
        }
        if (preview is not null) variants.Add(new BooruMediaVariant(BooruMediaRole.Preview, preview));
        return variants;
    }

    // Only an absolute default-port https address on a declared media host is used; anything else is dropped.
    // A protocol-relative address is read as HTTPS. Gelbooru serves media by path.
    private static Uri? MediaUri(Gelbooru02Instance instance, string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 2048) return null;
        if (text.StartsWith("//", StringComparison.Ordinal)) text = "https:" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort && uri.Fragment.Length == 0
            && (!instance.UsesGelbooruAccount || uri.Query.Length == 0)
            && instance.IsMediaHost(uri.IdnHost) ? uri : null;
    }

    // A path segment of a derived address: letters, digits, underscore, hyphen (and one inner dot for a filename).
    private static string? SafeSegment(string? text, int maximum, bool allowDot)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maximum || text[0] == '.' || text.Contains("..", StringComparison.Ordinal)) return null;
        return text.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' || (allowDot && character == '.')) ? text : null;
    }

    private static string? Extension(string? fileName)
    {
        if (fileName is null) return null;
        int dot = fileName.LastIndexOf('.');
        if (dot < 0 || dot == fileName.Length - 1) return null;
        string extension = fileName[(dot + 1)..];
        return extension.Length <= 32 && extension.All(char.IsAsciiLetterOrDigit) ? "." + extension : null;
    }

    private static string? Md5(string? hex)
        => hex is { Length: 32 } && hex.All(char.IsAsciiHexDigit) ? Convert.ToBase64String(Convert.FromHexString(hex)) : null;

    // Names are the site's spelling, split on single spaces. Old sites leave HTML character references
    // (&amp;, &#039;) in the JSON; the real tag is the decoded text. Flat DAPI lists carry no category,
    // so every tag stays Unknown and no per-tag lookup is made.
    private static IReadOnlyList<BooruTag> ParseTags(string text)
    {
        List<BooruTag> tags = new();
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (string raw in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string name = raw.Contains('&') && raw.Contains(';') ? WebUtility.HtmlDecode(raw) : raw;
            if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > 256 || name.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))) throw Malformed();
            if (!names.Add(name)) continue;
            if (tags.Count >= MaximumTags) throw Malformed();
            tags.Add(new BooruTag(name, BooruTagCategory.Unknown));
        }
        return tags;
    }

    private static readonly string[] IsoFormats = { "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd HH:mm:ss" };

    // "Sat Oct 01 12:34:56 -0500 2016" (the family's ctime form), ISO 8601 or unix seconds. Anything else is not claimed.
    private static DateTimeOffset? ParseCreated(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long seconds)) return FromUnix(seconds);
        if (value.ValueKind != JsonValueKind.String) return null;
        string text = value.GetString()!.Trim();
        if (text.Length is 0 or > 64) return null;
        if (text.All(char.IsAsciiDigit) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long unix)) return FromUnix(unix);
        if (DateTimeOffset.TryParseExact(text, IsoFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset iso)) return iso;
        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 6 && parts[4].Length == 5 && parts[4][0] is '+' or '-' && parts[4][1..].All(char.IsAsciiDigit)
            && DateTime.TryParseExact($"{parts[1]} {parts[2]} {parts[3]} {parts[5]}", "MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local))
        {
            int hours = int.Parse(parts[4].AsSpan(1, 2), CultureInfo.InvariantCulture), minutes = int.Parse(parts[4].AsSpan(3, 2), CultureInfo.InvariantCulture);
            if (hours > 14 || minutes > 59) return null;
            TimeSpan offset = new(hours, minutes, 0);
            return new DateTimeOffset(local, parts[4][0] == '-' ? -offset : offset);
        }
        return null;
    }

    private static DateTimeOffset? FromUnix(long seconds)
        => seconds is >= 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static string? FlexText(JsonElement element, string property)
        => element.TryGetProperty(property, out JsonElement value) ? value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        } : null;

    private static string? StringOrNull(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => throw Malformed()
    };

    // A whole number as a JSON number or as a string of digits (old sites quote numbers); null stays null.
    private static long? Flexible(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null: return null;
            case JsonValueKind.Number when value.TryGetInt64(out long number): return number;
            case JsonValueKind.String:
                string text = value.GetString()!.Trim();
                if (text.Length is > 0 and <= 18 && (text[0] == '-' ? text.Length > 1 && text.Skip(1).All(char.IsAsciiDigit) : text.All(char.IsAsciiDigit)))
                    return long.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                break;
        }
        throw Malformed();
    }

    private static int? IntOrNull(JsonElement value)
    {
        long? number = Flexible(value);
        if (number is null) return null;
        return number is >= int.MinValue and <= int.MaxValue ? (int)number : throw Malformed();
    }

    // Dimensions: zero or negative (a post the site has not measured yet) or null is "not claimed".
    private static int? Positive(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)) return null;
        int? number = IntOrNull(value);
        return number > 0 ? number : null;
    }
}
