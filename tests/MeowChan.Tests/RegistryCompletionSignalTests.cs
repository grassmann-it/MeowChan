using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

/// <summary>Carbon Fable #2: projection-only thread notifications must not start durable completion scans.</summary>
public sealed class RegistryCompletionSignalTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public void RoutineActivityFlipsLeaveTheStateVersionAndOtherChangesAdvanceIt()
    {
        using StubImageBoard board = new();
        ProbeThread thread = Assert.IsType<ProbeThread>(board.GetThread(new Uri(Url)));
        long initial = thread.StateVersion;
        thread.Activity = ThreadActivity.Checking;
        thread.Activity = ThreadActivity.Finished;
        thread.Activity = ThreadActivity.Downloading;
        Assert.Equal(initial, thread.StateVersion);

        thread.Activity = ThreadActivity.Error;
        Assert.True(thread.StateVersion > initial);
        long failed = thread.StateVersion;
        thread.Activity = ThreadActivity.Checking;
        Assert.True(thread.StateVersion > failed);
    }

    [Theory]
    [InlineData(true, false, 200)]
    [InlineData(false, false, 5_000)]
    [InlineData(true, true, 350)]
    [InlineData(false, true, 1_250)]
    public async Task CompletionScanCoalescesSignalsAndKeepsTheWakeup(bool windowVisible, bool customSpacing, int expectedMilliseconds)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([], queue, directory.Path, TimeSpan.FromHours(1), 3600) { CompletionScanClock = clock };
        registry.SetCompletionWindowVisible(windowVisible);

        TaskCompletionSource firstScan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseScan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans = 0;
        registry.BeforeCompletionScan = () =>
        {
            if (Interlocked.Increment(ref scans) != 1) return Task.CompletedTask;
            firstScan.TrySetResult();
            return releaseScan.Task;
        };

        // This operation signals synchronously without a source monitor or an asynchronous queue notification.
        Task ChangeAsync(string id) => registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", id),
            $"https://stub.test/g/thread/{id}");

        try
        {
            await ChangeAsync("1");
            await firstScan.Task.WaitAsync(TestWait.Timeout); // First scan has no spacing delay.
            if (customSpacing) registry.SetCompletionScanSpacing(350, 1_250);
            await ChangeAsync("2");
            await ChangeAsync("3");
            Assert.Equal(1, Volatile.Read(ref scans));

            TimeSpan timeInScan = TimeSpan.FromMilliseconds(17);
            clock.Advance(timeInScan);
            releaseScan.SetResult();
            TimeSpan spacing = TimeSpan.FromMilliseconds(expectedMilliseconds);
            await clock.WaitForTimerAtAsync(timeInScan + spacing); // Spacing is measured from scan end, not start.

            clock.Advance(spacing - TimeSpan.FromMilliseconds(1));
            await ChangeAsync("4"); // A signal during the wait joins this scan and does not restart the timer.
            Assert.Equal(1, Volatile.Read(ref scans));
            Assert.True(clock.HasTimerAt(timeInScan + spacing));

            clock.Advance(TimeSpan.FromMilliseconds(1));
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
            Assert.Equal(2, Volatile.Read(ref scans));
            Assert.False(registry.IsPaused);
        }
        finally { releaseScan.TrySetResult(); }
    }

    [Fact]
    public async Task OnlyAThreadStateChangeSchedulesACompletionScan()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        using StubImageBoard board = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([board], queue, directory.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        await registry.StartAsync(lease);
        ProbeThread thread = Assert.IsType<ProbeThread>((await registry.AddAsync(Url)).Thread);
        await TestWait.UntilAsync(() => !thread.RequestedIntervals.IsEmpty);
        await Task.Delay(TimeSpan.FromMilliseconds(1500)); // Let the scans of the admission itself finish.
        int scans = 0;
        registry.BeforeCompletionScan = () => { Interlocked.Increment(ref scans); return Task.CompletedTask; };
        try
        {
            for (int flip = 0; flip < 50; flip++)
                thread.Activity = flip % 2 == 0 ? ThreadActivity.Checking : ThreadActivity.Finished;
            await Task.Delay(TimeSpan.FromMilliseconds(1500)); // Longer than the hidden scan spacing.
            Assert.Equal(0, Volatile.Read(ref scans));

            thread.Activity = ThreadActivity.Error;
            await TestWait.UntilAsync(() => Volatile.Read(ref scans) > 0);
        }
        finally { registry.BeforeCompletionScan = null; }
    }
}
