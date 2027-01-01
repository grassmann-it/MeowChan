using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Installation;
using MeowChan.Tags;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ToolbarVisualIconAuditTests
{
    private static readonly Dictionary<string, string> TextExceptions = new()
    {
        ["TaggingGroup"] = "ComboBox for the queue scope.",
        ["TaggingFilter"] = "ComboBox for the queue state.",
        ["TaggingClearYes"] = "Explicit destructive confirmation.",
        ["TaggingClearNo"] = "Safe answer to the confirmation.",
        ["MediaSearchScope"] = "Search-field chip that displays the selected scope.",
        ["MediaSort"] = "ComboBox for the sort criterion.",
        ["PluginCategory"] = "ComboBox for the source or plugin category.",
        ["RuleWizardStepScope"] = "Numbered navigation through the wizard.",
        ["RuleWizardStepSettings"] = "Numbered navigation through the wizard.",
        ["RuleWizardStepReview"] = "Numbered navigation with a textual attention cue.",
        ["StatisticsSegmentTab"] = "Tab controlling the visible status page.",
        ["DiagnosticsSegmentTab"] = "Tab with a live problem-count badge.",
        ["PerformanceSegmentTab"] = "Tab controlling the live performance monitor.",
        ["ThreadsTab"] = "Tab controlling the visible download list.",
        ["BoardsTab"] = "Tab controlling the visible download list.",
        ["BooruWatchersTab"] = "Tab controlling the visible download list.",
        ["CancelResetButton"] = "Safe answer to the statistics reset prompt.",
        ["ConfirmResetButton"] = "Explicit destructive confirmation."
    };

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void TaggingActionsKeepTheirIconsAndAccessibleLabelsWhenCompacted(string language) => Run(() =>
    {
        Texts.SetLanguage(language);
        using TempDirectory profile = new();
        DesktopSessionHost session = new(profile.Path, []);
        TaggingPage page = new(session);
        using TestWindow window = new(page);
        try
        {
            TaggingLayoutRhythmTests.RenderSnapshot(page, new TagQueueSnapshot(1, 0, [], [TaggingLayoutRhythmTests.Item()], TagQueueLoadState.Ready));
            page.List.SelectedIndex = 0;
            Settle(window);
            Audit(page.Header, "TaggingStamp", "TaggingStart", "TaggingGroup", "TaggingFilter");
            Audit(page.Header, "TaggingSelectionTag", "TaggingSelectionDone", "TaggingSelectionMore", "TaggingSelectionClear");
            Assert.Equal(WorkspaceIcons.More, WorkspaceIcons.KeyOf(page.SelectionMoreButton.Content));
            Assert.Equal(CommandCatalog.Get(TaggingCommands.Tag).Icon, MenuIcons.KeyOf(Assert.IsAssignableFrom<IconLabel>(page.SelectionTagButton.Content).Icon));
            (string Id, string? Icon)[] groupCommands = [
                ("tagging.group.new", "plus"), ("tagging.group.rename", "edit-2"),
                ("tagging.group.delete", "x-circle"), ("tagging.group.checklist", "check-square")
            ];
            Assert.Equal(groupCommands, page.GroupManageMenuModel()!.Entries.Select(item => (item.Id, item.Icon)));
            for (int change = 0; change < 2; change++)
            {
                bool shown = page.ShowPreviewColumn;
                Button trigger = page.ColumnsButton;
                Assert.Equal(ViewFlyout.Icon, MenuIcons.KeyOf(Assert.IsAssignableFrom<IconLabel>(trigger.Content).Icon));
                page.TaggingView.Show(trigger);
                Settle(window);
                PopupContentAssertions.Rendered(page.TaggingView.Flyout.Popup, "Tagging View");
                ToggleSwitch preview = Assert.IsType<ToggleSwitch>(page.TaggingView.EditorOf("tagging.preview-column"));
                Assert.Equal(shown, preview.IsChecked);
                Assert.Equal(Texts.T("command.tagging.preview-column"), AutomationProperties.GetName(preview));
                ContextGestures.KeyStroke(preview, Key.Space, PhysicalKey.Space);
                page.TaggingView.Hide();
                Assert.Equal(!shown, page.ShowPreviewColumn);
            }

            bool compact = false;
            foreach (int width in new[] { 740, 700, 660, 620, 580 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Settle(window);
                if (!page.SelectionTagButton.IsEffectivelyVisible || !page.SelectionDoneButton.IsEffectivelyVisible
                    || LabelIsVisible(page.SelectionDoneButton)) continue;
                compact = true;
                break;
            }
            Assert.True(compact, "The selection keeps both actions inline as it compacts their labels.");
            foreach (Button button in new[] { page.SelectionTagButton, page.SelectionDoneButton, page.SelectionMoreButton })
            {
                Assert.True(HasRenderedIcon(button), button.Name);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(button) as string));
            }
            BooruReviewTestPlatform.Resize(window, 1600);
            Settle(window);
            Assert.True(LabelIsVisible(page.SelectionDoneButton));

            page.ShowSelectionMenu();
            Settle(window);
            MenuItem[] entries = page.OpenSelectionMenu!.Items.OfType<MenuItem>().ToArray();
            Assert.NotEmpty(entries);
            foreach (MenuItem item in entries.Where(item => !item.Classes.Contains("menu-group-label")))
                Assert.True(item.Icon is Control icon && HasRenderedIcon(icon), item.Header?.ToString());
            MenuItem remove = Assert.Single(entries, item => Equals(item.Tag, TaggingCommands.Remove));
            Assert.Contains("danger", remove.Classes);
            Assert.Equal("x", CommandCatalog.Get(TaggingCommands.Remove).Icon);
            page.OpenSelectionMenu.Close();

            Flyout stamp = Assert.IsType<Flyout>(page.StampButton.Flyout);
            stamp.ShowAt(page.StampButton);
            Settle(window);
            Audit(Assert.IsAssignableFrom<Control>(stamp.Content), "TaggingStampAdd", "TaggingStampClose");
            stamp.Hide();
            CommandBindings.InvokeAction(page.ClearButton);
            Settle(window);
            Audit(Bar(page, "TaggingClearConfirm"), "TaggingClearYes", "TaggingClearNo");
        }
        finally
        {
            window.Close();
            page.End();
            BooruComponentDispatcher.Wait(session.DisposeAsync().AsTask());
        }
    });

    [Fact]
    public void BooruSearchAndWatcherCardsRenderIcons() => Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: harness.Clock),
            BooruUiFixtures.Watcher("w2", "dog", clock: harness.Clock));
        using BooruPage page = new(harness.Services);
        using TestWindow window = new(page);
        BooruComponentDispatcher.Wait(page.ActivateAsync());
        Settle(window);
        Control search = Bar(page, "BooruSearchToolbar");
        Audit(search, BooruWorkbenchView.SubmitName, BooruWorkbenchView.SearchOverflowName);
        Assert.Equal("filter", IconButtons.KeyOf(Bar<Button>(search, BooruWorkbenchView.SearchOverflowName)));
        Button watchers = Bar<Button>(page.View.Header, BooruWorkbenchView.OpenWatchersName);
        Assert.True(HasRenderedIcon(watchers));
        Assert.Equal("eye", IconButtons.KeyOf(watchers));
        Assert.Equal(Texts.Count("booru.ui.tab.watchers", 2), AutomationProperties.GetName(watchers));
        // booru-design-final 3.6: the tooltip names the source, all and active watchers.
        Assert.Equal(Texts.T("booru.tabs.watchersSummary", page.Model.Search.View.ProviderName, 2, 2), ToolTip.GetTip(watchers));
        ContextGestures.Click(watchers);
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => page.GetVisualDescendants().OfType<Border>()
            .Any(card => card.Name == "BooruWatcher:w1" && card.IsEffectivelyVisible), "the rendered watcher card"));
        Border watcher = Bar<Border>(page, "BooruWatcher:w1");
        Button watcherActions = Bar<Button>(watcher, "BooruWatcherActions:w1");
        Audit(watcher, BooruWorkbenchView.WatcherSearchPrefix + "w1", "BooruWatcherActions:w1");
        AssertRenderedMask(watcherActions, "more-horizontal");
        Assert.Equal(Texts.T("plugins.actions") + " · cat", ToolTip.GetTip(watcherActions));

        ContextGestures.Click(watcherActions);
        ContextMenu menu = Assert.IsType<ContextMenu>(watcher.ContextMenu);
        Assert.True(menu.IsOpen);
        MenuItem check = WatcherAction(menu, BooruWorkbenchView.MenuCheck, "watch.check");
        WatcherAction(menu, BooruWorkbenchView.MenuRemove, "watch.remove");
        ContextGestures.ClickMenuItem(check, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(check)));
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => harness.Watchers.Checks == 1
            && page.Model.Watchers.View.Rows.Any(row => row.WatcherId == "w1" && !row.Busy),
            "check dispatched for w1"));
        Settle(window);
        Assert.Equal(new[] { "check:w1" }, harness.Watchers.Calls.Where(call => call.StartsWith("check:", StringComparison.Ordinal)));

        watcher = Bar<Border>(page, "BooruWatcher:w1");
        ContextGestures.Click(Bar<Button>(watcher, "BooruWatcherActions:w1"));
        menu = Assert.IsType<ContextMenu>(watcher.ContextMenu);
        Assert.True(menu.IsOpen);
        MenuItem remove = WatcherAction(menu, BooruWorkbenchView.MenuRemove, "watch.remove");
        ContextGestures.ClickMenuItem(remove, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(remove)));
        Assert.DoesNotContain("remove:w1", harness.Watchers.Calls);
        Button confirm = Bar<Button>(Bar(page, "BooruWatcher:w1"), BooruWorkbenchView.RemoveConfirmPrefix + "w1");
        AssertRenderedMask(confirm, CommandCatalog.Get("watch.remove").Icon);
        ContextGestures.Click(confirm);
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !harness.Watchers.Snapshot.Any(row => row.WatcherId == "w1"), "removal of w1"));
        Assert.Equal(new[] { "remove:w1" }, harness.Watchers.Calls.Where(call => call.StartsWith("remove:", StringComparison.Ordinal)));
        Assert.Equal("w2", Assert.Single(harness.Watchers.Snapshot).WatcherId);

        static MenuItem WatcherAction(ContextMenu menu, string id, string command)
        {
            MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), row => Equals(row.Tag, id));
            Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
            Assert.Equal(CommandCatalog.Get(command).Icon, MenuIcons.KeyOf(item));
            AssertRenderedMask(item, CommandCatalog.Get(command).Icon);
            string label = Assert.IsType<string>(item.Header);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.Equal(label, AutomationProperties.GetName(item));
            return item;
        }
    });

    [Fact]
    public void DownloadsActionsRenderIconsBesideTheTextTabs() => Run(() =>
    {
        using TempDirectory profile = new();
        new Config { CloseToTray = false, MonitorClipboardUrls = false, FirstRunSetupVersion = 1, WorkspaceMode = WorkView.Advanced.ToSetting() }.SaveConfig(profile.Path);
        MainWindow window = MainWindow.CreateWithSessionFactory(() => new DesktopSessionHost(profile.Path, []));
        window.Width = 1600;
        window.Height = 900;
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        BooruComponentDispatcher.RunWithCleanup(() =>
        {
            window.Show();
            Settle(window);
            Audit(Bar(window, "DownloadsTabs"), "ThreadsTab", "BoardsTab", "BooruWatchersTab");
            window.FindControl<SearchBox>("DownloadSearchInput")!.ShowSearchIcon = false;
            window.FocusDownloadSearch();
            Settle(window);
            Audit(Bar(window, "WorkspaceListActions"), "DownloadSearchButton", "DetailsToggleButton");
            Audit(Bar(window, "AddUrlButton"), "AddUrlButton");
        }, () =>
        {
            // This test is about icons. Let the session start finish, so closing does not measure an interrupted start.
            BooruComponentDispatcher.Wait(window.StartupTimingRestoreTask);
            window.Close();
            if (OperatingSystem.IsMacOS())
            {
                Assert.False(window.IsVisible);
                Assert.False(closed.Task.IsCompleted);
                Assert.False(window.SessionHost.IsProfileReleased);
                window.RequestMacQuit();
            }
            try { BooruComponentDispatcher.Wait(closed.Task.WaitAsync(TimeSpan.FromSeconds(10))); }
            catch (TimeoutException error)
            {
                var budget = window.ShutdownBudgetForTests;
                throw new TimeoutException($"Downloads window did not close. Visible={window.IsVisible}, "
                    + $"restore={window.StartupTimingRestoreTask.Status}, profile released={window.SessionHost.IsProfileReleased}, "
                    + $"running={budget?.DescribeRunning() ?? "shutdown not started"}, timed out={budget?.TimedOutStep}, "
                    + $"failed={budget?.FailedStep} {budget?.Failure}", error);
            }
        });
    });

    [Fact]
    public void ArchiveAndReaderToolbarsRenderIcons() => Run(() =>
    {
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        page.FindControl<Grid>("ArchiveSearchRow")!.IsVisible = false;
        using TestWindow window = new(page);
        try
        {
            page.ArchiveColumnModePreference = WorkView.Advanced.ToSetting();
            page.ArchiveLayoutPreference = "Table";
            page.ArchiveSplitPreference = 840;
            page.IsReadable = true;
            var tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
            tabs.IsVisible = true;
            tabs.SelectedItem = page.FindControl<TabItem>("ArchiveMediaTab");
            Settle(window);
            ActionToolBar toolbar = Bar<ActionToolBar>(page, "ReaderToolbar");
            Audit(toolbar, "ArchivePostLinkOpen", "ArchiveOpenGallery", "ReaderFindOpen");
            AssertRenderedMask(Bar(toolbar, "ArchivePostLinkOpen"), "crosshair");
            Button refresh = Assert.IsType<Button>(page.FindControl<Button>("RefreshArchiveButton"));
            if (toolbar.IsInOverflow(refresh))
            {
                ToggleButton overflow = Assert.IsType<ToggleButton>(toolbar.More);
                ContextGestures.KeyStroke(overflow, Key.Space, PhysicalKey.Space);
                Assert.True(refresh.IsEffectivelyVisible && refresh.IsTabStop);
                AssertRenderedMask(refresh, "refresh-cw");
                overflow.IsChecked = false;
                Settle(window);
                Assert.False(refresh.IsEffectivelyVisible);
            }
            else
            {
                Assert.Contains(refresh, toolbar.DirectHost!.Children);
                AssertRenderedMask(refresh, "refresh-cw");
            }
            var menu = page.BuildArchivePageMenu()!;
            foreach (var (command, key) in new[] { ("archive.transfer-preview", "package"),
                ("archive.transfer-export", "upload"), ("archive.cleanup", "trash-2") })
            {
                MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Tag, command));
                Assert.Equal(key, MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(item.Icon)));
            }
            MenuItem tags = Assert.Single(page.BuildReaderThreadMenu().Items.OfType<MenuItem>(), entry => Equals(entry.Tag, "thread.tags"));
            Assert.Equal(CommandCatalog.Get("thread.tags").Icon, MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(tags.Icon)));
            Audit(Bar(page, "ArchiveResultActions"), "ArchiveThreadColumnsButton");
            ActionToolBar mediaTools = Bar<ActionToolBar>(page, "ReaderMediaTools");
            Audit(mediaTools, "ArchiveMediaLayoutTiles", "ArchiveMediaLayoutTable");
            Button tiles = Bar<Button>(mediaTools, "ArchiveMediaLayoutTiles");
            Button table = Bar<Button>(mediaTools, "ArchiveMediaLayoutTable");
            AssertRenderedMask(tiles, "grid");
            AssertRenderedMask(table, "columns");
            bool startedInTiles = page.MediaShowsTiles;
            ContextGestures.Click(startedInTiles ? table : tiles);
            Assert.Equal(!startedInTiles, page.MediaShowsTiles);
            ContextGestures.Click(startedInTiles ? tiles : table);
            Assert.Equal(startedInTiles, page.MediaShowsTiles);
            Button rate = page.FindControl<Button>("ArchiveEditRatingButton")!;
            Assert.Equal(CommandCatalog.Get("media.rating.edit").Icon, IconButtons.KeyOf(rate));

            page.ArchiveColumnModePreference = WorkView.Barebones.ToSetting();
            Settle(window);
            ToggleButton more = Assert.IsType<ToggleButton>(mediaTools.More);
            Assert.True(more.IsEffectivelyVisible);
            more.IsChecked = true;
            Settle(window);
            MenuItem threadMedia = Bar<MenuItem>(mediaTools.OverflowHost!, "ArchiveThreadMediaMenuButton");
            Assert.True(threadMedia.IsEffectivelyVisible && HasRenderedIcon(threadMedia));
            more.IsChecked = false;
        }
        finally { window.Close(); page.EndLifetime(); }
    });

    [Fact]
    public void NarrowMediaHeaderPreservesLayoutRefreshAndFocusIconsAndTheSearchTarget() => Run(() =>
    {
        MediaPage media = new(_ => throw new InvalidOperationException("The menu does not need a media library."));
        using TestWindow window = new(media);
        try
        {
            media.ApplyWorkView(WorkView.Advanced, viewChanged: true);
            Settle(window);
            var layoutIcon = Assert.IsType<IconLabel>(media.LayoutButton.Content).Icon;
            Assert.Equal(ViewFlyout.Icon, MenuIcons.KeyOf(layoutIcon));
            AssertRenderedMask(media.LayoutButton, ViewFlyout.Icon);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(media.FocusButton)));
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(media.FocusButton) as string));

            bool wasShown = media.PageLayout.TagList;
            ContextGestures.Click(media.LayoutButton);
            Assert.True(media.LayoutFlyout.IsOpen);
            Assert.IsType<ToggleSwitch>(media.MediaView.EditorOf(MediaLayoutMenu.TagListId)).IsChecked = !wasShown;
            Assert.Equal(!wasShown, media.PageLayout.TagList);
            media.LayoutFlyout.Hide();

            Button more = Bar<Button>(media, "MediaMore");
            Button refreshButton = Bar<Button>(media, "MediaRefresh");
            var flyout = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);

            MenuItem[] OpenAndAuditMore()
            {
                Assert.True(more.IsEffectivelyVisible);
                ContextGestures.Settle(window);
                ContextGestures.CommitRender(window);
                Rect hitArea = PopupContentAssertions.VisibleBounds(more, window);
                Assert.True(hitArea.Width > 0 && hitArea.Height > 0);
                Visual hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(hitArea.Center));
                Assert.Contains(more, hit.GetSelfAndVisualAncestors());
                ContextGestures.Click(more, point: window.TranslatePoint(hitArea.Center, more));
                PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, more);
                MenuItem[] rows = flyout.Items.OfType<MenuItem>().Where(row => row.IsVisible && row.Name != "MediaMenuSection").ToArray();
                var layouts = rows.Where(row => row.Name == "MediaLayoutSubmenu").ToArray();
                Assert.Equal(media.LayoutButton.IsEffectivelyVisible ? 0 : 1, layouts.Length);
                MenuIconAudit.Verify("media-more", rows);
                if (layouts.Length == 1) Assert.Equal(MenuIcons.KeyOf(layoutIcon), MenuIcons.KeyOf(layouts[0]));
                else Assert.True(HasRenderedIcon(media.LayoutButton));

                void CheckAction(Button direct, Func<MenuItem, bool> matches, string key)
                {
                    MenuItem[] entries = rows.Where(matches).ToArray();
                    Assert.Equal(direct.IsEffectivelyVisible ? 0 : 1, entries.Length);
                    if (entries.Length == 1)
                    {
                        Assert.Equal(key, MenuIcons.KeyOf(entries[0]));
                        Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(entries[0]) as string));
                    }
                    else
                    {
                        AssertRenderedMask(direct, key);
                        Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(direct) as string));
                    }
                }
                CheckAction(refreshButton, row => Equals(row.Tag, "media.toolbar.refresh"), "refresh-cw");
                CheckAction(media.FocusButton, row => CommandBindings.ActionId(row) == "media.focus-mode", CommandCatalog.Get("media.focus-mode").Icon);
                return rows;
            }

            Assert.Equal("refresh-cw", IconButtons.KeyOf(refreshButton));
            MenuItem wideFocus = Assert.Single(OpenAndAuditMore(), row => CommandBindings.ActionId(row) == "media.focus-mode");
            Assert.Equal(16, Assert.IsAssignableFrom<Control>(wideFocus.Icon).Bounds.Width);
            flyout.Hide();
            BooruReviewTestPlatform.Resize(window, 760);
            Settle(window);
            OpenAndAuditMore();
            flyout.Hide();
            // The measured row can still fit individual tools at 760 DIP. Exercise the fully overflowed strip too.
            BooruReviewTestPlatform.Resize(window, 1600);
            media.ToolbarRow.MaxWidth = 490;
            window.UpdateLayout();
            Settle(window);
            Assert.Equal(490, media.ToolbarRow.Bounds.Width);
            Assert.False(media.FocusButton.IsEffectivelyVisible);
            Assert.False(refreshButton.IsEffectivelyVisible);
            Assert.DoesNotContain(OpenAndAuditMore(), row => row.Name == "MediaLayoutSubmenu");
            flyout.Hide();
            ContextGestures.Click(media.LayoutButton);
            Assert.True(media.MediaView.IsOpen);
            Assert.IsType<ToggleSwitch>(media.MediaView.EditorOf(MediaLayoutMenu.TagListId)).IsChecked = wasShown;
            Assert.Equal(wasShown, media.PageLayout.TagList);
            media.MediaView.Hide();

            MenuItem focus = Assert.Single(OpenAndAuditMore(), row => CommandBindings.ActionId(row) == "media.focus-mode");
            ContextGestures.ClickMenuItem(focus, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(focus)));
            Assert.True(media.IsFocusMode && media.FocusExitButton.IsEffectivelyVisible);
            ContextGestures.Click(media.FocusExitButton);
            Assert.False(media.IsFocusMode);
            Assert.True(media.NameFilter.IsEffectivelyVisible);
            media.FocusSearch();
            Assert.True(media.NameFilter.IsKeyboardFocusWithin);

            string? carried = null;
            media.SearchInArchiveRequested = value => carried = value;
            media.NameFilter.Text = "lamp";
            media.SearchScopeChip.ShowMenu();
            var scope = Assert.IsType<ContextMenu>(media.SearchScopeChip.OpenMenu);
            MenuIconAudit.Verify("media-search-scope", scope.Items.OfType<Control>());
            MenuItem carry = Assert.Single(scope.Items.OfType<MenuItem>());
            Assert.Equal("archive", MenuIcons.KeyOf(carry));
            carry.Command!.Execute(null);
            Assert.Equal("lamp", carried);
            scope.Close();

            MenuItem refresh = Assert.Single(OpenAndAuditMore(), row => Equals(row.Tag, "media.toolbar.refresh"));
            Task previousBuild = media.BuildTask;
            ContextGestures.ClickMenuItem(refresh, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(refresh)));
            Assert.NotSame(previousBuild, media.BuildTask);
            BooruComponentDispatcher.Wait(media.BuildTask);
        }
        finally { window.Close(); media.EndLifetime(); }
    });

    [Fact]
    public void MediaPluginsRulesStatusAndSettingsRenderIconsInTheirActionRows() => Run(() =>
    {
        MediaPage media = new(_ => throw new InvalidOperationException("The toolbar does not need a media library."));
        using TempDirectory pluginProfile = new();
        using PluginsPage plugins = new();
        RulesPage rules = new() { IsAvailable = true };
        SettingsEditor settings = new() { IsAvailable = true };
        StatusPage status = new();
        using StatisticsPage statistics = new();
        using DiagnosticsPage diagnostics = new();
        using PerformancePage performance = new();
        diagnostics.FindControl<SearchBox>("DiagnosticTextFilter")!.ShowSearchIcon = false;
        foreach (SearchBox input in settings.GetLogicalDescendants().OfType<SearchBox>()) input.ShowSearchIcon = false;
        status.AttachStatistics(statistics);
        status.AttachDiagnostics(diagnostics);
        status.AttachPerformance(performance);
        using TestWindow window = new(media);
        try
        {
            Audit(media.ToolbarRow, "MediaSortDirection");
            Audit(Bar(media, "MediaTitleBar"), "MediaMore");
            AssertRenderedMask(Bar(media, "MediaFilters"), "filter");
            BooruComponentDispatcher.Wait(AuditPluginInventory(window, plugins, pluginProfile.Path));
            window.ShowPage(rules);
            Audit(Bar(rules, "RulesHeaderRow"), "RulesHelpButton");
            Audit(Bar(rules, "RulesOverviewEmptyActions"), "CreateFirstRuleButton");
            rules.OpenNewRuleWizard();
            Settle(window);
            Audit(Bar(rules, "RulesFooterActions"), "OpenNewRuleScopeButton");
            Audit(rules.FindControl<Button>("RuleWizardStepScope")!, "RuleWizardStepScope");
            Audit(rules.FindControl<Button>("RuleWizardStepSettings")!, "RuleWizardStepSettings");
            Audit(rules.FindControl<Button>("RuleWizardStepReview")!, "RuleWizardStepReview");
            window.ShowPage(status);
            Audit(status.Segments, "StatisticsSegmentTab", "DiagnosticsSegmentTab", "PerformanceSegmentTab");
            statistics.ApplyWorkView(WorkView.Advanced);
            Settle(window);
            Audit(Bar(statistics, "StatisticsActions"), "ResetStatisticsButton");
            Button reset = Bar<Button>(statistics, "ResetStatisticsButton");
            Flyout resetPrompt = Assert.IsType<Flyout>(FlyoutBase.GetAttachedFlyout(reset));
            resetPrompt.ShowAt(reset);
            Settle(window);
            Audit(Assert.IsAssignableFrom<Control>(resetPrompt.Content), "CancelResetButton", "ConfirmResetButton");
            resetPrompt.Hide();
            status.ShowSegment(StatusSegment.Diagnostics);
            Settle(window);
            Audit(Bar(diagnostics, "DiagnosticsActionToolbar"), "CopyDiagnosticButton");
            status.ShowSegment(StatusSegment.Performance);
            Settle(window);
            Audit(Bar(performance, "PerformanceActions"), "ExportTsvButton", "ClearHistoryButton", "PerformanceHelpButton");
            window.ShowPage(settings);
            Audit(Bar(settings, "SettingsFooter"), "SaveSettingsButton", "CancelSettingsButton");
            Audit(Bar(settings, "ThemeColorsButton"), "ThemeColorsButton");
            AssertRenderedMask(Bar(settings, "ThemeColorsButton"), "droplet");
        }
        finally
        {
            window.Close();
            media.EndLifetime();
            plugins.EndLifetime();
            rules.EndLifetime();
            status.EndLifetime();
            diagnostics.EndLifetime();
            settings.Dispose();
        }
    });

    private static async Task AuditPluginInventory(TestWindow window, PluginsPage plugins, string profile)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        string directory = Directory.CreateDirectory(Path.Combine(profile, "plugins")).FullName;
        File.WriteAllText(Path.Combine(directory, "fixture.cs"), "// A local inventory entry.");
        await using PluginCompilationService compiler = new(new PluginCompilerOptions(
            Path.Combine(profile, "unused-compiler"), profile, Path.Combine(profile, "cache")));
        plugins.Attach(new PluginManagementServices(new PluginProfileStore(profile), compiler, new PluginInstallationInventory(),
            directory, (_, _) => throw new InvalidOperationException("The inventory audit does not describe plugins."),
            (_, _, _) => throw new InvalidOperationException("The inventory audit does not launch plugins."),
            (_, _, _, _, _) => throw new InvalidOperationException("The inventory audit does not probe plugins.")));
        plugins.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        window.ShowPage(plugins);
        await plugins.ActivateMergedAsync(SourcesPluginsFilter.AllPlugins);
        Settle(window);
        Assert.True(plugins.HasPluginInventory);
        Assert.Contains(plugins.CatalogEntries, entry => entry.Name == "fixture.cs");
        Audit(Bar(plugins, "PluginsHeaderActions"), "PluginsAdd");
        Button add = Bar<Button>(plugins, "PluginsAdd");
        AssertRenderedMask(add, "plus");
        Assert.Equal(Texts.T("plugins.add.help"), ToolTip.GetTip(add));
        Assert.Contains(Bar(plugins, "PluginListTools").GetVisualDescendants().OfType<Control>(), control => control.Name == "PluginCategory");

        Button folder = plugins.FindControl<Button>("PluginsFolder")!;
        int folderRequests = 0;
        // Verify dispatch to the folder button without starting the system file manager in a headless run.
        folder.Command = new DelegateCommand(() => folderRequests++);
        int publications = 0;
        plugins.CatalogChanged += (_, _) => publications++;
        foreach (WorkView view in WorkViewSetting.All)
        {
            plugins.ApplyWorkView(view, viewChanged: true);
            Settle(window);
            Button more = Bar<Button>(plugins, "PluginsMoreButton");
            ContextGestures.Click(more);
            ContextMenu menu = Assert.IsType<ContextMenu>(plugins.PluginSurfaceMenu);
            Assert.True(menu.IsOpen);
            AuditPluginAction(menu, "plugins.folder");
            MenuItem refresh = AuditPluginAction(menu, "plugins.refresh");
            int beforeRefresh = publications;
            ContextGestures.ClickMenuItem(refresh, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(refresh)));
            await BooruTestSupport.WaitAsync(() => publications > beforeRefresh, $"the inventory refresh in {view}");

            ContextGestures.Click(more);
            menu = Assert.IsType<ContextMenu>(plugins.PluginSurfaceMenu);
            Assert.True(menu.IsOpen);
            MenuItem openFolder = AuditPluginAction(menu, "plugins.folder");
            int beforeFolder = folderRequests;
            ContextGestures.ClickMenuItem(openFolder, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(openFolder)));
            Assert.Equal(beforeFolder + 1, folderRequests);
        }

        static MenuItem AuditPluginAction(ContextMenu menu, string id)
        {
            MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), row => CommandBindings.ActionId(row) == id);
            Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
            Assert.Equal(CommandCatalog.Get(id).Icon, MenuIcons.KeyOf(item));
            Assert.Equal(Texts.T(id), item.Header);
            Assert.Equal(Texts.T(id), AutomationProperties.GetName(item));
            Assert.StartsWith(Texts.T(id), Assert.IsType<string>(ToolTip.GetTip(item)), StringComparison.Ordinal);
            return item;
        }
    }

    private static void Run(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try { test(); }
        finally { Texts.SetLanguage("en"); }
    });

    private static Control Bar(Control page, string name) => Bar<Control>(page, name);

    private static T Bar<T>(Control page, string name) where T : Control =>
        Assert.Single(page.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Audit(Control bar, params string[] expected)
    {
        Control[] actions = bar.GetSelfAndVisualDescendants().OfType<Control>()
            .Where(control => control.IsEffectivelyVisible && IsAction(control)).ToArray();
        string[] names = actions.Select(action => action.Name ?? action.GetType().Name).ToArray();
        Assert.True(expected.All(names.Contains), $"{bar.Name}: expected {string.Join(", ", expected)}, found {string.Join(", ", names)}");
        string[] missing = actions.Where(action =>
            !(action.Name is string name && TextExceptions.TryGetValue(name, out string? reason) && !string.IsNullOrWhiteSpace(reason))
            && !IsBooruRatingTextSwitch(action)
            && !HasRenderedIcon(action)).Select(action => action.Name ?? action.GetType().Name).ToArray();
        Assert.True(missing.Length == 0, $"{bar.Name}: missing icons on {string.Join(", ", missing)}");
    }

    // I1 specifies rating switches g/s/q/e. Each chip uses the rating letter as its visible label.
    private static bool IsBooruRatingTextSwitch(Control action) =>
        action is ToggleButton { Content: string rating } && rating is "g" or "s" or "q" or "e"
        && AutomationProperties.GetAutomationId(action) == BooruWorkbenchView.RatingSwitchPrefix + rating;

    private static bool IsAction(Control control) => control switch
    {
        ComboBox or TabItem => true,
        Button { TemplatedParent: ComboBox or ScrollBar or TextBox or ToggleSwitch } => false,
        Button => true,
        _ => false
    };

    private static bool HasRenderedIcon(Control action) => action.GetSelfAndVisualDescendants().Any(visual =>
        visual.IsEffectivelyVisible && visual is Border { OpacityMask: ImageBrush } or Avalonia.Controls.Shapes.Path { Data: not null });

    private static void AssertRenderedMask(Control control, string expected)
    {
        Border mask = Assert.Single(control.GetVisualDescendants().OfType<Border>(),
            border => border.IsEffectivelyVisible && border.OpacityMask is ImageBrush { Source: not null });
        Assert.Equal(expected, MenuIcons.KeyOf(mask));
    }

    private static bool LabelIsVisible(Button button) => button.GetVisualDescendants().OfType<TextBlock>()
        .Any(label => label.IsEffectivelyVisible && label.Opacity > 0 && label.Bounds.Width > 0
            && label.Text == (button.Content is IconLabel iconLabel ? iconLabel.Text : button.Content as string));

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class TestWindow : Window, IDisposable
    {
        internal TestWindow(Control page)
        {
            Width = 1600;
            Height = 900;
            Content = page;
            Show();
            Settle(this);
        }

        internal void ShowPage(Control page)
        {
            Content = page;
            Settle(this);
        }

        public void Dispose()
        {
            if (IsVisible) Close();
        }
    }
}
