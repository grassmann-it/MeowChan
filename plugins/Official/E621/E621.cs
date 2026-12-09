// This is a complete editable drop-in source: only framework + MeowChan.PluginSdk references.
// This SDK 1.2.0 plugin declares "e621" and "e926" for typed post search and single-post reads.
// The e926 parser requires the provider's safe rating ("s"). Both sources declare optional Basic
// account access for search, single-post reads and watchers. The host keeps account values and handles
// credential delivery, the User-Agent, shared family pacing, retries and media downloads. The plugin
// requests metadata through IHostHttp and returns provider claims.
//
// Both sources declare DecimalPostId and require strictly descending ids. The host's query syntax
// allows literal tags, exclusions and a rating term. The adapter sends "page=b<id>" for BeforePostId
// and "page=<n>" for numbered pages. A full page sets NextBeforePostId to its lowest id. A short
// page ends the current pass. A page that violates the order or the exclusive cursor bound fails.
//
// SDK 1.2.0 has no dedicated species or lore tag category. In grouped tag objects, both map to General
// and keep their provider spelling; retired "invalid" tags are omitted; unknown category arrays map to
// Unknown. In flat tag arrays ("tags": [...]), the provider names no category, so every tag maps to
// Unknown. Outgoing requests do not ask for an extended response mode without upstream contract review.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialSources.E621;

public sealed class E621Plugin : IBooruSourcePlugin
{
    private static readonly SettingsSchema EmptySettings = new("1", Array.Empty<SettingDefinition>());
    private static readonly PluginDescription Description = new("meowchan.official.e621", "e621 and e926", "1.0.0", SdkContract.Version,
        "Official e621 and e926 source: typed post search and single-post metadata with original, sample and preview media claims.",
        new SourceDescription[] { Describe(E621Parser.E621), Describe(E621Parser.E926) },
        Array.Empty<FilterDescription>(), EmptySettings,
        new InformationEntry[] { new("access", "Access and tags", InformationKind.Text,
            "Read-only access with an optional account managed by MeowChan. Tags are e621's provider tags (source tags), never private tags. " +
            "Species and lore tags are shown as general tags. Ratings, scores, sizes and hashes are provider claims. " +
            "e926 is the provider's safe-for-work view; it lists only rating s posts. " +
            "Original files are acquired by MeowChan's media queue, not by this plugin.") },
        Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/grassmann-it/MeowChan"));

    private const int MaximumTagTerms = 2;
    private const int MaximumPage = 750;
    private const int MaximumLimit = 100;

    private static SourceDescription Describe(E621Parser.Profile profile) =>
        new(profile.SourceId, profile.Name, new Uri($"https://{profile.MetadataHost}/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews,
            Array.Empty<UrlRoute>(),
            [
                new(profile.MetadataHost, HttpHostPurpose.Metadata),
                new(E621Parser.MediaHost, HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia),
                .. profile.SafeOnly ? new[] { new HttpHostDeclaration(E621Parser.SafeMediaHost,
                    HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia) } : Array.Empty<HttpHostDeclaration>()
            ], EmptySettings, PostOrderKind.DecimalPostId)
        {
            Maturity = SourceMaturity.Experimental,
            Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
                [new("login", BooruAccountFieldKind.LoginName, "Username", true),
                 new("api-key", BooruAccountFieldKind.ApiKey, "API key", true)],
                BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
                new Uri($"https://{profile.MetadataHost}/help/api")),
            BooruProfile = new BooruSourceProfile(
                [
                    new(BooruEndpointKind.Search, "/posts.json",
                    [
                        new("tags", BooruParameterKind.TagQuery, Required: true),
                        new("page", BooruParameterKind.PageOrBeforeCursor, Required: true),
                        new("limit", BooruParameterKind.Limit, Required: true)
                    ]),
                    new(BooruEndpointKind.Post, "/posts/{post}.json", [])
                ],
                new BooruQueryRules(MaximumTagTerms,
                    profile.SafeOnly ? ["s", "safe"] : ["s", "q", "e", "safe", "questionable", "explicit"]),
                [BooruTagCategory.General, BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character, BooruTagCategory.Meta],
                profile.SafeOnly ? [BooruRating.General] : [BooruRating.General, BooruRating.Questionable, BooruRating.Explicit],
                MaximumPage, MaximumLimit)
        };

    public PluginDescription Describe() => Description;

    public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        E621Parser.Profile? profile = request is null ? null : E621Parser.Find(request.SourceId);
        if (request is null || profile is null)
            return new BooruSearchFailure(request?.SourceId ?? E621Parser.E621.SourceId, new FailureDetail("invalid-request", "The search request is not valid for this source."));
        // Check the provider's cursor format before the generic request validator.
        if (request.BeforePostId is not null && !E621Parser.ValidPostId(request.BeforePostId))
            return new BooruSearchFailure(request.SourceId, new FailureDetail("invalid-cursor", "The cursor is not an e621 post id."));
        if (SdkValidation.ValidateBooruSearchRequest(request, Description.Sources.Single(source => source.SourceId == profile.SourceId)).Count != 0)
            return new BooruSearchFailure(request.SourceId, new FailureDetail("invalid-request", "The search request is not valid for this source."));
        string page = request.BeforePostId is null
            ? request.Page.ToString(CultureInfo.InvariantCulture)
            : E621Parser.BeforeCursor(request.BeforePostId);
        HostHttpResult result = await context.Http.SendAsync(Get(profile, new Uri(
            $"https://{profile.MetadataHost}/posts.json?tags={Uri.EscapeDataString(request.Query)}&page={page}&limit={request.Limit.ToString(CultureInfo.InvariantCulture)}")),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruSearchDeferred(request.SourceId, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruSearchFailure(request.SourceId, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        E621Parser.Outcome outcome = E621Parser.Classify(response, notFoundIsAbsence: false);
        if (outcome.Deferred is not null) return new BooruSearchDeferred(request.SourceId, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.Failure is not null) return new BooruSearchFailure(request.SourceId, outcome.Failure);
        try
        {
            IReadOnlyList<BooruPost> posts = E621Parser.ParseSearch(profile, response.Body, request.Limit, cancellationToken);
            if (!E621Parser.StrictlyDescending(posts, request.BeforePostId))
                return new BooruSearchFailure(request.SourceId, new FailureDetail("unexpected-order", "e621 did not list the posts by descending id."));
            // The response has no last-page marker. A short page ends this pass, and a full page
            // continues below its lowest id.
            bool isEnd = posts.Count < request.Limit;
            string? next = isEnd ? null : posts[^1].Id.PostId;
            return new BooruSearchSnapshot(new BooruSearchPage(request.SourceId, request.Query, request.Page, posts, isEnd, next));
        }
        catch (E621Parser.ResponseException exception) { return new BooruSearchFailure(request.SourceId, exception.Detail); }
    }

    public async Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        E621Parser.Profile? profile = request?.Post is null ? null : E621Parser.Find(request.Post.SourceId);
        if (request?.Post is null || profile is null)
            return new BooruPostFailure(request?.Post ?? new BooruPostId(E621Parser.E621.SourceId, string.Empty), new FailureDetail("invalid-request", "The post request is not valid for this source."));
        if (!E621Parser.ValidPostId(request.Post.PostId))
            return new BooruPostFailure(request.Post, new FailureDetail("post-id", "A post id is a positive decimal number without leading zeros."));
        HostHttpResult result = await context.Http.SendAsync(Get(profile, new Uri(
            $"https://{profile.MetadataHost}/posts/{request.Post.PostId}.json")), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new BooruPostDeferred(request.Post, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new BooruPostFailure(request.Post, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        E621Parser.Outcome outcome = E621Parser.Classify(response, notFoundIsAbsence: true);
        if (outcome.Deferred is not null) return new BooruPostDeferred(request.Post, outcome.Deferred.RetryAt, outcome.Deferred.ReasonCode, outcome.Deferred.HttpStatusCode);
        if (outcome.NotFound) return new BooruPostNotFound(request.Post, 404);
        if (outcome.Failure is not null) return new BooruPostFailure(request.Post, outcome.Failure);
        try
        {
            BooruPost post = E621Parser.ParseSinglePost(profile, response.Body, cancellationToken);
            return post.Id == request.Post ? new BooruPostSnapshot(post)
                : new BooruPostFailure(request.Post, new FailureDetail("wrong-post", "The response describes another post."));
        }
        catch (E621Parser.ResponseException exception) { return new BooruPostFailure(request.Post, exception.Detail); }
    }

    private static HostHttpRequest Get(E621Parser.Profile profile, Uri url) => new(profile.SourceId, HostHttpMethod.Get, url,
        new Dictionary<string, string> { ["Accept"] = "application/json" });
}

// Passive framework-only mapping of e621's public JSON field names onto SDK booru records.
// A search array can be wrapped in "posts" and a single post in "post". Categorized tags are read
// in artist, copyright, character, species, general, meta and lore order, followed by unknown category
// arrays as Unknown (retired "invalid" tags are omitted); flat tag arrays map every tag to Unknown.
// Within each list the provider order is preserved and the first occurrence of a name wins. A post the
// parser rejects makes the whole response fail.
internal static class E621Parser
{
    internal const string MediaHost = "static1.e621.net";
    internal const string SafeMediaHost = "static1.e926.net";
    private const int MaximumTags = 4096;
    private const int DefaultThrottleSeconds = 60;
    private const int DefaultUnavailableSeconds = 5;
    private static readonly TimeSpan MaximumRetryAfter = TimeSpan.FromHours(168);

    internal sealed record Profile(string SourceId, string Name, string MetadataHost, bool SafeOnly);

    internal static readonly Profile E621 = new("e621", "e621", "e621.net", SafeOnly: false);
    internal static readonly Profile E926 = new("e926", "e926", "e926.net", SafeOnly: true);

    internal static Profile? Find(string? sourceId) => sourceId switch { "e621" => E621, "e926" => E926, _ => null };

    internal sealed class ResponseException(FailureDetail detail) : Exception("The e621 response is unusable.")
    {
        internal FailureDetail Detail { get; } = detail;
    }

    internal sealed record Outcome(HostHttpDeferred? Deferred, FailureDetail? Failure, bool NotFound);

    private static readonly (string Property, BooruTagCategory Category)[] TagFields =
    {
        ("artist", BooruTagCategory.Artist), ("copyright", BooruTagCategory.Copyright),
        ("character", BooruTagCategory.Character), ("species", BooruTagCategory.General),
        ("general", BooruTagCategory.General), ("meta", BooruTagCategory.Meta), ("lore", BooruTagCategory.General)
    };

    // Positive decimal without leading zeros, small enough to fit a 64-bit integer.
    internal static bool ValidPostId(string? id) =>
        id is { Length: > 0 and <= SdkLimits.MaximumBooruPostIdDigits } && id[0] != '0' && id.All(char.IsAsciiDigit);

    // e621's "before id" page value: the posts with a lower id, by descending id.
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
    private static ResponseException Malformed() => new(Failed("malformed", "The e621 response is not the expected post data."));

    // A bounded HTTP 200 application/json response proceeds to JSON parsing. An HTTP 404
    // reports absence on a single-post read. HTTP 421 and 429 indicate throttling.
    internal static Outcome Classify(HostHttpResponse response, bool notFoundIsAbsence)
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
                    return new Outcome(null, Failed("not-found", "e621 did not find the requested resource.", status), false);
                return IsConfirmedPostAbsence(response)
                    ? new Outcome(null, null, true)
                    : new Outcome(null, Failed("http-404", "e621 returned HTTP 404.", status), false);
            case 410:
                return notFoundIsAbsence ? new Outcome(null, Failed("http-410", "e621 returned HTTP 410.", status), false)
                    : new Outcome(null, Failed("page-limit", "e621 does not serve this page.", status), false);
            case 421:
            case 429:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultThrottleSeconds), "provider-throttled", status), null, false);
            case 502:
            case 503:
            case 504:
                return new Outcome(new HostHttpDeferred(RetryAt(response.Headers, DefaultUnavailableSeconds), "provider-unavailable", status), null, false);
            case 401:
            case 403:
                return new Outcome(null, Failed("access-denied", "e621 denied access to this public request.", status), false);
            case >= 300 and < 400:
                return new Outcome(null, Failed("redirect", "e621 answered with a redirect, which is not followed.", status), false);
            default:
                return new Outcome(null, Failed("http-" + status.ToString(CultureInfo.InvariantCulture), "e621 returned an unexpected HTTP status.", status), false);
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
            return IsNotFoundText(root, "message") || IsNotFoundText(root, "reason");
        }
        catch (JsonException) { return false; }

        static bool IsNotFoundText(JsonElement root, string property)
        {
            if (!root.TryGetProperty(property, out JsonElement value) || value.ValueKind != JsonValueKind.String)
                return false;
            string? text = value.GetString()?.Trim().TrimEnd('.');
            return string.Equals(text, "not found", StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, "that record was not found", StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, "ActiveRecord::RecordNotFound", StringComparison.OrdinalIgnoreCase);
        }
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

    private static JsonDocument Parse(byte[] body)
    {
        try { return JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException) { throw Malformed(); }
    }

    internal static IReadOnlyList<BooruPost> ParseSearch(Profile profile, byte[] body, int limit, CancellationToken cancellationToken)
    {
        using JsonDocument document = Parse(body);
        JsonElement array = document.RootElement;
        if (array.ValueKind == JsonValueKind.Object) array.TryGetProperty("posts", out array);
        if (array.ValueKind != JsonValueKind.Array) throw Malformed();
        if (array.GetArrayLength() > limit)
            throw new ResponseException(Failed("too-many-posts", "The response holds more posts than the requested limit."));
        List<BooruPost> posts = new();
        HashSet<string> ids = new(StringComparer.Ordinal);
        try
        {
            foreach (JsonElement element in array.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                BooruPost post = ParsePost(profile, element);
                if (!ids.Add(post.Id.PostId)) throw Malformed();
                posts.Add(post);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or InvalidDataException)
        { throw Malformed(); }
        return posts;
    }

    internal static BooruPost ParseSinglePost(Profile profile, byte[] body, CancellationToken cancellationToken)
    {
        using JsonDocument document = Parse(body);
        JsonElement element = document.RootElement;
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("post", out JsonElement wrapped))
            element = wrapped;
        cancellationToken.ThrowIfCancellationRequested();
        try { return ParsePost(profile, element); }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or InvalidDataException)
        { throw Malformed(); }
    }

    private static BooruPost ParsePost(Profile profile, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Malformed();
        if (!element.TryGetProperty("id", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.Number
            || !idElement.TryGetInt64(out long id)) throw Malformed();
        string postId = id.ToString(CultureInfo.InvariantCulture);
        if (!ValidPostId(postId)) throw Malformed();
        BooruFieldPresence fields = BooruFieldPresence.None;

        DateTimeOffset? createdAt = null;
        if (element.TryGetProperty("created_at", out JsonElement created))
        {
            fields |= BooruFieldPresence.CreatedAt;
            string? text = StringOrNull(created);
            if (text is not null) createdAt = ParseTimestamp(text);
        }

        // The provider's s (safe), q (questionable) and e (explicit) map to General, Questionable and Explicit.
        BooruRating rating = BooruRating.Unknown;
        string? rawRating = null;
        if (element.TryGetProperty("rating", out JsonElement ratingElement))
        {
            fields |= BooruFieldPresence.Rating;
            string? text = StringOrNull(ratingElement);
            if (text is not null)
            {
                rating = text switch { "s" => BooruRating.General, "q" => BooruRating.Questionable, "e" => BooruRating.Explicit, _ => BooruRating.Unknown };
                if (rating == BooruRating.Unknown)
                {
                    if (text.Length > 16) throw Malformed();
                    rawRating = text;
                }
            }
        }
        if (profile.SafeOnly && rating != BooruRating.General) throw Malformed();

        // The legacy response puts score and favorites at the top level.
        JsonElement stats = element;
        Section(element, "stats", ref stats);
        int? score = null;
        if (stats.TryGetProperty("score", out JsonElement scoreElement))
        {
            fields |= BooruFieldPresence.Score;
            if (scoreElement.ValueKind == JsonValueKind.Object)
                score = scoreElement.TryGetProperty("total", out JsonElement total) ? IntOrNull(total) : null;
            else if (scoreElement.ValueKind != JsonValueKind.Null) throw Malformed();
        }
        int? favorites = null;
        if (stats.TryGetProperty("fav_count", out JsonElement favoriteElement))
        {
            fields |= BooruFieldPresence.FavoriteCount;
            favorites = IntOrNull(favoriteElement);
            if (favorites < 0) throw Malformed();
        }

        IReadOnlyList<BooruTag>? tags = ParseTags(element, ref fields, out bool tagsIncomplete);

        // The first nonempty string in "sources" becomes the inert source claim.
        string? sourceClaim = null;
        if (element.TryGetProperty("sources", out JsonElement sourcesElement))
        {
            fields |= BooruFieldPresence.SourceClaim;
            if (sourcesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in sourcesElement.EnumerateArray())
                {
                    string? text = StringOrNull(entry);
                    if (sourceClaim is null && !string.IsNullOrEmpty(text)) sourceClaim = text;
                }
            }
            else if (sourcesElement.ValueKind != JsonValueKind.Null) throw Malformed();
            if (sourceClaim?.Length > 4096) throw Malformed();
        }

        bool isDeleted = false;
        if (element.TryGetProperty("flags", out JsonElement flags) && flags.ValueKind == JsonValueKind.Object
            && flags.TryGetProperty("deleted", out JsonElement deletedElement) && BoolOrNull(deletedElement) is bool deleted)
        { fields |= BooruFieldPresence.IsDeleted; isDeleted = deleted; }

        IReadOnlyList<BooruMediaVariant>? media = ParseMedia(profile, element, isDeleted, ref fields);

        return new BooruPost(new BooruPostId(profile.SourceId, postId), fields, new Uri($"https://{profile.MetadataHost}/posts/{postId}"),
            createdAt, rating, rawRating, score, favorites, tags, media, sourceClaim, isDeleted, false)
        { TagsIncomplete = tagsIncomplete };
    }

    private static bool IsKnownTagField(string property) => property is "artist" or "copyright"
        or "character" or "species" or "general" or "meta" or "lore";

    private static ReadOnlyCollection<BooruTag>? ParseTags(JsonElement element, ref BooruFieldPresence fields, out bool incomplete)
    {
        incomplete = false;
        int tagProperties = 0;
        JsonElement tagObject = default;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.NameEquals("tags"))
            {
                tagObject = property.Value;
                tagProperties++;
            }
        }
        if (tagProperties != 1 || tagObject.ValueKind == JsonValueKind.Null) return null;
        List<BooruTag> tags = new();
        HashSet<string> names = new(StringComparer.Ordinal);
        if (tagObject.ValueKind == JsonValueKind.Array)
        {
            // A flat tag array carries no provider category labels.
            AddTags(tagObject, BooruTagCategory.Unknown);
        }
        else if (tagObject.ValueKind == JsonValueKind.Object)
        {
            bool observed = false;
            // A repeated property name makes the grouping ambiguous: every occurrence is read and the
            // list is published as incomplete, so a tag rule never trusts it as the full tag set.
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonProperty entry in tagObject.EnumerateObject())
                if (!seen.Add(entry.Name)) incomplete = true;
            // The "invalid" list holds retired tags and is deliberately not read.
            // Known categories are read first so their labels win over any unknown category array.
            foreach ((string property, BooruTagCategory category) in TagFields)
                foreach (JsonProperty entry in tagObject.EnumerateObject())
                    if (entry.NameEquals(property) && entry.Value.ValueKind != JsonValueKind.Null)
                    {
                        observed = true;
                        AddTags(entry.Value, category);
                    }
            foreach (JsonProperty entry in tagObject.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.Null || IsKnownTagField(entry.Name))
                    continue;
                if (string.Equals(entry.Name, "invalid", StringComparison.Ordinal))
                {
                    if (entry.Value.ValueKind == JsonValueKind.Array) observed = true;
                    continue;
                }
                if (entry.Value.ValueKind == JsonValueKind.Array)
                {
                    observed = true;
                    AddTags(entry.Value, BooruTagCategory.Unknown);
                }
            }
            if (!observed)
            {
                incomplete = false;
                return null;
            }
        }
        else throw Malformed();
        fields |= BooruFieldPresence.Tags;
        return tags.AsReadOnly();

        void AddTags(JsonElement list, BooruTagCategory category)
        {
            if (list.ValueKind != JsonValueKind.Array) throw Malformed();
            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) throw Malformed();
                string name = item.GetString() ?? throw Malformed();
                if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > 256 || name.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))) throw Malformed();
                if (!names.Add(name)) continue;
                if (tags.Count >= MaximumTags) throw Malformed();
                tags.Add(new BooruTag(name, category));
            }
        }
    }

    private static ReadOnlyCollection<BooruMediaVariant>? ParseMedia(Profile profile, JsonElement element, bool isDeleted, ref BooruFieldPresence fields)
    {
        JsonElement files = element, file = default, meta = default, sample = default, preview = default;
        bool nested = Section(element, "files", ref files);
        bool hasFile = Section(files, nested ? "original" : "file", ref file);
        bool hasMeta = nested ? Section(files, "meta", ref meta) : hasFile;
        if (!nested) meta = file;
        bool hasSample = Section(files, "sample", ref sample), hasPreview = Section(files, "preview", ref preview);
        // A withdrawal also clears the media from an earlier observation of this post.
        if (!isDeleted && !hasFile && !hasMeta && !hasSample && !hasPreview) return null;
        fields |= BooruFieldPresence.Media;
        List<BooruMediaVariant> variants = new();

        string? fileUrl = null;
        Uri? original = null;
        if (hasFile || hasMeta)
        {
            fileUrl = hasFile ? Text(file, "url") : null;
            string? extension = hasMeta ? Text(meta, "ext") : null;
            string? md5 = hasMeta ? Text(meta, "md5") : null;
            long? size = hasMeta && meta.TryGetProperty("size", out JsonElement sizeElement) ? LongOrNull(sizeElement) : null;
            int? width = hasFile && file.TryGetProperty("width", out JsonElement widthElement) ? IntOrNull(widthElement) : null;
            int? height = hasFile && file.TryGetProperty("height", out JsonElement heightElement) ? IntOrNull(heightElement) : null;
            if (size < 0 || width <= 0 || height <= 0) throw Malformed();
            string? base64Md5 = md5 is null ? null : Md5(md5);
            string? dotted = extension is { Length: > 0 and <= 32 } && extension.All(char.IsAsciiLetterOrDigit) ? "." + extension : null;
            original = isDeleted ? null : CdnUri(profile, fileUrl);
            if (!string.IsNullOrEmpty(fileUrl) || dotted is not null || size is not null || width is not null || height is not null || base64Md5 is not null)
                variants.Add(new BooruMediaVariant(BooruMediaRole.Original, original, dotted, size, width, height, base64Md5));
        }
        if (isDeleted) return variants.AsReadOnly();

        // A post without a sample answers "has": false and a null url; the original address is not a sample.
        bool sampleDisabled = nested
            ? hasMeta && meta.TryGetProperty("has_sample", out JsonElement has) && BoolOrNull(has) == false
            : hasSample && sample.TryGetProperty("has", out has) && BoolOrNull(has) == false;
        if (hasSample && !sampleDisabled)
        {
            Uri? direct = nested ? null : CdnUri(profile, Text(sample, "url"));
            BooruMediaVariant? alternate = nested || (direct != original && VideoExtension(direct) is not null)
                ? null : FindVideoSample(profile, sample, original);
            if (alternate is not null)
            {
                variants.Add(alternate);
                if ((!hasPreview || string.IsNullOrEmpty(Text(preview, "url"))) && direct != original
                    && direct is not null && Path.GetExtension(direct.AbsolutePath).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp")
                {
                    variants.Add(new(BooruMediaRole.Preview, direct));
                    hasPreview = false;
                }
            }
            else AddPreview(sample, BooruMediaRole.Sample);
        }
        if (hasPreview) AddPreview(preview, BooruMediaRole.Preview);
        return variants.AsReadOnly();

        void AddPreview(JsonElement section, BooruMediaRole role)
        {
            string? url = nested ? Text(section, "jpg") : Text(section, "url");
            Uri? uri = CdnUri(profile, url);
            if (nested && uri is null && Text(section, "webp") is { Length: > 0 } webp)
            {
                url = webp;
                uri = CdnUri(profile, url);
            }
            if (!string.IsNullOrEmpty(url) && !string.Equals(url, fileUrl, StringComparison.Ordinal)
                && (uri is null || uri != original))
                variants.Add(new BooruMediaVariant(role, uri));
        }
    }

    private static BooruMediaVariant? FindVideoSample(Profile profile, JsonElement sample, Uri? original)
    {
        if (!sample.TryGetProperty("alternates", out JsonElement alternates) || alternates.ValueKind != JsonValueKind.Object)
            return null;
        BooruMediaVariant? best = null;
        long bestPixels = long.MaxValue;
        foreach (JsonProperty property in alternates.EnumerateObject().Take(24))
        {
            JsonElement alternate = property.Value;
            if (property.Name.Equals("original", StringComparison.OrdinalIgnoreCase)
                || alternate.ValueKind != JsonValueKind.Object
                || !alternate.TryGetProperty("urls", out JsonElement urls) || urls.ValueKind != JsonValueKind.Array) continue;
            int? width = Dimension(alternate, "width"), height = Dimension(alternate, "height");
            if (height is null && property.Name.EndsWith('p') && int.TryParse(property.Name.AsSpan(0, property.Name.Length - 1),
                NumberStyles.None, CultureInfo.InvariantCulture, out int resolution) && resolution > 0) height = resolution;
            long pixels = height is { } h ? (long)(width ?? h) * h : long.MaxValue;
            if (best is not null && pixels >= bestPixels) continue;
            foreach (JsonElement candidate in urls.EnumerateArray().Take(8))
            {
                if (candidate.ValueKind != JsonValueKind.String || CdnUri(profile, candidate.GetString()) is not { } uri
                    || uri == original || VideoExtension(uri) is not { } extension) continue;
                best = new(BooruMediaRole.Sample, uri, extension, Width: width, Height: height);
                bestPixels = pixels;
                break;
            }
        }
        return best;
    }

    private static string? VideoExtension(Uri? uri) => uri is null ? null : Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
    {
        ".webm" => ".webm",
        ".mp4" => ".mp4",
        _ => null
    };

    private static int? Dimension(JsonElement element, string key) =>
        element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int number) && number > 0 ? number : null;

    // A media section is an object; null counts as absent, anything else is malformed.
    private static bool Section(JsonElement element, string name, ref JsonElement section)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return false;
        if (value.ValueKind != JsonValueKind.Object) throw Malformed();
        section = value;
        return true;
    }

    // Only an absolute default-port https address on the declared media host is used; anything else is dropped.
    private static Uri? CdnUri(Profile profile, string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 2048 || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort && uri.Fragment.Length == 0
            && (string.Equals(uri.IdnHost, MediaHost, StringComparison.OrdinalIgnoreCase)
                || profile.SafeOnly && string.Equals(uri.IdnHost, SafeMediaHost, StringComparison.OrdinalIgnoreCase)) ? uri : null;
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
