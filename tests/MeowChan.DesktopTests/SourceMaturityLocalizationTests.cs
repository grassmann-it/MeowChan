using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SourceMaturityLocalizationTests : IDisposable
{
    private static readonly string[] StableNoCaveatSources =
    {
        "danbooru", "aibooru", "e621", "e926", "4chan", "8kun", "lainchan"
    };

    private static readonly string[] BetaSources =
    {
        "konachan", "yandere", "safebooruorg", "gelbooru", "derpibooru",
        "sushichan", "uboachan", "dobrochan", "zzzchan", "bbwchan", "capybarachan"
    };

    private static readonly string[] ExperimentalSources =
    {
        "2ch", "kohlchan", "leftypol", "wizchan", "endchan", "magrathea",
        "sevenchan", "eightchanmoe", "fchan", "szurubooru"
    };

    public SourceMaturityLocalizationTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public static TheoryData<string> AllTwelveLanguages()
    {
        Texts.Initialize();
        TheoryData<string> data = new();
        foreach (LanguageInfo language in Texts.Languages) data.Add(language.Code);
        return data;
    }

    [Fact]
    public void MaturityHintMappingCoversEveryBetaAndExperimentalSourceAndOmitsStableOnes()
    {
        foreach (string sourceId in StableNoCaveatSources)
            Assert.Null(SourcesCatalog.MaturityHintKey(sourceId));

        foreach (string sourceId in BetaSources.Concat(ExperimentalSources))
        {
            string? key = SourcesCatalog.MaturityHintKey(sourceId);
            Assert.Equal("sources.maturityHint." + sourceId, key);
            Assert.True(BuiltInCatalog.English.ContainsKey(key!), key);
            Assert.True(BuiltInCatalog.German.ContainsKey(key!), key);
        }

        Assert.Equal("sources.maturityHint.szurubooru", SourcesCatalog.MaturityHintKey("szurubooru.example.invalid"));
        Assert.Null(SourcesCatalog.MaturityHintKey(null));
        Assert.Null(SourcesCatalog.MaturityHintKey(""));
        Assert.Null(SourcesCatalog.MaturityHintKey("unknown-local-source"));
    }

    [Theory]
    [MemberData(nameof(AllTwelveLanguages))]
    public void MaturityTiersNotesAndShortHintsExistAndFormatInAllTwelveLanguages(string code)
    {
        Texts.SetLanguage(code);
        Assert.Equal(code, Texts.Language);

        string[] plainKeys =
        [
            "sources.maturity.stable",
            "sources.maturity.beta",
            "sources.maturity.experimental",
            "sources.maturity.unclassified",
            "sources.beta",
            "sources.experimental",
            "sources.tier.meowchanStable",
            "sources.tier.meowchanBeta",
            "sources.tier.meowchanExperimental",
            "sources.tierClassification.meowchanStable",
            "sources.tierClassification.meowchanBeta",
            "sources.tierClassification.meowchanExperimental",
            "sources.stableNote",
            "sources.betaNote",
            "sources.experimentalNote",
            "booru.original.problem.MissingIntegrityClaims",
            "plugins.detail.originalDeclaration",
            "plugins.detail.originalDescription",
            "plugins.detail.originalInformation"
        ];

        foreach (string key in plainKeys.Concat(BetaSources.Concat(ExperimentalSources).Select(id => "sources.maturityHint." + id)))
        {
            string? own = Texts.Own(key);
            Assert.False(string.IsNullOrWhiteSpace(own), code + " missing " + key);
            Assert.Equal(own, Texts.T(key));
            Assert.DoesNotContain("{0}", own!, StringComparison.Ordinal);
        }

        // Context-specific formatted hints for Plugins overview, Activation dialog and Booru pre-click checks.
        string[] formattedKeys =
        [
            "plugins.experimentalHint",
            "plugins.betaHint",
            "activation.title.beta",
            "activation.title.source",
            "activation.strictExplanation.beta",
            "activation.explanation.beta",
            "booru.original.integrityRequired",
            "booru.original.missingSize",
            "booru.original.missingMd5"
        ];

        foreach (string key in formattedKeys)
        {
            string? template = Texts.Own(key);
            Assert.False(string.IsNullOrWhiteSpace(template), code + " missing " + key);
            string rendered = Texts.T(key, "SushiChan");
            Assert.Contains("SushiChan", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", rendered, StringComparison.Ordinal);
            if (code != "en")
                Assert.NotEqual(BuiltInCatalog.English[key], template);
        }

        // Neither English nor German plugins.experimentalHint still claims "the first activation asks once".
        string expHint = Texts.T("plugins.experimentalHint", "Kohlchan");
        Assert.DoesNotContain("first activation asks once", expHint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("erste Aktivierung fragt einmal", expHint, StringComparison.OrdinalIgnoreCase);

        // Beta activation copy must not falsely label a Beta source as experimental in EN/DE.
        if (code is "en" or "de")
        {
            Assert.DoesNotContain("experimental", Texts.T("activation.title.beta", "SushiChan"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("experimentell", Texts.T("activation.title.beta", "SushiChan"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("experimental", Texts.T("activation.strictExplanation.beta", "SushiChan"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("experimentell", Texts.T("activation.strictExplanation.beta", "SushiChan"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("experimental", Texts.T("activation.explanation.beta", "BBW-Chan"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("experimentell", Texts.T("activation.explanation.beta", "BBW-Chan"), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty(Texts.Warnings);
    }

    [Theory]
    [MemberData(nameof(AllTwelveLanguages))]
    public void ExactBundledDescriptionAndInformationOverridesTranslateWithoutHidingRawDeclarations(string code)
    {
        Texts.SetLanguage(code);

        PluginDescription moebooru = new(
            "meowchan.official.moebooru", "Moebooru", "1.0.0", SdkContract.Version,
            "Experimental official Moebooru family plugin (yande.re, konachan.com): typed post search and single-post metadata with original, sample and preview media claims. Disabled until you enable it.",
            [], [], new SettingsSchema("1", []),
            [
                new InformationEntry("access", "Access and tags", InformationKind.Text,
                    "Experimental, public read-only access: no account, login or API key is used. Tags are the provider's source tags, never private tags. Ratings, scores, sizes and hashes are provider claims. Original files are acquired by MeowChan's media queue, not by this plugin."),
                new InformationEntry("instance-yandere", "yande.re", InformationKind.Text,
                    "Moebooru instance yande.re, experimental, disabled by default.", SourceId: "yandere"),
                new InformationEntry("instance-konachan", "Konachan (konachan.com)", InformationKind.Text,
                    "Moebooru instance konachan.com, experimental, disabled by default.", SourceId: "konachan")
            ]);

        Assert.True(PluginCatalog.TryDescribeKnownDescription(moebooru, exactBundledBuild: true, out string replacedDescription));
        Assert.DoesNotContain("Disabled until you enable it", replacedDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Experimental official", replacedDescription, StringComparison.OrdinalIgnoreCase);

        foreach (InformationEntry info in moebooru.Information)
        {
            Assert.True(PluginCatalog.TryDescribeKnownInformation(moebooru, info, exactBundledBuild: true, out string replacedInfo),
                code + " failed to override " + info.Key);
            Assert.DoesNotContain("disabled by default", replacedInfo, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(replacedInfo));
            if (code != "en")
                Assert.NotEqual(info.Value, replacedInfo);
        }

        // Unverified, local or modified builds must fail closed and retain their own declaration text.
        Assert.False(PluginCatalog.TryDescribeKnownDescription(moebooru, exactBundledBuild: false, out _));
        Assert.False(PluginCatalog.TryDescribeKnownInformation(moebooru, moebooru.Information[1], exactBundledBuild: false, out _));
        PluginDescription edited = moebooru with { Description = moebooru.Description + " (local fork)" };
        Assert.False(PluginCatalog.TryDescribeKnownDescription(edited, exactBundledBuild: true, out _));
        InformationEntry editedInfo = moebooru.Information[1] with { Value = "Local custom instance note." };
        Assert.False(PluginCatalog.TryDescribeKnownInformation(moebooru, editedInfo, exactBundledBuild: true, out _));

        // Technical details must keep every raw description and information entry inspectable verbatim.
        PluginCatalogEntry entry = new("candidate-moebooru", moebooru.PluginId, "candidate-moebooru", null,
            moebooru, null, null, []);
        IReadOnlyList<PluginTechnicalDetail> details = PluginTechnicalDetails.Create(entry);
        PluginTechnicalDetail original = Assert.Single(details, item => item.Key == "originalDeclaration");
        Assert.Equal(Texts.T("plugins.detail.originalDeclaration"), original.Label);
        Assert.Contains(moebooru.Description, original.Value, StringComparison.Ordinal);
        Assert.Contains("Moebooru instance yande.re, experimental, disabled by default.", original.Value, StringComparison.Ordinal);
        Assert.Contains("Moebooru instance konachan.com, experimental, disabled by default.", original.Value, StringComparison.Ordinal);

        // A missing description renders the standard unavailable sentinel rather than throwing or leaking stale rows.
        PluginCatalogEntry empty = new("empty", null, null, null, null, null, null, []);
        PluginTechnicalDetail missingOriginal = Assert.Single(PluginTechnicalDetails.Create(empty), item => item.Key == "originalDeclaration");
        Assert.Equal(Texts.T("plugins.detail.unavailable"), missingOriginal.Value);
    }

    [Theory]
    [MemberData(nameof(AllTwelveLanguages))]
    public void BundledGelbooruAndChanStatusOverridesCoverAllKnownLegacyEntries(string code)
    {
        Texts.SetLanguage(code);

        PluginDescription gelbooru02 = new(
            "meowchan.official.gelbooru02", "Gelbooru 0.2 family", "1.1.0", SdkContract.Version,
            "Official sources for Safebooru.org and Gelbooru.com, with DAPI post search, single posts and media claims. Experimental: the DAPI omits file size and tag categories.",
            [], [], new SettingsSchema("1", []),
            [
                new InformationEntry("safebooruorg.scope", "Safebooru (safebooru.org): content and defaults", InformationKind.Text,
                    "MeowChan checks the provider's rating before showing posts or requesting media. A new source of this plugin starts disabled until you enable it.",
                    SourceId: "safebooruorg"),
                new InformationEntry("gelbooru.scope", "Gelbooru (gelbooru.com): content and defaults", InformationKind.Text,
                    "Gelbooru has mixed ratings. Use Settings → Sources / Accounts to approve account use for search and single posts. Automatic watchers are not available for this source in 1.2.0. A new source of this plugin starts disabled until you enable it.",
                    SourceId: "gelbooru")
            ]);

        Assert.True(PluginCatalog.TryDescribeKnownDescription(gelbooru02, exactBundledBuild: true, out string gelDesc));
        Assert.DoesNotContain("Official sources", gelDesc, StringComparison.OrdinalIgnoreCase);
        Assert.True(PluginCatalog.TryDescribeKnownInformation(gelbooru02, gelbooru02.Information[0], exactBundledBuild: true, out string safeScope));
        Assert.DoesNotContain("starts disabled until you enable it", safeScope, StringComparison.OrdinalIgnoreCase);
        Assert.True(PluginCatalog.TryDescribeKnownInformation(gelbooru02, gelbooru02.Information[1], exactBundledBuild: true, out string gelScope));
        Assert.False(string.IsNullOrWhiteSpace(gelScope));

        (string PluginId, string RawStatus, bool ExpectBeta)[] chanStatuses =
        [
            ("meowchan.source.bbwchan", "MeowChan · experimental; the .link host is the only configured host.", true),
            ("meowchan.source.capybarachan", "MeowChan · experimental; the board menu is not treated as an automatic webring.", true),
            ("meowchan.source.sevenchan", "MeowChan · experimental; HTML contract and current availability are not a stability promise.", false),
            ("meowchan.source.eightchanmoe", "MeowChan · experimental · not live-verified; live JSON is currently challenge-gated.", false),
            ("meowchan.source.fchan", "MeowChan · experimental; HTTP-only source.", false)
        ];

        (string PluginId, string RawDescription)[] booruDescriptions =
        [
            ("meowchan.official.danbooru",
                "Official Danbooru and AIBooru sources: typed post search and single-post metadata with original, sample and preview media claims."),
            ("meowchan.official.e621",
                "Official e621 and e926 source: typed post search and single-post metadata with original, sample and preview media claims."),
            ("meowchan.official.philomena",
                "Official read-only source for Derpibooru.")
        ];

        foreach (var (pluginId, rawDescription) in booruDescriptions)
        {
            PluginDescription plugin = new(pluginId, pluginId, "1.0.0", SdkContract.Version, rawDescription, [], [], new SettingsSchema("1", []), []);
            Assert.True(PluginCatalog.TryDescribeKnownDescription(plugin, exactBundledBuild: true, out string localized),
                code + " missing description override for " + pluginId);
            Assert.DoesNotContain("Official ", localized, StringComparison.OrdinalIgnoreCase);
            Assert.False(PluginCatalog.TryDescribeKnownDescription(plugin, exactBundledBuild: false, out _));
        }

        foreach (var (pluginId, rawStatus, expectBeta) in chanStatuses)
        {
            InformationEntry entry = new("maturity", "Status", InformationKind.Text, rawStatus);
            PluginDescription plugin = new(pluginId, pluginId, "1.0.0", SdkContract.Version, "Description", [], [], new SettingsSchema("1", []), [entry]);
            Assert.True(PluginCatalog.TryDescribeKnownInformation(plugin, entry, exactBundledBuild: true, out string localized),
                code + " missing override for " + pluginId);
            Assert.False(string.IsNullOrWhiteSpace(localized));
            if (expectBeta)
            {
                Assert.Contains(Texts.T("sources.tier.meowchanBeta"), localized, StringComparison.Ordinal);
                Assert.DoesNotContain("experimental", localized, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                Assert.Contains(Texts.T("sources.tier.meowchanExperimental"), localized, StringComparison.Ordinal);
            }
        }
    }
}
