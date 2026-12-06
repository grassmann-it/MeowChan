// This is a complete editable drop-in source: only framework + MeowChan.PluginSdk references.
// Moebooru is an experimental booru family plugin for SDK 1.2.0. MoebooruParser.Instances declares
// one source per vetted instance, with its exact metadata and media hosts and canonical post path.
// The sources are yande.re ("yandere") and konachan.com ("konachan"). The desktop recognizes
// konachan.net in pasted links. The Konachan adapter declares konachan.com for metadata and media.
// The instance table excludes the Rule34 family, allthefallen and Sankaku by owner decision.
// The plugin uses the public "post.json" API for typed search and single-post reads through IHostHttp.
// It returns provider claims. The host owns pacing, retries, the User-Agent and the media queue.
//
// Request shape (one GET per call): post.json?tags=<query>&page=<n>&limit=<n>&api_version=2&include_tags=1.
// "api_version=2&include_tags=1" asks Moebooru for the enveloped answer {"posts":[...],"tags":{name:type}}
// so one request also carries the tag categories. A plain array (the version 1 answer) is accepted too;
// then every tag has the category Unknown.
//
// Order and paging: Moebooru's API lists a search by descending post id unless the query reorders it,
// and it knows the metatag "id:<N" (posts with an id below N). The sources therefore declare DecimalPostId:
// a cursor request (BeforePostId) adds "id:<cursor>" to the query on page 1, and a numbered request sends
// "page=<n>". A full page sets NextBeforePostId to its lowest id. A short page ends the current pass.
// The adapter rejects "order:*" and "limit:*" before sending, as well as "id:*" on a cursor request.
// It reports a failure if the ids fail to descend strictly or reach or exceed the cursor.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialSources.Moebooru;

public sealed class MoebooruPlugin : IBooruSourcePlugin
{
    private static readonly SettingsSchema EmptySettings = new("1", Array.Empty<SettingDefinition>());
    private static readonly BooruQueryParameter[] EnvelopeParameters =
    [
        new("api_version", BooruParameterKind.Fixed, FixedValue: "2"),
        new("include_tags", BooruParameterKind.Fixed, FixedValue: "1")
    ];
    private static readonly BooruSourceProfile MoebooruProfile = new(
    [
        new(BooruEndpointKind.Search, "/post.json", [
            new("tags", BooruParameterKind.TagQuery), new("page", BooruParameterKind.PageNumber, Required: true),
            new("limit", BooruParameterKind.Limit), .. EnvelopeParameters]),
        new(BooruEndpointKind.Post, "/post.json", [
            new("tags", BooruParameterKind.PostIdTag), new("page", BooruParameterKind.Fixed, FixedValue: "1"),
            new("limit", BooruParameterKind.Fixed, FixedValue: "1"), .. EnvelopeParameters])
    ], new(6, ["s", "q", "e"], BeforeCursorPrefix: "id:<"),
        [BooruTagCategory.General, BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character, BooruTagCategory.Meta],
        [BooruRating.General, BooruRating.Questionable, BooruRating.Explicit], 1000, 100);
    private static readonly PluginDescription Description = new("meowchan.official.moebooru", "Moebooru", "1.0.0", SdkContract.Version,
        "Experimental official Moebooru family plugin (yande.re, konachan.com): typed post search and single-post metadata with original, sample and preview media claims. Disabled until you enable it.",
        MoebooruParser.Instances.Select(instance => new SourceDescription(instance.SourceId, instance.Name, new Uri("https://" + instance.MetadataHost + "/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews,
            Array.Empty<UrlRoute>(), instance.Hosts, EmptySettings, PostOrderKind.DecimalPostId)
            { Maturity = instance.Experimental ? SourceMaturity.Experimental : SourceMaturity.Unspecified, BooruProfile = MoebooruProfile }).ToArray(),
        Array.Empty<FilterDescription>(), EmptySettings,
        new InformationEntry[]
        {
            new("access", "Access and tags", InformationKind.Text,
                "Experimental, public read-only access: no account, login or API key is used. Tags are the provider's source tags, never private tags. " +
                "Ratings, scores, sizes and hashes are provider claims. Original files are acquired by MeowChan's media queue, not by this plugin."),
            new("limits", "Known limits", InformationKind.List, null, new string[]
            {
                "Moebooru's rating safe (s) is shown as General, questionable as Questionable and explicit as Explicit; the provider has no Sensitive level.",
                "Tag categories come from the provider's tag type table; a post answer without it shows every tag as Unknown. Circle tags are shown as Artist and fault tags as Meta.",
                "Paging below a known post uses the search term id:<post id>; queries with order:, limit: (and id: together with a cursor) are refused.",
                "A page with fewer posts than requested is taken as the end; the provider does not state a last page.",
                "Posts have no favorite count or ban flag here. Deleted posts can still list a file address, but MeowChan does not download their originals.",
                "A throttled request (HTTP 421) or an unavailable server is reported as a pause, never as an empty page."
            })
        }.Concat(MoebooruParser.Instances.Select(instance => new InformationEntry("instance-" + instance.SourceId, instance.Name, InformationKind.Text,
            "Moebooru instance " + instance.MetadataHost
            + (instance.Experimental ? ", experimental" : "") + (instance.DefaultDisabled ? ", disabled by default." : "."),
            SourceId: instance.SourceId))).ToArray(),
        Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/grassmann-it/MeowChan"));

    public PluginDescription Describe() => Description;

    public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        MoebooruParser.Instance? instance = request is null ? null : MoebooruParser.Find(request.SourceId);
        if (request is null || instance is null || SdkValidation.ValidateBooruSearchRequest(request, Source(instance)).Count != 0)
            return new BooruSearchFailure(request?.SourceId ?? MoebooruParser.Instances[0].SourceId, new FailureDetail("invalid-request", "The search request is not valid for this source."));
        if (MoebooruParser.RefusesQuery(request.Query, request.BeforePostId is not null))
            return new BooruSearchFailure(request.SourceId, new FailureDetail("unsupported-query", "The query uses a term that would change the post order, limit or position."));
        string tags = request.BeforePostId is null ? request.Query : MoebooruParser.WithBeforeCursor(request.Query, request.BeforePostId);
        HostHttpResult result = await context.Http.SendAsync(Get(instance, new Uri(
            $"https://{instance.MetadataHost}/post.json?tags={Uri.EscapeDataString(tags)}&page={request.Page.ToString(CultureInfo.InvariantCulture)}&limit={request.Limit.ToString(CultureInfo.InvariantCulture)}{MoebooruParser.EnvelopeQuery}")),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruSearchDeferred(request.SourceId, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruSearchFailure(request.SourceId, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        MoebooruParser.Outcome outcome = MoebooruParser.Classify(response);
        if (outcome.Deferred is not null) return new BooruSearchDeferred(request.SourceId, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.Failure is not null) return new BooruSearchFailure(request.SourceId, outcome.Failure);
        try
        {
            IReadOnlyList<BooruPost> posts = MoebooruParser.ParseSearch(instance, response.Body, request.Limit, cancellationToken);
            if (!MoebooruParser.StrictlyDescending(posts, request.BeforePostId))
                return new BooruSearchFailure(request.SourceId, new FailureDetail("unexpected-order", "Moebooru did not list the posts by descending id."));
            // The response has no last-page marker. A short page ends this pass, and a full page
            // continues below its lowest id.
            bool isEnd = posts.Count < request.Limit;
            string? next = isEnd ? null : posts[^1].Id.PostId;
            return new BooruSearchSnapshot(new BooruSearchPage(request.SourceId, request.Query, request.Page, posts, isEnd, next));
        }
        catch (MoebooruParser.ResponseException exception) { return new BooruSearchFailure(request.SourceId, exception.Detail); }
    }

    public async Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        MoebooruParser.Instance? instance = request?.Post is null ? null : MoebooruParser.Find(request.Post.SourceId);
        if (instance is null)
            return new BooruPostFailure(request?.Post ?? new BooruPostId(MoebooruParser.Instances[0].SourceId, string.Empty), new FailureDetail("invalid-request", "The post request is not valid for this source."));
        if (!MoebooruParser.ValidPostId(request!.Post.PostId))
            return new BooruPostFailure(request.Post, new FailureDetail("post-id", "A post id is a positive decimal number without leading zeros."));
        // The single-post read uses "id:<post id>" with limit 1 on post.json and checks the returned id.
        HostHttpResult result = await context.Http.SendAsync(Get(instance, new Uri(
            $"https://{instance.MetadataHost}/post.json?tags={Uri.EscapeDataString("id:" + request.Post.PostId)}&page=1&limit=1{MoebooruParser.EnvelopeQuery}")),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruPostDeferred(request.Post, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruPostFailure(request.Post, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        MoebooruParser.Outcome outcome = MoebooruParser.Classify(response);
        if (outcome.Deferred is not null) return new BooruPostDeferred(request.Post, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.Failure is not null) return new BooruPostFailure(request.Post, outcome.Failure);
        try
        {
            IReadOnlyList<BooruPost> posts = MoebooruParser.ParseSearch(instance, response.Body, 1, cancellationToken);
            // A valid empty list from this id lookup reports absence via BooruPostNotFound.
            // Its optional HttpStatusCode stays unset because the lookup returned HTTP 200.
            if (posts.Count == 0) return new BooruPostNotFound(request.Post);
            BooruPost post = posts[0];
            return post.Id == request.Post ? new BooruPostSnapshot(post)
                : new BooruPostFailure(request.Post, new FailureDetail("wrong-post", "The response describes another post."));
        }
        catch (MoebooruParser.ResponseException exception) { return new BooruPostFailure(request.Post, exception.Detail); }
    }

    private static SourceDescription Source(MoebooruParser.Instance instance) => Description.Sources.Single(source => source.SourceId == instance.SourceId);

    private static HostHttpRequest Get(MoebooruParser.Instance instance, Uri url) => new(instance.SourceId, HostHttpMethod.Get, url,
        new Dictionary<string, string> { ["Accept"] = "application/json" });
}

// Passive framework-only mapping of Moebooru's public JSON field names onto SDK booru records.
// Tags follow the provider's flat "tags" string, keeping the first occurrence of each name.
// Without a single string-valued "tags" field the tag claim stays unset. A post the parser rejects
// makes the whole response fail.
internal static class MoebooruParser
{
    private const int MaximumTags = 4096;
    private const int DefaultThrottleSeconds = 60;
    private const int DefaultUnavailableSeconds = 5;
    private static readonly TimeSpan MaximumRetryAfter = TimeSpan.FromHours(24);

    // The enveloped answer with the tag type table. "api_version" and "include_tags" are Moebooru's own names.
    internal const string EnvelopeQuery = "&api_version=2&include_tags=1";

    /// <summary>
    /// One vetted Moebooru site. MetadataHost receives metadata requests. OriginalHosts and
    /// PreviewHosts are the only hosts whose media addresses are accepted for that role (a sample counts as a
    /// preview). PostPath is the canonical post page on MetadataHost ("{id}" is the post id).
    /// </summary>
    internal sealed record Instance(string SourceId, string Name, string MetadataHost, string[] OriginalHosts,
        string[] PreviewHosts, string PostPath, bool Experimental, bool DefaultDisabled)
    {
        // Every host once, with the union of its purposes, metadata host first.
        internal HttpHostDeclaration[] Hosts => new[] { MetadataHost }.Concat(OriginalHosts).Concat(PreviewHosts)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(host => new HttpHostDeclaration(host,
                (host.Equals(MetadataHost, StringComparison.OrdinalIgnoreCase) ? HttpHostPurpose.Metadata : HttpHostPurpose.None)
                | (OriginalHosts.Contains(host, StringComparer.OrdinalIgnoreCase) ? HttpHostPurpose.OriginalMedia : HttpHostPurpose.None)
                | (PreviewHosts.Contains(host, StringComparer.OrdinalIgnoreCase) ? HttpHostPurpose.PreviewMedia : HttpHostPurpose.None))).ToArray();

        internal Uri PostUrl(string postId) => new("https://" + MetadataHost + PostPath.Replace("{id}", postId, StringComparison.Ordinal));
    }

    // The family's vetted instances. A new site is a new row (plus fixtures) and nothing else; every row is
    // experimental and disabled by default. yande.re keeps originals and samples on files.yande.re and previews
    // on assets.yande.re. konachan.com serves all of its images from its own host.
    internal static readonly Instance[] Instances =
    {
        new("yandere", "yande.re", "yande.re", new[] { "files.yande.re" }, new[] { "files.yande.re", "assets.yande.re" },
            "/post/show/{id}", Experimental: true, DefaultDisabled: true),
        new("konachan", "Konachan (konachan.com)", "konachan.com", new[] { "konachan.com" }, new[] { "konachan.com" },
            "/post/show/{id}", Experimental: true, DefaultDisabled: true)
    };

    internal static Instance? Find(string? sourceId) => Instances.FirstOrDefault(instance => string.Equals(instance.SourceId, sourceId, StringComparison.Ordinal));

    internal sealed class ResponseException(FailureDetail detail) : Exception("The Moebooru response is unusable.")
    {
        internal FailureDetail Detail { get; } = detail;
    }

    internal sealed record Outcome(HostHttpDeferred? Deferred, FailureDetail? Failure);

    // Moebooru's tag types (tag.json / the "tags" table of the enveloped answer): general, artist, copyright,
    // character, plus circle and faults on some sites. Anything else is not claimed as a category.
    private static BooruTagCategory Category(string type) => type switch
    {
        "general" => BooruTagCategory.General,
        "artist" => BooruTagCategory.Artist,
        "circle" => BooruTagCategory.Artist,
        "copyright" => BooruTagCategory.Copyright,
        "character" => BooruTagCategory.Character,
        "faults" => BooruTagCategory.Meta,
        _ => BooruTagCategory.Unknown
    };

    private static readonly string[] MediaProperties =
    {
        "file_url", "sample_url", "preview_url", "file_ext", "file_size", "width", "height", "md5"
    };

    // Positive decimal without leading zeros, small enough to fit a 64-bit integer.
    internal static bool ValidPostId(string? id) => id is { Length: > 0 and <= 18 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    // The cursor is the exclusive upper bound for the id: search term.
    internal static string WithBeforeCursor(string query, string postId)
        => (query.Trim().Length == 0 ? string.Empty : query.Trim() + " ") + "id:<" + postId;

    // Terms that change what the paging contract promises: the order, the page size and (with a cursor)
    // the id range. A leading minus (exclusion) does not make them harmless. Never echoed.
    internal static bool RefusesQuery(string query, bool hasCursor)
    {
        foreach (string term in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = term.TrimStart('-', '~');
            if (name.StartsWith("order:", StringComparison.OrdinalIgnoreCase) || name.StartsWith("limit:", StringComparison.OrdinalIgnoreCase)) return true;
            if (hasCursor && name.StartsWith("id:", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // Parsed ids are positive 64-bit integers, so they compare as such; a cursor is a valid post id.
    internal static bool StrictlyDescending(IReadOnlyList<BooruPost> posts, string? before)
    {
        long? previous = before is null ? null : long.Parse(before, NumberStyles.None, CultureInfo.InvariantCulture);
        foreach (BooruPost post in posts)
        {
            long id = long.Parse(post.Id.PostId, NumberStyles.None, CultureInfo.InvariantCulture);
            if (id >= previous) return false;
            previous = id;
        }
        return true;
    }

    private static DateTimeOffset Now() => TimeProvider.System.GetUtcNow();

    private static FailureDetail Failed(string code, string message, int? status = null) => new(code, message, status);
    private static ResponseException Malformed() => new(Failed("malformed", "The Moebooru response is not the expected post data."));

    // Maps the HTTP status and content type. A null Failure/Deferred means: parse the JSON body.
    internal static Outcome Classify(HostHttpResponse response)
    {
        int status = response.StatusCode;
        if (status == 200)
        {
            if (response.Body is null || response.Body.Length > SdkLimits.MaximumMetadataBytes)
                return new Outcome(null, Failed("too-large", "The response exceeds the metadata size limit.", status));
            if (!IsJson(response.Headers))
                return new Outcome(null, Failed("not-json", "The response is not JSON.", status));
            return new Outcome(null, null);
        }
        switch (status)
        {
            // 421 is Moebooru's "User Throttled, try again later"; 429 is what a proxy in front of it may say.
            case 421:
            case 429:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultThrottleSeconds), "provider-throttled", status), null);
            case 502:
            case 503:
            case 504:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultUnavailableSeconds), "provider-unavailable", status), null);
            case 401:
            case 403:
                return new Outcome(null, Failed("access-denied", "Moebooru denied access to this public request.", status));
            case 404:
                return new Outcome(null, Failed("not-found", "Moebooru did not find the requested resource.", status));
            case 424:
                return new Outcome(null, Failed("invalid-parameters", "Moebooru rejected the request parameters.", status));
            case >= 300 and < 400:
                return new Outcome(null, Failed("redirect", "Moebooru answered with a redirect, which is not followed.", status));
            default:
                return new Outcome(null, Failed("http-" + status.ToString(CultureInfo.InvariantCulture), "Moebooru returned an unexpected HTTP status.", status));
        }
    }

    private static string? Header(IReadOnlyDictionary<string, string>? headers, string name)
    {
        if (headers is null) return null;
        foreach ((string key, string value) in headers)
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return value;
        return null;
    }

    private static bool IsJson(IReadOnlyDictionary<string, string>? headers)
    {
        string? contentType = Header(headers, "Content-Type");
        if (contentType is null) return false;
        int semicolon = contentType.IndexOf(';');
        string mediaType = (semicolon < 0 ? contentType : contentType[..semicolon]).Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTimeOffset RetryAt(IReadOnlyDictionary<string, string>? headers, int defaultSeconds)
    {
        DateTimeOffset now = Now();
        string? value = Header(headers, "Retry-After")?.Trim();
        if (!string.IsNullOrEmpty(value))
        {
            if (value.All(char.IsAsciiDigit))
            {
                // Too many digits for a 64-bit integer is simply "very long": the 24 hour cap applies.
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

    private static JsonDocument Parse(byte[] body)
    {
        try { return JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException) { throw Malformed(); }
    }

    // The answer is either the enveloped {"posts":[...],"tags":{...}} or a bare array of posts.
    internal static IReadOnlyList<BooruPost> ParseSearch(Instance instance, byte[] body, int limit, CancellationToken cancellationToken)
    {
        using JsonDocument document = Parse(body);
        JsonElement postsElement = document.RootElement;
        Dictionary<string, string>? tagTypes = null;
        if (postsElement.ValueKind == JsonValueKind.Object)
        {
            if (postsElement.TryGetProperty("success", out JsonElement success)
                && (success.ValueKind == JsonValueKind.False
                    || success.ValueKind == JsonValueKind.String && string.Equals(success.GetString(), "false", StringComparison.OrdinalIgnoreCase)))
                throw new ResponseException(Failed("provider-error", "The provider returned an error response.", 200));
            if (!postsElement.TryGetProperty("posts", out JsonElement inner)) throw Malformed();
            int tagTables = 0;
            JsonElement table = default;
            foreach (JsonProperty property in postsElement.EnumerateObject())
            {
                if (property.NameEquals("tags"))
                {
                    table = property.Value;
                    tagTables++;
                }
            }
            if (tagTables == 1 && table.ValueKind != JsonValueKind.Null)
            {
                if (table.ValueKind != JsonValueKind.Object) throw Malformed();
                tagTypes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (JsonProperty entry in table.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.String) throw Malformed();
                    string type = entry.Value.GetString()!;
                    // Conflicting duplicate entries in the tag type table leave the category Unknown.
                    if (!tagTypes.TryAdd(entry.Name, type) && !string.Equals(tagTypes[entry.Name], type, StringComparison.Ordinal))
                        tagTypes[entry.Name] = string.Empty;
                }
            }
            postsElement = inner;
        }
        if (postsElement.ValueKind != JsonValueKind.Array) throw Malformed();
        if (postsElement.GetArrayLength() > limit)
            throw new ResponseException(Failed("too-many-posts", "The response holds more posts than the requested limit."));
        List<BooruPost> posts = new();
        HashSet<string> ids = new(StringComparer.Ordinal);
        try
        {
            foreach (JsonElement element in postsElement.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                BooruPost post = ParsePost(instance, element, tagTypes);
                if (!ids.Add(post.Id.PostId)) throw Malformed();
                posts.Add(post);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or InvalidDataException)
        { throw Malformed(); }
        return posts;
    }

    private static BooruPost ParsePost(Instance instance, JsonElement element, Dictionary<string, string>? tagTypes)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Malformed();
        if (!element.TryGetProperty("id", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.Number
            || element.EnumerateObject().Count(property => property.NameEquals("id")) != 1
            || !idElement.TryGetInt64(out long id) || id <= 0) throw Malformed();
        string postId = id.ToString(CultureInfo.InvariantCulture);
        if (!ValidPostId(postId)) throw Malformed();
        BooruFieldPresence fields = BooruFieldPresence.None;

        // created_at is Unix seconds.
        DateTimeOffset? createdAt = null;
        if (element.TryGetProperty("created_at", out JsonElement created))
        {
            fields |= BooruFieldPresence.CreatedAt;
            long? seconds = LongOrNull(created);
            if (seconds is not null) createdAt = FromUnixSeconds(seconds.Value);
        }

        BooruRating rating = BooruRating.Unknown;
        string? rawRating = null;
        if (element.TryGetProperty("rating", out JsonElement ratingElement))
        {
            fields |= BooruFieldPresence.Rating;
            string? text = element.EnumerateObject().Count(property => property.NameEquals("rating")) == 1
                ? StringOrNull(ratingElement) : null;
            if (text is not null)
            {
                // Moebooru has three levels; its "safe" is the nearest to General, not to Sensitive.
                rating = text switch { "s" => BooruRating.General, "q" => BooruRating.Questionable, "e" => BooruRating.Explicit, _ => BooruRating.Unknown };
                if (text.Length > 16) throw Malformed();
                rawRating = text;
            }
        }

        int? score = null;
        if (element.TryGetProperty("score", out JsonElement scoreElement)) { fields |= BooruFieldPresence.Score; score = IntOrNull(scoreElement); }

        IReadOnlyList<BooruTag>? tags = ParseTags(element, tagTypes, ref fields);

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
            string? status = conflictingStatus ? null : StringOrNull(statusElement);
            if (conflictingStatus || status is not null)
            {
                fields |= BooruFieldPresence.IsDeleted;
                isDeleted = conflictingStatus || status == "deleted";
            }
        }

        IReadOnlyList<BooruMediaVariant>? media = ParseMedia(instance, element, ref fields);

        return new BooruPost(new BooruPostId(instance.SourceId, postId), fields, instance.PostUrl(postId),
            createdAt, rating, rawRating, score, null, tags, media, sourceClaim, isDeleted, false);
    }

    private static DateTimeOffset FromUnixSeconds(long seconds)
    {
        if (seconds < 0) throw Malformed();
        try { return DateTimeOffset.FromUnixTimeSeconds(seconds); }
        catch (ArgumentOutOfRangeException) { throw Malformed(); }
    }

    private static IReadOnlyList<BooruTag>? ParseTags(JsonElement element, Dictionary<string, string>? tagTypes, ref BooruFieldPresence fields)
    {
        if (!element.TryGetProperty("tags", out JsonElement value) || value.ValueKind != JsonValueKind.String
            || element.EnumerateObject().Count(property => property.NameEquals("tags")) != 1) return null;
        fields |= BooruFieldPresence.Tags;
        string text = value.GetString()!;
        List<BooruTag> tags = new();
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (string name in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Encoding.UTF8.GetByteCount(name) > 256 || name.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))) throw Malformed();
            if (!names.Add(name)) continue;
            if (tags.Count >= MaximumTags) throw Malformed();
            BooruTagCategory category = tagTypes is not null && tagTypes.TryGetValue(name, out string? type) ? Category(type) : BooruTagCategory.Unknown;
            tags.Add(new BooruTag(name, category));
        }
        return tags;
    }

    private static IReadOnlyList<BooruMediaVariant>? ParseMedia(Instance instance, JsonElement element, ref BooruFieldPresence fields)
    {
        if (!MediaProperties.Any(property => element.TryGetProperty(property, out _))) return null;
        fields |= BooruFieldPresence.Media;
        List<BooruMediaVariant> variants = new();

        string? fileUrl = Text(element, "file_url");
        string? sampleUrl = Text(element, "sample_url");
        string? previewUrl = Text(element, "preview_url");
        string? extension = Text(element, "file_ext");
        string? md5 = Text(element, "md5");
        long? size = element.TryGetProperty("file_size", out JsonElement sizeElement) ? LongOrNull(sizeElement) : null;
        int? width = element.TryGetProperty("width", out JsonElement widthElement) ? IntOrNull(widthElement) : null;
        int? height = element.TryGetProperty("height", out JsonElement heightElement) ? IntOrNull(heightElement) : null;
        if (size < 0 || width < 0 || height < 0) throw Malformed();
        // Zero is how a record without an observed file reads; it is no claim about the file, so it stays unset.
        if (size == 0) size = null;
        if (width == 0) width = null;
        if (height == 0) height = null;
        string? base64Md5 = md5 is null ? null : Md5(md5);
        string? dotted = extension is { Length: > 0 and <= 32 } && extension.All(char.IsAsciiLetterOrDigit) ? "." + extension : null;

        if (!string.IsNullOrEmpty(fileUrl) || dotted is not null || size is not null || width is not null || height is not null || base64Md5 is not null)
            variants.Add(new BooruMediaVariant(BooruMediaRole.Original, MediaUri(fileUrl, instance.OriginalHosts), dotted, size, width, height, base64Md5));
        // Moebooru repeats the original address when a post has no sample: that is not a sample.
        if (!string.IsNullOrEmpty(sampleUrl) && !string.Equals(sampleUrl, fileUrl, StringComparison.Ordinal))
            variants.Add(new BooruMediaVariant(BooruMediaRole.Sample, MediaUri(sampleUrl, instance.PreviewHosts)));
        if (!string.IsNullOrEmpty(previewUrl))
            variants.Add(new BooruMediaVariant(BooruMediaRole.Preview, MediaUri(previewUrl, instance.PreviewHosts)));
        return variants;
    }

    // Only an absolute default-port https address on a declared media host of the role is used; anything else is
    // dropped. A protocol-relative address ("//host/...") is read as https.
    private static Uri? MediaUri(string? text, string[] hosts)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 2048) return null;
        if (text.StartsWith("//", StringComparison.Ordinal)) text = "https:" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort && uri.Fragment.Length == 0
            && hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase) ? uri : null;
    }

    private static string Md5(string hex)
    {
        if (hex.Length != 32 || !hex.All(char.IsAsciiHexDigit)) throw Malformed();
        return Convert.ToBase64String(Convert.FromHexString(hex));
    }

    private static string? Text(JsonElement element, string property)
        => element.TryGetProperty(property, out JsonElement value) ? StringOrNull(value) : null;

    private static string? StringOrNull(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => throw Malformed()
    };

    private static int? IntOrNull(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number;
        throw Malformed();
    }

    private static long? LongOrNull(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
        throw Malformed();
    }
}
