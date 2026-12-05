using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PluginPageUxGapsTests
{
    private const string PluginId = "fixture.ux.gaps";

    [Fact]
    public void StatusCardUsesTruthfulBuildFactsAndOriginsForActiveOlderDisabledAndMarketplaceBuilds() => OnUi(() =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using PluginsPage page = new();

            // 1. Healthy active build: shows "Current build", success tone, no error surface.
            PluginCatalogEntry activeEntry = Entry("cand-active", Release("aaaaaaaaaaaa", "1.2.0", "cand-active"),
                Candidate("aaaaaaaaaaaa", "1.2.0", "cand-active"), enabled: true);
            PluginEntryPresentation activeView = PluginEntryPresentation.Create(activeEntry);
            page.RenderLifecycle(activeEntry, activeView);
            page.RefreshPluginAttention(activeEntry, activeView);
            Assert.Equal(Texts.T("plugins.state.active"), page.FindControl<TextBlock>("PluginStatusTitle")!.Text);
            Assert.Contains("workspace-status-success", page.FindControl<TextBlock>("PluginStatusTitle")!.Classes);
            Assert.DoesNotContain("plugin-status-error", page.FindControl<Border>("PluginStatusCard")!.Classes);
            Assert.Equal(
                Texts.T("plugins.build.currentFacts", "aaaaaaaaaa", "1.2.0", Texts.T("plugins.build.dateUnknown"), Texts.T("plugins.build.origin.bundled")),
                page.FindControl<TextBlock>("PluginStatusBuild")!.Text);

            // 2. Inspecting an older local .cs candidate while another build is active: shows the inspected candidate's own build & Local origin.
            PluginCatalogEntry olderEntry = Entry("cand-older", Release("aaaaaaaaaaaa", "1.2.0", "cand-active"),
                Candidate("bbbbbbbbbbbb", "1.1.0", "cand-older", "/local/older.cs"), enabled: true, sourcePath: "/local/older.cs");
            PluginEntryPresentation olderView = PluginEntryPresentation.Create(olderEntry);
            page.RenderLifecycle(olderEntry, olderView);
            page.RefreshPluginAttention(olderEntry, olderView);
            Assert.Equal(Texts.T("plugins.list.chooseBuild"), page.FindControl<TextBlock>("PluginStatusTitle")!.Text);
            Assert.DoesNotContain("workspace-status-success", page.FindControl<TextBlock>("PluginStatusTitle")!.Classes);
            Assert.Equal(
                Texts.T("plugins.build.facts", "bbbbbbbbbb", "1.1.0", Texts.T("plugins.build.dateUnknown"), Texts.T("plugins.build.origin.local")),
                page.FindControl<TextBlock>("PluginStatusBuild")!.Text);

            // 3. Disabled plugin that never ran: never calls its candidate "Current build".
            PluginCatalogEntry disabledEntry = Entry("cand-disabled", null,
                Candidate("cccccccccccc", "1.0.0", "cand-disabled"), enabled: false);
            PluginEntryPresentation disabledView = PluginEntryPresentation.Create(disabledEntry);
            page.RenderLifecycle(disabledEntry, disabledView);
            page.RefreshPluginAttention(disabledEntry, disabledView);
            Assert.Equal(Texts.T("plugins.state.disabled"), page.FindControl<TextBlock>("PluginStatusTitle")!.Text);
            Assert.DoesNotContain("workspace-status-success", page.FindControl<TextBlock>("PluginStatusTitle")!.Classes);
            Assert.DoesNotContain("workspace-error", page.FindControl<TextBlock>("PluginStatusTitle")!.Classes);
            Assert.Equal(
                Texts.T("plugins.build.facts", "cccccccccc", "1.0.0", Texts.T("plugins.build.dateUnknown"), Texts.T("plugins.build.origin.bundled")),
                page.FindControl<TextBlock>("PluginStatusBuild")!.Text);

            // 4. Marketplace package reports Marketplace origin instead of Bundled.
            PluginArtifact marketplaceArtifact = Artifact("dddddddddddd") with { MarketplacePackageId = "pkg.demo" };
            PluginCandidateSnapshot marketplaceCandidate = new("cand-mp", PluginId, marketplaceArtifact, Description("2.0.0"), true, null, "/marketplace/demo.plugin.json");
            PluginReleaseSnapshot marketplaceRelease = new("cand-mp", marketplaceArtifact, Description("2.0.0"),
                new("active-config", new("1", []), new Dictionary<string, SettingsSnapshot>()));
            PluginCatalogEntry marketplaceEntry = Entry("cand-mp", marketplaceRelease, marketplaceCandidate, enabled: true);
            PluginEntryPresentation marketplaceView = PluginEntryPresentation.Create(marketplaceEntry);
            Assert.Equal(
                Texts.T("plugins.build.currentFacts", "dddddddddd", "2.0.0", Texts.T("plugins.build.dateUnknown"), Texts.T("marketplace.title")),
                page.BuildFactsText(marketplaceEntry, marketplaceView));
        }
        finally { Texts.SetLanguage(previous); }
    });

    [Fact]
    public void StatusCardDistinguishesPendingSettingsFromBuildUpdatesAndSuppressesDuplicateHints() => OnUi(() =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using PluginsPage page = new();
            PluginReleaseSnapshot active = Release("samebuild001", "1.0.0", "cand-a");
            PluginReleaseSnapshot pendingConfig = Release("samebuild001", "1.0.0", "cand-a", configuration: "next-config");
            PluginCatalogEntry entry = Entry("cand-a", active, Candidate("samebuild001", "1.0.0", "cand-a"), pending: pendingConfig, enabled: true);
            PluginEntryPresentation view = PluginEntryPresentation.Create(entry);
            page.RenderLifecycle(entry, view);
            page.RefreshPluginAttention(entry, view);

            TextBlock title = page.FindControl<TextBlock>("PluginStatusTitle")!;
            Assert.Equal(PluginContentPresentation.DescribePending(PluginPendingKind.Configuration), title.Text);
            Assert.DoesNotContain("workspace-status-success", title.Classes);
            Assert.DoesNotContain("workspace-error", title.Classes);
            Assert.DoesNotContain("plugin-status-error", page.FindControl<Border>("PluginStatusCard")!.Classes);

            // Duplicate sdk-mismatch / generic problemHint lines are suppressed when already shown in PluginAttention.
            PluginCatalogEntry broken = Entry("cand-b", active,
                new("cand-b", PluginId, null, null, true, "Build failed.", "/plugins/broken.cs"), enabled: true);
            PluginEntryPresentation brokenView = PluginEntryPresentation.Create(broken);
            string filtered = PluginsPage.FilterStatusHint(brokenView, "Build failed.", Texts.T("plugins.step.next.fix"));
            Assert.DoesNotContain(Texts.T("plugins.problemHint"), filtered, StringComparison.Ordinal);
            Assert.Contains(Texts.T("plugins.activeVersionHint", "1.0.0"), filtered, StringComparison.Ordinal);

            // The outer Grid inside PluginStatusCard has no RowSpacing that would add ghost padding above hidden PluginStepChips.
            XDocument markup = XDocument.Parse(File.ReadAllText(Root("Desktop/Views/Plugins/PluginsPage.axaml")));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement card = Assert.Single(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == "PluginStatusCard");
            XElement grid = Assert.Single(card.Elements());
            Assert.Null(grid.Attribute("RowSpacing"));
        }
        finally { Texts.SetLanguage(previous); }
    });

    private static void OnUi(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        test();
    });

    private static PluginDescription Description(string version = "1.0.0") =>
        new(PluginId, "UX gaps fixture", version, SdkContract.Version, "Reads a fixture source.", [], [], new("1", []), []);

    private static PluginArtifact Artifact(string execution) =>
        new("compile-" + execution, execution, "/fixture/" + execution + ".dll", "assembly-hash", "sdk-hash", "compiler-hash", []);

    private static PluginReleaseSnapshot Release(string execution, string version, string candidateId, string configuration = "active-config") =>
        new(candidateId, Artifact(execution), Description(version), new(configuration, new("1", []), new Dictionary<string, SettingsSnapshot>()));

    private static PluginCandidateSnapshot Candidate(string execution, string version, string candidateId, string? path = null) =>
        new(candidateId, PluginId, Artifact(execution), Description(version), true, null, path ?? "/bundled/" + candidateId + ".plugin.json");

    private static PluginCatalogEntry Entry(string key, PluginReleaseSnapshot? active, PluginCandidateSnapshot candidate,
        PluginReleaseSnapshot? pending = null, bool enabled = true, string? sourcePath = null)
    {
        PluginActivationSnapshot state = new(PluginId, enabled, 1, active?.CandidateId ?? candidate.CandidateId,
            active, pending, null, null, [candidate], null);
        return new(key, PluginId, candidate.CandidateId, sourcePath,
            candidate.Description ?? active?.Description, state, candidate, Array.Empty<PluginBuildDiagnostic>());
    }

    private static string Root(string path, [CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../..", path));
}
