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
    // At 700 DIP the Details switch opens the panel as an overlay at the right; Esc closes it and gives the focus back to the switch;
    // the panel's download is reachable meanwhile, and the hits keep the whole width.
    [Fact]
    public void BelowTheInlineWidthDetailsOpensAnOverlayThatEscapeClosesWithFocusBack() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        Resize(window, 700);
        BooruMediaSidebar sidebar = Sidebar(view);
        ToggleButton details = ById<ToggleButton>(view, "BooruMediaToggle");
        Assert.True(sidebar.IsVisible);
        Assert.True(view.MediaSidebarIsOverlayForTests);
        Assert.True(details.IsEnabled);
        Assert.DoesNotContain(Texts.T("media.layout.panel.collapsed", 728), Assert.IsType<string>(ToolTip.GetTip(details)));
        Control layout = Assert.IsAssignableFrom<Control>(sidebar.Parent);
        Assert.True(ById<Control>(view, "BooruResultScroll").Bounds.Width >= layout.Bounds.Width - 1);
        Assert.True(ById<Control>(view, "BooruMediaOverlayShadow").IsVisible);

        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Settle(window);
        Assert.False(sidebar.IsVisible);
        Assert.True(details.IsFocused);

        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Settle(window);
        Assert.True(sidebar.IsVisible && view.MediaSidebarIsOverlayForTests);
        Assert.True(sidebar.IsKeyboardFocusWithin);
        Button download = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
        Assert.True(download.IsEffectivelyVisible && download.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Settle(window);
        Assert.False(sidebar.IsVisible);
        Assert.True(details.IsFocused);

        // Wide again: the same open panel stands inline beside the hits.
        ContextGestures.KeyStroke(details, Key.Space, PhysicalKey.Space);
        Resize(window, 1280);
        Assert.True(sidebar.IsVisible);
        Assert.False(view.MediaSidebarIsOverlayForTests);
        Assert.False(ById<Control>(view, "BooruMediaOverlayShadow").IsVisible);
    });

    // Each state stands centred with one action: a new tab offers its search chips, an error offers Retry, hits hidden by the content
    // rules offer the content rules.
    [Fact]
    public void ANewTabShowsItsSourceAnExampleAndNoExtraStatusLine() => InWindow((harness, model, view, window) =>
    {
        Settle(window);
        WorkspaceEmptyState state = ById<WorkspaceEmptyState>(view, "BooruNewTabState");
        Assert.True(state.IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.empty.newTab.title", model.Search.View.ProviderName), state.Title);
        Assert.StartsWith(Texts.T("booru.empty.newTab.example", string.Empty).TrimEnd(), state.Sentence!.Text);
        Assert.False(ById<Control>(view, BooruWorkbenchView.StatusName).IsVisible);
        Control host = ById<Control>(view, BooruWorkbenchView.StateHostName);
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center, host.HorizontalAlignment);
        Assert.Contains("primary", ById<Button>(view, BooruWorkbenchView.SubmitName).Classes);
        Assert.Empty(harness.Search.Searches);
    });

    [Fact]
    public void AFailedSearchShowsItsSentenceWithRetryInTheCentre() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed));
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
        Settle(window);
        Control status = ById<Control>(view, BooruWorkbenchView.StatusName);
        Assert.True(status.IsEffectivelyVisible);
        Assert.True(status.GetVisualAncestors().OfType<Control>().Any(control => control.Name == BooruWorkbenchView.StateHostName));
        Button retry = ById<Button>(view, BooruWorkbenchView.RetryName);
        Assert.True(retry.IsEffectivelyVisible);
        Assert.False(ById<WorkspaceEmptyState>(view, "BooruNewTabState").IsVisible);
        Assert.False(ById<Control>(view, BooruWorkbenchView.NoticeBandName).IsVisible);
    });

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
