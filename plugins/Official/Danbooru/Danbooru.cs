// This is a complete editable drop-in source: only framework + MeowChan.PluginSdk references.
// Fixed Danbooru v2 instances (SDK 1.2.0): typed post search and single-post reads. The adapter makes
// metadata requests only through IHostHttp, never retries, never downloads media and never invents
// a CDN address. Every returned value is a provider claim; the host owns pacing, retries and the
// media queue.
//
// Order and paging: Danbooru lists a search by descending post id unless the query reorders it (the
// accepted query syntax has no order term), and its "page=b<id>" form returns the posts below <id>,
// again by descending id. The source therefore declares DecimalPostId: a cursor request
// (BeforePostId) is sent as "page=b<id>", a numbered request keeps "page=<n>", and NextBeforePostId is
// the lowest id of a page. A page that is not strictly descending (or not below its cursor) is
// reported as a failure instead of breaking that promise.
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

namespace MeowChan.OfficialSources.Danbooru;

public sealed class DanbooruPlugin : IBooruSourcePlugin
{
    private static readonly SettingsSchema EmptySettings = new("1", Array.Empty<SettingDefinition>());
    private const string DanbooruId = "danbooru";
    private const string AIBooruId = "aibooru";
    private static readonly Instance Danbooru = new(DanbooruId, "Danbooru", "danbooru.donmai.us", "cdn.donmai.us");
    private static readonly Instance AIBooru = new(AIBooruId, "AIBooru", "aibooru.online", "cdn.aibooru.download")
    {
        Profile = new(
            [
                new(BooruEndpointKind.Search, "/posts.json",
                [
                    new("tags", BooruParameterKind.TagQuery, Required: true),
                    new("page", BooruParameterKind.PageOrBeforeCursor, Required: true),
                    new("limit", BooruParameterKind.Limit, Required: true)
                ]),
                new(BooruEndpointKind.Post, "/posts/{post}.json", [])
            ],
            new BooruQueryRules(2, ["g", "s", "q", "e"]),
            [BooruTagCategory.General, BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character, BooruTagCategory.Meta],
            [BooruRating.General, BooruRating.Sensitive, BooruRating.Questionable, BooruRating.Explicit],
            MaximumPage: 1000, MaximumLimit: 20)
    };

    internal sealed record Instance(string SourceId, string Name, string MetadataHost, string MediaHost)
    {
        internal BooruSourceProfile? Profile { get; init; }
        internal bool IsAIBooru => SourceId == AIBooruId;

        internal SourceDescription Describe() => new(SourceId, Name, new Uri($"https://{MetadataHost}/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews,
            Array.Empty<UrlRoute>(),
            [
                new(MetadataHost, HttpHostPurpose.Metadata),
                new(MediaHost, HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)
            ], EmptySettings, PostOrderKind.DecimalPostId)
        {
            Maturity = SourceMaturity.Experimental,
            BooruProfile = Profile,
            Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
                [new("login", BooruAccountFieldKind.LoginName, "Username", true),
                 new("api-key", BooruAccountFieldKind.ApiKey, "API key", true)],
                BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
                new Uri($"https://{MetadataHost}/profile"))
        };
    }

    private static readonly PluginDescription Description = new("meowchan.official.danbooru", "Danbooru", "1.0.0", SdkContract.Version,
        "Official Danbooru and AIBooru sources: typed post search and single-post metadata with original, sample and preview media claims.",
        [Danbooru.Describe(), AIBooru.Describe()], Array.Empty<FilterDescription>(), EmptySettings,
        new InformationEntry[] { new("access", "Access and tags", InformationKind.Text,
            "Read-only access with an optional account managed by MeowChan. Each source supplies its own provider tags (source tags). " +
            "Ratings, scores, sizes and hashes are provider claims. Original files are acquired by MeowChan's media queue, not by this plugin.") },
        Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/grassmann-it/MeowChan"));

    private static Instance? FindInstance(string? sourceId) => sourceId switch
    {
        DanbooruId => Danbooru,
        AIBooruId => AIBooru,
        _ => null
    };

    public PluginDescription Describe() => Description;

    public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        if (request is null || FindInstance(request.SourceId) is not { } instance
            || SdkValidation.ValidateBooruSearchRequest(request, Description.Sources.Single(source => source.SourceId == instance.SourceId)).Count != 0)
            return new BooruSearchFailure(request?.SourceId ?? Danbooru.SourceId, new FailureDetail("invalid-request", "The search request is not valid for this source."));
        // Danbooru post ids fit a 64-bit integer; a longer cursor is not one of its ids. Never echoed.
        if (request.BeforePostId is not null && !DanbooruParser.ValidPostId(request.BeforePostId))
            return new BooruSearchFailure(request.SourceId, new FailureDetail("invalid-cursor", "The cursor is not a valid decimal post id."));
        string page = request.BeforePostId is null
            ? request.Page.ToString(CultureInfo.InvariantCulture)
            : DanbooruParser.BeforeCursor(request.BeforePostId);
        HostHttpResult result = await context.Http.SendAsync(Get(instance, new Uri(
            $"https://{instance.MetadataHost}/posts.json?tags={Uri.EscapeDataString(request.Query)}&page={page}&limit={request.Limit.ToString(CultureInfo.InvariantCulture)}")),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruSearchDeferred(request.SourceId, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruSearchFailure(request.SourceId, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        DanbooruParser.Outcome outcome = DanbooruParser.Classify(instance.Name, response, notFoundIsAbsence: false);
        if (outcome.Deferred is not null) return new BooruSearchDeferred(request.SourceId, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.Failure is not null) return new BooruSearchFailure(request.SourceId, outcome.Failure);
        try
        {
            IReadOnlyList<BooruPost> posts = DanbooruParser.ParseSearch(instance, response.Body, request.Limit, cancellationToken);
            if (!DanbooruParser.StrictlyDescending(posts, request.BeforePostId))
                return new BooruSearchFailure(request.SourceId, new FailureDetail("unexpected-order", $"{instance.Name} did not list the posts by descending id."));
            // IsEnd is a heuristic: Danbooru's JSON array carries no "last page" marker, so a page with
            // fewer posts than requested is taken as the end. A full page is never the end and continues
            // below its lowest id. Hosts treat IsEnd as "stop this pass", never as proof that nothing else
            // matches, and recheck from the newest posts later.
            bool isEnd = posts.Count < request.Limit;
            string? next = isEnd ? null : posts[^1].Id.PostId;
            return new BooruSearchSnapshot(new BooruSearchPage(request.SourceId, request.Query, request.Page, posts, isEnd, next));
        }
        catch (DanbooruParser.ResponseException exception) { return new BooruSearchFailure(request.SourceId, exception.Detail); }
    }

    public async Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        if (request?.Post is null || FindInstance(request.Post.SourceId) is not { } instance)
            return new BooruPostFailure(request?.Post ?? new BooruPostId(Danbooru.SourceId, string.Empty), new FailureDetail("invalid-request", "The post request is not valid for this source."));
        if (!DanbooruParser.ValidPostId(request.Post.PostId))
            return new BooruPostFailure(request.Post, new FailureDetail("post-id", "A post id is a positive decimal number without leading zeros."));
        HostHttpResult result = await context.Http.SendAsync(Get(instance, new Uri(
            $"https://{instance.MetadataHost}/posts/{request.Post.PostId}.json")), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruPostDeferred(request.Post, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruPostFailure(request.Post, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        DanbooruParser.Outcome outcome = DanbooruParser.Classify(instance.Name, response, notFoundIsAbsence: true);
        if (outcome.Deferred is not null) return new BooruPostDeferred(request.Post, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.NotFound) return new BooruPostNotFound(request.Post, 404);
        if (outcome.Failure is not null) return new BooruPostFailure(request.Post, outcome.Failure);
        try
        {
            BooruPost post = DanbooruParser.ParseSinglePost(instance, response.Body, cancellationToken);
            return post.Id == request.Post ? new BooruPostSnapshot(post)
                : new BooruPostFailure(request.Post, new FailureDetail("wrong-post", "The response describes another post."));
        }
        catch (DanbooruParser.ResponseException exception) { return new BooruPostFailure(request.Post, exception.Detail); }
    }

    private static HostHttpRequest Get(Instance instance, Uri url) => new(instance.SourceId, HostHttpMethod.Get, url,
        new Dictionary<string, string> { ["Accept"] = "application/json" });
}

// Passive framework-only mapping of Danbooru's public JSON field names onto SDK booru records.
// Tag order inside a post: artist, copyright, character, general, meta (then the provider's own order
// inside each field), followed by uncategorized names from the flat "tag_string" as Unknown; the first
// occurrence of a name wins. A malformed post makes the whole response malformed: nothing is dropped,
// truncated or repaired silently.
internal static class DanbooruParser
{
    private const int MaximumTags = 4096;
    private const int DefaultThrottleSeconds = 60;
    private const int DefaultUnavailableSeconds = 5;
    private static readonly TimeSpan MaximumRetryAfter = TimeSpan.FromHours(168);

    internal sealed class ResponseException(FailureDetail detail) : Exception("The booru response is unusable.")
    {
        internal FailureDetail Detail { get; } = detail;
    }

    internal sealed record Outcome(HostHttpDeferred? Deferred, FailureDetail? Failure, bool NotFound);

    private static readonly (string Property, string Count, BooruTagCategory Category)[] TagFields =
    {
        ("tag_string_artist", "tag_count_artist", BooruTagCategory.Artist),
        ("tag_string_copyright", "tag_count_copyright", BooruTagCategory.Copyright),
        ("tag_string_character", "tag_count_character", BooruTagCategory.Character),
        ("tag_string_general", "tag_count_general", BooruTagCategory.General),
        ("tag_string_meta", "tag_count_meta", BooruTagCategory.Meta)
    };

    private static readonly string[] MediaProperties =
    {
        "file_url", "large_file_url", "preview_file_url", "file_ext", "file_size", "image_width", "image_height", "md5"
    };

    // Positive decimal without leading zeros, small enough to fit a 64-bit integer.
    internal static bool ValidPostId(string? id) => id is { Length: > 0 and <= 18 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    // Danbooru's "before id" page value: the posts with a lower id, by descending id.
    internal static string BeforeCursor(string postId) => "b" + postId;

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
    private static ResponseException Malformed() => new(Failed("malformed", "The booru response is not the expected post data."));

    // Maps the HTTP status and content type. A null Failure/Deferred/NotFound means: parse the JSON body.
    internal static Outcome Classify(string name, HostHttpResponse response, bool notFoundIsAbsence)
    {
        int status = response.StatusCode;
        if (status == 200)
        {
            if (response.Body is null || response.Body.Length > SdkLimits.MaximumMetadataBytes)
                return new Outcome(null, Failed("too-large", "The response exceeds the metadata size limit.", status), false);
            if (!IsJson(response.Headers))
                return new Outcome(null, Failed("not-json", "The response is not JSON.", status), false);
            return new Outcome(null, null, false);
        }
        switch (status)
        {
            case 404:
                if (!notFoundIsAbsence)
                    return new Outcome(null, Failed("not-found", $"{name} did not find the requested resource.", status), false);
                return IsConfirmedPostAbsence(response)
                    ? new Outcome(null, null, true)
                    : new Outcome(null, Failed("http-404", $"{name} returned HTTP 404.", status), false);
            case 410:
                return notFoundIsAbsence ? new Outcome(null, Failed("http-410", $"{name} returned HTTP 410.", status), false)
                    : new Outcome(null, Failed("page-limit", $"{name} does not serve this page.", status), false);
            case 429:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultThrottleSeconds), "provider-throttled", status), null, false);
            case 502:
            case 503:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultUnavailableSeconds), "provider-unavailable", status), null, false);
            case 401:
            case 403:
                return new Outcome(null, Failed("access-denied", $"{name} denied access to this public request.", status), false);
            case >= 300 and < 400:
                return new Outcome(null, Failed("redirect", $"{name} answered with a redirect, which is not followed.", status), false);
            default:
                return new Outcome(null, Failed("http-" + status.ToString(CultureInfo.InvariantCulture), $"{name} returned an unexpected HTTP status.", status), false);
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

    private static bool IsConfirmedPostAbsence(HostHttpResponse response)
    {
        if (!IsJson(response.Headers) || response.Body is not { Length: > 0 and <= SdkLimits.MaximumMetadataBytes })
            return false;
        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body, new JsonDocumentOptions { MaxDepth = 32 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("success", out JsonElement success) || success.ValueKind != JsonValueKind.False)
                return false;
            if (root.TryGetProperty("error", out JsonElement error) && error.ValueKind != JsonValueKind.Null)
            {
                if (error.ValueKind != JsonValueKind.String) return false;
                string? code = error.GetString()?.Trim();
                return string.Equals(code, "ActiveRecord::RecordNotFound", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(code, "RecordNotFound", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(code, "NotFound", StringComparison.OrdinalIgnoreCase);
            }
            if (!root.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.String)
                return false;
            string? text = message.GetString()?.Trim().TrimEnd('.');
            return string.Equals(text, "That record was not found", StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, "not found", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private static DateTimeOffset RetryAt(IReadOnlyDictionary<string, string>? headers, int defaultSeconds)
    {
        DateTimeOffset now = Now();
        string? value = Header(headers, "Retry-After")?.Trim();
        if (!string.IsNullOrEmpty(value))
        {
            if (value.All(char.IsAsciiDigit))
            {
                // Too many digits for a 64-bit integer is simply "very long": the host-aligned 168 hour cap applies.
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

    private static JsonDocument Parse(DanbooruPlugin.Instance instance, byte[] body)
    {
        try
        {
            return JsonDocument.Parse(body, new JsonDocumentOptions
            {
                MaxDepth = 32,
                // AIBooru rejects ambiguous JSON claims, including repeated rating and tag fields.
                AllowDuplicateProperties = !instance.IsAIBooru
            });
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException) { throw Malformed(); }
    }

    internal static IReadOnlyList<BooruPost> ParseSearch(DanbooruPlugin.Instance instance, byte[] body, int limit, CancellationToken cancellationToken)
    {
        using JsonDocument document = Parse(instance, body);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw Malformed();
        if (document.RootElement.GetArrayLength() > limit)
            throw new ResponseException(Failed("too-many-posts", "The response holds more posts than the requested limit."));
        List<BooruPost> posts = new();
        HashSet<string> ids = new(StringComparer.Ordinal);
        try
        {
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                BooruPost post = ParsePost(instance, element);
                if (!ids.Add(post.Id.PostId)) throw Malformed();
                posts.Add(post);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or InvalidDataException)
        { throw Malformed(); }
        return posts;
    }

    internal static BooruPost ParseSinglePost(DanbooruPlugin.Instance instance, byte[] body, CancellationToken cancellationToken)
    {
        using JsonDocument document = Parse(instance, body);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw Malformed();
        cancellationToken.ThrowIfCancellationRequested();
        try { return ParsePost(instance, document.RootElement); }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or InvalidDataException)
        { throw Malformed(); }
    }

    private static BooruPost ParsePost(DanbooruPlugin.Instance instance, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Malformed();
        if (!element.TryGetProperty("id", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.Number
            || !idElement.TryGetInt64(out long id) || id <= 0) throw Malformed();
        string postId = id.ToString(CultureInfo.InvariantCulture);
        if (instance.IsAIBooru && !ValidPostId(postId)) throw Malformed();
        BooruFieldPresence fields = BooruFieldPresence.None;

        DateTimeOffset? createdAt = null;
        if (element.TryGetProperty("created_at", out JsonElement created))
        {
            fields |= BooruFieldPresence.CreatedAt;
            string? text = StringOrNull(created);
            if (text is not null) createdAt = ParseTimestamp(text);
        }

        BooruRating rating = BooruRating.Unknown;
        string? rawRating = null;
        if (element.TryGetProperty("rating", out JsonElement ratingElement))
        {
            fields |= BooruFieldPresence.Rating;
            string? text = StringOrNull(ratingElement);
            if (text is not null)
            {
                rating = text switch { "g" => BooruRating.General, "s" => BooruRating.Sensitive, "q" => BooruRating.Questionable, "e" => BooruRating.Explicit, _ => BooruRating.Unknown };
                if (rating == BooruRating.Unknown || instance.IsAIBooru)
                {
                    if (text.Length > 16) throw Malformed();
                    rawRating = text;
                }
            }
        }

        int? score = null;
        if (element.TryGetProperty("score", out JsonElement scoreElement)) { fields |= BooruFieldPresence.Score; score = IntOrNull(scoreElement); }
        int? favorites = null;
        if (element.TryGetProperty("fav_count", out JsonElement favoriteElement))
        {
            fields |= BooruFieldPresence.FavoriteCount;
            favorites = IntOrNull(favoriteElement);
            if (favorites < 0) throw Malformed();
        }

        IReadOnlyList<BooruTag>? tags = ParseTags(element, ref fields, out bool tagsIncomplete);

        string? sourceClaim = null;
        if (element.TryGetProperty("source", out JsonElement sourceElement))
        {
            fields |= BooruFieldPresence.SourceClaim;
            sourceClaim = StringOrNull(sourceElement);
            if (sourceClaim?.Length > 4096) throw Malformed();
        }

        bool isDeleted = false;
        if (element.TryGetProperty("is_deleted", out JsonElement deletedElement) && BoolOrNull(deletedElement) is bool deleted)
        { fields |= BooruFieldPresence.IsDeleted; isDeleted = deleted; }
        bool isBanned = false;
        if (element.TryGetProperty("is_banned", out JsonElement bannedElement) && BoolOrNull(bannedElement) is bool banned)
        { fields |= BooruFieldPresence.IsBanned; isBanned = banned; }

        IReadOnlyList<BooruMediaVariant>? media = ParseMedia(instance, element, ref fields);

        return new BooruPost(new BooruPostId(instance.SourceId, postId), fields, new Uri($"https://{instance.MetadataHost}/posts/{postId}"),
            createdAt, rating, rawRating, score, favorites, tags, media, sourceClaim, isDeleted, isBanned)
            { TagsIncomplete = tagsIncomplete };
    }

    private static IReadOnlyList<BooruTag>? ParseTags(JsonElement element, ref BooruFieldPresence fields, out bool incomplete)
    {
        List<(string Text, BooruTagCategory Category)> sources = new();
        foreach (var (property, _, category) in TagFields)
            if (element.TryGetProperty(property, out JsonElement value) && StringOrNull(value) is string text)
                sources.Add((text, category));
        // Categories supply labels, not a reason to discard tags reported in the full list.
        // A null property is not evidence that the post has no tags.
        if (element.TryGetProperty("tag_string", out JsonElement all) && StringOrNull(all) is string full)
            sources.Add((full, BooruTagCategory.Unknown));
        List<BooruTag> tags = new();
        HashSet<string> names = new(StringComparer.Ordinal);
        Span<int> counts = stackalloc int[6];
        foreach ((string text, BooruTagCategory category) in sources)
            foreach (string name in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Encoding.UTF8.GetByteCount(name) > 256 || name.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))) throw Malformed();
                if (!names.Add(name)) continue;
                if (tags.Count >= MaximumTags) throw Malformed();
                tags.Add(new BooruTag(name, category));
                counts[(int)category]++;
            }
        // Full-list-only tags can cover missing category labels, but each can cover only one
        // missing tag. An inconsistent count removes tag authority, not the rating or withdrawal.
        incomplete = !TryTagCount(element, "tag_count", out int total) || total > tags.Count;
        long missing = 0;
        foreach (var (_, count, category) in TagFields)
        {
            if (!TryTagCount(element, count, out int reported)) incomplete = true;
            else missing += Math.Max(0, reported - counts[(int)category]);
        }
        incomplete |= missing > counts[(int)BooruTagCategory.Unknown];
        if (sources.Count == 0 && !incomplete) return null;
        fields |= BooruFieldPresence.Tags;
        return tags;
    }

    private static bool TryTagCount(JsonElement element, string property, out int count)
    {
        count = 0;
        return !element.TryGetProperty(property, out JsonElement value) || value.ValueKind == JsonValueKind.Null
            || value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out count) && count >= 0;
    }

    private static IReadOnlyList<BooruMediaVariant>? ParseMedia(DanbooruPlugin.Instance instance, JsonElement element, ref BooruFieldPresence fields)
    {
        if (!MediaProperties.Any(property => element.TryGetProperty(property, out _))) return null;
        fields |= BooruFieldPresence.Media;
        List<BooruMediaVariant> variants = new();

        string? fileUrl = Text(element, "file_url");
        string? largeUrl = Text(element, "large_file_url");
        string? previewUrl = Text(element, "preview_file_url");
        string? extension = Text(element, "file_ext");
        string? md5 = Text(element, "md5");
        long? size = element.TryGetProperty("file_size", out JsonElement sizeElement) ? LongOrNull(sizeElement) : null;
        int? width = element.TryGetProperty("image_width", out JsonElement widthElement) ? IntOrNull(widthElement) : null;
        int? height = element.TryGetProperty("image_height", out JsonElement heightElement) ? IntOrNull(heightElement) : null;
        if (size < 0 || width <= 0 || height <= 0) throw Malformed();
        string? base64Md5 = md5 is null ? null : Md5(md5);
        string? dotted = extension is { Length: > 0 and <= 32 } && extension.All(char.IsAsciiLetterOrDigit) ? "." + extension : null;

        Uri? original = CdnUri(instance, fileUrl);
        if (!string.IsNullOrEmpty(fileUrl) || dotted is not null || size is not null || width is not null || height is not null || base64Md5 is not null)
            variants.Add(new BooruMediaVariant(BooruMediaRole.Original, original, dotted, size, width, height, base64Md5));
        // Danbooru can repeat the original address in a display field.
        Uri? sample = CdnUri(instance, largeUrl);
        Uri? preview = CdnUri(instance, previewUrl);
        string? originalExtension = dotted ?? (original is null ? null : Path.GetExtension(original.AbsolutePath));
        BooruMediaVariant? video = null;
        if (sample != original && sample is not null && IsVideoExtension(Path.GetExtension(sample.AbsolutePath)))
            video = new(BooruMediaRole.Sample, sample);
        else if (originalExtension?.ToLowerInvariant() is ".zip" or ".ugoira" or ".webm" or ".mp4")
            video = FindVideoSample(instance, element, original);

        if (video is not null)
        {
            variants.Add(video);
            if (preview is null && sample != original && sample is not null && sample != video.Url
                && Path.GetExtension(sample.AbsolutePath).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp")
                variants.Add(new(BooruMediaRole.Preview, sample));
            else if (!string.IsNullOrEmpty(previewUrl) && (preview is null || preview != original))
                variants.Add(new(BooruMediaRole.Preview, preview));
        }
        else
        {
            if (!string.IsNullOrEmpty(largeUrl) && !string.Equals(largeUrl, fileUrl, StringComparison.Ordinal)
                && (sample is null || sample != original))
                variants.Add(new(BooruMediaRole.Sample, sample));
            if (!string.IsNullOrEmpty(previewUrl) && (preview is null || preview != original))
                variants.Add(new(BooruMediaRole.Preview, preview));
        }
        return variants;
    }

    private static BooruMediaVariant? FindVideoSample(DanbooruPlugin.Instance instance, JsonElement post, Uri? original)
    {
        if (post.TryGetProperty("media_asset", out JsonElement asset) && asset.ValueKind == JsonValueKind.Object
            && ReadVariants(asset) is { } nested) return nested;
        return ReadVariants(post);

        BooruMediaVariant? ReadVariants(JsonElement parent)
        {
            if (!parent.TryGetProperty("variants", out JsonElement array) || array.ValueKind != JsonValueKind.Array) return null;
            foreach (JsonElement entry in array.EnumerateArray().Take(32))
            {
                if (entry.ValueKind != JsonValueKind.Object || OptionalText(entry, "type") is not { Length: > 0 } type
                    || type.Equals("original", StringComparison.OrdinalIgnoreCase)
                    || CdnUri(instance, OptionalText(entry, "url")) is not { } uri || uri == original) continue;
                string pathExtension = Path.GetExtension(uri.AbsolutePath);
                string extension = OptionalText(entry, "file_ext") is { } ext ? "." + ext : pathExtension;
                if (!IsVideoExtension(extension)
                    || (pathExtension.Length > 0 && !pathExtension.Equals(extension, StringComparison.OrdinalIgnoreCase))) continue;
                return new(BooruMediaRole.Sample, uri, extension.ToLowerInvariant(),
                    PositiveNumber(entry, "file_size"), PositiveDimension(entry, "width"), PositiveDimension(entry, "height"));
            }
            return null;
        }
    }

    private static bool IsVideoExtension(string extension) => extension.ToLowerInvariant() is ".webm" or ".mp4";

    private static string? OptionalText(JsonElement element, string key) =>
        element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? PositiveNumber(JsonElement element, string key) =>
        element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number) && number > 0 ? number : null;

    private static int? PositiveDimension(JsonElement element, string key) =>
        PositiveNumber(element, key) is long size && size <= int.MaxValue ? (int)size : null;

    // Only an absolute default-port https address on the declared media host is used; anything else is dropped.
    private static Uri? CdnUri(DanbooruPlugin.Instance instance, string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 2048) return null;
        if (instance.IsAIBooru)
        {
            if (text.Any(character => char.IsControl(character) || char.IsWhiteSpace(character) || character == '\\')) return null;
            if (text.StartsWith("//", StringComparison.Ordinal)) text = "https:" + text;
            const string https = "https://";
            if (!text.StartsWith(https, StringComparison.OrdinalIgnoreCase)) return null;
            ReadOnlySpan<char> authority = text.AsSpan(https.Length);
            int separator = authority.IndexOfAny('/', '?', '#');
            if (separator >= 0) authority = authority[..separator];
            if (!authority.Equals(instance.MediaHost, StringComparison.OrdinalIgnoreCase)
                && !authority.Equals(instance.MediaHost + ":443", StringComparison.OrdinalIgnoreCase)) return null;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort && uri.Fragment.Length == 0
            && string.Equals(uri.IdnHost, instance.MediaHost, StringComparison.OrdinalIgnoreCase) ? uri : null;
    }

    private static string Md5(string hex)
    {
        if (hex.Length != 32 || !hex.All(char.IsAsciiHexDigit)) throw Malformed();
        return Convert.ToBase64String(Convert.FromHexString(hex));
    }

    private static readonly string[] TimestampFormats =
    {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK"
    };

    private static DateTimeOffset ParseTimestamp(string text)
        => DateTimeOffset.TryParseExact(text, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset value)
            ? value : throw Malformed();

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

    private static bool? BoolOrNull(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Malformed()
    };
}
