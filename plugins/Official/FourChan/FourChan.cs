// This is a complete editable drop-in source: only framework + MeowChan.PluginSdk references.
// libmeowchan links this exact file with MEOWCHAN_CORE, sharing the parser without an SDK dependency.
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
#if !MEOWCHAN_CORE
using MeowChan.PluginSdk;
#endif

namespace MeowChan.OfficialSources.FourChan;

#if !MEOWCHAN_CORE
public sealed class FourChanPlugin : ISourcePlugin
{
    private static readonly SettingsSchema EmptySettings = new("1", Array.Empty<SettingDefinition>());
    public PluginDescription Describe() => new("meowchan.official.4chan", "4chan", "1.0.0", SdkContract.Version,
        "Official 4chan source: catalog, captured posts and original media metadata.",
        new SourceDescription[]
        {
            new("4chan", "4chan", new Uri("https://boards.4chan.org/"),
                SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
                new UrlRoute[] { new(SourceResourceKind.Board, "boards.4chan.org", "/{board}/", IsCanonical: true, LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
                new(SourceResourceKind.Board, "boards.4chan.org", "/{board}/catalog", LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
                new(SourceResourceKind.Board, "boards.4channel.org", "/{board}/", LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
                new(SourceResourceKind.Board, "boards.4channel.org", "/{board}/catalog", LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
                new(SourceResourceKind.BoardArchive, "boards.4chan.org", "/{board}/archive", IsCanonical: true, LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
                new(SourceResourceKind.BoardArchive, "boards.4channel.org", "/{board}/archive", LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
                new(SourceResourceKind.Thread, "boards.4chan.org", "/{board}/thread/{thread}", IsCanonical: true, AllowTitleSegment: true, LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord, ThreadIdentifierKind = RouteIdentifierKind.Decimal },
                new(SourceResourceKind.Thread, "boards.4channel.org", "/{board}/thread/{thread}", AllowTitleSegment: true, LowercaseBoardId: true) { BoardIdentifierKind = RouteIdentifierKind.AsciiWord, ThreadIdentifierKind = RouteIdentifierKind.Decimal } },
                new HttpHostDeclaration[] { new("a.4cdn.org", HttpHostPurpose.Metadata), new("i.4cdn.org", HttpHostPurpose.OriginalMedia) }, EmptySettings, PostOrderKind.DecimalPostId)
        }, Array.Empty<FilterDescription>(), EmptySettings,
        new InformationEntry[] { new("capture", "Captured content", InformationKind.Text,
            "Post text is HTML. Missing fields preserve earlier captures. Media acquisition and watch state belong to MeowChan.") },
        Author: "MeowChan", DocumentationUrl: new Uri("https://github.com/grassmann-it/MeowChan"));

    public async Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        if (!FourChanParser.ValidBoard(request.Board.SourceId, request.Board.BoardId) || request.Cursor is not null || request.Page is not null)
            return new CatalogFailure(request.Board, new FailureDetail("invalid_request", "This source reads one complete board catalog without a cursor or page."));
        string endpoint = request.IsArchive ? "archive.json" : "catalog.json";
        SourceValidators? sentValidators = Conditional(request.HasSnapshot, request.Validators);
        HostHttpResult result = await context.Http.SendAsync(new HostHttpRequest("4chan", HostHttpMethod.Get,
            new Uri($"https://a.4cdn.org/{request.Board.BoardId}/{endpoint}"), Validators: sentValidators), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new CatalogDeferred(request.Board, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new CatalogFailure(request.Board, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        if (response.StatusCode == 304)
            return sentValidators != null ? new CatalogUnchanged(request.Board, Merge(response.Validators, sentValidators))
                : new CatalogFailure(request.Board, new FailureDetail("unexpected_304", "A 304 requires an accepted snapshot.", 304));
        if (request.IsArchive && response.StatusCode == 404)
            return new CatalogFailure(request.Board, new FailureDetail("archive_unavailable", "This board has no archive endpoint.", 404));
        if (response.StatusCode != 200) return new CatalogFailure(request.Board, HttpFailure(response));
        if (response.Body.Length > SdkLimits.MaximumMetadataBytes) return new CatalogFailure(request.Board, new FailureDetail("metadata_too_large", "Metadata exceeds the SDK body limit."));
        try
        {
            IReadOnlyList<FourChanParser.CatalogEntry> entries = request.IsArchive
                ? FourChanParser.ParseArchive(response.Body, cancellationToken)
                : FourChanParser.ParseCatalog(response.Body, cancellationToken);
            return new CatalogSnapshot(new SourceCatalogSnapshot(request.Board, entries.Select(entry => new SourceThreadReference(
                new SourceThreadId("4chan", request.Board.BoardId, entry.Id), FourChanParser.ThreadUri(request.Board.BoardId, entry.Id),
                entry.Title, entry.Text, SourceTextFormat.Html)).ToArray(), true, Validators: response.Validators));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException or OverflowException or FormatException or InvalidOperationException)
        { return new CatalogFailure(request.Board, new FailureDetail("invalid_metadata", "The catalog response is invalid.")); }
    }

    public async Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        if (!FourChanParser.ValidBoard(request.Thread.SourceId, request.Thread.BoardId) || !FourChanParser.ValidId(request.Thread.ThreadId))
            return new ThreadFailure(request.Thread, new FailureDetail("invalid_request", "Invalid source, board or thread identity."));
        SourceValidators? sentValidators = Conditional(request.HasSnapshot, request.Validators);
        Uri endpoint = FourChanParser.ThreadEndpoint(request.Thread.BoardId, request.Thread.ThreadId);
        HostHttpResult result = await context.Http.SendAsync(new HostHttpRequest("4chan", HostHttpMethod.Get,
            endpoint, Validators: sentValidators), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is HostHttpDeferred deferred) return new ThreadDeferred(request.Thread, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new ThreadFailure(request.Thread, failure.Failure);
        HostHttpResponse response = (HostHttpResponse)result;
        // A redirect may stay on the metadata host but no longer identify this thread.
        if (!response.FinalUri.IsAbsoluteUri || response.FinalUri.AbsoluteUri != endpoint.AbsoluteUri)
            return new ThreadFailure(request.Thread, new FailureDetail("unexpected_endpoint", "The response is not from the requested thread endpoint.", response.StatusCode));
        if (response.StatusCode == 304)
            return sentValidators != null ? new ThreadUnchanged(request.Thread, Merge(response.Validators, sentValidators))
                : new ThreadFailure(request.Thread, new FailureDetail("unexpected_304", "A 304 requires an accepted snapshot.", 304));
        if (response.StatusCode == 404) return new ThreadNotFound(request.Thread, 404);
        if (response.StatusCode != 200) return new ThreadFailure(request.Thread, HttpFailure(response));
        if (response.Body.Length > SdkLimits.MaximumMetadataBytes) return new ThreadFailure(request.Thread, new FailureDetail("metadata_too_large", "Metadata exceeds the SDK body limit."));
        try
        {
            FourChanParser.ThreadData parsed = FourChanParser.ParseThread(response.Body, request.Thread.BoardId, request.Thread.ThreadId, cancellationToken);
            return new ThreadSnapshot(new SourceThreadSnapshot(request.Thread, FourChanParser.ThreadUri(request.Thread.BoardId, request.Thread.ThreadId),
                parsed.Title, parsed.Archived ? SourceThreadState.Archived : SourceThreadState.Active,
                parsed.Posts.Select(post => new SourcePost(post.Id, post.Ordinal, (SourceFieldPresence)post.Fields,
                    post.PostedAt, post.Subject, post.Author, post.Text, SourceTextFormat.Html, post.Deleted,
                    (post.Fields & 32) != 0 ? post.Attachments.Select(file => new SourceAttachment(file.Position, file.Id,
                        Url: file.Url, OriginalFileName: file.FileName, Extension: file.Extension,
                        ExpectedSize: file.Size, ExpectedMd5: file.Md5, IsDeleted: file.Deleted)
                        { Width = file.Width, Height = file.Height }).ToArray() : null)).ToArray(), response.Validators));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException or OverflowException or FormatException or InvalidOperationException)
        { return new ThreadFailure(request.Thread, new FailureDetail("invalid_metadata", "The thread response is invalid.")); }
    }

    // A 304 confirms only the conditional request it answered: a snapshot baseline with an HTTP validator.
    private static SourceValidators? Conditional(bool hasSnapshot, SourceValidators? validators)
        => hasSnapshot && (validators is { EntityTag: not null } or { LastModified: not null }) ? validators : null;

    // A headerless or partial 304 keeps each field the request proved; a returned field replaces it.
    private static SourceValidators Merge(SourceValidators? response, SourceValidators sent)
        => new(response?.EntityTag ?? sent.EntityTag, response?.LastModified ?? sent.LastModified, response?.Revision ?? sent.Revision);

    private static FailureDetail HttpFailure(HostHttpResponse response) => new("http_status", "The source did not return a complete HTTP 200 response.", response.StatusCode);
}
#endif

// Passive framework-only records: never local paths, downloader or watch decisions.
internal static class FourChanParser
{
    internal sealed record Attachment(int Position, string? Id, Uri? Url = null, string? FileName = null,
        string? Extension = null, long? Size = null, string? Md5 = null, int? Width = null, int? Height = null, bool Deleted = false);
    internal sealed record Post(string Id, int Ordinal, int Fields, DateTimeOffset? PostedAt, string? Subject,
        string? Author, string? Text, bool Deleted, IReadOnlyList<Attachment> Attachments);
    internal sealed record ThreadData(string? Title, bool Archived, IReadOnlyList<Post> Posts);
    internal sealed record CatalogEntry(string Id, string? Title, string? Text);

    internal static bool ValidBoard(string source, string board) => source == "4chan" && board.Length is > 0 and <= 256
        && board.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    internal static bool ValidId(string id) => id.Length is > 0 and <= 256 && id.All(char.IsAsciiDigit);
    internal static Uri ThreadUri(string board, string id) => new($"https://boards.4chan.org/{board}/thread/{id}");
    internal static Uri ThreadEndpoint(string board, string id) => new($"https://a.4cdn.org/{board}/thread/{id}.json");

#if !MEOWCHAN_CORE
    internal static IReadOnlyList<CatalogEntry> ParseArchive(ReadOnlyMemory<byte> utf8, CancellationToken cancellationToken)
    {
        using JsonDocument document = Document(utf8);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Archive must be an array.");
        List<CatalogEntry> entries = new();
        HashSet<long> ids = new();
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.ValueKind != JsonValueKind.Number || !entry.TryGetInt64(out long id) || id <= 0)
                throw new InvalidDataException("Invalid archive thread ID.");
            if (!ids.Add(id)) continue;
            if (entries.Count == SdkLimits.MaximumCollectionCount) throw new InvalidDataException("The archive exceeds the SDK collection limit.");
            entries.Add(new CatalogEntry(id.ToString(CultureInfo.InvariantCulture), null, null));
        }
        return entries;
    }
#endif

    // P-054: a body that is valid UTF-8 is parsed in place without a UTF-16 copy. Bytes that are not valid UTF-8
    // keep the established replacement-character decode, so a broken response yields exactly the previous result.
    internal static JsonDocument Document(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.Span.StartsWith(Encoding.UTF8.Preamble)) utf8 = utf8[Encoding.UTF8.Preamble.Length..];
        return System.Text.Unicode.Utf8.IsValid(utf8.Span) ? JsonDocument.Parse(utf8) : Document(Encoding.UTF8.GetString(utf8.Span));
    }

    internal static JsonDocument Document(string json) => JsonDocument.Parse(json.Length > 0 && json[0] == '\uFEFF' ? json[1..] : json);

    internal static IReadOnlyList<CatalogEntry> ParseCatalog(string json, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = Document(json);
        return ParseCatalog(document.RootElement, cancellationToken);
    }

    internal static IReadOnlyList<CatalogEntry> ParseCatalog(ReadOnlyMemory<byte> utf8, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = Document(utf8);
        return ParseCatalog(document.RootElement, cancellationToken);
    }

    // Shared catalog DOM: the caller owns the document and may read page evidence from the same root.
    internal static IReadOnlyList<CatalogEntry> ParseCatalog(JsonElement root, CancellationToken cancellationToken = default)
    {
        if (root.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Catalog must be an array.");
        List<CatalogEntry> entries = new();
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (JsonElement page in root.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!page.TryGetProperty("threads", out JsonElement threads) || threads.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Catalog page does not contain threads.");
            foreach (JsonElement entry in threads.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                long? number = Number(entry, "no");
                if (number is null or <= 0) throw new InvalidDataException("Invalid catalog thread ID.");
                string id = number.Value.ToString(CultureInfo.InvariantCulture);
                if (!ids.Add(id)) throw new InvalidDataException("Duplicate catalog thread ID.");
                entries.Add(new CatalogEntry(id, WebUtility.HtmlDecode(Text(entry, "sub")), Text(entry, "com")));
            }
        }
        return entries;
    }

    internal static ThreadData ParseThread(string json, string board, string threadId, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = Document(json);
        return ParseThread(document.RootElement, board, threadId, cancellationToken);
    }

    internal static ThreadData ParseThread(ReadOnlyMemory<byte> utf8, string board, string threadId, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = Document(utf8);
        return ParseThread(document.RootElement, board, threadId, cancellationToken);
    }

    private static ThreadData ParseThread(JsonElement root, string board, string threadId, CancellationToken cancellationToken)
    {
        if (!root.TryGetProperty("posts", out JsonElement posts) || posts.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Thread data does not contain posts.");
        List<Post> captured = new();
        HashSet<string> ids = new(StringComparer.Ordinal);
        string? title = null;
        bool archived = false;
        int ordinal = 0;
        foreach (JsonElement post in posts.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ordinal == 0)
            {
                title = WebUtility.HtmlDecode(Text(post, "sub"));
                archived = Number(post, "archived") == 1;
            }
            List<Attachment> attachments = new();
            CaptureAttachment(post, 0, board, attachments);

            string id = Text(post, "no") ?? (ordinal == 0 ? threadId
                : throw new InvalidDataException("A reply does not contain a post ID."));
            if (!ValidId(id) || !ids.Add(id)) throw new InvalidDataException("Invalid or duplicate post ID.");
            int fields = (Has(post, "time") ? 1 : 0) | (Has(post, "sub") ? 2 : 0) | (Has(post, "name") ? 4 : 0)
                | (Has(post, "com") ? 8 : 0) | (Has(post, "deleted") ? 16 : 0)
                | (attachments.Count > 0 || Has(post, "extra_files") ? 32 : 0);
            long? seconds = Number(post, "time");
            captured.Add(new Post(id, ordinal, fields, seconds.HasValue ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value) : null,
                WebUtility.HtmlDecode(Text(post, "sub")), WebUtility.HtmlDecode(Text(post, "name")), Text(post, "com"),
                Number(post, "deleted") == 1, attachments));
            ordinal++;
        }
        return new ThreadData(title, archived, captured);
    }

    private static void CaptureAttachment(JsonElement file, int position, string board, List<Attachment> attachments)
    {
        if (Number(file, "filedeleted") == 1) { attachments.Add(new Attachment(position, null, Deleted: true)); return; }
        if (!Has(file, "tim") || !Has(file, "ext") || !Has(file, "filename")) return;
        string? id = Text(file, "tim");
        string? extension = Text(file, "ext");
        string? filename = Text(file, "filename");
        if (!long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long timestamp))
            throw new InvalidDataException("Invalid 4chan media timestamp.");
        if (timestamp <= 0) return;
        id = timestamp.ToString(CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(extension)) return;
        if (id.Length > 256 || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_' && character != '-'))
            throw new InvalidDataException("Invalid media identity.");
        if (extension.Length is < 2 or > 33 || extension[0] != '.' || !extension.AsSpan(1).ToArray().All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("Invalid media extension.");
        attachments.Add(new Attachment(position, id, new Uri($"https://i.4cdn.org/{board}/{id}{extension}"),
            (filename ?? "unknown") + extension, extension, Number(file, "fsize"), Text(file, "md5"),
            Number(file, "w") is long width ? checked((int)width) : null,
            Number(file, "h") is long height ? checked((int)height) : null));
    }

    private static bool Has(JsonElement element, string name) => element.TryGetProperty(name, out _);
    private static string? Text(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind switch { JsonValueKind.String => value.GetString(), JsonValueKind.Number => value.GetRawText(),
            _ => throw new InvalidDataException("Invalid metadata field: " + name) };
    }
    private static long? Number(JsonElement element, string name)
    {
        string? text = Text(element, name);
        return text is null ? null : long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }
}
