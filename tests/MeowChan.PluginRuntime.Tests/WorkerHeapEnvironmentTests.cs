using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.PluginRuntime.Tests;

// Left to the runtime, a worker sizes its budget for short-lived objects after the processor cache and keeps about
// that much memory committed. The host starts every worker with a bounded budget next to the existing hard heap limit.
public sealed class WorkerHeapEnvironmentTests
{
    [Fact]
    public void WorkersStartWithTheHeapLimitAndABoundedShortLivedBudget()
    {
        Dictionary<string, string?> environment = new();
        WorkerConnection.ApplyHeapEnvironment(environment, new PluginWorkerOptions());
        // Runtime settings read from the environment are hexadecimal: 256 MiB and 4 MiB.
        Assert.Equal("10000000", environment["DOTNET_GCHeapHardLimit"]);
        Assert.Equal("400000", environment["DOTNET_GCGen0MaxBudget"]);
        Assert.Equal(2, environment.Count);

        environment.Clear();
        WorkerConnection.ApplyHeapEnvironment(environment,
            new PluginWorkerOptions { HeapLimitBytes = 512L * 1024 * 1024, Gen0BudgetBytes = 64L * 1024 * 1024 });
        Assert.Equal("20000000", environment["DOTNET_GCHeapHardLimit"]);
        Assert.Equal("4000000", environment["DOTNET_GCGen0MaxBudget"]);

        // 0 leaves the budget to the runtime.
        environment.Clear();
        WorkerConnection.ApplyHeapEnvironment(environment, new PluginWorkerOptions { Gen0BudgetBytes = 0 });
        Assert.Equal("10000000", environment["DOTNET_GCHeapHardLimit"]);
        Assert.False(environment.ContainsKey("DOTNET_GCGen0MaxBudget"));
    }

    [Fact]
    public void TheBudgetHasItsPlannedDefaultAndRange()
    {
        Assert.Equal((4, 0, 64), (PluginWorkerOptions.Gen0BudgetMiBDefault, PluginWorkerOptions.Gen0BudgetMiBMinimum,
            PluginWorkerOptions.Gen0BudgetMiBMaximum));
        Assert.Equal(4L * 1024 * 1024, new PluginWorkerOptions().Gen0BudgetBytes);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(64L * 1024 * 1024 + 1)]
    public async Task ABudgetOutsideTheRangeIsRejected(long bytes)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await using PluginWorkerManager manager = new(new() { Gen0BudgetBytes = bytes });
        });
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1024L * 1024)]
    [InlineData(64L * 1024 * 1024)]
    public async Task EveryBudgetInsideTheRangeIsAccepted(long bytes)
    {
        await using PluginWorkerManager manager = new(new() { Gen0BudgetBytes = bytes });
        Assert.Empty(manager.GetSnapshots());
    }
}
