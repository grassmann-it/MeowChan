using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BundledSourceWordingEvidenceTests : IDisposable
{
    private const string ExactTier = "MeowChan · experimental";
    private static readonly XNamespace AvaloniaNamespace = "https://github.com/avaloniaui";

    public BundledSourceWordingEvidenceTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    public static TheoryData<string, string, string> BundledExperimentalChanSources => new()
    {
        { "meowchan.source.2ch", "MeowChan.Plugin.Dvach", "2ch" },
        { "meowchan.source.kohlchan", "MeowChan.Plugin.Kohlchan", "kohlchan" },
        { "meowchan.source.vichan", "MeowChan.Plugin.VichanFamily", "leftypol" },
        { "meowchan.source.vichan", "MeowChan.Plugin.VichanFamily", "wizchan" },
        { "meowchan.source.endchan", "MeowChan.Plugin.Endchan", "endchan" },
        { "meowchan.source.endchan", "MeowChan.Plugin.Endchan", "magrathea" },
        { "meowchan.source.sevenchan", "MeowChan.Plugin.SevenChan", "sevenchan" },
        { "meowchan.source.eightchanmoe", "MeowChan.Plugin.EightchanMoe", "eightchanmoe" },
        { "meowchan.source.experimentalimageboards", "MeowChan.Plugin.ExperimentalImageboards", "kissu" },
        { "meowchan.source.experimentalimageboards", "MeowChan.Plugin.ExperimentalImageboards", "tvchan" },
        { "meowchan.source.fchan", "MeowChan.Plugin.Fchan", "fchan" }
    };

    [Theory]
    [MemberData(nameof(BundledExperimentalChanSources))]
    public void ActualBundledExperimentalChanDescriptionsRenderTheExactMeowChanExperimentalTier(
        string pluginId, string assemblyName, string sourceId)
    {
        PluginDescription description = DeliveredDescription(pluginId, assemblyName);
        DeliveredBundleIdentity delivered = RequireDeliveredBundle(pluginId);
        SourceWordingClassification classification = Assert.Single(
            SourceWordingEvidence.DisplayClassifications(description, delivered.ExecutionRevision,
                delivered.CandidateId, delivered.ManifestPath),
            item => item.SourceId == sourceId);

        Assert.Equal(SourceWordingMaintenance.MeowChan, classification.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, classification.Maturity);
        Assert.Null(classification.MaturityHintKey);
        Assert.Equal(ExactTier, SourceWording.DescribeLabels(classification));
        string details = SourceWording.Describe(classification);
        Assert.Contains(ExactTier, details, StringComparison.Ordinal);
        Assert.Contains("not website-operator approval", details, StringComparison.Ordinal);
        Assert.DoesNotContain("Third-party", SourceWording.DescribeLabels(classification), StringComparison.Ordinal);
        Assert.DoesNotContain("Maintenance unverified", SourceWording.DescribeLabels(classification), StringComparison.Ordinal);
    }

    [Fact]
    public void AllDeliveredBundledSourcePluginsMatchAuditedTiersHintsAndPresentationFlags()
    {
        (string PluginId, string AssemblyName, bool ExpectBeta, bool ExpectExperimental,
            (string SourceId, SourceWordingMaturity Maturity, string? HintKey)[] Sources)[] expected =
        [
            ("meowchan.official.danbooru", "MeowChan.Plugin.Danbooru", false, false,
                [("danbooru", SourceWordingMaturity.Stable, null), ("aibooru", SourceWordingMaturity.Stable, null)]),
            ("meowchan.official.e621", "MeowChan.Plugin.E621", false, false,
                [("e621", SourceWordingMaturity.Stable, null), ("e926", SourceWordingMaturity.Stable, null)]),
            ("meowchan.official.moebooru", "MeowChan.Plugin.Moebooru", true, false,
                [("konachan", SourceWordingMaturity.Beta, "sources.maturityHint.konachan"),
                 ("yandere", SourceWordingMaturity.Beta, "sources.maturityHint.yandere")]),
            ("meowchan.official.gelbooru02", "MeowChan.Plugin.Gelbooru02", true, false,
                [("safebooruorg", SourceWordingMaturity.Beta, "sources.maturityHint.safebooruorg"),
                 ("gelbooru", SourceWordingMaturity.Beta, "sources.maturityHint.gelbooru")]),
            ("meowchan.official.philomena", "MeowChan.Plugin.Philomena", true, false,
                [("derpibooru", SourceWordingMaturity.Beta, "sources.maturityHint.derpibooru")]),
            ("meowchan.official.4chan", "MeowChan.Plugin.FourChan", false, false,
                [("4chan", SourceWordingMaturity.Unclassified, null)]),
            ("meowchan.official.8kun", "MeowChan.Plugin.EightKun", false, false,
                [("8kun", SourceWordingMaturity.Unclassified, null)]),
            ("meowchan.source.vichan", "MeowChan.Plugin.VichanFamily", true, true,
                [("lainchan", SourceWordingMaturity.Unclassified, null),
                 ("leftypol", SourceWordingMaturity.Experimental, null),
                 ("sushichan", SourceWordingMaturity.Beta, "sources.maturityHint.sushichan"),
                 ("uboachan", SourceWordingMaturity.Beta, "sources.maturityHint.uboachan"),
                 ("wizchan", SourceWordingMaturity.Experimental, null),
                 ("dobrochan", SourceWordingMaturity.Beta, "sources.maturityHint.dobrochan")]),
            ("meowchan.source.experimentalimageboards", "MeowChan.Plugin.ExperimentalImageboards", false, true,
                ChanSourceFamilies.NewProfileOnlySources.Select(id => (id, SourceWordingMaturity.Experimental, (string?)null)).ToArray()),
            ("meowchan.source.jschan", "MeowChan.Plugin.JschanFamily", true, false,
                [("zzzchan", SourceWordingMaturity.Beta, "sources.maturityHint.zzzchan")]),
            ("meowchan.source.2ch", "MeowChan.Plugin.Dvach", false, true,
                [("2ch", SourceWordingMaturity.Experimental, null)]),
            ("meowchan.source.kohlchan", "MeowChan.Plugin.Kohlchan", false, true,
                [("kohlchan", SourceWordingMaturity.Experimental, null)]),
            ("meowchan.source.endchan", "MeowChan.Plugin.Endchan", false, true,
                [("endchan", SourceWordingMaturity.Experimental, null),
                 ("magrathea", SourceWordingMaturity.Experimental, null)]),
            ("meowchan.source.sevenchan", "MeowChan.Plugin.SevenChan", false, true,
                [("sevenchan", SourceWordingMaturity.Experimental, null)]),
            ("meowchan.source.bbwchan", "MeowChan.Plugin.BbwChan", true, false,
                [("bbwchan", SourceWordingMaturity.Beta, "sources.maturityHint.bbwchan")]),
            ("meowchan.source.eightchanmoe", "MeowChan.Plugin.EightchanMoe", false, true,
                [("eightchanmoe", SourceWordingMaturity.Experimental, null)]),
            ("meowchan.source.fchan", "MeowChan.Plugin.Fchan", false, true,
                [("fchan", SourceWordingMaturity.Experimental, null)]),
            ("meowchan.source.capybarachan", "MeowChan.Plugin.CapybaraChan", true, false,
                [("capybarachan", SourceWordingMaturity.Beta, "sources.maturityHint.capybarachan")])
        ];

        int total = 0, stable = 0, unclassified = 0, beta = 0, experimental = 0;
        foreach (var item in expected)
        {
            PluginDescription description = DeliveredDescription(item.PluginId, item.AssemblyName);
            DeliveredBundleIdentity delivered = RequireDeliveredBundle(item.PluginId);
            PluginEntryPresentation presentation = PluginEntryPresentation.Create(DeliveredEntry(description, delivered));

            Assert.Equal(item.ExpectBeta, presentation.HasBetaSources);
            Assert.Equal(item.ExpectExperimental, presentation.HasExperimentalSources);
            Assert.Equal(item.Sources.Length, presentation.SourceClassifications.Count);

            foreach (var (sourceId, expectedMaturity, expectedHintKey) in item.Sources)
            {
                SourceWordingClassification actual = Assert.Single(
                    presentation.SourceClassifications, entry => entry.SourceId == sourceId);
                Assert.Equal(SourceWordingMaintenance.MeowChan, actual.Maintenance);
                Assert.Equal(expectedMaturity, actual.Maturity);
                Assert.Equal(expectedHintKey, actual.MaturityHintKey);
                total++;

                switch (expectedMaturity)
                {
                    case SourceWordingMaturity.Stable:
                        stable++;
                        Assert.Equal(string.Empty, SourceWording.RowStatusText(actual));
                        Assert.Equal(string.Empty, SourceWording.DetailNote(actual));
                        Assert.DoesNotContain(SourceWording.Badges(actual, isActive: true, isBuiltIn: false), badge => badge.Deviates);
                        break;
                    case SourceWordingMaturity.Unclassified:
                        unclassified++;
                        Assert.Equal(string.Empty, SourceWording.RowStatusText(actual));
                        Assert.Equal(string.Empty, SourceWording.DetailNote(actual));
                        Assert.Equal("Type: Plugin · Maintenance: MeowChan · Status: Active",
                            SourceWording.DescribeMeta(SourceWording.Badges(actual, isActive: true, isBuiltIn: false)));
                        break;
                    case SourceWordingMaturity.Beta:
                        beta++;
                        Assert.Equal(SourceWording.MaturityText(SourceWordingMaturity.Beta), SourceWording.RowStatusText(actual));
                        string betaNote = SourceWording.DetailNote(actual);
                        Assert.NotEmpty(betaNote);
                        Assert.DoesNotContain(expectedHintKey!, betaNote, StringComparison.Ordinal);
                        Assert.Contains(SourceWording.ResolveText("sources.betaNote"), betaNote, StringComparison.Ordinal);
                        Assert.Contains(SourceWording.ResolveText(expectedHintKey!), betaNote, StringComparison.Ordinal);
                        break;
                    case SourceWordingMaturity.Experimental:
                        experimental++;
                        Assert.Equal(Texts.T("sources.maturity.experimental"), SourceWording.RowStatusText(actual));
                        Assert.Equal(Texts.T("sources.experimentalNote"), SourceWording.DetailNote(actual));
                        break;
                }
            }
        }

        Assert.Equal(57, total);
        Assert.Equal(4, stable);
        Assert.Equal(3, unclassified);
        Assert.Equal(11, beta);
        Assert.Equal(39, experimental);
    }

    [Theory]
    [InlineData("meowchan.official.danbooru", "MeowChan.Plugin.Danbooru", "danbooru", true)]
    [InlineData("meowchan.official.moebooru", "MeowChan.Plugin.Moebooru", "konachan", true)]
    [InlineData("meowchan.official.philomena", "MeowChan.Plugin.Philomena", "derpibooru", false)]
    [InlineData("meowchan.source.vichan", "MeowChan.Plugin.VichanFamily", "sushichan", true)]
    [InlineData("meowchan.source.vichan", "MeowChan.Plugin.VichanFamily", "lainchan", false)]
    [InlineData("meowchan.source.bbwchan", "MeowChan.Plugin.BbwChan", "bbwchan", true)]
    [InlineData("meowchan.source.sevenchan", "MeowChan.Plugin.SevenChan", "sevenchan", true)]
    public void StaleOrUnknownRevisionFallsBackToRawSelfDeclaration(
        string pluginId, string assemblyName, string sourceId, bool rawExperimental)
    {
        PluginDescription description = DeliveredDescription(pluginId, assemblyName);
        SourceWordingClassification classification = Assert.Single(
            SourceWordingEvidence.DisplayClassifications(description, "stale-execution"),
            item => item.SourceId == sourceId);

        Assert.Equal(SourceWordingMaintenance.Unknown, classification.Maintenance);
        Assert.Equal(rawExperimental ? SourceWordingMaturity.Experimental : SourceWordingMaturity.Unclassified,
            classification.Maturity);
        Assert.Null(classification.MaturityHintKey);
    }

    [Fact]
    public void ChangedDescriptionLocalCopyLastGoodAbsentAndAmbiguousCandidatesFailClosed()
    {
        PluginDescription danbooru = DeliveredDescription("meowchan.official.danbooru", "MeowChan.Plugin.Danbooru");
        DeliveredBundleIdentity danbooruBundle = RequireDeliveredBundle("meowchan.official.danbooru");
        PluginDescription sevenchan = DeliveredDescription("meowchan.source.sevenchan", "MeowChan.Plugin.SevenChan");
        DeliveredBundleIdentity sevenchanBundle = RequireDeliveredBundle("meowchan.source.sevenchan");
        PluginDescription moebooru = DeliveredDescription("meowchan.official.moebooru", "MeowChan.Plugin.Moebooru");
        DeliveredBundleIdentity moebooruBundle = RequireDeliveredBundle("meowchan.official.moebooru");

        // 1. Changed description cannot inherit Stable or MeowChan even with the delivered revision and path.
        PluginDescription changedDanbooru = danbooru with { Description = "Locally changed description." };
        SourceWordingClassification changedDanbooruRow = Assert.Single(
            SourceWordingEvidence.DisplayClassifications(changedDanbooru, danbooruBundle.ExecutionRevision,
                danbooruBundle.CandidateId, danbooruBundle.ManifestPath),
            item => item.SourceId == "danbooru");
        Assert.Equal(SourceWordingMaintenance.Unknown, changedDanbooruRow.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, changedDanbooruRow.Maturity);
        Assert.Null(changedDanbooruRow.MaturityHintKey);

        PluginDescription changedSevenchan = sevenchan with { Description = "Locally changed description." };
        SourceWordingClassification changedSevenchanRow = Assert.Single(
            SourceWordingEvidence.DisplayClassifications(changedSevenchan, sevenchanBundle.ExecutionRevision,
                sevenchanBundle.CandidateId, sevenchanBundle.ManifestPath));
        Assert.Equal(SourceWordingMaintenance.Unknown, changedSevenchanRow.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, changedSevenchanRow.Maturity);
        Assert.NotEqual(ExactTier, SourceWording.DescribeLabels(changedSevenchanRow));

        // 2. Local copy outside the shipped slot fails closed even with identical bytes and revision.
        PluginCatalogEntry localDanbooru = CustomEntry(danbooru, danbooruBundle.ExecutionRevision,
            danbooruBundle.AssemblySha256, "local-candidate-id", "/local/profile/plugins/MeowChan.Plugin.Danbooru.plugin.json",
            enabled: true, active: true);
        PluginEntryPresentation localPresentation = PluginEntryPresentation.Create(localDanbooru);
        Assert.All(localPresentation.SourceClassifications, item =>
        {
            Assert.Equal(SourceWordingMaintenance.Unknown, item.Maintenance);
            Assert.Equal(SourceWordingMaturity.Experimental, item.Maturity);
        });
        SourceListRow localRow = Assert.Single(
            SourceListRows.Merge([], [localDanbooru], (_, _) => true),
            row => row.Id == "danbooru");
        Assert.Equal(SourceWordingMaintenance.Unknown, localRow.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, localRow.Classification.Maturity);

        // 3. LastGood fallback never inherits a delivered seal.
        PluginArtifact deliveredArtifact = new("compile-danbooru", danbooruBundle.ExecutionRevision,
            "/fixture/danbooru.dll", danbooruBundle.AssemblySha256, "sdk-hash", "compiler-hash", []);
        PluginReleaseSnapshot lastGood = new(danbooruBundle.CandidateId, deliveredArtifact, danbooru,
            new("lastgood-config", new("1", []), new Dictionary<string, SettingsSnapshot>()));
        PluginActivationSnapshot lastGoodActivation = new(danbooru.PluginId, false, 1, null,
            Active: null, Pending: null, LastGood: lastGood, Pinned: null, [], null);
        PluginCatalogEntry lastGoodEntry = new("lastgood-danbooru", danbooru.PluginId, null, null,
            danbooru, lastGoodActivation, null, []);
        PluginEntryPresentation lastGoodPresentation = PluginEntryPresentation.Create(lastGoodEntry);
        Assert.Equal(PluginDescriptionOrigin.LastGoodFallback, lastGoodPresentation.DescriptionOrigin);
        Assert.All(lastGoodPresentation.SourceClassifications, item =>
        {
            Assert.Equal(SourceWordingMaintenance.Unknown, item.Maintenance);
            Assert.Equal(SourceWordingMaturity.Experimental, item.Maturity);
        });

        // 4. Absent or problematic disabled candidates never inherit a delivered seal.
        PluginCatalogEntry absentMoebooru = DeliveredEntry(moebooru, moebooruBundle, enabled: false, active: false, isPresent: false);
        PluginEntryPresentation absentPresentation = PluginEntryPresentation.Create(absentMoebooru);
        Assert.All(absentPresentation.SourceClassifications, item =>
        {
            Assert.Equal(SourceWordingMaintenance.Unknown, item.Maintenance);
            Assert.Equal(SourceWordingMaturity.Experimental, item.Maturity);
            Assert.Null(item.MaturityHintKey);
        });
        SourceListRow absentRow = Assert.Single(
            SourceListRows.Merge([], [absentMoebooru]),
            row => row.Id == "konachan");
        Assert.Equal(SourceWordingMaintenance.Unknown, absentRow.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, absentRow.Classification.Maturity);
        Assert.Null(absentRow.Classification.MaturityHintKey);

        PluginCatalogEntry brokenMoebooru = DeliveredEntry(moebooru, moebooruBundle, enabled: false, active: false, problem: "Build failed.");
        PluginEntryPresentation brokenPresentation = PluginEntryPresentation.Create(brokenMoebooru);
        Assert.All(brokenPresentation.SourceClassifications, item =>
        {
            Assert.Equal(SourceWordingMaintenance.Unknown, item.Maintenance);
            Assert.Equal(SourceWordingMaturity.Experimental, item.Maturity);
            Assert.Null(item.MaturityHintKey);
        });
        SourceListRow brokenRow = Assert.Single(
            SourceListRows.Merge([], [brokenMoebooru]),
            row => row.Id == "konachan");
        Assert.Equal(SourceWordingMaintenance.Unknown, brokenRow.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, brokenRow.Classification.Maturity);

        // 5. Ambiguous source declarations across two plugins fail closed without evidence.
        PluginCatalogEntry deliveredDanbooru = DeliveredEntry(danbooru, danbooruBundle);
        SourceDescription rivalSource = Source("danbooru", "Danbooru Rival", SourceMaturity.Experimental);
        PluginDescription rivalDescription = new("vendor.rival.danbooru", "Rival Danbooru", "1.0.0",
            SdkContract.Version, "Rival fixture.", [rivalSource], [], new("1", []), []);
        PluginCatalogEntry rivalEntry = CustomEntry(rivalDescription, "rival-execution", new string('b', 64),
            "rival-candidate", "/local/rival.cs", enabled: true, active: true);
        SourceListRow ambiguousRow = Assert.Single(
            SourceListRows.Merge([], [deliveredDanbooru, rivalEntry], (_, _) => true),
            row => row.Id == "danbooru");
        Assert.True(ambiguousRow.Ambiguous);
        Assert.Null(ambiguousRow.Plugin);
        Assert.Equal(SourceWordingMaintenance.Unknown, ambiguousRow.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, ambiguousRow.Classification.Maturity);
    }

    [Fact]
    public void MixedVichanFamilyProjectsDistinctPerSourceTiersInPluginAndSourcesViews()
    {
        PluginDescription vichan = DeliveredDescription("meowchan.source.vichan", "MeowChan.Plugin.VichanFamily");
        DeliveredBundleIdentity delivered = RequireDeliveredBundle("meowchan.source.vichan");
        PluginCatalogEntry entry = DeliveredEntry(vichan, delivered);

        PluginEntryPresentation presentation = PluginEntryPresentation.Create(entry);
        Assert.True(presentation.HasBetaSources);
        Assert.True(presentation.HasExperimentalSources);
        Assert.Equal(Texts.T("sources.maturity.experimental"), SourceWording.PluginRowStatusText(presentation.SourceClassifications));
        IReadOnlyList<string> hints = SourceWording.PluginDetailHints(presentation.SourceClassifications);
        Assert.Contains(SourceWording.ResolveText("plugins.betaHint", "SushiChan, Uboachan, Dobrochan Refuge"), hints);
        Assert.Contains(Texts.T("plugins.experimentalHint", "Leftypol, Wizchan"), hints);

        SourceDescription lainchan = Assert.Single(vichan.Sources, source => source.SourceId == "lainchan");
        SourceWordingClassification lainchanClassification = SourceWordingEvidence.Classify(
            vichan, lainchan, delivered.ExecutionRevision, delivered.CandidateId, delivered.ManifestPath);
        DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
        SourceMediaIntegrityPolicyView lainchanPolicy = new(
            new("profile", vichan.PluginId, lainchan.SourceId, false, 0), false, true, lainchan.Maturity, lainchanClassification);
        SourceRow registeredLainchan = Assert.Single(SourcesSnapshot.From([Provider(lainchan)], view, [lainchanPolicy]));

        IReadOnlyList<SourceListRow> merged = SourceListRows.Merge([registeredLainchan], [entry]);
        Assert.Equal(6, merged.Count);
        Assert.Equal("lainchan", merged[0].Id);
        Assert.True(merged[0].IsActive);
        Assert.Equal(SourceWordingMaturity.Unclassified, merged[0].Classification!.Maturity);
        Assert.Equal(string.Empty, SourceWording.RowStatusText(merged[0].Classification));

        // Inactive Beta sources rank ahead of inactive Experimental sources.
        Assert.Equal(["dobrochan", "sushichan", "uboachan"], merged.Skip(1).Take(3).Select(row => row.Id));
        Assert.All(merged.Skip(1).Take(3), row =>
        {
            Assert.False(row.IsActive);
            Assert.Equal(SourceWordingMaintenance.MeowChan, row.Classification!.Maintenance);
            Assert.Equal(SourceWordingMaturity.Beta, row.Classification.Maturity);
            Assert.Equal("sources.maturityHint." + row.Id, row.Classification.MaturityHintKey);
        });
        Assert.Equal(["leftypol", "wizchan"], merged.Skip(4).Select(row => row.Id));
        Assert.All(merged.Skip(4), row =>
        {
            Assert.False(row.IsActive);
            Assert.Equal(SourceWordingMaintenance.MeowChan, row.Classification!.Maintenance);
            Assert.Equal(SourceWordingMaturity.Experimental, row.Classification.Maturity);
            Assert.Null(row.Classification.MaturityHintKey);
        });
    }

    [Fact]
    public void BooruRowsWithoutAnyRegisteredChanCarryAuditedTiersAndRankStableBeforeBeta()
    {
        PluginCatalogEntry[] booruEntries =
        [
            DeliveredEntry("meowchan.official.danbooru", "MeowChan.Plugin.Danbooru"),
            DeliveredEntry("meowchan.official.e621", "MeowChan.Plugin.E621"),
            DeliveredEntry("meowchan.official.moebooru", "MeowChan.Plugin.Moebooru"),
            DeliveredEntry("meowchan.official.gelbooru02", "MeowChan.Plugin.Gelbooru02"),
            DeliveredEntry("meowchan.official.philomena", "MeowChan.Plugin.Philomena")
        ];

        // Gelbooru.com stays inactive (default) while the other Booru sources are active.
        IReadOnlyList<SourceListRow> rows = SourceListRows.Merge([], booruEntries,
            (_, sourceId) => sourceId != "gelbooru");

        Assert.Equal(9, rows.Count);
        Assert.Equal(
            ["aibooru", "danbooru", "e621", "e926", "derpibooru", "konachan", "safebooruorg", "yandere", "gelbooru"],
            rows.Select(row => row.Id));

        foreach (SourceListRow row in rows.Take(4))
        {
            Assert.True(row.IsActive);
            Assert.True(row.IsBooruOnly);
            Assert.Equal(SourceWordingMaintenance.MeowChan, row.Classification!.Maintenance);
            Assert.Equal(SourceWordingMaturity.Stable, row.Classification.Maturity);
            Assert.Null(row.Classification.MaturityHintKey);
            Assert.Equal(string.Empty, SourceWording.RowStatusText(row.Classification));
            Assert.Equal(string.Empty, SourceWording.DetailNote(row.Classification));
            Assert.DoesNotContain(row.Badges, badge => badge.Deviates);
        }

        foreach (SourceListRow row in rows.Skip(4).Take(4))
        {
            Assert.True(row.IsActive);
            Assert.Equal(SourceWordingMaintenance.MeowChan, row.Classification!.Maintenance);
            Assert.Equal(SourceWordingMaturity.Beta, row.Classification.Maturity);
            Assert.Equal("sources.maturityHint." + row.Id, row.Classification.MaturityHintKey);
        }

        SourceListRow gelbooru = rows[^1];
        Assert.Equal("gelbooru", gelbooru.Id);
        Assert.False(gelbooru.IsActive);
        Assert.Equal(SourceWordingMaintenance.MeowChan, gelbooru.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Beta, gelbooru.Classification.Maturity);
        Assert.Equal("sources.maturityHint.gelbooru", gelbooru.Classification.MaturityHintKey);
    }

    [Fact]
    public void DisabledBundledSourcesPreserveAuditedTiersWithoutActivating()
    {
        PluginCatalogEntry disabledDanbooru = DeliveredEntry("meowchan.official.danbooru", "MeowChan.Plugin.Danbooru", enabled: false, active: false);
        PluginCatalogEntry disabledGelbooru = DeliveredEntry("meowchan.official.gelbooru02", "MeowChan.Plugin.Gelbooru02", enabled: false, active: false);
        PluginCatalogEntry disabledBbwchan = DeliveredEntry("meowchan.source.bbwchan", "MeowChan.Plugin.BbwChan", enabled: false, active: false);
        PluginCatalogEntry disabledVichan = DeliveredEntry("meowchan.source.vichan", "MeowChan.Plugin.VichanFamily", enabled: false, active: false);
        PluginCatalogEntry disabledSevenchan = DeliveredEntry("meowchan.source.sevenchan", "MeowChan.Plugin.SevenChan", enabled: false, active: false);

        PluginEntryPresentation danbooruPresentation = PluginEntryPresentation.Create(disabledDanbooru);
        Assert.Equal(PluginAvailability.Disabled, danbooruPresentation.Availability);
        Assert.False(danbooruPresentation.HasBetaSources);
        Assert.False(danbooruPresentation.HasExperimentalSources);
        Assert.All(danbooruPresentation.SourceClassifications, item =>
        {
            Assert.Equal(SourceWordingMaintenance.MeowChan, item.Maintenance);
            Assert.Equal(SourceWordingMaturity.Stable, item.Maturity);
        });

        PluginEntryPresentation bbwchanPresentation = PluginEntryPresentation.Create(disabledBbwchan);
        Assert.Equal(PluginAvailability.Disabled, bbwchanPresentation.Availability);
        Assert.True(bbwchanPresentation.HasBetaSources);
        Assert.False(bbwchanPresentation.HasExperimentalSources);

        IReadOnlyList<SourceListRow> merged = SourceListRows.Merge([],
            [disabledDanbooru, disabledGelbooru, disabledBbwchan, disabledVichan, disabledSevenchan],
            (_, _) => true);

        Assert.All(merged, row => Assert.False(row.IsActive));
        Assert.Equal(SourceWordingMaturity.Stable, merged.Single(row => row.Id == "danbooru").Classification!.Maturity);
        Assert.Equal(SourceWordingMaturity.Stable, merged.Single(row => row.Id == "aibooru").Classification!.Maturity);
        Assert.Equal(SourceWordingMaturity.Beta, merged.Single(row => row.Id == "gelbooru").Classification!.Maturity);
        Assert.Equal("sources.maturityHint.gelbooru", merged.Single(row => row.Id == "gelbooru").Classification!.MaturityHintKey);
        Assert.Equal(SourceWordingMaturity.Beta, merged.Single(row => row.Id == "safebooruorg").Classification!.Maturity);
        Assert.Equal(SourceWordingMaturity.Beta, merged.Single(row => row.Id == "bbwchan").Classification!.Maturity);
        Assert.Equal("sources.maturityHint.bbwchan", merged.Single(row => row.Id == "bbwchan").Classification!.MaturityHintKey);
        Assert.Equal(SourceWordingMaturity.Unclassified, merged.Single(row => row.Id == "lainchan").Classification!.Maturity);
        Assert.Equal(SourceWordingMaturity.Beta, merged.Single(row => row.Id == "sushichan").Classification!.Maturity);
        Assert.Equal(SourceWordingMaturity.Experimental, merged.Single(row => row.Id == "leftypol").Classification!.Maturity);
        Assert.Equal(SourceWordingMaturity.Experimental, merged.Single(row => row.Id == "sevenchan").Classification!.Maturity);
    }

    [Fact]
    public void SourcesProjectionUsesHostClassificationAndRetainsGenericExperimentalFallback()
    {
        PluginDescription sevenchanDescription = DeliveredDescription("meowchan.source.sevenchan", "MeowChan.Plugin.SevenChan");
        DeliveredBundleIdentity sevenchanDelivered = RequireDeliveredBundle("meowchan.source.sevenchan");
        SourceDescription sevenchanSource = Assert.Single(sevenchanDescription.Sources);
        PluginDescription bbwchanDescription = DeliveredDescription("meowchan.source.bbwchan", "MeowChan.Plugin.BbwChan");
        DeliveredBundleIdentity bbwchanDelivered = RequireDeliveredBundle("meowchan.source.bbwchan");
        SourceDescription bbwchanSource = Assert.Single(bbwchanDescription.Sources);
        SourceDescription other = Source("fixture.other", "Other", SourceMaturity.Experimental);

        SourceWordingClassification sevenchanClassification = SourceWordingEvidence.Classify(
            sevenchanDescription, sevenchanSource, sevenchanDelivered.ExecutionRevision);
        SourceWordingClassification bbwchanClassification = SourceWordingEvidence.Classify(
            bbwchanDescription, bbwchanSource, bbwchanDelivered.ExecutionRevision);
        SourceMediaIntegrityPolicyView sevenchanPolicy = Policy(
            sevenchanDescription.PluginId, sevenchanSource.SourceId, sevenchanClassification, sevenchanSource.Maturity);
        SourceMediaIntegrityPolicyView bbwchanPolicy = Policy(
            bbwchanDescription.PluginId, bbwchanSource.SourceId, bbwchanClassification, bbwchanSource.Maturity);
        SourceMediaIntegrityPolicyView otherPolicy = Policy("fixture.owner", other.SourceId, null, other.Maturity);
        DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);

        SourceRow sevenchanRow = Assert.Single(SourcesSnapshot.From([Provider(sevenchanSource)], view, [sevenchanPolicy]));
        SourceRow bbwchanRow = Assert.Single(SourcesSnapshot.From([Provider(bbwchanSource)], view, [bbwchanPolicy]));
        SourceRow otherRow = Assert.Single(SourcesSnapshot.From([Provider(other)], view, [otherPolicy]));

        Assert.Equal(ExactTier, SourceWording.DescribeLabels(sevenchanRow.Classification!));
        Assert.Equal(SourceWordingMaintenance.MeowChan, bbwchanRow.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Beta, bbwchanRow.Classification.Maturity);
        Assert.Equal("sources.maturityHint.bbwchan", bbwchanRow.Classification.MaturityHintKey);
        Assert.Equal(SourceWordingMaintenance.Unknown, otherRow.Classification!.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, otherRow.Classification.Maturity);
    }

    [Fact]
    public void GenuineExternalHostEvidenceStillRendersThirdPartyInsteadOfMeowChan()
    {
        SourceDescription source = Source("external-source", "External source", SourceMaturity.Experimental);
        PluginDescription description = new("vendor.external.source", "External source", "1.0.0",
            SdkContract.Version, "Genuine external fixture.", [source], [], new("1", []), []);
        SourceWordingMaintenanceEvidence evidence = new(
            description.PluginId, source.SourceId, "exact-execution",
            SourceWording.DescriptionFingerprint(description), SourceWordingMaintenance.ThirdParty);

        SourceWordingClassification classification = Assert.Single(PluginEntryPresentation.Create(
            CustomEntry(description, "exact-execution", new string('c', 64), "candidate-" + description.PluginId,
                "/fixture/" + description.PluginId + ".cs", enabled: true, active: true),
            maintenanceEvidence: [evidence]).SourceClassifications);

        Assert.Equal(SourceWordingMaintenance.ThirdParty, classification.Maintenance);
        Assert.Equal(SourceWordingMaturity.Experimental, classification.Maturity);
        Assert.Equal("Third-party · Experimental", SourceWording.DescribeLabels(classification));
    }

    [Fact]
    public void ActivationDialogUsesNeutralBetaTitleAndDedicatedIntegrityTextOnlyForExactDeliveredBeta() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            DeliveredBundleIdentity vichan = RequireDeliveredBundle("meowchan.source.vichan");
            DeliveredBundleIdentity bbwchan = RequireDeliveredBundle("meowchan.source.bbwchan");

            Task<ExperimentalSourceActivationResult> StubActivate(ExperimentalSourceActivationTarget _) =>
                Task.FromResult(new ExperimentalSourceActivationResult(ExperimentalSourceActivationStatus.ActivationFailed, Error: "fixture"));

            // 1. Delivered strict Beta source (SushiChan): neutral Beta title + dedicated strict Beta text + live EN/DE refresh.
            ExperimentalSourceActivationTarget sushiTarget = ActivationTarget(
                "meowchan.source.vichan", "sushichan", "SushiChan", "https://sushigirl.cafe/lounge/res/1.html",
                vichan.CandidateId, vichan.ExecutionRevision, vichan.AssemblySha256, requestsMismatchPermission: false);
            ExperimentalActivationDialog sushiDialog = new(sushiTarget, StubActivate);
            sushiDialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SourceWording.ActivationTitle(SourceWordingMaturity.Beta, "SushiChan"), sushiDialog.Title);
                Assert.NotEqual(Texts.T("activation.title", "SushiChan"), sushiDialog.Title);
                Assert.Equal(SourceWording.ActivationExplanation(SourceWordingMaturity.Beta, false, "SushiChan"),
                    sushiDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);
                Assert.NotEqual(Texts.T("activation.strictExplanation", "SushiChan"),
                    sushiDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);

                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SourceWording.ActivationTitle(SourceWordingMaturity.Beta, "SushiChan"), sushiDialog.Title);
                Assert.Equal(SourceWording.ActivationExplanation(SourceWordingMaturity.Beta, false, "SushiChan"),
                    sushiDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);
            }
            finally
            {
                if (sushiDialog.IsVisible) sushiDialog.Close();
                Dispatcher.UIThread.RunJobs();
                Texts.SetLanguage("en");
            }

            // 2. Delivered mismatch-eligible Beta source (BBW-Chan): neutral Beta title + dedicated mismatch Beta text.
            ExperimentalSourceActivationTarget bbwTarget = ActivationTarget(
                "meowchan.source.bbwchan", "bbwchan", "BBW-Chan", "https://bbw-chan.link/b/res/1.html",
                bbwchan.CandidateId, bbwchan.ExecutionRevision, bbwchan.AssemblySha256, requestsMismatchPermission: true);
            ExperimentalActivationDialog bbwDialog = new(bbwTarget, StubActivate);
            bbwDialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SourceWording.ActivationTitle(SourceWordingMaturity.Beta, "BBW-Chan"), bbwDialog.Title);
                Assert.Equal(SourceWording.ActivationExplanation(SourceWordingMaturity.Beta, true, "BBW-Chan"),
                    bbwDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);
                Assert.NotEqual(Texts.T("activation.explanation", "BBW-Chan"),
                    bbwDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);
            }
            finally
            {
                if (bbwDialog.IsVisible) bbwDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // 3. Delivered Experimental source (Wizchan): retains existing experimental title and explanation.
            ExperimentalSourceActivationTarget wizTarget = ActivationTarget(
                "meowchan.source.vichan", "wizchan", "Wizchan", "https://wizchan.org/wiz/res/1.html",
                vichan.CandidateId, vichan.ExecutionRevision, vichan.AssemblySha256, requestsMismatchPermission: true);
            ExperimentalActivationDialog wizDialog = new(wizTarget, StubActivate);
            wizDialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Texts.T("activation.title", "Wizchan"), wizDialog.Title);
                Assert.Equal(Texts.T("activation.explanation", "Wizchan"),
                    wizDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);
            }
            finally
            {
                if (wizDialog.IsVisible) wizDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // 4. Stale revision, wrong assembly hash, or local candidate ID fail closed to experimental wording.
            ExperimentalSourceActivationTarget[] untrusted =
            [
                sushiTarget with { ExecutionRevision = "stale-execution" },
                sushiTarget with { AssemblySha256 = new string('0', 64) },
                sushiTarget with { CandidateId = "local-copy-candidate" }
            ];
            foreach (ExperimentalSourceActivationTarget target in untrusted)
            {
                ExperimentalActivationDialog fallbackDialog = new(target, StubActivate);
                fallbackDialog.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(Texts.T("activation.title", "SushiChan"), fallbackDialog.Title);
                    Assert.Equal(Texts.T("activation.strictExplanation", "SushiChan"),
                        fallbackDialog.FindControl<TextBlock>("ActivationExplanation")!.Text);
                }
                finally
                {
                    if (fallbackDialog.IsVisible) fallbackDialog.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void BetaChipStyleFollowsWarningSelectorOrderAndRendersNeutralInBothThemes(string theme)
    {
        List<string?> selectors = XDocument.Load(RepoFile("Desktop/WorkspaceStyles.axaml")).Root!
            .Elements(AvaloniaNamespace + "Style")
            .Select(style => (string?)style.Attribute("Selector")).ToList();
        int warningBorder = selectors.IndexOf("Border.chip-badge.chip-warning");
        int betaBorder = selectors.IndexOf("Border.chip-badge.chip-beta");
        int warningLabel = selectors.IndexOf("Border.chip-badge.chip-warning TextBlock.chip-label");
        int betaLabel = selectors.IndexOf("Border.chip-badge.chip-beta TextBlock.chip-label");
        Assert.True(warningBorder >= 0 && betaBorder > warningBorder);
        Assert.True(warningLabel >= 0 && betaLabel > warningLabel);

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border betaChip = new()
            {
                Classes = { "chip", "chip-badge" },
                Child = new TextBlock { Text = "Beta", Classes = { "chip-label" } }
            };
            WorkspaceChips.SetTone(betaChip, ChipTone.Neutral);
            betaChip.Classes.Set("chip-beta", true);
            Window window = new()
            {
                Width = 320,
                Height = 160,
                Content = new StackPanel { Children = { betaChip } },
                Classes = { MotionPolicy.OffClass },
                RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                Color Resource(string key) => Assert.IsAssignableFrom<ISolidColorBrush>(
                    window.FindResource(window.ActualThemeVariant, key)).Color;
                Assert.Equal(Resource("Workspace.ChipFill"), Assert.IsAssignableFrom<ISolidColorBrush>(betaChip.Background).Color);
                Assert.Equal(Resource("Workspace.ChipBorder"), Assert.IsAssignableFrom<ISolidColorBrush>(betaChip.BorderBrush).Color);
                Assert.Equal(Resource("Workspace.Text"), Assert.IsAssignableFrom<ISolidColorBrush>(((TextBlock)betaChip.Child!).Foreground).Color);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static DeliveredBundleIdentity RequireDeliveredBundle(string pluginId)
    {
        DeliveredBundleIdentity? delivered = SourceWordingEvidence.DeliveredBundle(pluginId);
        Assert.NotNull(delivered);
        return delivered;
    }

    private static PluginDescription DeliveredDescription(string pluginId, string assemblyName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "plugins", "assemblies", assemblyName + ".dll");
        Assembly assembly = Assembly.LoadFrom(path);
        Type type = Assert.Single(assembly.GetExportedTypes(),
            candidate => typeof(IPlugin).IsAssignableFrom(candidate) && candidate.Name.EndsWith("Plugin", StringComparison.Ordinal));
        IPlugin plugin = Assert.IsAssignableFrom<IPlugin>(Activator.CreateInstance(type));
        PluginDescription description = plugin.Describe();
        Assert.Equal(pluginId, description.PluginId);
        return description;
    }

    private static PluginCatalogEntry DeliveredEntry(string pluginId, string assemblyName,
        bool enabled = true, bool active = true, bool isPresent = true, string? problem = null) =>
        DeliveredEntry(DeliveredDescription(pluginId, assemblyName), RequireDeliveredBundle(pluginId),
            enabled, active, isPresent, problem);

    private static PluginCatalogEntry DeliveredEntry(PluginDescription description, DeliveredBundleIdentity delivered,
        bool enabled = true, bool active = true, bool isPresent = true, string? problem = null) =>
        CustomEntry(description, delivered.ExecutionRevision, delivered.AssemblySha256,
            delivered.CandidateId, delivered.ManifestPath, enabled, active, isPresent, problem);

    private static PluginCatalogEntry CustomEntry(PluginDescription description, string executionRevision,
        string assemblySha256, string candidateId, string candidatePath,
        bool enabled, bool active, bool isPresent = true, string? problem = null)
    {
        PluginArtifact artifact = new("compile-" + description.PluginId, executionRevision,
            "/fixture/" + description.PluginId + ".dll", assemblySha256, "sdk-hash", "compiler-hash", []);
        PluginCandidateSnapshot candidate = new(candidateId, description.PluginId,
            artifact, description, isPresent, problem, candidatePath);
        PluginReleaseSnapshot? activeRelease = active
            ? new(candidate.CandidateId, artifact, description,
                new("active-config", new("1", []), new Dictionary<string, SettingsSnapshot>()))
            : null;
        PluginActivationSnapshot activation = new(description.PluginId, enabled, 1, candidate.CandidateId,
            activeRelease, null, null, null, [candidate], null);
        return new(candidate.CandidateId, description.PluginId, candidate.CandidateId,
            candidatePath, description, activation, candidate, []);
    }

    private static ExperimentalSourceActivationTarget ActivationTarget(string ownerId, string sourceId,
        string sourceName, string url, string candidateId, string executionRevision, string assemblySha256,
        bool requestsMismatchPermission) =>
        new(Guid.NewGuid(), "/fixture/profile", ownerId, sourceId, sourceName, url,
            candidateId, executionRevision, "compile-fingerprint", assemblySha256,
            10, 2, 4, false, false, requestsMismatchPermission);

    private static SourceDescription Source(string id, string name, SourceMaturity maturity) =>
        new(id, name, new Uri("https://fixture.invalid/"), SourceCapabilities.ThreadRead, [], [], new("1", []))
        { Maturity = maturity };

    private static ProviderDescriptor Provider(SourceDescription source) =>
        new(source.SourceId, source.Name, source.BaseUri, (ProviderCapabilities)(int)source.Capabilities,
            source.HttpHosts.Select(host => host.Host).ToArray(), "1.0.0", CaptureAvailable: false);

    private static SourceMediaIntegrityPolicyView Policy(string ownerId, string sourceId,
        SourceWordingClassification? classification, SourceMaturity maturity = SourceMaturity.Unspecified) =>
        new(new("profile", ownerId, sourceId, false, 0), false, false, maturity, classification);

    private static string RepoFile(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
