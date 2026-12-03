using MeowChan.Archive;
using MeowChan.Booru;

namespace MeowChan.Tests.Booru;

public sealed class DanbooruWatcherTimedPauseTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [Fact]
    public async Task RestartedLoopWakesAtTheStoredDeadlineAndClearsItDurably()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);
        DateTimeOffset deadline = Start + Hour;
        string id;

        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            id = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            Assert.Equal(deadline, scheduler.PauseForOneHour(id).Watcher!.PauseUntilUtc);
            Assert.Equal(deadline, Assert.Single(profile.Catalog.Read().Watchers).PauseUntilUtc);
        }

        clock.Advance(Hour - TimeSpan.FromSeconds(1));
        await using SchedulerProfile reopened = new(directory.Path);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Equal(deadline, restarted.GetStatus(id)!.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherActivity.Paused, restarted.GetStatus(id)!.Activity);
        Assert.Null(await restarted.RunNextAsync());
        await restarted.StartAsync();
        await TestWait.UntilAsync(() => clock.PendingTimers > 0);
        Assert.Equal(0, search.CallCount);

        clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => restarted.GetStatus(id)!.BaselineEstablished);
        Assert.Equal(deadline, Assert.Single(search.Calls).At);
        BooruWatcherRecord saved = Assert.Single(reopened.Catalog.Read().Watchers);
        Assert.Null(saved.PauseUntilUtc);
        Assert.Equal(nameof(DanbooruWatcherState.Active), saved.State);
    }

    [Fact]
    public async Task LoadExpiresADeadlineButKeepsAnIndefinitePause()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        string timed;
        string indefinite;

        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            timed = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            indefinite = scheduler.AddWatcher("dog").Watcher!.WatcherId;
            Assert.True(scheduler.PauseForOneHour(timed).Accepted);
            Assert.True(scheduler.Pause(indefinite).Accepted);
        }

        clock.Advance(TimeSpan.FromDays(2));
        await using SchedulerProfile reopened = new(directory.Path);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Equal(DanbooruWatcherState.Active, restarted.GetStatus(timed)!.State);
        Assert.Equal(DanbooruWatcherState.Paused, restarted.GetStatus(indefinite)!.State);
        Assert.Equal(0, search.CallCount);
        Assert.All(reopened.Catalog.Read().Watchers, record => Assert.Null(record.PauseUntilUtc));
    }

    [Fact]
    public async Task AOneTimeCheckKeepsThePauseDeadline()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);
        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock);
        string id = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        Assert.True(scheduler.PauseForOneHour(id).Accepted);

        Task<DanbooruWatcherCheckSummary> requested = scheduler.CheckNowAsync(id);
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);
        Assert.True((await requested).Manual);
        Assert.Equal(DanbooruWatcherActivity.Paused, scheduler.GetStatus(id)!.Activity);
        Assert.Equal(Start + Hour, Assert.Single(profile.Catalog.Read().Watchers).PauseUntilUtc);
        Assert.Null(await scheduler.RunNextAsync());
        Assert.Equal(1, search.CallCount);
    }

    [Fact]
    public async Task ASessionPauseStillBlocksChecksAfterTheWatcherDeadlineExpires()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);
        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock);
        string id = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        Assert.True(scheduler.PauseForOneHour(id).Accepted);
        scheduler.SetSessionPaused(true);
        await scheduler.StartAsync();
        await TestWait.UntilAsync(() => clock.PendingTimers > 0);

        clock.Advance(Hour);
        await TestWait.UntilAsync(() => scheduler.GetStatus(id)!.State == DanbooruWatcherState.Active);
        Assert.Null(Assert.Single(profile.Catalog.Read().Watchers).PauseUntilUtc);
        Assert.Equal(0, search.CallCount);

        scheduler.SetSessionPaused(false);
        await TestWait.UntilAsync(() => scheduler.GetStatus(id)!.BaselineEstablished);
        Assert.Equal(1, search.CallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticAndExplicitResumeRespectTheLaterProviderDeadline(bool explicitResume)
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);
        DateTimeOffset retryAt = Start + Hour + Hour;
        search.Next((_, _) => new DanbooruWatcherSearchDeferred(retryAt, "booru-cooldown", 429));

        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock);
        string id = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        Assert.Equal(DanbooruWatcherCheckKind.Deferred, (await scheduler.RunNextAsync())!.Kind);
        Assert.True(scheduler.PauseForOneHour(id).Accepted);
        Assert.Equal(DanbooruWatcherActivity.Paused, scheduler.GetStatus(id)!.Activity);

        if (explicitResume)
        {
            Assert.True(scheduler.Resume(id).Accepted);
            Assert.Null(await scheduler.RunNextAsync());
        }
        else
        {
            await scheduler.StartAsync();
            await TestWait.UntilAsync(() => clock.PendingTimers > 0);
            clock.Advance(Hour);
            await TestWait.UntilAsync(() => scheduler.GetStatus(id)!.Activity == DanbooruWatcherActivity.Cooldown
                && clock.PendingTimers > 0);
        }

        Assert.Equal(1, search.CallCount);
        Assert.Equal(DanbooruWatcherActivity.Cooldown, scheduler.GetStatus(id)!.Activity);
        BooruWatcherRecord record = Assert.Single(profile.Catalog.Read().Watchers);
        Assert.Null(record.PauseUntilUtc);
        Assert.Equal(retryAt, record.CooldownUntilUtc);

        clock.Advance(retryAt - clock.GetUtcNow());
        if (explicitResume)
            Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);
        else
            await TestWait.UntilAsync(() => scheduler.GetStatus(id)!.BaselineEstablished);
        Assert.Equal(2, search.CallCount);
    }

    [Theory]
    [InlineData(3, 29, 22)]
    [InlineData(10, 25, 23)]
    public async Task TomorrowUsesTheOffsetAtTheNextLocalMidnight(int month, int day, int expectedUtcHour)
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        ZonedClock clock = new(new(2026, month, day, 0, 30, 0, TimeSpan.Zero),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        FakeDanbooruSearch search = new(clock);
        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock);
        string id = scheduler.AddWatcher("cat").Watcher!.WatcherId;

        DateTimeOffset expected = new(2026, month, day, expectedUtcHour, 0, 0, TimeSpan.Zero);
        DateTimeOffset? deadline = scheduler.PauseUntilTomorrow(id).Watcher!.PauseUntilUtc;
        Assert.Equal(expected, deadline);
        Assert.Equal(TimeSpan.Zero, deadline!.Value.Offset);
        Assert.Equal(expected, Assert.Single(profile.Catalog.Read().Watchers).PauseUntilUtc);
    }

    private static DanbooruWatcherScheduler CreateScheduler(SchedulerProfile profile, FakeDanbooruSearch search, TimeProvider clock)
    {
        DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, new CountingAdmission(), clock,
            new() { Interval = TimeSpan.FromMinutes(30), CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        return scheduler;
    }

    private sealed class ZonedClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => zone;
    }
}
