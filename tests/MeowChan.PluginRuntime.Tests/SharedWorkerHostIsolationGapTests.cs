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

public sealed class SharedWorkerHostIsolationGapTests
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
    public async Task SlotCapSpillsOverToSecondSharedProcessAndDistinctGroupsOrTestWorkersStayIsolated()
    {
        using TempWorkspace workspace = new();
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string danbooruDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "Danbooru"), "MeowChan.Plugin.Danbooru");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;
        RecordingServices services = new(_ => "{}");

        await using (PluginWorkerManager spillover = new(new()
        {
            MaximumProductionWorkers = 2,
            MaximumSharedPluginsPerWorker = 2,
            MaximumTestWorkers = 1
        }))
        {
            await using IPluginWorkerClient slot1 = await spillover.StartAsync(launch, ArtifactFromPath(fourChanDll, "spill-1"),
                ConfigFor("cfg-1", "4chan"), services, sharingGroup: "group-a");
            await using IPluginWorkerClient slot2 = await spillover.StartAsync(launch, ArtifactFromPath(danbooruDll, "spill-2"),
                ConfigFor("cfg-2", "danbooru", "aibooru"), services, sharingGroup: "group-a");
            await using IPluginWorkerClient slot3 = await spillover.StartAsync(launch, ArtifactFromPath(fixtureDll, "spill-3"),
                ConfigFor("cfg-3", "fixture", "danbooru"), services, sharingGroup: "group-a");
            await using IPluginWorkerClient slot4 = await spillover.StartAsync(launch, ArtifactFromPath(fourChanDll, "spill-4"),
                ConfigFor("cfg-4", "4chan"), services, sharingGroup: "group-a");
            await using IPluginWorkerClient testClient = await spillover.StartAsync(launch, ArtifactFromPath(fixtureDll, "spill-test"),
                ConfigFor("cfg-test", "fixture", "danbooru"), services, testWorker: true, sharingGroup: "group-a");

            int pidHost1 = Assert.IsType<int>(slot1.Snapshot.ProcessId);
            int pidHost2 = Assert.IsType<int>(slot3.Snapshot.ProcessId);
            int pidTest = Assert.IsType<int>(testClient.Snapshot.ProcessId);

            Assert.Equal(pidHost1, slot2.Snapshot.ProcessId);
            Assert.NotEqual(pidHost1, pidHost2);
            Assert.Equal(pidHost2, slot4.Snapshot.ProcessId);
            Assert.NotEqual(pidHost1, pidTest);
            Assert.NotEqual(pidHost2, pidTest);
        }

        await using (PluginWorkerManager groupIsolation = new(new()
        {
            MaximumProductionWorkers = 2,
            MaximumSharedPluginsPerWorker = 4
        }))
        {
            await using IPluginWorkerClient groupA = await groupIsolation.StartAsync(launch, ArtifactFromPath(fourChanDll, "grp-a"),
                ConfigFor("cfg-a", "4chan"), services, sharingGroup: "group-a");
            await using IPluginWorkerClient groupB = await groupIsolation.StartAsync(launch, ArtifactFromPath(fixtureDll, "grp-b"),
                ConfigFor("cfg-b", "fixture", "danbooru"), services, sharingGroup: "group-b");

            Assert.NotEqual(groupA.Snapshot.ProcessId, groupB.Snapshot.ProcessId);
        }
    }

    [Fact]
    public async Task SharedHostEnforcesPerSlotBooruEndpointBindingAndBlocksCrossSlotHostEscape()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            MaximumSharedPluginsPerWorker = 8
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(url => url.AbsoluteUri switch
        {
            "https://a.4cdn.org/g/catalog.json" => """[{"threads":[{"no":88}]}]""",
            _ => throw new InvalidOperationException("Unexpected 4chan request: " + url)
        });
        RecordingServices fixtureServices = new(url => url.AbsoluteUri switch
        {
            "https://booru.fixture.test/posts.json?tags=binding-check&page=1&limit=20" => "[]",
            _ => throw new InvalidOperationException("Unexpected fixture booru request: " + url)
        });

        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "bind-chan"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "bind-fixture"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");

        Assert.Equal(chan.Snapshot.ProcessId, fixture.Snapshot.ProcessId);

        // Fixture's binding-check attempts 6 mismatched HTTP calls (including cross-source "fixture" host) plus 1 valid call.
        Task<BooruSearchResult> bindingCheck = fixture.SearchBooruPostsAsync(new("danbooru", "binding-check", 1, 20), new("booru/bind", 1));
        Task<CatalogReadResult> siblingRead = chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 2));
        await Task.WhenAll(bindingCheck, siblingRead).WaitAsync(Deadline);

        Assert.IsType<BooruSearchSnapshot>(await bindingCheck);
        Assert.Equal("88", Assert.Single(Assert.IsType<CatalogSnapshot>(await siblingRead).Snapshot.Threads).Id.ThreadId);
        Assert.Equal(1, fixtureServices.RequestCount);
        Assert.Equal(1, chanServices.RequestCount);
    }

    [Fact]
    public async Task IdleSlotEvictionUnloadsOnlyEvictedSlotAndNextCallReattachesToLiveSharedProcess()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            MaximumSharedPluginsPerWorker = 4
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(_ => """[{"threads":[{"no":11}]}]""");
        RecordingServices fixtureServices = new(_ => "ok");

        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "evict-chan"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "evict-fixture"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");

        int sharedPid = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.Equal(sharedPid, fixture.Snapshot.ProcessId);
        string firstFixtureInstance = fixture.Identity.InstanceId;

        PluginWorkerClient internalFixture = Assert.IsType<PluginWorkerClient>(fixture);
        Assert.True(await internalFixture.EvictIfIdleAsync(TimeSpan.Zero).WaitAsync(Deadline));
        Assert.False(internalFixture.HasConnection);
        Assert.Equal("idle", internalFixture.Snapshot.State);

        // Sibling stays responsive on the exact same shared process PID.
        Assert.Equal(sharedPid, chan.Snapshot.ProcessId);
        CatalogSnapshot sibling = Assert.IsType<CatalogSnapshot>(
            await chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)).WaitAsync(Deadline));
        Assert.Equal("11", Assert.Single(sibling.Snapshot.Threads).Id.ThreadId);

        // Calling the evicted client re-attaches a fresh slot onto the still-live shared host process.
        SdkThreadSnapshot reattached = Assert.IsType<SdkThreadSnapshot>(
            await fixture.ReadThreadAsync(new(new("fixture", "b", "1")), new("fixture/b/1", 2)).WaitAsync(Deadline));
        Assert.Equal("post bytes", Assert.Single(reattached.Snapshot.Posts).Text);
        Assert.Equal(sharedPid, fixture.Snapshot.ProcessId);
        Assert.NotEqual(firstFixtureInstance, fixture.Identity.InstanceId);
    }

    [Fact]
    public async Task ReattachSelectsFreshHostWhenTheIdleSharedProcessExitsDuringVerification()
    {
        using TempWorkspace workspace = new();
        TaskCompletionSource verifying = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;
        PluginArtifact reattaching = ArtifactFromPath(fixtureDll, "reattach-exit");
        int pause = 0;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            MaximumSharedPluginsPerWorker = 2,
            MaximumAutomaticRestarts = 1
        })
        {
            PrepareArtifactForStartAsync = async (artifact, token) =>
            {
                if (artifact.ExecutionRevision == reattaching.ExecutionRevision && Interlocked.Exchange(ref pause, 0) == 1)
                {
                    verifying.TrySetResult();
                    await resume.Task.WaitAsync(token);
                }
                return artifact;
            }
        };
        PluginWorkerLaunch launch = Launch(workspace.Path);
        RecordingServices services = new(_ => "ok");
        PluginConfiguration configuration = ConfigFor("cfg-fixture", "fixture", "danbooru");
        await using IPluginWorkerClient sibling = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "reattach-sibling"),
            configuration, services, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient client = await manager.StartAsync(launch, reattaching,
            configuration, services, sharingGroup: "bundled-sources");
        WorkerConnection old = Assert.IsType<WorkerConnection>(Assert.IsType<PluginWorkerClient>(sibling).CurrentConnection);
        int oldPid = Assert.IsType<int>(sibling.Snapshot.ProcessId);
        Assert.Equal(oldPid, client.Snapshot.ProcessId);
        Assert.True(await Assert.IsType<PluginWorkerClient>(client).EvictIfIdleAsync(TimeSpan.Zero).WaitAsync(Deadline));

        using CancellationTokenSource deadline = new(Deadline);
        Volatile.Write(ref pause, 1);
        Task<ThreadReadResult> call = client.ReadThreadAsync(new(new("fixture", "b", "1")), new("fixture/b/1", 1), deadline.Token);
        try
        {
            await verifying.Task.WaitAsync(deadline.Token);
            using Process process = Process.GetProcessById(oldPid);
            process.Kill();
            Assert.Null(await old.Terminated.WaitAsync(deadline.Token));
        }
        finally { resume.TrySetResult(); }

        SdkThreadSnapshot reattached = Assert.IsType<SdkThreadSnapshot>(await call.WaitAsync(deadline.Token));
        Assert.Equal("post bytes", Assert.Single(reattached.Snapshot.Posts).Text);
        Assert.NotEqual(oldPid, client.Snapshot.ProcessId);
        Assert.Equal(0L, client.Snapshot.RecoveryCount);
        await WaitForRecoveryAsync(() => sibling.Snapshot is { State: "ready", RecoveryCount: 1 });
        Assert.Equal(client.Snapshot.ProcessId, sibling.Snapshot.ProcessId);
        Assert.False(sibling.Snapshot.IsCrashIsolated);
    }

    [Fact]
    public async Task SharedHostCrashRetiresDeadProcessAndSiblingRecoversOnFreshProcess()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 2,
            MaximumSharedPluginsPerWorker = 4,
            MaximumAutomaticRestarts = 2
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(_ => """[{"threads":[{"no":55}]}]""");
        RecordingServices fixtureServices = new(_ => "ok");

        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "crash-chan"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "crash-fixture"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");

        int pidBefore = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.Equal(pidBefore, fixture.Snapshot.ProcessId);

        await Assert.ThrowsAsync<PluginWorkerException>(
            () => fixture.ReadThreadAsync(new(new("fixture", "b", "crash")), new("fixture/b/crash", 1)).WaitAsync(Deadline));
        await WaitExitedAsync(pidBefore);

        // Sibling detects the dead shared host, retires it, and recovers on a fresh process.
        CatalogSnapshot recovered = Assert.IsType<CatalogSnapshot>(
            await chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 2)).WaitAsync(Deadline));
        Assert.Equal("55", Assert.Single(recovered.Snapshot.Threads).Id.ThreadId);
        int pidAfter = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.NotEqual(pidBefore, pidAfter);
    }

    [Fact]
    public async Task ReplyDecodeFailureIsAttributedToTheReplyingSlotNotTheWaitingSibling()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new() { MaximumAutomaticRestarts = 0 });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        BlockingServices chanServices = new();
        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(BuiltTestBinaries.LibraryOf(
            Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan"), "decode-chan"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch,
            ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "decode-fixture"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), new RecordingServices(_ => "ok"), sharingGroup: "bundled-sources");
        WorkerConnection connection = Assert.IsType<PluginWorkerClient>(fixture).CurrentConnection!;
        Assert.Same(connection, Assert.IsType<PluginWorkerClient>(chan).CurrentConnection);
        string replyingSlot = fixture.Identity.InstanceId;

        Task<CatalogReadResult> waiting = chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1));
        await chanServices.Started.Task.WaitAsync(Deadline);
        // The real worker sends a correlated thread result; deliberately require a
        // scalar on the host side to exercise the reply decoding failure.
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() =>
            connection.InvokeSlotAsync<ThreadReadRequest, int>(fixture.Identity, "thread", new(new("fixture", "b", "1")),
                new("fixture/b/1", 1), Deadline, CancellationToken.None).WaitAsync(Deadline));
        Assert.Equal("protocol", failure.Code);
        await Assert.ThrowsAsync<PluginWorkerException>(() => waiting.WaitAsync(Deadline));
        Assert.Equal(replyingSlot, await connection.Terminated.WaitAsync(Deadline));
    }

    [Fact]
    public async Task RepeatedAttributedCrashesQuarantineOnlyTheCulpritForTheSession()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 2,
            MaximumAutomaticRestarts = 2
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        PluginArtifact chanArtifact = ArtifactFromPath(BuiltTestBinaries.LibraryOf(
            Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan"), "quarantine-chan");
        PluginArtifact fixtureArtifact = ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "quarantine-fixture");
        RecordingServices chanServices = new(_ => """[{"threads":[{"no":55}]}]""");
        RecordingServices fixtureServices = new(_ => "ok");
        const string group = "bundled-sources";

        await using IPluginWorkerClient chan = await manager.StartAsync(launch, chanArtifact,
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: group);
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, fixtureArtifact,
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: group);
        int originalPid = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.Equal(originalPid, fixture.Snapshot.ProcessId);

        Task CrashAsync(long generation) => Assert.ThrowsAsync<PluginWorkerException>(
            () => fixture.ReadThreadAsync(new(new("fixture", "b", "crash")), new("fixture/b/crash", generation)).WaitAsync(Deadline));

        await CrashAsync(1);
        await WaitForRecoveryAsync(() => chan.Snapshot is { State: "ready", RecoveryCount: 1 }
            && fixture.Snapshot is { State: "ready", RecoveryCount: 1 });
        Assert.NotEqual(originalPid, chan.Snapshot.ProcessId);
        Assert.Equal(chan.Snapshot.ProcessId, fixture.Snapshot.ProcessId);
        Assert.False(fixture.Snapshot.IsCrashIsolated);

        await CrashAsync(2);
        await WaitForRecoveryAsync(() => chan.Snapshot is { State: "ready", RecoveryCount: 2 }
            && fixture.Snapshot is { State: "ready", RecoveryCount: 2 });
        Assert.True(fixture.Snapshot.IsCrashIsolated);
        Assert.Null(fixture.Snapshot.SharingGroup);
        Assert.False(chan.Snapshot.IsCrashIsolated);
        Assert.Equal(group, chan.Snapshot.SharingGroup);
        int siblingPid = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.NotEqual(siblingPid, fixture.Snapshot.ProcessId);

        await CrashAsync(3);
        await WaitForRecoveryAsync(() => fixture.Snapshot.State == "intervention-required");
        Assert.Equal(siblingPid, chan.Snapshot.ProcessId);
        CatalogSnapshot sibling = Assert.IsType<CatalogSnapshot>(
            await chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)).WaitAsync(Deadline));
        Assert.Equal("55", Assert.Single(sibling.Snapshot.Threads).Id.ThreadId);

        await fixture.DisposeAsync();
        await using IPluginWorkerClient reenabled = await manager.StartAsync(launch, fixtureArtifact,
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: group);
        Assert.True(reenabled.Snapshot.IsCrashIsolated);
        Assert.Equal(siblingPid, chan.Snapshot.ProcessId);
        Assert.NotEqual(siblingPid, reenabled.Snapshot.ProcessId);
    }

    [Fact]
    public async Task QuarantineIsVisibleWhenTheSameCrashExhaustsTheRestartBudget()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumAutomaticRestarts = 1,
            SharedCrashIsolationThreshold = 2
        });
        const string group = "bundled-sources";
        await using IPluginWorkerClient fixture = await manager.StartAsync(Launch(workspace.Path),
            ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "paused-quarantine"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), new RecordingServices(_ => "ok"), sharingGroup: group);
        PluginWorkerClient client = Assert.IsType<PluginWorkerClient>(fixture);

        Task CrashAsync(long generation) => Assert.ThrowsAsync<PluginWorkerException>(
            () => fixture.ReadThreadAsync(new(new("fixture", "b", "crash")), new("fixture/b/crash", generation)).WaitAsync(Deadline));

        Assert.Equal(group, fixture.Snapshot.SharingGroup);
        await CrashAsync(1);
        await WaitForRecoveryAsync(() => fixture.Snapshot is { State: "ready", RecoveryCount: 1 });
        Assert.False(fixture.Snapshot.IsCrashIsolated);
        await CrashAsync(2);
        await WaitForRecoveryAsync(() => fixture.Snapshot.State == "intervention-required");
        Assert.True(fixture.Snapshot.IsCrashIsolated);
        Assert.Null(fixture.Snapshot.ProcessId);
        Assert.Equal(1L, fixture.Snapshot.RecoveryCount);

        DateTimeOffset lastUsed = client.LastUsed;
        await WaitForRecoveryAsync(() => DateTimeOffset.UtcNow > lastUsed);
        await fixture.RetryAsync().WaitAsync(Deadline);
        Assert.True(fixture.Snapshot.IsCrashIsolated);
        Assert.Null(fixture.Snapshot.SharingGroup);
        Assert.NotNull(fixture.Snapshot.ProcessId);
        Assert.True(client.LastUsed > lastUsed, "Explicit retry must renew the idle interval without a foreground call.");
    }

    [Fact]
    public async Task IsolatedBackgroundRestartDoesNotEvictRecoveredSiblingAtProcessLimitOne()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            MaximumAutomaticRestarts = 2
        });
        const string group = "bundled-sources";
        PluginWorkerLaunch launch = Launch(workspace.Path);
        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(BuiltTestBinaries.LibraryOf(
            Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan"), "capacity-chan"),
            ConfigFor("cfg-chan", "4chan"), new RecordingServices(_ => """[{"threads":[{"no":55}]}]"""), sharingGroup: group);
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch,
            ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "capacity-fixture"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), new RecordingServices(_ => "ok"), sharingGroup: group);
        Assert.Equal(chan.Snapshot.ProcessId, fixture.Snapshot.ProcessId);

        Task CrashAsync(long generation) => Assert.ThrowsAsync<PluginWorkerException>(
            () => fixture.ReadThreadAsync(new(new("fixture", "b", "crash")), new("fixture/b/crash", generation)).WaitAsync(Deadline));

        await CrashAsync(1);
        await WaitForRecoveryAsync(() => chan.Snapshot is { State: "ready", RecoveryCount: 1 }
            && fixture.Snapshot is { State: "ready", RecoveryCount: 1 });
        Assert.Equal(chan.Snapshot.ProcessId, fixture.Snapshot.ProcessId);

        // Reset only the healthy slot's backoff (1s versus the culprit's 5s).
        await chan.RetryAsync().WaitAsync(Deadline);
        Assert.Equal(chan.Snapshot.ProcessId, fixture.Snapshot.ProcessId);
        await CrashAsync(2);
        await WaitForRecoveryAsync(() => fixture.Snapshot.State == "restart-delay");
        Assert.True(fixture.Snapshot.IsCrashIsolated);
        Assert.Null(fixture.Snapshot.ProcessId);
        await WaitForRecoveryAsync(() => chan.Snapshot is { State: "ready", RecoveryCount: 2 });
        int siblingPid = Assert.IsType<int>(chan.Snapshot.ProcessId);
        await WaitForRecoveryAsync(() => fixture.Snapshot is { IsCrashIsolated: true, State: "ready" or "unavailable" });
        Assert.Equal("unavailable", fixture.Snapshot.State);
        Assert.Null(fixture.Snapshot.ProcessId);
        Assert.Equal(1L, fixture.Snapshot.RecoveryCount);
        Assert.Equal(siblingPid, chan.Snapshot.ProcessId);
        CatalogSnapshot sibling = Assert.IsType<CatalogSnapshot>(
            await chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 1)).WaitAsync(Deadline));
        Assert.Equal("55", Assert.Single(sibling.Snapshot.Threads).Id.ThreadId);
        Assert.Equal(siblingPid, chan.Snapshot.ProcessId);
    }

    [Fact]
    public async Task RepeatedIdleSharedExitsDoNotQuarantineEitherPlugin()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new();
        PluginWorkerLaunch launch = Launch(workspace.Path);
        PluginArtifact chanArtifact = ArtifactFromPath(BuiltTestBinaries.LibraryOf(
            Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan"), "idle-chan");
        PluginArtifact fixtureArtifact = ArtifactFromPath(typeof(FixturePlugin).Assembly.Location, "idle-fixture");
        RecordingServices services = new(_ => "ok");
        await using IPluginWorkerClient chan = await manager.StartAsync(launch, chanArtifact,
            ConfigFor("cfg-chan", "4chan"), services, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, fixtureArtifact,
            ConfigFor("cfg-fixture", "fixture", "danbooru"), services, sharingGroup: "bundled-sources");
        for (long recovery = 1; recovery <= 2; recovery++)
        {
            int pid = Assert.IsType<int>(chan.Snapshot.ProcessId);
            Assert.Equal(pid, fixture.Snapshot.ProcessId);
            using Process process = Process.GetProcessById(pid);
            process.Kill();
            await WaitForRecoveryAsync(() => chan.Snapshot.State == "ready" && chan.Snapshot.RecoveryCount == recovery
                && fixture.Snapshot.State == "ready" && fixture.Snapshot.RecoveryCount == recovery);
            Assert.NotEqual(pid, chan.Snapshot.ProcessId);
            Assert.Equal(chan.Snapshot.ProcessId, fixture.Snapshot.ProcessId);
            Assert.False(chan.Snapshot.IsCrashIsolated);
            Assert.False(fixture.Snapshot.IsCrashIsolated);
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public async Task SharedCrashIsolationThresholdEnforcesItsBounds(int threshold, bool valid)
    {
        PluginWorkerOptions options = new() { SharedCrashIsolationThreshold = threshold };
        if (!valid)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                await using PluginWorkerManager invalid = new(options);
            });
            return;
        }
        await using PluginWorkerManager manager = new(options);
    }

    private static async Task WaitForRecoveryAsync(Func<bool> ready)
    {
        using CancellationTokenSource deadline = new(Deadline);
        while (!ready()) await Task.Delay(25, deadline.Token);
    }

    [Fact]
    public async Task UncooperativeHangKillsSharedProcessPastGraceAndSiblingRecoversOnFreshProcess()
    {
        using TempWorkspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 2,
            MaximumSharedPluginsPerWorker = 4,
            CancellationGrace = TimeSpan.FromMilliseconds(200)
        });
        PluginWorkerLaunch launch = Launch(workspace.Path);
        string fourChanDll = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "FourChan"), "MeowChan.Plugin.FourChan");
        string fixtureDll = typeof(FixturePlugin).Assembly.Location;

        RecordingServices chanServices = new(_ => """[{"threads":[{"no":77}]}]""");
        RecordingServices fixtureServices = new(_ => "ok");

        await using IPluginWorkerClient chan = await manager.StartAsync(launch, ArtifactFromPath(fourChanDll, "hang-chan"),
            ConfigFor("cfg-chan", "4chan"), chanServices, sharingGroup: "bundled-sources");
        await using IPluginWorkerClient fixture = await manager.StartAsync(launch, ArtifactFromPath(fixtureDll, "hang-fixture"),
            ConfigFor("cfg-fixture", "fixture", "danbooru"), fixtureServices, sharingGroup: "bundled-sources");

        int pidBefore = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.Equal(pidBefore, fixture.Snapshot.ProcessId);
        WorkerConnection connection = Assert.IsType<PluginWorkerClient>(fixture).CurrentConnection!;

        using (CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(150)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => fixture.ReadThreadAsync(new(new("fixture", "b", "hang")), new("fixture/b/hang", 1), cancel.Token).WaitAsync(Deadline));
        }
        await WaitExitedAsync(pidBefore);
        Assert.Null(await connection.Terminated.WaitAsync(Deadline));

        CatalogSnapshot recovered = Assert.IsType<CatalogSnapshot>(
            await chan.ReadCatalogAsync(new(new("4chan", "g")), new("4chan/g", 2)).WaitAsync(Deadline));
        Assert.Equal("77", Assert.Single(recovered.Snapshot.Threads).Id.ThreadId);
        int pidAfter = Assert.IsType<int>(chan.Snapshot.ProcessId);
        Assert.NotEqual(pidBefore, pidAfter);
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
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meowchan-shared-isolation-" + Guid.NewGuid().ToString("N"));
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

        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            byte[] payload = Encoding.UTF8.GetBytes(responder(request.Url));
            return Task.FromResult<HostHttpResult>(new HostHttpResponse(200, request.Url,
                new Dictionary<string, string> { ["Content-Type"] = "application/json" }, payload));
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class BlockingServices : IPluginHostServices
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new UnreachableException();
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
