using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PluginPageUxGapsTests
{
    private const string PluginId = "fixture.ux.gaps";

    [Theory]
    [InlineData(760)]
    [InlineData(1380)]
    public void MissingServicesCenterTheRetryAndRestoreTheSplitWhenServicesReturn(int width) => OnUiAsync(async () =>
    {
        using TempDirectory temp = new();
        PluginProfileStore store = new(temp.Path);
        using PluginsPage page = new();
        Window window = Show(page, width);
        try
        {
            await page.ActivateMergedAsync(SourcesPluginsFilter.AllPlugins);
            Layout(window);
            WorkspaceEmptyState state = page.FindControl<WorkspaceEmptyState>("PluginServicesError")!;
            Grid split = page.FindControl<Grid>("PluginSplit")!;
            Button retry = Assert.IsType<Button>(state.Action);
            Assert.False(split.IsEffectivelyVisible);
            Assert.False(page.FindControl<Control>("PluginErrorBanner")!.IsEffectivelyVisible);
            Assert.True(state.IsEffectivelyVisible && retry.IsFocused);
            Assert.Equal(Texts.T("plugins.unavailable"), state.Sentence!.Text);
            Assert.Equal(Texts.T("detail.infoRetry"), retry.Content);
            Point center = state.TranslatePoint(new Point(state.Bounds.Width / 2, state.Bounds.Height / 2), page)!.Value;
            Assert.InRange(center.X, page.Bounds.Width / 2 - 1, page.Bounds.Width / 2 + 1);

            int attempts = 0;
            page.GetManagementServices = () => ++attempts == 1 ? null : CreatePassiveServices(store, temp.Path);
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(retry.IsFocused && state.IsEffectivelyVisible);
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => page.HasPluginInventory, "the restored plugin inventory");
            Layout(window);
            Assert.Equal(2, attempts);
            Assert.True(split.IsEffectivelyVisible);
            Assert.False(state.IsEffectivelyVisible);
            Control focus = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
            Assert.True(focus.IsEffectivelyVisible && page.IsVisualAncestorOf(focus));
        }
        finally { window.Close(); }
    });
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
            Border card = page.FindControl<Border>("PluginStatusCard")!;
            Assert.DoesNotContain("plugin-status-error", card.Classes);
            TextBlock pendingHint = page.FindControl<TextBlock>("PluginLifecycleNext")!;
            Assert.True(pendingHint.IsVisible);
            Assert.Equal(Texts.T("plugins.step.next.saved"), pendingHint.Text);

            // With the chips collapsed, the pending hint ends at the card's bottom inset.
            Assert.False(page.FindControl<WrapPanel>("PluginStepChips")!.IsVisible);
            card.Measure(new Size(460, 500));
            card.Arrange(new Rect(card.DesiredSize));
            Assert.True(pendingHint.Bounds.Height > 0);
            double hintBottom = pendingHint.TranslatePoint(new Point(0, pendingHint.Bounds.Height), card)!.Value.Y;
            double bottomInset = card.Bounds.Height - hintBottom;
            Assert.Equal(card.Padding.Bottom + card.BorderThickness.Bottom, bottomInset, precision: 0);

            // Duplicate sdk-mismatch / generic problemHint lines are suppressed when already shown in PluginAttention.
            PluginCatalogEntry broken = Entry("cand-b", active,
                new("cand-b", PluginId, null, null, true, "Build failed.", "/plugins/broken.cs"), enabled: true);
            PluginEntryPresentation brokenView = PluginEntryPresentation.Create(broken);
            string filtered = PluginsPage.FilterStatusHint(brokenView, "Build failed.", Texts.T("plugins.step.next.fix"));
            Assert.DoesNotContain(Texts.T("plugins.problemHint"), filtered, StringComparison.Ordinal);
            Assert.Contains(Texts.T("plugins.activeVersionHint", "1.0.0"), filtered, StringComparison.Ordinal);
        }
        finally { Texts.SetLanguage(previous); }
    });

    [Theory]
    [InlineData("unavailable", null, "Scheduled to use its own process at the next start")]
    [InlineData("unavailable", 4821, "Scheduled to use its own process at the next start")]
    [InlineData("ready", 4821, "Runs in its own process after repeated crashes")]
    public void CrashIsolationStatusDistinguishesPlannedAndLiveProcesses(string state, int? pid, string expected) => OnUi(() =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using PluginsPage page = new();
            const string execution = "aaaaaaaaaaaa";
            PluginReleaseSnapshot release = Release(execution, "1.0.0", "cand-a");
            PluginCatalogEntry entry = Entry("cand-a", release, Candidate(execution, "1.0.0", "cand-a"), enabled: true);
            PluginWorkerSnapshot worker = new(new("slot-a", execution, release.Configuration.Revision),
                state, pid, null, null, []) { IsCrashIsolated = true };
            PluginEntryPresentation view = PluginEntryPresentation.Create(entry, [new(PluginId, worker)]);

            page.RefreshPluginAttention(entry, view);
            TextBlock workerLine = page.FindControl<TextBlock>("PluginStatusWorker")!;
            Assert.True(workerLine.IsVisible);
            Assert.Equal(expected, workerLine.Text);
            Assert.Equal(expected, AutomationProperties.GetName(workerLine));
        }
        finally { Texts.SetLanguage(previous); }
    });

    [Fact]
    public void OlderBuildsStartCollapsedResetOnReopenAndLabelPendingAndShownBuildsAccurately() => OnUiAsync(async () =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        PluginProfileStore store = new(temp.Path);
        PluginCandidateObservation current = Observation("cand-current", "111111111111", "1.2.0", Path.Combine(temp.Path, "current.cs"));
        PluginCandidateObservation pending = Observation("cand-pending", "222222222222", "1.3.0", Path.Combine(temp.Path, "pending.cs"));
        PluginCandidateObservation older = Observation("cand-older", "333333333333", "1.0.0", Path.Combine(temp.Path, "older.cs"));
        PluginProfileSnapshot state = await store.ApplyStartupAsync([current], 0);
        state = await store.ObserveCandidateAsync(pending, state.Revision);
        state = await store.ObserveCandidateAsync(older, state.Revision);
        await store.SelectCandidateAsync(PluginId, pending.CandidateId, state.Revision);

        PluginInstallationCandidate[] files =
        [
            new(current.CandidateId, current.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>()),
            new(pending.CandidateId, pending.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>()),
            new(older.CandidateId, older.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>())
        ];
        PluginManagementServices services = CreatePassiveServices(store, temp.Path, files);
        using PluginsPage page = new();
        Window window = Show(page, width: 1414);
        try
        {
            page.Attach(services);
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            await page.ActivateAsync();
            page.Select(current.CandidateId);
            window.UpdateLayout();

            Assert.True(page.FindControl<StackPanel>("PluginFilesPanel")!.IsVisible);
            Assert.Equal(Texts.T("plugins.files", 3), page.FindControl<TextBlock>("PluginFilesHeading")!.Text);
            Expander olderExpander = page.FindControl<Expander>("PluginOlderBuildsExpander")!;
            Assert.True(olderExpander.IsVisible);
            Assert.False(olderExpander.IsExpanded);
            Assert.Equal(Texts.T("plugins.build.older", 1), page.FindControl<TextBlock>("PluginOlderBuildsHeading")!.Text);

            Button[] topButtons = page.FindControl<StackPanel>("PluginFileChoices")!.Children.OfType<Button>().ToArray();
            Button[] olderButtons = page.FindControl<StackPanel>("PluginOlderBuilds")!.Children.OfType<Button>().ToArray();
            Assert.Equal(2, topButtons.Length);
            Assert.Single(olderButtons);

            // Current build is marked as shown; the pending build says "Saved for next start" rather than "Selected file".
            string currentName = AutomationProperties.GetName(topButtons[0])!;
            string pendingName = AutomationProperties.GetName(topButtons[1])!;
            string olderName = AutomationProperties.GetName(olderButtons[0])!;
            Assert.Contains(Texts.T("plugins.candidate.current"), currentName, StringComparison.Ordinal);
            Assert.EndsWith(" · " + Texts.T("plugins.fileShown"), currentName, StringComparison.Ordinal);
            Assert.Contains(Texts.T("plugins.pending"), pendingName, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("plugins.candidate.selected"), pendingName, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("plugins.candidate.selected"), olderName, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("plugins.fileShown"), olderName, StringComparison.Ordinal);

            // Build labels reserve the same inset even when a row has no icon.
            olderExpander.IsExpanded = true;
            Layout(window);
            double firstInset = LabelInset(topButtons[0]);
            Assert.True(firstInset > 0);
            foreach (Button choice in topButtons.Skip(1).Concat(olderButtons))
                Assert.Equal(firstInset, LabelInset(choice), precision: 0);

            // Re-opening after closing detail starts collapsed again.
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            page.Select(current.CandidateId);
            Assert.False(olderExpander.IsExpanded);

            // Opening directly onto an older build reveals the older builds expander and displays that build's facts.
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            page.Select(older.CandidateId);
            Assert.True(olderExpander.IsExpanded);
            Assert.Contains("3333333333", page.FindControl<TextBlock>("PluginStatusBuild")!.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("1111111111", page.FindControl<TextBlock>("PluginStatusBuild")!.Text, StringComparison.Ordinal);
            Button shownOlder = Assert.Single(page.FindControl<StackPanel>("PluginOlderBuilds")!.Children.OfType<Button>());
            Assert.EndsWith(" · " + Texts.T("plugins.fileShown"), AutomationProperties.GetName(shownOlder), StringComparison.Ordinal);
            TextBlock shownOlderLabel = Assert.IsType<Grid>(shownOlder.Content).Children.OfType<TextBlock>().Single();
            Assert.Equal(FontWeight.SemiBold, shownOlderLabel.FontWeight);

            static double LabelInset(Button button)
            {
                Assert.True(button.IsEffectivelyVisible);
                var label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>());
                Assert.True(label.Bounds.Width > 0);
                return label.TranslatePoint(default, button)!.Value.X;
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    [Fact]
    public void RepairAndBuildActionsStayReachableInTheMenuAndStatusCard() => OnUiAsync(async () =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        // Start with one healthy active plugin and one never-activated disabled plugin.
        PluginProfileStore store = new(temp.Path, id => id == PluginId);
        const string disabledPluginId = "fixture.ux.disabled";
        PluginCandidateObservation activeObs = Observation("cand-healthy", "444444444444", "1.0.0", Path.Combine(temp.Path, "healthy.cs"));
        PluginCandidateObservation disabledObs = Observation("cand-off", "555555555555", "1.0.0", Path.Combine(temp.Path, "off.cs"), disabledPluginId);
        PluginCandidateObservation olderObs = Observation("cand-old-healthy", "666666666666", "0.9.0", Path.Combine(temp.Path, "old.cs"));
        PluginProfileSnapshot state = await store.ApplyStartupAsync([activeObs, disabledObs], 0);
        await store.ObserveCandidateAsync(olderObs, state.Revision);

        bool simulateSdkMismatch = false;
        PluginManagementServices services = new(store, new PassiveCompiler(), new PassiveInventory(
            new PluginInstallationCandidate(activeObs.CandidateId, activeObs.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>()),
            new PluginInstallationCandidate(olderObs.CandidateId, olderObs.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>()),
            new PluginInstallationCandidate(disabledObs.CandidateId, disabledObs.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>())),
            temp.Path,
            (_, _) => throw new InvalidOperationException("Passive UX test described a worker."),
            (_, _, _) => throw new InvalidOperationException("Passive UX test started a worker."),
            (_, _, _, _, _) => throw new InvalidOperationException("Passive UX test probed a source."))
        {
            HasSdkMismatch = (id, _) => simulateSdkMismatch && id == PluginId
        };

        using PluginsPage page = new();
        Window window = Show(page, width: 1414);
        try
        {
            page.Attach(services);
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            await page.ActivateAsync();

            WrapPanel statusActions = page.FindControl<WrapPanel>("PluginStatusActions")!;
            Button selectCandidate = page.FindControl<Button>("PluginSelectCandidate")!;
            Button reviewRepair = page.FindControl<Button>("PluginReviewRepair")!;
            Button sdkButton = page.FindControl<Button>("PluginApproveSdkTransition")!;

            Assert.False(page.HasPendingBundledRepairs());

            // Healthy active build: zero primary buttons in status card; status action row collapses.
            page.Select(activeObs.CandidateId);
            Assert.False(selectCandidate.IsVisible);
            Assert.False(reviewRepair.IsVisible);
            Assert.False(sdkButton.IsVisible);
            Assert.False(statusActions.IsVisible);

            // Disabled never-activated plugin already pointing at its selected build: no redundant "Use this version" button.
            page.Select(disabledObs.CandidateId);
            Assert.False(selectCandidate.IsVisible);
            Assert.False(statusActions.IsVisible);

            // Selecting an older alternative build exposes exactly one primary action ("Use this version next start").
            page.Select(olderObs.CandidateId);
            Assert.True(selectCandidate.IsVisible);
            Assert.False(reviewRepair.IsVisible);
            Assert.False(sdkButton.IsVisible);
            Assert.True(statusActions.IsVisible);

            // A mismatch leaves Review actionable in the detail card and the page menu.
            simulateSdkMismatch = true;
            await page.RefreshAsync();
            page.Select(activeObs.CandidateId);
            Layout(window);
            Assert.True(page.HasPendingBundledRepairs());
            Assert.True(reviewRepair.IsEffectivelyVisible);
            Assert.True(reviewRepair.IsEffectivelyEnabled);
            Assert.True(reviewRepair.Focus());
            Assert.Equal(Texts.T("plugins.repair.review"), AutomationProperties.GetName(reviewRepair));
            Assert.False(selectCandidate.IsVisible);
            Assert.False(sdkButton.IsVisible);
            Assert.True(statusActions.IsVisible);
            Button more = page.FindControl<Button>("PluginsMoreButton")!;
            Assert.True(more.IsEffectivelyVisible && more.IsEffectivelyEnabled);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = Assert.IsType<ContextMenu>(page.PluginSurfaceMenu);
            Assert.True(menu.IsOpen);
            MenuItem review = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "plugins.repair.review"));
            Assert.True(review.IsEnabled);
            Assert.True(review.Command!.CanExecute(review.CommandParameter));
            menu.Close();
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    [Fact]
    public void WidthAndReadingMeasureSpanEmptyStatesKeepScrollBoundedAndStackNarrowOverviewRows() => OnUiAsync(async () =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        PluginProfileStore store = new(temp.Path);
        PluginCandidateObservation sourceObs = Observation("cand-source", "777777777777", "1.0.0", Path.Combine(temp.Path, "source.cs"));
        await store.ApplyStartupAsync([sourceObs], 0);
        PluginManagementServices services = CreatePassiveServices(store, temp.Path,
            new PluginInstallationCandidate(sourceObs.CandidateId, sourceObs.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>()));

        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        Window window = Show(sources, width: 1414);
        try
        {
            plugins.Attach(services);
            await sources.ActivateAsync();
            DesktopSessionView session = new([], [], [], DesktopSessionState.Ready, null);
            ProviderDescriptor healthy = new("healthy-width", "Healthy Source", new Uri("https://healthy-width.example.test/"),
                ProviderCapabilities.ThreadWatch, ["healthy-width.example.test"], null, true);
            sources.Refresh([healthy], session, true);
            window.UpdateLayout();

            // Detail scroll viewer disables horizontal scrollbar so prose wraps inside the pane.
            Assert.Equal(ScrollBarVisibility.Disabled, plugins.FindControl<ScrollViewer>("PluginDetailsPane")!.HorizontalScrollBarVisibility);

            // Empty ImageFilters category in wide mode spans both columns instead of cramping into 360 dip.
            plugins.SetFilter(SourcesPluginsFilter.ImageFilters);
            window.UpdateLayout();
            Grid listPane = plugins.FindControl<Grid>("PluginListPane")!;
            var empty = plugins.FindControl<MeowChan.Desktop.Controls.WorkspaceEmptyState>("PluginsEmptyState")!;
            Assert.True(empty.IsVisible);
            Assert.NotNull(empty.Mascot);
            Assert.Equal(Texts.T("emptyState.plugins.title"), empty.Title);
            Assert.False(string.IsNullOrWhiteSpace(empty.Sentence!.Text));
            Assert.Equal(2, Grid.GetColumnSpan(listPane));
            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            window.UpdateLayout();
            Assert.Equal(1, Grid.GetColumnSpan(listPane));

            // Wide overview uses the available pane width (> 820 dip at 1414 px).
            plugins.SetFilter(SourcesPluginsFilter.Sources);
            window.UpdateLayout();
            Border overviewPanel = sources.FindControl<Border>("SourceOverviewPanel")!;
            Assert.True(overviewPanel.IsEffectivelyVisible);
            Assert.True(overviewPanel.Bounds.Width > 820);

            // Narrow healthy summary announces the all-good sentence instead of a blank triangle.
            window.Width = 800;
            Layout(window);
            ToggleButton disclosure = sources.FindControl<ToggleButton>("SourceOverviewDisclosure")!;
            TextBlock summary = sources.FindControl<TextBlock>("SourceOverviewSummary")!;
            Assert.True(disclosure.IsEffectivelyVisible);
            // The installed second source lacks a live provider registration in this fixture.
            string expectedAllGood = Texts.T("sources.overview.allGood", 1, 2);
            Assert.Equal(expectedAllGood, AutomationProperties.GetName(disclosure));
            Assert.EndsWith(expectedAllGood, summary.Text, StringComparison.Ordinal);

            // WorkspaceStyles defines the 820-dip reading measure for prose blocks.
            string styles = File.ReadAllText(Root("Desktop/WorkspaceStyles.axaml"));
            Assert.Contains("TextBlock.plugin-prose, SelectableTextBlock.plugin-prose", styles, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            sources.EndLifetime();
            Texts.SetLanguage(previous);
        }
    });

    [Fact]
    public void CancellingOrSwappingServicesDuringListTogglePreservesStatusFocusAndClearsBusy() => OnUiAsync(async () =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        PluginProfileStore store = new(temp.Path);
        PluginCandidateObservation obs = Observation("cand-toggle", "888888888888", "1.0.0", Path.Combine(temp.Path, "toggle.cs"));
        PluginProfileSnapshot initial = await store.ApplyStartupAsync([obs], 0);
        PluginInstallationCandidate file = new(obs.CandidateId, obs.CandidatePath!, PluginCandidateKind.Source, 100, Array.Empty<PluginBuildDiagnostic>());
        PassiveInventory inventory = new(file);

        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<PluginProfileSnapshot> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ignoreCancellation = false;
        PluginManagementServices services = new(store, new PassiveCompiler(), inventory, temp.Path,
            (_, _) => throw new InvalidOperationException("Passive UX test described a worker."),
            (_, _, _) => throw new InvalidOperationException("Passive UX test started a worker."),
            (_, _, _, _, _) => throw new InvalidOperationException("Passive UX test probed a source."))
        {
            SetPluginEnabledAsync = async (_, _, _, token) =>
            {
                started.TrySetResult();
                try { return await gate.Task.WaitAsync(ignoreCancellation ? CancellationToken.None : token); }
                finally { exited.TrySetResult(); }
            }
        };

        using PluginsPage page = new();
        Window window = Show(page, width: 1414);
        try
        {
            page.Attach(services);
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            await page.ActivateAsync();
            Layout(window);

            PluginSelectionList pluginCards = page.FindControl<PluginSelectionList>("PluginCards")!;
            PluginListRow row = Assert.Single(pluginCards.Matches);
            ListBoxItem item = Assert.IsType<ListBoxItem>(pluginCards.Realized(row.Id));
            ToggleSwitch toggle = Assert.Single(item.GetVisualDescendants().OfType<ToggleSwitch>());

            int scansBeforeCancel = inventory.ScanCount;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(page.IsBusy);

            Button cancel = page.FindControl<Button>("PluginCancel")!;
            Assert.True(cancel.IsVisible);
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            TextBox search = page.FindControl<TextBox>("PluginListSearch")!;
            Assert.True(search.Focus());

            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Yield();
            Layout(window);
            await Task.Yield();
            Layout(window);

            Assert.False(page.IsBusy);
            Assert.Equal(Texts.T("plugins.cancelled"), page.FindControl<TextBlock>("PluginTestStatus")!.Text);
            Assert.True(search.IsFocused);
            Assert.Equal(scansBeforeCancel, inventory.ScanCount);

            // Swapping services while a list toggle is still running must never leave _busy stuck.
            started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
            gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ignoreCancellation = true;
            ListBoxItem itemAfterCancel = Assert.IsType<ListBoxItem>(pluginCards.Realized(row.Id));
            ToggleSwitch toggleAfterCancel = Assert.Single(itemAfterCancel.GetVisualDescendants().OfType<ToggleSwitch>());
            toggleAfterCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(page.IsBusy);

            page.Attach(CreatePassiveServices(store, temp.Path, file));
            Assert.False(page.IsBusy);
            Assert.True(search.Focus());
            gate.TrySetResult(initial);
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Yield();
            Layout(window);
            await Task.Yield();
            Layout(window);

            Assert.False(page.IsBusy);
            Assert.True(pluginCards.IsEnabled);
            Assert.True(search.IsFocused);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public void AbandonedListToggleRefreshCannotOverwriteItsSuccessor(bool deactivate, bool switchServices, bool refreshFails) => OnUiAsync(async () =>
    {
        TimeSpan deadline = TimeSpan.FromSeconds(5);
        using TempDirectory temp = new();
        PluginProfileStore store = new(temp.Path);
        PluginCandidateObservation obs = Observation("cand-refresh", "999999999999", "1.0.0", Path.Combine(temp.Path, "toggle.cs"));
        PluginProfileSnapshot initial = await store.ApplyStartupAsync([obs], 0);
        PluginInstallationCandidate file = new(obs.CandidateId, obs.CandidatePath!, PluginCandidateKind.Source, 100, []);
        BlockedRefreshInventory inventory = new(file);
        PluginManagementServices services = new(store, new PassiveCompiler(), inventory, temp.Path,
            (_, _) => throw new InvalidOperationException("Unexpected describe."),
            (_, _, _) => throw new InvalidOperationException("Unexpected worker."),
            (_, _, _, _, _) => throw new InvalidOperationException("Unexpected probe."))
        {
            SetPluginEnabledAsync = (_, _, _, _) => Task.FromResult(initial)
        };
        using PluginsPage page = new();
        Window window = Show(page, width: 1414);
        Task? toggle = null;
        try
        {
            page.Attach(services);
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            // Load explicitly, without the background timer: only the toggle owns the blocked read.
            await page.RefreshAsync();
            Layout(window);
            PluginSelectionList cards = page.FindControl<PluginSelectionList>("PluginCards")!;
            PluginListRow row = Assert.Single(cards.Matches);
            int publications = 0;
            page.CatalogChanged += (_, _) => publications++;

            ListBoxItem item = Assert.IsType<ListBoxItem>(cards.Realized(row.Id));
            ToggleSwitch origin = Assert.Single(item.GetVisualDescendants().OfType<ToggleSwitch>());
            var toggleMethod = typeof(PluginsPage).GetMethod("ToggleListRowAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            toggle = Assert.IsAssignableFrom<Task>(toggleMethod.Invoke(page, [cards, row, origin]));
            await inventory.Entered.Task.WaitAsync(deadline);
            Assert.False(toggle.IsCompleted);
            Assert.True(page.IsBusy);

            if (deactivate)
                page.Deactivate();
            else if (switchServices)
                page.Attach(CreatePassiveServices(store, temp.Path, file));
            else
                page.FindControl<Button>("PluginCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TextBox search = page.FindControl<TextBox>("PluginListSearch")!;
            Assert.True(search.Focus());

            Assert.False(page.IsBusy);
            Assert.True(cards.IsEnabled);
            Assert.Equal(0, publications);
            bool newEnabled = row.Enabled != true;
            await store.SetEnabledAsync(PluginId, newEnabled, initial.Revision);
            await page.RefreshAsync().WaitAsync(deadline);
            Assert.False(toggle.IsCompleted);
            Assert.Equal(1, publications);
            Assert.Equal<bool?>(newEnabled, Assert.Single(cards.Matches).Enabled);

            inventory.Release.TrySetResult(refreshFails);
            await toggle.WaitAsync(deadline);
            Layout(window);

            Assert.False(page.IsBusy);
            Assert.True(cards.IsEnabled);
            Assert.Equal(1, publications);
            Assert.Equal<bool?>(newEnabled, Assert.Single(cards.Matches).Enabled);
            Assert.True(string.IsNullOrEmpty(page.FindControl<TextBlock>("PluginPageError")!.Text));
            Assert.True(search.IsFocused);
            if (!deactivate && !switchServices)
                Assert.Equal(Texts.T("plugins.cancelled"), page.FindControl<TextBlock>("PluginTestStatus")!.Text);
        }
        finally
        {
            inventory.Release.TrySetResult(false);
            try { if (toggle is not null) await toggle.WaitAsync(deadline); }
            finally { window.Close(); }
        }
    });

    private static void OnUi(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        test();
    });

    private static void OnUiAsync(Func<Task> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(test());
    });

    private static Window Show(Control content, double width = 1414, double height = 850)
    {
        Window window = new() { Width = width, Height = height, Content = content, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        Layout(window);
        return window;
    }

    private static void Layout(TopLevel root)
    {
        Dispatcher.UIThread.RunJobs();
        root.UpdateLayout();
    }

    private static PluginCandidateObservation Observation(string candidateId, string execution, string version, string path, string? pluginId = null) =>
        new(candidateId, pluginId ?? PluginId, Artifact(execution), Description(version, pluginId), CandidatePath: path);

    internal static async Task AttachLayoutFixtureAsync(PluginsPage page, string directory)
    {
        Directory.CreateDirectory(directory);
        PluginProfileStore store = new(directory);
        PluginCandidateObservation observation = Observation("layout-fixture", "777777777777", "1.0.0", Path.Combine(directory, "fixture.cs"));
        await store.ApplyStartupAsync([observation], 0);
        page.Attach(CreatePassiveServices(store, directory,
            new PluginInstallationCandidate(observation.CandidateId, observation.CandidatePath!, PluginCandidateKind.Source, 100, [])));
        await page.ActivateMergedAsync(SourcesPluginsFilter.AllPlugins);
    }

    private static PluginManagementServices CreatePassiveServices(PluginProfileStore store, string directory,
        params PluginInstallationCandidate[] files) =>
        new(store, new PassiveCompiler(), new PassiveInventory(files), directory,
            (_, _) => throw new InvalidOperationException("Passive UX test described a worker."),
            (_, _, _) => throw new InvalidOperationException("Passive UX test started a worker."),
            (_, _, _, _, _) => throw new InvalidOperationException("Passive UX test probed a source."));

    private static SourceDescription Source(string id = "ux-fixture-source", string name = "UX Fixture Source")
    {
        string host = id + ".example.test";
        return new(id, name, new Uri("https://" + host + "/"),
            SourceCapabilities.ThreadRead | SourceCapabilities.OriginalMedia,
            [new UrlRoute(SourceResourceKind.Thread, host, "/{board}/thread/{thread}", IsCanonical: true)],
            [new HttpHostDeclaration(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
            new("1", []));
    }

    private static PluginDescription Description(string version = "1.0.0", string? pluginId = null) =>
        new(pluginId ?? PluginId, "UX gaps fixture", version, SdkContract.Version, "Reads a fixture source.",
            [Source((pluginId ?? PluginId).Replace('.', '-') + "-site", "UX Fixture Source")], [], new("1", []), []);

    private sealed class PassiveInventory(params PluginInstallationCandidate[] candidates) : IPluginInstallationInventory
    {
        private int _scans;
        public int ScanCount => Volatile.Read(ref _scans);
        public Task<PluginInventory> ScanAsync(string directory, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scans);
            return Task.FromResult(new PluginInventory(candidates, false, Array.Empty<PluginBuildDiagnostic>()));
        }
    }

    private sealed class BlockedRefreshInventory(PluginInstallationCandidate candidate) : IPluginInstallationInventory
    {
        private int _scans;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PluginInventory> ScanAsync(string directory, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _scans) == 2)
            {
                Entered.TrySetResult();
                // Force the stale dependency to finish even after the caller cancelled.
                if (await Release.Task) throw new IOException("Controlled catalog read failure.");
            }
            return new([candidate], false, []);
        }
    }

    private sealed class PassiveCompiler : IPluginCompilationService
    {
        private static InvalidOperationException Fail() => new("Passive UX test invoked compilation.");
        public Task<PluginBuildResult> BuildAsync(string sourcePath, IReadOnlyList<PluginResourceInput>? resources = null,
            CancellationToken cancellationToken = default) => throw Fail();
        public Task<PluginArtifact?> FindArtifactAsync(string executionRevision, CancellationToken cancellationToken = default) => throw Fail();
        public Task<PluginCacheCleanupResult> CleanupAsync(IReadOnlySet<string> retainedExecutionRevisions,
            IReadOnlySet<string> retainedCompilationFingerprints, TimeSpan minimumAge,
            CancellationToken cancellationToken = default) => throw Fail();
    }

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
