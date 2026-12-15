using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace MeowChan.PluginSdk;

public sealed record ValidationIssue(string Path, string Code, string Message);

/// <summary>
/// Pure validation with no registration, HTTP, file access or lifecycle effects. Validate
/// every worker response against its expected request before passing it to host services.
/// Cross-plugin conflicts are reported separately; ordering never selects a winner.
/// </summary>
public static partial class SdkValidation
{
    private const int MaximumAggregateSources = 256;
    private const int MaximumAggregateRoutes = 1024;

    public static IReadOnlyList<ValidationIssue> ValidateDescription(PluginDescription description)
    {
        Checks checks = new Checks();
        checks.Description(description, "plugin");
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateDescriptions(IReadOnlyList<PluginDescription> descriptions)
    {
        Checks checks = new Checks();
        HashSet<string> plugins = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> sources = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, List<(string SourceId, RouteShape Shape)>> routes = new Dictionary<string, List<(string, RouteShape)>>(StringComparer.OrdinalIgnoreCase);
        int totalSources = 0;
        int totalRoutes = 0;
        bool budgetExceeded = false;
        checks.List(descriptions, "plugins", (description, path) =>
        {
            if (budgetExceeded) return;
            Checks descriptionChecks = new Checks();
            descriptionChecks.Description(description, path);
            if (descriptionChecks.Issues.Count != 0)
            {
                foreach (ValidationIssue issue in descriptionChecks.Issues) checks.Add(issue.Path, issue.Code, issue.Message);
                return;
            }
            totalSources += description.Sources.Count;
            totalRoutes += description.Sources.Sum(source => source.Routes.Count);
            if (totalSources > MaximumAggregateSources || totalRoutes > MaximumAggregateRoutes)
            {
                checks.Add(path, "too_large", "Combined descriptions exceed the source/route validation budget (256 sources, 1024 routes).");
                budgetExceeded = true;
                return;
            }
            if (!plugins.Add(description.PluginId)) checks.Add(path + ".pluginId", "duplicate_plugin", "Plugin identity is already declared.");
            foreach (SourceDescription source in description.Sources)
            {
                if (!sources.Add(source.SourceId)) checks.Add(path + ".sources", "duplicate_source", "Source identity is already declared.");
                foreach (UrlRoute route in source.Routes)
                {
                    if (!routes.TryGetValue(route.Host, out List<(string SourceId, RouteShape Shape)>? hostRoutes))
                    {
                        hostRoutes = new List<(string, RouteShape)>();
                        routes.Add(route.Host, hostRoutes);
                    }
                    RouteShape shape = new RouteShape(route);
                    if (hostRoutes.Any(existing => existing.SourceId != source.SourceId && RoutesOverlap(existing.Shape, shape)))
                        checks.Add(path + ".sources.routes", "route_conflict", "More than one source can own this URL route.");
                    hostRoutes.Add((source.SourceId, shape));
                }
            }
        }, 256);
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateSettings(SettingsSchema schema, SettingsSnapshot settings,
        SettingScope scope)
    {
        Checks checks = new Checks();
        checks.Schema(schema, "schema", scope);
        checks.Settings(schema, settings, "settings");
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateConfiguration(PluginDescription description,
        PluginConfiguration configuration)
    {
        Checks checks = new Checks();
        if (description is null || configuration is null)
        {
            checks.Add("configuration", "missing", "Description and active configuration are required.");
            return checks.Issues;
        }
        checks.Identity(configuration.Revision, "configuration.revision");
        checks.Settings(description.Settings, configuration.PluginSettings, "configuration.pluginSettings");
        if (configuration.SourceSettings is null)
            checks.Add("configuration.sourceSettings", "missing", "A source-settings map is required.");
        else
        {
            if (configuration.SourceSettings.Count > 64)
                checks.Add("configuration.sourceSettings", "too_large", "Too many source-settings entries.");
            else foreach ((string sourceId, SettingsSnapshot settings) in configuration.SourceSettings)
            {
                SourceDescription? source = description.Sources?.FirstOrDefault(value => value is not null && value.SourceId == sourceId);
                if (source is null) checks.Add("configuration.sourceSettings." + sourceId, "unknown_source", "Settings reference an undeclared source.");
                else checks.Settings(source.Settings, settings, "configuration.sourceSettings." + sourceId);
            }
            foreach (SourceDescription source in description.Sources ?? Array.Empty<SourceDescription>())
                if (source is not null && !configuration.SourceSettings.ContainsKey(source.SourceId))
                    checks.Add("configuration.sourceSettings." + source.SourceId, "missing", "Each declared source requires an explicit settings snapshot.");
        }
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateThreadResult(ThreadReadRequest request,
        ThreadReadResult result, SourceDescription source)
    {
        Checks checks = new Checks();
        if (request is null || source is null)
        {
            checks.Add("request", "missing", "Request and source description are required.");
            return checks.Issues;
        }
        checks.ThreadId(request.Thread, "request.thread");
        checks.SameSource(request.Thread?.SourceId, source.SourceId, "request.thread.sourceId");
        checks.RouteIdentity(source, SourceResourceKind.Thread, request.Thread?.BoardId, request.Thread?.ThreadId, "request.thread");
        checks.Validators(request.Validators, "request.validators");
        switch (result)
        {
            case ThreadSnapshot snapshot:
                checks.ThreadSnapshot(snapshot.Snapshot, source, "result.snapshot");
                if (snapshot.Snapshot?.Thread != request.Thread) checks.Add("result.snapshot.thread", "wrong_resource", "Snapshot does not identify the requested thread.");
                break;
            case ThreadUnchanged unchanged:
                checks.ExpectedThread(unchanged.Thread, request.Thread, "result.thread");
                checks.Validators(unchanged.Validators, "result.validators", required: true);
                if (!request.HasSnapshot) checks.Add("result", "missing_baseline", "Unchanged requires a previously accepted snapshot.");
                break;
            case ThreadNotFound notFound:
                checks.ExpectedThread(notFound.Thread, request.Thread, "result.thread");
                if (notFound.HttpStatusCode is not null and not 404 and not 410)
                    checks.Add("result.httpStatusCode", "not_terminal", "Only a verified 404/410 may be transported as HTTP thread absence.");
                break;
            case ThreadDeferred deferred:
                checks.ExpectedThread(deferred.Thread, request.Thread, "result.thread");
                checks.Deferred(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode, "result");
                break;
            case ThreadFailure failure:
                checks.ExpectedThread(failure.Thread, request.Thread, "result.thread");
                checks.Failure(failure.Failure, "result.failure");
                break;
            default:
                checks.Add("result", "wrong_result_kind", "A known thread result is required.");
                break;
        }
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateCatalogResult(CatalogReadRequest request,
        CatalogReadResult result, SourceDescription source)
    {
        Checks checks = new Checks();
        if (request is null || source is null)
        {
            checks.Add("request", "missing", "Request and source description are required.");
            return checks.Issues;
        }
        checks.BoardId(request.Board, "request.board");
        checks.SameSource(request.Board?.SourceId, source.SourceId, "request.board.sourceId");
        checks.RouteIdentity(source, request.IsArchive ? SourceResourceKind.BoardArchive : SourceResourceKind.Board,
            request.Board?.BoardId, null, "request.board");
        checks.Page(request.Cursor, request.Page, "request");
        if (request.IsArchive && source.Routes?.Any(route => route is { Kind: SourceResourceKind.BoardArchive, IsCanonical: true }) != true)
            checks.Add("request.isArchive", "unsupported_archive", "The source did not declare a board archive.");
        checks.Validators(request.Validators, "request.validators");
        switch (result)
        {
            case CatalogSnapshot snapshot:
                checks.CatalogSnapshot(snapshot.Snapshot, source, "result.snapshot");
                if (snapshot.Snapshot?.Board != request.Board) checks.Add("result.snapshot.board", "wrong_resource", "Snapshot does not identify the requested board.");
                break;
            case CatalogUnchanged unchanged:
                checks.ExpectedBoard(unchanged.Board, request.Board, "result.board");
                checks.Validators(unchanged.Validators, "result.validators", required: true);
                if (!request.HasSnapshot) checks.Add("result", "missing_baseline", "Unchanged requires a previously accepted snapshot.");
                break;
            case CatalogDeferred deferred:
                checks.ExpectedBoard(deferred.Board, request.Board, "result.board");
                checks.Deferred(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode, "result");
                break;
            case CatalogFailure failure:
                checks.ExpectedBoard(failure.Board, request.Board, "result.board");
                checks.Failure(failure.Failure, "result.failure");
                break;
            default:
                checks.Add("result", "wrong_result_kind", "A known catalog result is required.");
                break;
        }
        return checks.Issues;
    }

    /// <summary>
    /// Validates a search request against the source description: post-search capability, query bound, page
    /// 1..1000, limit 1..100 and the cursor rules (only for a <see cref="PostOrderKind.DecimalPostId"/> source,
    /// a canonical decimal post id, page 1). Issues never echo query or cursor text.
    /// </summary>
    public static IReadOnlyList<ValidationIssue> ValidateBooruSearchRequest(BooruSearchRequest request,
        SourceDescription source)
    {
        Checks checks = new Checks();
        checks.BooruSearchRequest(request, source);
        return checks.Issues;
    }

    /// <summary>
    /// Validates the request and its result: the page echoes source, query and page, holds at most Limit posts
    /// with unique ids of the source and consistent presence flags, URLs on declared hosts; for a decimal-ordered
    /// source also strictly descending canonical ids, ids below the request cursor and the next cursor rule.
    /// </summary>
    public static IReadOnlyList<ValidationIssue> ValidateBooruSearchResult(BooruSearchRequest request,
        BooruSearchResult result, SourceDescription source)
    {
        Checks checks = new Checks();
        checks.BooruSearchRequest(request, source);
        if (request is null || source is null) return checks.Issues;
        switch (result)
        {
            case BooruSearchSnapshot snapshot:
                checks.BooruSearchPage(snapshot.Page, request, source, "result.page");
                break;
            case BooruSearchDeferred deferred:
                checks.SameSource(deferred.SourceId, request.SourceId, "result.sourceId");
                checks.Deferred(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode, "result");
                break;
            case BooruSearchFailure failure:
                checks.SameSource(failure.SourceId, request.SourceId, "result.sourceId");
                checks.Failure(failure.Failure, "result.failure");
                break;
            default:
                checks.Add("result", "wrong_result_kind", "A known booru search result is required.");
                break;
        }
        return checks.Issues;
    }

    /// <summary>Validates a single-post request: identity of the described post-search source (canonical decimal for a decimal-ordered source).</summary>
    public static IReadOnlyList<ValidationIssue> ValidateBooruPostRequest(BooruPostRequest request,
        SourceDescription source)
    {
        Checks checks = new Checks();
        checks.BooruPostRequest(request, source);
        return checks.Issues;
    }

    /// <summary>
    /// Validates the request and its result: a snapshot identifies the requested post and passes the post rules;
    /// not found, deferred and failure identify the requested post, and a not-found status is 404 or 410 when given.
    /// </summary>
    public static IReadOnlyList<ValidationIssue> ValidateBooruPostResult(BooruPostRequest request,
        BooruPostResult result, SourceDescription source)
    {
        Checks checks = new Checks();
        checks.BooruPostRequest(request, source);
        if (request is null || source is null) return checks.Issues;
        switch (result)
        {
            case BooruPostSnapshot snapshot:
                checks.BooruPost(snapshot.Post, source, "result.post");
                if (snapshot.Post?.Id != request.Post) checks.Add("result.post.id", "wrong_resource", "Snapshot does not identify the requested post.");
                break;
            case BooruPostNotFound notFound:
                checks.ExpectedBooruPost(notFound.Post, request.Post, "result.post");
                if (notFound.HttpStatusCode is not null and not 404 and not 410)
                    checks.Add("result.httpStatusCode", "not_terminal", "Only a verified 404/410 may be transported as HTTP post absence.");
                break;
            case BooruPostDeferred deferred:
                checks.ExpectedBooruPost(deferred.Post, request.Post, "result.post");
                checks.Deferred(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode, "result");
                break;
            case BooruPostFailure failure:
                checks.ExpectedBooruPost(failure.Post, request.Post, "result.post");
                checks.Failure(failure.Failure, "result.failure");
                break;
            default:
                checks.Add("result", "wrong_result_kind", "A known booru post result is required.");
                break;
        }
        return checks.Issues;
    }

    /// <summary>
    /// Validates only the booru post-search profile of one source (<see cref="SourceDescription.BooruProfile"/>): a
    /// missing profile, or one on a source without post search, is an issue. Description validation applies the same
    /// checks to every declared profile.
    /// </summary>
    public static IReadOnlyList<ValidationIssue> ValidateBooruProfile(SourceDescription source)
    {
        Checks checks = new Checks();
        if (source?.BooruProfile is null) checks.Add("source.booruProfile", "missing", "A booru profile is required.");
        else if (!source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
            checks.Add("source.booruProfile", "unexpected_profile", "Only a post-search source declares a booru profile.");
        else checks.BooruProfileOf(source.BooruProfile, source.PostOrder, "source.booruProfile");
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateHttpRequest(HostHttpRequest request, SourceDescription source)
    {
        Checks checks = new Checks();
        checks.HttpRequest(request, source, "request");
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateHttpResult(HostHttpRequest request,
        HostHttpResult result, SourceDescription source)
    {
        Checks checks = new Checks();
        checks.HttpRequest(request, source, "request");
        switch (result)
        {
            case HostHttpResponse response:
                checks.HttpStatus(response.StatusCode, "result.statusCode", required: true);
                checks.AllowedHttpUri(response.FinalUri, source, "result.finalUri");
                checks.Headers(response.Headers, "result.headers", requestHeaders: false);
                checks.Validators(response.Validators, "result.validators");
                if (response.Body is null) checks.Add("result.body", "missing", "Response body must be present, including an empty body.");
                else
                {
                    if (response.Body.Length > SdkLimits.MaximumMetadataBytes) checks.Add("result.body", "too_large", "Decompressed metadata body exceeds its byte limit.");
                    if ((request?.Method == HostHttpMethod.Head || response.StatusCode is 204 or 304) && response.Body.Length != 0)
                        checks.Add("result.body", "unexpected_body", "HEAD, 204 and 304 responses must have an empty body.");
                }
                break;
            case HostHttpDeferred deferred:
                checks.Deferred(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode, "result");
                break;
            case HostHttpFailure failure:
                checks.Failure(failure.Failure, "result.failure");
                break;
            default:
                checks.Add("result", "wrong_result_kind", "A known host HTTP result is required.");
                break;
        }
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateImageFilterRequest(ImageFilterRequest request,
        FilterDescription filter)
    {
        Checks checks = new Checks();
        if (request is null || filter is null)
        {
            checks.Add("request", "missing", "Filter description and request are required.");
            return checks.Issues;
        }
        checks.Identity(request.FilterKey, "request.filterKey");
        if (request.FilterKey != filter.Key) checks.Add("request.filterKey", "wrong_filter", "Request identifies another filter.");
        FilterCandidate? candidate = request.Candidate;
        if (candidate is null) checks.Add("request.candidate", "missing", "A candidate is required.");
        else
        {
            checks.MediaId(candidate.Id, "request.candidate.id");
            checks.Identity(candidate.PostId, "request.candidate.postId");
            if (candidate.Position < 0) checks.Add("request.candidate.position", "invalid_position", "Position must be nonnegative.");
            checks.WebUri(candidate.Url, "request.candidate.url");
            checks.Text(candidate.OriginalFileName, "request.candidate.originalFileName", 4096);
            checks.Text(candidate.MimeType, "request.candidate.mimeType", 256);
        }
        checks.Identity(request.InputRevision, "request.inputRevision");
        checks.Identity(request.MediaRevision, "request.mediaRevision");
        checks.Identity(request.AssetToken, "request.assetToken");
        checks.Identity(request.EffectiveRuleRevision, "request.effectiveRuleRevision");
        checks.Identity(request.PluginBuildRevision, "request.pluginBuildRevision");
        checks.Identity(request.ConfigurationRevision, "request.configurationRevision");
        checks.Identity(request.GrantRevision, "request.grantRevision");
        if (request.OriginalSize <= 0 || request.OriginalSize > SdkLimits.MaximumImageBytes)
            checks.Add("request.originalSize", "image_size_limit", "Original bytes must fit the image byte budget.");
        checks.Sha256(request.OriginalSha256, "request.originalSha256", required: true);
        checks.Settings(filter.Settings, request.RuleSettings, "request.ruleSettings");
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateImageFilterResult(ImageFilterResult result)
    {
        Checks checks = new Checks();
        if (result is null) checks.Add("result", "missing", "A filter result is required.");
        else
        {
            checks.EnumValue(result.Outcome, "result.outcome");
            checks.Identity(result.ReasonCode, "result.reasonCode");
            checks.Text(result.Message, "result.message", SdkLimits.MaximumDiagnosticLength);
        }
        return checks.Issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateImageRead(string assetToken, long offset, int count, long assetSize)
    {
        Checks checks = new Checks();
        checks.Identity(assetToken, "assetToken");
        if (assetSize <= 0 || assetSize > SdkLimits.MaximumImageBytes) checks.Add("assetSize", "image_size_limit", "Invalid staged image size.");
        if (offset < 0 || offset > assetSize) checks.Add("offset", "invalid_offset", "Offset must be inside the image or exactly at its end.");
        if (count <= 0 || count > SdkLimits.MaximumImageChunkBytes) checks.Add("count", "chunk_limit", "Read count must be between 1 and 64 KiB.");
        return checks.Issues;
    }

    public static void ThrowIfInvalid(IReadOnlyList<ValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        if (issues.Count != 0)
            throw new InvalidDataException(string.Join("; ", issues.Select(issue => $"{issue.Path}: {issue.Code}: {issue.Message}")));
    }

    private static bool RoutesOverlap(RouteShape first, RouteShape second)
    {
        return first.Variants.Any(left => second.Variants.Any(right => RouteVariantsOverlap(left, right)));
    }

    private static bool RouteVariantsOverlap(RouteSegment[] first, RouteSegment[] second)
    {
        if (first.Length != second.Length) return false;
        for (int index = 0; index < first.Length; index++)
        {
            RouteSegment left = first[index];
            RouteSegment right = second[index];
            if (!left.Variable && !right.Variable && left.Literal != right.Literal) return false;
            if (left.Variable && !right.Variable && !MatchesSegment(left, right.Literal)) return false;
            if (!left.Variable && right.Variable && !MatchesSegment(right, left.Literal)) return false;
            if (left.Variable && right.Variable)
            {
                if (!left.Prefix.StartsWith(right.Prefix, StringComparison.Ordinal) && !right.Prefix.StartsWith(left.Prefix, StringComparison.Ordinal)) return false;
                if (!left.Suffix.EndsWith(right.Suffix, StringComparison.Ordinal) && !right.Suffix.EndsWith(left.Suffix, StringComparison.Ordinal)) return false;
                if (!VariableSegmentsOverlap(left, right)) return false;
            }
        }
        return true;
    }

    private static bool MatchesSegment(RouteSegment template, string literal)
        => template.IsDate ? IsIsoDateSegment(literal)
            : literal.Length > template.Prefix.Length + template.Suffix.Length && literal.StartsWith(template.Prefix, StringComparison.Ordinal)
                && literal.EndsWith(template.Suffix, StringComparison.Ordinal)
                && MatchesIdentifier(Uri.UnescapeDataString(literal[template.Prefix.Length..(literal.Length - template.Suffix.Length)]), template.IdentifierKind);

    private static bool IsIsoDateSegment(string value)
        => value.Length == 10 && value[4] == '-' && value[7] == '-'
            && value[0] is >= '0' and <= '9' && value[1] is >= '0' and <= '9'
            && value[2] is >= '0' and <= '9' && value[3] is >= '0' and <= '9'
            && value[5] is >= '0' and <= '9' && value[6] is >= '0' and <= '9'
            && value[8] is >= '0' and <= '9' && value[9] is >= '0' and <= '9'
            && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool MatchesIdentifier(string value, RouteIdentifierKind kind)
        => value.Length > 0 && (kind == RouteIdentifierKind.PortableSegment || value.Length <= SdkLimits.MaximumIdentifierLength)
            && value.All(character => AllowsIdentifierCharacter(character, kind));

    private static bool AllowsIdentifierCharacter(char value, RouteIdentifierKind kind)
        => kind switch
        {
            RouteIdentifierKind.PortableSegment => true,
            RouteIdentifierKind.AsciiWord => char.IsAsciiLetterOrDigit(value) || value == '_',
            RouteIdentifierKind.Decimal => value is >= '0' and <= '9',
            _ => false
        };

    private static bool VariableSegmentsOverlap(RouteSegment first, RouteSegment second)
    {
        if (first.IsDate || second.IsDate)
            return first.IsDate && second.IsDate || DateSegmentOverlaps(first.IsDate ? second : first);
        if (first.IdentifierKind == RouteIdentifierKind.PortableSegment && second.IdentifierKind == RouteIdentifierKind.PortableSegment) return true;
        string prefix = first.Prefix.Length >= second.Prefix.Length ? first.Prefix : second.Prefix;
        string suffix = first.Suffix.Length >= second.Suffix.Length ? first.Suffix : second.Suffix;
        int minimum = Math.Max(first.Prefix.Length + first.Suffix.Length + 1, second.Prefix.Length + second.Suffix.Length + 1);
        int maximum = Math.Max(minimum, prefix.Length + suffix.Length);
        // Restricted ASCII IDs use one URL character per identity character.
        // Portable IDs can expand when escaped; title aliases are also unbounded.
        if (first.IdentifierKind != RouteIdentifierKind.PortableSegment)
            maximum = Math.Min(maximum, first.Prefix.Length + first.Suffix.Length + SdkLimits.MaximumIdentifierLength);
        if (second.IdentifierKind != RouteIdentifierKind.PortableSegment)
            maximum = Math.Min(maximum, second.Prefix.Length + second.Suffix.Length + SdkLimits.MaximumIdentifierLength);
        if (minimum > maximum) return false;
        HashSet<int> overlaps = LiteralOverlapLengths(prefix, suffix);
        int[] firstPrefix = InvalidCharacterCounts(prefix, first.IdentifierKind);
        int[] firstSuffix = InvalidCharacterCounts(suffix, first.IdentifierKind);
        int[] secondPrefix = InvalidCharacterCounts(prefix, second.IdentifierKind);
        int[] secondSuffix = InvalidCharacterCounts(suffix, second.IdentifierKind);
        // Beyond the fixed prefix/suffix, both alphabets admit '0', so one such
        // length is enough. Shorter words can overlap the fixed affixes (1ab).
        for (int length = minimum; length <= maximum; length++)
        {
            int overlap = prefix.Length + suffix.Length - length;
            if (overlap > 0 && !overlaps.Contains(overlap)) continue;
            if (AllowsFixedCharacters(first, firstPrefix, firstSuffix, length, prefix.Length, suffix.Length)
                && AllowsFixedCharacters(second, secondPrefix, secondSuffix, length, prefix.Length, suffix.Length)) return true;
        }
        return false;
    }

    private static bool DateSegmentOverlaps(RouteSegment other)
    {
        if (other.Prefix.Length + other.Suffix.Length >= 10) return false;
        if (other.IdentifierKind != RouteIdentifierKind.PortableSegment
            && 10 - other.Prefix.Length - other.Suffix.Length > SdkLimits.MaximumIdentifierLength) return false;
        int suffixStart = 10 - other.Suffix.Length;
        for (int index = 0; index < 10; index++)
        {
            bool hyphen = index is 4 or 7;
            if (index < other.Prefix.Length)
            {
                char fixedChar = other.Prefix[index];
                if (hyphen ? fixedChar != '-' : fixedChar is < '0' or > '9') return false;
            }
            else if (index >= suffixStart)
            {
                char fixedChar = other.Suffix[index - suffixStart];
                if (hyphen ? fixedChar != '-' : fixedChar is < '0' or > '9') return false;
            }
            else if (!AllowsIdentifierCharacter(hyphen ? '-' : '1', other.IdentifierKind))
            {
                return false;
            }
        }
        return true;
    }

    private static bool AllowsFixedCharacters(RouteSegment segment, int[] prefixCounts, int[] suffixCounts,
        int length, int prefixLength, int suffixLength)
    {
        int prefixEnd = Math.Min(prefixLength, length - segment.Suffix.Length);
        if (prefixEnd > segment.Prefix.Length && prefixCounts[prefixEnd] != prefixCounts[segment.Prefix.Length]) return false;
        int suffixStart = Math.Max(0, segment.Prefix.Length - (length - suffixLength));
        int suffixEnd = suffixLength - segment.Suffix.Length;
        return suffixEnd <= suffixStart || suffixCounts[suffixEnd] == suffixCounts[suffixStart];
    }

    private static int[] InvalidCharacterCounts(string value, RouteIdentifierKind kind)
    {
        int[] counts = new int[value.Length + 1];
        for (int index = 0; index < value.Length; index++)
            counts[index + 1] = counts[index] + (AllowsIdentifierCharacter(value[index], kind) ? 0 : 1);
        return counts;
    }

    private static HashSet<int> LiteralOverlapLengths(string prefix, string suffix)
    {
        // A prefix-function finds every suffix(prefix) == prefix(suffix) in
        // linear time; route validation must not expand bounded literals into
        // a quadratic set of candidate strings.
        string value = suffix + '\0' + prefix;
        int[] matches = new int[value.Length];
        for (int index = 1; index < value.Length; index++)
        {
            int count = matches[index - 1];
            while (count > 0 && value[index] != value[count]) count = matches[count - 1];
            if (value[index] == value[count]) count++;
            matches[index] = count;
        }
        HashSet<int> overlaps = new HashSet<int>();
        for (int count = matches[^1]; count > 0; count = matches[count - 1]) overlaps.Add(count);
        return overlaps;
    }

    private sealed class RouteShape
    {
        internal IReadOnlyList<RouteSegment[]> Variants { get; }

        internal RouteShape(UrlRoute route)
        {
            bool hasTrailingSlash = route.PathTemplate.EndsWith('/');
            RouteSegment[] segments = route.PathTemplate.TrimEnd('/').Split('/').Select(value => RouteSegment.Parse(value, route)).ToArray();
            List<RouteSegment[]> variants = new List<RouteSegment[]>();
            AddVariants(segments);
            if (route.AllowTitleSegment) AddVariants([.. segments, RouteSegment.Title]);
            Variants = variants;

            void AddVariants(RouteSegment[] path)
            {
                if (route.AllowTrailingSlash || !hasTrailingSlash) variants.Add(path);
                if (route.AllowTrailingSlash || hasTrailingSlash) variants.Add([.. path, RouteSegment.Empty]);
            }
        }
    }

    private sealed record RouteSegment(bool Variable, string Literal, string Prefix, string Suffix,
        RouteIdentifierKind IdentifierKind = RouteIdentifierKind.PortableSegment, bool IsDate = false)
    {
        internal static readonly RouteSegment Empty = new RouteSegment(false, "", "", "");
        internal static readonly RouteSegment Title = new RouteSegment(true, "{title}", "", "");

        internal static RouteSegment Parse(string value, UrlRoute? route = null)
        {
            int start = value.IndexOf('{');
            int end = value.IndexOf('}');
            if (start < 0 || end <= start) return new RouteSegment(false, NormalizeLiteral(value), "", "");
            string token = value[start..(end + 1)];
            if (token == "{date}") return new RouteSegment(true, "{date}", "", "", RouteIdentifierKind.PortableSegment, IsDate: true);
            string prefix = NormalizeLiteral(value[..start]);
            string suffix = NormalizeLiteral(value[(end + 1)..]);
            RouteIdentifierKind kind = token == "{board}"
                ? route?.BoardIdentifierKind ?? RouteIdentifierKind.PortableSegment
                : route?.ThreadIdentifierKind ?? RouteIdentifierKind.PortableSegment;
            return new RouteSegment(true, prefix + token + suffix, prefix, suffix, kind);
        }

        // Sentinels keep a literal dot/space at either edge inside its segment while
        // applying the same escaping and unreserved-character normalization as Uri.
        private static string NormalizeLiteral(string value)
            => new Uri("https://route.invalid/_" + value + "_").AbsolutePath[2..^1];
    }

    private static bool IsDotSegment(string value) => Uri.UnescapeDataString(value) is "." or "..";

    private sealed partial class Checks
    {
        private readonly List<ValidationIssue> _issues = new List<ValidationIssue>();
        // Open field-path scopes of the value being checked. A check inside a scope names only its own leaf;
        // the full path text is built in Add, so a valid field costs no string.
        private (string Name, int Index)[]? _scope;
        private int _depth;
        // The canonical thread route of the source of this one validation call (see SourceUri).
        private SourceDescription? _canonicalSource;
        private UrlRoute? _canonicalRoute;
        private string? _canonicalTemplate;
        private string? _canonicalAuthority;
        internal IReadOnlyList<ValidationIssue> Issues => _issues.AsReadOnly();

        internal void Add(string path, string code, string message)
        {
            if (_issues.Count < 128) _issues.Add(new ValidationIssue(_depth == 0 ? path : ScopedPath(path), code, message));
        }

        private string ScopedPath(string leaf)
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            for (int level = 0; level < _depth; level++)
            {
                (string name, int index) = _scope![level];
                builder.Append(name);
                if (index >= 0) builder.Append('[').Append(index.ToString(CultureInfo.InvariantCulture)).Append(']');
            }
            return builder.Append(leaf).ToString();
        }

        /// <summary>Opens a scope: paths of the checks up to the matching <see cref="Leave"/> continue <paramref name="name"/>.</summary>
        private void Enter(string name)
        {
            _scope ??= new (string, int)[8];
            if (_depth == _scope.Length) Array.Resize(ref _scope, _depth * 2);
            _scope[_depth++] = (name, -1);
        }

        private void Leave() => _depth--;

        /// <summary>
        /// Same collection checks as <see cref="List{T}"/>. True opens a scope for the entries: the caller selects
        /// each entry with <see cref="Item"/> and closes the scope with <see cref="Leave"/>.
        /// </summary>
        private bool EnterList<T>([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] IReadOnlyList<T>? values, string name,
            int maximum = SdkLimits.MaximumCollectionCount)
        {
            if (values is null) { Add(name, "missing", "A collection is required."); return false; }
            if (values.Count > maximum) { Add(name, "too_large", "Collection exceeds its entry limit."); return false; }
            Enter(name);
            return true;
        }

        /// <summary>Selects the entry of the innermost open list scope.</summary>
        private void Item(int index) => _scope![_depth - 1].Index = index;

        private static bool ContainsControl(string value)
        {
            foreach (char character in value) if (char.IsControl(character)) return true;
            return false;
        }

        private static bool ContainsControlOrWhiteSpace(string value)
        {
            foreach (char character in value) if (char.IsControl(character) || char.IsWhiteSpace(character)) return true;
            return false;
        }

        internal void Identity(string? value, string path)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > SdkLimits.MaximumIdentifierLength
                || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || ContainsControl(value))
                Add(path, "invalid_identity", "Identity must be nonempty, bounded and contain no surrounding whitespace or control characters.");
        }

        internal void Text(string? value, string path, int maximum = SdkLimits.MaximumTextLength, bool required = false)
        {
            if (required && string.IsNullOrWhiteSpace(value)) Add(path, "missing", "A nonempty value is required.");
            if (value?.Length > maximum) Add(path, "too_large", "Text exceeds its length limit.");
        }

        internal void EnumValue<T>(T value, string path) where T : struct, Enum
        {
            if (!Enum.IsDefined(value)) Add(path, "unknown_value", "Unknown enum value.");
        }

        internal void List<T>(IReadOnlyList<T>? values, string path, Action<T, string> validate,
            int maximum = SdkLimits.MaximumCollectionCount)
        {
            if (values is null) { Add(path, "missing", "A collection is required."); return; }
            if (values.Count > maximum) { Add(path, "too_large", "Collection exceeds its entry limit."); return; }
            for (int index = 0; index < values.Count; index++) validate(values[index], $"{path}[{index}]");
        }

        internal void WebUri(Uri? uri, string path)
        {
            if (uri is null || !uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https")
                || uri.UserInfo.Length != 0 || string.IsNullOrWhiteSpace(uri.Host))
                Add(path, "invalid_url", "An absolute HTTP(S) URL without credentials is required.");
        }

        private void Host(string? host, string path)
        {
            if (string.IsNullOrWhiteSpace(host) || host.Length > 253 || host != host.Trim()
                || host.Contains('*') || host.Contains(':') || host.Contains('/') || host.Contains('\\')
                || Uri.CheckHostName(host) == UriHostNameType.Unknown)
                Add(path, "invalid_host", "Declare one exact host without scheme, port, wildcard or path.");
        }

        internal void Description(PluginDescription? description, string path)
        {
            if (description is null) { Add(path, "missing", "Plugin description is required."); return; }
            Identity(description.PluginId, path + ".pluginId");
            Text(description.Name, path + ".name", 256, required: true);
            Identity(description.PluginVersion, path + ".pluginVersion");
            if (!SdkContract.IsSupported(description.SdkVersion)) Add(path + ".sdkVersion", "incompatible_sdk", $"This host supports SDK 1.0.0, 1.1.0 and {SdkContract.Version}.");
            Text(description.Description, path + ".description", 16384, required: true);
            Text(description.Author, path + ".author", 256);
            if (description.AuthorUrl is not null) WebUri(description.AuthorUrl, path + ".authorUrl");
            if (description.DocumentationUrl is not null) WebUri(description.DocumentationUrl, path + ".documentationUrl");
            Schema(description.Settings, path + ".settings", SettingScope.Plugin);
            HashSet<string> sourceIds = new HashSet<string>(StringComparer.Ordinal);
            List(description.Sources, path + ".sources", (source, itemPath) =>
            {
                Source(source, itemPath);
                if (source is not null && !sourceIds.Add(source.SourceId)) Add(itemPath + ".sourceId", "duplicate_source", "Source identity is duplicated.");
                if (source?.Account is not null && description.SdkVersion != SdkContract.Version)
                    Add(itemPath + ".account", "incompatible_sdk", "Source accounts require SDK 1.2.0.");
            }, 64);
            HashSet<string> filterKeys = new HashSet<string>(StringComparer.Ordinal);
            List(description.Filters, path + ".filters", (filter, itemPath) =>
            {
                Filter(filter, itemPath);
                if (filter is not null && !filterKeys.Add(filter.Key)) Add(itemPath + ".key", "duplicate_filter", "Filter key is duplicated.");
            }, 128);
            if (description.SdkVersion == "1.0.0"
                && description.Sources?.Any(source => source is not null && source.Capabilities.HasFlag(SourceCapabilities.PostSearch)) == true)
                Add(path + ".sdkVersion", "incompatible_sdk", "Post search requires SDK 1.1.0 or later.");
            Taggers(description, path);
            bool hasCapability = description.Sources?.Count > 0 || description.Filters?.Count > 0 || description.Taggers?.Count > 0;
            if (!hasCapability && description.DeclarationStatus != PluginDeclarationStatus.Blocked)
                Add(path, "missing_capability", "A plugin must declare a source, filter or tagger capability unless it is explicitly blocked.");
            if (description.DeclarationStatus == PluginDeclarationStatus.Blocked && hasCapability)
                Add(path + ".declarationStatus", "blocked_capability", "A blocked plugin declaration must not expose executable source, filter or tagger capabilities.");
            HashSet<string> informationKeys = new HashSet<string>(StringComparer.Ordinal);
            List(description.Information, path + ".information", (entry, itemPath) =>
            {
                if (entry is null) { Add(itemPath, "missing", "Information entry is required."); return; }
                Identity(entry.Key, itemPath + ".key");
                if (!informationKeys.Add(entry.Key)) Add(itemPath + ".key", "duplicate_key", "Information key is duplicated.");
                Text(entry.Label, itemPath + ".label", 256, required: true);
                EnumValue(entry.Kind, itemPath + ".kind");
                Text(entry.Value, itemPath + ".value", 16384);
                if (entry.Kind == InformationKind.List)
                {
                    if (entry.Value is not null) Add(itemPath + ".value", "wrong_payload", "List information uses Items only.");
                    List(entry.Items, itemPath + ".items", (value, valuePath) => Text(value, valuePath, 4096, required: true), 256);
                }
                else if (entry.Items is not null) Add(itemPath + ".items", "wrong_payload", "Text/value information does not contain Items.");
                if (entry.SourceId is not null && !sourceIds.Contains(entry.SourceId)) Add(itemPath + ".sourceId", "unknown_source", "Information references an undeclared source.");
            }, 256);
        }

        private void Source(SourceDescription? source, string path)
        {
            if (source is null) { Add(path, "missing", "Source description is required."); return; }
            Identity(source.SourceId, path + ".sourceId");
            Text(source.Name, path + ".name", 256, required: true);
            WebUri(source.BaseUri, path + ".baseUri");
            const SourceCapabilities known = SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog
                | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews
                | SourceCapabilities.PostSearch;
            if (source.Capabilities == SourceCapabilities.None || (source.Capabilities & ~known) != 0)
                Add(path + ".capabilities", "unknown_capability", "Declare supported source capabilities.");
            bool postSearch = source.Capabilities.HasFlag(SourceCapabilities.PostSearch);
            if (postSearch)
            {
                const SourceCapabilities boardWorld = SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture;
                if ((source.Capabilities & boardWorld) != 0)
                    Add(path + ".capabilities", "mixed_capability", "Post search is never combined with thread, catalog or capture capabilities in one source.");
                if (source.Routes?.Count > 0)
                    Add(path + ".routes", "unexpected_route", "A post-search source has no board or thread routes.");
                if (!(source.HttpHosts?.Any(host => host is not null && host.Purpose.HasFlag(HttpHostPurpose.Metadata)) ?? false))
                    Add(path + ".httpHosts", "missing_metadata_host", "Post search requires at least one metadata host.");
            }
            if (source.BooruProfile is not null)
            {
                if (!postSearch) Add(path + ".booruProfile", "unexpected_profile", "Only a post-search source declares a booru profile.");
                else BooruProfileOf(source.BooruProfile, source.PostOrder, path + ".booruProfile");
            }
            if (source.Account is { } account) CheckAccount(source, account, postSearch, path + ".account");
            EnumValue(source.PostOrder, path + ".postOrder");
            EnumValue(source.Maturity, path + ".maturity");
            Schema(source.Settings, path + ".settings", SettingScope.Source);
            if (source.Routes?.Count > 64)
            { Add(path + ".routes", "too_large", "Collection exceeds its entry limit."); return; }
            HashSet<string> routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List(source.Routes, path + ".routes", (route, itemPath) =>
            {
                Route(route, itemPath);
                if (route is not null && !routes.Add(route.Host + "\n" + route.PathTemplate)) Add(itemPath, "duplicate_route", "Route is duplicated.");
            }, 64);
            foreach (SourceResourceKind kind in Enum.GetValues<SourceResourceKind>())
            {
                bool supported = kind switch
                {
                    SourceResourceKind.Thread => source.Capabilities.HasFlag(SourceCapabilities.ThreadRead),
                    SourceResourceKind.Board => source.Capabilities.HasFlag(SourceCapabilities.BoardCatalog),
                    _ => source.Routes?.Any(route => route?.Kind == kind) == true
                };
                int canonical = source.Routes?.Count(route => route is not null && route.Kind == kind && route.IsCanonical) ?? 0;
                if (supported && canonical != 1) Add(path + ".routes", "canonical_route", "Every supported resource kind requires exactly one canonical route.");
                if (kind == SourceResourceKind.BoardArchive && supported
                    && !source.Capabilities.HasFlag(SourceCapabilities.BoardCatalog | SourceCapabilities.ThreadRead))
                    Add(path + ".routes", "archive_requires_catalog", "A board archive requires catalog and thread reads.");
            }
            HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List(source.HttpHosts, path + ".httpHosts", (host, itemPath) =>
            {
                if (host is null) { Add(itemPath, "missing", "HTTP host declaration is required."); return; }
                Host(host.Host, itemPath + ".host");
                if (!hosts.Add(host.Host)) Add(itemPath + ".host", "duplicate_host", "Merge purposes for the same host.");
                const HttpHostPurpose all = HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia;
                if (host.Purpose == HttpHostPurpose.None || (host.Purpose & ~all) != 0) Add(itemPath + ".purpose", "unknown_purpose", "Declare a known host purpose.");
            }, 64);
        }

        // Declarative booru endpoint profile: small, exact and checkable by the host before any request.
        internal void BooruProfileOf(BooruSourceProfile profile, PostOrderKind order, string path)
        {
            EnumValue(profile.Authentication, path + ".authentication");
            if (profile.MaximumPage is < 1 or > 1000) Add(path + ".maximumPage", "invalid_page", "The maximum page is between 1 and 1000.");
            if (profile.MaximumLimit is < 1 or > 100) Add(path + ".maximumLimit", "invalid_limit", "The maximum limit is between 1 and 100.");
            if (profile.MinimumRequestSpacingMilliseconds is < 0 or > 60000)
                Add(path + ".minimumRequestSpacingMilliseconds", "invalid_spacing", "The request spacing is between 0 and 60000 milliseconds.");
            HashSet<BooruTagCategory> categories = new();
            List(profile.TagCategories, path + ".tagCategories", (category, itemPath) =>
            {
                EnumValue(category, itemPath);
                if (!categories.Add(category)) Add(itemPath, "duplicate_value", "A tag category is declared once.");
            }, 16);
            HashSet<BooruRating> ratings = new();
            List(profile.Ratings, path + ".ratings", (rating, itemPath) =>
            {
                EnumValue(rating, itemPath);
                if (!ratings.Add(rating)) Add(itemPath, "duplicate_value", "A rating is declared once.");
            }, 16);

            bool cursorTerm = false;
            if (profile.Query is null) Add(path + ".query", "missing", "Query rules are required.");
            else
            {
                if (profile.Query.MaximumTagTerms is < 1 or > 8) Add(path + ".query.maximumTagTerms", "invalid_limit", "Between 1 and 8 tag terms.");
                HashSet<string> values = new(StringComparer.Ordinal);
                List(profile.Query.RatingValues, path + ".query.ratingValues", (value, itemPath) =>
                {
                    if (!ProfileToken(value, 32, allowDigitsFirst: true)) Add(itemPath, "invalid_value", "A rating value is lower-case ASCII letters, digits or '_'.");
                    else if (!values.Add(value)) Add(itemPath, "duplicate_value", "A rating value is declared once.");
                }, 16);
                if (profile.Query.BeforeCursorPrefix is string prefix)
                {
                    cursorTerm = true;
                    string name = prefix.EndsWith(":<", StringComparison.Ordinal) ? prefix[..^2] : prefix.EndsWith(':') ? prefix[..^1] : string.Empty;
                    if (!ProfileToken(name, 16, allowDigitsFirst: false) || name.Contains("rating", StringComparison.Ordinal))
                        Add(path + ".query.beforeCursorPrefix", "invalid_value", "A cursor prefix is a lower-case name followed by ':' or ':<'.");
                }
            }

            int search = 0, post = 0;
            bool cursorParameter = false;
            List(profile.Endpoints, path + ".endpoints", (endpoint, itemPath) =>
            {
                if (endpoint is null) { Add(itemPath, "missing", "Endpoint is required."); return; }
                EnumValue(endpoint.Kind, itemPath + ".kind");
                if (endpoint.Kind == BooruEndpointKind.Search) search++;
                else if (endpoint.Kind == BooruEndpointKind.Post) post++;
                string? template = endpoint.PathTemplate;
                int placeholders = template is null ? 0 : Count(template, "{post}");
                string literal = template?.Replace("{post}", "", StringComparison.Ordinal) ?? string.Empty;
                if (template is null || !template.StartsWith('/') || template.Length > 256 || template.Contains("//", StringComparison.Ordinal)
                    || literal.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '/' or '.' or '_' or '-'))
                    || template.Split('/').Any(segment => segment is "." or "..")
                    || placeholders > (endpoint.Kind == BooruEndpointKind.Post ? 1 : 0))
                    Add(itemPath + ".pathTemplate", "invalid_template", "Use an exact absolute path of letters, digits, '/', '.', '_' or '-'; only a post endpoint names {post} once.");
                HashSet<string> names = new(StringComparer.Ordinal);
                int tags = 0, pages = 0, limits = 0, ids = 0;
                List(endpoint.Parameters, itemPath + ".parameters", (parameter, parameterPath) =>
                {
                    if (parameter is null) { Add(parameterPath, "missing", "Parameter is required."); return; }
                    EnumValue(parameter.Kind, parameterPath + ".kind");
                    if (!ProfileToken(parameter.Name, 32, allowDigitsFirst: false)) Add(parameterPath + ".name", "invalid_name", "A parameter name is lower-case ASCII letters, digits or '_'.");
                    else if (!names.Add(parameter.Name)) Add(parameterPath + ".name", "duplicate_name", "A parameter is declared once.");
                    if (parameter.Kind == BooruParameterKind.Fixed)
                    {
                        if (parameter.FixedValue is null || parameter.FixedValue.Length is < 1 or > 64
                            || parameter.FixedValue.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-')))
                            Add(parameterPath + ".fixedValue", "invalid_value", "A fixed value is 1 to 64 ASCII letters, digits, '_', '.' or '-'.");
                    }
                    else if (parameter.FixedValue is not null) Add(parameterPath + ".fixedValue", "unexpected_value", "Only a fixed parameter has a value.");
                    switch (parameter.Kind)
                    {
                        case BooruParameterKind.TagQuery: tags++; break;
                        case BooruParameterKind.PageNumber or BooruParameterKind.PageIndex or BooruParameterKind.RecordOffset: pages++; break;
                        case BooruParameterKind.PageOrBeforeCursor: pages++; cursorParameter = true; break;
                        case BooruParameterKind.Limit: limits++; break;
                        case BooruParameterKind.PostId: ids++; break;
                        case BooruParameterKind.PostIdTag:
                            ids++;
                            if (parameter.Name != "tags")
                                Add(parameterPath + ".name", "invalid_name", "An exact post-id tag uses the tags parameter.");
                            break;
                    }
                }, 16);
                if (endpoint.Kind == BooruEndpointKind.Search && (tags != 1 || pages > 1 || limits != 1 || ids != 0))
                    Add(itemPath + ".parameters", "invalid_endpoint", "A search endpoint requires a tag query and a limit, with at most one page parameter and no post id.");
                if (endpoint.Kind == BooruEndpointKind.Post && (tags != 0 || pages != 0 || limits != 0 || ids + placeholders != 1))
                    Add(itemPath + ".parameters", "invalid_endpoint", "A post endpoint names its post id exactly once and has no query, page or limit parameter.");
            }, 8);
            if (search != 1 || post != 1) Add(path + ".endpoints", "invalid_endpoint", "Declare exactly one search and one post endpoint.");
            if (cursorTerm && cursorParameter) Add(path + ".query.beforeCursorPrefix", "ambiguous_cursor", "Declare the cursor either as a query term or as a page parameter.");
            if (order == PostOrderKind.DecimalPostId && !cursorTerm && !cursorParameter)
                Add(path, "cursor_unsupported", "A source with decimal post order declares how a before-id cursor is sent.");
        }

        private static bool ProfileToken(string? value, int maximum, bool allowDigitsFirst)
            => !string.IsNullOrEmpty(value) && value.Length <= maximum
                && (allowDigitsFirst || char.IsAsciiLetterLower(value[0]))
                && value.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '_');

        private void Route(UrlRoute? route, string path)
        {
            if (route is null) { Add(path, "missing", "Route is required."); return; }
            EnumValue(route.Kind, path + ".kind");
            EnumValue(route.BoardIdentifierKind, path + ".boardIdentifierKind");
            EnumValue(route.ThreadIdentifierKind, path + ".threadIdentifierKind");
            if (route.NormalizeDecimalThreadId && (!route.IsCanonical || route.Kind != SourceResourceKind.Thread
                || route.ThreadIdentifierKind != RouteIdentifierKind.Decimal))
                Add(path + ".normalizeDecimalThreadId", "invalid_template", "Only canonical decimal thread routes may normalize thread IDs.");
            Host(route.Host, path + ".host");
            string? template = route.PathTemplate;
            if (string.IsNullOrWhiteSpace(template) || !template.StartsWith('/') || template.Length > 2048
                || template.IndexOfAny(['?', '#', '\\', '*']) >= 0)
            { Add(path + ".pathTemplate", "invalid_template", "Use a bounded absolute path template without query, fragment, wildcard or backslash."); return; }
            int boardCount = Count(template, "{board}");
            int threadCount = Count(template, "{thread}");
            int dateCount = Count(template, "{date}");
            string remainder = template.Replace("{board}", "", StringComparison.Ordinal)
                .Replace("{thread}", "", StringComparison.Ordinal)
                .Replace("{date}", "", StringComparison.Ordinal);
            if (boardCount != 1 || threadCount != (route.Kind == SourceResourceKind.Thread ? 1 : 0)
                || dateCount > (route.Kind == SourceResourceKind.Thread && !route.IsCanonical ? 1 : 0)
                || remainder.Contains('{') || remainder.Contains('}') || template.Contains("//", StringComparison.Ordinal))
                Add(path + ".pathTemplate", "invalid_template", "Use exactly one board placeholder, for threads exactly one thread placeholder, and at most one {date} placeholder on a non-canonical thread route.");
            foreach (string segment in template.Split('/'))
            {
                if (Count(segment, "{") > 1 || IsDotSegment(segment))
                    Add(path + ".pathTemplate", "invalid_template", "One placeholder per segment; dot segments are forbidden.");
                else if (segment.Contains("{date}", StringComparison.Ordinal) && segment != "{date}")
                    Add(path + ".pathTemplate", "invalid_template", "A {date} placeholder must occupy an entire path segment.");
            }
            if (route.AllowTitleSegment && route.Kind != SourceResourceKind.Thread) Add(path + ".allowTitleSegment", "invalid_template", "Only thread aliases may have an inert title segment.");
        }

        private static int Count(string value, string token) => (value.Length - value.Replace(token, "", StringComparison.Ordinal).Length) / token.Length;

        private void Filter(FilterDescription? filter, string path)
        {
            if (filter is null) { Add(path, "missing", "Filter description is required."); return; }
            Identity(filter.Key, path + ".key");
            Text(filter.Name, path + ".name", 256, required: true);
            Text(filter.Description, path + ".description", 16384, required: true);
            const FilterDataAccess all = FilterDataAccess.CandidateMetadata | FilterDataAccess.OriginalImage;
            if ((filter.RequiredAccess & ~all) != 0) Add(path + ".requiredAccess", "unknown_access", "Unknown filter data access.");
            Schema(filter.Settings, path + ".settings", SettingScope.FilterRule);
            List(filter.SupportedMimeTypes, path + ".supportedMimeTypes", (mime, itemPath) => Text(mime, itemPath, 256, required: true), 64);
        }

        internal void Schema(SettingsSchema? schema, string path, SettingScope scope)
        {
            EnumValue(scope, path + ".scope");
            if (schema is null) { Add(path, "missing", "Settings schema is required, including an empty schema."); return; }
            Identity(schema.Version, path + ".version");
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            List(schema.Fields, path + ".fields", (field, itemPath) =>
            {
                if (field is null) { Add(itemPath, "missing", "Setting definition is required."); return; }
                Identity(field.Key, itemPath + ".key");
                if (!keys.Add(field.Key)) Add(itemPath + ".key", "duplicate_key", "Setting key is duplicated.");
                EnumValue(field.Kind, itemPath + ".kind");
                if (field.Scope != scope) Add(itemPath + ".scope", "wrong_scope", "Setting belongs to another scope.");
                Text(field.Label, itemPath + ".label", 256, required: true);
                Text(field.Help, itemPath + ".help", 4096);
                if (field.Minimum > field.Maximum) Add(itemPath, "invalid_bounds", "Minimum exceeds maximum.");
                if (field.MaximumLength is < 1 or > SdkLimits.MaximumTextLength) Add(itemPath + ".maximumLength", "invalid_bounds", "Invalid text length bound.");
                if (field.Kind != SettingKind.Integer && (field.Minimum is not null || field.Maximum is not null)) Add(itemPath, "wrong_bounds", "Only Integer settings have numeric bounds.");
                if (field.Kind is SettingKind.Integer or SettingKind.Boolean && field.MaximumLength is not null) Add(itemPath, "wrong_bounds", "Integer/Boolean settings do not have text bounds.");
                if (field.Kind == SettingKind.Enum)
                {
                    HashSet<string> options = new HashSet<string>(StringComparer.Ordinal);
                    List(field.Options, itemPath + ".options", (option, optionPath) =>
                    {
                        if (option is null) { Add(optionPath, "missing", "Enum option is required."); return; }
                        Identity(option.Value, optionPath + ".value");
                        Text(option.Label, optionPath + ".label", 256, required: true);
                        if (!options.Add(option.Value)) Add(optionPath + ".value", "duplicate_option", "Enum option is duplicated.");
                    }, 256);
                    if (field.Options?.Count == 0) Add(itemPath + ".options", "missing_options", "Enum settings require options.");
                }
                else if (field.Options is not null) Add(itemPath + ".options", "wrong_payload", "Only Enum settings have options.");
                if (field.Default is not null) Setting(field, field.Default, itemPath + ".default");
            }, 256);
        }

        internal void Settings(SettingsSchema? schema, SettingsSnapshot? settings, string path)
        {
            if (schema is null || settings is null) { Add(path, "missing", "Schema and settings snapshot are required."); return; }
            if (schema.Fields?.Count > 256) { Add(path, "too_large", "Settings schema exceeds its field limit."); return; }
            if (settings.SchemaVersion != schema.Version) Add(path + ".schemaVersion", "schema_mismatch", "Settings require explicit migration to this schema version.");
            Dictionary<string, SettingDefinition> fields = new Dictionary<string, SettingDefinition>(StringComparer.Ordinal);
            List(schema.Fields, path + ".schema.fields", (field, _) =>
            {
                if (field is not null && field.Key is not null) fields.TryAdd(field.Key, field);
            }, 256);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List(settings.Values, path + ".values", (value, itemPath) =>
            {
                if (value is null) { Add(itemPath, "missing", "Setting value is required."); return; }
                Identity(value.Key, itemPath + ".key");
                if (value.Key is null) return;
                if (!seen.Add(value.Key)) Add(itemPath + ".key", "duplicate_key", "Setting key is duplicated.");
                if (!fields.TryGetValue(value.Key, out SettingDefinition? field)) Add(itemPath + ".key", "unknown_setting", "Setting is not defined in this schema; preserve it separately for migration.");
                else Setting(field, value, itemPath);
            }, 256);
            foreach (SettingDefinition field in fields.Values)
                if (field.IsRequired && field.Default is null && !seen.Contains(field.Key)) Add(path + "." + field.Key, "required_setting", "Required setting is unset.");
        }

        private void Setting(SettingDefinition field, SettingValue value, string path)
        {
            if (value.Key != field.Key || value.Kind != field.Kind) Add(path, "setting_type", "Setting key and type must match its schema.");
            bool text = value.Kind is SettingKind.Text or SettingKind.Enum or SettingKind.Uri;
            if ((text ? value.Text is null : value.Text is not null)
                || (value.Kind == SettingKind.Integer ? value.Integer is null : value.Integer is not null)
                || (value.Kind == SettingKind.Boolean ? value.Boolean is null : value.Boolean is not null))
                Add(path, "wrong_payload", "Set exactly the payload matching the setting kind.");
            Text(value.Text, path + ".text", field.MaximumLength ?? SdkLimits.MaximumTextLength, required: field.IsRequired && text);
            if (value.Integer < field.Minimum || value.Integer > field.Maximum) Add(path + ".integer", "out_of_range", "Integer is outside its allowed range.");
            if (value.Kind == SettingKind.Enum)
            {
                if (field.Options?.Count > 256) Add(path, "too_large", "Enum setting exceeds its option limit.");
                else if (!(field.Options?.Any(option => option is not null && option.Value == value.Text) ?? false)) Add(path + ".text", "unknown_option", "Enum value is not an allowed option.");
            }
            if (value.Kind == SettingKind.Uri && !Uri.TryCreate(value.Text, UriKind.Absolute, out _)) Add(path + ".text", "invalid_uri", "Setting requires an absolute URI.");
        }

        internal void BoardId(SourceBoardId? id, string path)
        {
            if (id is null) { Add(path, "missing", "Board identity is required."); return; }
            Enter(path);
            Identity(id.SourceId, ".sourceId"); Identity(id.BoardId, ".boardId");
            Leave();
        }

        internal void ThreadId(SourceThreadId? id, string path)
        {
            if (id is null) { Add(path, "missing", "Thread identity is required."); return; }
            Enter(path);
            Identity(id.SourceId, ".sourceId"); Identity(id.BoardId, ".boardId"); Identity(id.ThreadId, ".threadId");
            Leave();
        }

        internal void MediaId(SourceMediaId? id, string path)
        {
            if (id is null) { Add(path, "missing", "Media identity is required."); return; }
            Enter(path);
            ThreadId(id.Thread, ".thread"); Identity(id.MediaId, ".mediaId"); Identity(id.Variant, ".variant");
            Leave();
        }

        internal void SameSource(string? actual, string expected, string path)
        {
            if (actual != expected) Add(path, "wrong_source", "Resource identifies another source.");
        }

        internal void RouteIdentity(SourceDescription source, SourceResourceKind kind, string? board, string? thread, string path)
        {
            UrlRoute? route = source.Routes?.FirstOrDefault(value => value is not null && value.Kind == kind && value.IsCanonical);
            if (route is null) return;
            if (board is not null && !MatchesIdentifier(board, route.BoardIdentifierKind))
                Add(path + ".boardId", "invalid_route_identity", "Board identity does not match the canonical route's declared alphabet.");
            if (kind == SourceResourceKind.Thread && thread is not null && !MatchesIdentifier(thread, route.ThreadIdentifierKind))
                Add(path + ".threadId", "invalid_route_identity", "Thread identity does not match the canonical route's declared alphabet.");
        }

        internal void ExpectedThread(SourceThreadId? actual, SourceThreadId? expected, string path)
        {
            ThreadId(actual, path);
            if (actual != expected) Add(path, "wrong_resource", "Result identifies another thread.");
        }

        internal void ExpectedBoard(SourceBoardId? actual, SourceBoardId? expected, string path)
        {
            BoardId(actual, path);
            if (actual != expected) Add(path, "wrong_resource", "Result identifies another board.");
        }

        internal void ThreadSnapshot(SourceThreadSnapshot? snapshot, SourceDescription source, string path)
        {
            if (snapshot is null) { Add(path, "missing", "Thread snapshot is required."); return; }
            Enter(path);
            ThreadId(snapshot.Thread, ".thread");
            SameSource(snapshot.Thread?.SourceId, source.SourceId, ".thread.sourceId");
            SourceUri(snapshot.Url, source, snapshot.Thread, ".url");
            Text(snapshot.Title, ".title", 16384);
            EnumValue(snapshot.SourceState, ".sourceState");
            Validators(snapshot.Validators, ".validators");
            IReadOnlyList<SourcePost>? posts = snapshot.Posts;
            if (EnterList(posts, ".posts"))
            {
                HashSet<string> ids = new HashSet<string>(posts.Count, StringComparer.Ordinal);
                for (int index = 0; index < posts.Count; index++)
                {
                    Item(index);
                    Post(posts[index], source, ids);
                }
                Leave();
            }
            Leave();
        }

        // One entry of the open posts scope.
        private void Post(SourcePost? post, SourceDescription source, HashSet<string> ids)
        {
            if (post is null) { Add("", "missing", "Post is required."); return; }
            Identity(post.PostId, ".postId");
            if (!ids.Add(post.PostId)) Add(".postId", "duplicate_post", "Post identity is duplicated.");
            if (post.Ordinal < 0) Add(".ordinal", "invalid_order", "Post order must be nonnegative.");
            if (source.PostOrder == PostOrderKind.DecimalPostId && (string.IsNullOrEmpty(post.PostId) || post.PostId.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0))
                Add(".postId", "invalid_order", "This source declares decimal post ordering.");
            SourceFieldPresence fields = post.Fields;
            if ((fields & ~SourceFieldPresence.All) != 0) Add(".fields", "unknown_presence", "Unknown field-presence flag.");
            EnumValue(post.TextFormat, ".textFormat");
            Text(post.Subject, ".subject", 16384);
            Text(post.Author, ".author", 4096);
            Text(post.Text, ".text");
            if (((fields & SourceFieldPresence.PostedAt) == 0 && post.PostedAt is not null)
                || ((fields & SourceFieldPresence.Subject) == 0 && post.Subject is not null)
                || ((fields & SourceFieldPresence.Author) == 0 && post.Author is not null)
                || ((fields & SourceFieldPresence.Text) == 0 && post.Text is not null)
                || ((fields & SourceFieldPresence.IsDeleted) == 0 && post.IsDeleted)
                || ((fields & SourceFieldPresence.Attachments) == 0 && post.Attachments is not null))
                Add(".fields", "presence_mismatch", "A supplied value requires its presence flag.");
            if ((fields & SourceFieldPresence.Attachments) == 0) return;
            IReadOnlyList<SourceAttachment>? attachments = post.Attachments;
            if (!EnterList(attachments, ".attachments", 1024)) return;
            // A single attachment cannot repeat a position.
            HashSet<int>? positions = attachments.Count > 1 ? new HashSet<int>() : null;
            for (int index = 0; index < attachments.Count; index++)
            {
                Item(index);
                SourceAttachment? attachment = attachments[index];
                Attachment(attachment, source);
                if (attachment is not null && positions?.Add(attachment.Position) == false)
                    Add(".position", "duplicate_position", "Attachment position is duplicated within the post.");
            }
            Leave();
        }

        // One entry of the open attachments scope.
        private void Attachment(SourceAttachment? attachment, SourceDescription source)
        {
            if (attachment is null) { Add("", "missing", "Attachment is required."); return; }
            if (attachment.Position < 0) Add(".position", "invalid_position", "Attachment position must be nonnegative.");
            if (attachment.MediaId is null)
            {
                if (!attachment.IsDeleted) Add(".mediaId", "missing_media", "Only a deletion marker may omit the media identity.");
            }
            else Identity(attachment.MediaId, ".mediaId");
            Identity(attachment.Variant, ".variant");
            if (attachment.Url is not null)
            {
                WebUri(attachment.Url, ".url");
                if (attachment.Url.IsAbsoluteUri && !DeclaresHost(source, attachment.Url, HttpHostPurpose.OriginalMedia))
                    Add(".url", "host_not_allowed", "Attachment URL must use a declared original-media host.");
            }
            else if (!attachment.IsDeleted) Add(".url", "missing_url", "A live attachment requires its original URL.");
            if (attachment.ThumbnailUrl is not null)
            {
                WebUri(attachment.ThumbnailUrl, ".thumbnailUrl");
                if (attachment.ThumbnailUrl.IsAbsoluteUri
                    && !DeclaresHost(source, attachment.ThumbnailUrl, HttpHostPurpose.PreviewMedia)
                    && !DeclaresHost(source, attachment.ThumbnailUrl, HttpHostPurpose.OriginalMedia))
                    Add(".thumbnailUrl", "host_not_allowed", "Attachment thumbnail URL must use a declared media host.");
            }
            Text(attachment.OriginalFileName, ".originalFileName", 4096);
            Text(attachment.MimeType, ".mimeType", 256);
            if (attachment.ExpectedSize < 0) Add(".expectedSize", "invalid_size", "Expected size must be nonnegative.");
            if (attachment.Width is <= 0) Add(".width", "invalid_dimension", "Width must be positive when supplied.");
            if (attachment.Height is <= 0) Add(".height", "invalid_dimension", "Height must be positive when supplied.");
            Extension(attachment.Extension, ".extension");
            Md5(attachment.ExpectedMd5, ".expectedMd5");
            Sha256(attachment.ExpectedSha256, ".expectedSha256");
            if (attachment.ExpectedSha1 is not null)
            {
                Span<byte> bytes = stackalloc byte[20];
                if (!Convert.TryFromBase64String(attachment.ExpectedSha1, bytes, out int written) || written != 20)
                    Add(".expectedSha1", "invalid_hash", "SHA-1 must be base64 of 20 bytes.");
            }
            if (attachment.ProviderSizeHint is SourceSizeHint hint)
            {
                if (hint.RawValue is not { Length: > 0 and <= 64 }
                    || !decimal.TryParse(hint.RawValue, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out decimal raw) || raw < 0)
                    Add(".providerSizeHint.rawValue", "invalid_size_hint", "Size hint must be bounded nonnegative invariant numeric text.");
                if (hint.UnitLabel is not { Length: > 0 and <= 32 })
                    Add(".providerSizeHint.unitLabel", "invalid_size_hint", "Size hint unit label must contain 1–32 characters.");
                EnumValue(hint.Precision, ".providerSizeHint.precision");
            }
        }

        private void Extension(string? extension, string path)
        {
            if (extension is null) return;
            if (extension.Length is < 2 or > 33 || extension[0] != '.' || !AsciiLettersOrDigits(extension.AsSpan(1)))
                Add(path, "invalid_extension", "Extension is one dot followed by 1–32 ASCII letters/digits, never a path.");
        }

        private static bool AsciiHexDigits(string value)
        {
            foreach (char character in value) if (!char.IsAsciiHexDigit(character)) return false;
            return true;
        }

        private static bool AsciiLettersOrDigits(ReadOnlySpan<char> value)
        {
            foreach (char character in value) if (!char.IsAsciiLetterOrDigit(character)) return false;
            return true;
        }

        private void Md5(string? value, string path)
        {
            if (value is null) return;
            Span<byte> bytes = stackalloc byte[16];
            if (!Convert.TryFromBase64String(value, bytes, out int written) || written != 16)
                Add(path, "invalid_hash", "MD5 must be base64 of 16 bytes.");
        }

        internal void BooruSearchRequest(BooruSearchRequest? request, SourceDescription? source)
        {
            if (request is null || source is null) { Add("request", "missing", "Request and source description are required."); return; }
            Identity(request.SourceId, "request.sourceId");
            SameSource(request.SourceId, source.SourceId, "request.sourceId");
            RequirePostSearch(source, "request.sourceId");
            if (request.Query is null) Add("request.query", "missing", "A query is required, including an empty query.");
            else if (System.Text.Encoding.UTF8.GetByteCount(request.Query) > 1024 || request.Query.Any(char.IsControl))
                Add("request.query", "invalid_query", "Query must be at most 1024 UTF-8 bytes and contain no control characters.");
            if (request.Page is < 1 or > 1000) Add("request.page", "invalid_page", "Page must be between 1 and 1000.");
            if (request.Limit is < 1 or > 100) Add("request.limit", "invalid_limit", "Limit must be between 1 and 100.");
            if (request.BeforePostId is not null)
            {
                if (source.PostOrder != PostOrderKind.DecimalPostId)
                    Add("request.beforePostId", "cursor_unsupported", "Only a source with decimal post order accepts a search cursor.");
                BooruCursor(request.BeforePostId, "request.beforePostId");
                if (request.Page != 1) Add("request.page", "ambiguous_page", "A cursor request uses page 1; the cursor alone selects the position.");
            }
        }

        // A cursor is a post id the host received from the same source; it is never echoed in an issue.
        private void BooruCursor(string cursor, string path)
        {
            if (!CanonicalDecimal(cursor))
                Add(path, "invalid_cursor", "A cursor is a positive decimal post id without leading zeros.");
        }

        // Positive decimal without leading zeros; such ids compare by length, then ordinally.
        private static bool CanonicalDecimal([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value)
            => value is { Length: > 0 and <= SdkLimits.MaximumBooruPostIdDigits } && value[0] is >= '1' and <= '9' && value.All(char.IsAsciiDigit);

        private static int CompareDecimal(string left, string right)
            => left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right);

        private void DecimalBooruPostId(BooruPostId? id, SourceDescription source, string path)
        {
            if (source.PostOrder == PostOrderKind.DecimalPostId && id?.PostId is not null && !CanonicalDecimal(id.PostId))
                Add(path + ".postId", "invalid_order", "This source declares decimal post ids: a positive decimal without leading zeros.");
        }

        internal void BooruPostRequest(BooruPostRequest? request, SourceDescription? source)
        {
            if (request is null || source is null) { Add("request", "missing", "Request and source description are required."); return; }
            BooruPostIdentity(request.Post, "request.post");
            SameSource(request.Post?.SourceId, source.SourceId, "request.post.sourceId");
            RequirePostSearch(source, "request.post.sourceId");
            DecimalBooruPostId(request.Post, source, "request.post");
        }

        private void RequirePostSearch(SourceDescription source, string path)
        {
            if (!source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
                Add(path, "missing_capability", "The source does not declare post search.");
        }

        internal void BooruPostIdentity(BooruPostId? id, string path)
        {
            if (id is null) { Add(path, "missing", "Post identity is required."); return; }
            Enter(path);
            Identity(id.SourceId, ".sourceId");
            if (string.IsNullOrEmpty(id.PostId) || id.PostId.Length > SdkLimits.MaximumIdentifierLength
                || ContainsControlOrWhiteSpace(id.PostId))
                Add(".postId", "invalid_identity", "Post identity must be nonempty, bounded and contain no whitespace or control characters.");
            Leave();
        }

        internal void ExpectedBooruPost(BooruPostId? actual, BooruPostId? expected, string path)
        {
            BooruPostIdentity(actual, path);
            if (actual != expected) Add(path, "wrong_resource", "Result identifies another post.");
        }

        internal void BooruSearchPage(BooruSearchPage? page, BooruSearchRequest request, SourceDescription source, string path)
        {
            if (page is null) { Add(path, "missing", "Search page is required."); return; }
            Enter(path);
            if (page.SourceId != request.SourceId) Add(".sourceId", "wrong_resource", "Page identifies another source.");
            if (page.Query != request.Query) Add(".query", "wrong_resource", "Page does not echo the requested query.");
            if (page.Page != request.Page) Add(".page", "wrong_resource", "Page does not echo the requested page number.");
            bool decimalOrder = source.PostOrder == PostOrderKind.DecimalPostId;
            bool cursorRequest = request.BeforePostId is not null && CanonicalDecimal(request.BeforePostId);
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            string? previous = null;
            IReadOnlyList<BooruPost>? posts = page.Posts;
            if (EnterList(posts, ".posts", Math.Clamp(request.Limit, 0, 100)))
            {
                for (int index = 0; index < posts.Count; index++)
                {
                    Item(index);
                    BooruPost? post = posts[index];
                    BooruPost(post, source, "");
                    if (post?.Id is null) continue;
                    SameSource(post.Id.SourceId, request.SourceId, ".id.sourceId");
                    if (post.Id.PostId is not null && !ids.Add(post.Id.PostId)) Add(".id.postId", "duplicate_post", "Post identity is duplicated within the page.");
                    if (!decimalOrder || !CanonicalDecimal(post.Id.PostId)) continue;
                    if (previous is not null && CompareDecimal(post.Id.PostId, previous) >= 0)
                        Add(".id.postId", "invalid_order", "A decimal-ordered source lists strictly descending post ids.");
                    if (cursorRequest && CompareDecimal(post.Id.PostId, request.BeforePostId!) >= 0)
                        Add(".id.postId", "cursor_not_advanced", "A cursor page lists only posts below the cursor.");
                    previous = post.Id.PostId;
                }
                Leave();
            }

            string? lowest = page.Posts is { Count: > 0 } listed ? listed[^1]?.Id?.PostId : null;
            if (page.NextBeforePostId is not null)
            {
                if (!decimalOrder)
                    Add(".nextBeforePostId", "cursor_unsupported", "Only a source with decimal post order offers a search cursor.");
                BooruCursor(page.NextBeforePostId, ".nextBeforePostId");
                if (page.IsEnd)
                    Add(".nextBeforePostId", "end_with_cursor", "A final page cannot offer a next cursor.");
                else if (lowest is null || page.NextBeforePostId != lowest)
                    Add(".nextBeforePostId", "invalid_cursor", "The next cursor is the lowest post id of the page.");
            }
            else if (decimalOrder && !page.IsEnd && lowest is not null)
                Add(".nextBeforePostId", "missing_cursor", "A decimal-ordered page that is not final names its next cursor.");
            Leave();
        }

        internal void BooruPost(BooruPost? post, SourceDescription source, string path)
        {
            if (post is null) { Add(path, "missing", "Post is required."); return; }
            Enter(path);
            BooruPostIdentity(post.Id, ".id");
            DecimalBooruPostId(post.Id, source, ".id");
            if ((post.Fields & ~BooruFieldPresence.All) != 0) Add(".fields", "unknown_presence", "Unknown field-presence flag.");
            if ((!post.Fields.HasFlag(BooruFieldPresence.CreatedAt) && post.CreatedAt is not null)
                || (!post.Fields.HasFlag(BooruFieldPresence.Rating) && (post.Rating != BooruRating.Unknown || post.RawRating is not null))
                || (!post.Fields.HasFlag(BooruFieldPresence.Score) && post.Score is not null)
                || (!post.Fields.HasFlag(BooruFieldPresence.FavoriteCount) && post.FavoriteCount is not null)
                || (!post.Fields.HasFlag(BooruFieldPresence.Tags) && (post.Tags is not null || post.TagsIncomplete))
                || (!post.Fields.HasFlag(BooruFieldPresence.Media) && post.Media is not null)
                || (!post.Fields.HasFlag(BooruFieldPresence.SourceClaim) && post.SourceClaim is not null)
                || (!post.Fields.HasFlag(BooruFieldPresence.IsDeleted) && post.IsDeleted)
                || (!post.Fields.HasFlag(BooruFieldPresence.IsBanned) && post.IsBanned))
                Add(".fields", "presence_mismatch", "A supplied value requires its presence flag.");
            if (post.PostUrl is not null)
            {
                HttpsUri(post.PostUrl, ".postUrl");
                if (post.PostUrl.IsAbsoluteUri && !DeclaresHost(source, post.PostUrl, HttpHostPurpose.Metadata))
                    Add(".postUrl", "host_not_allowed", "Post URL must use a declared metadata host.");
            }
            EnumValue(post.Rating, ".rating");
            Text(post.RawRating, ".rawRating", 16);
            Text(post.SourceClaim, ".sourceClaim", 4096);
            if (post.FavoriteCount < 0) Add(".favoriteCount", "invalid_count", "Favorite count must be nonnegative.");
            if (post.Fields.HasFlag(BooruFieldPresence.Tags))
            {
                IReadOnlyList<BooruTag>? tags = post.Tags;
                if (EnterList(tags, ".tags", 4096))
                {
                    for (int index = 0; index < tags.Count; index++)
                    {
                        Item(index);
                        BooruTag? tag = tags[index];
                        if (tag is null) { Add("", "missing", "Tag is required."); continue; }
                        if (string.IsNullOrEmpty(tag.Name) || System.Text.Encoding.UTF8.GetByteCount(tag.Name) > 256
                            || ContainsControlOrWhiteSpace(tag.Name))
                            Add(".name", "invalid_tag", "Tag name must be nonempty, at most 256 UTF-8 bytes and contain no whitespace or control characters.");
                        EnumValue(tag.Category, ".category");
                    }
                    Leave();
                }
            }
            if (post.Fields.HasFlag(BooruFieldPresence.Media))
            {
                HashSet<BooruMediaRole> roles = new HashSet<BooruMediaRole>();
                IReadOnlyList<BooruMediaVariant>? media = post.Media;
                if (EnterList(media, ".media", 3))
                {
                    for (int index = 0; index < media.Count; index++)
                    {
                        Item(index);
                        BooruMediaVariant? variant = media[index];
                        if (variant is null) { Add("", "missing", "Media variant is required."); continue; }
                        EnumValue(variant.Role, ".role");
                        if (!roles.Add(variant.Role)) Add(".role", "duplicate_role", "Each media role may appear at most once.");
                        if (variant.Url is not null)
                        {
                            HttpsUri(variant.Url, ".url");
                            HttpHostPurpose purpose = variant.Role == BooruMediaRole.Original ? HttpHostPurpose.OriginalMedia : HttpHostPurpose.PreviewMedia;
                            if (variant.Url.IsAbsoluteUri && !DeclaresHost(source, variant.Url, purpose))
                                Add(".url", "host_not_allowed", "Media URL must use a host declared for its role's media purpose.");
                        }
                        Extension(variant.Extension, ".extension");
                        if (variant.ExpectedSize < 0) Add(".expectedSize", "invalid_size", "Expected size must be nonnegative.");
                        if (variant.Width <= 0) Add(".width", "invalid_dimension", "Width must be positive.");
                        if (variant.Height <= 0) Add(".height", "invalid_dimension", "Height must be positive.");
                        Md5(variant.ExpectedMd5, ".expectedMd5");
                    }
                    Leave();
                }
            }
            Leave();
        }

        private void HttpsUri(Uri? uri, string path)
        {
            WebUri(uri, path);
            if (uri is not null && uri.IsAbsoluteUri && uri.Scheme != "https")
                Add(path, "invalid_url", "An absolute HTTPS URL without credentials is required.");
        }

        private static bool DeclaresHost(SourceDescription? source, Uri uri, HttpHostPurpose purpose)
        {
            if (source?.HttpHosts is not { } hosts) return false;
            for (int index = 0; index < hosts.Count; index++)
                if (hosts[index] is { } host && (host.Purpose & purpose) == purpose
                    && string.Equals(host.Host, uri.IdnHost, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal void CatalogSnapshot(SourceCatalogSnapshot? snapshot, SourceDescription source, string path)
        {
            if (snapshot is null) { Add(path, "missing", "Catalog snapshot is required."); return; }
            Enter(path);
            BoardId(snapshot.Board, ".board");
            SameSource(snapshot.Board?.SourceId, source.SourceId, ".board.sourceId");
            Page(snapshot.NextCursor, snapshot.NextPage, "");
            if (snapshot.IsComplete && (snapshot.NextCursor is not null || snapshot.NextPage is not null)) Add(".isComplete", "incomplete_catalog", "A complete observation cannot claim a next page.");
            Validators(snapshot.Validators, ".validators");
            HashSet<SourceThreadId> ids = new HashSet<SourceThreadId>();
            IReadOnlyList<SourceThreadReference>? threads = snapshot.Threads;
            if (EnterList(threads, ".threads"))
            {
                for (int index = 0; index < threads.Count; index++)
                {
                    Item(index);
                    SourceThreadReference? thread = threads[index];
                    if (thread is null) { Add("", "missing", "Thread reference is required."); continue; }
                    ThreadId(thread.Id, ".id");
                    if (thread.Id?.SourceId != snapshot.Board?.SourceId || thread.Id?.BoardId != snapshot.Board?.BoardId) Add(".id", "wrong_resource", "Catalog thread belongs to another source or board.");
                    if (thread.Id is not null && !ids.Add(thread.Id)) Add(".id", "duplicate_thread", "Catalog thread is duplicated.");
                    SourceUri(thread.Url, source, thread.Id, ".url");
                    Text(thread.Title, ".title", 16384);
                    Text(thread.OpeningText, ".openingText");
                    EnumValue(thread.OpeningTextFormat, ".openingTextFormat");
                    if (thread.ReplyCount < 0 || thread.AttachmentCount < 0) Add("", "invalid_count", "Catalog counts must be nonnegative.");
                }
                Leave();
            }
            Leave();
        }

        private void SourceUri(Uri uri, SourceDescription source, SourceThreadId? thread, string path)
        {
            WebUri(uri, path);
            if (uri is null || !uri.IsAbsoluteUri || thread is null || thread.BoardId is null || thread.ThreadId is null) return;
            // Every URL of one validation call belongs to the same source description: its canonical thread route,
            // normalized template and authority are derived once per call and never kept beyond it.
            if (!ReferenceEquals(_canonicalSource, source))
            {
                _canonicalRoute = source.Routes?.FirstOrDefault(route => route is not null
                    && route.Kind == SourceResourceKind.Thread && route.IsCanonical);
                _canonicalTemplate = null;
                _canonicalAuthority = null;
                _canonicalSource = source;
            }
            UrlRoute? canonical = _canonicalRoute;
            if (canonical?.PathTemplate is null || source.BaseUri is null || !source.BaseUri.IsAbsoluteUri)
            { Add(path, "missing_canonical_route", "Source requires a canonical thread route."); return; }
            string boardId = canonical.LowercaseBoardId ? thread.BoardId.ToLowerInvariant() : thread.BoardId;
            string template = _canonicalTemplate
                ??= string.Join('/', canonical.PathTemplate.Split('/').Select(segment => RouteSegment.Parse(segment).Literal));
            string expectedPath = template.Replace("{board}", Uri.EscapeDataString(boardId), StringComparison.Ordinal)
                .Replace("{thread}", Uri.EscapeDataString(thread.ThreadId), StringComparison.Ordinal);
            string authority = _canonicalAuthority ??= source.BaseUri.Scheme + "://" + canonical.Host
                + (source.BaseUri.IsDefaultPort ? "" : ":" + source.BaseUri.Port);
            if (!MatchesIdentifier(boardId, canonical.BoardIdentifierKind) || !MatchesIdentifier(thread.ThreadId, canonical.ThreadIdentifierKind)
                || expectedPath.Split('/').Any(IsDotSegment)
                || !Uri.TryCreate(authority + expectedPath, UriKind.Absolute, out Uri? expected)
                || !string.Equals(uri.IdnHost, expected.IdnHost, StringComparison.OrdinalIgnoreCase)
                || uri.Scheme != expected.Scheme || uri.Port != expected.Port || uri.AbsolutePath != expected.AbsolutePath
                || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                Add(path, "noncanonical_url", "Source URL must be the canonical route for the declared board and thread identity.");
        }

        internal void Validators(SourceValidators? validators, string path, bool required = false)
        {
            if (validators is null) { if (required) Add(path, "missing_validator", "Unchanged requires validator/revision identity."); return; }
            Enter(path);
            Text(validators.EntityTag, ".entityTag", 4096);
            if (validators.EntityTag is string tag && (ContainsControl(tag)
                || !EntityTagHeaderValue.TryParse(tag, out EntityTagHeaderValue? parsed) || parsed.Tag == "*"))
                Add(".entityTag", "invalid_header", "An ETag must be a single strong or weak entity tag.");
            Text(validators.Revision, ".revision", SdkLimits.MaximumIdentifierLength);
            if (required && validators.EntityTag is null && validators.LastModified is null && validators.Revision is null)
                Add("", "missing_validator", "Unchanged requires validator/revision identity.");
            Leave();
        }

        internal void Page(string? cursor, int? page, string path)
        {
            Enter(path);
            Text(cursor, ".cursor", 4096);
            if (page < 0) Add(".page", "invalid_page", "Page must be nonnegative.");
            if (cursor is not null && page is not null) Add("", "ambiguous_page", "Use either page or cursor, not both.");
            Leave();
        }

        internal void HttpStatus(int? status, string path, bool required = false)
        {
            if ((required && status is null) || status is < 100 or > 599) Add(path, "invalid_http_status", "HTTP status must be between 100 and 599.");
        }

        internal void Failure(FailureDetail? failure, string path)
        {
            if (failure is null) { Add(path, "missing", "Failure detail is required."); return; }
            Enter(path);
            Identity(failure.Code, ".code");
            Text(failure.Message, ".message", SdkLimits.MaximumDiagnosticLength, required: true);
            HttpStatus(failure.HttpStatusCode, ".httpStatusCode");
            Leave();
        }

        internal void Deferred(DateTimeOffset retryAt, string reason, int? status, string path)
        {
            Enter(path);
            if (retryAt == default) Add(".retryAt", "missing_due_time", "Deferred must identify an actual due time.");
            Identity(reason, ".reasonCode");
            HttpStatus(status, ".httpStatusCode");
            Leave();
        }

        internal void HttpRequest(HostHttpRequest? request, SourceDescription? source, string path)
        {
            if (request is null || source is null) { Add(path, "missing", "HTTP request and source description are required."); return; }
            Enter(path);
            Identity(request.SourceId, ".sourceId");
            SameSource(request.SourceId, source.SourceId, ".sourceId");
            EnumValue(request.Method, ".method");
            AllowedHttpUri(request.Url, source, ".url");
            Headers(request.Headers, ".headers", requestHeaders: true);
            Validators(request.Validators, ".validators");
            if (request.Headers is not null && request.Validators is not null)
                foreach ((string name, string value) in request.Headers)
                {
                    if (name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase) && request.Validators.EntityTag is not null)
                        Add(".headers", "duplicate_validator", "Provide the entity tag through one input only.");
                    if (name.Equals("If-Modified-Since", StringComparison.OrdinalIgnoreCase) && request.Validators.LastModified is { } modified
                        && !string.Equals(value, modified.UtcDateTime.ToString("R", CultureInfo.InvariantCulture), StringComparison.Ordinal))
                        Add(".headers", "duplicate_validator", "The modification date must match its canonical HTTP header.");
                }
            Leave();
        }

        internal void AllowedHttpUri(Uri? uri, SourceDescription? source, string path)
        {
            WebUri(uri, path);
            if (uri is null || !uri.IsAbsoluteUri) return;
            if (uri.Fragment.Length != 0) Add(path, "invalid_url", "HTTP request destinations do not contain fragments.");
            if (!DeclaresHost(source, uri, HttpHostPurpose.Metadata))
                Add(path, "host_not_allowed", "HTTP metadata host is not declared for this source.");
        }

        internal void Headers(IReadOnlyDictionary<string, string>? headers, string path, bool requestHeaders)
        {
            if (headers is null) return;
            if (headers.Count > 64) { Add(path, "too_large", "Too many headers."); return; }
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, string value) in headers)
            {
                if (!names.Add(name)) Add(path, "duplicate_header", "HTTP header names are case-insensitive.");
                if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')) Add(path, "invalid_header", "Invalid HTTP header name.");
                if (value is null || value.Length > 8192 || ContainsControl(value))
                    Add(path + "." + name, "invalid_header", "Invalid or oversized HTTP header value.");
                else if (requestHeaders && name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase)
                    && !IsEntityTagList(value))
                    Add(path + "." + name, "invalid_header", "If-None-Match requires entity tags or a wildcard.");
                if (requestHeaders && !name.Equals("Accept", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("If-Modified-Since", StringComparison.OrdinalIgnoreCase))
                    Add(path + "." + name, "header_not_allowed", "Only Accept and conditional-request headers are allowed; the host owns credentials, Host and User-Agent.");
            }
        }

        internal void Sha256(string? value, string path, bool required = false)
        {
            if (value is null) { if (required) Add(path, "missing_hash", "SHA-256 is required."); return; }
            if (value.Length != 64 || !AsciiHexDigits(value)) Add(path, "invalid_hash", "SHA-256 requires exactly 64 hexadecimal characters.");
        }

        /// <summary>
        /// Whether the whole If-None-Match value is a list the conditional-request header accepts: one or more
        /// entity tags, or the wildcard alone. Reads the comma-separated list exactly as the If-None-Match header of
        /// System.Net.Http does (empty elements, weak tags, quoted pairs), without building a request message.
        /// </summary>
        private static bool IsEntityTagList(string value)
        {
            int count = 0;
            bool wildcard = false;
            int current = SkipSeparators(value, 0, out _);
            while (current < value.Length)
            {
                if (value[current] == '*')
                {
                    wildcard = true;
                    current++;
                }
                else
                {
                    if (value[current] is 'W' or 'w')
                    {
                        current++;
                        // A weak tag needs at least the '/' and both quotes.
                        if (current + 2 >= value.Length || value[current] != '/') return false;
                        current = SkipWhitespace(value, current + 1);
                    }
                    if (current == value.Length || value[current] != '"') return false;
                    int end = current + 1;
                    while (true)
                    {
                        if (end >= value.Length) return false;
                        // A backslash quotes the next ASCII character while at least one more character follows it.
                        if (value[end] == '\\' && end + 2 < value.Length && value[end + 1] <= 127) { end += 2; continue; }
                        if (value[end] == '"') break;
                        end++;
                    }
                    current = end + 1;
                }
                count++;
                current = SkipSeparators(value, SkipWhitespace(value, current), out bool separated);
                if (!separated && current < value.Length) return false;
            }
            return count != 0 && !(count > 1 && wildcard);
        }

        private static int SkipWhitespace(string value, int index)
        {
            while (index < value.Length && value[index] is ' ' or '\t') index++;
            return index;
        }

        private static int SkipSeparators(string value, int index, out bool separated)
        {
            separated = false;
            index = SkipWhitespace(value, index);
            while (index < value.Length && value[index] == ',')
            {
                separated = true;
                index = SkipWhitespace(value, index + 1);
            }
            return index;
        }
    }
}
