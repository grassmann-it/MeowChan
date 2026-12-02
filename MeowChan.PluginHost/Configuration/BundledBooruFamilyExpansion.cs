using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration;

/// <summary>Known additive transitions of shipped families, not general source-identity migration.</summary>
internal static class BundledBooruFamilyExpansion
{
    private const string Danbooru = "meowchan.official.danbooru";
    private const string Gelbooru = "meowchan.official.gelbooru02";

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
            added.Settings.Fields.Count != 0 || !KnownAddedDestination(added)) return null;

        // The released SDK 1.1 Danbooru had no account descriptor. The only permitted retained
        // source delta is the shipped optional descriptor: it is not an account or watcher grant.
        if (previous.PluginId == Danbooru && previous.SdkVersion == "1.1.0" && target.SdkVersion == "1.2.0" &&
            before.Account is null && retained.Account is { } account && Same(account, new BooruAccountDescriptor(
                BooruAccountAccess.Optional, BooruAccountScheme.Basic,
                [new("login", BooruAccountFieldKind.LoginName, "Username", true),
                 new("api-key", BooruAccountFieldKind.ApiKey, "API key", true)],
                BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
                new Uri("https://danbooru.donmai.us/profile"))))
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

    private static bool KnownAddedDestination(SourceDescription source)
    {
        const HttpHostPurpose media = HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia;
        bool ai = source.SourceId == "aibooru";
        HttpHostDeclaration[] expected = ai
            ? [new("aibooru.online", HttpHostPurpose.Metadata), new("cdn.aibooru.download", media)]
            : [new("gelbooru.com", HttpHostPurpose.Metadata), new("img3.gelbooru.com", media),
                new("img4.gelbooru.com", media), new("simg3.gelbooru.com", media), new("video-cdn1.gelbooru.com", media)];
        return source.HttpHosts.Count == expected.Length && expected.All(source.HttpHosts.Contains) &&
            source.Account is { } account && (ai
                ? (account.Access, account.Scheme) == (BooruAccountAccess.Optional, BooruAccountScheme.Basic)
                : (account.Access, account.Scheme) == (BooruAccountAccess.Required, BooruAccountScheme.Query));
    }

    private static bool Same<T>(T before, T after) =>
        SdkJson.Serialize(before).AsSpan().SequenceEqual(SdkJson.Serialize(after));
}
