using MeowChan.PluginSdk;
using MeowChan.PluginHost.Sources.Booru;

namespace MeowChan.PluginHost.Configuration;

/// <summary>Known additive transitions of shipped families, not general source-identity migration.</summary>
internal static class BundledBooruFamilyExpansion
{
    private const string Danbooru = "meowchan.official.danbooru";
    private const string Gelbooru = "meowchan.official.gelbooru02";
    private const BooruAccountOperations AccountOperations =
        BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher;

    // The host's Danbooru descriptor supplies the shared wire paths/types. AIBooru's
    // shipped declaration requires all three search parameters and has its own query limits.
    private static readonly BooruSourceProfile AIBooruProfile = BooruEndpointPolicy.Danbooru with
    {
        Endpoints = BooruEndpointPolicy.Danbooru.Endpoints.Select(endpoint => endpoint.Kind == BooruEndpointKind.Search
            ? endpoint with { Parameters = endpoint.Parameters.Select(parameter => parameter with { Required = true }).ToArray() }
            : endpoint).ToArray(),
        Query = new(2, ["g", "s", "q", "e"]),
        MaximumPage = 1000,
        MaximumLimit = 20
    };

    // Verification of package bytes binds the observed declaration; it does not prescribe
    // its meaning. No independent host descriptor exists for the shipped Gelbooru DAPI.
    private static readonly BooruQueryParameter[] Dapi =
    [
        new("page", BooruParameterKind.Fixed, FixedValue: "dapi"),
        new("s", BooruParameterKind.Fixed, FixedValue: "post"),
        new("q", BooruParameterKind.Fixed, FixedValue: "index"),
        new("json", BooruParameterKind.Fixed, FixedValue: "1")
    ];
    private static readonly BooruSourceProfile GelbooruProfile = new(
        [
            new(BooruEndpointKind.Search, "/index.php", [.. Dapi, new("tags", BooruParameterKind.TagQuery),
                new("limit", BooruParameterKind.Limit), new("pid", BooruParameterKind.PageIndex, Required: true)]),
            new(BooruEndpointKind.Post, "/index.php", [.. Dapi, new("id", BooruParameterKind.PostId),
                new("limit", BooruParameterKind.Fixed, FixedValue: "1")])
        ], new(8, ["general", "g", "sensitive", "s", "questionable", "q", "explicit", "e"], BeforeCursorPrefix: "id:<"),
        [BooruTagCategory.General], [BooruRating.General, BooruRating.Sensitive, BooruRating.Questionable, BooruRating.Explicit], 1000, 100);
    private static readonly BooruAccountDescriptor GelbooruAccount = new(BooruAccountAccess.Required, BooruAccountScheme.Query,
        [new("api_key", BooruAccountFieldKind.ApiKey, "API key", true, "api_key"),
         new("user_id", BooruAccountFieldKind.UserId, "User ID", true, "user_id")],
        AccountOperations, new Uri("https://gelbooru.com/index.php?page=account&s=options"));

    internal static bool IsKnownAddition(string pluginId, string sourceId) =>
        (pluginId, sourceId) is (Danbooru, "aibooru") or (Gelbooru, "gelbooru");

    internal static string? AddedSource(string? slot, PluginDescription previous, PluginDescription target)
    {
        var (manifest, retainedId, addedId, retainedOrigin, addedOrigin) = previous.PluginId switch
        {
            Danbooru => ("MeowChan.Plugin.Danbooru.plugin.json", "danbooru", "aibooru",
                "https://danbooru.donmai.us/", "https://aibooru.online/"),
            Gelbooru => ("MeowChan.Plugin.Gelbooru02.plugin.json", "safebooruorg", "gelbooru",
                "https://safebooru.org/", "https://gelbooru.com/"),
            _ => (null, null, null, null, null)
        };
        if (manifest is null || slot != BundledCandidateMigration.Slot(manifest) ||
            previous.PluginId != target.PluginId || previous.Sources.Count != 1 || target.Sources.Count != 2 ||
            previous.DeclarationStatus != PluginDeclarationStatus.Available ||
            target.DeclarationStatus != PluginDeclarationStatus.Available ||
            previous.Filters.Count != 0 || target.Filters.Count != 0 ||
            previous.Taggers is { Count: > 0 } || target.Taggers is { Count: > 0 } ||
            previous.SdkVersion != target.SdkVersion &&
                !BundledCandidateMigration.IsSupportedSdkUpgrade(previous.SdkVersion, target.SdkVersion)) return null;

        SourceDescription before = previous.Sources[0];
        SourceDescription? retained = target.Sources.FirstOrDefault(source => source.SourceId == retainedId);
        SourceDescription? added = target.Sources.FirstOrDefault(source => source.SourceId == addedId);
        if (before.SourceId != retainedId || retained is null || before.BaseUri.AbsoluteUri != retainedOrigin ||
            added is null || added.BaseUri.AbsoluteUri != addedOrigin || added.Routes.Count != 0 ||
            added.Capabilities != (SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews) ||
            !KnownAddedDeclaration(added)) return null;

        // The released SDK 1.1 Danbooru had no account descriptor. The only permitted retained
        // source delta is the shipped optional descriptor: it is not an account or watcher grant.
        if (previous.PluginId == Danbooru && previous.SdkVersion == "1.1.0" && target.SdkVersion == "1.2.0" &&
            before.Account is null && Same(retained.Account, BasicAccount(before.BaseUri)))
            retained = retained with { Account = null };

        if (!Same(before, retained)) return null;
        // Outside of sources and the supported SDK step, only ordinary display metadata may change.
        return BundledCandidateMigration.IsNonWideningDescriptionChange(previous,
            target with { SdkVersion = previous.SdkVersion, Sources = previous.Sources }) ? addedId : null;
    }

    internal static bool HasPriorAuthority(BundledProfileDocument document, string sourceId) =>
        document.RestrictedSourceIds.Contains(sourceId, StringComparer.Ordinal) ||
        document.Profile.SelectedSourceOwners.ContainsKey(sourceId) ||
        document.Profile.Grants.Any(grant => grant.Scope.SourceId == sourceId && grant.Access != FilterDataAccess.None);

    private static BooruAccountDescriptor BasicAccount(Uri origin) => new(
        BooruAccountAccess.Optional, BooruAccountScheme.Basic,
        [new("login", BooruAccountFieldKind.LoginName, "Username", true),
         new("api-key", BooruAccountFieldKind.ApiKey, "API key", true)],
        AccountOperations, new Uri(origin, "/profile"));

    private static bool KnownAddedDeclaration(SourceDescription source)
    {
        const HttpHostPurpose media = HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia;
        bool ai = source.SourceId == "aibooru";
        HttpHostDeclaration[] expected = ai
            ? [new("aibooru.online", HttpHostPurpose.Metadata), new("cdn.aibooru.download", media)]
            : [new("gelbooru.com", HttpHostPurpose.Metadata), new("img3.gelbooru.com", media),
                new("img4.gelbooru.com", media), new("simg3.gelbooru.com", media), new("video-cdn1.gelbooru.com", media)];
        return source.HttpHosts.Count == expected.Length && expected.All(source.HttpHosts.Contains) &&
            source.PostOrder == PostOrderKind.DecimalPostId && source.Maturity == SourceMaturity.Experimental &&
            Same(source.Settings, new SettingsSchema("1", [])) &&
            Same(source.BooruProfile, ai ? AIBooruProfile : GelbooruProfile) &&
            Same(source.Account, ai ? BasicAccount(source.BaseUri) : GelbooruAccount);
    }

    private static bool Same<T>(T before, T after) =>
        SdkJson.Serialize(before).AsSpan().SequenceEqual(SdkJson.Serialize(after));
}
