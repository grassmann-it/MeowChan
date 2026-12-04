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

namespace MeowChan.OfficialSources.Szurubooru;

public sealed class SzurubooruPlugin : IBooruSourcePlugin
{
    // Set this in your local copy before installation, for example "https://booru.example/".
    // Use the HTTPS website origin of an instance whose operator allows anonymous API and media reads.
    private const string InstanceOrigin = "";
    private const string PluginId = "meowchan.official.szurubooru";
    private const string SourcePrefix = "szurubooru.";
    private const int MaximumPage = 200;
    private const int MaximumLimit = 20;
    private static readonly SettingsSchema EmptySettings = new("1", []);
    private static readonly BooruSourceProfile Profile = new(
        [
            new(BooruEndpointKind.Search, "/api/posts/",
            [
                new("query", BooruParameterKind.TagQuery, Required: true),
                new("offset", BooruParameterKind.RecordOffset, Required: true),
                new("limit", BooruParameterKind.Limit, Required: true)
            ]),
            new(BooruEndpointKind.Post, "/api/post/{post}", [])
        ],
        new(6, ["safe", "sketchy", "unsafe"]), [BooruTagCategory.Unknown],
        [BooruRating.General, BooruRating.Questionable, BooruRating.Explicit], MaximumPage, MaximumLimit);

    private readonly SourceDescription? _source;

    public SzurubooruPlugin() : this(InstanceOrigin) { }

    internal SzurubooruPlugin(string instanceOrigin)
    {
        if (!Uri.TryCreate(instanceOrigin, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.') || uri.Host.EndsWith('.')
            || uri.Host.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '-'))
            || SourcePrefix.Length + uri.Host.Length > 128)
            return;

        string enteredOrigin = instanceOrigin.TrimEnd('/');
        string bareOrigin = "https://" + uri.Host;
        if (!string.Equals(enteredOrigin, bareOrigin, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(enteredOrigin, bareOrigin + ":443", StringComparison.OrdinalIgnoreCase))
            return;

        string host = uri.Host.ToLowerInvariant();
        _source = new(SourcePrefix + host, $"Szurubooru ({host})", new Uri($"https://{host}/"),
            SourceCapabilities.PostSearch | SourceCapabilities.Previews | SourceCapabilities.OriginalMedia,
            [], [new(host, HttpHostPurpose.Metadata | HttpHostPurpose.PreviewMedia | HttpHostPurpose.OriginalMedia)], EmptySettings)
        { BooruProfile = Profile, Maturity = SourceMaturity.Experimental };
    }

    public PluginDescription Describe() => new(PluginId, "Szurubooru", "1.0.0", SdkContract.Version,
        "Anonymous, read-only post search and single-post lookup for a user-selected Szurubooru instance.",
        _source is null ? [] : [_source], [], EmptySettings,
        _source is null
            ? [new("block", "Instance required", InformationKind.Text, "Set InstanceOrigin to the HTTPS website origin in your local copy of Szurubooru.cs.")]
            : [],
        Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/rr-/szurubooru/blob/master/doc/API.md"))
    { DeclarationStatus = _source is null ? PluginDeclarationStatus.Blocked : PluginDeclarationStatus.Available };

    public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        if (_source is null || request is null || SdkValidation.ValidateBooruSearchRequest(request, _source).Count != 0
            || request.Page > MaximumPage || request.Limit > MaximumLimit)
            return new BooruSearchFailure(request?.SourceId ?? PluginId, InvalidRequest());

        int offset = (request.Page - 1) * request.Limit;
        string path = FormattableString.Invariant($"/api/posts/?query={Uri.EscapeDataString(request.Query)}&offset={offset}&limit={request.Limit}");
        HostHttpResult result = await GetAsync(_source, path, context, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred wait)
            return new BooruSearchDeferred(request.SourceId, wait.RetryAt, wait.ReasonCode, wait.HttpStatusCode);
        if (result is HostHttpFailure failed) return new BooruSearchFailure(request.SourceId, failed.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        if (response.StatusCode != 200) return new BooruSearchFailure(request.SourceId, HttpFailure(response.StatusCode));

        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
            JsonElement root = document.RootElement;
            if (Text(root, "query") != request.Query || Number(root, "offset") != offset
                || Number(root, "limit") != request.Limit || Number(root, "total") is not long total || total < 0
                || !root.TryGetProperty("results", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array
                || rows.GetArrayLength() > request.Limit)
                return new BooruSearchFailure(request.SourceId, Malformed());

            List<BooruPost> posts = new(rows.GetArrayLength());
            HashSet<string> ids = new(StringComparer.Ordinal);
            foreach (JsonElement row in rows.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadPost(_source, row) is not { } post || !ids.Add(post.Id.PostId))
                    return new BooruSearchFailure(request.SourceId, Malformed());
                posts.Add(post);
            }
            if (posts.Count != Math.Min(request.Limit, Math.Max(0, total - offset)))
                return new BooruSearchFailure(request.SourceId, Malformed());
            bool isEnd = offset + posts.Count >= total || request.Page == MaximumPage;
            return new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, posts, isEnd));
        }
        catch (JsonException) { return new BooruSearchFailure(request.SourceId, Malformed()); }
    }

    public async Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        BooruPostId? id = request?.Post;
        if (_source is null || id is null || id.SourceId != _source.SourceId || !ValidId(id.PostId))
            return new BooruPostFailure(id ?? new(PluginId, "0"), InvalidRequest());

        HostHttpResult result = await GetAsync(_source, "/api/post/" + id.PostId, context, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred wait) return new BooruPostDeferred(id, wait.RetryAt, wait.ReasonCode, wait.HttpStatusCode);
        if (result is HostHttpFailure failed) return new BooruPostFailure(id, failed.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        try
        {
            if (response.StatusCode is not (200 or 404)) return new BooruPostFailure(id, HttpFailure(response.StatusCode));
            using JsonDocument document = JsonDocument.Parse(response.Body);
            if (response.StatusCode == 404)
                return Text(document.RootElement, "name") == "PostNotFoundError"
                    ? new BooruPostNotFound(id, 404) : new BooruPostFailure(id, HttpFailure(404));
            if (ReadPost(_source, document.RootElement) is not { } post) return new BooruPostFailure(id, Malformed());
            return post.Id == id ? new BooruPostSnapshot(post)
                : new BooruPostFailure(id, new("wrong-post", "Szurubooru returned a different post."));
        }
        catch (JsonException)
        {
            return new BooruPostFailure(id, response.StatusCode == 404 ? HttpFailure(404) : Malformed());
        }
    }

    private static Task<HostHttpResult> GetAsync(SourceDescription source, string path, PluginCallContext context, CancellationToken token) =>
        context.Http.SendAsync(new(source.SourceId, HostHttpMethod.Get, new Uri(source.BaseUri, path),
            new Dictionary<string, string> { ["Accept"] = "application/json" }), token);

    private static FailureDetail InvalidRequest() => new("invalid-request", "The request does not match the selected Szurubooru source.");
    private static FailureDetail Malformed() => new("malformed", "Szurubooru returned invalid post metadata.");
    private static FailureDetail HttpFailure(int status) => status is 401 or 403
        ? new("access-denied", "The instance denied anonymous access.", status)
        : new("http-" + status.ToString(CultureInfo.InvariantCulture), "The Szurubooru request failed.", status);

    private static BooruPost? ReadPost(SourceDescription source, JsonElement row)
    {
        if (Number(row, "id") is not long number || number <= 0) return null;
        string id = number.ToString(CultureInfo.InvariantCulture);
        if (!ValidId(id)) return null;

        BooruFieldPresence fields = BooruFieldPresence.None;
        string? safety = Text(row, "safety");
        BooruRating rating = safety switch
        {
            "safe" => BooruRating.General,
            "sketchy" => BooruRating.Questionable,
            "unsafe" => BooruRating.Explicit,
            _ => BooruRating.Unknown
        };
        if (rating != BooruRating.Unknown) fields |= BooruFieldPresence.Rating;
        else safety = null;
        DateTimeOffset? created = row.TryGetProperty("creationTime", out JsonElement time) && time.ValueKind == JsonValueKind.String
            && time.TryGetDateTimeOffset(out DateTimeOffset parsed) ? parsed : null;
        if (created is not null) fields |= BooruFieldPresence.CreatedAt;
        int? score = Integer(row, "score");
        if (score is not null) fields |= BooruFieldPresence.Score;
        int? favorites = Integer(row, "favoriteCount");
        if (favorites < 0) favorites = null;
        if (favorites is not null) fields |= BooruFieldPresence.FavoriteCount;
        string? provenance = Text(row, "source");
        if (row.TryGetProperty("source", out JsonElement origin) &&
            (origin.ValueKind == JsonValueKind.Null || provenance is { Length: <= 4096 } && !provenance.Any(char.IsControl)))
            fields |= BooruFieldPresence.SourceClaim;
        else provenance = null;
        IReadOnlyList<BooruTag>? tags = ReadTags(row);
        if (tags is not null) fields |= BooruFieldPresence.Tags;
        IReadOnlyList<BooruMediaVariant>? media = ReadMedia(source.BaseUri, row);
        if (media is not null) fields |= BooruFieldPresence.Media;

        return new(new(source.SourceId, id), fields, new Uri(source.BaseUri, "post/" + id),
            created, rating, safety, score, favorites, tags, media, provenance);
    }

    private static IReadOnlyList<BooruTag>? ReadTags(JsonElement row)
    {
        if (!row.TryGetProperty("tags", out JsonElement tags) || tags.ValueKind != JsonValueKind.Array
            || tags.GetArrayLength() > 4096) return null;
        List<BooruTag> result = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (JsonElement tag in tags.EnumerateArray())
        {
            if (tag.ValueKind != JsonValueKind.Object || !tag.TryGetProperty("names", out JsonElement names)
                || names.ValueKind != JsonValueKind.Array || names.GetArrayLength() == 0) return null;
            // Categories are defined by the instance. Retain all aliases for the local blacklist.
            foreach (JsonElement entry in names.EnumerateArray())
            {
                string? name = entry.ValueKind == JsonValueKind.String ? entry.GetString() : null;
                if (string.IsNullOrEmpty(name) || name.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
                    || Encoding.UTF8.GetByteCount(name) > 256) return null;
                if (seen.Add(name)) result.Add(new(name, BooruTagCategory.Unknown));
                if (result.Count > 4096) return null;
            }
        }
        return result;
    }

    private static IReadOnlyList<BooruMediaVariant>? ReadMedia(Uri origin, JsonElement row)
    {
        // The SDK's Media flag covers the original as well as its preview. A thumbnail alone cannot
        // establish whether this partial response still offers the original.
        if (!row.TryGetProperty("contentUrl", out JsonElement content) ||
            content.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return null;

        List<BooruMediaVariant> media = [];
        Uri? original = MediaUrl(origin, content.GetString());
        string? extension = original is null ? null : Path.GetExtension(original.AbsolutePath).ToLowerInvariant();
        string? type = Text(row, "type");
        long? size = Number(row, "fileSize");
        string? md5 = Text(row, "checksumMD5");
        bool supportedExtension = extension is (".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" or ".mp4" or ".webm");
        bool supportedType = type is ("image" or "animation" or "video");
        if (original is not null && supportedExtension && supportedType && size is > 0
            && md5 is { Length: 32 } && md5.All(char.IsAsciiHexDigit))
        {
            media.Add(new(BooruMediaRole.Original, original, extension, size,
                PositiveInteger(row, "canvasWidth"), PositiveInteger(row, "canvasHeight"),
                Convert.ToBase64String(Convert.FromHexString(md5))));
        }
        else if (original is not null && supportedExtension && type is null or "image" or "animation" or "video")
        {
            // A valid same-origin original URL with missing or incomplete type/size/checksum metadata is
            // not a confirmed withdrawal. Omit Media so existing pending originals keep their verified claim
            // and output target, while new transfers cannot start without complete verification data.
            return null;
        }
        else
        {
            media.Add(new(BooruMediaRole.Original, null));
        }
        if (MediaUrl(origin, Text(row, "thumbnailUrl")) is { } preview
            && preview.AbsolutePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
            media.Add(new(BooruMediaRole.Preview, preview, ".jpg"));
        return media;
    }

    private static Uri? MediaUrl(Uri origin, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.StartsWith("//", StringComparison.Ordinal)
            || value.Contains('\\') || value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
            || !Uri.TryCreate(origin, value, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host != origin.Host || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        return uri;
    }

    private static bool ValidId(string? value) => value is { Length: > 0 and <= SdkLimits.MaximumBooruPostIdDigits }
        && value[0] != '0' && value.All(char.IsAsciiDigit);

    private static string? Text(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;

    private static int? Integer(JsonElement row, string name) =>
        Number(row, name) is long value && value is >= int.MinValue and <= int.MaxValue ? (int)value : null;

    private static int? PositiveInteger(JsonElement row, string name) => Integer(row, name) is int value && value > 0 ? value : null;
}
