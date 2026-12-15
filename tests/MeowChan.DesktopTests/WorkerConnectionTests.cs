using System.Diagnostics;
using System.Security.Cryptography;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

public sealed class WorkerConnectionTests
{
    [Fact]
    public async Task HostServiceExceptionReturnsOnlyTheFixedWorkerFailure()
    {
        const string marker = "fixture-detail-739";
        using TempDirectory workspace = new();
        await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await StartAsync(manager, workspace.Path, new ThrowingServices(marker));

        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() =>
            worker.SearchBooruPostsAsync(new("danbooru", "cat_ears", 1, 1), new("fixture", 1)));

        Assert.Equal("host-service", failure.Code);
        Assert.Equal("The host rejected the service request.", failure.Message);
        Assert.DoesNotContain(marker, failure.Message, StringComparison.Ordinal);
        Assert.Contains(worker.Snapshot.Logs, line => line.Contains("System.InvalidOperationException: " + marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WorkspaceMonitorSleepsWhileIdleAndEnforcesBudgetDuringAnActiveCall()
    {
        int checks = 0;
        long externalBytes = 0;
        using TempDirectory workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumTemporaryBytes = 1024 * 1024,
            ExternalTemporaryBytes = () =>
            {
                Interlocked.Increment(ref checks);
                return Interlocked.Read(ref externalBytes);
            }
        });
        BlockingServices services = new();
        await using IPluginWorkerClient worker = await StartAsync(manager, workspace.Path, services);

        var resources = manager.SampleResources();
        Assert.True(resources.RssBytes > 0);
        Assert.True(resources.CpuMs >= 0);
        int beforeIdle = Volatile.Read(ref checks);
        Interlocked.Exchange(ref externalBytes, 1024 * 1024 + 1);
        await Task.Delay(TimeSpan.FromMilliseconds(1250));
        Assert.Equal(beforeIdle, Volatile.Read(ref checks));
        Assert.Equal("ready", worker.Snapshot.State);

        Task<BooruSearchResult> call = worker.SearchBooruPostsAsync(new("danbooru", "cat_ears", 1, 1),
            new("fixture", 1));
        await services.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(
            () => call.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("temporary-limit", failure.Code);
        Assert.True(Volatile.Read(ref checks) > beforeIdle);
        Assert.Equal((0L, 0L), manager.SampleResources());
    }

    [Fact]
    public async Task OwnedProcessTreeKillAndDisposeAreIdempotentAndTolerateExitedProcesses()
    {
        string app = AppContext.BaseDirectory;
        string suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        string workerExecutable = Path.Combine(app, "plugin-worker", "MeowChan.PluginWorker" + suffix);

        ProcessStartInfo StartInfo() => new(workerExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using (Process live = Process.Start(StartInfo())!)
        using (OwnedProcessTree tree = new(live))
        {
            tree.Kill();
            using CancellationTokenSource waitTimeout = new(TimeSpan.FromSeconds(10));
            await tree.WaitForExitAsync(waitTimeout.Token);
            Assert.True(live.HasExited);
            tree.Dispose();
            tree.Kill();
            tree.Dispose();
        }

        using (Process exited = Process.Start(StartInfo())!)
        {
            exited.StandardInput.Close();
            using CancellationTokenSource exitTimeout = new(TimeSpan.FromSeconds(10));
            await exited.WaitForExitAsync(exitTimeout.Token);
            Assert.True(exited.HasExited);
            using OwnedProcessTree tree = new(exited);
            tree.Kill();
            tree.Dispose();
            tree.Kill();
        }
    }

    private static async Task<IPluginWorkerClient> StartAsync(PluginWorkerManager manager, string workspace,
        IPluginHostServices services)
    {
        string app = AppContext.BaseDirectory;
        string suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        string workerExecutable = Path.Combine(app, "plugin-worker", "MeowChan.PluginWorker" + suffix);
        string assembly = Path.Combine(app, "plugins", "assemblies", "MeowChan.Plugin.Danbooru.dll");
        string hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(assembly)));
        PluginArtifact artifact = new("compile1", "build1", assembly, hash, "sdk1", "compiler1", []);
        SettingsSnapshot settings = new("1", []);
        PluginConfiguration configuration = new("config1", settings, new Dictionary<string, SettingsSnapshot> { ["danbooru"] = settings, ["aibooru"] = settings });

        return await manager.StartAsync(new(workerExecutable, [], workspace), artifact, configuration, services);
    }

    private sealed class BlockingServices : IPluginHostServices
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The monitored call should be cancelled.");
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
            PluginOperationContext operation, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ThrowingServices(string marker) : IPluginHostServices
    {
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(marker);

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
