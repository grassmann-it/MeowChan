using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;
using MeowChan.Http;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginRuntime.Fixture;
using MeowChan.PluginSdk;
using MeowChan.TestSupport;
using SdkThreadSnapshot = MeowChan.PluginSdk.ThreadSnapshot;

namespace MeowChan.PluginRuntime.Tests;

public sealed class RuntimeProcessTests
{
    private static string Root
    {
        get
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "MeowChan.sln"))) directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("Repository fixture root missing.");
        }
    }
    private static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "/usr/share/dotnet/dotnet";
    private static PluginConfiguration Configuration => new("config1", new("1", []), new Dictionary<string, SettingsSnapshot> { ["fixture"] = new("1", []), ["danbooru"] = new("1", []) });
    private static PluginOperationContext Operation => new("fixture/b/1", 7);
    private static ThreadReadRequest Thread(string id = "1") => new(new("fixture", "b", id));
    private static PluginArtifact Artifact(IReadOnlyList<PluginArtifactResource>? resources = null, string? root = null)
    {
        string path = typeof(FixturePlugin).Assembly.Location;
        return new("compile1", "build1", path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "sdk1", "compiler1", resources ?? [], root);
    }
    private static PluginArtifact ArtifactWithChild()
    {
        string child = BuiltTestBinaries.AssemblyOf(Path.Combine("tests", "MeowChan.PluginRuntime.Fixture"));
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(child)));
        return Artifact([new("fixture-child", Path.GetFileName(child), hash)], Path.GetDirectoryName(child));
    }
    private static PluginWorkerLaunch Launch(string workspace, string? fault = null)
    {
        string worker = BuiltTestBinaries.WorkerAssembly();
        string fixture = BuiltTestBinaries.AssemblyOf(Path.Combine("tests", "MeowChan.PluginRuntime.Fixture"));
        return new(Dotnet, fault == null ? [worker] : [fixture, fault], workspace);
    }
    [Fact]
    public async Task RealWorkerDescribesReadsSourceAndUsesDuplexHostServices()
    {
        using Workspace workspace = new();
        await using PluginWorkerManager manager = new();
        Services services = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, services);
        Assert.Equal("fixture", worker.Description.PluginId);
        SdkThreadSnapshot snapshot = Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("http"), Operation));
        Assert.Equal("host response", snapshot.Snapshot.Posts.Single().Text);
        Assert.Equal(Operation, services.Observed);
        CatalogSnapshot catalog = Assert.IsType<CatalogSnapshot>(await worker.ReadCatalogAsync(new(new("fixture", "b")), Operation));
        Assert.Single(catalog.Snapshot.Threads);
        Assert.Empty(await worker.ValidateSettingsAsync(new(SettingScope.Plugin, new("1", []))));
    }
    [Fact]
    public async Task CredentialsInTheParentEnvironmentStayOutOfDescribeTestAndProductionWorkers()
    {
        const string canary = "MC-worker-environment+/%";
        string? previous = Environment.GetEnvironmentVariable(FixturePlugin.EnvironmentProbeVariable);
        Environment.SetEnvironmentVariable(FixturePlugin.EnvironmentProbeVariable, canary);
        try
        {
            using Workspace workspace = new();
            await using PluginWorkerManager manager = new();
            PluginWorkerLaunch launch = Launch(workspace.Path);
            PluginArtifact artifact = Artifact();
            Assert.Equal("Worker environment is clean", (await manager.DescribeAsync(launch, artifact)).Description);
            foreach (bool testWorker in new[] { true, false })
            {
                await using IPluginWorkerClient worker = await manager.StartAsync(launch, artifact,
                    Configuration, new Services(), testWorker: testWorker);
                Assert.Equal("Worker environment is clean", worker.Description.Description);
                var result = Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("worker-environment"), Operation));
                Assert.Equal("Worker environment is clean", Assert.Single(result.Snapshot.Posts).Text);
                Assert.All(worker.Snapshot.Logs, line => Assert.DoesNotContain(canary, line, StringComparison.Ordinal));
            }
        }
        finally { Environment.SetEnvironmentVariable(FixturePlugin.EnvironmentProbeVariable, previous); }
    }

    [Fact]
    public async Task BooruSearchRoundTripsThroughRealWorkerAndReturnsValidatedPage()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        BooruSearchSnapshot snapshot = Assert.IsType<BooruSearchSnapshot>(await worker.SearchBooruPostsAsync(new("danbooru", "blue_sky rating:general", 1, 20), Operation));
        Assert.Equal("blue_sky rating:general", snapshot.Page.Query); Assert.False(snapshot.Page.IsEnd);
        Assert.Equal(["101", "102"], snapshot.Page.Posts.Select(post => post.Id.PostId));
        Assert.All(snapshot.Page.Posts, post => Assert.Equal("danbooru", post.Id.SourceId));
        Assert.Equal([BooruMediaRole.Original, BooruMediaRole.Preview], snapshot.Page.Posts[0].Media!.Select(media => media.Role));
        Assert.Equal(4, snapshot.Page.Posts[0].Media![0].ExpectedSize);
        Assert.Single(Assert.IsType<BooruSearchSnapshot>(await worker.SearchBooruPostsAsync(new("danbooru", "q", 2, 1), Operation)).Page.Posts);
        Assert.True(Assert.IsType<BooruSearchSnapshot>(await worker.SearchBooruPostsAsync(new("danbooru", "empty", 3, 10), Operation)).Page.IsEnd);
        Assert.IsType<BooruSearchDeferred>(await worker.SearchBooruPostsAsync(new("danbooru", "deferred", 1, 10), Operation));
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation));
    }
    [Fact]
    public async Task BooruPostReadRoundTripsAndNotFoundIsExplicit()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        BooruPostSnapshot snapshot = Assert.IsType<BooruPostSnapshot>(await worker.ReadBooruPostAsync(new(new("danbooru", "42")), Operation));
        Assert.Equal(new BooruPostId("danbooru", "42"), snapshot.Post.Id);
        Assert.Equal("fixture_tag", Assert.Single(snapshot.Post.Tags!).Name);
        BooruPostNotFound missing = Assert.IsType<BooruPostNotFound>(await worker.ReadBooruPostAsync(new(new("danbooru", "missing")), Operation));
        Assert.Equal(404, missing.HttpStatusCode);
    }
    [Fact]
    public async Task BooruResultsFromAnotherSourceAreRejectedByTheHostClient()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        PluginWorkerException search = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.SearchBooruPostsAsync(new("danbooru", "foreign", 1, 10), Operation));
        Assert.Equal("validation", search.Code); Assert.DoesNotContain("foreign", search.Message);
        PluginWorkerException post = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadBooruPostAsync(new(new("danbooru", "foreign")), Operation));
        Assert.Equal("validation", post.Code);
        Assert.IsType<BooruSearchSnapshot>(await worker.SearchBooruPostsAsync(new("danbooru", "q", 1, 10), Operation));
    }
    [Fact]
    public async Task BooruCallsOnASourceWithoutPostSearchAreRefusedBeforeAnyWorkerCall()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        string instance = worker.Identity.InstanceId;
        PluginWorkerException search = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.SearchBooruPostsAsync(new("fixture", "q", 1, 10), Operation));
        Assert.Equal("capability", search.Code);
        PluginWorkerException post = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadBooruPostAsync(new(new("fixture", "1")), Operation));
        Assert.Equal("capability", post.Code);
        Assert.Equal("capability", (await Assert.ThrowsAsync<PluginWorkerException>(() => worker.SearchBooruPostsAsync(new("undeclared", "q", 1, 10), Operation))).Code);
        // An invalid request never reaches the worker either.
        Assert.Equal("validation", (await Assert.ThrowsAsync<PluginWorkerException>(() => worker.SearchBooruPostsAsync(new("danbooru", "q", 0, 10), Operation))).Code);
        Assert.Equal("validation", (await Assert.ThrowsAsync<PluginWorkerException>(() => worker.SearchBooruPostsAsync(new("danbooru", "a\u0001b", 1, 10), Operation))).Code);
        Assert.Equal(instance, worker.Identity.InstanceId); Assert.Equal("ready", worker.Snapshot.State);
        Assert.Single(Assert.IsType<CatalogSnapshot>(await worker.ReadCatalogAsync(new(new("fixture", "b")), Operation)).Snapshot.Threads);
    }
    [Fact]
    public async Task DescribeRequiresNoConfiguredSourceAndNoHostServices()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        PluginDescription description = await manager.DescribeAsync(Launch(workspace.Path), Artifact());
        Assert.Equal("fixture", description.PluginId); Assert.Empty(Directory.GetDirectories(workspace.Path));
    }
    [Fact]
    public async Task FilterReadsExactBytesWithMatchingRevisionsAndRejectsRevokedGrant()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(); Services services = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, services);
        ImageFilterRequest request = new("bytes", new(new(new("fixture", "b", "1"), "media"), "1", 0, new("https://fixture.test/a.png"), MimeType: "image/png"),
            "input1", "media1", "asset1", 4, Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3, 4 })), "rule1", new("1", []), "build1", "config1", "grant1");
        PluginOperationContext operation = new("fixture/b/1", 7, "rule1", "grant1");
        Assert.Equal(ImageFilterOutcome.Match, (await worker.EvaluateAsync(request, operation)).Outcome);
        PluginWorkerException exception = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.EvaluateAsync(request, operation with { GrantRevision = "grant2" }));
        Assert.Equal("revision", exception.Code);
        Assert.Equal(1, services.ImageReads);
    }
    [Theory]
    [InlineData("oversize")][InlineData("json")][InlineData("closed")][InlineData("version")]
    public async Task InvalidChildProtocolFailsAndCleansOwnedWorkspace(string mode)
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await Assert.ThrowsAnyAsync<Exception>(() => manager.StartAsync(Launch(workspace.Path, mode), Artifact(), Configuration, new Services()));
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }
    [Fact]
    public async Task GenerationMismatchCannotBecomeThreadEnd()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path, "generation"), Artifact(), Configuration, new Services());
        PluginWorkerException exception = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread(), Operation));
        Assert.Equal("protocol", exception.Code);
    }
    [Fact]
    public async Task CancelCooperativeCallRejectsResultAndKeepsWorker()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        string instance = worker.Identity.InstanceId;
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.ReadThreadAsync(Thread("cancel"), Operation, cancellation.Token));
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation with { Generation = 8 }));
        Assert.Equal(instance, worker.Identity.InstanceId);
    }
    [Fact]
    public async Task UncooperativeTimeoutKillsProcessAndExplicitRetryUsesNewInstance()
    {
        using Workspace workspace = new();
        // The operation deadline is shared by the hanging call and the first call on the replacement
        // process. A fresh worker pays cold start (JIT, pipes, process-tree setup), which on Windows
        // CI can exceed a 200 ms deadline. Keep a short deadline with startup headroom;
        // the elapsed assertion also bounds process cleanup, allowing for runner scheduling.
        TimeSpan operationTimeout = TimeSpan.FromSeconds(2), grace = TimeSpan.FromMilliseconds(100);
        await using PluginWorkerManager manager = new(new() { OperationTimeout = operationTimeout, CancellationGrace = grace });
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        int pid = worker.Snapshot.ProcessId!.Value; string instance = worker.Identity.InstanceId;
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        PluginWorkerException exception = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("hang"), Operation));
        clock.Stop();
        Assert.Equal("timeout", exception.Code);
        Assert.InRange(clock.Elapsed, operationTimeout - TimeSpan.FromMilliseconds(50), operationTimeout + grace + TimeSpan.FromSeconds(8));
        await WaitExited(pid);
        await worker.RetryAsync();
        Assert.NotEqual(instance, worker.Identity.InstanceId);
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation));
    }
    [Fact]
    public async Task WorkerCrashAndWrongSourceDataCannotBecomeNotFound()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        PluginWorkerException invalid = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("wrong"), Operation));
        Assert.Equal("validation", invalid.Code);
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation));
    }
    [Fact]
    public async Task StdoutIsPrivateAndLogsStayWithinConfiguredRing()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(new() { MaximumLogBytes = 4096 });
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("stdout"), Operation));
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("logs"), Operation));
        Assert.InRange(worker.Snapshot.Logs.Sum(line => System.Text.Encoding.UTF8.GetByteCount(line)), 1, 4096);
    }
    [Fact]
    public async Task ResourcesAreHashCheckedAndConfinedToBundle()
    {
        using Workspace workspace = new(); string data = Path.Combine(workspace.Path, "data.txt"); await File.WriteAllTextAsync(data, "verified resource");
        PluginArtifactResource resource = new("fixture-data", "data.txt", Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(data))));
        await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact([resource], workspace.Path), Configuration, new Services());
        Assert.Equal("verified resource", Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("resource"), Operation)).Snapshot.Posts.Single().Text);
        await Assert.ThrowsAsync<PluginWorkerException>(() => manager.StartAsync(Launch(workspace.Path), Artifact([resource with { RelativePath = "../escape" }], workspace.Path), Configuration, new Services()));
        await File.WriteAllTextAsync(data, "changed");
        await Assert.ThrowsAsync<PluginWorkerException>(() => manager.StartAsync(Launch(workspace.Path), Artifact([resource], workspace.Path), Configuration, new Services()));
    }
    [Fact]
    public async Task IdleWorkerEvictsForAnotherSourceAndProcessCountStaysBounded()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(new() { MaximumProductionWorkers = 1 });
        await using IPluginWorkerClient first = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        int firstPid = first.Snapshot.ProcessId!.Value;
        await using IPluginWorkerClient second = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        await WaitExited(firstPid);
        Assert.Equal("idle", first.Snapshot.State);
        Assert.IsType<SdkThreadSnapshot>(await second.ReadThreadAsync(Thread(), Operation));
        Assert.IsType<SdkThreadSnapshot>(await first.ReadThreadAsync(Thread(), Operation));
        Assert.Single(manager.GetSnapshots(), snapshot => snapshot.ProcessId != null);
    }
    [Fact]
    public async Task TemporaryWorkspaceLimitKillsWorkerAndShutdownRemovesItsFiles()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(new() { MaximumTemporaryBytes = 1024 * 1024 });
        await using (IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services()))
        {
            PluginWorkerException exception = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("temp"), Operation));
            Assert.Equal("temporary-limit", exception.Code);
            Assert.Equal(0, manager.GetTemporaryBytes());
            Assert.Empty(Directory.GetDirectories(workspace.Path));
        }
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }
    [Fact]
    public async Task ShortCallsAccountForLeftoverFilesAndEnforceWorkspaceQuota()
    {
        using Workspace workspace = new();
        await using PluginWorkerManager manager = new(new()
        {
            MaximumTemporaryBytes = 512 * 1024,
            WorkspaceByteQuota = 256 * 1024
        });
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());

        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("temp-short-102400"), Operation));
        Assert.Equal(102400, manager.GetTemporaryBytes());
        Assert.Equal(102400, manager.TemporaryBudget.ObservedWorkerBytes);
        Assert.Equal("ready", worker.Snapshot.State);

        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("temp-short-102400"), Operation));
        Assert.Equal(204800, manager.GetTemporaryBytes());
        Assert.Equal(204800, manager.TemporaryBudget.ObservedWorkerBytes);
        Assert.Equal("ready", worker.Snapshot.State);

        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(
            () => worker.ReadThreadAsync(Thread("temp-short-102400"), Operation));
        Assert.Equal("temporary-limit", failure.Code);
        Assert.Equal(0, manager.GetTemporaryBytes());
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }
    [Fact]
    public async Task ShortCallExceedingSharedBudgetWithExternalBytesKillsWorker()
    {
        using Workspace workspace = new();
        long externalTemporaryBytes = 0;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumTemporaryBytes = 256 * 1024,
            WorkspaceByteQuota = 192 * 1024,
            ExternalTemporaryBytes = () => Interlocked.Read(ref externalTemporaryBytes)
        });
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.Equal(0, manager.GetTemporaryBytes());

        Interlocked.Exchange(ref externalTemporaryBytes, 200 * 1024);
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(
            () => worker.ReadThreadAsync(Thread("temp-short-65536"), Operation));
        Assert.Equal("temporary-limit", failure.Code);
        Assert.Equal(0, manager.GetTemporaryBytes());
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdleWorkerAndChildWritesAreAccountedAndEnforceQuotaWithoutAnotherCall(bool childProcess)
    {
        using Workspace workspace = new();
        TaskCompletionSource<(long Total, long Observed)> overflowAccounting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PluginWorkerManager? accounting = null;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumTemporaryBytes = 512 * 1024,
            WorkspaceByteQuota = 256 * 1024,
            MaximumAutomaticRestarts = 0,
            ExternalTemporaryBytes = () =>
            {
                if (accounting is { } owner)
                {
                    long total = owner.GetTemporaryBytes();
                    if (total > 256 * 1024) overflowAccounting.TrySetResult((total, owner.TemporaryBudget.ObservedWorkerBytes));
                }
                return 0;
            }
        });
        accounting = manager;
        await using (IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path),
            childProcess ? ArtifactWithChild() : Artifact(), Configuration, new Services()))
        {
            int workerPid = worker.Snapshot.ProcessId!.Value;
            string smallId = childProcess ? "spawn-temp-65536-gate1" : "temp-idle-worker-65536-gate1";
            SdkThreadSnapshot small = Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(smallId), Operation));
            int? smallChildPid = childProcess ? int.Parse(small.Snapshot.Posts.Single().Text!, System.Globalization.CultureInfo.InvariantCulture) : null;
            Assert.Equal(0, manager.GetTemporaryBytes());
            Assert.Equal("ready", worker.Snapshot.State);

            await File.WriteAllTextAsync(Path.Combine(workspace.Path, "gate1.go"), "");
            await WaitUntilAsync(() => manager.GetTemporaryBytes() == 65536, HangGuard);
            Assert.Equal(65536, manager.TemporaryBudget.ObservedWorkerBytes);
            Assert.Equal("ready", worker.Snapshot.State);

            string overflowId = childProcess ? "spawn-temp-262144-gate2" : "temp-idle-worker-262144-gate2";
            SdkThreadSnapshot overflow = Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(overflowId), Operation));
            int? overflowChildPid = childProcess ? int.Parse(overflow.Snapshot.Posts.Single().Text!, System.Globalization.CultureInfo.InvariantCulture) : null;
            Assert.Equal(65536, manager.GetTemporaryBytes());
            Assert.Equal("ready", worker.Snapshot.State);

            await File.WriteAllTextAsync(Path.Combine(workspace.Path, "gate2.go"), "");
            var charged = await overflowAccounting.Task.WaitAsync(HangGuard);
            Assert.True(charged.Total > 256 * 1024);
            Assert.True(charged.Observed > 256 * 1024);
            await WaitExited(workerPid);
            if (smallChildPid is int firstChild) await WaitExited(firstChild);
            if (overflowChildPid is int secondChild) await WaitExited(secondChild);
            await WaitUntilAsync(() => worker.Snapshot is { State: "intervention-required", FailureCode: "temporary-limit" }, HangGuard);
        }
        Assert.Equal(0, manager.GetTemporaryBytes());
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }
    [Fact]
    public async Task CooldownReturnsDeferredWithoutHoldingOtherWorkerAdmission()
    {
        using Workspace workspace = new();
        await using PluginWorkerManager manager = new(new() { MaximumConcurrentCalls = 1 });
        using StaticHandler handler = new();
        using HttpClient transport = new(handler, disposeHandler: false);
        using PluginHostHttp http = new(transport, new RequestPolicyState(), new FixturePlugin().Describe().Sources);
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(http));
        ThreadDeferred deferred = Assert.IsType<ThreadDeferred>(await worker.ReadThreadAsync(Thread("http"), Operation));
        DateTimeOffset returned = DateTimeOffset.UtcNow;
        // The handler asks for a 30 s cooldown once. The deferral carries the whole cooldown from the 429 answer, and the call
        // came back with at least two thirds of it still to go: sitting out any real part of it (e.g. half) fails here,
        // while only the time after the answer counts, not the worker start or request setup on a busy machine.
        DateTimeOffset answered = Assert.IsType<DateTimeOffset>(handler.AnsweredAt);
        Assert.Equal(1, handler.Requests);
        Assert.True(deferred.RetryAt >= answered + StaticHandler.Cooldown - TimeSpan.FromSeconds(1), $"RetryAt {deferred.RetryAt:O} vs answer {answered:O}");
        Assert.True(deferred.RetryAt - returned > StaticHandler.Cooldown * 2 / 3,
            $"The call returned {returned - answered} after the 429 answer, with only {deferred.RetryAt - returned} of the cooldown left.");
        await using IPluginWorkerClient other = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.IsType<SdkThreadSnapshot>(await other.ReadThreadAsync(Thread(), Operation));
    }
    [Fact]
    public async Task SerialRequestsCanFollowReplyBeforeWorkerContinuationCompletes()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        for (int iteration = 0; iteration < 100; iteration++)
            Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation));
    }
    [Fact]
    public async Task OversizedResultIsExplicitFailureAndDoesNotTruncateOrEndThread()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("large"), Operation));
        Assert.Equal("frame-too-large", failure.Code);
    }
    [Fact]
    public async Task ManagedHeapFailureHasEvidenceAndLeavesOtherWorkersUsable()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("memory"), Operation));
        Assert.Equal("memory-limit", failure.Code);
        await using IPluginWorkerClient other = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.IsType<SdkThreadSnapshot>(await other.ReadThreadAsync(Thread(), Operation));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task OwnChildTreeIsCleanedEvenWhenWorkerParentCrashes(bool crash)
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        int child;
        await using (IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), ArtifactWithChild(), Configuration, new Services()))
        {
            child = int.Parse(Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("spawn"), Operation)).Snapshot.Posts.Single().Text!);
            if (crash) await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        }
        Assert.Empty(Directory.GetDirectories(workspace.Path));
        await WaitExited(child);
    }
    [Fact]
    public async Task IdleExitRestartsWithoutAnotherCall()
    {
        using Workspace workspace = new();
        await using PluginWorkerManager manager = new();
        TaskCompletionSource<(PluginWorkerClient Client, PluginWorkerSnapshot Snapshot, PluginWorkerRecoveryOutcome Outcome)> recovered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.ProductionRecoveryChanged += changed => recovered.TrySetResult((changed, changed.Snapshot, changed.RecoveryOutcome));
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.False(recovered.Task.IsCompleted); // ordinary first start is not a recovery outcome
        int original = Assert.IsType<int>(worker.Snapshot.ProcessId);
        PluginWorkerClient client = Assert.IsType<PluginWorkerClient>(worker);
        DateTimeOffset lastUsed = client.LastUsed;
        long registration = client.RecoveryOutcome.RegistrationId;
        using Process process = Process.GetProcessById(original);
        process.Kill();
        var outcome = await recovered.Task.WaitAsync(HangGuard);
        Assert.Same(client, outcome.Client);
        Assert.Equal(new PluginWorkerRecoveryOutcome(registration, 1), outcome.Outcome);
        Assert.Equal("ready", outcome.Snapshot.State);
        Assert.Equal(1L, outcome.Snapshot.RecoveryCount);
        Assert.NotEqual(original, Assert.IsType<int>(outcome.Snapshot.ProcessId));
        await WaitUntilAsync(() => worker.Snapshot is { State: "ready", RecoveryCount: 1 }, HangGuard);
        Assert.NotEqual(original, worker.Snapshot.ProcessId);
        Assert.True(client.LastUsed > lastUsed, "Background recovery must renew the idle interval without a foreground call.");
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation).WaitAsync(HangGuard));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShutdownOrDeactivationDuringBackoffDoesNotStartAnotherProcess(bool shutdown)
    {
        using Workspace workspace = new();
        int starts = 0;
        await using PluginWorkerManager manager = new()
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                Interlocked.Increment(ref starts);
                return Task.FromResult(artifact);
            }
        };
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        using Process process = Process.GetProcessById(worker.Snapshot.ProcessId!.Value);
        process.Kill();
        await WaitUntilAsync(() => worker.Snapshot.State == "restart-delay", HangGuard);
        if (shutdown)
        {
            // The desktop seals recovery while workers are still owned by the session.
            await manager.StopAutomaticRestartsAsync().WaitAsync(HangGuard);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.ReadThreadAsync(Thread(), Operation).WaitAsync(HangGuard));
            Assert.Single(manager.GetSnapshots());
            await manager.DisposeAsync().AsTask().WaitAsync(HangGuard);
        }
        else await worker.DisposeAsync().AsTask().WaitAsync(HangGuard);
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        Assert.Equal(1, Volatile.Read(ref starts));
        Assert.Equal("stopped", worker.Snapshot.State);
        Assert.Empty(manager.GetSnapshots());
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }

    [Fact]
    public async Task WindowsExplicitRetryAfterCrashPreservesRestartDeadline()
    {
        if (!OperatingSystem.IsWindows()) return;

        using Workspace workspace = new();
        int starts = 0;
        TaskCompletionSource<long> retryPreparing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using PluginWorkerManager manager = new(new() { MaximumAutomaticRestarts = 0 })
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                if (Interlocked.Increment(ref starts) == 2) retryPreparing.TrySetResult(Stopwatch.GetTimestamp());
                return Task.FromResult(artifact);
            }
        };
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        using Process process = Process.GetProcessById(Assert.IsType<int>(worker.Snapshot.ProcessId));
        long crash = Stopwatch.GetTimestamp();
        process.Kill();
        await WaitUntilAsync(() => worker.Snapshot.State == "intervention-required", HangGuard);

        await worker.RetryAsync().WaitAsync(HangGuard);

        TimeSpan elapsed = Stopwatch.GetElapsedTime(crash, await retryPreparing.Task.WaitAsync(HangGuard));
        Assert.True(elapsed >= TimeSpan.FromSeconds(1), $"Explicit retry was admitted {elapsed.TotalMilliseconds:0.0} ms after the crash.");
        Assert.Equal(2, Volatile.Read(ref starts));
        Assert.Equal("ready", worker.Snapshot.State);
    }

    [Fact]
    public async Task ShutdownCancelsManualRetryWaitingForProcessCapacity()
    {
        using Workspace workspace = new();
        int starts = 0;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumProductionWorkers = 1,
            OperationTimeout = TimeSpan.FromMinutes(1)
        })
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                Interlocked.Increment(ref starts);
                return Task.FromResult(artifact);
            }
        };
        await using IPluginWorkerClient target = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.True(await Assert.IsType<PluginWorkerClient>(target).EvictIfIdleAsync(TimeSpan.Zero));
        CancellableHttp http = new();
        await using IPluginWorkerClient holder = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(http));
        int holderPid = Assert.IsType<int>(holder.Snapshot.ProcessId);
        using CancellationTokenSource runningCancellation = new();
        Task<ThreadReadResult> running = holder.ReadThreadAsync(Thread("http"), Operation, runningCancellation.Token);
        await http.Started.Task.WaitAsync(HangGuard);

        Task retry = target.RetryAsync();
        await WaitUntilAsync(() => target.Snapshot.State == "waiting-for-worker", HangGuard);
        Assert.False(retry.IsCompleted);
        // Same recovery seal used by DesktopSessionHost.BeginShutdown; the runtime
        // and its healthy worker are still alive when the accepted call drains.
        await manager.StopAutomaticRestartsAsync().WaitAsync(HangGuard);
        runningCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(HangGuard));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => retry.WaitAsync(HangGuard));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => target.RetryAsync().WaitAsync(HangGuard));
        Assert.Equal(2, Volatile.Read(ref starts));
        Assert.Null(target.Snapshot.ProcessId);
        Assert.Equal(holderPid, holder.Snapshot.ProcessId);
        Assert.IsType<SdkThreadSnapshot>(await holder.ReadThreadAsync(Thread(), Operation).WaitAsync(HangGuard));
    }

    [Fact]
    public async Task ShutdownAtManualRetrySpawnBoundaryPreventsProcessStart()
    {
        using Workspace workspace = new();
        int spawnBoundaries = 0;
        Func<Task>? sealRecovery = null;
        Task? recoveryStopped = null;
        await using PluginWorkerManager manager = new()
        {
            BeforeWorkerProcessSpawn = start =>
            {
                if (Interlocked.Increment(ref spawnBoundaries) != 2) return;
                // This hook runs after the token checks that preceded the old spawn.
                // An unguarded Process.Start would fail here, not cancel the retry.
                start.FileName = Path.Combine(workspace.Path, "missing-worker-executable");
                recoveryStopped = sealRecovery!();
            }
        };
        sealRecovery = manager.StopAutomaticRestartsAsync;
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.NotNull(worker.Snapshot.ProcessId);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RetryAsync().WaitAsync(HangGuard));
        Assert.Equal(2, Volatile.Read(ref spawnBoundaries));
        Assert.NotNull(recoveryStopped);
        await recoveryStopped.WaitAsync(HangGuard);
        Assert.Null(worker.Snapshot.ProcessId);
        Assert.Empty(Directory.GetDirectories(workspace.Path));
    }

    [Fact]
    public async Task CancellingThreeWaitingCallsDoesNotCancelOrDuplicateProactiveRestart()
    {
        using Workspace workspace = new();
        TaskCompletionSource preparing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        await using PluginWorkerManager manager = new()
        {
            PrepareArtifactForStartAsync = async (artifact, token) =>
            {
                if (Interlocked.Increment(ref starts) > 1)
                {
                    preparing.TrySetResult();
                    await resume.Task.WaitAsync(token);
                }
                return artifact;
            }
        };
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        PluginWorkerIdentity original = worker.Identity;
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        try
        {
            await preparing.Task.WaitAsync(HangGuard);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                using CancellationTokenSource cancellation = new();
                Task<ThreadReadResult> call = worker.ReadThreadAsync(Thread(), Operation, cancellation.Token);
                Assert.False(call.IsCompleted);
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(HangGuard));
                Assert.Equal(original, worker.Identity);
            }
        }
        finally { resume.TrySetResult(); }
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation).WaitAsync(HangGuard));
        Assert.NotEqual(original.InstanceId, worker.Identity.InstanceId);
        Assert.Equal(2, Volatile.Read(ref starts));
        Assert.Equal(1L, worker.Snapshot.RecoveryCount);
    }

    [Fact]
    public async Task WaitingCallGetsATurnBetweenFailedBackgroundStarts()
    {
        using Workspace workspace = new();
        TaskCompletionSource preparing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        await using PluginWorkerManager manager = new(new() { MaximumAutomaticRestarts = 2 })
        {
            PrepareArtifactForStartAsync = async (artifact, token) =>
            {
                if (Interlocked.Increment(ref starts) == 2)
                {
                    preparing.TrySetResult();
                    await resume.Task.WaitAsync(token);
                }
                return artifact;
            }
        };
        TaskCompletionSource<PluginWorkerSnapshot> blockedNotice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.ProductionRecoveryChanged += client => blockedNotice.TrySetResult(client.Snapshot);
        PluginWorkerLaunch normal = Launch(workspace.Path);
        List<string> arguments = [.. normal.Arguments];
        await using IPluginWorkerClient worker = await manager.StartAsync(normal with { Arguments = arguments }, Artifact(), Configuration, new Services());
        arguments.Clear();
        arguments.AddRange(Launch(workspace.Path, "version").Arguments);
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));

        Task<ThreadReadResult> waiting;
        try
        {
            await preparing.Task.WaitAsync(HangGuard);
            waiting = worker.ReadThreadAsync(Thread(), Operation);
            Assert.False(waiting.IsCompleted);
        }
        finally { resume.TrySetResult(); }
        // The waiting call owns the second attempt and sees its handshake failure
        // rather than waiting until the background path has exhausted both attempts.
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() => waiting.WaitAsync(HangGuard));
        Assert.Equal("protocol", failure.Code);
        Assert.Equal("intervention-required", worker.Snapshot.State);
        Assert.Equal("intervention-required", (await blockedNotice.Task.WaitAsync(HangGuard)).State);
        Assert.Equal(3, Volatile.Read(ref starts));
    }

    [Theory]
    [InlineData(3, 10)]
    [InlineData(10, 1)]
    public async Task RestartBudgetRequiresExplicitRetryAfterThreeFailedStarts(int maximumRestarts, int windowMinutes)
    {
        using Workspace workspace = new();
        int starts = 0;
        long[] restartPreparations = new long[3];
        await using PluginWorkerManager manager = new(new() { MaximumAutomaticRestarts = maximumRestarts, RestartWindowMinutes = windowMinutes })
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                int attempt = Interlocked.Increment(ref starts) - 2;
                if (attempt >= 0 && attempt < restartPreparations.Length)
                    restartPreparations[attempt] = Stopwatch.GetTimestamp();
                return Task.FromResult(artifact);
            }
        };
        PluginWorkerLaunch normal = Launch(workspace.Path);
        List<string> arguments = [.. normal.Arguments];
        await using IPluginWorkerClient worker = await manager.StartAsync(normal with { Arguments = arguments }, Artifact(), Configuration, new Services());
        arguments.Clear();
        arguments.AddRange(Launch(workspace.Path, "version").Arguments);
        long crash = Stopwatch.GetTimestamp();
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        // The real 1s/5s/30s backoff includes three failed handshakes, without help from a caller.
        await WaitUntilAsync(() => worker.Snapshot.State == "intervention-required", TimeSpan.FromSeconds(90));
        Assert.Equal(4, Volatile.Read(ref starts));
        if (OperatingSystem.IsWindows())
        {
            int[] minimumSeconds = [1, 5, 30];
            long previous = crash;
            for (int attempt = 0; attempt < minimumSeconds.Length; attempt++)
            {
                TimeSpan elapsed = Stopwatch.GetElapsedTime(previous, restartPreparations[attempt]);
                Assert.True(elapsed >= TimeSpan.FromSeconds(minimumSeconds[attempt]),
                    $"Worker restart {attempt + 1} was admitted after {elapsed.TotalMilliseconds:0.0} ms.");
                previous = restartPreparations[attempt];
            }
        }
        Assert.Equal(0L, worker.Snapshot.RecoveryCount);
        PluginWorkerException blocked = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread(), Operation));
        Assert.Equal("restart-limit", blocked.Code);
        Assert.Equal("intervention-required", worker.Snapshot.State);
        Assert.Equal("protocol", worker.Snapshot.FailureCode);
        PluginWorkerException failedRetry = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.RetryAsync().WaitAsync(HangGuard));
        Assert.Equal("protocol", failedRetry.Code);
        Assert.Equal("intervention-required", worker.Snapshot.State);
        arguments.Clear();
        arguments.AddRange(normal.Arguments);
        await worker.RetryAsync();
        Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread(), Operation));
        Assert.Equal(6, Volatile.Read(ref starts));
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(11, 10)]
    [InlineData(3, 0)]
    [InlineData(3, 61)]
    public async Task RestartBudgetRejectsOptionsOutsideTheSupportedRange(int attempts, int minutes)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await using PluginWorkerManager manager = new(new() { MaximumAutomaticRestarts = attempts, RestartWindowMinutes = minutes });
        });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public async Task ConsecutiveFailedStartsEnforcesItsBounds(int limit, bool valid)
    {
        PluginWorkerOptions options = new() { MaximumConsecutiveFailedStarts = limit };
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

    [Fact]
    public async Task ConsecutiveFailedStartLimitStopsAfterConfiguredAttempts()
    {
        using Workspace workspace = new();
        int starts = 0;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumAutomaticRestarts = 3,
            MaximumConsecutiveFailedStarts = 1
        })
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                Interlocked.Increment(ref starts);
                return Task.FromResult(artifact);
            }
        };
        PluginWorkerLaunch normal = Launch(workspace.Path);
        List<string> arguments = [.. normal.Arguments];
        await using IPluginWorkerClient worker = await manager.StartAsync(normal with { Arguments = arguments }, Artifact(), Configuration, new Services());
        arguments.Clear();
        arguments.AddRange(Launch(workspace.Path, "version").Arguments);
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        await WaitUntilAsync(() => worker.Snapshot.State == "intervention-required", HangGuard);
        Assert.Equal(2, Volatile.Read(ref starts));
        Assert.Equal(0L, worker.Snapshot.RecoveryCount);
    }

    [Fact]
    public async Task ConsecutiveFailedStartLimitDoesNotRaiseTheRestartBudgetAfterSuccessfulStarts()
    {
        using Workspace workspace = new();
        int starts = 0;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumAutomaticRestarts = 3,
            MaximumConsecutiveFailedStarts = 6,
            RestartWindowMinutes = 10
        })
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                Interlocked.Increment(ref starts);
                return Task.FromResult(artifact);
            }
        };
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        // Every restart succeeds, so the failed-start series stays at zero. Only the rolling
        // budget limits the crash restarts and must stop the fourth one.
        for (long recovered = 1; recovered <= 3; recovered++)
        {
            await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
            long expected = recovered;
            await WaitUntilAsync(() => worker.Snapshot.State == "ready" && worker.Snapshot.RecoveryCount == expected, TimeSpan.FromSeconds(60));
        }
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        await WaitUntilAsync(() => worker.Snapshot.State == "intervention-required", HangGuard);
        PluginWorkerException blocked = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread(), Operation));
        Assert.Equal("restart-limit", blocked.Code);
        Assert.Equal(4, Volatile.Read(ref starts));
        Assert.Equal(3L, worker.Snapshot.RecoveryCount);
    }

    [Fact]
    public async Task ConsecutiveFailedStartLimitCountsFailedStartsAcrossRestartWindows()
    {
        using Workspace workspace = new();
        int starts = 0;
        await using PluginWorkerManager manager = new(new()
        {
            MaximumAutomaticRestarts = 2,
            MaximumConsecutiveFailedStarts = 3,
            RestartWindowMinutes = 1
        })
        {
            PrepareArtifactForStartAsync = async (artifact, token) =>
            {
                // The second automatic attempt starts after the first one left the one-minute window.
                if (Interlocked.Increment(ref starts) == 3) await Task.Delay(TimeSpan.FromSeconds(61), token);
                return artifact;
            }
        };
        PluginWorkerLaunch normal = Launch(workspace.Path);
        List<string> arguments = [.. normal.Arguments];
        await using IPluginWorkerClient worker = await manager.StartAsync(normal with { Arguments = arguments }, Artifact(), Configuration, new Services());
        arguments.Clear();
        arguments.AddRange(Launch(workspace.Path, "version").Arguments);
        await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("crash"), Operation));
        // The window never holds two attempts, so only the failed-start series may stop the
        // third failed handshake. A budget of two must not cap that series at two.
        await WaitUntilAsync(() => worker.Snapshot.State == "intervention-required", TimeSpan.FromSeconds(120));
        Assert.Equal(4, Volatile.Read(ref starts));
        Assert.Equal(0L, worker.Snapshot.RecoveryCount);
        PluginWorkerException blocked = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread(), Operation));
        Assert.Equal("restart-limit", blocked.Code);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(31, false)]
    public async Task ExitDrainGraceSecondsEnforcesItsBounds(int seconds, bool valid)
    {
        PluginWorkerOptions options = new() { ExitDrainGraceSeconds = seconds };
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

    [Fact]
    public async Task MonitorExitCoreHonorsConfiguredExitDrainGrace()
    {
        ManualClock longerClock = new();
        TaskCompletionSource longerReader = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int longerTimeouts = 0;
        Task longerMonitor = WorkerConnection.MonitorExitCoreAsync(
            Task.CompletedTask,
            longerReader.Task,
            new PluginWorkerOptions { ExitDrainGraceSeconds = 5 },
            longerClock,
            () => Interlocked.Increment(ref longerTimeouts),
            CancellationToken.None);

        await longerClock.WaitForTimerAsync(TimeSpan.FromSeconds(5), HangGuard);
        longerClock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0, Volatile.Read(ref longerTimeouts));
        Assert.False(longerMonitor.IsCompleted);
        longerClock.Advance(TimeSpan.FromSeconds(1));
        longerReader.TrySetResult();
        await longerMonitor.WaitAsync(HangGuard);
        Assert.Equal(0, Volatile.Read(ref longerTimeouts));

        ManualClock shorterClock = new();
        TaskCompletionSource shorterReader = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int shorterTimeouts = 0;
        Task shorterMonitor = WorkerConnection.MonitorExitCoreAsync(
            Task.CompletedTask,
            shorterReader.Task,
            new PluginWorkerOptions { ExitDrainGraceSeconds = 1 },
            shorterClock,
            () => Interlocked.Increment(ref shorterTimeouts),
            CancellationToken.None);

        await shorterClock.WaitForTimerAsync(TimeSpan.FromSeconds(1), HangGuard);
        shorterClock.Advance(TimeSpan.FromSeconds(1));
        await shorterMonitor.WaitAsync(HangGuard);
        Assert.Equal(1, Volatile.Read(ref shorterTimeouts));
    }

    [Fact]
    public async Task CancellationWhileWaitingForWorkerCapacityRemovesTheQueuedStart()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(new() { MaximumProductionWorkers = 1 });
        await using IPluginWorkerClient first = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        using CancellationTokenSource runningCancellation = new();
        Task<ThreadReadResult> running = first.ReadThreadAsync(Thread("cancel"), Operation, runningCancellation.Token);
        using CancellationTokenSource queuedCancellation = new(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(), cancellationToken: queuedCancellation.Token));
        Assert.Single(manager.GetSnapshots());
        runningCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.IsType<SdkThreadSnapshot>(await first.ReadThreadAsync(Thread(), Operation));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task FinishingOrCrashingCallCancelsItsOutstandingHostServices(bool crash)
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        CancellableHttp http = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(http));
        Task<ThreadReadResult> call = worker.ReadThreadAsync(Thread(crash ? "background-crash" : "background"), Operation);
        await http.Started.Task.WaitAsync(HangGuard);
        if (crash)
        {
            var failure = await Assert.ThrowsAsync<PluginWorkerException>(() => call.WaitAsync(HangGuard));
            Assert.Equal("worker-exit", failure.Code);
        }
        else
        {
            var result = Assert.IsType<SdkThreadSnapshot>(await call.WaitAsync(HangGuard));
            Assert.Equal("finished", Assert.Single(result.Snapshot.Posts).Text);
        }
        await http.Cancelled.Task.WaitAsync(HangGuard);
    }
    [Fact]
    public async Task SharedTemporaryBudgetIsEnforcedEvenWithAnEmptyWorkerWorkspace()
    {
        using Workspace workspace = new();
        long externalTemporaryBytes = 0;
        await using PluginWorkerManager manager = new(new() { MaximumTemporaryBytes = 1024, ExternalTemporaryBytes = () => Interlocked.Read(ref externalTemporaryBytes) });
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.Equal(0, manager.GetTemporaryBytes());
        // Introduce the shared overflow only after startup; the monitor also runs during the handshake.
        Interlocked.Exchange(ref externalTemporaryBytes, 1025);
        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ReadThreadAsync(Thread("cancel"), Operation));
        Assert.Equal("temporary-limit", failure.Code);
    }
    [Fact]
    public async Task RepeatedBackgroundServicesDoNotLeakWorkerServiceSlots()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        CancellableHttp http = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(http));
        for (int attempt = 0; attempt < 12; attempt++)
            Assert.IsType<SdkThreadSnapshot>(await worker.ReadThreadAsync(Thread("background"), Operation));
        Assert.Equal(12, http.RequestCount);
    }
    [Fact]
    public async Task ConcurrentDescribeAndTestStartUseConsistentAdmissionOrder()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(new() { MaximumConcurrentStarts = 1 });
        PluginWorkerLaunch delayed = Launch(workspace.Path, "delayed");
        delayed = delayed with { Arguments = delayed.Arguments.Concat([workspace.Path]).ToArray() };
        Task<IPluginWorkerClient> first = manager.StartAsync(delayed, Artifact(), Configuration, new Services());
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        while (!File.Exists(Path.Combine(workspace.Path, "handshake.wait"))) await Task.Delay(10, timeout.Token);
        Task<PluginDescription> describe = manager.DescribeAsync(Launch(workspace.Path), Artifact(), timeout.Token);
        Task<IPluginWorkerClient> test = manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(), testWorker: true, cancellationToken: timeout.Token);
        await File.WriteAllTextAsync(Path.Combine(workspace.Path, "handshake.release"), "release", timeout.Token);
        await Task.WhenAll(first, describe, test).WaitAsync(timeout.Token);
        await (await first).DisposeAsync(); await (await test).DisposeAsync();
    }
    [Fact]
    public async Task CapacityHandoffAfterWorkerCrashPreservesRestartDelay()
    {
        using Workspace workspace = new();
        PluginArtifact firstArtifact = Artifact();
        PluginArtifact queuedArtifact = Artifact();
        int firstStarts = 0;
        TaskCompletionSource<long> takingOver = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<long> restarting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using PluginWorkerManager manager = new(new() { MaximumProductionWorkers = 1 })
        {
            PrepareArtifactForStartAsync = (artifact, _) =>
            {
                if (ReferenceEquals(artifact, queuedArtifact)) takingOver.TrySetResult(Stopwatch.GetTimestamp());
                if (ReferenceEquals(artifact, firstArtifact) && Interlocked.Increment(ref firstStarts) == 2)
                    restarting.TrySetResult(Stopwatch.GetTimestamp());
                return Task.FromResult(artifact);
            }
        };
        CancellableHttp http = new();
        await using IPluginWorkerClient first = await manager.StartAsync(Launch(workspace.Path), firstArtifact, Configuration, new Services(http));
        using Process process = Process.GetProcessById(Assert.IsType<int>(first.Snapshot.ProcessId));

        Task<ThreadReadResult> active = first.ReadThreadAsync(Thread("http"), Operation);
        await http.Started.Task.WaitAsync(HangGuard);
        // The contender is already queued when the crash releases the only process slot.
        Task<IPluginWorkerClient> queued = manager.StartAsync(Launch(workspace.Path), queuedArtifact, Configuration, new Services());
        Assert.False(queued.IsCompleted);
        long crash = Stopwatch.GetTimestamp();
        process.Kill();
        await Assert.ThrowsAsync<PluginWorkerException>(() => active.WaitAsync(HangGuard));
        await using IPluginWorkerClient second = await queued.WaitAsync(HangGuard);

        // Measure preparation before verification and the handshake add time.
        long contenderStart = await takingOver.Task.WaitAsync(HangGuard);
        long recoveryStart = await restarting.Task.WaitAsync(HangGuard);
        Assert.True(contenderStart < recoveryStart);
        TimeSpan recoveryAge = Stopwatch.GetElapsedTime(crash, recoveryStart);
        Assert.True(recoveryAge >= TimeSpan.FromSeconds(1), $"Worker restart was admitted {recoveryAge.TotalMilliseconds:0.0} ms after the crash.");
        await WaitUntilAsync(() => first.Snapshot.RecoveryCount == 1, HangGuard);
        Assert.Equal("idle", second.Snapshot.State);
        Assert.NotEqual(process.Id, Assert.IsType<int>(first.Snapshot.ProcessId));
        Assert.IsType<SdkThreadSnapshot>(await first.ReadThreadAsync(Thread(), Operation).WaitAsync(HangGuard));
        Assert.Equal(1L, first.Snapshot.RecoveryCount);
    }
    [Fact]
    public async Task MalformedSettingsDiagnosticsAreTypedValidationErrors()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new();
        await using IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        PluginWorkerException error = await Assert.ThrowsAsync<PluginWorkerException>(() => worker.ValidateSettingsAsync(new(SettingScope.Plugin, new("1", []), SourceId: "malformed")));
        Assert.Equal("validation", error.Code);
    }
    [Fact]
    public async Task ConcurrentDisposalWaitsForTheSameOwnedCleanup()
    {
        using Workspace workspace = new();
        await using PluginWorkerManager manager = new();
        DrainingHttp http = new();
        IPluginWorkerClient worker = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(http));
        Task<ThreadReadResult> call;
        try
        {
            call = worker.ReadThreadAsync(Thread("http"), Operation);
            await http.Started.Task.WaitAsync(HangGuard);
            Task first = worker.DisposeAsync().AsTask();
            await http.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Task second = worker.DisposeAsync().AsTask();
            Assert.Same(first, second);
            Assert.False(second.IsCompleted);
            Task managerFirst = manager.DisposeAsync().AsTask();
            Task managerSecond = manager.DisposeAsync().AsTask();
            Assert.Same(managerFirst, managerSecond);
            Assert.False(managerSecond.IsCompleted);
            http.Release.TrySetResult();
            await Task.WhenAll(first, second, managerFirst, managerSecond).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Empty(manager.GetSnapshots());
            Assert.Empty(Directory.GetDirectories(workspace.Path));
        }
        finally { http.Release.TrySetResult(); await worker.DisposeAsync(); }
        await Assert.ThrowsAnyAsync<Exception>(() => call);
    }

    [Fact]
    public async Task QueuedPluginStartsAsSoonAsBusyWorkerBecomesIdle()
    {
        using Workspace workspace = new(); await using PluginWorkerManager manager = new(new() { MaximumProductionWorkers = 1 });
        CancellableHttp http = new();
        await using IPluginWorkerClient first = await manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services(http));
        using CancellationTokenSource cancellation = new();
        Task<ThreadReadResult> call = first.ReadThreadAsync(Thread("http"), Operation, cancellation.Token);
        await http.Started.Task.WaitAsync(HangGuard);
        Task<IPluginWorkerClient> queued = manager.StartAsync(Launch(workspace.Path), Artifact(), Configuration, new Services());
        Assert.False(queued.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await using IPluginWorkerClient second = await queued.WaitAsync(HangGuard);
        Assert.IsType<SdkThreadSnapshot>(await second.ReadThreadAsync(Thread(), Operation));
        Assert.Equal("idle", first.Snapshot.State);
    }
    private sealed class CancellableHttp : IHostHttp
    {
        private readonly Channel<bool> _backgroundStarts = Channel.CreateBounded<bool>(1);
        public int RequestCount;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Url.AbsolutePath == "/background-started")
            {
                await _backgroundStarts.Reader.ReadAsync(cancellationToken);
                return new HostHttpResponse(200, request.Url, new Dictionary<string, string>(), []);
            }
            Interlocked.Increment(ref RequestCount);
            Started.TrySetResult();
            try
            {
                if (request.Url.AbsolutePath == "/background")
                    await _backgroundStarts.Writer.WriteAsync(true, cancellationToken);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException();
            }
            catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
        }
    }
    private sealed class DrainingHttp : IHostHttp
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { Cancelled.TrySetResult(); await Release.Task; throw; }
        }
    }
    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed >= timeout)
                throw new TimeoutException("Condition was not satisfied within the allotted time.");
            await Task.Delay(25).ConfigureAwait(false);
        }
    }
    private static async Task WaitExited(int pid)
    {
        try { using Process process = Process.GetProcessById(pid); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (ArgumentException) { }
    }
    private sealed class Workspace : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meowchan-runtime-tests-" + Guid.NewGuid().ToString("N"));
        public Workspace() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
    private sealed class Services(IHostHttp? http = null) : IPluginHostServices
    {
        public PluginOperationContext? Observed { get; private set; }
        public int ImageReads { get; private set; }
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            Observed = operation;
            return http?.SendAsync(request, cancellationToken) ?? Task.FromResult<HostHttpResult>(new HostHttpResponse(200, request.Url, new Dictionary<string, string>(), "host response"u8.ToArray()));
        }
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken)
        { ImageReads++; return Task.FromResult(new ImageAssetChunk(offset, [1, 2, 3, 4], true)); }
    }
    // Only a hang guard: the awaited signals end every wait, never this limit.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);
    private sealed class StaticHandler : HttpMessageHandler
    {
        internal static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);
        private int _requests;
        private long _answeredTicks;
        internal int Requests => Volatile.Read(ref _requests);
        internal DateTimeOffset? AnsweredAt => Interlocked.Read(ref _answeredTicks) is var ticks and > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            HttpResponseMessage response = new(HttpStatusCode.TooManyRequests) { RequestMessage = request };
            response.Headers.RetryAfter = new(Cooldown);
            Interlocked.Exchange(ref _answeredTicks, DateTimeOffset.UtcNow.UtcTicks);
            return Task.FromResult(response);
        }
    }
}
