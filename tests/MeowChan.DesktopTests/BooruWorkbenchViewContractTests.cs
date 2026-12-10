using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruWorkbenchViewContractTests
{
    [Fact]
    public void WindowAndPageExposeTheSameSearchControls() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services);
        using BooruWorkbenchWindow window = new(harness.Services);
        window.Show();
        try
        {
            BooruWorkbenchView view = Assert.Single(window.GetVisualDescendants().OfType<BooruWorkbenchView>());
            Assert.Same(window.Model, view.Model);
            Assert.Equal(SearchControl<TextBox>(page.View, BooruWorkbenchView.InputName).Name,
                SearchControl<TextBox>(view, BooruWorkbenchWindow.InputName).Name);
            Assert.Equal(SearchControl<Button>(page.View, BooruWorkbenchView.SubmitName).Name,
                SearchControl<Button>(view, BooruWorkbenchWindow.SubmitName).Name);

            window.ShowQuery("cat");
            window.AddTagToSearch("blue_eyes");
            Assert.Equal("cat blue_eyes", window.Model.Search.View.Input);
            Assert.Empty(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RequestButtonsKeepDelegatingToTheExistingGuardedModels() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Search.OnSearch = async (_, _, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        };
        using BooruWorkbenchView view = new(harness.Services);
        Button submit = SearchControl<Button>(view, BooruWorkbenchView.SubmitName);
        Button cancel = SearchControl<Button>(view, BooruWorkbenchView.CancelName);
        Button retry = SearchControl<Button>(view, BooruWorkbenchView.RetryName);
        Assert.False(submit.IsEnabled);
        Click(submit);
        Assert.Empty(harness.Search.Searches);

        SearchControl<TextBox>(view, BooruWorkbenchView.InputName).Text = "cat";
        Dispatcher.UIThread.RunJobs();
        Assert.True(submit.IsEnabled);
        Click(submit);
        Assert.Single(harness.Search.Searches);
        Assert.False(submit.IsEnabled);
        Assert.True(cancel.IsVisible);
        Click(submit);
        Assert.Single(harness.Search.Searches);

        Click(cancel);
        Assert.True(retry.IsVisible);
        Assert.Equal(Texts.T("booru.ui.status.retry"), retry.Content);
        harness.Serve(pages: 1);
        Click(retry);
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(
            () => view.Model.Search.View.Status == BooruSearchStatus.Results, "the explicit retry"));
        Assert.Equal(2, harness.Search.Searches.Count);
    });

    [Fact]
    public void ARestoredSearchWithoutResultsOffersSearchAndUsesTheStoredQueryAndPage() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Serve(pages: 3);
        using BooruWorkbenchView view = new(harness.Services);
        var search = view.Model.Search;
        var target = new BooruSearchTabTarget(harness.Search.ProviderId, null, null, "stored_draft", Page: 2);
        view.SearchTabs.RestoreTargets(new BooruSearchTabState(0, [target]));
        Dispatcher.UIThread.RunJobs();

        Button action = SearchControl<Button>(view, BooruWorkbenchView.RetryName);
        Assert.True(search.View.NeedsLoad);
        Assert.True(action.IsVisible && action.IsEnabled);
        Assert.Equal(Texts.T("booru.ui.search"), action.Content);
        Assert.Empty(harness.Search.Searches);
        Click(action);
        BooruComponentDispatcher.WaitUntil(() => search.View.Status == BooruSearchStatus.Results, "the restored search");
        Assert.Equal(("stored_draft", 2), Assert.Single(harness.Search.Searches));
    });

    [Fact]
    public void SidebarShowsTheSelectedSourceAndLoadsItsOriginalForAnEqualPostId() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness first = new();
        BooruUiHarness second = new();
        FakeBooruSearchPort other = new() { ProviderId = "test-source", ProviderName = "Fixture provider" };
        BooruPostView original = BooruUiFixtures.Post("101");
        BooruPostView scoped = BooruPostView.From(original.Post with { Id = new(other.ProviderId, original.PostId) });
        first.Search.OnSearch = (query, page, _) =>
            Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, original)));
        other.OnSearch = (query, page, _) =>
            Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, scoped)));
        BooruWorkbenchServices otherSource = new(other, second.Queue, second.Watchers, second.Previews, second.Clock);
        using BooruPage page = new(first.Services, [first.Services, otherSource]);
        page.View.RestoreMediaSidebar(open: true);
        Window window = new() { Width = 1840, Height = 920, Content = page };
        window.Show();
        try
        {
            BooruMediaSidebarTests.Search(page.Model, page.View);
            BooruMediaSidebar sidebar = BooruMediaSidebarTests.Sidebar(page.View);
            string loadId = "BooruPanel" + BooruWorkbenchView.LoadPrefix + original.PostId;
            Button stale = BooruMediaSidebarTests.ById<Button>(sidebar, loadId);
            Assert.True(page.View.TryShowQueryInNewTab("cat", other));
            BooruMediaSidebarTests.Search(page.Model, page.View);
            BooruMediaSidebarTests.Settle(window);
            BooruMediaSidebarTests.ExpandInfo(sidebar, window);
            Control source = BooruMediaSidebarTests.ById<Control>(sidebar, "BooruMediaSource");
            Assert.Contains(other.ProviderName, AutomationProperties.GetName(source));

            Click(stale);
            Click(BooruMediaSidebarTests.ById<Button>(sidebar, loadId));
            BooruComponentDispatcher.WaitUntil(() => second.Queue.Loads.Count == 1, "the scoped original admission");
            Assert.Empty(first.Queue.Loads);
            Assert.Equal((original.PostId, BooruLoadOrigin.Search), Assert.Single(second.Queue.Loads));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MoebooruOriginalActionStaysDisabledForADeletedPostEvenWithAnAddress(bool deleted) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        FakeBooruSearchPort port = new() { ProviderId = "yandere", ProviderName = "yande.re" };
        Uri url = new("https://files.yande.re/image/7.png");
        BooruPostView post = BooruPostView.From(new BooruPost(new(port.ProviderId, "7"),
            BooruFieldPresence.Rating | BooruFieldPresence.Media | BooruFieldPresence.IsDeleted,
            Rating: BooruRating.General, IsDeleted: deleted, Media: [new(BooruMediaRole.Original, url)]));
        port.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(post));
        using BooruPage page = new(new BooruWorkbenchServices(port, harness.Queue, harness.Watchers, harness.Previews, harness.Clock));
        page.View.SetResultView(BooruResultView.List, save: false);
        Window window = new() { Width = 1440, Height = 800, Content = page };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "7", BooruInputMode.Post));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            BooruResultRowView row = Assert.Single(page.Model.Search.View.Rows);
            Assert.Equal(url, row.Post.Original?.Url);
            Assert.Equal(deleted ? BooruOriginalAccess.Restricted : BooruOriginalAccess.Available, row.Post.OriginalAccess);
            Button load = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                control => control.Name == BooruWorkbenchView.LoadPrefix + "7");
            Assert.True(load.IsEffectivelyVisible);
            Assert.Equal(!deleted, load.IsEffectivelyEnabled);
            Click(load);
            if (deleted) Assert.Empty(harness.Queue.Loads);
            else
            {
                BooruComponentDispatcher.WaitUntil(() => harness.Queue.Loads.Count == 1, "the active post's original admission");
                Assert.Equal(("7", BooruLoadOrigin.OneShot), Assert.Single(harness.Queue.Loads));
            }
        }
        finally { window.Close(); }
    });

    private static T SearchControl<T>(BooruWorkbenchView view, string name) where T : Control
    {
        return Assert.Single(view.GetLogicalDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == name);
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
