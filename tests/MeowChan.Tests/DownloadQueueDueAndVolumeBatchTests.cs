using System.Collections.Concurrent;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Xunit.Abstractions;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V7: shared physical target probes, batched due retries and single-pass slot selection.</summary>
public sealed class DownloadQueueDueAndVolumeBatchTests(ITestOutputHelper output)
{
    private const long Reserve = 1_000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task OverlappingProbesOfOneTargetShareOneMeasurementAndDecideTheirOwnDemand()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        gate.UpdateReserve(Reserve);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int measurements = 0;
        gate.MeasureOverride = async (_, _) =>
        {
            Interlocked.Increment(ref measurements);
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return Reserve + 100;
        };
        string path = Path.Combine(Path.GetTempPath(), "v7-shared-" + Guid.NewGuid().ToString("N"));

        Task<DownloadTargetGate.ProbeResult>[] probes = Enumerable.Range(0, 25)
            .Select(i => gate.ProbeTargetAsync(path, i * 10L, default)).ToArray();
        await started.Task.WaitAsync(Timeout);
        release.SetResult();
        DownloadTargetGate.ProbeResult[] results = await Task.WhenAll(probes).WaitAsync(Timeout);

        Assert.Equal(1, measurements);
        for (int i = 0; i < results.Length; i++)
        {
            // Reserve and remaining demand stay a per-caller decision on the shared read.
            Assert.Equal(i * 10L <= 100, results[i].Ready);
        }
        output.WriteLine($"25 overlapping probes: {measurements} physical measurement(s).");
    }

    [Fact]
    public async Task PreTransferCheckNeverInheritsAnOlderReadAcrossARemount()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        gate.UpdateReserve(Reserve);
        string mounted = "volume-a";
        gate.VolumeOverride = _ => Volatile.Read(ref mounted);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int measurements = 0;
        gate.MeasureOverride = async (_, _) =>
        {
            if (Interlocked.Increment(ref measurements) == 1)
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
            }
            return Reserve * 10;
        };
        string path = Path.Combine(Path.GetTempPath(), "v7-remount-" + Guid.NewGuid().ToString("N"));

        Task<DownloadTargetGate.ProbeResult> admission = gate.ProbeTargetAsync(path, 10, default, volume: "volume-a");
        await started.Task.WaitAsync(Timeout);
        // The admission read already bound volume-a. A remount now happens before the transfer check.
        Task<bool> transfer = gate.CheckAsync(path, 10, default, volume: "volume-a", freshMeasurement: true);
        Volatile.Write(ref mounted, "volume-b");
        release.SetResult();

        Assert.True((await admission.WaitAsync(Timeout)).Ready);
        Assert.False(await transfer.WaitAsync(Timeout));
        Assert.Equal("target-unavailable", Assert.Single(gate.Snapshot()).Reason);
        // Only the transfer check needed its own read; volume identity failed before measuring space.
        Assert.Equal(1, measurements);
    }

    [Fact]
    public async Task FreshPreTransferCheckTakesItsOwnReadWhenTheVolumeIsStable()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        gate.UpdateReserve(Reserve);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long available = Reserve * 10;
        int measurements = 0;
        gate.MeasureOverride = async (_, _) =>
        {
            if (Interlocked.Increment(ref measurements) == 1)
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return Reserve * 10;
            }
            return Interlocked.Read(ref available);
        };
        string path = Path.Combine(Path.GetTempPath(), "v7-fresh-" + Guid.NewGuid().ToString("N"));

        Task<bool> first = gate.CheckAsync(path, 500, default);
        await started.Task.WaitAsync(Timeout);
        Task<bool> transfer = gate.CheckAsync(path, 500, default, freshMeasurement: true);
        // The space was consumed after the first read began.
        Interlocked.Exchange(ref available, Reserve + 100);
        release.SetResult();

        Assert.True(await first.WaitAsync(Timeout));
        Assert.False(await transfer.WaitAsync(Timeout));
        Assert.Equal(2, measurements);
        Assert.Equal("free-space-reserve", Assert.Single(gate.Snapshot()).Reason);
    }

    [Fact]
    public async Task ReserveChangeDuringAMeasurementIsNeverSharedWithOtherDemands()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        gate.UpdateReserve(Reserve);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int measurements = 0;
        gate.MeasureOverride = async (_, _) =>
        {
            if (Interlocked.Increment(ref measurements) == 1)
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
            }
            return Reserve + 100;
        };
        string path = Path.Combine(Path.GetTempPath(), "v7-reserve-" + Guid.NewGuid().ToString("N"));

        Task<bool> first = gate.CheckAsync(path, 10, default);
        await started.Task.WaitAsync(Timeout);
        Task<bool> other = gate.CheckAsync(path, 50, default);
        // A larger reserve invalidates the running read (new revision): 1100 free < 2000 reserve.
        gate.UpdateReserve(Reserve * 2);
        release.SetResult();

        await first.WaitAsync(Timeout);
        Assert.False(await other.WaitAsync(Timeout));
        Assert.Equal(2, measurements);
    }

    [Fact]
    public async Task UnavailableMeasurementBlocksEveryOverlappingDemand()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        gate.UpdateReserve(Reserve);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int measurements = 0;
        gate.MeasureOverride = async (_, _) =>
        {
            Interlocked.Increment(ref measurements);
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return null;
        };
        string path = Path.Combine(Path.GetTempPath(), "v7-unavailable-" + Guid.NewGuid().ToString("N"));

        Task<bool>[] checks = Enumerable.Range(1, 5).Select(i => gate.CheckAsync(path, i, default)).ToArray();
        await started.Task.WaitAsync(Timeout);
        release.SetResult();

        Assert.All(await Task.WhenAll(checks).WaitAsync(Timeout), ready => Assert.False(ready));
        Assert.Equal(1, measurements);
        Assert.Equal("target-unavailable", Assert.Single(gate.Snapshot()).Reason);
    }

    private const string ScheduleUrl = "https://stub.test/g/thread/745";

    [Fact]
    public async Task HundredDueRetriesAreTakenInDueOrderWithoutAFullScanPerJob()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        const string volume = "test-volume";
        // Insert out of order so dictionary order and due order differ.
        int[] order = Enumerable.Range(0, 100).OrderBy(i => (i * 37) % 100).ToArray();
        WorkResource owner = Owner(store, directory.Path);
        foreach (int i in order)
            store.CommitMedia(DueRow(directory.Path, $"m{i:D3}", now.AddMinutes(-200 + i)) with { TargetVolume = volume });
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(ScheduleUrl));
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.MeasureOverride = (_, _) => Task.FromResult<long?>(long.MaxValue);
        int passes = 0;
        ConcurrentQueue<string> admitted = new();
        queue.BeforeSchedulePass = () => Interlocked.Increment(ref passes);
        queue.BeforeScheduledAdmission = item => { admitted.Enqueue(item.MediaIdentifier); return Task.CompletedTask; };
        queue.ConfigureWorkState(store);
        try
        {
            await queue.SetPausedAsync(true);
            queue.BindWork(thread, owner);
            await TestWait.UntilAsync(() => admitted.Count == 100, "Not every due retry was admitted.");
            string[] actual = admitted.ToArray();
            Assert.Equal(Enumerable.Range(0, 100).Select(i => $"m{i:D3}"), actual);
            // 100 due entries need two bounded batches plus a final scan (and a few signal-driven
            // rescans), not one full scan per job as before.
            Assert.InRange(Volatile.Read(ref passes), 1, 20);
            output.WriteLine($"100 due retries: {passes} schedule scans.");
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Fact]
    public async Task OverfullDueBatchKeepsLateManualRetriesAndOrdersTheRemainder()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        const string volume = "test-volume";
        WorkResource owner = Owner(store, directory.Path);
        // More than one batch of due automatic work, in reverse order of deadline groups.
        // One group straddles a batch boundary; ties retain scan order.
        for (int i = 139; i >= 0; i--)
            Assert.True(store.CommitMedia(DueRow(directory.Path, $"auto-{i:D3}", now.AddMinutes(i / 10 - 200))
                with { TargetVolume = volume }));
        // Late in the scan and less overdue than the automatic work; still due first.
        Assert.True(store.CommitMedia(DueRow(directory.Path, "manual-dated", now.AddMinutes(-1))
            with { TargetVolume = volume, ManualAttempt = true }));
        Assert.True(store.CommitMedia(DueRow(directory.Path, "manual-undated", now)
            with { TargetVolume = volume, ManualAttempt = true, DueAt = null, Status = MediaWorkStatus.Ready }));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(ScheduleUrl));
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.MeasureOverride = (_, _) => Task.FromResult<long?>(long.MaxValue);
        ConcurrentQueue<string> admitted = new();
        queue.BeforeScheduledAdmission = item => { admitted.Enqueue(item.MediaIdentifier); return Task.CompletedTask; };
        queue.ConfigureWorkState(store);
        try
        {
            // Pause transfers, not the retry admission loop, so no network request can race the assertion.
            await queue.SetPausedAsync(true);
            queue.BindWork(thread, owner);
            await TestWait.UntilAsync(() => admitted.Count >= 142, "The retry batches did not drain.");
            Assert.Equal(new[] { "manual-undated", "manual-dated" }
                .Concat(Enumerable.Range(0, 14).SelectMany(group => Enumerable.Range(group * 10, 10).Reverse())
                    .Select(i => $"auto-{i:D3}")), admitted.ToArray());
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Fact]
    public async Task BlockedVolumeDoesNotHoldBackDueRetriesOfOtherTargets()
    {
        using TempDirectory directory = new();
        string blocked = Path.Combine(directory.Path, "blocked");
        string free = Path.Combine(directory.Path, "free");
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(free);
        MemoryWorkStateStore store = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        const string blockedVolume = "blocked-volume", freeVolume = "free-volume";
        WorkResource owner = Owner(store, directory.Path);
        for (int i = 0; i < 5; i++)
        {
            // The blocked target is due earlier, so it would come first in due order.
            store.CommitMedia(DueRow(blocked, $"b{i}", now.AddMinutes(-60 + i)) with { TargetVolume = blockedVolume });
            store.CommitMedia(DueRow(free, $"f{i}", now.AddMinutes(-30 + i)) with { TargetVolume = freeVolume });
        }
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(ScheduleUrl));
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.TargetGate.VolumeOverride = path =>
            string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(blocked), StringComparison.Ordinal)
                ? blockedVolume : freeVolume;
        queue.TargetGate.MeasureOverride = (_, _) => Task.FromResult<long?>(long.MaxValue);
        queue.TargetGate.Block(blocked, new DirectoryNotFoundException("unplugged"), volume: blockedVolume);
        ConcurrentQueue<string> admitted = new();
        queue.BeforeScheduledAdmission = item => { admitted.Enqueue(item.MediaIdentifier); return Task.CompletedTask; };
        queue.ConfigureWorkState(store);
        try
        {
            await queue.SetPausedAsync(true);
            queue.BindWork(thread, owner);
            await TestWait.UntilAsync(() => admitted.Count == 5, "Retries of the free target were held back.");
            await Task.Delay(100);
            Assert.Equal(Enumerable.Range(0, 5).Select(i => $"f{i}"), admitted.ToArray());
            Assert.Equal(5, store.LoadMedia(ScheduleUrl, 1).Count(m => m.MediaIdentifier.StartsWith('b')
                && m.Status == MediaWorkStatus.Waiting));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    private static WorkResource Owner(IWorkStateStore store, string root) => store.CommitIntent(new WorkResource
    {
        Url = ScheduleUrl, OutputRoot = root, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
    });

    private static MediaWork DueRow(string directory, string id, DateTimeOffset dueAt) => new()
    {
        ResourceUrl = ScheduleUrl, Generation = 1, MediaIdentifier = id,
        DestinationPath = Path.Combine(directory, id + ".bin"), DownloadUrl = $"https://stub.test/media/{id}.bin",
        Status = MediaWorkStatus.Waiting, HttpStatus = 503, Failure = "Unavailable", Attempts = 1, DueAt = dueAt
    };
}

public sealed partial class DownloadQueueTests
{
    [Fact]
    public async Task TwentyFiveFreeSlotsAreFilledFairlyFromThirtyWaitingJobsInOnePulse()
    {
        using TempDirectory directory = new();
        using GatedMediaHandler handler = new();
        using StubImageBoard board = new(handler);
        await using DownloadQueue queue = new(25, UnthrottledBandwidth);
        IThread[] threads = [Thread(board, 201), Thread(board, 202), Thread(board, 203)];
        try
        {
            await queue.SetPausedAsync(true);
            // Clustered per thread: FIFO would hand the first slots to thread 201 only.
            for (int t = 0; t < threads.Length; t++)
                for (int i = 0; i < 10; i++)
                    Assert.True(await queue.EnqueueAsync(CreateItem(board, threads[t], directory, $"{t}/{i}.bin", $"t{t}-{i}")));
            Assert.Equal(30, queue.GetCapacitySnapshot().Pending);

            await queue.SetPausedAsync(false);
            await handler.WaitForStartsAsync(25);
            await Task.Delay(50);
            Assert.Equal(25, handler.RequestCount);
            Assert.Equal(25, handler.MaximumActiveRequests);
            string[] first = handler.StartedUris.Select(uri => Path.GetFileNameWithoutExtension(uri.AbsolutePath)).ToArray();
            // Least-recent dispatch rotates the threads within one reservation pulse.
            for (int t = 0; t < threads.Length; t++)
                Assert.InRange(first.Count(name => name.StartsWith($"t{t}-", StringComparison.Ordinal)), 8, 9);

            handler.Release(30);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(30, handler.RequestCount);
            Assert.Equal(0, handler.CancellationCount);
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }
}
