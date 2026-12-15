// Editable single-file example. References only the .NET framework and MeowChan.PluginSdk.
// Evidence and limitations are documented in the adjacent README.md and Evidence directory.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginSdk;

namespace MeowChan.Plugins.Examples.Dvach;

public sealed class DvachPlugin : ISourcePlugin
{
    public const string SourceId = "2ch";
    private const string Host = "2ch.hk";
    private const string ArchiveHost = "2ch.su";
    private static readonly string[] AliasHosts = ["2ch.hk", "2ch.life", "2ch.org"];
    private static readonly string[] AllRouteHosts = ["2ch.su", "2ch.hk", "2ch.life", "2ch.org"];
    private static readonly Uri Origin = new Uri("https://" + Host + "/");
    private static readonly Uri DisplayOrigin = new Uri("https://" + ArchiveHost + "/");
    private static readonly SettingsSchema EmptySchema = new SettingsSchema("1", Array.Empty<SettingDefinition>());

    public PluginDescription Describe() => new PluginDescription("meowchan.source.2ch", "2ch / Двач",
        "1.0.0", SdkContract.Version,
        "Reads Dvach live and archived threads and board catalogs, including post text and original-file links.",
        [Description()], Array.Empty<FilterDescription>(), EmptySchema,
        [new InformationEntry("support", "Accepted links", InformationKind.Text,
            "Accepts board, thread and archive thread links from 2ch.su, 2ch.hk, 2ch.life and 2ch.org."),
         new InformationEntry("limitations", "Limitations", InformationKind.Text, "No automatic board list. Catalogs may be incomplete. Old archived threads may no longer serve purged original files, in which case thumbnails can be saved as previews.")],
        Author: "MeowChan contributors", DocumentationUrl: new Uri("https://2ch.hk/"));

    private static SourceDescription Description()
    {
        List<UrlRoute> routes = new List<UrlRoute>
        {
            new UrlRoute(SourceResourceKind.Board, ArchiveHost, "/{board}/", IsCanonical: true),
            new UrlRoute(SourceResourceKind.Thread, ArchiveHost, "/{board}/res/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)
                { ThreadIdentifierKind = RouteIdentifierKind.Decimal }
        };
        foreach (string alias in AliasHosts)
        {
            routes.Add(new UrlRoute(SourceResourceKind.Board, alias, "/{board}/"));
            routes.Add(new UrlRoute(SourceResourceKind.Thread, alias, "/{board}/res/{thread}.html", AllowTrailingSlash: false)
                { ThreadIdentifierKind = RouteIdentifierKind.Decimal });
        }
        foreach (string host in AllRouteHosts)
        {
            routes.Add(new UrlRoute(SourceResourceKind.Thread, host, "/{board}/arch/{date}/res/{thread}.html", AllowTrailingSlash: false)
                { ThreadIdentifierKind = RouteIdentifierKind.Decimal });
            routes.Add(new UrlRoute(SourceResourceKind.Thread, host, "/{board}/arch/res/{thread}.html", AllowTrailingSlash: false)
                { ThreadIdentifierKind = RouteIdentifierKind.Decimal });
        }
        return new SourceDescription(SourceId, "2ch / Двач", DisplayOrigin,
            SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews,
            routes.ToArray(),
            [new HttpHostDeclaration(Host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia),
             new HttpHostDeclaration(ArchiveHost, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)],
            EmptySchema, PostOrderKind.DecimalPostId) { Maturity = SourceMaturity.Experimental };
    }

    public async Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Board.SourceId != SourceId || !BoardValid(request.Board.BoardId))
            return new CatalogFailure(request.Board, new FailureDetail("invalid_resource", "Source or board identity is invalid."));
        if (request.Cursor is not null || request.Page is not null)
            return new CatalogFailure(request.Board, new FailureDetail("unsupported_page", "This endpoint returns its catalog in one response; no cursor or page is supported."));
        Uri endpoint = Endpoint(request.Board.BoardId, "catalog.json");
        HostHttpResult result = await context.Http.SendAsync(new HostHttpRequest(SourceId, HostHttpMethod.Get,
            endpoint, Headers: new Dictionary<string, string> { ["Accept"] = "application/json" },
            Validators: request.HasSnapshot ? request.Validators : null), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new CatalogDeferred(request.Board, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new CatalogFailure(request.Board, failure.Failure);
        if (result is not HostHttpResponse response) return new CatalogFailure(request.Board, new FailureDetail("invalid_http_result", "Unknown host HTTP result."));
        if (!SameEndpoint(endpoint, response.FinalUri)) return new CatalogFailure(request.Board, new FailureDetail("unexpected_endpoint", "The response is not from the requested metadata endpoint.", response.StatusCode));
        if (response.StatusCode == 304)
            return request.HasSnapshot && HasHttpValidator(request.Validators)
                ? new CatalogUnchanged(request.Board, request.Validators!)
                : new CatalogFailure(request.Board, new FailureDetail("missing_baseline", "304 requires an accepted catalog and its HTTP validator.", 304));
        if (response.StatusCode != 200) return new CatalogFailure(request.Board, HttpFailure(response.StatusCode));
        if (response.Body.Length > SdkLimits.MaximumMetadataBytes) return new CatalogFailure(request.Board, TooLarge());
        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
            CatalogSnapshot snapshot = ParseCatalog(request.Board, document.RootElement, response.Validators);
            if (SdkValidation.ValidateCatalogResult(request, snapshot, Description()).Count != 0)
                return new CatalogFailure(request.Board, InvalidPayload());
            return snapshot;
        }
        catch (Exception error) when (PayloadError(error)) { return new CatalogFailure(request.Board, InvalidPayload()); }
    }

    public async Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Thread.SourceId != SourceId || !BoardValid(request.Thread.BoardId) || !DecimalIdValid(request.Thread.ThreadId))
            return new ThreadFailure(request.Thread, new FailureDetail("invalid_resource", "Source, board or thread identity is invalid."));
        Uri endpoint = Endpoint(request.Thread.BoardId, "res/" + Uri.EscapeDataString(request.Thread.ThreadId) + ".json");
        HostHttpResult result = await context.Http.SendAsync(new HostHttpRequest(SourceId, HostHttpMethod.Get,
            endpoint, Headers: new Dictionary<string, string> { ["Accept"] = "application/json" },
            Validators: request.HasSnapshot ? request.Validators : null), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new ThreadDeferred(request.Thread, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new ThreadFailure(request.Thread, failure.Failure);
        if (result is not HostHttpResponse response) return new ThreadFailure(request.Thread, new FailureDetail("invalid_http_result", "Unknown host HTTP result."));
        if (SameEndpoint(endpoint, response.FinalUri))
        {
            // When the live endpoint returns 404, check the 2ch archive endpoint before declaring the thread absent.
            if (response.StatusCode == 404)
                return await ReadArchiveThreadAsync(request, context, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == 304)
                return request.HasSnapshot && HasHttpValidator(request.Validators)
                    ? new ThreadUnchanged(request.Thread, request.Validators!)
                    : new ThreadFailure(request.Thread, new FailureDetail("missing_baseline", "304 requires an accepted thread and its HTTP validator.", 304));
            if (response.StatusCode != 200) return new ThreadFailure(request.Thread, HttpFailure(response.StatusCode));
            return ParseThreadResponse(request, response, archived: false, archiveDate: null);
        }
        if (TryMatchArchiveEndpoint(request.Thread, response.FinalUri, out string? redirectedDate))
        {
            if (response.StatusCode == 404) return new ThreadNotFound(request.Thread, 404);
            if (response.StatusCode != 200) return new ThreadFailure(request.Thread, HttpFailure(response.StatusCode));
            return ParseThreadResponse(request, response, archived: true, archiveDate: redirectedDate);
        }
        return new ThreadFailure(request.Thread, new FailureDetail("unexpected_endpoint", "The response is not from the requested thread endpoint.", response.StatusCode));
    }

    private static async Task<ThreadReadResult> ReadArchiveThreadAsync(ThreadReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken)
    {
        // /{board}/arch/res/{id}.json redirects (302) to /{board}/arch/{YYYY-MM-DD}/res/{id}.json on 2ch.su.
        Uri archiveEndpoint = ArchiveEndpoint(request.Thread.BoardId, "arch/res/" + Uri.EscapeDataString(request.Thread.ThreadId) + ".json");
        HostHttpResult result = await context.Http.SendAsync(new HostHttpRequest(SourceId, HostHttpMethod.Get,
            archiveEndpoint, Headers: new Dictionary<string, string> { ["Accept"] = "application/json" }), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new ThreadDeferred(request.Thread, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new ThreadFailure(request.Thread, failure.Failure);
        if (result is not HostHttpResponse response) return new ThreadFailure(request.Thread, new FailureDetail("invalid_http_result", "Unknown host HTTP result."));
        if (!TryMatchArchiveEndpoint(request.Thread, response.FinalUri, out string? archiveDate))
            return new ThreadFailure(request.Thread, new FailureDetail("unexpected_endpoint", "The response is not from the requested archive thread endpoint.", response.StatusCode));
        // Only an exact 404 on both live and archive thread endpoints reports the thread absent.
        if (response.StatusCode == 404) return new ThreadNotFound(request.Thread, 404);
        if (response.StatusCode != 200) return new ThreadFailure(request.Thread, HttpFailure(response.StatusCode));
        return ParseThreadResponse(request, response, archived: true, archiveDate: archiveDate);
    }

    private static ThreadReadResult ParseThreadResponse(ThreadReadRequest request, HostHttpResponse response, bool archived, string? archiveDate)
    {
        if (response.Body.Length > SdkLimits.MaximumMetadataBytes) return new ThreadFailure(request.Thread, TooLarge());
        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
            ThreadSnapshot snapshot = ParseThread(request.Thread, document.RootElement, response.Validators, archived, archiveDate);
            if (SdkValidation.ValidateThreadResult(request, snapshot, Description()).Count != 0)
                return new ThreadFailure(request.Thread, InvalidPayload());
            return snapshot;
        }
        catch (Exception error) when (PayloadError(error)) { return new ThreadFailure(request.Thread, InvalidPayload()); }
    }

    private static CatalogSnapshot ParseCatalog(SourceBoardId board, JsonElement root, SourceValidators? validators)
    {
        JsonElement entries = root.GetProperty("threads");
        ArrayBudget(entries, SdkLimits.MaximumCollectionCount);
        List<SourceThreadReference> threads = new List<SourceThreadReference>();
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            CheckBoard(entry, board.BoardId);
            SourceThreadId thread = new SourceThreadId(SourceId, board.BoardId, Id(entry, "num"));
            threads.Add(new SourceThreadReference(thread, ThreadUri(thread), Text(entry, "subject"), Text(entry, "comment"),
                SourceTextFormat.Html, PostedAt(entry), AttachmentCount: Count(entry, "files_count")));
        }
        // The endpoint is one observation, not a guarantee that every board thread was returned.
        return new CatalogSnapshot(new SourceCatalogSnapshot(board, threads.AsReadOnly(), IsComplete: false, Validators: validators));
    }

    private static ThreadSnapshot ParseThread(SourceThreadId thread, JsonElement root, SourceValidators? validators,
        bool archived, string? archiveDate)
    {
        if (root.TryGetProperty("current_thread", out _) && Id(root, "current_thread") != thread.ThreadId)
            throw new JsonException("Metadata belongs to a different thread.");
        JsonElement groups = root.GetProperty("threads");
        if (groups.GetArrayLength() != 1) throw new JsonException("Expected one full-thread group.");
        JsonElement postArray = groups[0].GetProperty("posts");
        ArrayBudget(postArray, SdkLimits.MaximumCollectionCount);
        List<SourcePost> posts = new List<SourcePost>();
        string? title = null;
        foreach (JsonElement entry in postArray.EnumerateArray())
        {
            CheckBoard(entry, thread.BoardId);
            string postId = Id(entry, "num");
            if (entry.TryGetProperty("parent", out JsonElement parentValue) && parentValue.ValueKind != JsonValueKind.Null)
            {
                string parent = Id(entry, "parent");
                if (postId == thread.ThreadId ? parent != "0" : parent != thread.ThreadId)
                    throw new JsonException("Post belongs to a different thread.");
            }
            if (postId == thread.ThreadId) title = Text(entry, "subject");
            SourceFieldPresence fields = Present(entry, "timestamp", SourceFieldPresence.PostedAt)
                | Present(entry, "subject", SourceFieldPresence.Subject) | Present(entry, "name", SourceFieldPresence.Author)
                | Present(entry, "comment", SourceFieldPresence.Text);
            List<SourceAttachment>? attachments = null;
            if (entry.TryGetProperty("files", out JsonElement files) && files.ValueKind != JsonValueKind.Null)
            {
                ArrayBudget(files, 1024);
                fields |= SourceFieldPresence.Attachments;
                attachments = new List<SourceAttachment>();
                int position = 0;
                foreach (JsonElement file in files.EnumerateArray())
                    attachments.Add(Attachment(thread, file, postId, position++, archived, archiveDate));
            }
            // files:null is unknown, not an explicit deletion/empty attachment replacement.
            posts.Add(new SourcePost(postId, 0, fields, PostedAt(entry), Text(entry, "subject"), Text(entry, "name"),
                Text(entry, "comment"), SourceTextFormat.Html, Attachments: attachments?.AsReadOnly()));
        }
        // Only the archive endpoint proves archival; closed/endless/is_closed on live responses are not end signals.
        return new ThreadSnapshot(new SourceThreadSnapshot(thread, ThreadUri(thread), title,
            archived ? SourceThreadState.Archived : SourceThreadState.Active, posts.AsReadOnly(), validators));
    }

    private static SourceAttachment Attachment(SourceThreadId thread, JsonElement file, string postId, int position,
        bool archived, string? archiveDate)
    {
        string path = Text(file, "path") ?? throw new JsonException("Missing original path.");
        // Stickers live in the shared /stickers/{pack}/ tree, not under a board, and carry no checksum (md5:"").
        // Only a file that names itself a sticker in that exact tree gets this; every other file keeps the strict rules.
        bool sticker = path.StartsWith("/stickers/", StringComparison.Ordinal) && Text(file, "sticker") is not null;
        Uri original = sticker ? StickerUri(path, archived) : OriginalUri(thread.BoardId, path, archived, archiveDate);
        string extension = Extension(original);
        string? thumbnailPath = Text(file, "thumbnail");
        Uri? thumbnail = string.IsNullOrWhiteSpace(thumbnailPath)
            ? null
            : sticker ? StickerUri(thumbnailPath, archived) : ThumbnailUri(thread.BoardId, thumbnailPath, archived, archiveDate);
        if (thumbnail is not null) _ = Extension(thumbnail);
        string? name = Text(file, "fullname") ?? Text(file, "displayname");
        // The provider md5 (and its size) describe a different file than the bytes 2ch serves for current files
        // (checked against live runs on 11.11.2026), so it is never an integrity expectation. A stated value is
        // still validated, so a malformed payload fails; it is not passed on, so it is not hashed into the
        // attachment revision either.
        string? md5 = Text(file, "md5");
        if (sticker && md5?.Length == 0) md5 = null;
        if (md5 is not null && (md5.Length != 32 || md5.Any(character => !Uri.IsHexDigit(character))))
            throw new JsonException("Invalid Makaba MD5.");
        SourceSizeHint? sizeHint = null;
        if (file.TryGetProperty("size", out JsonElement size) && size.ValueKind != JsonValueKind.Null)
        {
            if (size.ValueKind != JsonValueKind.Number || !size.TryGetDecimal(out decimal value) || value < 0)
                throw new JsonException("Invalid provider size hint.");
            // The UI labels this raw value Кб, but API unit/rounding precision is
            // not established. Do not derive exact bytes or an acceptance range.
            sizeHint = new SourceSizeHint(size.GetRawText(), "Кб", SourceSizePrecision.Unspecified);
        }
        return new SourceAttachment(position, postId + "-" + position.ToString(CultureInfo.InvariantCulture),
            Url: original, OriginalFileName: name, Extension: extension, ExpectedSize: null, ExpectedMd5: null)
            { ProviderSizeHint = sizeHint, ThumbnailUrl = thumbnail };
    }

    private static Uri OriginalUri(string board, string path, bool archived, string? archiveDate)
        => BoardMediaUri(board, path, "src", archived, archiveDate, "original");

    private static Uri ThumbnailUri(string board, string path, bool archived, string? archiveDate)
        => BoardMediaUri(board, path, "thumb", archived, archiveDate, "thumbnail");

    private static Uri BoardMediaUri(string board, string path, string directory, bool archived, string? archiveDate, string kind)
    {
        if (path.StartsWith("//", StringComparison.Ordinal) || path.IndexOfAny(['\\', '?', '#']) >= 0)
            throw new JsonException($"Invalid {kind} path.");
        string[] segments = path.Split('/');
        if (!archived)
        {
            if (!path.StartsWith("/", StringComparison.Ordinal)
                || segments.Length != 5 || Uri.UnescapeDataString(segments[1]) != board || segments[2] != directory
                || segments.Skip(1).Any(segment => !ValidPathSegment(segment)))
                throw new JsonException($"Media {kind} path escapes its board or source media directory.");
            Uri url = new Uri(Origin, path);
            if (url.Host != Host || url.AbsolutePath != path) throw new JsonException($"Invalid normalized {kind} path.");
            return url;
        }
        // Archived 2ch JSON keeps /{board}/src|thumb/{folder}/{file} (or legacy board-relative src|thumb/{folder}/{file}),
        // while 2ch serves archived media under /{board}/arch/{YYYY-MM-DD}/src|thumb/{folder}/{file}.
        string folder, file;
        string? pathDate = null;
        if (segments.Length == 5 && segments[0].Length == 0 && Uri.UnescapeDataString(segments[1]) == board && segments[2] == directory)
        {
            folder = segments[3]; file = segments[4];
        }
        else if (segments.Length == 3 && segments[0] == directory)
        {
            folder = segments[1]; file = segments[2];
        }
        else if (segments.Length == 7 && segments[0].Length == 0 && Uri.UnescapeDataString(segments[1]) == board
            && segments[2] == "arch" && IsIsoDate(segments[3]) && segments[4] == directory)
        {
            pathDate = segments[3]; folder = segments[5]; file = segments[6];
        }
        else throw new JsonException($"Archived {kind} path escapes its board or source media directory.");
        if (!ValidPathSegment(folder) || !ValidPathSegment(file))
            throw new JsonException($"Archived {kind} path contains an invalid segment.");
        string? effectiveDate = pathDate ?? archiveDate;
        string normalized = effectiveDate is not null
            ? "/" + Uri.EscapeDataString(board) + "/arch/" + effectiveDate + "/" + directory + "/" + folder + "/" + file
            : "/" + Uri.EscapeDataString(board) + "/" + directory + "/" + folder + "/" + file;
        Uri archivedUrl = new Uri(DisplayOrigin, normalized);
        if (archivedUrl.Host != ArchiveHost || archivedUrl.AbsolutePath != normalized)
            throw new JsonException($"Invalid normalized archived {kind} path.");
        return archivedUrl;
    }
    private static Uri StickerUri(string path, bool archived)
    {
        if (path.IndexOfAny(['\\', '?', '#']) >= 0) throw new JsonException("Invalid sticker path.");
        string[] segments = path.Split('/');
        if (segments.Length != 4 || segments[1] != "stickers"
            || segments.Skip(1).Any(segment => !ValidPathSegment(segment)))
            throw new JsonException("Sticker path escapes its sticker media directory.");
        Uri origin = archived ? DisplayOrigin : Origin;
        string expectedHost = archived ? ArchiveHost : Host;
        Uri url = new Uri(origin, path);
        if (url.Host != expectedHost || url.AbsolutePath != path) throw new JsonException("Invalid normalized sticker path.");
        return url;
    }
    private static bool ValidPathSegment(string segment) => segment.Length > 0 && segment is not "." and not ".."
        && Uri.UnescapeDataString(segment).IndexOfAny(['/', '\\']) < 0
        && Uri.UnescapeDataString(segment) is not "." and not "..";
    private static string Extension(Uri original)
    {
        string name = Uri.UnescapeDataString(original.Segments[^1]);
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) throw new JsonException("Missing original extension.");
        string extension = name.Substring(dot);
        if (extension.Length > 16 || extension.Skip(1).Any(character => !char.IsAsciiLetterOrDigit(character)))
            throw new JsonException("Invalid original extension.");
        return extension;
    }
    private static void CheckBoard(JsonElement entry, string board)
    {
        if (entry.TryGetProperty("board", out JsonElement value) && value.ValueKind != JsonValueKind.Null
            && value.GetString() != board) throw new JsonException("Post belongs to a different board.");
    }

    private static DateTimeOffset? PostedAt(JsonElement item) => Integer(item, "timestamp") is long seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static Uri Endpoint(string board, string suffix) => new Uri(Origin, Uri.EscapeDataString(board) + "/" + suffix);
    private static Uri ArchiveEndpoint(string board, string suffix) => new Uri(DisplayOrigin, Uri.EscapeDataString(board) + "/" + suffix);
    private static Uri ThreadUri(SourceThreadId thread) => new Uri(DisplayOrigin, Uri.EscapeDataString(thread.BoardId) + "/res/" + Uri.EscapeDataString(thread.ThreadId) + ".html");
    private static bool SameEndpoint(Uri expected, Uri actual) => actual.IsAbsoluteUri && actual.Scheme == expected.Scheme
        && actual.IdnHost == expected.IdnHost && actual.Port == expected.Port && actual.AbsolutePath == expected.AbsolutePath
        && actual.Query.Length == 0 && actual.Fragment.Length == 0 && actual.UserInfo.Length == 0;
    private static bool TryMatchArchiveEndpoint(SourceThreadId thread, Uri actual, out string? archiveDate)
    {
        archiveDate = null;
        if (!actual.IsAbsoluteUri || actual.Scheme != DisplayOrigin.Scheme || !actual.IsDefaultPort
            || (actual.IdnHost != ArchiveHost && actual.IdnHost != Host)
            || actual.Query.Length != 0 || actual.Fragment.Length != 0 || actual.UserInfo.Length != 0)
            return false;
        string[] segments = actual.AbsolutePath.Split('/');
        string expectedBoard = Uri.EscapeDataString(thread.BoardId);
        string expectedFile = Uri.EscapeDataString(thread.ThreadId) + ".json";
        if (segments.Length == 6 && segments[0].Length == 0 && segments[1] == expectedBoard && segments[2] == "arch"
            && IsIsoDate(segments[3]) && segments[4] == "res" && segments[5] == expectedFile)
        {
            archiveDate = segments[3];
            return true;
        }
        return segments.Length == 5 && segments[0].Length == 0 && segments[1] == expectedBoard && segments[2] == "arch"
            && segments[3] == "res" && segments[4] == expectedFile;
    }
    private static bool IsIsoDate(string value) => value.Length == 10 && value[4] == '-' && value[7] == '-'
        && value[0] is >= '0' and <= '9' && value[1] is >= '0' and <= '9'
        && value[2] is >= '0' and <= '9' && value[3] is >= '0' and <= '9'
        && value[5] is >= '0' and <= '9' && value[6] is >= '0' and <= '9'
        && value[8] is >= '0' and <= '9' && value[9] is >= '0' and <= '9'
        && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    private static bool BoardValid(string board) => !string.IsNullOrWhiteSpace(board) && board.Length <= 128
        && board == board.Trim() && board is not "." and not ".." && !board.Any(char.IsControl)
        && board.IndexOfAny(['/', '\\', '?', '#']) < 0;
    private static bool DecimalIdValid(string id) => !string.IsNullOrEmpty(id) && id.Length <= SdkLimits.MaximumIdentifierLength
        && id.All(character => character is >= '0' and <= '9');
    private static bool HasHttpValidator(SourceValidators? validators) => !string.IsNullOrWhiteSpace(validators?.EntityTag) || validators?.LastModified is not null;
    private static FailureDetail InvalidPayload() => new FailureDetail("invalid_payload", "The metadata response has an invalid JSON shape or violates the source contract.", 200);
    private static FailureDetail TooLarge() => new FailureDetail("metadata_too_large", "The metadata response exceeds the SDK body limit.", 200);
    private static FailureDetail HttpFailure(int status) => new FailureDetail("http_failure", "Metadata requires HTTP 200; this status is not a verified thread-end signal.", status);
    private static bool PayloadError(Exception error) => error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or ArgumentException;
    private static void ArrayBudget(JsonElement array, int maximum)
    {
        if (array.GetArrayLength() > maximum) throw new JsonException("Metadata collection exceeds the SDK limit.");
    }
    private static string Id(JsonElement item, string name)
    {
        JsonElement value = item.GetProperty(name);
        string? id = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        if (id is null || !DecimalIdValid(id)) throw new JsonException("Invalid decimal identity.");
        return id;
    }
    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;
    private static long? Integer(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetInt64() : null;
    private static int? Count(JsonElement item, string name) => Integer(item, name) is long value ? checked((int)value) : null;
    private static SourceFieldPresence Present(JsonElement item, string name, SourceFieldPresence field) => item.TryGetProperty(name, out _) ? field : SourceFieldPresence.None;
}
