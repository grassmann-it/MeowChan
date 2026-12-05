using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed class BooruWatcherModelTests : IDisposable
{
    private readonly BooruUiHarness _h = new();
    private readonly BooruWatcherListModel _model;

    public BooruWatcherModelTests() => _model = new BooruWatcherListModel(_h.Watchers, _h.Clock);

    public void Dispose() => _model.Dispose();

    private BooruWatcherRowView Row(string id) => _model.View.Rows.Single(row => row.WatcherId == id);

    [Fact]
    public async Task LoadingTheListReadsStoredWatchersAndChecksNothing()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock, hits: 4, localLinks: 3));
        Assert.Equal(BooruWatcherListStatus.Loading, _model.View.Status);
        await _model.RefreshAsync();
        Assert.Equal(BooruWatcherListStatus.Ready, _model.View.Status);
        Assert.Equal(new[] { "list" }, _h.Watchers.Calls);
        Assert.Equal(0, _h.Watchers.Checks);
        BooruWatcherView watcher = Row("w1").Watcher;
        Assert.Equal("cat", watcher.Query);
        Assert.NotNull(watcher.LastCheckedAt);
        Assert.NotNull(watcher.NextCheckAt);
        Assert.Equal((4, 3), (watcher.HitCount, watcher.LocalLinkCount));
    }

    [Fact]
    public async Task EmptyAndFailedListsAreStates()
    {
        await _model.RefreshAsync();
        Assert.Equal(BooruWatcherListStatus.Empty, _model.View.Status);
        _h.Watchers.OnList = () => throw new IOException("disk detail");
        await _model.RefreshAsync();
        Assert.Equal(BooruWatcherListStatus.Failed, _model.View.Status);
        Assert.Equal("exception", _model.View.Code);
    }

    [Fact]
    public async Task CheckNowIsOneExplicitCheckWithItsResultShown()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        await _model.RefreshAsync();
        await _model.CheckNowAsync("w1");
        Assert.Equal(1, _h.Watchers.Checks);
        Assert.Equal("booru.ui.watcher.msg.checked", Row("w1").Message!.Key);
        Assert.Equal(new object?[] { 2, 2 }, Row("w1").Message!.Args);
        Assert.Equal(2, Row("w1").Watcher.HitCount);
        Assert.Equal(0, Row("w1").Watcher.LocalLinkCount);
        Assert.False(Row("w1").Busy);
    }

    [Fact]
    public async Task APausedWatcherIsCheckedOnlyOnExplicitRequestAndStaysPaused()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        await _model.RefreshAsync();
        await _model.PauseAsync("w1");
        Assert.Equal(BooruWatcherStatus.Paused, Row("w1").Watcher.Status);
        Assert.Null(Row("w1").Watcher.NextCheckAt);
        Assert.Equal(0, _h.Watchers.Checks); // pausing itself sends nothing
        Assert.Equal(BooruWatcherBlock.None, _model.CheckBlock(Row("w1")));

        BooruWatcherCommandResult? result = await _model.CheckNowAsync("w1");
        Assert.Equal(BooruWatcherCommandStatus.Done, result!.Status);
        Assert.Equal(1, _h.Watchers.Checks); // exactly one request through the port
        Assert.Single(_h.Watchers.Calls, call => call == "check:w1");
        Assert.DoesNotContain("resume:w1", _h.Watchers.Calls);
        Assert.Equal(BooruWatcherStatus.Paused, Row("w1").Watcher.Status);
        Assert.Null(Row("w1").Watcher.NextCheckAt); // nothing is scheduled
        Assert.NotNull(Row("w1").Watcher.LastCheckedAt);
        Assert.Equal("booru.ui.watcher.msg.checkedPaused", Row("w1").Message!.Key);
        Assert.Equal(new object?[] { 2, 2 }, Row("w1").Message!.Args);
        Assert.Equal(BooruWatcherBlock.None, _model.ResumeBlock(Row("w1")));

        // Time passing never checks a paused watcher by itself.
        _h.Clock.Advance(TimeSpan.FromHours(5));
        _model.Tick();
        await Task.Delay(30);
        Assert.Equal(1, _h.Watchers.Checks);

        // Resuming does not run a check either.
        await _model.ResumeAsync("w1");
        Assert.Equal(BooruWatcherStatus.Active, Row("w1").Watcher.Status);
        Assert.NotNull(Row("w1").Watcher.NextCheckAt);
        Assert.Equal(1, _h.Watchers.Checks);
    }

    [Fact]
    public async Task APausedWatcherRejectedByTheSchedulerKeepsItsStateAndShowsTheReason()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Paused, _h.Clock));
        _h.Watchers.OnCheck = _ => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Offline);
        await _model.RefreshAsync();
        await _model.CheckNowAsync("w1");
        Assert.Equal(BooruWatcherStatus.Paused, Row("w1").Watcher.Status);
        Assert.Equal("booru.ui.watcher.msg.offline", Row("w1").Message!.Key);
        Assert.Equal(1, _h.Watchers.Checks);
    }

    [Fact]
    public async Task APausedWatcherCannotBePausedAgain()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Paused, _h.Clock));
        await _model.RefreshAsync();
        Assert.Null(await _model.PauseAsync("w1"));
        Assert.DoesNotContain("pause:w1", _h.Watchers.Calls);
    }

    [Fact]
    public async Task ACoolingPausedLookingWatcherStillNeedsTheCooldownToPass()
    {
        // Provider cooldown wins: the button stays unavailable with the cooldown reason.
        DateTimeOffset until = _h.Clock.GetUtcNow() + TimeSpan.FromMinutes(3);
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Cooldown, _h.Clock, cooldownUntil: until));
        await _model.RefreshAsync();
        Assert.Equal(BooruWatcherBlock.CoolingDown, _model.CheckBlock(Row("w1")));
        Assert.Null(await _model.CheckNowAsync("w1"));
        Assert.Equal(0, _h.Watchers.Checks);
    }

    [Fact]
    public async Task ResumeIsRefusedForAnActiveWatcher()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        await _model.RefreshAsync();
        Assert.Equal(BooruWatcherBlock.NotPaused, _model.ResumeBlock(Row("w1")));
        Assert.Null(await _model.ResumeAsync("w1"));
        Assert.DoesNotContain("resume:w1", _h.Watchers.Calls);
    }

    [Fact]
    public async Task RemovalNeedsConfirmationAndOnlyThenReachesTheScheduler()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock), BooruUiFixtures.Watcher("w2", "dog", clock: _h.Clock));
        await _model.RefreshAsync();
        Assert.Null(await _model.ConfirmRemovalAsync("w1")); // no confirmation open: nothing happens
        _model.RequestRemoval("w1");
        Assert.True(Row("w1").ConfirmingRemoval);
        Assert.DoesNotContain("remove:w1", _h.Watchers.Calls);
        _model.RequestRemoval("w2"); // only one confirmation at a time
        Assert.False(Row("w1").ConfirmingRemoval);
        _model.CancelRemoval("w2");
        Assert.DoesNotContain(_h.Watchers.Calls, call => call.StartsWith("remove:", StringComparison.Ordinal));

        _model.RequestRemoval("w1");
        BooruWatcherCommandResult? result = await _model.ConfirmRemovalAsync("w1");
        Assert.Equal(BooruWatcherCommandStatus.Done, result!.Status);
        Assert.DoesNotContain(_model.View.Rows, row => row.WatcherId == "w1");
        Assert.Equal("booru.ui.watcher.msg.removed", _model.View.Notice!.Key);
        Assert.Contains("remove:w1", _h.Watchers.Calls);
    }

    [Fact]
    public async Task ARemovedWatcherNeverStartsAHiddenRequest()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        await _model.RefreshAsync();
        _model.RequestRemoval("w1");
        await _model.ConfirmRemovalAsync("w1");
        _h.Watchers.Calls.Clear();

        Assert.Null(await _model.CheckNowAsync("w1"));
        Assert.Null(await _model.PauseAsync("w1"));
        Assert.Null(await _model.ResumeAsync("w1"));
        Assert.Null(await _model.ConfirmRemovalAsync("w1"));
        _h.Watchers.RaiseChanged(); // a later scheduler change only re-reads the list
        await BooruTestSupport.WaitAsync(() => _h.Watchers.Calls.Contains("list"), "list");
        Assert.All(_h.Watchers.Calls, call => Assert.Equal("list", call));
        Assert.Equal(0, _h.Watchers.Checks);
    }

    [Fact]
    public async Task ARejectedRemovalKeepsTheWatcherAndExplainsWhy()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        _h.Watchers.OnRemove = _ => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "check_already_running");
        await _model.RefreshAsync();
        _model.RequestRemoval("w1");
        await _model.ConfirmRemovalAsync("w1");
        Assert.Contains(_model.View.Rows, row => row.WatcherId == "w1");
        Assert.False(Row("w1").ConfirmingRemoval);
        Assert.Equal("booru.ui.watcher.reject", Row("w1").Message!.Key);
        Assert.Equal(new object?[] { "check_already_running" }, Row("w1").Message!.Args);
    }

    [Theory]
    [InlineData("RateLimited", "booru.ui.watcher.msg.rateLimited")]
    [InlineData("Cooldown", "booru.ui.watcher.msg.cooldown")]
    [InlineData("Offline", "booru.ui.watcher.msg.offline")]
    [InlineData("Failed", "booru.ui.watcher.msg.failed")]
    public async Task CheckFailuresKeepTheWatcherAndShowTheirOwnMessage(string statusName, string key)
    {
        BooruWatcherCommandStatus status = Enum.Parse<BooruWatcherCommandStatus>(statusName);
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        _h.Watchers.OnCheck = _ => new BooruWatcherCommandResult(status, "x", RetryAt: _h.Clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        await _model.RefreshAsync();
        await _model.CheckNowAsync("w1");
        Assert.Equal(key, Row("w1").Message!.Key);
        Assert.Contains(_model.View.Rows, row => row.WatcherId == "w1");
    }

    [Fact]
    public async Task ACoolingWatcherRefusesCheckNowUntilTheCooldownHasPassed()
    {
        DateTimeOffset until = _h.Clock.GetUtcNow() + TimeSpan.FromMinutes(10);
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Cooldown, _h.Clock, cooldownUntil: until));
        await _model.RefreshAsync();
        Assert.Equal(until, _model.ActiveCooldown(Row("w1").Watcher));
        Assert.Equal(BooruWatcherBlock.CoolingDown, _model.CheckBlock(Row("w1")));
        Assert.Null(await _model.CheckNowAsync("w1"));
        Assert.Equal(0, _h.Watchers.Checks);

        _h.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(_model.ActiveCooldown(Row("w1").Watcher));
        Assert.Equal(BooruWatcherBlock.None, _model.CheckBlock(Row("w1")));
        Assert.Equal(0, _h.Watchers.Checks); // the end of a cooldown starts nothing
    }

    [Fact]
    public async Task ErrorWatchersStayInTheListAndCanBeCheckedAgain()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Error, _h.Clock, errorCode: "http-network"));
        await _model.RefreshAsync();
        Assert.Equal("http-network", Row("w1").Watcher.ErrorCode);
        Assert.Equal(BooruWatcherBlock.None, _model.CheckBlock(Row("w1")));
        Assert.Equal(BooruWatcherBlock.None, _model.PauseBlock(Row("w1")));
    }

    [Fact]
    public async Task ACheckingWatcherCannotBeCheckedTwice()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", BooruWatcherStatus.Checking, _h.Clock));
        await _model.RefreshAsync();
        Assert.Equal(BooruWatcherBlock.Checking, _model.CheckBlock(Row("w1")));
        Assert.Null(await _model.CheckNowAsync("w1"));
        Assert.Equal(0, _h.Watchers.Checks);
    }

    [Fact]
    public async Task ABusyCommandBlocksADoubleClickWithoutASecondCall()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        TaskCompletionSource gate = new();
        _h.Watchers.OnCheck = _ => { gate.Task.Wait(); return BooruWatcherCommandResult.Success(); };
        await _model.RefreshAsync();
        Task first = Task.Run(() => _model.CheckNowAsync("w1"));
        await BooruTestSupport.WaitAsync(() => Row("w1").Busy, "busy");
        Assert.Equal(BooruWatcherBlock.Busy, _model.CheckBlock(Row("w1")));
        Assert.Null(await _model.CheckNowAsync("w1"));
        gate.SetResult();
        await first;
        Assert.Equal(1, _h.Watchers.Checks);
    }

    [Fact]
    public async Task ASchedulerChangeRefreshesTheListAndKeepsAnOpenConfirmation()
    {
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: _h.Clock));
        await _model.RefreshAsync();
        _model.RequestRemoval("w1");
        _h.Watchers.Seed(BooruUiFixtures.Watcher("w2", "dog", clock: _h.Clock));
        _h.Watchers.RaiseChanged();
        await BooruTestSupport.WaitAsync(() => _model.View.Rows.Length == 2, "refresh");
        Assert.True(Row("w1").ConfirmingRemoval);
        Assert.Equal(2, _model.Count);
    }

    [Theory]
    [InlineData("e926", "e621")]
    [InlineData("e621", "e926")]
    public async Task ResetProviderCooldownReportsActiveSiblingCooldownInsteadOfFalseSuccess(string sourceId, string siblingId)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore catalog = new(profile.Path, lease);
        lease.Admission.CompleteStartup();

        BooruManualClock clock = new();
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset siblingUntil = now + TimeSpan.FromMinutes(10);

        Assert.True(DanbooruWatcher.TryCreate("w-sibling", "cat", now, out DanbooruWatcher? siblingWatcher, out _, sourceId: siblingId));
        DanbooruWatcher siblingCooling = DanbooruWatcher.PreserveProviderCooldown(siblingWatcher!, siblingUntil, "provider-throttled", now).Watcher;
        catalog.UpsertWatcher(DanbooruWatcherRecordMapper.ToRecord(siblingCooling));

        Assert.True(DanbooruWatcher.TryCreate("w-own", "dog", now, out DanbooruWatcher? ownWatcher, out _, sourceId: sourceId));
        DanbooruWatcher ownCooling = DanbooruWatcher.PreserveProviderCooldown(ownWatcher!, now + TimeSpan.FromMinutes(2), "provider-throttled", now).Watcher;
        catalog.UpsertWatcher(DanbooruWatcherRecordMapper.ToRecord(ownCooling));

        SourceDescription source = new(sourceId, sourceId, new Uri($"https://{sourceId}.net/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, [],
            [new($"{sourceId}.net", HttpHostPurpose.Metadata), new($"static1.{sourceId}.net", HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)],
            new SettingsSchema("1", []));
        using HttpClient transport = new();
        using BooruHostHttp booruHttp = new(transport, new RequestPolicyState(clock), [source]);
        await using DanbooruWatcherScheduler scheduler = new(catalog, new NoopWatcherSearch(), new NoopWatcherAdmission(),
            timeProvider: clock, sourceId: sourceId);
        scheduler.Load();

        using BooruSchedulerWatcherPort port = new(scheduler, catalog, sourceId: sourceId,
            beginTransportCooldownReset: () => booruHttp.BeginCooldownReset(sourceId));
        using BooruWatcherListModel model = new(port, clock);
        await model.RefreshAsync();
        Assert.Equal(siblingUntil, Assert.Single(model.View.Rows).Watcher.CooldownUntil);

        List<string> resets = new();
        catalog.ProviderCooldownReset += resets.Add;
        BooruWatcherCommandResult result = await model.ResetProviderCooldownAsync();
        Assert.Equal(sourceId, Assert.Single(resets));
        Assert.Equal(BooruWatcherCommandStatus.Cooldown, result.Status);
        Assert.Equal(BooruCodes.ProviderCooldown, result.Code);
        Assert.Equal(siblingUntil, result.RetryAt);
        Assert.Equal(siblingId, result.RemainingCooldownSource);

        BooruNotice notice = Assert.IsType<BooruNotice>(model.View.Notice);
        Assert.Equal(BooruNoticeKind.Warning, notice.Kind);
        Assert.Equal("booru.ui.status.cooldown", notice.Key);
        Assert.Equal(new object?[] { siblingUntil.ToLocalTime(), siblingId }, notice.Args);

        // Shared sibling throttling stays in force while the source's own durable cooldown was cleared.
        Assert.Equal(siblingUntil, scheduler.GetSnapshot().ProviderCooldownUntilUtc);
        Assert.Equal(siblingUntil, Assert.Single(model.View.Rows).Watcher.CooldownUntil);
        BooruWatcherRecord ownStored = Assert.Single(catalog.Read().Watchers, watcher => watcher.WatcherId == "w-own");
        Assert.Equal(nameof(DanbooruWatcherState.Active), ownStored.State);
        Assert.Null(ownStored.CooldownUntilUtc);
        BooruWatcherRecord siblingStored = Assert.Single(catalog.Read().Watchers, watcher => watcher.WatcherId == "w-sibling");
        Assert.Equal(siblingUntil, siblingStored.CooldownUntilUtc);

        // Once the sibling cooldown expires, resetting reports clean success.
        clock.Advance(TimeSpan.FromMinutes(11));
        BooruWatcherCommandResult afterExpiry = await model.ResetProviderCooldownAsync();
        Assert.Equal(new[] { sourceId, sourceId }, resets);
        Assert.Equal(BooruWatcherCommandStatus.Done, afterExpiry.Status);
        Assert.Null(afterExpiry.RemainingCooldownSource);
        BooruNotice cleared = Assert.IsType<BooruNotice>(model.View.Notice);
        Assert.Equal(BooruNoticeKind.Success, cleared.Kind);
        Assert.Equal("booru.ui.watcher.msg.cooldownReset", cleared.Key);
    }

    private sealed class NoopWatcherSearch : IDanbooruWatcherSearchPort
    {
        public int MaximumPage => 5;
        public int PageSize => 20;
        public DateTimeOffset? GetProviderCooldownUntilUtc() => null;
        public IDanbooruWatcherSearchSession OpenCheck() => throw new InvalidOperationException("No check may run.");
    }

    private sealed class NoopWatcherAdmission : IDanbooruWatcherAdmissionPort
    {
        public Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Nothing may be admitted.");
    }
}
