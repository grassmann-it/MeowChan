using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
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
    // Escape inside the sidebar closes Details and returns focus to the current hit.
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
        CloseWithEscape();
        Assert.True(Hit(view, "102").IsFocused);

        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Settle(window);
        Assert.True(sidebar.IsVisible && view.IsMediaSidebarAtBottom);
        CloseWithEscape();
        Assert.True(Hit(view, "102").IsFocused);

        // Wide again: the same open panel stands inline beside the hits.
        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Resize(window, 1280);
        Assert.True(sidebar.IsVisible);
        Assert.False(view.IsMediaSidebarAtBottom);
        Assert.True(handle.IsEffectivelyVisible);

        void CloseWithEscape()
        {
            Button download = ById<Button>(sidebar, "BooruPanelBooruLoad:102");
            Assert.True(download.IsEffectivelyVisible);
            Assert.True(download.Focus(NavigationMethod.Tab));
            Assert.True(download.IsFocused);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Settle(window);
            Assert.False(sidebar.IsEffectivelyVisible);
            Assert.False(handle.IsEffectivelyVisible);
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
        var cardBody = In(Assert.IsType<StackPanel>(status.Child), view);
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

    private static T ByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void AssertCentered(BooruWorkbenchView view, Control state)
    {
        Control host = ById<Control>(view, BooruWorkbenchView.StateHostName);
        Assert.True(host.IsVisualAncestorOf(state));
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center, host.HorizontalAlignment);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, host.VerticalAlignment);
        Control results = ById<Control>(view, "BooruResultScroll");
        Assert.True(state.Bounds.Width > 0 && state.Bounds.Height > 0);
        Assert.InRange(Math.Abs(In(state, view).Center.X - In(results, view).Center.X), 0, 1);
        Assert.InRange(Math.Abs(In(state, view).Center.Y - In(results, view).Center.Y), 0, 1);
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
        await store.RememberAsync(scope, "cat blue_eyes");
        await store.PinAsync(scope, "sky");
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        bool isPrivate = false;
        view.AttachSearchMemory(store);
        model.Search.SearchMemoryIsPrivate = () => isPrivate;
        Window window = new() { Content = view, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            await BooruTestSupport.WaitAsync(() => view.NewTabChipsForTests.Count == 2, "the pinned and remembered chips");
            Assert.Equal(new[] { "sky", "cat blue_eyes" }, view.NewTabChipsForTests);

            isPrivate = true;
            view.RefreshTabTitles();
            await BooruTestSupport.WaitAsync(() => view.NewTabChipsForTests.Count == 1, "only the pinned chip");
            Assert.Equal(new[] { "sky" }, view.NewTabChipsForTests);
            Assert.Empty(harness.Search.Searches);
        }
        finally { window.Close(); }
    });
}
