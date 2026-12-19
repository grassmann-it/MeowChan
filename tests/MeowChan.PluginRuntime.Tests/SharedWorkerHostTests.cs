using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginProtocol;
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
    public async Task DisposingSlotQueuedAtFrameWriterUnloadsItAndKeepsSiblingOnSameProcess()
    {
        using TempWorkspace workspace = new();
        TimeSpan grace = TimeSpan.FromSeconds(1);
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            MaximumSharedPluginsPerWorker = 2,
            CancellationGrace = grace,
            OperationTimeout = Deadline
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        PluginArtifact artifact = ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "fixture-queued-unload");
        PluginConfiguration configuration = ConfigFor("cfg-fixture", "fixture", "danbooru");
        RecordingServices services = new(_ => "sibling alive");

        await using IPluginWorkerClient first = await manager.StartAsync(launch, artifact, configuration, services, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient sibling = await manager.StartAsync(launch, artifact, configuration, services, sharingGroup: "bundled-sources");
        PluginWorkerIdentity releasedIdentity = first.Identity;
        int pid = Assert.IsType<int>(first.Snapshot.ProcessId);
        Assert.Equal(pid, sibling.Snapshot.ProcessId);
        WorkerConnection connection = Assert.IsType<WorkerConnection>(Assert.IsType<PluginWorkerClient>(first).CurrentConnection);
        SemaphoreSlim writer = GetFrameWriter(connection);

        Assert.True(await writer.WaitAsync(Deadline));
        Task disposal;
        int slotsWhileBlocked;
        long releasedAt;
        try
        {
            disposal = first.DisposeAsync().AsTask();
            // Keep the frame queued past the old unload deadline, not just briefly contended.
            await Task.WhenAny(disposal, Task.Delay(grace * 2));
            slotsWhileBlocked = manager.SampleDetailedResources().ActiveSlots;
        }
        finally
        {
            releasedAt = Stopwatch.GetTimestamp();
            writer.Release();
        }
        await disposal.WaitAsync(Deadline);
        PluginWorkerResourceSample sample = manager.SampleDetailedResources();
        if (sample.ActiveSlots != 1)
        {
            PluginWorkerSnapshot worker = connection.GetSlotSnapshot(sibling.Identity);
            Assert.Fail($"Expected 1 active slot after unload, got {sample.ActiveSlots} ({slotsWhileBlocked} while blocked). "
                + $"Writer released {Stopwatch.GetElapsedTime(releasedAt)} ago, reply grace {grace}, live processes {sample.LiveProcesses}, "
                + $"original PID {pid}, connection slots {connection.ActiveSlotCount}, sibling {worker.State}, "
                + $"failure {worker.FailureCode}: {worker.FailureMessage}.");
        }

        // A fresh describe with the old ID must succeed in this exact worker. Seeing one
        // slot in the host alone would also pass if the worker had leaked the original slot.
        using CancellationTokenSource timeout = new(Deadline);
        _ = await connection.AttachSlotAsync(releasedIdentity, artifact, new Dictionary<string, string>(),
            configuration, services, timeout.Token);
        await connection.DetachSlotAsync(releasedIdentity).WaitAsync(Deadline);
        Assert.Equal(2, slotsWhileBlocked);

        await using IPluginWorkerClient replacement = await manager.StartAsync(launch, artifact, configuration, services,
            cancellationToken: timeout.Token, sharingGroup: "bundled-sources");
        Assert.Equal(pid, replacement.Snapshot.ProcessId);
        Assert.Equal(2, manager.SampleDetailedResources().ActiveSlots);
        SdkThreadSnapshot thread = Assert.IsType<SdkThreadSnapshot>(await sibling.ReadThreadAsync(
            new(new("fixture", "b", "http")), new("fixture/b/http", 1), timeout.Token));
        Assert.Equal("sibling alive", Assert.Single(thread.Snapshot.Posts).Text);
        Assert.Equal(pid, sibling.Snapshot.ProcessId);
    }

    [Fact]
    public async Task CancellingRequestQueuedAtFrameWriterKeepsSiblingOnSameProcess()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumSharedPluginsPerWorker = 4,
            CancellationGrace = TimeSpan.FromSeconds(1)
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        RecordingServices fixtureServices = new(_ => "must not run");
        RecordingServices siblingServices = new(_ => """[{"threads":[{"no":11}]}]""");
        await using IPluginWorkerClient first = await manager.StartAsync(launch,
            ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "fixture-queued"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient sibling = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "fourchan-queued"),
            ConfigFor("cfg-chan", "4chan"), siblingServices, sharingGroup: "bundled-sources");

        int pid = Assert.IsType<int>(first.Snapshot.ProcessId);
        Assert.Equal(pid, sibling.Snapshot.ProcessId);
        WorkerConnection connection = Assert.IsType<WorkerConnection>(Assert.IsType<PluginWorkerClient>(first).CurrentConnection);
        Assert.Same(connection, Assert.IsType<PluginWorkerClient>(sibling).CurrentConnection);
        SemaphoreSlim writer = GetFrameWriter(connection);
        using CancellationTokenSource cancellation = new();

        Assert.True(await writer.WaitAsync(Deadline));
        try
        {
            // InvokeSlotAsync runs synchronously up to the occupied frame writer.
            Task<ThreadReadResult> call = connection.InvokeSlotAsync<ThreadReadRequest, ThreadReadResult>(first.Identity,
                "thread", new(new("fixture", "b", "http")), new("fixture/b/http", 1), Deadline, cancellation.Token);
            Assert.False(call.IsCompleted);
            await cancellation.CancelAsync();
            // A local cancellation must finish even while the writer is still held.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Deadline));
            Assert.True(connection.IsAlive);
        }
        finally { writer.Release(); }

        Assert.Equal(0, fixtureServices.RequestCount);
        CatalogSnapshot catalog = Assert.IsType<CatalogSnapshot>(
            await sibling.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)).WaitAsync(Deadline));
        Assert.Equal("11", Assert.Single(catalog.Snapshot.Threads).Id.ThreadId);
        Assert.Equal(pid, sibling.Snapshot.ProcessId);
    }

    [Fact]
    public async Task CancelAfterFailedDescribeRemovesSlotKeepsSiblingOnSameProcess()
    {
        using TempWorkspace workspace = new();
        using CancellationTokenSource timeout = new(Deadline);
        PluginWorkerLaunch launch = Launch(workspace.Path);
        ProcessStartInfo start = new(launch.ExecutablePath)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = workspace.Path
        };
        foreach (string argument in launch.Arguments) start.ArgumentList.Add(argument);
        PluginWorkerOptions options = new();
        WorkerConnection.ConfigureProcessEnvironment(start.Environment, options, options.MaximumTemporaryBytes, workspace.Path, describeOnly: false);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start worker.");
        using FrameCodec codec = new(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
        int pid = process.Id;
        try
        {
            WireEnvelope hello = Request("keep", "hello", new HelloRequest(ProtocolVersion.Operations));
            await codec.WriteAsync(hello, timeout.Token);
            Assert.Equal("response", (await ReadReply(hello)).Direction);

            var good = ArtifactFromPath(BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"),
                "MeowChan.Plugin.FourChan"), "build");
            WireEnvelope sibling = Request("keep", "describe", new InitializeRequest(good.AssemblyPath,
                new Dictionary<string, string>(), ConfigFor("cfg", "4chan"), true, good.AssemblySha256));
            await codec.WriteAsync(sibling, timeout.Token);
            Assert.Equal("response", (await ReadReply(sibling)).Direction);

            PluginConfiguration invalid = ConfigFor("cfg", "fixture", "danbooru") with
            {
                PluginSettings = new("1", [new SettingValue("unknown", SettingKind.Text, "x")])
            };
            var fixture = ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "build");
            WireEnvelope failed = Request("extra", "describe", new InitializeRequest(fixture.AssemblyPath,
                new Dictionary<string, string>(), invalid, true, fixture.AssemblySha256));
            await codec.WriteAsync(failed, timeout.Token);

            // The warning is written after slot removal and before error publication.
            // Don't consume the reply yet: the host can still send cancel in this state.
            string? line;
            do { line = await process.StandardError.ReadLineAsync(timeout.Token); }
            while (line is not null && !line.StartsWith("Warning: describe failed (", StringComparison.Ordinal));
            Assert.NotNull(line);
            await codec.WriteAsync(failed with { Direction = "cancel", Payload = WireJson.NullElement }, timeout.Token);
            Assert.Equal("error", (await ReadReply(failed)).Direction);

            WireEnvelope settings = Request("keep", "settings", new SettingsValidationRequest(SettingScope.Plugin, new("1", [])));
            await codec.WriteAsync(settings, timeout.Token);
            WireEnvelope response = await ReadReply(settings);
            Assert.Equal("response", response.Direction);
            Assert.Empty(WireJson.Read<IReadOnlyList<FieldValidationError>>(response.Payload));
            Assert.Equal(pid, process.Id);
            Assert.False(process.HasExited);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(Deadline);
        }

        static WireEnvelope Request<T>(string slot, string operation, T payload) =>
            new(ProtocolVersion.Major, "request", operation, Guid.NewGuid().ToString("N"), slot, "build", "cfg",
                null, null, null, null, null, WireJson.Element(payload));

        async Task<WireEnvelope> ReadReply(WireEnvelope request)
        {
            WireEnvelope response = Assert.IsType<WireEnvelope>(await codec.ReadAsync(timeout.Token));
            Assert.Equal(request.RequestId, response.RequestId);
            Assert.Equal(request.WorkerInstance, response.WorkerInstance);
            return response;
        }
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

    private static SemaphoreSlim GetFrameWriter(WorkerConnection connection)
    {
        FrameCodec codec = Assert.IsType<FrameCodec>(typeof(WorkerConnection).GetField("_codec", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(connection));
        return Assert.IsType<SemaphoreSlim>(typeof(FrameCodec).GetField("_writer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(codec));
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
