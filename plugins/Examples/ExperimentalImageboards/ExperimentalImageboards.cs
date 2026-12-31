using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginSdk;
using SdkThreadSnapshot = MeowChan.PluginSdk.ThreadSnapshot;

namespace MeowChan.Plugins.Examples.ExperimentalImageboards;

public sealed class ExperimentalImageboardsPlugin : ISourcePlugin
{
    public const string PluginId = "meowchan.source.experimentalimageboards";
    private const int MaximumTokenLength = 128;
    private const int MaximumExtensionLength = 16;

    // Static initializers run in textual order: EmptySchema and Sites must precede BySource.
    private static readonly SettingsSchema EmptySchema = new SettingsSchema("1", Array.Empty<SettingDefinition>());

    private enum Engine { Vichan, Jschan, LynxChan, WrappedLynx }

    private static readonly Site[] Sites =
    [
        new Site("kissu", "Kissu Legacy", "original.kissu.moe", Engine.Vichan),
        new Site("tvchan", "TVchan", "tvch.moe", Engine.Vichan),
        new Site("fourchonme", "4chon.me", "4chon.me", Engine.Vichan),
        new Site("cuatrochan", "Cuatrochan", "cuatrochan.org", Engine.Jschan),
        new Site("wired7", "Wired-7", "wired-7.org", Engine.Vichan),
        new Site("nichan", "Nichan", "nichan.net", Engine.Vichan),
        new Site("diochan", "Diochan", "www.diochan.com", Engine.Vichan),
        new Site("netherchan", "Netherchan", "www.netherchan.org", Engine.Vichan),
        new Site("rainchan", "Rainchan", "rain.meth.cat", Engine.Vichan),
        new Site("gnfos", "GNFOS", "gnfos.vip", Engine.Vichan),
        new Site("ponyville", "Ponyville", "ponyville.us", Engine.Vichan),
        new Site("thesquarty", "The Squarty", "thatsnuts.online", Engine.Jschan),
        new Site("arisuchan", "Arisuchan", "arisuchan.xyz", Engine.Vichan),
        new Site("qa2triots", "Qa2triots", "qa2triots.win", Engine.Vichan),
        new Site("alogs", "AlogsSpace", "alogs.space", Engine.LynxChan),
        new Site("bandada", "Bandada", "bandada.club", Engine.LynxChan),
        new Site("induschan", "Induschan", "induschan.site", Engine.Jschan),
        new Site("junkuchan", "Junkuchan", "junkuchan.org", Engine.Jschan),
        new Site("marzichan", "Marzichan", "marzichan.org", Engine.Jschan),
        new Site("smuglo", "Smuglo", "smuglo.li", Engine.Vichan),
        new Site("ziemniachan", "Ziemniachan", "ziemniachan.org", Engine.Vichan),
        new Site("sportschan", "Sportschan", "sportschan.org", Engine.Jschan),
        new Site("ourchan", "OurChan", "ourchan.org", Engine.Jschan),
        new Site("erischan", "Erischan", "erischan.org", Engine.Jschan),
        new Site("anthro", "Anthro.boo", "anthro.boo", Engine.Jschan),
        new Site("heolkek", "Heolkek", "heolkek.cafe", Engine.Jschan),
        new Site("averi", "Averi.foo", "averi.foo", Engine.Jschan),
        new Site("mintboard", "Mint Board", "mintboard.org", Engine.Vichan, "/vichan"),
        new Site("39chan", "39chan", "39chan.moe", Engine.WrappedLynx),
        new Site("wapchan", "Wapchan", "wapchan.org", Engine.WrappedLynx),
    ];

    private static readonly Dictionary<string, (Site Site, SourceDescription Description)> BySource =
        Sites.ToDictionary(site => site.SourceId, site => (site, DescribeSite(site)), StringComparer.Ordinal);

    private sealed record Site(string SourceId, string Name, string Host, Engine Parser, string PathPrefix = "")
    {
        public string ThreadPath => Parser is Engine.Jschan or Engine.WrappedLynx ? "thread/" : "res/";
        public string ThreadSuffix => Parser == Engine.WrappedLynx ? "" : ".html";
        public Uri BaseUri { get; } = new Uri("https://" + Host + PathPrefix + "/");
    }

    public PluginDescription Describe() => new PluginDescription(PluginId, "Experimental imageboards",
        "1.0.0", SdkContract.Version,
        "Reads public imageboard catalogs and threads using the Vichan, jschan and LynxChan APIs.",
        Sites.Select(site => BySource[site.SourceId].Description).ToArray(), Array.Empty<FilterDescription>(), EmptySchema,
        Sites.Select(site => new InformationEntry("site." + site.SourceId, site.Name, InformationKind.Text,
            "Experimental read-only access to threads and board catalogs on " + site.Host,
            SourceId: site.SourceId)).ToArray())
    {
        Author = "MeowChan contributors",
    };

    public async Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!BySource.TryGetValue(request.Board.SourceId, out var known) || !BoardValid(request.Board.BoardId))
            return new CatalogFailure(request.Board, new FailureDetail("invalid_resource", "Source or board identity is invalid."));
        (Site site, SourceDescription description) = known;
        if (request.Cursor is not null || request.Page is not null)
            return new CatalogFailure(request.Board, new FailureDetail("unsupported_page", "This endpoint returns its catalog in one response; no cursor or page is supported."));

        Uri endpoint = Endpoint(site, request.Board.BoardId, "catalog.json");
        HostHttpResult result = await context.Http.SendAsync(
            MetadataRequest(site, endpoint, request.HasSnapshot ? request.Validators : null), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (result is HostHttpDeferred deferred) return new CatalogDeferred(request.Board, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new CatalogFailure(request.Board, failure.Failure);
        if (result is not HostHttpResponse response) return new CatalogFailure(request.Board, InvalidHttpResult());
        if (!SameEndpoint(endpoint, response.FinalUri)) return new CatalogFailure(request.Board, UnexpectedEndpoint(response.StatusCode));
        if (response.StatusCode == 304)
            return request.HasSnapshot && HasHttpValidator(request.Validators)
                ? new CatalogUnchanged(request.Board, request.Validators!)
                : new CatalogFailure(request.Board, MissingBaseline());
        if (response.StatusCode != 200) return new CatalogFailure(request.Board, HttpFailure(response.StatusCode));
        if (response.Body.Length > SdkLimits.MaximumMetadataBytes) return new CatalogFailure(request.Board, TooLarge());

        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
            CatalogSnapshot snapshot = site.Parser switch
            {
                Engine.Jschan => ParseJsCatalog(site, request.Board, document.RootElement, response.Validators, cancellationToken),
                Engine.LynxChan or Engine.WrappedLynx => ParseLynxCatalog(site, request.Board, document.RootElement, response.Validators, cancellationToken),
                _ => ParseCatalog(site, request.Board, document.RootElement, response.Validators, cancellationToken)
            };
            if (SdkValidation.ValidateCatalogResult(request, snapshot, description).Count != 0)
                return new CatalogFailure(request.Board, InvalidPayload());
            return snapshot;
        }
        catch (Exception error) when (PayloadError(error)) { return new CatalogFailure(request.Board, InvalidPayload()); }
    }

    public async Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginCallContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!BySource.TryGetValue(request.Thread.SourceId, out var known) || !BoardValid(request.Thread.BoardId)
            || !PostIdValid(request.Thread.ThreadId))
            return new ThreadFailure(request.Thread, new FailureDetail("invalid_resource", "Source, board or thread identity is invalid."));
        (Site site, SourceDescription description) = known;

        Uri endpoint = Endpoint(site, request.Thread.BoardId, site.ThreadPath + request.Thread.ThreadId + ".json");
        HostHttpResult result = await context.Http.SendAsync(
            MetadataRequest(site, endpoint, request.HasSnapshot ? request.Validators : null), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (result is HostHttpDeferred deferred) return new ThreadDeferred(request.Thread, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
        if (result is HostHttpFailure failure) return new ThreadFailure(request.Thread, failure.Failure);
        if (result is not HostHttpResponse response) return new ThreadFailure(request.Thread, InvalidHttpResult());
        if (!SameEndpoint(endpoint, response.FinalUri)) return new ThreadFailure(request.Thread, UnexpectedEndpoint(response.StatusCode));
        if (response.StatusCode == 304)
            return request.HasSnapshot && HasHttpValidator(request.Validators)
                ? new ThreadUnchanged(request.Thread, request.Validators!)
                : new ThreadFailure(request.Thread, MissingBaseline());
        // No verified permanent end signal, including HTTP 404.
        if (response.StatusCode != 200) return new ThreadFailure(request.Thread, HttpFailure(response.StatusCode));
        if (response.Body.Length > SdkLimits.MaximumMetadataBytes) return new ThreadFailure(request.Thread, TooLarge());

        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
            SdkThreadSnapshot snapshot = site.Parser switch
            {
                Engine.Jschan => ParseJsThread(site, request.Thread, document.RootElement, response.Validators, cancellationToken),
                Engine.LynxChan or Engine.WrappedLynx => ParseLynxThread(site, request.Thread, document.RootElement, response.Validators, cancellationToken),
                _ => ParseThread(site, request.Thread, document.RootElement, response.Validators, cancellationToken)
            };
            if (SdkValidation.ValidateThreadResult(request, snapshot, description).Count != 0)
                return new ThreadFailure(request.Thread, InvalidPayload());
            return snapshot;
        }
        catch (Exception error) when (PayloadError(error)) { return new ThreadFailure(request.Thread, InvalidPayload()); }
    }

    private static SourceDescription DescribeSite(Site site) => new SourceDescription(site.SourceId, site.Name, site.BaseUri,
        SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
        [
            new UrlRoute(SourceResourceKind.Board, site.Host, site.PathPrefix + "/{board}/", IsCanonical: true)
            {
                BoardIdentifierKind = RouteIdentifierKind.AsciiWord,
            },
            new UrlRoute(SourceResourceKind.Thread, site.Host, site.PathPrefix + "/{board}/" + site.ThreadPath + "{thread}" + site.ThreadSuffix, IsCanonical: true, AllowTrailingSlash: false)
            {
                BoardIdentifierKind = RouteIdentifierKind.AsciiWord,
                ThreadIdentifierKind = RouteIdentifierKind.Decimal,
            },
        ],
        [new HttpHostDeclaration(site.Host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        EmptySchema, PostOrderKind.DecimalPostId)
    {
        Maturity = SourceMaturity.Experimental,
    };

    private static HostHttpRequest MetadataRequest(Site site, Uri endpoint, SourceValidators? validators) =>
        new HostHttpRequest(site.SourceId, HostHttpMethod.Get, endpoint,
            Headers: new Dictionary<string, string> { ["Accept"] = "application/json" }, Validators: validators);

    private static CatalogSnapshot ParseCatalog(Site site, SourceBoardId board, JsonElement root,
        SourceValidators? validators, CancellationToken cancellationToken)
    {
        List<SourceThreadReference> threads = new List<SourceThreadReference>();
        HashSet<long> pages = new HashSet<long>();
        HashSet<string> threadIds = new HashSet<string>(StringComparer.Ordinal);
        ArrayBudget(root, SdkLimits.MaximumCollectionCount);
        foreach (JsonElement page in root.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            long pageNumber = page.GetProperty("page").GetInt64();
            if (pageNumber < 0 || !pages.Add(pageNumber)) throw new JsonException("Invalid catalog page.");
            JsonElement pageThreads = page.GetProperty("threads");
            ArrayBudget(pageThreads, SdkLimits.MaximumCollectionCount - threads.Count);
            foreach (JsonElement entry in pageThreads.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireBoard(entry, board.BoardId);
                string threadId = PostId(entry);
                if (!threadIds.Add(threadId)) throw new JsonException("Duplicate catalog thread.");
                if (Parent(entry) is not (null or "0")) throw new JsonException("Catalog entry is not an opening post.");
                SourceThreadId thread = new SourceThreadId(site.SourceId, board.BoardId, threadId);
                threads.Add(new SourceThreadReference(thread, ThreadUri(site, thread), Text(entry, "sub"), Text(entry, "com"),
                    SourceTextFormat.Html, PostedAt(entry), Count(entry, "replies"), Count(entry, "images")));
            }
        }
        return new CatalogSnapshot(new SourceCatalogSnapshot(board, threads.AsReadOnly(), IsComplete: false, Validators: validators));
    }

    private static SdkThreadSnapshot ParseThread(Site site, SourceThreadId thread, JsonElement root,
        SourceValidators? validators, CancellationToken cancellationToken)
    {
        List<SourcePost> posts = new List<SourcePost>();
        HashSet<string> postIds = new HashSet<string>(StringComparer.Ordinal);
        string? title = null;
        JsonElement postArray = root.GetProperty("posts");
        ArrayBudget(postArray, SdkLimits.MaximumCollectionCount);
        foreach (JsonElement entry in postArray.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireBoard(entry, thread.BoardId);
            string postId = PostId(entry);
            if (!postIds.Add(postId)) throw new JsonException("Duplicate post.");

            // The first post must identify the requested thread. Each reply must name that parent.
            bool isOpeningPost = posts.Count == 0;
            string? parent = Parent(entry);
            if (isOpeningPost ? postId != thread.ThreadId || parent is not (null or "0") : parent != thread.ThreadId)
                throw new JsonException("Post belongs to a different thread.");
            if (isOpeningPost) title = Text(entry, "sub");

            SourceFieldPresence fields = Present(entry, "time", SourceFieldPresence.PostedAt)
                | Present(entry, "sub", SourceFieldPresence.Subject) | Present(entry, "name", SourceFieldPresence.Author)
                | Present(entry, "com", SourceFieldPresence.Text);
            List<SourceAttachment>? attachments = Attachments(site, thread, entry, postId, cancellationToken);
            if (attachments is not null) fields |= SourceFieldPresence.Attachments;
            posts.Add(new SourcePost(postId, 0, fields, PostedAt(entry), Text(entry, "sub"), Text(entry, "name"),
                Text(entry, "com"), SourceTextFormat.Html, Attachments: attachments?.AsReadOnly()));
        }
        if (posts.Count == 0) throw new JsonException("Opening post is missing.");
        return new SdkThreadSnapshot(new SourceThreadSnapshot(thread, ThreadUri(site, thread), title, SourceThreadState.Active,
            posts.AsReadOnly(), validators));
    }

    // Slot 0 is reserved for the primary file, even when it is missing.
    private const int MaximumAttachmentSlots = 1024;

    private static List<SourceAttachment>? Attachments(Site site, SourceThreadId thread, JsonElement entry, string postId,
        CancellationToken cancellationToken)
    {
        bool hasPrimary = HasValue(entry, "tim") || HasValue(entry, "ext") || IsDeletedFile(entry);
        bool hasExtras = entry.TryGetProperty("extra_files", out JsonElement extras) && extras.ValueKind != JsonValueKind.Null;
        if (!hasPrimary && !hasExtras) return null;

        List<SourceAttachment> attachments = new List<SourceAttachment>();
        if (hasPrimary) attachments.Add(Attachment(site, thread, entry, postId, 0));
        if (hasExtras)
        {
            if (extras.ValueKind != JsonValueKind.Array) throw new JsonException("Extra files must be an array.");
            ArrayBudget(extras, MaximumAttachmentSlots - 1);

            // Extra files always start at slot 1 so positions stay stable without a primary file.
            int position = 1;
            foreach (JsonElement file in extras.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file.ValueKind != JsonValueKind.Object) throw new JsonException("Extra file must be an object.");
                attachments.Add(Attachment(site, thread, file, postId, position));
                position++;
            }
        }
        return attachments.Count == 0 ? null : attachments;
    }

    private static SourceAttachment Attachment(Site site, SourceThreadId thread, JsonElement file, string postId, int position)
    {
        if (IsDeletedFile(file)) return new SourceAttachment(position, null, IsDeleted: true);

        string? extension = file.TryGetProperty("ext", out JsonElement ext) && ext.ValueKind == JsonValueKind.String
            ? ext.GetString()
            : null;
        if (extension is null || extension.Length is < 2 or > MaximumExtensionLength || extension[0] != '.'
            || !extension.Skip(1).All(char.IsAsciiLetterOrDigit))
            throw new JsonException("Invalid file extension.");

        if (!file.TryGetProperty("tim", out JsonElement timestamp)
            || timestamp.ValueKind is not JsonValueKind.String and not JsonValueKind.Number)
            throw new JsonException("Provider file token must be a string or number.");
        string? token = timestamp.ValueKind == JsonValueKind.String ? timestamp.GetString() : timestamp.GetRawText();
        if (string.IsNullOrEmpty(token) || token.Length > MaximumTokenLength
            || token.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
            throw new JsonException("Invalid provider file token.");

        (string? expectedMd5, string? expectedSha256) = ExpectedHashes(file);
        string? originalName = Text(file, "filename");
        return new SourceAttachment(position, postId + "-" + position.ToString(CultureInfo.InvariantCulture),
            Url: Endpoint(site, thread.BoardId, "src/" + token + extension),
            OriginalFileName: string.IsNullOrEmpty(originalName) ? null : originalName + extension, Extension: extension,
            ExpectedSize: Integer(file, "fsize"), ExpectedMd5: expectedMd5, ExpectedSha256: expectedSha256);
    }

    private static bool HasValue(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null;

    // Deletion is signalled by filedeleted: 1 or by the pseudo extension "deleted".
    private static bool IsDeletedFile(JsonElement file)
    {
        if (file.TryGetProperty("filedeleted", out JsonElement flag))
        {
            switch (flag.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.False:
                    break;
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.Number when flag.TryGetInt32(out int value) && value is 0 or 1:
                    if (value == 1) return true;
                    break;
                default:
                    throw new JsonException("Invalid file deletion flag.");
            }
        }
        return file.TryGetProperty("ext", out JsonElement ext) && ext.ValueKind == JsonValueKind.String
            && ext.ValueEquals("deleted");
    }

    // The md5 field holds Base64 of either 16 raw MD5 bytes, 32 ASCII hex digits (MD5),
    // or 64 ASCII hex digits (treated as a mandatory SHA-256 check).
    private static (string? Md5, string? Sha256) ExpectedHashes(JsonElement file)
    {
        if (!file.TryGetProperty("md5", out JsonElement hash) || hash.ValueKind == JsonValueKind.Null) return (null, null);
        if (hash.ValueKind != JsonValueKind.String) throw new JsonException("File hash must be a string.");

        // Values decoding to more than 64 bytes do not fit the buffer and are rejected.
        Span<byte> buffer = stackalloc byte[64];
        if (!Convert.TryFromBase64String(hash.GetString()!, buffer, out int length))
            throw new JsonException("Invalid file hash encoding.");

        ReadOnlySpan<byte> decoded = buffer[..length];
        return length switch
        {
            16 => (Convert.ToBase64String(decoded), null),
            32 => (Convert.ToBase64String(HexBytes(decoded)), null),
            64 => (null, Convert.ToHexString(HexBytes(decoded)).ToLowerInvariant()),
            _ => throw new JsonException("Unsupported file hash length."),
        };
    }

    private static byte[] HexBytes(ReadOnlySpan<byte> asciiHex)
    {
        try
        {
            // Non-ASCII bytes decode to '?', which is not a hex digit and fails below.
            return Convert.FromHexString(System.Text.Encoding.ASCII.GetString(asciiHex));
        }
        catch (FormatException error)
        {
            throw new JsonException("Invalid hexadecimal file hash.", error);
        }
    }

    private static readonly string[] JsDateFormats =
    {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:ss'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd'T'HH:mm:sszzz"
    };

    private static CatalogSnapshot ParseJsCatalog(Site site, SourceBoardId board, JsonElement root,
        SourceValidators? validators, CancellationToken cancellationToken)
    {
        List<SourceThreadReference> threads = new List<SourceThreadReference>();
        ArrayBudget(root, SdkLimits.MaximumCollectionCount);
        foreach (JsonElement entry in root.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsCheckBoard(entry, board.BoardId);
            if (entry.TryGetProperty("thread", out JsonElement parent) && parent.ValueKind != JsonValueKind.Null)
                throw new JsonException("A catalog entry must be a thread opener.");
            SourceThreadId thread = new SourceThreadId(site.SourceId, board.BoardId, JsId(entry, "postId"));
            (string? text, SourceTextFormat format) = JsBody(entry);
            threads.Add(new SourceThreadReference(thread, ThreadUri(site, thread), Text(entry, "subject"), text,
                format, JsPostedAt(entry), Count(entry, "replyposts"), Count(entry, "replyfiles")));
        }
        return new CatalogSnapshot(new SourceCatalogSnapshot(board, threads.AsReadOnly(), IsComplete: false, Validators: validators));
    }

    private static SdkThreadSnapshot ParseJsThread(Site site, SourceThreadId thread, JsonElement root,
        SourceValidators? validators, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (JsId(root, "postId") != thread.ThreadId)
            throw new JsonException("The opener belongs to another thread.");
        List<SourcePost> posts = new List<SourcePost> { JsPost(site, thread, root, true, cancellationToken) };
        if (root.TryGetProperty("replies", out JsonElement replies))
        {
            ArrayBudget(replies, SdkLimits.MaximumCollectionCount - 1);
            foreach (JsonElement reply in replies.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                posts.Add(JsPost(site, thread, reply, false, cancellationToken));
            }
        }
        return new SdkThreadSnapshot(new SourceThreadSnapshot(thread, ThreadUri(site, thread), Text(root, "subject"),
            SourceThreadState.Active, posts.AsReadOnly(), validators));
    }

    private static SourcePost JsPost(Site site, SourceThreadId thread, JsonElement entry, bool opener,
        CancellationToken cancellationToken)
    {
        JsCheckBoard(entry, thread.BoardId);
        string postId = JsId(entry, "postId");
        string? parent = entry.TryGetProperty("thread", out JsonElement value) && value.ValueKind != JsonValueKind.Null
            ? Id(value) : null;
        if (opener ? parent != null : parent != null && parent != thread.ThreadId)
            throw new JsonException("Post belongs to another thread.");
        SourceFieldPresence fields = Present(entry, "date", SourceFieldPresence.PostedAt)
            | Present(entry, "subject", SourceFieldPresence.Subject)
            | Present(entry, "name", SourceFieldPresence.Author);
        if (entry.TryGetProperty("message", out _) || entry.TryGetProperty("nomarkup", out _))
            fields |= SourceFieldPresence.Text;
        (string? text, SourceTextFormat format) = JsBody(entry);
        List<SourceAttachment>? attachments = null;
        if (entry.TryGetProperty("files", out JsonElement files))
        {
            fields |= SourceFieldPresence.Attachments;
            ArrayBudget(files, 1024);
            attachments = new List<SourceAttachment>();
            int position = 0;
            foreach (JsonElement file in files.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                attachments.Add(JsAttachment(site, file, postId, position++));
            }
        }
        return new SourcePost(postId, 0, fields, JsPostedAt(entry), Text(entry, "subject"), Text(entry, "name"),
            text, format, Attachments: attachments?.AsReadOnly());
    }

    private static SourceAttachment JsAttachment(Site site, JsonElement file, string postId, int position)
    {
        JsRejectLinkedFile(file);
        string token = file.GetProperty("filename").GetString() ?? throw new JsonException("Missing provider filename.");
        if (!JsValidFileToken(token))
            throw new JsonException("Invalid provider file token.");
        string extension = file.GetProperty("extension").GetString() ?? throw new JsonException("Missing extension.");
        if (!JsValidExtension(extension))
            throw new JsonException("Invalid attachment extension.");
        long? size = Integer(file, "size");
        if (size < 0)
            throw new JsonException("Invalid attachment size.");
        return new SourceAttachment(position, postId + "-" + position.ToString(CultureInfo.InvariantCulture),
            Url: JsFileUri(site, token),
            OriginalFileName: Text(file, "originalFilename"),
            Extension: extension,
            ExpectedSize: size,
            ExpectedSha256: Text(file, "hash"),
            MimeType: Text(file, "mimetype"));
    }

    private static void JsCheckBoard(JsonElement entry, string board)
    {
        if (entry.TryGetProperty("board", out JsonElement value) && value.GetString() != board)
            throw new JsonException("Post belongs to another board.");
    }

    private static (string? Text, SourceTextFormat Format) JsBody(JsonElement entry) =>
        entry.TryGetProperty("message", out _)
            ? (Text(entry, "message"), SourceTextFormat.Html)
            : (Text(entry, "nomarkup"), SourceTextFormat.PlainText);

    private static DateTimeOffset? JsPostedAt(JsonElement item)
    {
        string? value = Text(item, "date");
        if (value == null) return null;
        if (!DateTimeOffset.TryParseExact(value, JsDateFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset date))
            throw new JsonException("Invalid zoned ISO post date.");
        return date;
    }

    private static Uri JsFileUri(Site site, string token)
    {
        Uri fileBase = new Uri(site.BaseUri, "file/");
        string escaped = Uri.EscapeDataString(token);
        Uri original = new Uri(fileBase, escaped);
        if (!JsSameHost(site, original)
            || original.Query.Length != 0 || original.Fragment.Length != 0 || original.UserInfo.Length != 0
            || original.AbsolutePath != fileBase.AbsolutePath + escaped)
            throw new JsonException("Attachment original URI violates the same-host contract.");
        return original;
    }

    private static bool JsSameHost(Site site, Uri candidate) =>
        candidate.IsAbsoluteUri && site.BaseUri.IsAbsoluteUri
        && string.Equals(candidate.Scheme, site.BaseUri.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(candidate.IdnHost, site.BaseUri.IdnHost, StringComparison.OrdinalIgnoreCase)
        && candidate.Port == site.BaseUri.Port
        && !string.IsNullOrWhiteSpace(site.Host)
        && (string.Equals(candidate.IdnHost, site.Host, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate.Host, site.Host, StringComparison.OrdinalIgnoreCase)
            || (!candidate.IsDefaultPort && string.Equals(candidate.Authority, site.Host, StringComparison.OrdinalIgnoreCase)));

    private static void JsRejectLinkedFile(JsonElement file)
    {
        if (JsHasLinkValue(file, "linked")
            || JsHasLinkValue(file, "isLinked")
            || JsHasLinkValue(file, "external")
            || JsHasLinkValue(file, "link")
            || JsHasLinkValue(file, "url")
            || JsHasLinkValue(file, "href")
            || JsHasLinkValue(file, "externalUrl"))
            throw new JsonException("Linked files are not supported.");
    }

    private static bool JsHasLinkValue(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value)
        && value.ValueKind != JsonValueKind.Null
        && value.ValueKind != JsonValueKind.False
        && (value.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(value.GetString()));

    private static bool JsValidFileToken(string token) =>
        token.Length > 0 && token.Length <= 256 && token is not "." and not ".."
        && token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool JsValidExtension(string extension) =>
        extension.Length is >= 2 and <= 32 && extension[0] == '.' && extension != ".."
        && extension.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');

    private static string JsId(JsonElement item, string name) => Id(item.GetProperty(name));

    private static CatalogSnapshot ParseLynxCatalog(Site site, SourceBoardId board, JsonElement root,
        SourceValidators? validators, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool wrapped = site.Parser == Engine.WrappedLynx;
        JsonElement entries = root;
        if (wrapped)
        {
            JsonElement boardInfo = LynxObject(root, "board");
            if (Text(boardInfo, "uri") != board.BoardId)
                throw new JsonException("Catalog board mismatch.");
            if (!root.TryGetProperty("threads", out entries))
                throw new JsonException("Missing threads.");
        }
        ArrayBudget(entries, SdkLimits.MaximumCollectionCount);
        List<SourceThreadReference> threads = new List<SourceThreadReference>();
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (wrapped)
                RequireLynxObject(entry);
            RequireLynxBoard(entry, board.BoardId);
            SourceThreadId thread = new SourceThreadId(board.SourceId, board.BoardId, LynxId(entry, "threadId"));
            (string? text, SourceTextFormat format) = LynxBody(entry);
            threads.Add(new SourceThreadReference(thread, ThreadUri(site, thread), Text(entry, "subject"), text, format,
                ReplyCount: Count(entry, wrapped ? "replyCount" : "postCount")));
        }
        return new CatalogSnapshot(new SourceCatalogSnapshot(board, threads.AsReadOnly(), IsComplete: false,
            Validators: validators));
    }

    private static SdkThreadSnapshot ParseLynxThread(Site site, SourceThreadId thread, JsonElement root,
        SourceValidators? validators, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool wrapped = site.Parser == Engine.WrappedLynx;
        // The wrapped format nests the opening post, while replies stay at the top level.
        JsonElement opening = wrapped ? LynxObject(root, "thread") : root;
        if (LynxId(root, "threadId") != thread.ThreadId || LynxId(opening, "threadId") != thread.ThreadId
            || Text(opening, "boardUri") != thread.BoardId)
            throw new JsonException("Thread resource mismatch.");
        if (!root.TryGetProperty("posts", out JsonElement postArray))
            throw new JsonException("Missing posts.");
        ArrayBudget(postArray, SdkLimits.MaximumCollectionCount - 1);
        List<SourcePost> posts = new List<SourcePost>
        {
            LynxPost(site, thread.BoardId, opening, thread.ThreadId, cancellationToken)
        };
        foreach (JsonElement entry in postArray.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (wrapped)
            {
                // Wrapped replies must always identify both their board and their thread.
                RequireLynxObject(entry);
                if (Text(entry, "boardUri") != thread.BoardId || LynxId(entry, "threadId") != thread.ThreadId)
                    throw new JsonException("Reply resource mismatch.");
            }
            else
            {
                RequireLynxBoard(entry, thread.BoardId);
                if (HasLynxValue(entry, "threadId", out JsonElement parent) && Id(parent) != thread.ThreadId)
                    throw new JsonException("Reply thread mismatch.");
            }
            posts.Add(LynxPost(site, thread.BoardId, entry, LynxId(entry, "postId"), cancellationToken));
        }
        return new SdkThreadSnapshot(new SourceThreadSnapshot(thread, ThreadUri(site, thread), Text(opening, "subject"),
            SourceThreadState.Active, posts.AsReadOnly(), validators));
    }

    private static SourcePost LynxPost(Site site, string boardId, JsonElement entry, string postId,
        CancellationToken cancellationToken)
    {
        SourceFieldPresence fields = Present(entry, "creation", SourceFieldPresence.PostedAt)
            | Present(entry, "subject", SourceFieldPresence.Subject)
            | Present(entry, "name", SourceFieldPresence.Author);
        if (entry.TryGetProperty("markdown", out _) || entry.TryGetProperty("message", out _))
            fields |= SourceFieldPresence.Text;
        (string? text, SourceTextFormat format) = LynxBody(entry);
        DateTimeOffset? created = null;
        if (Text(entry, "creation") is string time)
        {
            if (!DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
                throw new JsonException("Invalid creation time.");
            created = parsed;
        }
        List<SourceAttachment>? attachments = null;
        if (entry.TryGetProperty("files", out JsonElement files))
        {
            fields |= SourceFieldPresence.Attachments;
            ArrayBudget(files, 1024);
            attachments = new List<SourceAttachment>();
            int index = 0;
            foreach (JsonElement file in files.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                int position = index++;
                // An embedded video has no local original. Preserve the positions of later files.
                if (site.Parser == Engine.WrappedLynx && LynxFlag(file, "isYouTube")) continue;
                attachments.Add(LynxAttachment(site, boardId, file, position,
                    postId + "-" + position.ToString(CultureInfo.InvariantCulture)));
            }
        }
        return new SourcePost(postId, 0, fields, created, Text(entry, "subject"), Text(entry, "name"), text, format,
            Attachments: attachments?.AsReadOnly());
    }

    private static SourceAttachment LynxAttachment(Site site, string boardId, JsonElement file, int position, string id)
    {
        if (site.Parser == Engine.WrappedLynx)
        {
            RequireLynxObject(file);
            if (LynxFlag(file, "deleted")) return new SourceAttachment(position, null, IsDeleted: true);
        }
        Uri url = LynxMediaUri(site, boardId, Text(file, "path"));
        string name = url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..];
        int dot = name.LastIndexOf('.');
        string? extension = dot >= 0 ? name[dot..] : null;
        return new SourceAttachment(position, id, Url: url, OriginalFileName: Text(file, "originalName"),
            Extension: extension, ExpectedSize: Integer(file, "size"), MimeType: Text(file, "mime"),
            ExpectedSha256: LynxSha256(file));
    }

    private static Uri LynxMediaUri(Site site, string boardId, string? path)
    {
        string prefix = site.Parser == Engine.WrappedLynx
            ? "/" + Uri.EscapeDataString(boardId) + "/src/"
            : "/.media/";
        if (path is null || !path.StartsWith(prefix, StringComparison.Ordinal) || path.Length <= prefix.Length
            || path[prefix.Length..].Any(character => !char.IsAsciiLetterOrDigit(character)
                && character is not '.' and not '-' and not '_'))
            throw new JsonException("Unsupported media path.");
        Uri url = new Uri(site.BaseUri, path);
        // The exact path comparison also rejects dot segments normalized by Uri.
        if (url.Scheme != Uri.UriSchemeHttps || site.BaseUri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(url.IdnHost, site.Host, StringComparison.OrdinalIgnoreCase)
            || url.Port != site.BaseUri.Port || url.UserInfo.Length != 0
            || !string.Equals(url.AbsolutePath, path, StringComparison.Ordinal))
            throw new JsonException("Unsupported media origin.");
        return url;
    }

    private static string? LynxSha256(JsonElement file)
    {
        if (!HasLynxValue(file, "sha256", out JsonElement value))
            return null;
        string? hash = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit))
            return hash.ToLowerInvariant();
        throw new JsonException("Invalid SHA-256.");
    }

    private static bool LynxFlag(JsonElement item, string name)
    {
        if (!HasLynxValue(item, name, out JsonElement value))
            return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException("Invalid " + name + ".")
        };
    }

    private static JsonElement LynxObject(JsonElement item, string name)
    {
        RequireLynxObject(item);
        if (!item.TryGetProperty(name, out JsonElement value))
            throw new JsonException("Missing " + name + ".");
        RequireLynxObject(value);
        return value;
    }

    private static void RequireLynxObject(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new JsonException("Expected a JSON object.");
    }

    private static (string? Text, SourceTextFormat Format) LynxBody(JsonElement item) =>
        item.TryGetProperty("markdown", out _)
            ? (Text(item, "markdown"), SourceTextFormat.Html)
            : (Text(item, "message"), SourceTextFormat.PlainText);

    private static string LynxId(JsonElement item, string name) => HasLynxValue(item, name, out JsonElement value)
        ? Id(value)
        : throw new JsonException("Missing " + name + ".");

    private static void RequireLynxBoard(JsonElement item, string boardId)
    {
        if (HasLynxValue(item, "boardUri", out _) && Text(item, "boardUri") != boardId)
            throw new JsonException("Board mismatch.");
    }

    private static bool HasLynxValue(JsonElement item, string name, out JsonElement value) =>
        item.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;

    private static Uri Endpoint(Site site, string board, string suffix) => new Uri(site.BaseUri, Uri.EscapeDataString(board) + "/" + suffix);

    private static Uri ThreadUri(Site site, SourceThreadId thread) => Endpoint(site, thread.BoardId, site.ThreadPath + thread.ThreadId + site.ThreadSuffix);

    private static bool SameEndpoint(Uri expected, Uri actual) => actual.IsAbsoluteUri && actual.Scheme == expected.Scheme
        && actual.IdnHost == expected.IdnHost && actual.Port == expected.Port && actual.AbsolutePath == expected.AbsolutePath
        && actual.Query.Length == 0 && actual.Fragment.Length == 0 && actual.UserInfo.Length == 0;

    private static bool BoardValid(string board) => !string.IsNullOrEmpty(board) && board.Length <= 128
        && board.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private static bool DecimalIdValid(string id) => !string.IsNullOrEmpty(id) && id.Length <= SdkLimits.MaximumIdentifierLength
        && id.All(char.IsAsciiDigit) && (id.Length == 1 || id[0] != '0');

    private static bool PostIdValid(string id) => DecimalIdValid(id) && id != "0";

    private static bool HasHttpValidator(SourceValidators? validators) =>
        !string.IsNullOrWhiteSpace(validators?.EntityTag) || validators?.LastModified is not null;

    private static void RequireBoard(JsonElement entry, string board)
    {
        if (Text(entry, "board") is string observed && observed != board)
            throw new JsonException("Entry belongs to a different board.");
    }

    private static void ArrayBudget(JsonElement array, int maximum)
    {
        if (array.GetArrayLength() > maximum) throw new JsonException("Metadata collection exceeds the SDK limit.");
    }

    private static string PostId(JsonElement entry)
    {
        string id = Id(entry.GetProperty("no"));
        return id != "0" ? id : throw new JsonException("Invalid post identity.");
    }

    private static string? Parent(JsonElement entry) =>
        entry.TryGetProperty("resto", out JsonElement value) && value.ValueKind != JsonValueKind.Null ? Id(value) : null;

    private static string Id(JsonElement value)
    {
        string? id = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        return id is not null && DecimalIdValid(id) ? id : throw new JsonException("Invalid decimal identity.");
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static long? Integer(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetInt64() : null;

    private static int? Count(JsonElement item, string name) => Integer(item, name) is long value ? checked((int)value) : null;

    private static DateTimeOffset? PostedAt(JsonElement item) =>
        Integer(item, "time") is long seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static SourceFieldPresence Present(JsonElement item, string name, SourceFieldPresence field) =>
        item.TryGetProperty(name, out _) ? field : SourceFieldPresence.None;

    private static FailureDetail InvalidHttpResult() => new FailureDetail("invalid_http_result", "Unknown host HTTP result.");

    private static FailureDetail UnexpectedEndpoint(int status) =>
        new FailureDetail("unexpected_endpoint", "The response is not from the requested metadata endpoint.", status);

    private static FailureDetail MissingBaseline() =>
        new FailureDetail("missing_baseline", "304 requires an accepted snapshot and its HTTP validator.", 304);

    private static FailureDetail InvalidPayload() =>
        new FailureDetail("invalid_payload", "The metadata response has an invalid JSON shape or violates the source contract.", 200);

    private static FailureDetail TooLarge() =>
        new FailureDetail("metadata_too_large", "The metadata response exceeds the SDK body limit.", 200);

    private static FailureDetail HttpFailure(int status) =>
        new FailureDetail("http_failure", "Metadata requires HTTP 200; this status is not a verified thread-end signal.", status);

    private static bool PayloadError(Exception error) => error is JsonException or KeyNotFoundException or InvalidDataException
        or InvalidOperationException or FormatException or OverflowException or ArgumentException;
}
