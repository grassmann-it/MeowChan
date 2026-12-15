using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginHost.Contracts;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// INT-R10 native acceptance for the reworked Sources &amp; Plugins page:
/// 1) Truthful status card for active, older/alternate, disabled, and pending-configuration builds;
/// 2) Older builds expander starts collapsed, resets on reopen, and opens when selecting an older build;
/// 3) Conditional primary emphasis on PluginsReviewRepairs and hidden redundant build CTA on disabled plugins;
/// 4) Empty filtered state spans both columns at wide widths (Grid.ColumnSpan == 2);
/// 5) Multi-slot shared worker host visibility in Sources overview, Plugins overview, and Status card (1414/1920/860 dip).
/// Passive fixture only; zero compilation, describe, worker launch or network activity.
/// </summary>
internal static class PluginPageV120Checks
{
    internal static async Task RunAsync(MainWindow window)
    {
        string root = Path.Combine(Config.GetConfigDirectory(), "plugin-page-v120");
        PluginUxFixture fixture = await PluginUxFixture.CreateAsync(root);
        await fixture.AddSecondSourceFileAsync(observeOnly: true);

        string activeExecution = fixture.Source.Artifact!.ExecutionRevision;
        string activeConfig = (await fixture.Store.ReadAsync()).Plugins
            .Single(plugin => plugin.PluginId == PluginUxFixture.SourcePluginId).Active!.Configuration.Revision;

        IReadOnlyList<PluginProductionWorkerSnapshot> liveWorkers = Array.Empty<PluginProductionWorkerSnapshot>();
        PluginManagementServices services = new(
            fixture.Store,
            fixture.Services.Compiler,
            fixture.Services.Inventory,
            fixture.Services.PluginDirectory,
            fixture.Services.DescribeTestAsync,
            fixture.Services.StartTestWorkerAsync,
            fixture.Services.ProbeAsync)
        {
            SetPluginEnabledAsync = fixture.Services.SetPluginEnabledAsync,
            GetProductionWorkerSnapshots = () => liveWorkers,
            GetSharedPluginsPerWorker = () => 8
        };

        SourcesPage sources = MergedSourcesSmoke.Create(services, out PluginsPage page);
        ContentControl host = MergedSourcesSmoke.EnsureSourcesHost(window);
        object? retained = host.Content;
        string originalLanguage = Texts.Language;
        string originalMode = window.SessionHost.Config.WorkspaceMode;
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        host.Content = sources;

        try
        {
            Texts.SetLanguage("en");
            await PresentationChecks.SwitchModeAsync(window, "Simple");
            page.ApplyWorkView(WorkView.Simple, viewChanged: true);
            await WorkViewCaptures.ResizeAsync(window, 1414, 920);
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
            await sources.ActivateAsync();
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();

            // 1. Sources overview displays idle multi-slot policy before workers start.
            MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.Sources);
            await SmokeDispatcher.SettleAsync();
            window.UpdateLayout();
            Border sourceWorkersPanel = sources.FindControl<Border>("SourceOverviewWorkersPanel")!;
            StackPanel sourceWorkers = sources.FindControl<StackPanel>("SourceOverviewWorkers")!;
            Require(sourceWorkersPanel.IsVisible, "Sources overview hid SourceOverviewWorkersPanel.");
            Require(sourceWorkers.Children.OfType<TextBlock>().Any(text => text.Text == Texts.T("plugins.workerHost.idleShared", 8)),
                "Sources overview did not show the idle multi-slot worker policy (8 slots).");

            // 2. Live shared multi-slot host (PID 4821, 1/8 slots) updates Sources overview, Plugins overview and Status card.
            liveWorkers =
            [
                new PluginProductionWorkerSnapshot(
                    PluginUxFixture.SourcePluginId,
                    new PluginWorkerSnapshot(new PluginWorkerIdentity("slot-1", activeExecution, activeConfig), "ready", 4821, null, null, [])
                    {
                        SharingGroup = "bundled-sources",
                        SlotCapacity = 8
                    })
            ];
            await page.RefreshAsync();
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();

            string expectedSharedRow = Texts.T("plugins.workerHost.sharedRow", 4821, 1, 8, "Discussion source");
            Require(sourceWorkers.Children.OfType<TextBlock>().Any(text => text.Text == expectedSharedRow),
                "Sources overview did not render the shared multi-slot worker row.");

            // Wide AllPlugins without selection: PluginOverviewPanel fills right column while PluginDetailCard stays closed.
            MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.AllPlugins);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Border overviewPanel = page.FindControl<Border>("PluginOverviewPanel")!;
            Border detailCard = page.FindControl<Border>("PluginDetailCard")!;
            Button reviewRepairs = page.FindControl<Button>("PluginsReviewRepairs")!;
            Require(!detailCard.IsVisible && overviewPanel.IsVisible,
                "Wide AllPlugins without selection did not show PluginOverviewPanel while keeping PluginDetailCard closed.");
            Require(!reviewRepairs.Classes.Contains("primary"),
                "PluginsReviewRepairs carried primary emphasis although no bundled repairs are pending.");
            StackPanel pluginOverviewWorkers = page.FindControl<StackPanel>("PluginOverviewWorkers")!;
            Require(pluginOverviewWorkers.Children.OfType<TextBlock>().Any(text => text.Text == expectedSharedRow),
                "Plugins overview panel did not render the shared worker host row.");
            Program.CaptureWindow(window, "smoke-plugin-v120-overview-1414.png");

            // 3. Empty filtered state spans both columns in wide layout, then returns to 1 column when cleared.
            TextBox search = page.FindControl<TextBox>("PluginListSearch")!;
            Grid listPane = page.FindControl<Grid>("PluginListPane")!;
            Control emptyState = page.FindControl<Control>("PluginsEmptyState")!;
            search.Text = "zzz-no-matching-plugin";
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Require(emptyState.IsVisible && Grid.GetColumnSpan(listPane) == 2 && !overviewPanel.IsVisible,
                $"Filtered empty state did not span both columns: empty={emptyState.IsVisible}, span={Grid.GetColumnSpan(listPane)}.");
            search.Text = string.Empty;
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Require(!emptyState.IsVisible && Grid.GetColumnSpan(listPane) == 1,
                $"Clearing filter did not restore single-column list span: span={Grid.GetColumnSpan(listPane)}.");

            // 4. Active build: truthful status card, shared worker line, older builds expander starts collapsed.
            page.Select(PluginUxFixture.SourceKey);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();

            TextBlock statusTitle = page.FindControl<TextBlock>("PluginStatusTitle")!;
            TextBlock statusBuild = page.FindControl<TextBlock>("PluginStatusBuild")!;
            TextBlock statusWorker = page.FindControl<TextBlock>("PluginStatusWorker")!;
            Border statusCard = page.FindControl<Border>("PluginStatusCard")!;
            Expander olderBuilds = page.FindControl<Expander>("PluginOlderBuildsExpander")!;

            Require(statusTitle.Text == Texts.T("plugins.state.active") && statusTitle.Classes.Contains("workspace-status-success"),
                $"Active plugin status card title/tone mismatch: '{statusTitle.Text}'.");
            Require(!statusCard.Classes.Contains("plugin-status-error"),
                "Healthy active plugin status card carried error styling.");
            Require(statusBuild.Text?.StartsWith(Texts.T("plugins.build.currentFacts", "", "", "", "").Split(' ')[0], StringComparison.Ordinal) == true,
                $"Active build facts did not use currentFacts wording: '{statusBuild.Text}'.");
            Require(statusWorker.IsVisible && statusWorker.Text == Texts.T("plugins.workerHost.sharedAlone", 4821, 1, 8),
                $"Status card worker line mismatch: visible={statusWorker.IsVisible}, text='{statusWorker.Text}'.");
            Require(olderBuilds.IsVisible && !olderBuilds.IsExpanded,
                $"Older builds expander did not start collapsed: visible={olderBuilds.IsVisible}, expanded={olderBuilds.IsExpanded}.");
            Program.CaptureWindow(window, "smoke-plugin-v120-active-1414.png");

            // Expanding older builds resets to collapsed after category switch and reopen.
            olderBuilds.IsExpanded = true;
            MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.ImageFilters);
            await SmokeDispatcher.SettleAsync();
            MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.AllPlugins);
            await SmokeDispatcher.SettleAsync();
            page.Select(PluginUxFixture.SourceKey);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Require(!olderBuilds.IsExpanded,
                "Reopening a plugin group kept PluginOlderBuildsExpander expanded from an earlier visit.");

            // Selecting an older/alternate build after leaving the group opens PluginOlderBuildsExpander and drops success tone.
            page.Select(PluginUxFixture.FilterKey);
            await SmokeDispatcher.SettleAsync();
            page.Select(PluginUxFixture.SecondSourceKey);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Require(olderBuilds.IsExpanded,
                "Selecting an older/alternate build did not auto-expand PluginOlderBuildsExpander.");
            Require(!statusTitle.Classes.Contains("workspace-status-success"),
                "Inspecting an inactive alternate build kept green active success styling.");

            // 5. Disabled plugin: neutral disabled title, no redundant select-build primary CTA.
            page.Select(PluginUxFixture.FilterKey);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Button selectCandidate = page.FindControl<Button>("PluginSelectCandidate")!;
            Require(statusTitle.Text == Texts.T("plugins.state.disabled")
                && !statusTitle.Classes.Contains("workspace-status-success")
                && !statusTitle.Classes.Contains("workspace-error"),
                $"Disabled plugin status title/tone mismatch: '{statusTitle.Text}'.");
            Require(!selectCandidate.IsVisible,
                "Disabled plugin already pointing at its selected build still showed a redundant PluginSelectCandidate CTA.");

            // 6. Pending configuration change: truthful pending-settings title (not green active).
            await fixture.StageSettingsAsync();
            await page.RefreshAsync();
            page.Select(PluginUxFixture.SourceKey);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Require(statusTitle.Text == PluginContentPresentation.DescribePending(PluginPendingKind.Configuration)
                && !statusTitle.Classes.Contains("workspace-status-success"),
                $"Pending configuration status card mismatch: '{statusTitle.Text}'.");

            // 7. Wide (1920 when display fits) & Narrow (860) layout sanity: narrow Sources summary reports healthy status, PluginBack returns to list.
            if (FitsWorkingArea(window, 1920, 1000))
            {
                await WorkViewCaptures.ResizeAsync(window, 1920, 1000);
                await SmokeDispatcher.SettleAsync();
                window.UpdateLayout();
                Require(detailCard.IsVisible && listPane.IsVisible, "Wide 1920 layout did not keep both plugin panes visible.");
            }

            await WorkViewCaptures.ResizeAsync(window, 860, 760);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            Button back = page.FindControl<Button>("PluginBack")!;
            Require(back.IsEffectivelyVisible && !listPane.IsVisible,
                "Narrow 860 layout did not switch PluginsPage to single-pane detail view.");
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await SmokeDispatcher.SettleAsync();
            Require(listPane.IsVisible, "PluginBack did not return to the narrow plugin list.");

            MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.Sources);
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            TextBlock narrowSummary = sources.FindControl<TextBlock>("SourceOverviewSummary")!;
            Require(!string.IsNullOrWhiteSpace(narrowSummary.Text),
                "Narrow Sources overview summary rendered blank when healthy.");
            Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(sources.FindControl<Control>("SourceOverviewDisclosure")!)),
                "Narrow Sources overview disclosure lost its accessible name.");

            Require(fixture.ForbiddenCalls == 0,
                $"PluginPageV120Checks triggered {fixture.ForbiddenCalls} forbidden compiler/describe/worker/probe call(s).");
            Console.WriteLine("SMOKE plugin page v1.2.0: truthful status card, collapsed older builds, conditional primary actions, empty span and multi-slot worker host passed.");
        }
        finally
        {
            sources.EndLifetime();
            host.Content = retained;
            Texts.SetLanguage(originalLanguage);
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
            await PresentationChecks.SwitchModeAsync(window, originalMode);
            await WorkViewCaptures.ResizeAsync(window, originalWidth, originalHeight);
        }
    }

    private static bool FitsWorkingArea(MainWindow window, double width, double height)
    {
        if (window.Screens.ScreenFromWindow(window) is not { } screen) return false;
        double scale = Math.Max(1.0, window.RenderScaling);
        return screen.WorkingArea.Width / scale >= width + 16 && screen.WorkingArea.Height / scale >= height + 40;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
