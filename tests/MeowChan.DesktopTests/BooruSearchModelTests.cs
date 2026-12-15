using MeowChan.Booru;
using MeowChan.PluginSdk;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed class BooruSearchModelTests : IDisposable
{
    private readonly BooruUiHarness _h = new();
    private readonly BooruSearchModel _model;

    public BooruSearchModelTests() =>
        _model = new BooruSearchModel(_h.Search, _h.Queue, _h.Previews, _h.Clock);

    public void Dispose() => _model.Dispose();

    [Theory]
    [InlineData("malformed")]
    [InlineData("not-json")]
    public async Task InvalidResponseFormatIsShownAsAFailure(string code)
    {
        _h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed, code));
        await BooruTestSupport.SearchAsync(_model, "wolf");
        Assert.Equal(BooruSearchStatus.Failed, _model.View.Status);
        Assert.Empty(_model.View.Rows);
        Assert.True(_model.View.CanRetry);
        Assert.Equal(Texts.T("booru.ui.status.responseFormat", _model.View.ProviderName), BooruText.SearchStatus(_model.View, paused: false));
    }

    // ---- nothing is requested without an explicit action ----------------------------------------

    [Fact]
    public void EditingTheFieldAndSwitchingModeSendNothing()
    {
        _model.SetInput("cat blue_eyes");
        _model.SetMode(BooruInputMode.Post);
        _model.SetMode(BooruInputMode.Tags);
        _model.Tick();
        Assert.Equal(0, _h.ProviderRequests);
        Assert.Equal(BooruSearchStatus.Idle, _model.View.Status);
    }

    [Fact]
    public async Task InvalidAndEmptyInputAreExplainedWithoutARequest()
    {
        await BooruTestSupport.SearchAsync(_model, "   ");
        Assert.Equal(BooruSearchStatus.Idle, _model.View.Status);

        await BooruTestSupport.SearchAsync(_model, "a b c");
        Assert.Equal(BooruSearchStatus.InvalidInput, _model.View.Status);
        Assert.Equal(BooruInputIssue.TooManyTags, _model.View.Parsed.Issue);

        await BooruTestSupport.SearchAsync(_model, "cat rating:z");
        Assert.Equal(BooruInputIssue.Rating, _model.View.Parsed.Issue);

        await BooruTestSupport.SearchAsync(_model, "007", BooruInputMode.Post);
        Assert.Equal(BooruInputIssue.PostId, _model.View.Parsed.Issue);

        await BooruTestSupport.SearchAsync(_model, "https://danbooru.donmai.us/posts/12345?q=cat", BooruInputMode.Post);
        Assert.Equal(BooruInputIssue.PostLink, _model.View.Parsed.Issue);
        await BooruTestSupport.SearchAsync(_model, "https://example.com/posts/12345", BooruInputMode.Tags);
        Assert.Equal(BooruInputIssue.PostLink, _model.View.Parsed.Issue);
        Assert.Equal(0, _h.ProviderRequests);
    }

    [Fact]
    public async Task SubmitIsDiscardedIfItsTabChangesBeforeRequestAdmission()
    {
        _h.Serve();
        _model.ReadPagerLimits = () =>
        {
            _model.Restore(null, 2);
            _model.SetInput("new tab");
            return BooruPagerLimits.Default;
        };

        await BooruTestSupport.SearchAsync(_model, "cat");

        Assert.Empty(_h.Search.Searches);
        Assert.Equal(2, _model.View.ResultRevision.TabId);
        Assert.Equal("new tab", _model.View.Input);
        Assert.Null(_model.View.ExecutedQuery);
    }

    [Fact]
    public async Task PreviewBackoffAndRetryLimitSurviveATabSwitchAndResetOnRefresh()
    {
        _h.Serve(pages: 1, perPage: 1);
        _h.Previews.OnPreview = _ => null;
        _model.ReadPreviewRetryLimits = () => new(Retries: 2, BackoffSeconds: 3);
        await BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.SettleAsync(_model);
        BooruPostKey post = Assert.Single(_model.View.Rows).Post.Identity;

        _h.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(Request());
        _h.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Request());
        await BooruTestSupport.SettleAsync(_model);
        Assert.Equal(2, _h.Previews.Requests);

        BooruSearchView saved = _model.View;
        _model.Restore(null, 2);
        _model.Restore(saved, 1);
        _h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(Request());
        _h.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Request());
        await BooruTestSupport.SettleAsync(_model);
        Assert.Equal(3, _h.Previews.Requests);

        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(Request());
        Assert.Equal(BooruPreviewState.Unavailable, Assert.Single(_model.View.Rows).Preview);
        Assert.Equal(3, _h.Previews.Requests);

        _h.Previews.OnPreview = _ => BooruUiFixtures.Png(101);
        await _model.RefreshAsync();
        await BooruTestSupport.SettleAsync(_model);
        Assert.Equal(BooruPreviewState.Ready, Assert.Single(_model.View.Rows).Preview);
        Assert.Equal(4, _h.Previews.Requests);

        bool Request() => _model.RequestVisiblePreview(_model.View.ResultRevision, post);
    }

    [Fact]
    public async Task APreviewDeferredByContentAuthorizationCanLoadWhenAllowedAgain()
    {
        _h.Serve(pages: 1, perPage: 1);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Previews.OnPreviewAsync = (_, token) =>
        {
            started.TrySetResult();
            return response.Task.WaitAsync(token);
        };
        await BooruTestSupport.SearchAsync(_model, "cat");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _h.Queue.OnResolveContent = _ => null;
        response.SetResult(BooruUiFixtures.Png(101));
        await BooruTestSupport.SettleAsync(_model);
        BooruResultRowView row = Assert.Single(_model.View.Rows);
        Assert.Equal(BooruPreviewState.Pending, row.Preview);
        Assert.Null(row.PreviewBytes);
        Assert.False(_model.RequestVisiblePreview(_model.View.ResultRevision, row.Post.Identity));

        _h.Queue.OnResolveContent = null;
        Assert.True(_model.RequestVisiblePreview(_model.View.ResultRevision, row.Post.Identity));
        await BooruTestSupport.SettleAsync(_model);
        Assert.Equal(BooruPreviewState.Ready, Assert.Single(_model.View.Rows).Preview);
        Assert.Equal(2, _h.Previews.Requests);
    }

    // ---- no hidden rating filter ------------------------------------------------------------------

    [Theory]
    [InlineData("cat")]
    [InlineData("cat blue_eyes")]
    [InlineData("  CAT   blue_eyes ")]
    public async Task TheQuerySentIsTheCanonicalFieldWithNoRatingTermAdded(string input)
    {
        await BooruTestSupport.SearchAsync(_model, input);
        string sent = Assert.Single(_h.Search.Searches).Query;
        Assert.Equal(_model.View.Parsed.Canonical, sent);
        Assert.DoesNotContain("rating", sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-", sent);
        Assert.Equal(sent, _model.View.ExecutedQuery);
    }

    [Fact]
    public async Task ARatingTermTheUserTypedIsSentOnceAndNeverAdditionalOnes()
    {
        await BooruTestSupport.SearchAsync(_model, "cat rating:g");
        string sent = Assert.Single(_h.Search.Searches).Query;
        Assert.Equal(1, sent.Split(' ').Count(term => term.StartsWith("rating:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task OnlySuccessfulExplicitTagSearchesAreRememberedAndPrivateRequestsStayPrivate()
    {
        List<string> remembered = [];
        bool privateSearch = false;
        _model.SearchMemoryIsPrivate = () => privateSearch;
        _model.RememberSearch = (scope, query) =>
        {
            Assert.Equal(_h.Search.ProviderId, scope.Source);
            Assert.Equal(_h.Search.InstanceId, scope.Instance);
            remembered.Add(query);
            return Task.CompletedTask;
        };
        _h.Serve(pages: 3);
        await BooruTestSupport.SearchAsync(_model, "internal_navigation");
        _model.SetInput("ordinary");
        await _model.SubmitAsync(remember: true);
        await _model.GoToPageAsync(2);

        var provider = new TaskCompletionSource<BooruCallResult<BooruResultPage>>();
        _h.Search.OnSearch = (_, _, _) => provider.Task;
        privateSearch = true;
        _model.SetInput("private_at_start");
        Task running = _model.SubmitAsync(remember: true);
        privateSearch = false;
        provider.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("private_at_start", 1, true)));
        await running;

        provider = new();
        _model.SetInput("private_at_finish");
        running = _model.SubmitAsync(remember: true);
        privateSearch = true;
        provider.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("private_at_finish", 1, true)));
        await running;
        privateSearch = false;

        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true)));
        _model.SetInput("zero_matches");
        await _model.SubmitAsync(remember: true);
        Assert.Equal(new[] { "ordinary", "zero_matches" }, remembered);
    }

    [Fact]
    public async Task NextPageRepeatsTheDisplayedQueryNotUnsentEdits()
    {
        _h.Serve(pages: 3);
        await BooruTestSupport.SearchAsync(_model, "cat");
        _model.SetInput("dog");
        await _model.GoToPageAsync(2);
        Assert.Equal(("cat", 2), _h.Search.Searches[1]);
    }

    // ---- bounded paging ------------------------------------------------------------------------------

    [Fact]
    public async Task PagingIsBoundedToTheConfiguredLimitAndStopsAtTheProvidersEnd()
    {
        _h.Serve(pages: 10);
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.False(_model.View.HasPreviousPage);
        for (int page = 2; page <= Config.BooruSearchPagesDefault; page++)
        {
            Assert.True(_model.View.HasNextPage);
            await _model.GoToPageAsync(page);
        }
        Assert.Equal(Config.BooruSearchPagesDefault, _model.View.Page);
        Assert.False(_model.View.HasNextPage);
        Assert.True(_model.View.PageLimitReached);
        int requests = _h.Search.Searches.Count;
        await _model.GoToPageAsync(Config.BooruSearchPagesDefault + 1);
        Assert.Equal(requests, _h.Search.Searches.Count);

        // The provider's own end also ends the paging, without hitting the bound.
        _h.Serve(pages: 2);
        await BooruTestSupport.SearchAsync(_model, "dog");
        await _model.GoToPageAsync(2);
        Assert.False(_model.View.HasNextPage);
        Assert.False(_model.View.PageLimitReached);
        Assert.True(_model.View.HasPreviousPage);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("http-523")]
    public async Task APageAfterOneIsNeverADeadEndAndRecoveryRepeatsTheExactQueryAndPage(string kind)
    {
        _h.Serve(pages: 10);
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.GoToPageAsync(2);
        await _model.GoToPageAsync(3);
        TaskCompletionSource<BooruCallResult<BooruResultPage>> gate = new();
        bool fail = true;
        var failure = kind == "http-523"
            ? BooruSdkMapper.Map(new BooruSearchFailure(_h.Search.ProviderId, new FailureDetail(kind, "not UI text", 523)))
            : BooruCallResult<BooruResultPage>.Of(kind == "offline" ? BooruCallStatus.Offline : BooruCallStatus.Failed, "x");
        _h.Search.OnSearch = (query, page, _) => kind == "cancelled" && fail ? gate.Task
            : Task.FromResult(kind != "cancelled" && fail
                ? failure
                : BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, false, BooruUiFixtures.Post("7"))));
        Task running = _model.GoToPageAsync(4);
        if (kind == "cancelled")
        {
            await BooruTestSupport.WaitAsync(() => _model.View.IsBusy, "busy");
            _model.Cancel();
            gate.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 4, false, BooruUiFixtures.Post("late"))));
        }
        await running;
        Assert.Empty(_model.View.Rows); // no stale or late result published
        Assert.True(_model.View.CanRetry);
        Assert.Equal(4, _model.View.Page);
        Assert.True(_model.View.HasPreviousPage);
        int requests = _h.Search.Searches.Count;
        _model.Tick();
        Assert.Equal(requests, _h.Search.Searches.Count); // never automatic

        fail = false;
        await _model.RetryAsync();
        Assert.Equal(("cat", 4), _h.Search.Searches[^1]);
        Assert.Equal(BooruSearchStatus.Results, _model.View.Status);

        fail = true;
        if (kind != "cancelled") await _model.GoToPageAsync(5);
        fail = false;
        await _model.GoToPageAsync(3);
        Assert.Equal(("cat", 3), _h.Search.Searches[^1]);
        Assert.Equal(BooruSearchStatus.Results, _model.View.Status);
    }

    [Fact]
    public async Task PreviousFromAFailedPageStaysBoundedAndNextIsNotOffered()
    {
        _h.Serve(pages: 10);
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.GoToPageAsync(2);
        _h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Offline, "x"));
        await _model.GoToPageAsync(3);
        Assert.False(_model.View.HasNextPage);
        int requests = _h.Search.Searches.Count;
        await _model.GoToPageAsync(4);
        await _model.GoToPageAsync(0);
        Assert.Equal(requests, _h.Search.Searches.Count);
    }

    [Fact]
    public async Task AnEmptyLaterPageOffersPreviousAndNoNext()
    {
        _h.Serve(pages: 10);
        await BooruTestSupport.SearchAsync(_model, "cat");
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(
            BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true)));
        await _model.GoToPageAsync(2);
        Assert.Equal(BooruSearchStatus.Empty, _model.View.Status);
        Assert.True(_model.View.HasPreviousPage);
        Assert.False(_model.View.HasNextPage);
    }

    [Fact]
    public async Task RetryIsOfferedOnlyForAnExecutedSearchOrLookupNeverForTheInitialIdle()
    {
        Assert.False(_model.View.CanRetry);
        int requests = _h.Search.Requests;
        await _model.RetryAsync();
        Assert.Equal(requests, _h.Search.Requests);

        TaskCompletionSource<BooruCallResult<BooruResultPage>> gate = new();
        _h.Search.OnSearch = (_, _, _) => gate.Task;
        Task running = BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.WaitAsync(() => _model.View.IsBusy, "busy");
        Assert.False(_model.View.CanRetry); // busy
        _model.Cancel();
        Assert.True(_model.View.CanRetry);
        gate.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 1, true, BooruUiFixtures.Post("late"))));
        await running;
        Assert.Empty(_model.View.Rows);
        _h.Serve(pages: 3);
        await _model.RetryAsync();
        Assert.Equal(("cat", 1), _h.Search.Searches[^1]);
        Assert.False(_model.View.CanRetry); // Results
    }

    [Fact]
    public async Task RetryIsRefusedWhileAProviderPauseIsInForce()
    {
        _h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Cooldown, "c"));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.False(_model.View.CanRetry);
        int requests = _h.Search.Requests;
        await _model.RetryAsync();
        Assert.Equal(requests, _h.Search.Requests);
    }

    [Fact]
    public async Task APageAnswerForAnotherQueryOrPageIsNotShown()
    {
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page("somethingelse", page, true, BooruUiFixtures.Post("1"))));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(BooruSearchStatus.Failed, _model.View.Status);
        Assert.Empty(_model.View.Rows);
    }

    // ---- states ------------------------------------------------------------------------------------------

    [Fact]
    public async Task EmptyResultIsItsOwnState()
    {
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(BooruSearchStatus.Empty, _model.View.Status);
        Assert.True(_model.View.IsEnd);
        Assert.False(_model.View.HasNextPage);
    }

    [Theory]
    [InlineData("Offline", "Offline")]
    [InlineData("Denied", "Denied")]
    [InlineData("NotFound", "NotFound")]
    [InlineData("Unavailable", "Unavailable")]
    [InlineData("Failed", "Failed")]
    public async Task OfflineRestrictedAndErrorStatesAreDistinctAndShowNoRows(string callName, string expectedName)
    {
        BooruCallStatus call = Enum.Parse<BooruCallStatus>(callName);
        BooruSearchStatus expected = Enum.Parse<BooruSearchStatus>(expectedName);
        _h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(call, "code"));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(expected, _model.View.Status);
        Assert.Empty(_model.View.Rows);
        Assert.False(_model.IsPaused);
    }

    [Fact]
    public async Task RateLimitPausesTheSearchWithoutAnyRequestUntilTheTimeHasPassed()
    {
        DateTimeOffset retryAt = _h.Clock.GetUtcNow() + TimeSpan.FromMinutes(2);
        _h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.RateLimited, "provider-throttled", retryAt, 429));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(BooruSearchStatus.RateLimited, _model.View.Status);
        Assert.Equal(retryAt, _model.View.RetryAt);
        Assert.True(_model.IsPaused);
        Assert.False(_model.CanSubmit);

        // Pressing search, retry or paging during the pause is refused locally.
        int requests = _h.Search.Requests;
        await _model.SubmitAsync();
        await _model.RetryAsync();
        await _model.GoToPageAsync(2);
        Assert.Equal(requests, _h.Search.Requests);

        // The pause running out only re-enables the button; it starts nothing on its own.
        _h.Clock.Advance(TimeSpan.FromMinutes(3));
        _model.Tick();
        Assert.False(_model.IsPaused);
        Assert.True(_model.CanSubmit);
        Assert.Equal(requests, _h.Search.Requests);
    }

    [Theory]
    [InlineData("RateLimited", "RateLimited")]
    [InlineData("Cooldown", "Cooldown")]
    public async Task APauseWithoutAUsableTimeFallsBackToAtLeastSixtySeconds(string callName, string expectedName)
    {
        BooruCallStatus call = Enum.Parse<BooruCallStatus>(callName);
        BooruSearchStatus expected = Enum.Parse<BooruSearchStatus>(expectedName);
        _h.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(call, "x", _h.Clock.GetUtcNow() - TimeSpan.FromSeconds(5)));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(expected, _model.View.Status);
        Assert.True(_model.View.RetryAt >= _h.Clock.GetUtcNow() + TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task OfflineRetryRepeatsExactlyWhatWasShownAndOnlyAfterTheExplicitAction()
    {
        bool offline = true;
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(offline
            ? BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Offline, "http-network")
            : BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("9"))));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(BooruSearchStatus.Offline, _model.View.Status);
        offline = false;
        _model.SetInput("something else"); // editing never retries
        Assert.Equal(1, _h.Search.Requests);
        await _model.RetryAsync();
        Assert.Equal(("cat", 1), _h.Search.Searches[1]);
        Assert.Equal(BooruSearchStatus.Results, _model.View.Status);
    }

    [Fact]
    public async Task AThrowingPortBecomesAnErrorStateWithoutLeakingTheMessage()
    {
        _h.Search.OnSearch = (_, _, _) => throw new InvalidOperationException("secret provider text");
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Equal(BooruSearchStatus.Failed, _model.View.Status);
        Assert.DoesNotContain("secret", _model.View.Code ?? string.Empty);
    }

    [Fact]
    public async Task ASlowSearchCanBeCancelledAndItsLateAnswerIsDiscarded()
    {
        TaskCompletionSource<BooruCallResult<BooruResultPage>> gate = new();
        _h.Search.OnSearch = (_, _, _) => gate.Task;
        Task running = BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.WaitAsync(() => _model.View.IsBusy, "busy");
        Assert.False(_model.CanSubmit);
        _model.Cancel();
        Assert.Equal(BooruSearchStatus.Idle, _model.View.Status);
        gate.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 1, true, BooruUiFixtures.Post("1"))));
        await running;
        Assert.Empty(_model.View.Rows);
    }

    // ---- rows -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RowsKeepTheProvidersRatingAsProviderMetadataAndTheSourceTags()
    {
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true,
            BooruUiFixtures.Post("1", rating: BooruRating.Explicit, tags: new[] { "cat", "solo", "some_artist" }, score: 77))));
        await BooruTestSupport.SearchAsync(_model, "cat");
        BooruPostView post = Assert.Single(_model.View.Rows).Post;
        Assert.Equal(BooruRating.Explicit, post.Rating);
        Assert.Equal(77, post.Score);
        Assert.Equal(3, post.Tags.Length);
        Assert.Equal(new Uri("https://danbooru.donmai.us/posts/1"), post.PostUrl);
        Assert.Equal(BooruOriginalAccess.Available, post.OriginalAccess);
    }

    [Fact]
    public async Task PreviewsLoadThroughThePortAndAFailedPreviewDoesNotBreakTheRow()
    {
        _h.Previews.OnPreview = post => post.PostId == "2" ? null : BooruUiFixtures.Png(1);
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true,
            BooruUiFixtures.Post("1"), BooruUiFixtures.Post("2"), BooruUiFixtures.Post("3", preview: false))));
        await BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.SettleAsync(_model);
        Assert.Equal(BooruPreviewState.Ready, _model.View.Rows[0].Preview);
        Assert.Equal(BooruPreviewState.Unavailable, _model.View.Rows[1].Preview);
        Assert.Equal(BooruPreviewState.None, _model.View.Rows[2].Preview);
        Assert.Equal(2, _h.Previews.Requests);
        Assert.NotNull(_model.View.Rows[0].PreviewBytes);
    }

    [Fact]
    public async Task LocalLibraryStateIsShownAndFollowsTheQueueWithoutADuplicateLoad()
    {
        _h.Serve(perPage: 2);
        _h.Queue.States["101"] = BooruLocalState.Loaded;
        await BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.WaitAsync(() => _model.View.Rows[0].Load == BooruRowLoad.AlreadyLoaded, "local state");
        Assert.False(_model.View.Rows[0].CanLoad);
        await _model.LoadOriginalAsync("101");
        Assert.Empty(_h.Queue.Loads);

        _h.Queue.States["102"] = BooruLocalState.Queued;
        _h.Queue.RaiseLocalStatesChanged();
        await BooruTestSupport.WaitAsync(() => _model.View.Rows[1].Load == BooruRowLoad.AlreadyQueued, "queue state");
    }

    // ---- load original ------------------------------------------------------------------------------------------

    [Fact]
    public async Task OriginalCommandsRequireTheTargetToStillBeVisible()
    {
        _h.Serve(perPage: 4);
        _h.Queue.States["101"] = BooruLocalState.NotLoaded;
        _h.Queue.States["102"] = BooruLocalState.Queued;
        _h.Queue.States["103"] = BooruLocalState.DownloadFailed;
        _h.Queue.States["104"] = BooruLocalState.Loaded;
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.RefreshLocalStatesAsync();
        BooruSearchView all = _model.View;
        BooruResultTarget[] targets = all.Rows.Select(row => BooruResultTarget.From(all, row)).ToArray();

        _model.SetLoadFilter(BooruLoadFilter.Saved);
        Assert.Equal("104", Assert.Single(_model.View.VisibleRows).Post.PostId);
        await InvokeCommands();
        Assert.Empty(_h.Queue.Loads);
        Assert.Empty(_h.Queue.Cancellations);
        Assert.Empty(_h.Queue.Retries);

        _model.SetLoadFilter(BooruLoadFilter.ToLoad);
        await _model.LoadOriginalAsync("101", targets[0]);
        Assert.Empty(_model.View.VisibleRows);
        Assert.Equal(BooruRowLoad.Queued, _model.View.Rows[0].Load);
        _model.SetLoadFilter(BooruLoadFilter.All);
        await _model.CancelOriginalAsync("102", targets[1]);
        await _model.RetryOriginalAsync("103", targets[2]);
        Assert.Equal("101", Assert.Single(_h.Queue.Loads).PostId);
        Assert.Equal("102", Assert.Single(_h.Queue.Cancellations));
        Assert.Equal("103", Assert.Single(_h.Queue.Retries));

        async Task InvokeCommands()
        {
            await _model.LoadOriginalAsync("101", targets[0]);
            await _model.CancelOriginalAsync("102", targets[1]);
            await _model.RetryOriginalAsync("103", targets[2]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoredPageAndIncompleteReadNeverReuseStaleLocalState(bool faulted)
    {
        _h.Serve(perPage: 3);
        _h.Queue.States["101"] = BooruLocalState.NotLoaded;
        _h.Queue.States["102"] = BooruLocalState.Loaded;
        _h.Queue.States["103"] = BooruLocalState.DownloadFailed;
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.RefreshLocalStatesAsync();
        _model.SetLoadFilter(BooruLoadFilter.ToLoad);
        BooruSearchView snapshot = _model.View;
        Assert.Equal("101", Assert.Single(snapshot.VisibleRows).Post.PostId);

        Assert.True(snapshot.Rows[2].CanRetry);
        _h.Queue.OnGetStates = ReadIncomplete;
        await _model.RefreshLocalStatesAsync();
        AssertIncomplete();

        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Queue.OnGetStates = async () => { await release.Task; return await ReadIncomplete(); };
        try
        {
            _model.Restore(snapshot, 1);
            Assert.Empty(_model.View.VisibleRows);
            Assert.All(_model.View.Rows, row => Assert.Equal(BooruLocalState.Unknown, row.LocalState));
        }
        finally { release.SetResult(); }
        await _model.RefreshLocalStatesAsync();
        AssertIncomplete();
        Assert.Equal(1, _h.Search.Requests);

        _h.Queue.OnGetStates = () => Task.FromResult<IReadOnlyDictionary<string, BooruLocalState>>(
            new Dictionary<string, BooruLocalState> { ["101"] = BooruLocalState.Queued, ["102"] = BooruLocalState.NotLoaded });
        await _model.RefreshLocalStatesAsync();
        Assert.Equal("102", Assert.Single(_model.View.VisibleRows).Post.PostId);
        Assert.Equal(BooruRowLoad.AlreadyQueued, _model.View.Rows[0].Load);

        Task<IReadOnlyDictionary<string, BooruLocalState>> ReadIncomplete() => faulted
            ? Task.FromException<IReadOnlyDictionary<string, BooruLocalState>>(new IOException("Local state read failed."))
            : Task.FromResult<IReadOnlyDictionary<string, BooruLocalState>>(
                new Dictionary<string, BooruLocalState> { ["102"] = BooruLocalState.Loaded });

        void AssertIncomplete()
        {
            Assert.Empty(_model.View.VisibleRows);
            Assert.Equal(BooruLocalState.Unknown, _model.View.Rows[0].LocalState);
            BooruResultRowView previouslyFailed = _model.View.Rows[2];
            Assert.Equal(BooruLocalState.Unknown, previouslyFailed.LocalState);
            Assert.False(previouslyFailed.CanLoad || previouslyFailed.CanRetry || previouslyFailed.CanCancel);
            Assert.Equal(faulted ? BooruRowLoad.Idle : BooruRowLoad.AlreadyLoaded, _model.View.Rows[1].Load);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOlderLocalStateReadCannotOverwriteFailureOrSuccess(bool olderFinishesFirst)
    {
        _h.Serve(perPage: 2);
        _h.Queue.States["101"] = BooruLocalState.Queued;
        _h.Queue.States["102"] = BooruLocalState.Queued;
        await BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.WaitAsync(() => _model.View.Rows.All(row => row.Load == BooruRowLoad.AlreadyQueued), "initial queue states");

        TaskCompletionSource<IReadOnlyDictionary<string, BooruLocalState>> older = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyDictionary<string, BooruLocalState>> newer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task olderRead = await StartRead(older);
        Task newerRead = await StartRead(newer);
        if (olderFinishesFirst)
        {
            await CompleteOlder();
            Assert.All(_model.View.Rows, row => Assert.Equal(BooruRowLoad.AlreadyQueued, row.Load));
        }
        newer.SetResult(new Dictionary<string, BooruLocalState>
        {
            ["101"] = BooruLocalState.DownloadFailed,
            ["102"] = BooruLocalState.Loaded
        });
        await newerRead;
        if (!olderFinishesFirst) await CompleteOlder();
        Assert.Equal(BooruRowLoad.DownloadFailed, _model.View.Rows[0].Load);
        Assert.True(_model.View.Rows[0].CanRetry);
        Assert.Equal(BooruRowLoad.AlreadyLoaded, _model.View.Rows[1].Load);
        Assert.False(_model.View.Rows[1].CanRetry);

        async Task<Task> StartRead(TaskCompletionSource<IReadOnlyDictionary<string, BooruLocalState>> result)
        {
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _h.Queue.OnGetStates = () => { started.TrySetResult(); return result.Task; };
            Task reading = _model.RefreshLocalStatesAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return reading;
        }

        async Task CompleteOlder()
        {
            older.SetResult(new Dictionary<string, BooruLocalState>
            {
                ["101"] = BooruLocalState.NotLoaded,
                ["102"] = BooruLocalState.NotLoaded
            });
            await olderRead;
        }
    }

    [Fact]
    public async Task LoadOriginalHandsOverExactlyOnceAndAnotherPressDoesNotQueueAgain()
    {
        _h.Serve(perPage: 1);
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.Empty(_h.Queue.Loads); // searching never loads anything
        await _model.LoadOriginalAsync("101");
        await _model.LoadOriginalAsync("101");
        var load = Assert.Single(_h.Queue.Loads);
        Assert.Equal(("101", BooruLoadOrigin.Search), load);
        Assert.Equal(BooruRowLoad.Queued, _model.View.Rows[0].Load);
    }

    [Fact]
    public async Task QueuedOriginalCanBeCancelledAndExplicitlyRetriedThroughTheQueuePort()
    {
        _h.Serve(perPage: 1);
        _h.Queue.OnCancel = _ => Task.FromResult(true);
        _h.Queue.OnRetry = _ => Task.FromResult(new BooruLoadResult(BooruLoadStatus.Queued));
        await BooruTestSupport.SearchAsync(_model, "cat");

        await _model.LoadOriginalAsync("101");
        Assert.True(_model.View.Rows[0].CanCancel);
        await _model.CancelOriginalAsync("101");
        Assert.Equal(new[] { "101" }, _h.Queue.Cancellations);
        Assert.Equal(BooruRowLoad.Failed, _model.View.Rows[0].Load);
        Assert.Equal(BooruCodes.Cancelled, _model.View.Rows[0].LoadCode);
        Assert.True(_model.View.Rows[0].CanRetry);

        await _model.RetryOriginalAsync("101");
        Assert.Equal(new[] { "101" }, _h.Queue.Retries);
        Assert.Equal(BooruRowLoad.Queued, _model.View.Rows[0].Load);
    }

    [Fact]
    public async Task LoadAndRetryCleanUpHandingAndActionLockWhenMediaBecomesDisallowedMidAction()
    {
        _h.Serve(perPage: 1);
        await BooruTestSupport.SearchAsync(_model, "cat");

        bool disallow = false;
        _h.Queue.OnResolveContent = post => disallow ? null : post;
        void BlockOnceHanding()
        {
            if (_model.View.Rows is [{ Load: BooruRowLoad.Handing }]) disallow = true;
        }
        _model.Changed += BlockOnceHanding;
        try
        {
            await _model.LoadOriginalAsync("101");
            Assert.Empty(_h.Queue.Loads);
            Assert.Equal(BooruRowLoad.Failed, _model.View.Rows[0].Load);
            Assert.Equal(BooruCodes.ContentBlocked, _model.View.Rows[0].LoadCode);

            disallow = false;
            await _model.RetryOriginalAsync("101");
            Assert.Empty(_h.Queue.Retries);
            Assert.Equal(BooruRowLoad.Failed, _model.View.Rows[0].Load);
            Assert.Equal(BooruCodes.ContentBlocked, _model.View.Rows[0].LoadCode);
        }
        finally
        {
            _model.Changed -= BlockOnceHanding;
            _h.Queue.OnResolveContent = null;
        }

        // Once media is allowed again, Retry is not wedged by a leaked _originalActions entry.
        await _model.RetryOriginalAsync("101");
        Assert.Equal(new[] { "101" }, _h.Queue.Retries);
        Assert.Equal(BooruRowLoad.Queued, _model.View.Rows[0].Load);
    }

    [Fact]
    public async Task CancelAndRetryMutationsAreSingleFlightForOneRow()
    {
        _h.Serve(perPage: 1);
        TaskCompletionSource<bool> cancel = new();
        _h.Queue.OnCancel = _ => cancel.Task;
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.LoadOriginalAsync("101");

        Task first = _model.CancelOriginalAsync("101");
        await BooruTestSupport.WaitAsync(() => _model.View.Rows[0].Load == BooruRowLoad.Handing, "cancelling");
        Task second = _model.CancelOriginalAsync("101");
        cancel.SetResult(true);
        await Task.WhenAll(first, second);
        Assert.Single(_h.Queue.Cancellations);
    }

    [Theory]
    [InlineData("AlreadyQueued", "AlreadyQueued")]
    [InlineData("AlreadyLoaded", "AlreadyLoaded")]
    [InlineData("NoOriginal", "NoOriginal")]
    [InlineData("Restricted", "Restricted")]
    [InlineData("Offline", "Offline")]
    [InlineData("Failed", "Failed")]
    public async Task EveryQueueOutcomeHasItsOwnRowState(string statusName, string expectedName)
    {
        BooruLoadStatus status = Enum.Parse<BooruLoadStatus>(statusName);
        BooruRowLoad expected = Enum.Parse<BooruRowLoad>(expectedName);
        _h.Serve(perPage: 1);
        _h.Queue.OnLoad = (post, _) =>
        {
            if (status == BooruLoadStatus.AlreadyLoaded) _h.Queue.States[post.PostId] = BooruLocalState.Loaded;
            if (status == BooruLoadStatus.AlreadyQueued) _h.Queue.States[post.PostId] = BooruLocalState.Queued;
            return Task.FromResult(new BooruLoadResult(status, "code"));
        };
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.LoadOriginalAsync("101");
        Assert.Equal(expected, _model.View.Rows[0].Load);
    }

    [Theory]
    [InlineData("Offline")]
    [InlineData("Failed")]
    public async Task OfflineAndFailedLoadsCanBeRepeatedOnlyByPressingAgain(string statusName)
    {
        _h.Serve(perPage: 1);
        int calls = 0;
        BooruLoadStatus failure = Enum.Parse<BooruLoadStatus>(statusName);
        _h.Queue.OnLoad = (_, _) => Task.FromResult(new BooruLoadResult(++calls == 1 ? failure : BooruLoadStatus.Queued));
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.LoadOriginalAsync("101");
        Assert.Equal(BooruLocalState.NotLoaded, _model.View.Rows[0].LocalState);
        Assert.True(_model.View.Rows[0].CanLoad);
        Assert.True(_model.View.Rows[0].CanRetry);
        // The visible result offers Retry. Only the explicit ID-only handover can repeat a confirmed absent claim.
        await _model.LoadOriginalAsync("101", BooruResultTarget.From(_model.View, _model.View.Rows[0]));
        Assert.Equal(1, calls);
        await _model.LoadOriginalAsync("101");
        Assert.Equal(BooruRowLoad.Queued, _model.View.Rows[0].Load);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("NotOffered", "NoOriginal")]
    [InlineData("Restricted", "Restricted")]
    public async Task APostWithoutAUsableOriginalNeverReachesTheQueue(string accessName, string expectedName)
    {
        BooruOriginalAccess access = Enum.Parse<BooruOriginalAccess>(accessName);
        BooruRowLoad expected = Enum.Parse<BooruRowLoad>(expectedName);
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("5", original: access))));
        await BooruTestSupport.SearchAsync(_model, "cat");
        Assert.False(_model.View.Rows[0].CanLoad);
        await _model.LoadOriginalAsync("5");
        Assert.Empty(_h.Queue.Loads);
        Assert.Equal(expected, _model.View.Rows[0].Load);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ADeletedOrBannedPostHasNoLoadableOriginal(bool deleted, bool banned)
    {
        _h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("6", deleted: deleted, banned: banned))));
        await BooruTestSupport.SearchAsync(_model, "cat");
        await _model.LoadOriginalAsync("6");
        Assert.Empty(_h.Queue.Loads);
        Assert.Equal(BooruOriginalAccess.Restricted, _model.View.Rows[0].Post.OriginalAccess);
    }

    // ---- one-shot (post link) --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("https://danbooru.donmai.us/posts/12345", "Post")]
    [InlineData("https://danbooru.donmai.us/posts/12345.json", "Post")]
    [InlineData("12345", "Post")]
    [InlineData("https://danbooru.donmai.us/posts/12345", "Tags")]
    public async Task APostLinkOrIdIsAOneShotLookupAndNeverASearch(string input, string modeName)
    {
        BooruInputMode mode = Enum.Parse<BooruInputMode>(modeName);
        await BooruTestSupport.SearchAsync(_model, input, mode);
        Assert.Empty(_h.Search.Searches);
        Assert.Equal("12345", Assert.Single(_h.Search.PostReads));
        Assert.True(_model.View.IsPostResult);
        Assert.Equal(BooruInputMode.Post, _model.View.Mode); // a pasted link switches the mode visibly
        BooruResultRowView row = Assert.Single(_model.View.Rows);
        Assert.Equal("12345", row.Post.PostId);
        Assert.False(_model.View.HasNextPage);
        Assert.False(_model.View.HasPreviousPage);
    }

    [Theory]
    [InlineData(nameof(BooruOriginalAccess.Available), true)]
    [InlineData(nameof(BooruOriginalAccess.NotOffered), false)]
    [InlineData(nameof(BooruOriginalAccess.Restricted), false)]
    public async Task OneShotStatusAndQueueFollowOriginalAvailability(string accessName, bool canDownload)
    {
        BooruOriginalAccess access = Enum.Parse<BooruOriginalAccess>(accessName);
        _h.Search.OnPost = (id, _) => Task.FromResult(
            BooruCallResult<BooruPostView>.Ok(BooruUiFixtures.Post(id, original: access, preview: false)));
        await BooruTestSupport.SearchAsync(_model, "77", BooruInputMode.Post);
        await _model.RefreshLocalStatesAsync();

        BooruSearchView view = _model.View;
        Assert.Equal("77", Assert.Single(_h.Search.PostReads));
        Assert.Empty(_h.Search.Searches);
        Assert.Equal(BooruSearchStatus.Results, view.Status);
        Assert.True(view.IsPostResult);
        BooruResultRowView row = Assert.Single(view.Rows);
        Assert.Equal(access, row.Post.OriginalAccess);
        Assert.Equal(canDownload, row.CanLoad && !row.CanRetry);
        string key = canDownload ? "booru.ui.status.post" : "booru.ui.status.postFound";
        Assert.Equal(Texts.T(key, "77"), BooruText.SearchStatus(view, paused: false));
        Assert.Empty(_h.Queue.Loads);

        await _model.LoadOriginalAsync("77", BooruResultTarget.From(view, row));
        if (canDownload)
            Assert.Equal(("77", BooruLoadOrigin.OneShot), Assert.Single(_h.Queue.Loads));
        else
            Assert.Empty(_h.Queue.Loads);
        Assert.Equal(Texts.T("booru.ui.status.postFound", "77"), BooruText.SearchStatus(_model.View, paused: false));
    }

    [Fact]
    public async Task AnAnswerForAnotherPostIsRejectedAndMissingPostsAreReported()
    {
        _h.Search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(BooruUiFixtures.Post("999")));
        await BooruTestSupport.SearchAsync(_model, "12345", BooruInputMode.Post);
        Assert.Equal(BooruSearchStatus.Failed, _model.View.Status);

        _h.Search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Of(BooruCallStatus.NotFound, "not-found", httpStatus: 404));
        await BooruTestSupport.SearchAsync(_model, "12346", BooruInputMode.Post);
        Assert.Equal(BooruSearchStatus.NotFound, _model.View.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADisposedModelIgnoresLateAnswers(bool withPreviews)
    {
        if (withPreviews)
        {
            await DisposeWithPendingPreviewsAsync();
            return;
        }

        TaskCompletionSource<BooruCallResult<BooruResultPage>> gate = new();
        _h.Search.OnSearch = (_, _, _) => gate.Task;
        Task running = BooruTestSupport.SearchAsync(_model, "cat");
        await BooruTestSupport.WaitAsync(() => _model.View.IsBusy, "busy");
        _model.Dispose();
        gate.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 1, true, BooruUiFixtures.Post("1"))));
        await running;
        Assert.Empty(_model.View.Rows);
    }

    private async Task DisposeWithPendingPreviewsAsync()
    {
        _h.Serve(perPage: 3);
        TaskCompletionSource<CancellationToken> secondPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> releasePreviews = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Previews.OnPreviewAsync = (_, token) =>
        {
            if (_h.Previews.Requests == 2) secondPreview.TrySetResult(token);
            return releasePreviews.Task;
        };

        try
        {
            await BooruTestSupport.SearchAsync(_model, "cat");
            CancellationToken token = await secondPreview.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(3, _model.View.Rows.Length);
            Assert.All(_model.View.Rows, row => Assert.Equal(BooruPreviewState.Loading, row.Preview));
            Assert.Equal(2, _h.Previews.Requests);
            WaitHandle handle = token.WaitHandle;

            _model.Dispose();
            Assert.True(token.IsCancellationRequested);
            Assert.Same(handle, token.WaitHandle);
            BooruSearchView closedView = _model.View;
            int searches = _h.Search.Requests;
            await _model.SubmitAsync();
            Assert.Equal(searches, _h.Search.Requests);

            releasePreviews.SetResult(BooruUiFixtures.Png(1));
            await BooruTestSupport.WaitAsync(
                () => Record.Exception(() => { _ = token.WaitHandle; }) is ObjectDisposedException,
                "retirement of the search with pending previews");
            Assert.Equal(2, _h.Previews.Requests);
            Assert.Equal(closedView, _model.View);
        }
        finally { releasePreviews.TrySetResult(null); }
    }
}
