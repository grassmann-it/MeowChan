using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruSearchTabsAndBulkTests : IDisposable
{
    private readonly BooruUiHarness _h = new();
    private readonly BooruSearchModel _model;
    private int _limit = 3;

    public BooruSearchTabsAndBulkTests() => _model = new BooruSearchModel(_h.Search, _h.Queue, _h.Previews, _h.Clock);

    public void Dispose() => _model.Dispose();

    [Fact]
    public void StopNamesTheRunningQueryAfterAnotherSearchInTheSameTab() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        WithSearchWindow(harness, (window, view) => StopRunningSearch(window, view, harness));
    });

    private static void StopRunningSearch(Window window, BooruWorkbenchView view, BooruUiHarness harness)
    {
        BooruSearchModel search = view.Model.Search;
        TextBox input = Visual<TextBox>(view, BooruWorkbenchView.InputName);
        Submit(input, "cat");
        BooruComponentDispatcher.WaitUntil(() => search.View.Status == BooruSearchStatus.Results, "the cat search results");
        int tab = Assert.Single(view.SearchTabs.Ids);
        long idleOperationId = search.Bulk.OperationId;
        TaskCompletionSource<BooruCallResult<BooruResultPage>> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken ownerToken = default;
        CancellationToken dogToken = default;
        harness.Search.OnSearch = (query, page, token) =>
        {
            if (query == "dog")
            {
                dogToken = token;
                return Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                    BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("201"))));
            }
            ownerToken = token;
            return response.Task;
        };
        try
        {
            ClickSearchAction(view, "booru.search.download-all");
            BooruComponentDispatcher.WaitUntil(() => ownerToken.CanBeCanceled, "the bulk request to reach the provider");
            Submit(input, "dog");
            BooruComponentDispatcher.WaitUntil(() => search.View.ExecutedQuery == "dog"
                && search.View.Status == BooruSearchStatus.Results, "the dog search results in the same tab");
            ContextGestures.Settle(window);
            Assert.Equal("dog", search.View.ExecutedQuery);
            Assert.Equal(tab, view.SearchTabs.ActiveId);
            Assert.Equal(tab, search.Bulk.TabId);
            Assert.True(search.Bulk.IsRunning);
            Border status = Visual<Border>(view, BooruWorkbenchView.BulkStatusName);
            Assert.True(status.IsEffectivelyVisible);
            Assert.Contains("cat", BulkText(status).Text);
            Button stop = Visual<Button>(status, BooruWorkbenchView.DownloadAllName);
            Assert.True(stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled);
            string label = Texts.T("booru.bulk.stop") + " · cat";
            Assert.Equal(label, stop.Content);
            Assert.StartsWith(label, Assert.IsType<string>(ToolTip.GetTip(stop)), StringComparison.Ordinal);
            Assert.Equal(label, AutomationProperties.GetName(stop));
            Assert.False(search.CancelBulk(tab, operationId: idleOperationId));
            Assert.False(ownerToken.IsCancellationRequested);
            ContextGestures.Click(stop);
            Assert.True(ownerToken.IsCancellationRequested);
            Assert.True(dogToken.CanBeCanceled);
            Assert.False(dogToken.IsCancellationRequested);
            Assert.Equal("201", Assert.Single(search.View.Rows).Post.PostId);
        }
        finally
        {
            response.SetResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page("cat", 1, true, BooruUiFixtures.Post("101"))));
            BooruComponentDispatcher.WaitUntil(() => !search.Bulk.IsRunning, "bulk collection to finish");
        }
        Assert.Equal(BooruBulkEnd.Canceled, search.Bulk.End);
        Assert.Equal(new[] { ("cat", 1), ("cat", 1), ("dog", 1) }, harness.Search.Searches);
        Assert.Empty(harness.Queue.Loads);
    }

    [Fact]
    public void BulkStatusFollowsTheTabAndResultsThatStartedIt() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        using BooruWorkbenchView view = new(harness.Services);
        BooruSearchModel search = view.Model.Search;
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(search, "cat"));
        BooruComponentDispatcher.Wait(search.DownloadAllAsync());
        Dispatcher.UIThread.RunJobs();

        int original = Assert.Single(view.SearchTabs.Ids);
        Assert.True(Status().IsVisible);
        Assert.True(view.SearchTabs.Add(copyCurrent: true) > 0);
        Dispatcher.UIThread.RunJobs();
        Assert.False(Status().IsVisible);
        Assert.True(view.SearchTabs.Select(original));
        Dispatcher.UIThread.RunJobs();
        Assert.True(Status().IsVisible);
        BooruComponentDispatcher.Wait(search.SubmitAsync());
        Dispatcher.UIThread.RunJobs();
        Assert.False(Status().IsVisible);

        Border Status()
        {
            return Assert.Single(view.SearchContent.GetLogicalDescendants().OfType<Border>(),
                control => AutomationProperties.GetAutomationId(control) == BooruWorkbenchView.BulkStatusName);
        }
    });

    [Theory]
    [InlineData(1, 2)]
    [InlineData(8, 9)]
    [InlineData(32, 33)]
    public void OldCapacityIsConvertedOnceThroughProfileAndTransfer(int legacy, int total)
    {
        Assert.Equal((9, 2, 33), (new Config().BooruSearchTabs, Config.BooruSearchTabsMinimum, Config.BooruSearchTabsMaximum));
        Config old = JsonSerializer.Deserialize($$"""{"BooruSearchTabs":{{legacy}}}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(total, old.BooruSearchTabs);
        old.Validate();
        var transfer = SettingsTransfer.Export(old);
        Assert.Equal(legacy, transfer[nameof(Config.BooruSearchTabs)]!.GetValue<int>());
        Assert.Equal(total, transfer.Deserialize(ConfigJsonContext.Default.Config)!.BooruSearchTabs);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruSearchTabs = 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruSearchTabs = 34 }.Validate());
    }

    [Fact]
    public async Task SwitchingTabSnapshotsKeepsExistingPreviewsAndDefersCancelledPreviewsUntilVisible()
    {
        BooruSearchTabs tabs = new(_model, () => _limit);
        _h.Serve(perPage: 2);
        TaskCompletionSource previewStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Previews.OnPreviewAsync = async (post, token) =>
        {
            if (post.PostId == "101") return BooruUiFixtures.Png(1);
            previewStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return null;
        };

        await BooruTestSupport.SearchAsync(_model, "cat");
        await previewStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await BooruTestSupport.WaitAsync(() => _model.View.Rows[0].Preview == BooruPreviewState.Ready, "the first preview");
        byte[]? ready = _model.View.Rows[0].PreviewBytes;
        int requests = _h.Search.Requests;
        int previews = _h.Previews.Requests;
        int second = tabs.Add(copyCurrent: true);
        _h.Queue.States["101"] = BooruLocalState.Loaded;

        Assert.True(tabs.Select(tabs.Ids[0]));
        Assert.True(tabs.Select(second));
        await BooruTestSupport.WaitAsync(() => _model.View.Rows[0].Load == BooruRowLoad.AlreadyLoaded, "the restored queue state");
        Assert.Equal("cat", _model.View.ExecutedQuery);
        Assert.Same(ready, _model.View.Rows[0].PreviewBytes);
        Assert.Equal(BooruPreviewState.Pending, _model.View.Rows[1].Preview);
        Assert.Equal(requests, _h.Search.Requests);
        Assert.Equal(previews, _h.Previews.Requests);
        Assert.Empty(_h.Previews.SampleRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchTokenSurvivesItsUsersAndIsDisposedAfterCancellation(bool disposeModel)
    {
        BooruSearchTabs tabs = new(_model);
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Search.OnSearch = async (query, page, token) =>
        {
            started.SetResult(token);
            await release.Task;
            return BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true));
        };
        _model.SetInput("cat");
        Task search = _model.SubmitAsync();
        CancellationToken token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        WaitHandle handle = token.WaitHandle;
        try
        {
            if (disposeModel) _model.Dispose();
            else tabs.Add(copyCurrent: false);
            Assert.True(token.IsCancellationRequested);
            Assert.Same(handle, token.WaitHandle);
        }
        finally { release.TrySetResult(); }
        await search;
        await BooruTestSupport.WaitAsync(
            () => Record.Exception(() => { _ = token.WaitHandle; }) is ObjectDisposedException, "retired search token disposal");
    }

    [Fact]
    public async Task OpenInNewTabCopiesTheSearchAndTheLimitHolds()
    {
        BooruSearchTabs tabs = new(_model, () => _limit);
        await BooruTestSupport.SearchAsync(_model, "cat");
        int copy = tabs.Add(copyCurrent: true);
        Assert.Equal("cat", _model.View.ExecutedQuery);
        Assert.Equal(copy, tabs.ActiveId);
        tabs.Add(false);
        Assert.Equal(3, tabs.Ids.Count);
        Assert.False(tabs.CanAdd);
        Assert.Equal(-1, tabs.Add(false));
        Assert.Equal(3, tabs.Ids.Count);
    }

    [Fact]
    public async Task ClosingTheActiveTabActivatesItsLeftNeighbourAndTheLastTabReturnsToEmpty()
    {
        BooruSearchTabs tabs = new(_model, () => _limit);
        await BooruTestSupport.SearchAsync(_model, "cat");
        int a = tabs.Add(false);
        await BooruTestSupport.SearchAsync(_model, "dog");
        int b = tabs.Add(false);
        int first = tabs.Ids[0];
        Assert.True(tabs.Close(b));
        Assert.Equal(a, tabs.ActiveId);
        Assert.Equal("dog", _model.View.ExecutedQuery);
        Assert.True(tabs.Close(a));
        Assert.Equal(first, tabs.ActiveId);
        Assert.Equal("cat", _model.View.ExecutedQuery);
        Assert.True(tabs.Close(first));
        Assert.Empty(tabs.Ids);
        Assert.Null(tabs.ActiveId);
        Assert.Empty(_model.View.Input);
        Assert.Null(_model.View.ExecutedQuery);
    }

    [Fact]
    public void ALimitBelowTheMinimumStillAllowsTwoTabs()
    {
        BooruSearchTabs tabs = new(_model, () => -5);
        Assert.Equal(2, tabs.Limit);
        Assert.True(tabs.Add(false) > 0);
        Assert.True(tabs.Add(false) > 0);
        Assert.False(tabs.CanAdd);
    }

    [Fact]
    public async Task DownloadAllReadsAtMostFivePagesQueuesEachOriginalOnceAndNeverClaimsCompletion()
    {
        _ = new BooruSearchTabs(_model);
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, false,
            Enumerable.Range(0, 20).Select(i => BooruUiFixtures.Post((page * 100 + i).ToString())).ToArray())));
        await BooruTestSupport.SearchAsync(_model, "cat");
        int before = _h.Search.Searches.Count;
        Assert.True(_model.CanDownloadAll);
        await _model.DownloadAllAsync();
        BooruBulkView bulk = _model.Bulk;
        Assert.Equal(5, _h.Search.Searches.Count - before);
        Assert.Equal((BooruBulkPhase.Finished, BooruBulkEnd.PageLimit, 5, 100, 100), (bulk.Phase, bulk.End, bulk.PagesRead, bulk.Found, bulk.Queued));
        Assert.Equal(100, _h.Queue.Loads.Count);
        Assert.All(_h.Queue.LoadQueries, query => Assert.Equal("cat", query));
        Assert.All(_h.Queue.Loads, load => Assert.Equal(BooruLoadOrigin.Search, load.Origin));
    }

    [Fact]
    public async Task DownloadAllCountsWithoutOriginalAndStopsAtTheSourceEndOrAnError()
    {
        _ = new BooruSearchTabs(_model);
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(page == 1
            ? BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, 1, false, BooruUiFixtures.Post("1"), BooruUiFixtures.Post("2", BooruOriginalAccess.NotOffered), BooruUiFixtures.Post("1")))
            : BooruCallResult<BooruResultPage>.Of(BooruCallStatus.RateLimited));
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.DownloadAllAsync();
        BooruBulkView bulk = _model.Bulk;
        Assert.Equal((BooruBulkEnd.Blocked, 1, 2, 1, 1), (bulk.End, bulk.PagesRead, bulk.Found, bulk.Queued, bulk.NoOriginal));
    }

    [Fact]
    public async Task DownloadAllAppliesTheNewCeilingToAnInFlightPage()
    {
        BooruUiHarness harness = new();
        BooruContentSettings initial = new(BooruPostClaimRating.Explicit, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, initial, new BooruContentFilter(1, initial)));
        using BooruSearchModel model = new([new(harness.Search, harness.Queue, harness.Previews, null, content)], harness.Clock);
        _ = new BooruSearchTabs(model);
        harness.Serve(pages: 1, perPage: 2);
        await BooruTestSupport.SearchAsync(model, "cat");

        TaskCompletionSource<BooruCallResult<BooruResultPage>> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Search.OnSearch = (_, _, _) => response.Task;
        Task download = model.DownloadAllAsync();
        Assert.True(model.Bulk.IsRunning);
        Assert.Equal(new[] { ("cat", 1), ("cat", 1) }, harness.Search.Searches);

        BooruContentSettings stricter = initial with { MaximumRating = BooruPostClaimRating.General };
        content.Publish(new(BooruContentProfileState.Ready, stricter, new BooruContentFilter(2, stricter)));
        response.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 1, true,
            BooruUiFixtures.Post("1", rating: BooruRating.Explicit), BooruUiFixtures.Post("2", rating: BooruRating.General))));
        await download.WaitAsync(TimeSpan.FromSeconds(5));

        BooruBulkView bulk = model.Bulk;
        Assert.Equal((BooruBulkEnd.SourceEnd, 2, 1, 1), (bulk.End, bulk.Found, bulk.HiddenCount, bulk.Queued));
        Assert.Equal(("2", BooruLoadOrigin.Search), Assert.Single(harness.Queue.Loads));
        Assert.Equal("cat", Assert.Single(harness.Queue.LoadQueries));
    }

    [Fact]
    public async Task ClosingTheBulkOwnerCancelsEvenIfTheProviderCompletesAfterCancellation()
    {
        BooruSearchTabs tabs = new(_model);
        _h.Serve(pages: 1, perPage: 1);
        await BooruTestSupport.SearchAsync(_model, "cat");
        int owner = tabs.Ids[0];
        TaskCompletionSource<BooruCallResult<BooruResultPage>> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        _h.Search.OnSearch = (_, _, cancellation) => { token = cancellation; return response.Task; };
        Task bulk = _model.DownloadAllAsync();
        int second = tabs.Add(copyCurrent: true);
        Assert.Equal(owner, _model.Bulk.TabId);
        _model.CancelBulk();
        Assert.False(token.IsCancellationRequested);
        Assert.True(tabs.Close(owner));
        Assert.Equal(second, tabs.ActiveId);
        Assert.True(token.IsCancellationRequested);
        response.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 1, true, BooruUiFixtures.Post("101"))));
        await bulk.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(BooruBulkEnd.Canceled, _model.Bulk.End);
        Assert.Empty(_h.Queue.Loads);
    }

    [Fact]
    public async Task DownloadAllIsRefusedForAPostLookupAndWithoutAShownSearch()
    {
        Assert.False(_model.CanDownloadAll);
        await BooruTestSupport.SearchAsync(_model, "12345", BooruInputMode.Post);
        Assert.False(_model.CanDownloadAll);
        await _model.DownloadAllAsync();
        Assert.Equal(BooruBulkPhase.Idle, _model.Bulk.Phase);
    }

    [Fact]
    public async Task DownloadPageQueuesLoadedPostsWithoutSendingAnotherSearchRequest()
    {
        _ = new BooruSearchTabs(_model);
        BooruPostView[] posts = Enumerable.Range(1, 20)
            .Select(i => BooruUiFixtures.Post(i.ToString(), preview: false)).ToArray();
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, isEnd: false, posts)));
        HashSet<string> alreadySaved = ["1", "2", "3", "4", "5"];
        _h.Queue.OnLoad = (post, _) => Task.FromResult(new BooruLoadResult(
            alreadySaved.Contains(post.PostId) ? BooruLoadStatus.AlreadyLoaded : BooruLoadStatus.Queued));

        await BooruTestSupport.SearchAsync(_model, "cat");
        int searchesBefore = _h.Search.Searches.Count;
        Assert.True(_model.CanDownloadPage);

        await _model.DownloadPageAsync();

        BooruBulkView bulk = _model.Bulk;
        Assert.Equal(searchesBefore, _h.Search.Searches.Count);
        Assert.True(bulk.PageOnly);
        Assert.Equal(1, bulk.PageNumber);
        Assert.Equal((BooruBulkPhase.Finished, BooruBulkEnd.SourceEnd, 1, 20, 15, 5, 0, 0, 0),
            (bulk.Phase, bulk.End, bulk.PagesRead, bulk.Found, bulk.Queued, bulk.AlreadySaved, bulk.AlreadyQueued, bulk.NoOriginal, bulk.Failed));
        Assert.Equal(20, _h.Queue.Loads.Count);
        Assert.All(_h.Queue.LoadQueries, query => Assert.Equal("cat", query));
        Assert.All(_h.Queue.Loads, load => Assert.Equal(BooruLoadOrigin.Search, load.Origin));
    }

    [Fact]
    public async Task DownloadPageHonorsCancellationAndContentRulesWithoutSearchingAgain()
    {
        BooruUiHarness harness = new();
        BooruContentSettings allowAll = new(BooruPostClaimRating.Explicit, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, allowAll, new BooruContentFilter(1, allowAll)));
        using BooruSearchModel model = new([new(harness.Search, harness.Queue, harness.Previews, null, content)], harness.Clock);
        _ = new BooruSearchTabs(model);
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, isEnd: true,
                BooruUiFixtures.Post("1", rating: BooruRating.General, preview: false),
                BooruUiFixtures.Post("2", rating: BooruRating.Explicit, preview: false),
                BooruUiFixtures.Post("3", rating: BooruRating.General, preview: false),
                BooruUiFixtures.Post("4", rating: BooruRating.General, preview: false))));

        await BooruTestSupport.SearchAsync(model, "cat");
        int searchesBefore = harness.Search.Searches.Count;

        // Tighten content rules mid-download (after post 1 enters) so post 2 is hidden, then cancel on post 3 so post 4 is skipped.
        BooruContentSettings generalOnly = new(BooruPostClaimRating.General, string.Empty, []);
        TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource thirdEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseThird = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Queue.OnLoad = async (post, _) =>
        {
            if (post.PostId == "1")
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
            else if (post.PostId == "3")
            {
                thirdEntered.TrySetResult();
                await releaseThird.Task.ConfigureAwait(false);
            }
            return new BooruLoadResult(BooruLoadStatus.Queued);
        };

        Task download = model.DownloadPageAsync();
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        content.Publish(new(BooruContentProfileState.Ready, generalOnly, new BooruContentFilter(2, generalOnly)));
        releaseFirst.SetResult();

        await thirdEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.CancelBulk();
        releaseThird.SetResult();
        await download.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(searchesBefore, harness.Search.Searches.Count);
        Assert.True(model.Bulk.PageOnly);
        Assert.Equal(BooruBulkEnd.Canceled, model.Bulk.End);
        Assert.Equal(2, model.Bulk.Queued);
        Assert.Equal(1, model.Bulk.HiddenCount);
        Assert.Equal(["1", "3"], harness.Queue.Loads.Select(load => load.PostId));
    }

    [Fact]
    public async Task DownloadPageIsRefusedWithoutLoadedTagResults()
    {
        Assert.False(_model.CanDownloadPage);
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, isEnd: true)));
        await BooruTestSupport.SearchAsync(_model, "empty_query");
        Assert.False(_model.CanDownloadPage);
        await BooruTestSupport.SearchAsync(_model, "12345", BooruInputMode.Post);
        Assert.False(_model.CanDownloadPage);
        await _model.DownloadPageAsync();
        Assert.Equal(BooruBulkPhase.Idle, _model.Bulk.Phase);
    }

    [Fact]
    public void DownloadPageMenuQueuesCurrentPageAndShowsPageResultStatus() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruPostView[] posts = Enumerable.Range(1, 20)
            .Select(i => BooruUiFixtures.Post(i.ToString(), preview: false)).ToArray();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, isEnd: false, posts)));
        HashSet<string> alreadySaved = ["1", "2", "3", "4", "5"];
        harness.Queue.OnLoad = (post, _) => Task.FromResult(new BooruLoadResult(
            alreadySaved.Contains(post.PostId) ? BooruLoadStatus.AlreadyLoaded : BooruLoadStatus.Queued));

        WithSearchWindow(harness, (window, view) => DownloadPage(window, view, harness, posts));
    });

    private static void WithSearchWindow(BooruUiHarness harness, Action<Window, BooruWorkbenchView> action)
    {
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 760 };
        try
        {
            window.Show();
            window.Activate();
            ContextGestures.Settle(window);
            action(window, page.View);
        }
        finally { window.Close(); }
    }

    private static void DownloadPage(Window window, BooruWorkbenchView view, BooruUiHarness harness, BooruPostView[] posts)
    {
        BooruSearchModel search = view.Model.Search;
        Assert.False(Visual<Button>(view, BooruWorkbenchView.DownloadPageName).IsEffectivelyVisible);

        Submit(Visual<TextBox>(view, BooruWorkbenchView.InputName), "cat");
        BooruComponentDispatcher.WaitUntil(() => search.View.Status == BooruSearchStatus.Results, "the cat search results");
        ContextGestures.Settle(window);
        int tab = Assert.Single(view.SearchTabs.Ids);
        int searchesBefore = harness.Search.Searches.Count;
        ClickSearchAction(view, "booru.search.download-page");
        BooruComponentDispatcher.WaitUntil(() => search.Bulk.Phase == BooruBulkPhase.Finished, "page download finished");
        ContextGestures.Settle(window);

        Assert.Equal(tab, view.SearchTabs.ActiveId);
        Assert.Equal(tab, search.Bulk.TabId);
        Assert.Equal(searchesBefore, harness.Search.Searches.Count);
        Assert.Equal(posts.Select(post => post.PostId).Order(), harness.Queue.Loads.Select(load => load.PostId).Order());
        Assert.All(harness.Queue.LoadQueries, query => Assert.Equal("cat", query));
        Assert.Equal((true, 1, 20, 15, 5), (search.Bulk.PageOnly, search.Bulk.PageNumber, search.Bulk.Found, search.Bulk.Queued, search.Bulk.AlreadySaved));
        Border status = Visual<Border>(view, BooruWorkbenchView.BulkStatusName);
        Assert.True(status.IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.bulk.pageResult", 1, "cat", 20, 15, 0, 5, 0, 0), BulkText(status).Text);
    }

    private static TextBlock BulkText(Border status) =>
        Assert.Single(Assert.IsAssignableFrom<Panel>(status.Child).Children.OfType<TextBlock>());

    private static void Submit(TextBox input, string query)
    {
        input.Text = query;
        ContextGestures.KeyStroke(input, Key.Enter, PhysicalKey.Enter);
    }

    private static void ClickSearchAction(BooruWorkbenchView view, string id)
    {
        Button options = Visual<Button>(view, BooruWorkbenchView.SearchOverflowName);
        ContextGestures.Click(options);
        MenuFlyout menu = Assert.IsType<MenuFlyout>(options.Flyout);
        Assert.True(menu.IsOpen);
        MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), entry => AutomationProperties.GetAutomationId(entry) == id);
        Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
        ContextGestures.ClickMenuItem(item, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item)), moveFirst: true);
    }

    private static T Visual<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);
}
