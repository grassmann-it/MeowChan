using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

/// <summary>P53-PERF-3 #9: restored watches start staggered; explicit checks and new watches start at once.</summary>
public sealed class RestoredWatchStaggerTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public void TheRampSpacesRestoredWatchesHalfASecondApartWithinTheWindow()
    {
        RestoreStartRamp<string> ramp = RestoreStartRamp<string>.Create(TimeSpan.FromSeconds(20), new[] { "a", "b", "c" })!;
        Assert.Equal(TimeSpan.Zero, ramp.Take("a"));
        Assert.Equal(TimeSpan.FromMilliseconds(500), ramp.Take("b"));
        Assert.Equal(TimeSpan.FromSeconds(1), ramp.Take("c"));
        Assert.Null(ramp.Take("c")); // each watch takes its offset once; a later restart starts at once

        string[] many = Enumerable.Range(0, 148).Select(index => "w" + index).ToArray();
        RestoreStartRamp<string> wide = RestoreStartRamp<string>.Create(TimeSpan.FromSeconds(20), many)!;
        TimeSpan[] delays = many.Select(key => wide.Take(key)!.Value).ToArray();
        Assert.Equal(TimeSpan.FromSeconds(20), delays[^1]);
        Assert.Equal(delays.OrderBy(delay => delay), delays);
        Assert.True(delays.Distinct().Count() > 140, "Restored watches must not share their first check second.");

        Assert.Null(RestoreStartRamp<string>.Create(TimeSpan.Zero, many));
        Assert.Null(RestoreStartRamp<string>.Create(TimeSpan.FromSeconds(20), new[] { "single" }));
    }

    [Fact]
    public async Task ADelayedFirstCheckWaitsForItsOffsetAndPublishesItsNextCheckOnce()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        ProbeThread thread = Assert.IsType<ProbeThread>(board.GetThread(new Uri(Url)));
        try
        {
            DateTimeOffset started = clock.GetUtcNow();
            thread.DelayFirstCheck(TimeSpan.FromSeconds(5));
            thread.StartMonitoring(queue, directory.Path, TimeSpan.FromSeconds(60));
            await TestWait.UntilAsync(() => thread.NextCheckAtUtc != null);
            Assert.Equal(started + TimeSpan.FromSeconds(5), thread.NextCheckAtUtc);
            await Task.Delay(200);
            Assert.Equal(0, thread.Checks);

            clock.Advance(TimeSpan.FromSeconds(5));
            await TestWait.UntilAsync(() => thread.Checks == 1);
            await TestWait.UntilAsync(() => !thread.RequestedIntervals.IsEmpty);
            Assert.Equal(clock.GetUtcNow() + thread.RequestedIntervals.Last(), thread.NextCheckAtUtc);
            Assert.Equal(thread.NextCheckAtUtc, thread.GetSnapshot(default).NextCheckAtUtc);
        }
        finally { await thread.StopMonitoringAsync(); }
        Assert.Null(thread.NextCheckAtUtc);
    }

    [Fact]
    public async Task AnExplicitCheckRequestDoesNotWaitForTheStaggeredStart()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        ProbeThread thread = Assert.IsType<ProbeThread>(board.GetThread(new Uri(Url)));
        try
        {
            thread.DelayFirstCheck(TimeSpan.FromSeconds(20));
            thread.StartMonitoring(queue, directory.Path, TimeSpan.FromSeconds(60));
            await TestWait.UntilAsync(() => thread.NextCheckAtUtc != null);
            Assert.Equal(CheckRequestStatus.Scheduled, thread.RequestCheck());
            await TestWait.UntilAsync(() => thread.Checks == 1);
        }
        finally { await thread.StopMonitoringAsync(); }
    }

    [Fact]
    public void TheLongestAdaptiveIntervalMayBeAnHourWhileTheDefaultStaysFifteenMinutes()
    {
        Assert.Equal(TimeSpan.FromHours(1), new AdaptiveRecheckSettings(10, 60, 3600).Maximum);
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdaptiveRecheckSettings(10, 60, 3601));
        Assert.Equal(900, AdaptiveRecheckSettings.DefaultMaximumSeconds);
    }
}
