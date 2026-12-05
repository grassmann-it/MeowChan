using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.PluginRuntime.Tests;

public sealed class ShortLivedHelperEnvironmentTests
{
    [Fact]
    public void DescribeOnlyWorkerDisablesDynamicPgoWhileProductionWorkerKeepsRuntimeDefault()
    {
        PluginWorkerOptions options = new();
        Dictionary<string, string?> describeEnv = new(StringComparer.Ordinal) { ["UNRELATED_PARENT_VAR"] = "drop-me" };
        WorkerConnection.ConfigureProcessEnvironment(describeEnv, options, 16L * 1024 * 1024, "/tmp/worker-describe", describeOnly: true);

        Assert.False(describeEnv.ContainsKey("UNRELATED_PARENT_VAR"));
        Assert.Equal("0", describeEnv["DOTNET_TieredPGO"]);
        Assert.Equal("0", describeEnv["DOTNET_EnableDiagnostics"]);
        Assert.Equal("7", describeEnv["DOTNET_GCConserveMemory"]);
        Assert.Equal("0", describeEnv["DOTNET_GCRetainVM"]);
        Assert.Equal(options.HeapLimitBytes.ToString("X"), describeEnv["DOTNET_GCHeapHardLimit"]);

        Dictionary<string, string?> productionEnv = new(StringComparer.Ordinal);
        WorkerConnection.ConfigureProcessEnvironment(productionEnv, options, 16L * 1024 * 1024, "/tmp/worker-prod", describeOnly: false);

        Assert.False(productionEnv.ContainsKey("DOTNET_TieredPGO"));
        Assert.Equal("0", productionEnv["DOTNET_EnableDiagnostics"]);
        Assert.Equal("7", productionEnv["DOTNET_GCConserveMemory"]);
        Assert.Equal("0", productionEnv["DOTNET_GCRetainVM"]);
    }

    [Fact]
    public void OneShotCompilerDisablesDiagnosticsPipeAndDynamicPgo()
    {
        Dictionary<string, string?> compilerEnv = new(StringComparer.Ordinal);
        PluginCompilationService.ConfigureCompilerEnvironment(compilerEnv);

        Assert.Equal("10000000", compilerEnv["DOTNET_GCHeapHardLimit"]);
        Assert.Equal("9", compilerEnv["DOTNET_GCConserveMemory"]);
        Assert.Equal("0", compilerEnv["DOTNET_EnableDiagnostics"]);
        Assert.Equal("0", compilerEnv["DOTNET_TieredPGO"]);
    }
}
