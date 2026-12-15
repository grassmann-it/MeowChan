using System.Globalization;
using System.Runtime.CompilerServices;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources.Booru;

/// <summary>
/// The effective post-search profile of a source and the host's request checks derived from it. The profile comes
/// from the plugin's source declaration (<see cref="SourceDescription.BooruProfile"/>), except for Danbooru, whose
/// profile the host owns and applies unchanged (a declared Danbooru profile is ignored). A post-search source
/// without a valid profile has no endpoint at all: every request of it is refused before the transport.
/// </summary>
internal static class BooruEndpointPolicy
{
    /// <summary>Host ceilings: a profile can only lower them.</summary>
    internal const int HostMaximumPage = DanbooruTagQuery.MaximumSearchPages;
    internal const int HostMaximumLimit = DanbooruTagQuery.MaximumSearchPageSize;
    /// <summary>Danbooru post ids fit a signed 64-bit integer: at most 18 canonical decimal digits are accepted.</summary>
    internal const int MaximumPostIdDigits = SdkLimits.MaximumBooruPostIdDigits;

    /// <summary>The host-owned Danbooru profile: exactly the endpoints and parameters accepted before profiles existed.</summary>
    internal static readonly BooruSourceProfile Danbooru = new(
        [
            new(BooruEndpointKind.Search, "/posts.json",
            [
                new("tags", BooruParameterKind.TagQuery),
                new("page", BooruParameterKind.PageOrBeforeCursor),
                new("limit", BooruParameterKind.Limit)
            ]),
            new(BooruEndpointKind.Post, "/posts/{post}.json", [])
        ],
        new BooruQueryRules(DanbooruTagQuery.MaximumTagTerms, ["g", "general", "s", "sensitive", "q", "questionable", "e", "explicit"]),
        [BooruTagCategory.General, BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character, BooruTagCategory.Meta],
        [BooruRating.General, BooruRating.Sensitive, BooruRating.Questionable, BooruRating.Explicit],
        DanbooruTagQuery.MaximumSearchPages, DanbooruTagQuery.MaximumSearchPageSize);

    internal static bool IsDanbooru(string? sourceId) => string.Equals(sourceId, DanbooruPostReference.ProviderId, StringComparison.Ordinal);

    internal static bool IsE621Family(SourceDescription source) => source.SourceId is "e621" or "e926"
        || source.HttpHosts.Any(host => host.Purpose.HasFlag(HttpHostPurpose.Metadata)
            && host.Host.TrimEnd('.').ToUpperInvariant() is "E621.NET" or "E926.NET" or "WWW.E621.NET" or "WWW.E926.NET");

    internal static bool IsMoebooru(SourceDescription source) => (source.SourceId, source.BaseUri.IdnHost) is
        ("konachan", "konachan.com") or ("yandere", "yande.re");

    internal static bool IsGelbooru(SourceDescription source) =>
        (source.SourceId, source.BaseUri.IdnHost) is ("gelbooru", "gelbooru.com");

    internal static bool IsDerpibooru(SourceDescription source) =>
        source.SourceId == DerpibooruRules.SourceId && source.BaseUri.IdnHost == DerpibooruRules.Host;

    /// <summary>The profile the host enforces for this source, or null when it has none (fail closed).</summary>
    internal static BooruSourceProfile? Resolve(SourceDescription source)
    {
        if (source is null || !source.Capabilities.HasFlag(SourceCapabilities.PostSearch)) return null;
        if (IsDanbooru(source.SourceId)) return Danbooru;
        if (source.SourceId == AIBooruSource.Id && !IsFixedAIBooru(source)) return null;
        if (source.BooruProfile is null || source.BooruProfile.Authentication != BooruAuthentication.None) return null;
        return IsValidProfile(source, source.BooruProfile) ? source.BooruProfile : null;
    }

    // The validation verdict of a declared profile belongs to one description object and to the exact entries its
    // lists had when it was validated. Another description (new build, changed declaration, same source id) is
    // validated on its own, and a list that no longer holds the validated entries is validated again.
    private static readonly ConditionalWeakTable<SourceDescription, ValidatedProfile> Validated = new();
    private static long s_profileValidations;

    private static bool IsValidProfile(SourceDescription source, BooruSourceProfile profile)
    {
        if (Validated.TryGetValue(source, out ValidatedProfile? known) && known.Describes(profile)) return known.IsValid;
        ValidatedProfile current = new(profile);
        current.IsValid = SdkValidation.ValidateBooruProfile(source).Count == 0;
        Interlocked.Increment(ref s_profileValidations);
        Validated.AddOrUpdate(source, current);
        return current.IsValid;
    }

    private sealed class ValidatedProfile(BooruSourceProfile profile)
    {
        private readonly BooruEndpoint[]? _endpoints = Copy(profile.Endpoints);
        private readonly BooruQueryParameter[]?[]? _parameters = profile.Endpoints?.Select(endpoint => Copy(endpoint?.Parameters)).ToArray();
        private readonly BooruTagCategory[]? _categories = Copy(profile.TagCategories);
        private readonly BooruRating[]? _ratings = Copy(profile.Ratings);
        private readonly string[]? _ratingValues = Copy(profile.Query?.RatingValues);

        internal bool IsValid { get; set; }

        internal bool Describes(BooruSourceProfile current)
        {
            if (!ReferenceEquals(current, profile) || !Same(current.Endpoints, _endpoints)
                || !Same(current.TagCategories, _categories) || !Same(current.Ratings, _ratings)
                || !Same(current.Query?.RatingValues, _ratingValues)) return false;
            for (int index = 0; index < (_endpoints?.Length ?? 0); index++)
                if (!Same(_endpoints![index]?.Parameters, _parameters![index])) return false;
            return true;
        }

        private static T[]? Copy<T>(IReadOnlyList<T>? values) => values is null ? null : [.. values];

        private static bool Same<T>(IReadOnlyList<T>? values, T[]? copy)
        {
            if (values is null || copy is null) return values is null && copy is null;
            if (values.Count != copy.Length) return false;
            for (int index = 0; index < copy.Length; index++)
                if (!EqualityComparer<T>.Default.Equals(values[index], copy[index])) return false;
            return true;
        }
    }

    private static bool IsFixedAIBooru(SourceDescription source) =>
        source.BaseUri is { IsAbsoluteUri: true, AbsoluteUri: AIBooruSource.Origin } && source.HttpHosts.Count == 2
        && source.HttpHosts.Contains(new HttpHostDeclaration(AIBooruSource.MetadataHost, HttpHostPurpose.Metadata))
        && source.HttpHosts.Contains(new HttpHostDeclaration(AIBooruSource.MediaHost, HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia));

    internal static int MaximumPage(BooruSourceProfile profile) => Math.Min(profile.MaximumPage, HostMaximumPage);
    internal static int MaximumLimit(BooruSourceProfile profile) => Math.Min(profile.MaximumLimit, HostMaximumLimit);

    /// <summary>The spacing between two request starts of the source: the profile's, never below the host floor.</summary>
    internal static TimeSpan Spacing(BooruSourceProfile? profile, TimeSpan floor)
    {
        TimeSpan declared = TimeSpan.FromMilliseconds(profile?.MinimumRequestSpacingMilliseconds ?? 0);
        return declared > floor ? declared : floor;
    }

    internal static bool IsCanonicalPostId(string? id) => id is not null && IsCanonicalPostId(id.AsSpan());

    private static bool IsCanonicalPostId(ReadOnlySpan<char> id) =>
        id.Length is > 0 and <= MaximumPostIdDigits && id[0] != '0' && id.IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>
    /// Validates the user's explicit provider query for a search and returns the separator-normalized form the
    /// plugin receives. Danbooru keeps its own restricted syntax; every other source uses its declared rules.
    /// A cursor term is never accepted from the user: only the plugin adds it for a host-issued cursor.
    /// </summary>
    internal static bool TryNormalizeQuery(string sourceId, BooruSourceProfile profile, string? userQuery, out string providerQuery) =>
        ParseQuery(sourceId, profile, userQuery, out providerQuery) == DanbooruTagQueryError.None;

    internal static DanbooruTagQueryError ParseQuery(string sourceId, BooruSourceProfile? profile, string? input, out string canonical)
    {
        if (IsDanbooru(sourceId))
        {
            bool accepted = DanbooruTagQuery.TryParse(input, out DanbooruTagQuery? parsed, out DanbooruTagQueryError error);
            canonical = accepted ? parsed!.ProviderQuery : string.Empty;
            return error;
        }
        BooruQueryRules? rules = profile?.Query;
        DanbooruTagQueryError profileError = BooruProfileQuery.Parse(input, rules?.MaximumTagTerms ?? BooruProfileQuery.MaximumTagTerms,
            rules?.AllowsExclusion ?? true, rules?.RatingValues, null, out canonical);
        if (profileError == DanbooruTagQueryError.None && sourceId == DerpibooruRules.SourceId && DerpibooruRules.ToWireQuery(canonical) is null)
        {
            canonical = string.Empty;
            return DanbooruTagQueryError.UnsupportedExpression;
        }
        return profileError;
    }

    internal static string? SourceOf(object? operation) => operation switch
    {
        BooruSearchRequest search => search.SourceId,
        BooruPostRequest post => post.Post.SourceId,
        BooruAccountProbe probe => probe.Request.SourceId,
        _ => null
    };

    // The worker's URL must describe the same operation. Send only the URI constructed
    // from the host's request and source profile, even if the worker orders the fields differently.
    internal static HostHttpRequest? Bind(HostHttpRequest request, SourceDescription source, object operation)
    {
        if (request.Method != HostHttpMethod.Get || request.SourceId != SourceOf(operation)
            || request.SourceId != source.SourceId) return null;
        if (operation is BooruAccountProbe probe)
            return ReferenceEquals(request, probe.Request) ? request : null;
        if (!IsAllowed(request.Url, source, Resolve(source))
            || CreateCanonicalUri(source, operation) is not Uri canonical
            || !request.Url.IdnHost.Equals(canonical.IdnHost, StringComparison.OrdinalIgnoreCase)
            || request.Url.AbsolutePath != canonical.AbsolutePath
            || !EquivalentQuery(request.Url.Query, canonical.Query))
            return null;
        return request with { Url = canonical };
    }

    internal static Uri? CreateCanonicalUri(SourceDescription source, object operation)
    {
        if (Resolve(source) is not BooruSourceProfile profile) return null;

        BooruSearchRequest? search = operation as BooruSearchRequest;
        BooruPostRequest? post = operation as BooruPostRequest;
        string? before = search?.BeforePostId;
        BooruEndpoint endpoint = profile.Endpoints.Single(value =>
            value.Kind == (search is not null ? BooruEndpointKind.Search : BooruEndpointKind.Post));
        if (search is not null && (!TryNormalizeQuery(source.SourceId, profile, search.Query, out string normalized)
                || normalized != search.Query
                || search.Page < 1 || search.Page > MaximumPage(profile)
                || search.Limit < 1 || search.Limit > MaximumLimit(profile)
                || search.Page > 1 && !endpoint.Parameters.Any(value => IsPageParameter(value.Kind))
                || before is not null && (search.Page != 1 || source.PostOrder != PostOrderKind.DecimalPostId
                    || !IsCanonicalPostId(before) || profile.Query.BeforeCursorPrefix is null
                        && !endpoint.Parameters.Any(value => value.Kind == BooruParameterKind.PageOrBeforeCursor))))
            return null;
        if (post is not null && !IsCanonicalPostId(post.Post.PostId)) return null;

        string path = post is null ? endpoint.PathTemplate
            : endpoint.PathTemplate.Replace("{post}", post.Post.PostId, StringComparison.Ordinal);
        List<string> parameters = [];
        foreach (BooruQueryParameter parameter in endpoint.Parameters)
        {
            string value = parameter.Kind switch
            {
                BooruParameterKind.Fixed => parameter.FixedValue!,
                BooruParameterKind.TagQuery when IsDerpibooru(source) => DerpibooruRules.ToWireQuery(search!.Query)!,
                BooruParameterKind.TagQuery => before is not null && profile.Query.BeforeCursorPrefix is string prefix
                    ? search!.Query + " " + prefix + before : search!.Query,
                BooruParameterKind.PageNumber => search!.Page.ToString(CultureInfo.InvariantCulture),
                BooruParameterKind.PageIndex => (search!.Page - 1).ToString(CultureInfo.InvariantCulture),
                BooruParameterKind.RecordOffset => ((search!.Page - 1) * search.Limit).ToString(CultureInfo.InvariantCulture),
                BooruParameterKind.PageOrBeforeCursor => before is null ? search!.Page.ToString(CultureInfo.InvariantCulture) : "b" + before,
                BooruParameterKind.Limit => search!.Limit.ToString(CultureInfo.InvariantCulture),
                BooruParameterKind.PostId => post!.Post.PostId,
                BooruParameterKind.PostIdTag => "id:" + post!.Post.PostId,
                _ => throw new InvalidOperationException("An undeclared booru parameter was selected.")
            };
            parameters.Add(parameter.Name + "=" + Uri.EscapeDataString(value));
        }

        // BaseUri selects the metadata origin. A source with a separate website may
        // use its sole metadata host as the canonical API origin.
        string? host = MetadataHost(source);
        if (host is null || !Uri.TryCreate("https://" + host + path
                + (parameters.Count == 0 ? "" : "?" + string.Join("&", parameters)), UriKind.Absolute, out Uri? canonical)
            || !IsAllowed(canonical, source, profile))
            return null;
        return canonical;
    }

    internal static HostHttpFailure OperationDenied() =>
        new(new FailureDetail("http-request", "The HTTP request does not match the active booru operation."));

    internal static Uri? MetadataOrigin(SourceDescription source) =>
        MetadataHost(source) is { } host && Uri.TryCreate("https://" + host + "/", UriKind.Absolute, out Uri? origin)
            ? origin : null;

    private static string? MetadataHost(SourceDescription source)
    {
        // The metadata host named by BaseUri, else the only metadata host.
        string? only = null;
        int count = 0;
        string? origin = null;
        foreach (HttpHostDeclaration host in source.HttpHosts)
        {
            if (!host.Purpose.HasFlag(HttpHostPurpose.Metadata)) continue;
            if (host.Host.Equals(origin ??= source.BaseUri.IdnHost, StringComparison.OrdinalIgnoreCase)) return host.Host;
            only = host.Host;
            count++;
        }
        return count == 1 ? only : null;
    }

    private static bool IsPageParameter(BooruParameterKind kind) => kind is BooruParameterKind.PageNumber
        or BooruParameterKind.PageIndex or BooruParameterKind.PageOrBeforeCursor or BooruParameterKind.RecordOffset;

    private static bool EquivalentQuery(string submitted, string expected) =>
        submitted.Split('&').Select(Decode).Order(StringComparer.Ordinal)
            .SequenceEqual(expected.Split('&').Select(Decode).Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static string Decode(string parameter) => Uri.UnescapeDataString(parameter.TrimStart('?'));

    /// <summary>Whether <paramref name="uri"/> is one of the profile's endpoints with only declared, valid parameters.</summary>
    internal static bool IsAllowed(Uri uri, SourceDescription source, BooruSourceProfile? profile)
    {
        if (profile is null || uri is null) return false;
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0 || !uri.IsDefaultPort) return false;
        string path = uri.AbsolutePath;
        foreach (BooruEndpoint endpoint in profile.Endpoints)
            if (MatchesPath(endpoint.PathTemplate, path) && IsValidQuery(uri.Query, endpoint, source.SourceId, profile))
                return true;
        return false;
    }

    private static bool MatchesPath(string template, string path)
    {
        int placeholder = template.IndexOf("{post}", StringComparison.Ordinal);
        if (placeholder < 0) return string.Equals(template, path, StringComparison.Ordinal);
        ReadOnlySpan<char> prefix = template.AsSpan(0, placeholder), suffix = template.AsSpan(placeholder + 6), actual = path;
        return actual.Length > prefix.Length + suffix.Length && actual.StartsWith(prefix, StringComparison.Ordinal)
            && actual.EndsWith(suffix, StringComparison.Ordinal) && IsCanonicalPostId(actual[prefix.Length..^suffix.Length]);
    }

    private static bool IsValidQuery(string query, BooruEndpoint endpoint, string sourceId, BooruSourceProfile profile)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        if (query.Length > 0)
        {
            foreach (string part in query[1..].Split('&'))
            {
                int equals = part.IndexOf('=');
                if (equals <= 0) return false;
                string name, value, raw = part[(equals + 1)..];
                try
                {
                    name = Uri.UnescapeDataString(part[..equals]);
                    value = Uri.UnescapeDataString(raw);
                }
                catch (UriFormatException) { return false; }
                if (!names.Add(name)) return false;
                BooruQueryParameter? parameter = endpoint.Parameters.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
                if (parameter is null || !IsValidValue(parameter, raw, value, sourceId, profile)) return false;
            }
        }
        return endpoint.Parameters.All(parameter => (!parameter.Required && (IsDanbooru(sourceId)
            || parameter.Kind is not (BooruParameterKind.Fixed or BooruParameterKind.TagQuery or BooruParameterKind.Limit
                or BooruParameterKind.PostId or BooruParameterKind.PostIdTag)))
            || names.Contains(parameter.Name));
    }

    private static bool IsValidValue(BooruQueryParameter parameter, string raw, string value, string sourceId, BooruSourceProfile profile)
    {
        switch (parameter.Kind)
        {
            case BooruParameterKind.Fixed:
                return string.Equals(raw, parameter.FixedValue, StringComparison.Ordinal);
            case BooruParameterKind.TagQuery:
                if (sourceId == DerpibooruRules.SourceId)
                    return DerpibooruRules.FromWireQuery(value) is { } canonical && DerpibooruRules.ToWireQuery(canonical) == value;
                return IsDanbooru(sourceId)
                    ? DanbooruTagQuery.TryParse(value, out _, out _)
                    : BooruProfileQuery.Parse(value, profile.Query.MaximumTagTerms, profile.Query.AllowsExclusion,
                        profile.Query.RatingValues, profile.Query.BeforeCursorPrefix, out _) == DanbooruTagQueryError.None;
            case BooruParameterKind.PageNumber:
                return TryInteger(value, out int page) && page >= 1 && page <= MaximumPage(profile);
            case BooruParameterKind.PageIndex:
                return TryInteger(value, out int index) && index >= 0 && index < MaximumPage(profile);
            case BooruParameterKind.RecordOffset:
                return TryInteger(value, out int offset) && offset >= 0 && offset <= (MaximumPage(profile) - 1) * MaximumLimit(profile);
            case BooruParameterKind.PageOrBeforeCursor:
                // Either a page number or the before-id cursor "b<post id>" (posts below that id), checked on the raw
                // text so no escaped form slips through.
                if (IsBeforeIdPage(raw)) return true;
                return TryInteger(value, out int numbered) && numbered >= 1 && numbered <= MaximumPage(profile);
            case BooruParameterKind.Limit:
                return TryInteger(value, out int limit) && limit >= 1 && limit <= MaximumLimit(profile);
            case BooruParameterKind.PostId:
                return IsCanonicalPostId(raw);
            case BooruParameterKind.PostIdTag:
                return value.StartsWith("id:", StringComparison.Ordinal) && IsCanonicalPostId(value[3..]);
            default:
                return false;
        }
    }

    private static bool TryInteger(string value, out int number)
    {
        number = 0;
        return value.Length > 0 && (value.Length == 1 || value[0] != '0')
            && value.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0
            && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>Exactly <c>b</c> followed by a canonical post id (1 to 18 digits, no leading zero).</summary>
    private static bool IsBeforeIdPage(string raw) =>
        raw.Length is >= 2 and <= MaximumPostIdDigits + 1 && raw[0] == 'b' && raw[1] is >= '1' and <= '9'
        && raw.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;

}
