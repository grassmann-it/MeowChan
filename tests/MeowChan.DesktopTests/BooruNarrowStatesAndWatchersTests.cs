using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

/// <summary>booru-design-final commit 7: the Details overlay below 728 DIP, the centred states of the search and the watcher counter.</summary>
[Collection("Booru exact navigation")]
public sealed class BooruNarrowStatesAndWatchersTests
{
    // At 700 DIP the hits keep the whole width and Details docks below them with a horizontal resize grip.
    // Escape inside the sidebar keeps Details open and returns focus to the current hit.
    [Fact]
    public void BelowTheInlineWidthDetailsOpensAtBottomThatEscapeClosesWithFocusBack() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        Border hit = Hit(view, "102");
        Assert.True(hit.Focus(NavigationMethod.Directional));
        Resize(window, 700);
        Assert.Equal(700, window.ClientSize.Width, precision: 0);
        BooruMediaSidebar sidebar = Sidebar(view);
        ToggleButton details = ById<ToggleButton>(view, "BooruMediaToggle");
        Assert.True(sidebar.IsVisible);
        Assert.True(view.IsMediaSidebarAtBottom);
        Assert.True(details.IsEnabled);
        Assert.DoesNotContain(Texts.T("media.layout.panel.collapsed", 728), Assert.IsType<string>(ToolTip.GetTip(details)));
        Control column = Assert.IsAssignableFrom<Control>(sidebar.GetVisualParent());
        Control layout = Assert.IsAssignableFrom<Control>(column.GetVisualParent());
        Control results = ById<Control>(view, "BooruResultScroll");
        Control handle = ById<Control>(view, "BooruMediaHandle");
        Assert.True(results.Bounds.Width >= layout.Bounds.Width - 1);
        Assert.True(handle.IsEffectivelyVisible);
        Assert.True(In(results, layout).Bottom <= In(sidebar, layout).Top + 1);
        Assert.Equal(layout.Bounds.Width, In(sidebar, layout).Right, precision: 0);

        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Settle(window);
        Assert.False(sidebar.IsEffectivelyVisible);
        Assert.False(handle.IsEffectivelyVisible);
        Assert.True(details.IsFocused);

        RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        ContextGestures.KeyStroke(hit, Key.M, PhysicalKey.M, primary | RawInputModifiers.Shift);
        Assert.True(sidebar.IsEffectivelyVisible && view.IsMediaSidebarAtBottom);
        ReturnFocusWithEscape();
        Assert.True(Hit(view, "102").IsFocused);

        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Settle(window);
        Assert.False(sidebar.IsEffectivelyVisible);
        Assert.False(handle.IsEffectivelyVisible);

        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Settle(window);
        Assert.True(sidebar.IsVisible && view.IsMediaSidebarAtBottom);
        ReturnFocusWithEscape();
        Assert.True(Hit(view, "102").IsFocused);

        // Wide again: the same open panel stands inline beside the hits.
        Resize(window, 1280);
        Assert.True(sidebar.IsVisible);
        Assert.False(view.IsMediaSidebarAtBottom);
        Assert.True(handle.IsEffectivelyVisible);

        void ReturnFocusWithEscape()
        {
            Button download = ById<Button>(sidebar, "BooruPanelBooruLoad:102");
            Assert.True(download.IsEffectivelyVisible);
            Assert.True(download.Focus(NavigationMethod.Tab));
            Assert.True(download.IsFocused);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Settle(window);
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.True(handle.IsEffectivelyVisible);
        }
    });

    // Each state stands centred with one action: a new tab offers its search chips, an error offers Retry, hits hidden by the content
    // rules offer the content rules.
    [Fact]
    public void ANewTabShowsItsSourceAnExampleAndNoExtraStatusLine() => InWindow((harness, model, view, window) =>
    {
        Resize(window, 700);
        Assert.Equal(700, window.ClientSize.Width, precision: 0);
        WorkspaceEmptyState state = ByName<WorkspaceEmptyState>(view, "BooruNewTabState");
        Assert.True(state.IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.empty.newTab.title", model.Search.View.ProviderName), state.Title);
        TextBlock example = Assert.IsType<TextBlock>(state.Sentence);
        Assert.True(example.IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.empty.newTab.example", "cat blue_eyes"), example.Text);
        Assert.False(ByName<Border>(view, BooruWorkbenchView.StatusName).IsEffectivelyVisible);
        AssertCentered(view, state);
        Assert.Contains("primary", ById<Button>(view, BooruWorkbenchView.SubmitName).Classes);
        Assert.Empty(harness.Search.Searches);
    });

    // A short pane scrolls the new tab; it must not squeeze its content beside the title, which also looped the layout.
    [Fact]
    public void ANewTabTooTallForItsPaneStaysVerticalAndScrolls() => InWindow((harness, model, view, window) =>
    {
        // The shared helper keeps the height; this case needs a short client area.
        Resize(window, 340);
        window.PlatformImpl!.Resize(new Avalonia.Size(340, 260), WindowResizeReason.User);
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
        Assert.Equal(260, window.ClientSize.Height, precision: 0);
        WorkspaceEmptyState state = ByName<WorkspaceEmptyState>(view, "BooruNewTabState");
        ScrollViewer scroll = ByName<ScrollViewer>(view, "BooruStateScroll");
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height, $"extent {scroll.Extent.Height}, viewport {scroll.Viewport.Height}");
        Assert.DoesNotContain("workspace-empty-horizontal", state.Classes);
        Assert.True(state.Sentence!.IsEffectivelyVisible);
        Assert.True(state.IsMeasureValid);
    });

    [Fact]
    public void AFailedSearchShowsItsSentenceWithRetryInTheCentre() => InWindow((harness, model, view, window) =>
    {
        Resize(window, 700);
        Assert.Equal(700, window.ClientSize.Width, precision: 0);
        harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed));
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
        Settle(window);
        Assert.Equal(BooruSearchStatus.Failed, model.Search.View.Status);
        Border status = ByName<Border>(view, BooruWorkbenchView.StatusName);
        Assert.True(status.IsEffectivelyVisible);
        AssertCentered(view, status);
        TextBlock sentence = view.SearchRepairForTests.Text;
        Assert.True(status.IsVisualAncestorOf(sentence));
        Assert.True(sentence.IsEffectivelyVisible);
        Assert.Equal(BooruText.SearchStatus(model.Search.View, paused: false), sentence.Text);
        Button retry = ById<Button>(status, BooruWorkbenchView.RetryName);
        Assert.True(retry.IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.ui.status.retry"), retry.Content);
        Assert.False(ByName<WorkspaceEmptyState>(view, "BooruNewTabState").IsEffectivelyVisible);
        Assert.False(ById<Control>(view, BooruWorkbenchView.NoticeBandName).IsVisible);

        harness.Serve(pages: 1, perPage: 1);
        ContextGestures.KeyStroke(retry, Key.Space, PhysicalKey.Space);
        BooruComponentDispatcher.WaitUntil(() => model.Search.View.Status == BooruSearchStatus.Results, "the retried search results");
        Settle(window);
        Assert.Equal(new[] { ("cat", 1), ("cat", 1) }, harness.Search.Searches);
        Assert.False(status.IsEffectivelyVisible);
        Assert.True(Hit(view, "101").IsEffectivelyVisible);
    });

    [Fact]
    public void SearchFailureRetryFillsTheStatusCardAndCentersItsIconWithTheLabel() => InWindow((harness, model, view, window) =>
    {
        Resize(window, 700);
        harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed));
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
        Settle(window);

        Border status = ByName<Border>(view, BooruWorkbenchView.StatusName);
        Button retry = ById<Button>(status, BooruWorkbenchView.RetryName);
        IconLabel content = Assert.Single(retry.GetVisualDescendants().OfType<IconLabel>());
        var cardBody = In(Assert.IsType<WorkspaceEmptyState>(status.Child), view);
        var button = In(retry, view);
        var mark = In(content.IconSlot, view);
        var label = In(content.Label, view);
        Assert.True(button.Width > 0 && retry.IsEffectivelyVisible);
        Assert.InRange(Math.Abs(cardBody.Left - button.Left), 0, 1);
        Assert.InRange(Math.Abs(cardBody.Right - button.Right), 0, 1);
        Assert.True(mark.Width > 0 && label.Width > 0 && mark.Right < label.Left);
        Assert.InRange(Math.Abs(button.Center.X - (mark.Left + label.Right) / 2), 0, 1);
        Assert.Equal(Texts.T("booru.ui.status.retry"), AutomationProperties.GetName(retry));
    });

    [Fact]
    public void SearchErrorCardShowsSeverityIconWithFullWidthCenteredRetryAndSearchFieldFillsToTrailingTools() => InWindow((harness, model, view, window) =>
    {
        Resize(window, 1280);
        harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Offline, "gallery-offline"));
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "gallery offline"));
        Settle(window);

        Border status = ByName<Border>(view, BooruWorkbenchView.StatusName);
        Assert.True(status.IsEffectivelyVisible);
        Assert.Contains("workspace-warning", status.Classes);
        AssertCentered(view, status);

        IconGlyph icon = ByName<IconGlyph>(status, BooruWorkbenchView.StatusIconName);
        TextBlock sentence = view.SearchRepairForTests.Text;
        Assert.True(icon.IsEffectivelyVisible);
        Assert.Equal(WorkspaceIcons.SeverityWarning, icon.Role);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(icon));
        Assert.True(In(icon, view).Width > 0 && In(icon, view).Right < In(sentence, view).Left);
        Assert.Equal(BooruText.SearchStatus(model.Search.View, paused: false), sentence.Text);

        Button retry = ById<Button>(status, BooruWorkbenchView.RetryName);
        IconLabel content = Assert.Single(retry.GetVisualDescendants().OfType<IconLabel>());
        var cardBody = In(Assert.IsType<WorkspaceEmptyState>(status.Child), view);
        var button = In(retry, view);
        var mark = In(content.IconSlot, view);
        var label = In(content.Label, view);
        Assert.InRange(Math.Abs(cardBody.Left - button.Left), 0, 1);
        Assert.InRange(Math.Abs(cardBody.Right - button.Right), 0, 1);
        Assert.InRange(Math.Abs(button.Center.X - (mark.Left + label.Right) / 2), 0, 1);

        // The view options stay available while the result navigation is absent.
        Control toolbar = ByName<Control>(view, "BooruPageToolbar");
        Control searchRow = ByName<Control>(view, "BooruSearchToolbar");
        Control input = ById<Control>(view, BooruWorkbenchView.InputName);
        Control refresh = ByName<Control>(view, "BooruRefresh");
        Control resultSlots = ByName<Control>(view, "BooruResultSlots");
        Control navigation = ByName<Control>(view, "BooruResultNavigation");
        Assert.False(navigation.IsEffectivelyVisible);
        Assert.True(ByName<Control>(view, "BooruViewButton").IsEffectivelyVisible);
        Assert.True(resultSlots.IsEffectivelyVisible);
        Assert.True(refresh.IsEffectivelyVisible);
        Assert.InRange(Math.Abs(In(toolbar, view).Right - In(resultSlots, view).Right), 0, 1);
        Assert.InRange(In(refresh, view).Left - In(searchRow, view).Right, WorkspaceMetrics.Space4, WorkspaceMetrics.Space8);
        Assert.True(In(refresh, view).Right < In(resultSlots, view).Left);
        double errorInputWidth = input.Bounds.Width;

        // Hard failures switch the card symbol to the error glyph.
        harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed));
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "broken"));
        Settle(window);
        Assert.Contains("workspace-error", status.Classes);
        Assert.Equal(WorkspaceIcons.SeverityError, icon.Role);

        // Once results arrive, result tools take their trailing space on the right and the search field yields cleanly.
        harness.Serve(pages: 1, perPage: 2);
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
        Settle(window);
        Assert.False(status.IsEffectivelyVisible);
        Assert.True(resultSlots.IsEffectivelyVisible);
        Assert.True(navigation.IsEffectivelyVisible);
        Assert.InRange(Math.Abs(In(toolbar, view).Right - In(resultSlots, view).Right), 0, 1);
        Assert.True(errorInputWidth > input.Bounds.Width + 100,
            $"Expected wider search field without result tools: error={errorInputWidth}, results={input.Bounds.Width}");
    });

    [Fact]
    public void RestoredSearchWithoutCachedResultsShowsThemedEmptyStateWithMascotAndSearchAction() => InWindow((harness, model, view, window) =>
    {
        string previousLanguage = Texts.Language;
        string previousMascot = MascotStore.Mode;
        try
        {
            Texts.SetLanguage("en");
            MascotStore.SetMode(Config.MascotModeBuiltin);
            Resize(window, 1280);
            harness.Serve(pages: 2, perPage: 2);
            var target = new BooruSearchTabTarget(harness.Search.ProviderId, null, null, "cat blue_eyes");
            view.SearchTabs.RestoreTargets(new BooruSearchTabState(0, [target]));
            Settle(window);

            WorkspaceEmptyState restored = ByName<WorkspaceEmptyState>(view, BooruWorkbenchView.RestoredStateName);
            Assert.True(restored.IsEffectivelyVisible);
            AssertCentered(view, restored);
            Assert.False(ByName<Border>(view, BooruWorkbenchView.StatusName).IsEffectivelyVisible);
            Assert.False(ByName<WorkspaceEmptyState>(view, "BooruNewTabState").IsEffectivelyVisible);
            Assert.Equal(Texts.T("emptyState.booru.restoredTitle"), restored.Title);
            Assert.Equal(Texts.T("emptyState.booru.restoredDescription"), restored.Sentence!.Text);
            Assert.Equal(restored.Title, AutomationProperties.GetName(restored));
            Assert.Equal(restored.Sentence.Text, AutomationProperties.GetHelpText(restored));

            Assert.NotNull(restored.Mascot);
            Assert.True(restored.Mascot!.IsVisible && restored.Mascot.Source != null);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(restored.Mascot));

            Button search = ById<Button>(restored, BooruWorkbenchView.RetryName);
            Assert.Same(search, restored.Action);
            Assert.True(search.IsEffectivelyVisible && search.IsEnabled);
            Assert.Equal(Texts.T("booru.ui.search"), search.Content);
            Assert.Equal(Texts.T("booru.ui.search"), AutomationProperties.GetName(search));
            Assert.Equal("search", IconButtons.KeyOf(search));
            Assert.Contains("primary", search.Classes);
            Assert.DoesNotContain("stretch-action", search.Classes);
            Assert.Equal(HorizontalAlignment.Center, search.HorizontalAlignment);

            Control toolbar = ByName<Control>(view, "BooruPageToolbar");
            Control resultSlots = ByName<Control>(view, "BooruResultSlots");
            Button refresh = ByName<Button>(view, "BooruRefresh");
            Assert.True(model.Search.View.NeedsLoad);
            Assert.False(refresh.IsEffectivelyVisible);
            Assert.False(refresh.IsEnabled);
            TextBox input = ById<TextBox>(view, BooruWorkbenchView.InputName);
            Assert.True(input.Focus());
            var f5 = new KeyEventArgs { Key = Key.F5, RoutedEvent = InputElement.KeyDownEvent };
            input.RaiseEvent(f5);
            Assert.False(f5.Handled);
            Assert.True(ByName<Control>(view, "BooruViewButton").IsEffectivelyVisible);
            Assert.InRange(Math.Abs(In(toolbar, view).Right - In(resultSlots, view).Right), 0, 1);

            // Mascot follows the configured mascot setting.
            MascotStore.SetMode(Config.MascotModeHidden);
            Settle(window);
            Assert.False(restored.Mascot.IsVisible);
            Assert.Null(restored.Mascot.Source);
            MascotStore.SetMode(Config.MascotModeBuiltin);
            Settle(window);
            Assert.True(restored.Mascot.IsVisible && restored.Mascot.Source != null);

            // Language switch updates title, sentence, button label and accessible names.
            Texts.SetLanguage("de");
            Settle(window);
            Assert.Equal(Texts.T("emptyState.booru.restoredTitle"), restored.Title);
            Assert.Equal(Texts.T("emptyState.booru.restoredDescription"), restored.Sentence.Text);
            Assert.Equal(Texts.T("booru.ui.search"), search.Content);
            Assert.Equal(Texts.T("booru.ui.search"), AutomationProperties.GetName(search));
            // The longer German view label gets its own room without a resize.
            Assert.InRange(ByName<Control>(view, "BooruViewButton").Bounds.Width, 1, resultSlots.Bounds.Width);

            // Activating Search by keyboard loads the restored query and hides the empty state.
            Assert.Empty(harness.Search.Searches);
            ContextGestures.KeyStroke(search, Key.Space, PhysicalKey.Space);
            BooruComponentDispatcher.WaitUntil(() => model.Search.View.Status == BooruSearchStatus.Results, "the restored search results");
            Settle(window);
            Assert.Equal([("cat blue_eyes", 1)], harness.Search.Searches);
            Assert.False(restored.IsEffectivelyVisible);
            Assert.False(model.Search.View.NeedsLoad);
            Assert.True(refresh.IsEffectivelyVisible && refresh.IsEnabled);
            Assert.True(Hit(view, "101").IsEffectivelyVisible);
        }
        finally
        {
            MascotStore.SetMode(previousMascot);
            Texts.SetLanguage(previousLanguage);
        }
    });

    private static T ByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void AssertCentered(BooruWorkbenchView view, Control state)
    {
        Control host = ById<Control>(view, BooruWorkbenchView.StateHostName);
        Assert.True(host.IsVisualAncestorOf(state));
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center, host.HorizontalAlignment);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, host.VerticalAlignment);
        ScrollContentPresenter viewport = host.GetVisualAncestors().OfType<ScrollContentPresenter>().First();
        Assert.True(ByName<ScrollViewer>(view, "BooruStateScroll").IsVisualAncestorOf(viewport));
        Assert.True(state.Bounds.Width > 0 && state.Bounds.Height > 0);
        Assert.InRange(Math.Abs(In(state, view).Center.X - In(viewport, view).Center.X), 0, 1);
        Assert.InRange(Math.Abs(In(state, view).Center.Y - In(viewport, view).Center.Y), 0, 1);
    }

    // A source with two paused watchers: the tab and the header button both say 2; the tooltip says none of them is active; a click
    // on the button while the watcher tab is open keeps it open.
    [Fact]
    public void TheWatcherButtonCountsWhatTheTabCountsAndActivatesInsteadOfClosing() => InWindow((harness, model, view, window) =>
    {
        harness.Watchers.Seed(
            BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Paused, harness.Clock),
            BooruUiFixtures.Watcher("w2", "dog", BooruWatcherStatus.Paused, harness.Clock));
        BooruComponentDispatcher.Wait(view.ActivateAsync());
        Settle(window);
        Button button = ById<Button>(view, BooruWorkbenchView.OpenWatchersName);
        Assert.Equal(Texts.Count("booru.ui.tab.watchers", 2), AutomationProperties.GetName(button));
        Assert.Equal(Texts.T("booru.tabs.watchersSummary", model.Search.View.ProviderName, 2, 0), ToolTip.GetTip(button));

        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(view.IsWatchersTabSelected);
        TabItem watchers = Assert.IsType<TabItem>(view.Tabs.SelectedItem);
        Assert.Contains(watchers.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == Texts.Count("booru.ui.tab.watchers", 2));
        Assert.Equal(Texts.Count("booru.ui.tab.watchers", 2), AutomationProperties.GetName(button));

        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(view.IsWatchersTabSelected);
        Assert.Contains(view.Tabs.Items.OfType<TabItem>(), item => item.Name == BooruWorkbenchView.WatchersTabName);
    });

    [Theory]
    [InlineData("en", false, 2)]
    [InlineData("de", true, 12)]
    public void At1380ViewAndDetailsShrinkToIconsWhileSearchModeAndWatcherCountStayVisible(
        string language, bool multipleSources, int watcherCount) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        BooruUiHarness harness = new();
        harness.Serve(pages: 2, perPage: 3);
        harness.Watchers.Seed(Enumerable.Range(1, watcherCount)
            .Select(index => BooruUiFixtures.Watcher($"w{index}", $"cat_{index}", BooruWatcherStatus.Active, harness.Clock))
            .ToArray());
        BooruWorkbenchServices alternate = new(
            new FakeBooruSearchPort { ProviderId = "konachan", ProviderName = "Konachan" },
            harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = multipleSources
            ? new(harness.Services, [harness.Services, alternate])
            : new(harness.Services);
        Window window = new() { Content = page, Width = 1380, Height = 860 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            Settle(window);

            BooruWorkbenchView view = page.View;
            ComboBox mode = ById<ComboBox>(view, BooruWorkbenchView.ModeName);
            TextBox input = ById<TextBox>(view, BooruWorkbenchView.InputName);
            ToggleButton details = ById<ToggleButton>(view, "BooruMediaToggle");
            Button watchers = ById<Button>(view, BooruWorkbenchView.OpenWatchersName);
            IconLabel detailsLabel = Assert.IsAssignableFrom<IconLabel>(details.Content);
            IconLabel watcherLabel = Assert.IsAssignableFrom<IconLabel>(watchers.Content);

            Assert.True(mode.IsEffectivelyVisible);
            Assert.True(input.Bounds.Width >= 320 - 1, $"Field width at 1380 DIP: {input.Bounds.Width} DIP");
            Assert.False(detailsLabel.ShowLabel);
            Assert.Equal(0d, detailsLabel.Label.Opacity);
            foreach (ToggleButton segment in new[] { view.ViewToggle.First, view.ViewToggle.Second, view.ViewToggle.Third })
            {
                IconLabel segmentLabel = Assert.IsAssignableFrom<IconLabel>(segment.Content);
                Assert.False(segmentLabel.ShowLabel);
                Assert.Equal(0d, segmentLabel.Label.Opacity);
            }

            string compactCount = "(" + watcherCount.ToString(Texts.Culture) + ")";
            Assert.True(watcherLabel.ShowLabel);
            Assert.Equal(compactCount, watcherLabel.Text);
            Assert.Equal(1d, watcherLabel.Label.Opacity);
            Assert.True(watcherLabel.Label.Bounds.Width > 0);
            Assert.DoesNotContain(watcherLabel.Label.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.Equal(Texts.Count("booru.ui.tab.watchers", watcherCount), AutomationProperties.GetName(watchers));

            // At 1920 DIP the view/details labels and the full watcher caption return while mode remains visible.
            Resize(window, 1920);
            Assert.True(mode.IsEffectivelyVisible);
            Assert.True(detailsLabel.ShowLabel);
            Assert.Equal(1d, detailsLabel.Label.Opacity);
            foreach (ToggleButton segment in new[] { view.ViewToggle.First, view.ViewToggle.Second, view.ViewToggle.Third })
            {
                IconLabel segmentLabel = Assert.IsAssignableFrom<IconLabel>(segment.Content);
                Assert.True(segmentLabel.ShowLabel);
                Assert.Equal(1d, segmentLabel.Label.Opacity);
            }
            Assert.True(watcherLabel.ShowLabel);
            Assert.Equal(Texts.Count("booru.ui.tab.watchers", watcherCount), watcherLabel.Text);
            Assert.Equal(Texts.Count("booru.ui.tab.watchers", watcherCount), AutomationProperties.GetName(watchers));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    // With search memory private the new tab offers only pinned searches, never the history.
    [Fact]
    public void APrivateSearchMemoryOffersOnlyPinnedChipsOnTheNewTab() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using MeowChan.Persistence.ProfileLease lease = MeowChan.Persistence.ProfileLease.Acquire(profile.Path);
        MeowChan.Booru.BooruSearchMemoryStore store = new(lease);
        BooruUiHarness harness = new();
        MeowChan.Booru.BooruSearchMemoryScope scope = new(harness.Search.ProviderId, harness.Search.InstanceId);
        await store.RememberAsync(scope, "cat_ears rating:g");
        await store.RememberAsync(scope, "a__b");
        await store.PinAsync(scope, "_start");
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        bool isPrivate = false;
        view.AttachSearchMemory(store);
        model.Search.SearchMemoryIsPrivate = () => isPrivate;
        Window window = new() { Content = view, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            await BooruTestSupport.WaitAsync(() => view.NewTabChipsForTests.Count == 3, "the pinned and remembered chips");
            Assert.Equal(new[] { "_start", "a__b", "cat_ears rating:g" }, view.NewTabChipsForTests);
            var chip = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                button => button.Content is TextBlock { Text: "cat_ears rating:g" });
            ContextGestures.Click(chip);
            Assert.Equal("cat_ears rating:g", model.Search.View.Parsed.Canonical);

            isPrivate = true;
            view.RefreshTabTitles();
            await BooruTestSupport.WaitAsync(() => view.NewTabChipsForTests.Count == 1, "only the pinned chip");
            Assert.Equal(new[] { "_start" }, view.NewTabChipsForTests);
            Assert.Empty(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("cat_ears rating:g")]
    [InlineData("_start")]
    [InlineData("a__b")]
    public void SearchMenuLabelsShowLiteralUnderscores(string query) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string? invoked = null;
        MenuItem item = Assert.Single(new ContextMenuBuilder()
            .Command("booru.search.watch", () => invoked = query, label: query)
            .ComposeItems().OfType<MenuItem>());
        var text = new AccessText { Text = Assert.IsType<string>(item.Header) };
        text.Measure(Avalonia.Size.Infinity);
        Assert.Equal(query, string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns)
            .Select(run => run.Text.ToString())));
        Assert.Equal(query, AutomationProperties.GetName(item));
        item.Command!.Execute(null);
        Assert.Equal(query, invoked);
    });
}
