using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SourceWordingTests : IDisposable
{
    public SourceWordingTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [Theory]
    [InlineData("meowchan.official.4chan", "4chan", "4chan", "Official 4chan source: catalog, captured posts and original media metadata.")]
    [InlineData("meowchan.official.8kun", "8kun", "8kun", "Official 8kun source: catalog, captured posts and original media metadata.")]
    public void LegacyOperatorWordingIsLocalizedAndNoProvenanceIsInferred(
        string pluginId, string pluginName, string sourceId, string retainedDescription)
    {
        SourceDescription source = Source(sourceId, sourceId);
        PluginDescription plugin = Plugin(pluginId, pluginName, retainedDescription, source);

        string fingerprintBefore = SourceWording.DescriptionFingerprint(plugin);
        SourceWordingClassification classification = SourceWording.Classify(plugin, source);
        string english = PluginContentPresentation.DescribeDescription(plugin);

        Assert.Equal(SourceWordingMaintenance.Unknown, classification.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, classification.Maturity);
        Assert.StartsWith("Source adapter " + pluginName + ":", english, StringComparison.Ordinal);
        Assert.DoesNotContain("Official", english, StringComparison.OrdinalIgnoreCase);

        Texts.SetLanguage("de");
        string german = PluginContentPresentation.DescribeDescription(plugin);
        Assert.StartsWith("Quelladapter " + pluginName + ":", german, StringComparison.Ordinal);
        Assert.DoesNotContain("Official", german, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(retainedDescription, plugin.Description);
        Assert.Equal(pluginId, plugin.PluginId);
        Assert.Equal(sourceId, source.SourceId);
        Assert.Equal(fingerprintBefore, SourceWording.DescriptionFingerprint(plugin));

        PluginDescription nonmatching = plugin with
        {
            Description = "Official other source: this exact plugin-name prefix is required."
        };
        Assert.Equal(nonmatching.Description, SourceWording.DisplayDescription(nonmatching));
        PluginDescription filterOnly = Plugin("fixture.filter", pluginName,
            "Official " + pluginName + " source: filters never use the source-prefix rule");
        Assert.Equal(filterOnly.Description, SourceWording.DisplayDescription(filterOnly));
    }

    [Fact]
    public void ExactHostEvidenceCanCarryIndependentThirdPartyAndStableLabels()
    {
        PluginDescription plugin = Plugin("meowchan.official.4chan", "4chan",
            "Fixture retained description", Source("4chan", "4chan"));
        SourceDescription source = plugin.Sources[0];
        string execution = "exact-execution";
        string descriptionSha256 = SourceWording.DescriptionFingerprint(plugin);
        SourceWordingMaintenanceEvidence maintenance = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaintenance.ThirdParty);
        SourceWordingMaturityEvidence maturity = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaturity.Stable);

        SourceWordingClassification classification = SourceWording.Classify(plugin, source, execution, [maintenance], [maturity]);

        Assert.Equal(SourceWordingMaintenance.ThirdParty, classification.Maintenance);
        Assert.Equal(SourceWordingMaturity.Stable, classification.Maturity);
    }

    [Fact]
    public void SpoofedIdLocalBuildOrChangedDescriptionDoesNotReuseMaintenanceEvidence()
    {
        PluginDescription plugin = Plugin("meowchan.official.4chan", "4chan",
            "Fixture retained description", Source("4chan", "4chan"));
        SourceDescription source = plugin.Sources[0];
        string execution = "exact-execution";
        string descriptionSha256 = SourceWording.DescriptionFingerprint(plugin);
        SourceWordingMaintenanceEvidence maintenance = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaintenance.MeowChan);
        SourceWordingMaturityEvidence maturity = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaturity.Stable);

        AssertUnknown(SourceWording.Classify(plugin, source), SourceWordingMaturity.Unclassified);
        AssertUnknown(SourceWording.Classify(plugin, source, "changed-execution", [maintenance], [maturity]),
            SourceWordingMaturity.Unclassified);

        PluginDescription changed = plugin with { Description = "Locally changed description." };
        string changedHash = SourceWording.DescriptionFingerprint(changed);
        Assert.NotEqual(descriptionSha256, changedHash);
        AssertUnknown(SourceWording.Classify(changed, source, execution, [maintenance], [maturity]),
            SourceWordingMaturity.Unclassified);

        SourceWordingMaintenanceEvidence conflicting = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaintenance.ThirdParty);
        SourceWordingClassification conflictingMaintenance = SourceWording.Classify(plugin, source,
            execution, [maintenance, conflicting], [maturity]);
        Assert.Equal(SourceWordingMaintenance.Unknown, conflictingMaintenance.Maintenance);
        Assert.Equal(SourceWordingMaturity.Stable, conflictingMaintenance.Maturity);

        SourceWordingMaintenanceEvidence missingExecution = maintenance with { ExecutionRevision = null! };
        SourceWordingMaturityEvidence missingHash = maturity with { DescriptionSha256 = null! };
        SourceWordingClassification missingExecutionView = SourceWording.Classify(
            plugin, source, null, [missingExecution], [maturity]);
        Assert.Equal(SourceWordingMaintenance.Unknown, missingExecutionView.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, missingExecutionView.Maturity);
        SourceWordingClassification missingHashView = SourceWording.Classify(
            plugin, source, execution, [maintenance], [missingHash]);
        Assert.Equal(SourceWordingMaintenance.MeowChan, missingHashView.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, missingHashView.Maturity);

        SourceDescription detached = source with { Name = "Spoofed display name", Maturity = SourceMaturity.Unspecified };
        SourceWordingClassification detachedView = SourceWording.Classify(plugin, detached, execution, [maintenance], [maturity]);
        Assert.Equal(SourceWordingMaintenance.Unknown, detachedView.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, detachedView.Maturity);

        static void AssertUnknown(SourceWordingClassification classification, SourceWordingMaturity maturity)
        {
            Assert.Equal(SourceWordingMaintenance.Unknown, classification.Maintenance);
            Assert.Equal(maturity, classification.Maturity);
        }
    }

    [Fact]
    public void UnserializableDescriptionFailsClosedInTypedClassification()
    {
        SourceDescription source = Source("invalid-source", "Invalid source", (SourceMaturity)42);
        PluginDescription plugin = Plugin("fixture.invalid", "Fixture", "Fixture retained description", source);

        // No invalid-description fingerprint prerequisite or positive evidence: exercise the typed boundary itself.
        SourceWordingClassification classification = SourceWording.Classify(plugin, source);

        Assert.Equal(source.SourceId, classification.SourceId);
        Assert.Equal(source.Name, classification.SourceName);
        Assert.Equal(SourceWordingMaintenance.Unknown, classification.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, classification.Maturity);
    }

    [Fact]
    public void RawInvalidMaturityRemainsUnclassifiedWithoutFingerprinting()
    {
        SourceWordingClassification classification = SourceWording.Classify(
            "fixture.invalid", "invalid-source", "Invalid source", (SourceMaturity)42);

        Assert.Equal(SourceWordingMaintenance.Unknown, classification.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, classification.Maturity);
    }

    [Fact]
    public void DuplicateSourceIdAndUndefinedEvidenceEnumsFailClosed()
    {
        PluginDescription plugin = Plugin("fixture.duplicate", "Fixture",
            "Fixture retained description", Source("same-source", "First"), Source("same-source", "Second"));
        SourceDescription source = plugin.Sources[0];
        string execution = "exact-execution";
        string descriptionSha256 = SourceWording.DescriptionFingerprint(plugin);
        SourceWordingMaintenanceEvidence maintenance = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaintenance.MeowChan);
        SourceWordingMaturityEvidence maturity = new(
            plugin.PluginId, source.SourceId, execution, descriptionSha256, SourceWordingMaturity.Stable);

        SourceWordingClassification duplicate = SourceWording.Classify(plugin, source, execution, [maintenance], [maturity]);
        Assert.Equal(SourceWordingMaintenance.Unknown, duplicate.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, duplicate.Maturity);

        PluginDescription single = plugin with { Sources = [source] };
        string singleHash = SourceWording.DescriptionFingerprint(single);
        SourceWordingClassification invalidMaintenance = SourceWording.Classify(single, source, execution,
            [maintenance with { DescriptionSha256 = singleHash, Maintenance = (SourceWordingMaintenance)42 }],
            [maturity with { DescriptionSha256 = singleHash }]);
        Assert.Equal(SourceWordingMaintenance.Unknown, invalidMaintenance.Maintenance);
        Assert.Equal(SourceWordingMaturity.Stable, invalidMaintenance.Maturity);

        SourceWordingClassification invalidMaturity = SourceWording.Classify(single, source, execution,
            [maintenance with { DescriptionSha256 = singleHash }],
            [maturity with { DescriptionSha256 = singleHash, Maturity = (SourceWordingMaturity)42 }]);
        Assert.Equal(SourceWordingMaintenance.MeowChan, invalidMaturity.Maintenance);
        Assert.Equal(SourceWordingMaturity.Unclassified, invalidMaturity.Maturity);
    }

    [Fact]
    public void MultiSourceDetailedAndAccessibilityWordingStaysAssociatedInBothLanguages()
    {
        SourceWordingClassification first = new("source-a", "Same name",
            SourceWordingMaintenance.ThirdParty, SourceWordingMaturity.Stable);
        SourceWordingClassification second = new("source-b", "Same name",
            SourceWordingMaintenance.Unknown, SourceWordingMaturity.Experimental);

        string englishCompact = SourceWording.DescribeCompact([first, second]);
        string englishDetailed = SourceWording.DescribeDetailed([first, second]);
        Assert.Contains("Same name (source-a): Third-party · Stable", englishCompact, StringComparison.Ordinal);
        Assert.Contains("Same name (source-b): Maintenance unverified · Experimental", englishCompact, StringComparison.Ordinal);
        Assert.Contains("Source Same name (source-a): maintainer Third-party · maturity Stable", englishDetailed, StringComparison.Ordinal);
        Assert.Contains("Source Same name (source-b): maintainer unverified · maturity Experimental", englishDetailed, StringComparison.Ordinal);

        Texts.SetLanguage("de");
        string germanCompact = SourceWording.DescribeCompact([first, second]);
        string germanDetailed = SourceWording.DescribeDetailed([first, second]);
        Assert.Contains("Same name (source-a): Drittanbieter · Stabil", germanCompact, StringComparison.Ordinal);
        Assert.Contains("Same name (source-b): Pflege ungeprüft · Experimentell", germanCompact, StringComparison.Ordinal);
        Assert.Contains("Quelle Same name (source-a): Pflege Drittanbieter · Reifegrad Stabil", germanDetailed, StringComparison.Ordinal);
        Assert.Contains("Quelle Same name (source-b): Pflege ungeprüft · Reifegrad Experimentell", germanDetailed, StringComparison.Ordinal);
    }

    [Fact]
    public void BadgesNameTypeMaintenanceMaturityAndStatusAndMarkOnlyDeviations()
    {
        IReadOnlyList<SourceBadge> norm = SourceWording.Badges(
            new("s", "S", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable), isActive: true, isBuiltIn: false);
        Assert.Equal([SourceBadgeKind.Type, SourceBadgeKind.Maintenance, SourceBadgeKind.Maturity, SourceBadgeKind.Status],
            norm.Select(badge => badge.Kind));
        Assert.Equal(["Plugin", "MeowChan", "Stable", "Active"], norm.Select(badge => badge.Value));
        Assert.DoesNotContain(norm, badge => badge.Deviates || badge.Warning);

        IReadOnlyList<SourceBadge> unknown = SourceWording.Badges(null, isActive: false, isBuiltIn: true);
        Assert.Equal(["Built-in", "unverified", "Unclassified", "Not activated"], unknown.Select(badge => badge.Value));
        // Only unverified maintenance and inactive status appear as chips.
        Assert.Equal(["Maintenance unverified", "Not activated"], unknown.Where(badge => badge.Deviates).Select(badge => badge.ChipText));
        Assert.DoesNotContain(unknown, badge => badge.Warning);

        SourceBadge experimental = Assert.Single(SourceWording.Badges(
            new("s", "S", SourceWordingMaintenance.ThirdParty, SourceWordingMaturity.Experimental), true, false)
            .Where(badge => badge.Deviates));
        Assert.Equal(("Experimental", false), (experimental.ChipText, experimental.Warning));
    }

    [Fact]
    public void MetaLineShowsKnownMaturityAndOmitsUnclassifiedMaturityInEveryLanguage()
    {
        Texts.SetLanguage("de");
        IReadOnlyList<SourceBadge> badges = SourceWording.Badges(
            new("s", "S", SourceWordingMaintenance.Unknown, SourceWordingMaturity.Experimental), isActive: false, isBuiltIn: false);
        Assert.Equal(["Plugin", "ungeprüft", "Experimentell", "Nicht aktiviert"], badges.Select(badge => badge.Value));
        Assert.Equal("Pflege ungeprüft", badges.Single(badge => badge.Kind == SourceBadgeKind.Maintenance).ChipText);
        Assert.Equal("Typ: Plugin · Pflege: ungeprüft · Reife: Experimentell · Status: Nicht aktiviert", SourceWording.DescribeMeta(badges));
        Assert.Equal("Typ: Eingebaut · Pflege: ungeprüft · Status: Aktiv",
            SourceWording.DescribeMeta(SourceWording.Badges(null, isActive: true, isBuiltIn: true)));
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string format = Assert.IsType<string>(Texts.Own("sources.metaLineWithoutMaturity"));
            string type = Texts.T("sources.badge.type.builtin");
            string maintenance = Texts.T("sources.maintenance.unverifiedDetail");
            string status = Texts.T("sources.badge.status.active");
            string meta = SourceWording.DescribeMeta(SourceWording.Badges(null, isActive: true, isBuiltIn: true));
            Assert.Equal(string.Format(format, type, maintenance, status), meta);
            Assert.Contains(type, meta, StringComparison.Ordinal);
            Assert.Contains(maintenance, meta, StringComparison.Ordinal);
            Assert.Contains(status, meta, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("sources.maturity.unclassified"), meta, StringComparison.Ordinal);
            Assert.DoesNotContain("{", meta, StringComparison.Ordinal);
            Assert.NotEqual("sources.metaLine", meta);
        }
    }

    [Fact]
    public void BadgesDoNotChangeTheLabelsAnOldPinStillExpects()
    {
        // DescribeLabels stays as it was for the plugin page and its pins; the Sources list uses Badges instead.
        SourceWordingClassification stable = new("s", "S", SourceWordingMaintenance.ThirdParty, SourceWordingMaturity.Stable);
        Assert.Equal("Third-party · Stable", SourceWording.DescribeLabels(stable));
    }

    [Fact]
    public void MaintenanceAndMaturityRemainIndependentInBothLanguages()
    {
        foreach ((SourceWordingMaintenance maintenance, SourceWordingMaturity maturity) in Combinations())
        {
            SourceWordingClassification classification = new("fixture", "Fixture", maintenance, maturity);
            string english = SourceWording.DescribeLabels(classification);
            if (maintenance == SourceWordingMaintenance.MeowChan && maturity == SourceWordingMaturity.Experimental)
            {
                Assert.Equal("MeowChan · experimental", english);
                continue;
            }
            Assert.Contains(MaintenanceLabel(maintenance, "en"), english, StringComparison.Ordinal);
            Assert.Contains(MaturityLabel(maturity, "en"), english, StringComparison.Ordinal);
        }

        Texts.SetLanguage("de");
        foreach ((SourceWordingMaintenance maintenance, SourceWordingMaturity maturity) in Combinations())
        {
            SourceWordingClassification classification = new("fixture", "Fixture", maintenance, maturity);
            string german = SourceWording.DescribeLabels(classification);
            if (maintenance == SourceWordingMaintenance.MeowChan && maturity == SourceWordingMaturity.Experimental)
            {
                // Was the English literal in German; the German tier is spelled in German now.
                Assert.Equal("MeowChan · experimentell", german);
                continue;
            }
            Assert.Contains(MaintenanceLabel(maintenance, "de"), german, StringComparison.Ordinal);
            Assert.Contains(MaturityLabel(maturity, "de"), german, StringComparison.Ordinal);
        }

        static IEnumerable<(SourceWordingMaintenance, SourceWordingMaturity)> Combinations()
        {
            yield return (SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified);
            yield return (SourceWordingMaintenance.ThirdParty, SourceWordingMaturity.Stable);
            yield return (SourceWordingMaintenance.ThirdParty, SourceWordingMaturity.Experimental);
            yield return (SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable);
            yield return (SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental);
        }
    }

    [Fact]
    public void SourceSnapshotNeverTurnsMissingMaintenanceEvidenceIntoThirdPartyOrStable()
    {
        DesktopSessionView empty = new([], [], [], DesktopSessionState.Ready, null);
        SourceMediaIntegrityPolicyView legacy = Policy("meowchan.official.4chan", "4chan", SourceMaturity.Unspecified);
        SourceMediaIntegrityPolicyView projectExperimental = Policy("meowchan.source.endchan", "endchan", SourceMaturity.Experimental);
        IReadOnlyList<SourceRow> withPolicy = SourcesSnapshot.From(
            [Provider("4chan"), Provider("endchan")], empty, [legacy, projectExperimental]);
        IReadOnlyList<SourceRow> withoutPolicy = SourcesSnapshot.From([Provider("vendor")], empty);

        Assert.Equal((SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified),
            (withPolicy[0].Classification!.Maintenance, withPolicy[0].Classification!.Maturity));
        Assert.Equal((SourceWordingMaintenance.Unknown, SourceWordingMaturity.Experimental),
            (withPolicy[1].Classification!.Maintenance, withPolicy[1].Classification!.Maturity));
        Assert.Null(withoutPolicy[0].Classification);
    }

    [Fact]
    public void ExactMaturityEvidenceCanOverrideDeclaredExperimentalAndFailsClosedOnMismatch()
    {
        SourceDescription source = Source("danbooru", "Danbooru", SourceMaturity.Experimental);
        PluginDescription plugin = Plugin("meowchan.official.danbooru", "Danbooru",
            "Fixture retained description", source);
        string execution = "exact-execution";
        string hash = SourceWording.DescriptionFingerprint(plugin);

        SourceWordingMaturityEvidence stable = new(
            plugin.PluginId, source.SourceId, execution, hash, SourceWordingMaturity.Stable);
        SourceWordingMaturityEvidence beta = new(
            plugin.PluginId, source.SourceId, execution, hash, SourceWordingMaturity.Beta, "sources.maturityHint.konachan");

        SourceWordingClassification promotedStable = SourceWording.Classify(plugin, source, execution, null, [stable]);
        Assert.Equal(SourceWordingMaturity.Stable, promotedStable.Maturity);
        Assert.Null(promotedStable.MaturityHintKey);

        SourceWordingClassification promotedBeta = SourceWording.Classify(plugin, source, execution, null, [beta]);
        Assert.Equal(SourceWordingMaturity.Beta, promotedBeta.Maturity);
        Assert.Equal("sources.maturityHint.konachan", promotedBeta.MaturityHintKey);

        // Stale execution revision, changed description, conflicting evidence or undefined maturity fall back to declared Experimental.
        SourceWordingClassification stale = SourceWording.Classify(plugin, source, "stale-execution", null, [stable]);
        Assert.Equal(SourceWordingMaturity.Experimental, stale.Maturity);
        Assert.Null(stale.MaturityHintKey);

        PluginDescription changed = plugin with { Description = "Modified locally." };
        SourceWordingClassification changedView = SourceWording.Classify(changed, changed.Sources[0], execution, null, [beta]);
        Assert.Equal(SourceWordingMaturity.Experimental, changedView.Maturity);
        Assert.Null(changedView.MaturityHintKey);

        SourceWordingClassification conflicting = SourceWording.Classify(plugin, source, execution, null, [stable, beta]);
        Assert.Equal(SourceWordingMaturity.Experimental, conflicting.Maturity);
        Assert.Null(conflicting.MaturityHintKey);

        SourceWordingClassification invalid = SourceWording.Classify(plugin, source, execution, null,
            [beta with { Maturity = SourceWordingMaturity.Unclassified }]);
        Assert.Equal(SourceWordingMaturity.Experimental, invalid.Maturity);
        Assert.Null(invalid.MaturityHintKey);
    }

    [Fact]
    public void BetaBadgesRankStatusNotesAndPluginHintsAreDerivedCentrally()
    {
        SourceWordingClassification stable = new("danbooru", "Danbooru",
            SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable);
        SourceWordingClassification unlabelled = new("lainchan", "Lainchan",
            SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Unclassified);
        SourceWordingClassification beta = new("sushichan", "SushiChan",
            SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.sushichan");
        SourceWordingClassification experimental = new("wizchan", "Wizchan",
            SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental);

        Assert.True(SourceWording.MaturityRank(stable) < SourceWording.MaturityRank(unlabelled));
        Assert.True(SourceWording.MaturityRank(unlabelled) < SourceWording.MaturityRank(beta));
        Assert.True(SourceWording.MaturityRank(beta) < SourceWording.MaturityRank(experimental));

        SourceBadge betaBadge = Assert.Single(SourceWording.Badges(beta, isActive: true, isBuiltIn: false)
            .Where(badge => badge.Deviates));
        Assert.Equal((SourceBadgeKind.Maturity, "Beta", "Beta", false),
            (betaBadge.Kind, betaBadge.Value, betaBadge.ChipText, betaBadge.Warning));

        Assert.Equal(string.Empty, SourceWording.RowStatusText(stable));
        Assert.Equal(string.Empty, SourceWording.RowStatusText(unlabelled));
        Assert.Equal("Beta", SourceWording.RowStatusText(beta));
        Assert.Equal("Experimental", SourceWording.RowStatusText(experimental));

        Assert.Equal(string.Empty, SourceWording.PluginRowStatusText([stable]));
        Assert.Equal(string.Empty, SourceWording.PluginRowStatusText([unlabelled]));
        Assert.Equal("Beta", SourceWording.PluginRowStatusText([unlabelled, beta]));
        Assert.Equal("Experimental", SourceWording.PluginRowStatusText([unlabelled, beta, experimental]));

        Assert.Equal(string.Empty, SourceWording.DetailNote(stable));
        Assert.Equal(string.Empty, SourceWording.DetailNote(unlabelled));
        Assert.Equal(Texts.T("sources.experimentalNote"), SourceWording.DetailNote(experimental));
        string betaDetail = SourceWording.DetailNote(beta);
        string sushiHint = SourceWording.ResolveText("sources.maturityHint.sushichan");
        string betaNote = SourceWording.ResolveText("sources.betaNote");
        Assert.NotEqual("sources.maturityHint.sushichan", sushiHint);
        Assert.NotEqual("sources.betaNote", betaNote);
        Assert.Contains(sushiHint, betaDetail, StringComparison.Ordinal);
        Assert.Contains(betaNote, betaDetail, StringComparison.Ordinal);

        IReadOnlyList<string> stableHints = SourceWording.PluginDetailHints([stable]);
        Assert.Single(stableHints);
        Assert.DoesNotContain(stableHints, line => line.Contains("Experimental", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(stableHints, line => line.Contains("Beta", StringComparison.OrdinalIgnoreCase));

        IReadOnlyList<string> mixedHints = SourceWording.PluginDetailHints([unlabelled, beta, experimental]);
        Assert.Contains("SushiChan: " + sushiHint, mixedHints);
        Assert.Contains(SourceWording.ResolveText("plugins.betaHint", "SushiChan"), mixedHints);
        Assert.Contains(Texts.T("plugins.experimentalHint", "Wizchan"), mixedHints);
    }

    [Fact]
    public void BetaActivationUsesNeutralTitleAndDedicatedIntegrityTextInAllTwelveLanguages()
    {
        string[] twelveLanguages = ["en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];
        foreach (string language in twelveLanguages)
        {
            Texts.SetLanguage(language);
            foreach (string key in SourceWording.FallbackTexts.Keys)
            {
                Assert.True(SourceWording.FallbackTexts[key].ContainsKey(language),
                    $"Missing fallback translation for {key} in {language}.");
                string resolved = SourceWording.ResolveText(key, "SushiChan");
                Assert.False(string.IsNullOrWhiteSpace(resolved), $"{key} in {language}");
                Assert.NotEqual(key, resolved);
                Assert.DoesNotContain("{0}", resolved, StringComparison.Ordinal);
            }

            string betaTitle = SourceWording.ActivationTitle(SourceWordingMaturity.Beta, "SushiChan");
            string experimentalTitle = SourceWording.ActivationTitle(SourceWordingMaturity.Experimental, "SushiChan");
            Assert.Contains("SushiChan", betaTitle, StringComparison.Ordinal);
            Assert.NotEqual(experimentalTitle, betaTitle);

            string strictBeta = SourceWording.ActivationExplanation(SourceWordingMaturity.Beta, requestsMismatchPermission: false, "SushiChan");
            string strictExperimental = SourceWording.ActivationExplanation(SourceWordingMaturity.Experimental, requestsMismatchPermission: false, "SushiChan");
            string mismatchBeta = SourceWording.ActivationExplanation(SourceWordingMaturity.Beta, requestsMismatchPermission: true, "BBW-Chan");
            string mismatchExperimental = SourceWording.ActivationExplanation(SourceWordingMaturity.Experimental, requestsMismatchPermission: true, "BBW-Chan");
            Assert.Contains("SushiChan", strictBeta, StringComparison.Ordinal);
            Assert.NotEqual(strictExperimental, strictBeta);
            Assert.Contains("BBW-Chan", mismatchBeta, StringComparison.Ordinal);
            Assert.NotEqual(mismatchExperimental, mismatchBeta);

            string meta = SourceWording.DescribeMeta(SourceWording.Badges(
                new("konachan", "Konachan", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.konachan"),
                isActive: false, isBuiltIn: false));
            Assert.DoesNotContain("{", meta, StringComparison.Ordinal);
            Assert.DoesNotContain("sources.maturity.beta", meta, StringComparison.Ordinal);
        }
    }

    private static SourceMediaIntegrityPolicyView Policy(string? ownerId, string sourceId, SourceMaturity maturity) =>
        new(new("profile", ownerId!, sourceId, false, 1), false, true, maturity);

    private static ProviderDescriptor Provider(string id) => new(id, id,
        new Uri("https://" + id + ".invalid/"), ProviderCapabilities.ThreadWatch, [], null, false);

    private static PluginDescription Plugin(string pluginId, string name, string description,
        params SourceDescription[] sources) =>
        new(pluginId, name, "1.0.0", SdkContract.Version, description, sources, [],
            new("1", []), []);

    private static SourceDescription Source(string id, string name, SourceMaturity maturity = SourceMaturity.Unspecified) =>
        new(id, name, new Uri("https://" + id + ".invalid/"), SourceCapabilities.ThreadRead, [], [],
            new("1", [])) { Maturity = maturity };

    private static string MaintenanceLabel(SourceWordingMaintenance maintenance, string language) => (maintenance, language) switch
    {
        (SourceWordingMaintenance.MeowChan, "en") => "MeowChan project",
        (SourceWordingMaintenance.MeowChan, "de") => "MeowChan-Projekt",
        (SourceWordingMaintenance.ThirdParty, "en") => "Third-party",
        (SourceWordingMaintenance.ThirdParty, "de") => "Drittanbieter",
        (SourceWordingMaintenance.Unknown, "en") => "Maintenance unverified",
        _ => "Pflege ungeprüft"
    };

    private static string MaturityLabel(SourceWordingMaturity maturity, string language) => (maturity, language) switch
    {
        (SourceWordingMaturity.Stable, "en") => "Stable",
        (SourceWordingMaturity.Stable, "de") => "Stabil",
        (SourceWordingMaturity.Experimental, "en") => "Experimental",
        (SourceWordingMaturity.Experimental, "de") => "Experimentell",
        (SourceWordingMaturity.Unclassified, "en") => "Unclassified",
        _ => "Nicht eingestuft"
    };
}
