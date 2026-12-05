using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginRuntime.Fixture;
using MeowChan.PluginSdk;
using MeowChan.TestSupport;
using SdkThreadSnapshot = MeowChan.PluginSdk.ThreadSnapshot;

namespace MeowChan.PluginRuntime.Tests;

public sealed class SharedWorkerHostTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private static PluginWorkerLaunch Launch(string workspace) =>
        new(PluginProbeEnvironment.ResolveDotnetHost(), [BuiltTestBinaries.WorkerAssembly()], workspace);

    private static PluginArtifact ArtifactFromPath(string path, string revision) =>
        new("compile-" + revision, revision, path,
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))),
            "sdk1", "compiler1", [])
        { VerifyAssemblyOnLoad = true };

    private static PluginConfiguration ConfigFor(string revision, params string[] sources)
    {
        SettingsSnapshot empty = new("1", []);
        return new(revision, empty, sources.ToDictionary(source => source, _ => empty, StringComparer.Ordinal));
    }

    [Fact]
    public async Task CompatibleSourcePluginsShareOneProcessIsolateHostServicesAndDeduplicateResources()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            MaximumSharedPluginsPerWorker = 8
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);

        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string danbooruDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "Danbooru"), "MeowChan.Plugin.Danbooru");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(url => url.AbsoluteUri switch
        {
            "https://a.4cdn.org/g/catalog.json" => """[{"threads":[{"no":42}]}]""",
            "https://a.4cdn.org/g/thread/42.json" => """{"posts":[{"no":42,"time":1700000000,"com":"chan post"}]}""",
            _ => throw new InvalidOperationException("Unexpected 4chan request: " + url)
        });
        RecordingServices booruServices = new(url => url.AbsoluteUri switch
        {
            "https://danbooru.donmai.us/posts.json?tags=cat&page=1&limit=20" => """[{"id":1003,"rating":"g"}]""",
            _ => throw new InvalidOperationException("Unexpected Danbooru request: " + url)
        });
        RecordingServices fixtureServices = new(url => url.AbsoluteUri switch
        {
            "https://fixture.test/api" => "isolated fixture body",
            _ => throw new InvalidOperationException("Unexpected fixture request: " + url)
        });

        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-1"),
            ConfigFor("cfg-4chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient booru = await manager.StartAsync(launch, ArtifactFromPath(danbooruDll, "danbooru-1"),
            ConfigFor("cfg-danbooru", "danbooru", "aibooru"), booruServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "fixture-1"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");

        int sharedPid = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.Equal(sharedPid, booru.Snapshot.ProcessId);
        Assert.Equal(sharedPid, fixture.Snapshot.ProcessId);
        Assert.Equal("bundled-sources", chan.Snapshot.SharingGroup);
        Assert.Equal(8, chan.Snapshot.SlotCapacity);
        Assert.Equal("bundled-sources", booru.Snapshot.SharingGroup);
        Assert.Equal(8, booru.Snapshot.SlotCapacity);
        Assert.Equal("bundled-sources", fixture.Snapshot.SharingGroup);
        Assert.Equal(8, fixture.Snapshot.SlotCapacity);
        Assert.Equal(3, new[] { chan.Identity.InstanceId, booru.Identity.InstanceId, fixture.Identity.InstanceId }.Distinct().Count());
        Assert.Single(Directory.GetDirectories(workspace.Path));

        using Process sharedProcess = Process.GetProcessById(sharedPid);
        long singleProcessRss = sharedProcess.WorkingSet64;
        var sampled = manager.SampleResources();
        Assert.True(sampled.RssBytes > 0);
        // SampleResources must count the shared worker process once rather than multiplying by 3 clients.
        Assert.True(sampled.RssBytes < singleProcessRss * 2);

        Task<CatalogReadResult> chanCall = chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1));
        Task<BooruSearchResult> booruCall = booru.SearchBooruPostsAsync(new("danbooru", "cat", 1, 20), new("danbooru/search", 2));
        Task<ThreadReadResult> fixtureCall = fixture.ReadThreadAsync(new(new("fixture", "b", "http")), new("fixture/b/1", 3));
        await Task.WhenAll(chanCall, booruCall, fixtureCall).WaitAsync(Deadline);

        Assert.Equal("42", Assert.Single(Assert.IsType<CatalogSnapshot>(await chanCall).Snapshot.Threads).Id.ThreadId);
        Assert.Equal("1003", Assert.Single(Assert.IsType<BooruSearchSnapshot>(await booruCall).Page.Posts).Id.PostId);
        Assert.Equal("isolated fixture body", Assert.Single(Assert.IsType<SdkThreadSnapshot>(await fixtureCall).Snapshot.Posts).Text);

        Assert.Equal(1, chanServices.RequestCount);
        Assert.Equal(1, booruServices.RequestCount);
        Assert.Equal(1, fixtureServices.RequestCount);
        Assert.Equal("4chan/g", chanServices.LastOperation?.ResourceId);
        Assert.Equal("danbooru/search", booruServices.LastOperation?.ResourceId);
        Assert.Equal("fixture/b/1", fixtureServices.LastOperation?.ResourceId);

        // Per-plugin source capabilities remain isolated: 4chan cannot invoke Danbooru or fixture sources.
        PluginWorkerException crossSource = await Assert.ThrowsAsync<PluginWorkerException>(
            () => chan.SearchBooruPostsAsync(new("danbooru", "cat", 1, 20), new("cross", 1)));
        Assert.Equal("capability", crossSource.Code);
    }

    [Fact]
    public async Task UnsharedFilterAndSingleSlotOptionsSpawnDedicatedProcesses()
    {
        using TempWorkspace workspace = new();
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;
        PluginWorkerLaunch launch = Launch(workspace.Path);
        RecordingServices services = new(_ => "{}");

        await using (PluginWorkerManager singlePerWorker = new(new() { MaximumSharedPluginsPerWorker = 1 }))
        {
            await using IPluginWorkerClient first = await singlePerWorker.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-ded"),
                ConfigFor("cfg-1", "4chan"), services, sharingGroup: "bundled-sources");
            await using IPluginWorkerClient second = await singlePerWorker.StartAsync(launch, ArtifactFromPath(fixtureDll, "fixture-ded"),
                ConfigFor("cfg-2", "fixture", "danbooru"), services, sharingGroup: "bundled-sources");
            Assert.NotEqual(first.Snapshot.ProcessId, second.Snapshot.ProcessId);
            Assert.Null(first.Snapshot.SharingGroup);
            Assert.Equal(1, first.Snapshot.SlotCapacity);
            Assert.Null(second.Snapshot.SharingGroup);
            Assert.Equal(1, second.Snapshot.SlotCapacity);
        }

        await using (PluginWorkerManager mixed = new(new() { MaximumSharedPluginsPerWorker = 8 }))
        {
            await using IPluginWorkerClient sharedSource = await mixed.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-shared"),
                ConfigFor("cfg-shared", "4chan"), services, sharingGroup: "bundled-sources");
            await using IPluginWorkerClient dedicatedFilter = await mixed.StartAsync(launch, ArtifactFromPath(fixtureDll, "fixture-filter"),
                ConfigFor("cfg-filter", "fixture", "danbooru"), services, filterWorker: true, sharingGroup: "bundled-sources");
            await using IPluginWorkerClient dedicatedLocal = await mixed.StartAsync(launch, ArtifactFromPath(fixtureDll, "fixture-local"),
                ConfigFor("cfg-local", "fixture", "danbooru"), services, sharingGroup: null);

            Assert.NotEqual(sharedSource.Snapshot.ProcessId, dedicatedFilter.Snapshot.ProcessId);
            Assert.NotEqual(sharedSource.Snapshot.ProcessId, dedicatedLocal.Snapshot.ProcessId);
            Assert.NotEqual(dedicatedFilter.Snapshot.ProcessId, dedicatedLocal.Snapshot.ProcessId);
            Assert.Equal("bundled-sources", sharedSource.Snapshot.SharingGroup);
            Assert.Equal(8, sharedSource.Snapshot.SlotCapacity);
            Assert.Null(dedicatedFilter.Snapshot.SharingGroup);
            Assert.Equal(1, dedicatedFilter.Snapshot.SlotCapacity);
            Assert.Null(dedicatedLocal.Snapshot.SharingGroup);
            Assert.Equal(1, dedicatedLocal.Snapshot.SlotCapacity);
        }
    }

    [Fact]
    public async Task CooperativeCancelAndSlotUnloadKeepSiblingAliveUntilLastSlotReleasesProcess()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new() { MaximumSharedPluginsPerWorker = 4 });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(_ => """[{"threads":[{"no":7}]}]""");
        RecordingServices fixtureServices = new(_ => "ok");

        await using IPluginWorkerClient first = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "fixture-cancel"),
            ConfigFor("cfg-fix", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient second = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-sibling"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");

        int sharedPid = Assert.IsType<int>(first.Snapshot.ProcessId);
        Assert.Equal(sharedPid, second.Snapshot.ProcessId);

        using (CancellationTokenSource cancelFirst = new(TimeSpan.FromMilliseconds(150)))
        {
            Task<ThreadReadResult> cancelled = first.ReadThreadAsync(new(new("fixture", "b", "cancel")), new("fixture/b/cancel", 1), cancelFirst.Token);
            CatalogSnapshot concurrent = Assert.IsType<CatalogSnapshot>(
                await second.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)));
            Assert.Equal("7", Assert.Single(concurrent.Snapshot.Threads).Id.ThreadId);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Deadline));
        }

        // Unloading the first plugin keeps the shared process alive for the remaining plugin.
        await first.DisposeAsync();
        Assert.Equal(sharedPid, second.Snapshot.ProcessId);
        Assert.Equal("7", Assert.Single(Assert.IsType<CatalogSnapshot>(
            await second.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 2))).Snapshot.Threads).Id.ThreadId);

        // Disposing the last slot terminates the shared worker process and removes its workspace.
        await second.DisposeAsync();
        await WaitExitedAsync(sharedPid);
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }

    [Fact]
    public async Task DisposingActiveSlotOnSharedHostCancelsCleanlyWithoutKillingSibling()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new() { MaximumSharedPluginsPerWorker = 4 });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        TaskCompletionSource enteredHttp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        BlockingServices fixtureServices = new(enteredHttp);
        RecordingServices chanServices = new(_ => """[{"threads":[{"no":7}]}]""");

        await using IPluginWorkerClient first = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "fixture-active-dispose"),
            ConfigFor("cfg-fix", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient second = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-active-dispose"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");

        int sharedPid = Assert.IsType<int>(first.Snapshot.ProcessId);
        Assert.Equal(sharedPid, second.Snapshot.ProcessId);

        Task<ThreadReadResult> activeCall = first.ReadThreadAsync(new(new("fixture", "b", "http")), new("fixture/b/http", 1));
        await enteredHttp.Task.WaitAsync(Deadline);

        // Disposing one plugin while it has an in-flight call must wait for its bounded
        // cancel handshake before detaching the slot, leaving the shared process and sibling intact.
        await first.DisposeAsync().AsTask().WaitAsync(Deadline);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activeCall.WaitAsync(Deadline));
        Assert.Equal("stopped", first.Snapshot.State);

        Assert.Equal(sharedPid, second.Snapshot.ProcessId);
        CatalogSnapshot catalog = Assert.IsType<CatalogSnapshot>(
            await second.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)).WaitAsync(Deadline));
        Assert.Equal("7", Assert.Single(catalog.Snapshot.Threads).Id.ThreadId);
        Assert.Equal(sharedPid, second.Snapshot.ProcessId);
    }

    [Fact]
    public async Task FailedAttachOnSharedHostLeavesSiblingAliveWithSingleActiveSlot()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new() { MaximumSharedPluginsPerWorker = 4 });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(_ => """[{"threads":[{"no":9}]}]""");
        RecordingServices fixtureServices = new(_ => "ok");

        await using IPluginWorkerClient first = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-attach-fail"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        int sharedPid = Assert.IsType<int>(first.Snapshot.ProcessId);

        PluginConfiguration invalidConfig = new("cfg-bad",
            new("1", [new SettingValue("unknown", SettingKind.Text, "x")]),
            new Dictionary<string, SettingsSnapshot>(StringComparer.Ordinal)
            {
                ["fixture"] = new("1", []),
                ["danbooru"] = new("1", [])
            });
        await Assert.ThrowsAsync<PluginWorkerException>(() => manager.StartAsync(launch,
            ArtifactFromPath(fixtureDll, "fixture-attach-fail"), invalidConfig, fixtureServices,
            sharingGroup: "bundled-sources").WaitAsync(Deadline));

        PluginWorkerResourceSample sample = manager.SampleDetailedResources();
        Assert.Equal(1, sample.LiveProcesses);
        Assert.Equal(1, sample.ActiveSlots);
        Assert.Equal(sharedPid, first.Snapshot.ProcessId);
        CatalogSnapshot catalog = Assert.IsType<CatalogSnapshot>(
            await first.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)).WaitAsync(Deadline));
        Assert.Equal("9", Assert.Single(catalog.Snapshot.Threads).Id.ThreadId);
        Assert.Equal(sharedPid, first.Snapshot.ProcessId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(33)]
    public async Task SharedPluginsPerWorkerRejectsOutOfRangeOptions(int sharedLimit)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await using PluginWorkerManager manager = new(new() { MaximumSharedPluginsPerWorker = sharedLimit });
        });
    }

    private static async Task WaitExitedAsync(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            await process.WaitForExitAsync().WaitAsync(Deadline);
        }
        catch (ArgumentException) { }
    }

    private sealed class TempWorkspace : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meowchan-shared-worker-" + Guid.NewGuid().ToString("N"));
        public TempWorkspace() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
            catch (IOException) { }
        }
    }

    private sealed class RecordingServices(Func<Uri, string> responder) : IPluginHostServices
    {
        private int _requests;
        public int RequestCount => Volatile.Read(ref _requests);
        public PluginOperationContext? LastOperation { get; private set; }

        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            LastOperation = operation;
            byte[] payload = Encoding.UTF8.GetBytes(responder(request.Url));
            return Task.FromResult<HostHttpResult>(new HostHttpResponse(200, request.Url,
                new Dictionary<string, string> { ["Content-Type"] = "application/json" }, payload));
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class BlockingServices(TaskCompletionSource entered) : IPluginHostServices
    {
        public async Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new UnreachableException();
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
