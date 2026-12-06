using MeowChan.Downloader;

namespace MeowChan.Tests;

public sealed class DownloadTargetGateLimitsTests
{
    [Fact]
    public void DefaultsKeepTheFormerHardCodedValues()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        Assert.Equal(TimeSpan.FromSeconds(60), gate.EffectiveRecheckInterval);
        Assert.Equal(DownloadTargetGate.RecheckInterval, gate.EffectiveRecheckInterval);
        Assert.Equal(1024, gate.EffectiveMaximumTargets);
    }

    [Fact]
    public void ExtremeValuesAreClamped()
    {
        DownloadTargetGate gate = new(new BudgetTime(), default);
        gate.UpdateLimits(TimeSpan.FromSeconds(1), 1);
        Assert.Equal(TimeSpan.FromSeconds(10), gate.EffectiveRecheckInterval);
        Assert.Equal(16, gate.EffectiveMaximumTargets);
        gate.UpdateLimits(TimeSpan.FromDays(1), int.MaxValue);
        Assert.Equal(TimeSpan.FromSeconds(3600), gate.EffectiveRecheckInterval);
        Assert.Equal(16384, gate.EffectiveMaximumTargets);
    }

    [Fact]
    public async Task ConfiguredIntervalSetsTheNextCheckOfAFailedTarget()
    {
        BudgetTime clock = new();
        DownloadTargetGate gate = new(clock, default);
        gate.UpdateLimits(TimeSpan.FromSeconds(15), 20);
        gate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>("target-unavailable");
        DateTimeOffset start = clock.GetUtcNow();
        Assert.False(await gate.CheckAsync(Path.GetTempPath(), 42, default));
        Assert.Equal(start + TimeSpan.FromSeconds(15), gate.NextCheckAt);
    }

    [Fact]
    public async Task ShorteningTheIntervalPullsInAnExistingBlockedTargetWithoutFiringItImmediately()
    {
        BudgetTime clock = new();
        DownloadTargetGate gate = new(clock, default);
        gate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>("target-unavailable");
        DateTimeOffset start = clock.GetUtcNow();
        Assert.False(await gate.CheckAsync(Path.GetTempPath(), 42, default));
        Assert.Equal(start + TimeSpan.FromSeconds(60), gate.NextCheckAt);
        gate.UpdateLimits(TimeSpan.FromSeconds(20), 1024);
        Assert.Equal(start + TimeSpan.FromSeconds(20), gate.NextCheckAt);
    }

    [Fact]
    public async Task ConfiguredTargetCapEvictsIdleTargetsAndRefusesWhenAllAreBlocked()
    {
        BudgetTime clock = new();
        DownloadTargetGate gate = new(clock, default);
        gate.UpdateLimits(TimeSpan.FromSeconds(60), 16);
        gate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        string root = Path.Combine(Path.GetTempPath(), "gate-limit-" + Guid.NewGuid().ToString("N"));
        for (int i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True(await gate.CheckAsync(Path.Combine(root, "ready" + i), 1, default));
        }
        gate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>("target-unavailable");
        for (int i = 0; i < 16; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await gate.CheckAsync(Path.Combine(root, "blocked" + i), 1, default);
        }
        Assert.Equal(16, gate.Snapshot().Count);
        await Assert.ThrowsAnyAsync<IOException>(() =>
            gate.CheckAsync(Path.Combine(root, "blocked-extra"), 1, default));
    }
}
