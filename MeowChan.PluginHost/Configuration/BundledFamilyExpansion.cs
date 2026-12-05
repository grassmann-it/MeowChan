using MeowChan.PluginSdk;
using MeowChan.PluginHost.Sources.Booru;

namespace MeowChan.PluginHost.Configuration;

/// <summary>Known additive transitions of shipped families, not general source-identity migration.</summary>
internal static class BundledFamilyExpansion
{
    private const string Danbooru = "meowchan.official.danbooru";
    private const string Gelbooru = "meowchan.official.gelbooru02";
    private const string Vichan = "meowchan.source.vichan";
    private const string Endchan = "meowchan.source.endchan";
    private const string Magrathea = "magrathea";
    private const string MagratheaHost = "magrathea.endchan.net";
    private static readonly SourceDescription MagratheaDeclaration = new(
        Magrathea, "Endchan Magrathea", new Uri("https://magrathea.endchan.net/"),
        SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
        [
            new UrlRoute(SourceResourceKind.Board, MagratheaHost, "/{board}/", IsCanonical: true)
                { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
            new UrlRoute(SourceResourceKind.Board, MagratheaHost, "/{board}/catalog.html", AllowTrailingSlash: false)
                { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
            new UrlRoute(SourceResourceKind.Thread, MagratheaHost, "/{board}/thread/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)
                { BoardIdentifierKind = RouteIdentifierKind.AsciiWord, ThreadIdentifierKind = RouteIdentifierKind.Decimal }
        ],
        [new(MagratheaHost, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        new("1", []), PostOrderKind.DecimalPostId) { Maturity = SourceMaturity.Experimental };
    private const string VichanManifest = "MeowChan.Plugin.VichanFamily.plugin.json";
    private static readonly UrlRoute WizchanArchiveRoute = new(SourceResourceKind.Thread,
        "wizchan.org", "/{board}/archive/res/{thread}.html", AllowTrailingSlash: false)
    { ThreadIdentifierKind = RouteIdentifierKind.Decimal };
    private const string Dobrochan = "dobrochan";
    private const string DobrochanHost = "rf.dobrochan.net";
    private static readonly string[] VichanPredecessorSites = ["lainchan", "leftypol", "sushichan", "uboachan", "wizchan"];
    private static readonly SourceDescription DobrochanDeclaration = new(
        Dobrochan, "Dobrochan Refuge", new Uri("https://rf.dobrochan.net/vichan/"),
        SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
        [
            new(SourceResourceKind.Board, DobrochanHost, "/vichan/{board}/", IsCanonical: true),
            new UrlRoute(SourceResourceKind.Thread, DobrochanHost, "/vichan/{board}/res/{thread}.html",
                IsCanonical: true, AllowTrailingSlash: false)
            { ThreadIdentifierKind = RouteIdentifierKind.Decimal, NormalizeDecimalThreadId = true }
        ],
        [new(DobrochanHost, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        new("1", []), PostOrderKind.DecimalPostId) { Maturity = SourceMaturity.Experimental };
    private const BooruAccountOperations AccountOperations =
        BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher;

    // gelbooru.com offers no automatic watcher in 1.2.0: the shipped plugin declares exactly these two operations.
    private const BooruAccountOperations GelbooruAccountOperations =
        BooruAccountOperations.Search | BooruAccountOperations.ReadPost;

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
        GelbooruAccountOperations, new Uri("https://gelbooru.com/index.php?page=account&s=options"));

    internal static bool IsKnownAddition(string pluginId, string sourceId) =>
        (pluginId, sourceId) is (Danbooru, "aibooru") or (Gelbooru, "gelbooru") or (Vichan, Dobrochan) or (Endchan, Magrathea);

    // Both Endchan adapters use its existing plugin switch. Rights and settings are scoped by source ID.
    internal static string? RequiredSiteOptIn(string pluginId, string addedSource) =>
        (pluginId, addedSource) == (Endchan, Magrathea) ? null : addedSource;

    internal static string? AddedSource(string? slot, PluginDescription previous, PluginDescription target)
    {
        if (previous.PluginId == Vichan)
            return AddedVichanSource(slot, previous, target);

        var (manifest, retainedId, addedId, retainedOrigin, addedOrigin) = previous.PluginId switch
        {
            Danbooru => ("MeowChan.Plugin.Danbooru.plugin.json", "danbooru", "aibooru",
                "https://danbooru.donmai.us/", "https://aibooru.online/"),
            Gelbooru => ("MeowChan.Plugin.Gelbooru02.plugin.json", "safebooruorg", "gelbooru",
                "https://safebooru.org/", "https://gelbooru.com/"),
            Endchan => ("MeowChan.Plugin.Endchan.plugin.json", "endchan", Magrathea,
                "https://endchan.net/", "https://magrathea.endchan.net/"),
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
            added is null || added.BaseUri.AbsoluteUri != addedOrigin) return null;

        if (previous.PluginId == Endchan)
        {
            if (!Same(MagratheaDeclaration, added with { Name = MagratheaDeclaration.Name })) return null;
            // Version 1.0.1 briefly accepted Magrathea URLs as aliases of endchan. Only those
            // routes move to the new source; the existing source keeps its own endpoints and rights.
            before = before with { Routes = before.Routes.Where(route => route.Host != MagratheaHost).ToArray() };
        }
        else if (added.Routes.Count != 0 ||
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

    private static string? AddedVichanSource(string? slot, PluginDescription previous, PluginDescription target)
    {
        // Both 1.1.3 (SDK 1.1.0) and INT-D (SDK 1.2.0) shipped these five sites.
        // Require the verified family slot, the exact new site's declaration and unchanged rights for the old sites.
        if (slot != BundledCandidateMigration.Slot(VichanManifest) || target.PluginId != Vichan ||
            previous.SdkVersion is not ("1.1.0" or "1.2.0") || target.SdkVersion != "1.2.0" ||
            previous.DeclarationStatus != PluginDeclarationStatus.Available ||
            target.DeclarationStatus != PluginDeclarationStatus.Available ||
            previous.Filters.Count != 0 || target.Filters.Count != 0 ||
            previous.Taggers is { Count: > 0 } || target.Taggers is { Count: > 0 } ||
            previous.Sources.Count != VichanPredecessorSites.Length ||
            target.Sources.Count != VichanPredecessorSites.Length + 1) return null;

        foreach (string id in VichanPredecessorSites)
        {
            SourceDescription? before = previous.Sources.FirstOrDefault(source => source.SourceId == id);
            SourceDescription? retained = target.Sources.FirstOrDefault(source => source.SourceId == id);
            if (before is null || retained is null) return null;
            // Wizchan shipped an archive page on its existing host. Accept precisely that appended route.
            if (id == "wizchan" && retained.Routes.Count == before.Routes.Count + 1 &&
                !before.Routes.Contains(WizchanArchiveRoute) && retained.Routes[^1] == WizchanArchiveRoute)
                retained = retained with { Routes = retained.Routes.Take(before.Routes.Count).ToArray() };
            if (!Same(before, retained)) return null;
        }

        SourceDescription? added = target.Sources.FirstOrDefault(source => source.SourceId == Dobrochan);
        if (added is null || !Same(DobrochanDeclaration, added with { Name = DobrochanDeclaration.Name })) return null;

        return BundledCandidateMigration.IsNonWideningDescriptionChange(previous,
            target with { SdkVersion = previous.SdkVersion, Sources = previous.Sources }) ? Dobrochan : null;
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
