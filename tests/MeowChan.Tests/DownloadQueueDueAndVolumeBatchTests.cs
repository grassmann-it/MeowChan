using MeowChan.Downloader;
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

        Assert.All(await Task.WhenAll(checks).WaitAsync(Timeout), Assert.False);
        Assert.Equal(1, measurements);
        Assert.Equal("target-unavailable", Assert.Single(gate.Snapshot()).Reason);
    }
}
