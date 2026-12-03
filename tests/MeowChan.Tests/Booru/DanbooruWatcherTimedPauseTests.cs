using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;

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
    public async Task AByteIdenticalLegacyReplacementCannotRearmTheTimer()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        byte[] pausedCatalog;
        string catalogPath;
        string id;

        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            id = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            Assert.True(scheduler.PauseForOneHour(id).Accepted);
            catalogPath = profile.Catalog.FilePath;
            pausedCatalog = File.ReadAllBytes(catalogPath);
            using JsonDocument document = JsonDocument.Parse(pausedCatalog);
            JsonElement watcher = Assert.Single(document.RootElement.GetProperty("watchers").EnumerateArray());
            Assert.Equal("Paused", watcher.GetProperty("state").GetString());
            Assert.Equal("Paused", watcher.GetProperty("resumeState").GetString());
            Assert.False(watcher.TryGetProperty("pauseUntilUtc", out _));
        }

        // The old writer recreates its catalog by staging and renaming. Resume followed by
        // Pausing again can produce exactly the same bytes as here; hash equality alone is insufficient.
        string replacement = catalogPath + ".legacy-writer";
        File.WriteAllBytes(replacement, pausedCatalog);
        File.Move(replacement, catalogPath, overwrite: true);
        clock.Advance(Hour);

        await using SchedulerProfile reopened = new(directory.Path);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Equal(DanbooruWatcherActivity.Paused, restarted.GetStatus(id)!.Activity);
        Assert.Null(restarted.GetStatus(id)!.PauseUntilUtc);
        Assert.Null(await restarted.RunNextAsync());
        Assert.Equal(0, search.CallCount);
    }

    [Fact]
    public async Task AFailedCatalogPublicationKeepsOnlyThePreviouslyPublishedDeadlines()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        string first;
        string second;
        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            first = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            second = scheduler.AddWatcher("dog").Watcher!.WatcherId;
            Assert.True(scheduler.PauseForOneHour(first).Accepted);

            profile.Catalog.BeforeAdmittedMutationForTests = _ => throw new IOException("Catalog replacement interrupted.");
            Assert.Equal("persist_failed", scheduler.PauseForOneHour(second).Code);
            Assert.Equal("persist_failed", scheduler.Resume(first).Code);
            Assert.Equal("persist_failed", scheduler.Remove(first).Code);
        }

        await using SchedulerProfile reopened = new(directory.Path);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Equal(Start + Hour, restarted.GetStatus(first)!.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherActivity.Paused, restarted.GetStatus(first)!.Activity);
        Assert.Null(restarted.GetStatus(second)!.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherActivity.Scheduled, restarted.GetStatus(second)!.Activity);
    }

    [Fact]
    public async Task ACorruptPauseFileLeavesTheExistingWatcherCatalogAvailable()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        string paused;
        string active;
        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            paused = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            active = scheduler.AddWatcher("dog").Watcher!.WatcherId;
            Assert.True(scheduler.PauseForOneHour(paused).Accepted);
            File.WriteAllText(Path.Combine(profile.ProfileDirectory, BooruWatcherPauseFile.FileName), "{ truncated");
        }

        clock.Advance(Hour);
        await using SchedulerProfile reopened = new(directory.Path);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Null(restarted.GetSnapshot().FaultCode);
        Assert.Equal(DanbooruWatcherActivity.Paused, restarted.GetStatus(paused)!.Activity);
        Assert.Null(restarted.GetStatus(paused)!.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherActivity.Scheduled, restarted.GetStatus(active)!.Activity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVerifiedProfileSnapshotRebindsItsDeadlineToTheRestoredCatalog(bool rebindPaths)
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        string backup = Path.Combine(directory.Path, "backup");
        string restoredRoot = Path.Combine(directory.Path, "restored");
        string id;
        ProfileCopyOperation operation = new(null, null, default);
        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            id = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            Assert.True(scheduler.PauseForOneHour(id).Accepted);
            string original = Path.Combine(profile.ProfileDirectory, "saved.png");
            File.WriteAllBytes(original, [1, 2, 3]);
            profile.Catalog.RecordObservation(FakeDanbooruSearch.MinimalClaim(100), Start, BooruFindingKind.Watcher, id, "cat");
            profile.Catalog.LinkLocalAsset("danbooru", "100", "test-asset", original);
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(profile.Lease, backup, manifest, profile.OutputRoot,
                _ => long.MaxValue, operation);
            string restoredProfile = Path.Combine(restoredRoot, "profile");
            Directory.CreateDirectory(restoredRoot);
            snapshot.RestoreData(backup, restoredProfile, operation, rebindPaths);
        }

        await using SchedulerProfile reopened = new(restoredRoot);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Equal(Start + Hour, restarted.GetStatus(id)!.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherActivity.Paused, restarted.GetStatus(id)!.Activity);
        BooruPostRecord restored = Assert.Single(reopened.Catalog.Read().Posts);
        Assert.Equal(Path.Combine(rebindPaths ? reopened.ProfileDirectory : Path.Combine(directory.Path, "profile"), "saved.png"),
            restored.LocalPath);
    }

    [Fact]
    public async Task ManualResumeAndRemovalRetireTheirPublishedDeadline()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        string resumed;
        string removed;
        await using (SchedulerProfile profile = new(directory.Path))
        await using (DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, clock))
        {
            resumed = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            removed = scheduler.AddWatcher("dog").Watcher!.WatcherId;
            Assert.True(scheduler.PauseForOneHour(resumed).Accepted);
            Assert.True(scheduler.PauseForOneHour(removed).Accepted);
            Assert.True(scheduler.Resume(resumed).Accepted);
            Assert.True(scheduler.Pause(resumed).Accepted);
            Assert.True(scheduler.Remove(removed).Accepted);
            Assert.False(File.Exists(Path.Combine(profile.ProfileDirectory, BooruWatcherPauseFile.FileName)));
        }

        clock.Advance(Hour);
        await using SchedulerProfile reopened = new(directory.Path);
        await using DanbooruWatcherScheduler restarted = CreateScheduler(reopened, search, clock);
        Assert.Equal(DanbooruWatcherActivity.Paused, restarted.GetStatus(resumed)!.Activity);
        Assert.Null(restarted.GetStatus(resumed)!.PauseUntilUtc);
        Assert.Null(restarted.GetStatus(removed));
        Assert.Null(await restarted.RunNextAsync());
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
