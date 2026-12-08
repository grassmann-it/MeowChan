using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.OfficialSources.Szurubooru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// G1: the desktop session composes the Danbooru services over the real queue, catalog and scheduler. Network is
// the in-memory DanbooruStub; the Danbooru plugin runs in-process behind the real booru host services.
[Collection("Avalonia global state")]
public sealed class BooruCompositionHostTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task AnEnabledBindingComposesAndStartsTheWatcherHostWithoutAnyRequest()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);

        BooruSessionComposition composition = Assert.IsType<BooruSessionComposition>(host.BooruComposition);
        Assert.True(composition.WatcherHost.Scheduler.GetSnapshot().Running);
        Assert.Same(composition.Services, host.BooruServices);
        Assert.Equal("danbooru", host.BooruServices!.Search.ProviderId);
        Assert.Empty(stub.Requests);
        Assert.Equal(0, binding.Worker.SearchCalls);
    }

    [Fact]
    public async Task SzurubooruRecoversAnAcceptedOriginalExactlyOnceForItsOwnInstance()
    {
        using TempDirectory profile = new();
        SaveTestConfig(profile.Path, paused: true);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            lease.Admission.CompleteStartup();
            using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
            new BooruContentProfileStore(lease).SaveAdmitted(new(BooruPostClaimRating.General, "", []), 0, writer);
        }

        using DanbooruStub stub = new();
        using DanbooruTestBinding fixture = new(stub);
        PluginDescription selected = new SzurubooruPlugin("https://selected.example/").Describe();
        SourceDescription source = Assert.Single(selected.Sources);
        SourceDescription other = Assert.Single(new SzurubooruPlugin("https://other.example/").Describe().Sources);
        byte[] bytes = DanbooruStub.Png(64, 48, 0xFF4A90D9, 42);
        BooruPostView first = MakePost(source);
        BooruPostView sameNumber = MakePost(other);
        Uri originalUrl = first.Original!.Url!;
        using SzurubooruOriginalTransport media = new(originalUrl, bytes);
        using HttpClient client = new(media, disposeHandler: false);
        using BooruHostHttp http = new(client, fixture.Policy, [other, source]);
        BooruHostServices services = new(fixture.Services, http);
        BooruProviderBinding[] bindings = [Bind(other), Bind(source)];

        await using (DesktopSessionHost session = await StartAsync(profile.Path, stub, () => null, writeConfig: false, bindings: bindings))
        {
            await WaitAsync(() => session.ActiveBooruServices.Count == 2, "both Szurubooru instances");
            BooruSessionComposition owner = Owner(session, source);
            owner.Catalog.UpsertPost(BooruClaimMapper.Map(sameNumber.Post, other.SourceId), DateTimeOffset.UtcNow);
            Assert.Equal(BooruLoadStatus.Queued,
                (await owner.Services.Queue.LoadOriginalAsync(first, BooruLoadOrigin.OneShot, CancellationToken.None)).Status);
            Assert.True(owner.Catalog.TryGetPost(first.Identity)!.HasPendingOriginal);
            Assert.Empty(media.Requests);
        }

        await using (DesktopSessionHost session = await StartAsync(profile.Path, stub, () => null, writeConfig: false, bindings: bindings))
        {
            await WaitAsync(() => session.ActiveBooruServices.Count == 2, "both restarted Szurubooru instances");
            BooruSessionComposition owner = Owner(session, source);
            BooruSessionComposition neighbour = Owner(session, other);
            Assert.False(owner.Services.SupportsWatchers);
            Assert.False(owner.WatcherHost.Scheduler.GetSnapshot().Running);
            Assert.False(neighbour.WatcherHost.Scheduler.GetSnapshot().Running);
            Assert.Empty(await neighbour.WatcherHost.Recovery.WaitAsync(Deadline));
            Task<IReadOnlyList<BooruOriginalAdmission>> recovery = owner.WatcherHost.Recovery;
            BooruOriginalAdmission recovered = Assert.Single(await recovery.WaitAsync(Deadline));
            Assert.Equal(BooruMediaKey.Original(first.Identity), recovered.Identity);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, recovered.Status);

            int links = 0;
            owner.Originals.LinkingForTests = (_, _) => Interlocked.Increment(ref links);
            await Task.WhenAll(owner.StartAsync(CancellationToken.None), owner.StartAsync(CancellationToken.None));
            Assert.Same(recovery, owner.WatcherHost.Recovery);
            Assert.Empty(media.Requests);
            await session.SetPausedAsync(false);

            BooruOriginalDownloadOutcome outcome = await recovered.Completion.WaitAsync(Deadline);
            Assert.Equal(BooruOriginalDownloadState.Linked, outcome.State);
            BooruPostRecord linked = owner.Catalog.TryGetPost(first.Identity)!;
            Assert.False(linked.HasPendingOriginal);
            Assert.Equal(outcome.AssetId, linked.LocalAssetId);
            Assert.Equal(outcome.LocalPath, linked.LocalPath);
            BooruPostRecord untouched = owner.Catalog.TryGetPost(sameNumber.Identity)!;
            Assert.Equal(BooruOriginalIntent.None, untouched.OriginalIntent);
            Assert.Null(untouched.LocalAssetId);
            Assert.Equal(1, Volatile.Read(ref links));
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(linked.LocalPath!)!);
            await using Stream file = await manifest.OpenVerifiedReadAsync(linked.LocalAssetId!);
            using MemoryStream copy = new();
            await file.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }

        Assert.Equal(originalUrl, Assert.Single(media.Requests));

        BooruProviderBinding Bind(SourceDescription description) => new(description, services, client, fixture.Policy,
            _ => throw new InvalidOperationException("Original recovery must use stored metadata."), () => true)
        { PluginId = selected.PluginId, SourceEnabled = () => true };

        BooruPostView MakePost(SourceDescription description) => BooruPostView.From(new(new(description.SourceId, "42"),
            BooruFieldPresence.Media | BooruFieldPresence.Rating, Rating: BooruRating.General, RawRating: "safe",
            Media: [new(BooruMediaRole.Original, new Uri(description.BaseUri, "data/posts/42.png"), ".png",
                bytes.Length, ExpectedMd5: Convert.ToBase64String(MD5.HashData(bytes)))]));

        static BooruSessionComposition Owner(DesktopSessionHost session, SourceDescription description) =>
            Assert.Single(TransportOwners(session), item => item.Services.Search.ProviderId == description.SourceId);
    }

    private sealed class SzurubooruOriginalTransport(Uri original, byte[] bytes) : HttpMessageHandler
    {
        internal ConcurrentQueue<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!);
            Assert.Equal(original, request.RequestUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("image/png") } } });
        }
    }

    [Fact]
    public async Task SavedDownloadRootRoutesManualAndExistingWatcherFindsAndSurvivesRestart()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub);
        const string query = "cat_ears";
        const string oldPost = "5001", manualPost = "5002", watcherPost = "5003";
        stub.Add(new(5001));
        stub.Add(new(5002));
        stub.Add(new(5003));
        stub.Publish(query, 5001);
        string rootA = Path.Combine(profile.Path, "media");
        string rootB = Path.Combine(profile.Path, "new-media");

        await using (DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, paused: true))
        {
            BooruWorkbenchServices services = host.BooruServices!;
            Assert.Equal(BooruWatcherCommandStatus.Done, (await services.Watchers.CreateAsync(query, CancellationToken.None)).Status);
            string watcherId = Assert.Single(await services.Watchers.ListAsync(CancellationToken.None)).WatcherId;
            Assert.Equal(BooruWatcherCommandStatus.Done,
                (await services.Watchers.CheckNowAsync(watcherId, CancellationToken.None).WaitAsync(Deadline)).Status);
            Assert.True(Assert.Single(await services.Watchers.ListAsync(CancellationToken.None)).BaselineEstablished);
            await LoadOneShotAsync(services, oldPost);
            Assert.Equal(rootA, ReadCatalog(host).TryGetPost("danbooru", oldPost)!.OriginalOutputRoot);

            Directory.CreateDirectory(rootB);
            Config draft = host.Config.Clone();
            draft.DownloadPath = Path.Combine(rootB, "..", "new-media") + Path.DirectorySeparatorChar;
            Assert.True(await host.ApplySettingsAsync(draft).WaitAsync(Deadline));
            Assert.Same(services, host.BooruServices);
            await LoadOneShotAsync(services, manualPost);
            stub.Publish(query, 5003);
            BooruWatcherCommandResult found = await services.Watchers.CheckNowAsync(watcherId, CancellationToken.None).WaitAsync(Deadline);
            Assert.Equal((BooruWatcherCommandStatus.Done, 1, 1), (found.Status, found.NewPosts, found.Queued));
            Assert.Equal(BooruWatcherCommandStatus.Done, (await services.Watchers.PauseAsync(watcherId, CancellationToken.None)).Status);

            Assert.Equal(rootA, ReadCatalog(host).TryGetPost("danbooru", oldPost)!.OriginalOutputRoot);
            Assert.Equal(rootB, ReadCatalog(host).TryGetPost("danbooru", manualPost)!.OriginalOutputRoot);
            BooruPostRecord watched = ReadCatalog(host).TryGetPost("danbooru", watcherPost)!;
            Assert.Equal(rootB, watched.OriginalOutputRoot);
            Assert.Contains(watched.Findings, finding => finding.Kind == BooruFindingKind.Watcher && finding.WatcherId == watcherId);
            Assert.Equal(0, stub.OriginalRequests);
        }

        using DanbooruTestBinding reopenedBinding = new(stub);
        await using DesktopSessionHost reopened = await StartAsync(profile.Path, stub, () => reopenedBinding.Binding, writeConfig: false);
        var recovered = await reopened.BooruComposition!.WatcherHost.Recovery.WaitAsync(Deadline);
        Assert.Equal(3, recovered.Count);
        Assert.Equal(0, stub.OriginalRequests);
        await reopened.SetPausedAsync(false).WaitAsync(Deadline);
        await Task.WhenAll(recovered.Select(admission => admission.Completion)).WaitAsync(Deadline);

        foreach (var (id, root, otherRoot) in new[] { (oldPost, rootA, rootB), (manualPost, rootB, rootA), (watcherPost, rootB, rootA) })
        {
            BooruPostRecord linked = ReadCatalog(reopened).TryGetPost("danbooru", id)!;
            Assert.Equal(BooruOriginalIntent.Linked, linked.OriginalIntent);
            Assert.Equal(root, linked.OriginalOutputRoot);
            string mediaDirectory = Path.Combine(root, "danbooru", id);
            string fileName = id + ".png";
            Assert.Equal(Path.Combine(mediaDirectory, fileName), linked.LocalPath);
            Assert.True(File.Exists(linked.LocalPath));
            Assert.False(Directory.Exists(Path.Combine(otherRoot, "danbooru", id)));
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(mediaDirectory, MediaStore.ManifestFileName)));
            JsonElement asset = manifest.RootElement.GetProperty("Assets").GetProperty(linked.LocalAssetId!);
            Assert.Equal(fileName, asset.GetProperty("Entry").GetProperty("FileName").GetString());
        }
        Assert.Equal(3, stub.OriginalRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstOriginalWaitsForConfirmedVolumeAndFollowsExplicitRootChange(bool reselectSamePath)
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        const string postId = "5011";
        stub.Add(new(5011));
        string rootA = Path.Combine(profile.Path, "media");
        string target = reselectSamePath ? rootA : Path.Combine(profile.Path, "replacement");
        var mounted = new DownloadRootBinding(rootA, "fixture:mounted-volume");
        SaveTestConfig(profile.Path, paused: false, confirmed: false);

        using (DanbooruTestBinding binding = new(stub))
        await using (DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, writeConfig: false))
        {
            Config unrelated = host.Config.Clone();
            unrelated.Theme = "Light";
            await host.ApplySettingsAsync(unrelated).WaitAsync(Deadline);
            Assert.Null(Config.LoadConfig(profile.Path).ConfirmedDownloadRoot);
            BooruWorkbenchServices services = host.BooruServices!;
            BooruPostView post = (await services.Search.ReadPostAsync(postId, default).WaitAsync(Deadline)).Value!;
            BooruLoadResult legacy = await services.Queue.LoadOriginalAsync(post, BooruLoadOrigin.OneShot, default).WaitAsync(Deadline);
            Assert.Equal((BooruLoadStatus.Failed, BooruCodes.TargetUnconfirmed), (legacy.Status, legacy.Code));
            Assert.Null(ReadCatalog(host).TryGetPost("danbooru", postId)!.OriginalOutputVolume);
            Assert.Equal(0, stub.OriginalRequests);

            // Evidence from the settings probe while the removable volume is mounted.
            Config confirmation = host.Config.Clone();
            confirmation.PendingDownloadRootBinding = mounted;
            await host.ApplySettingsAsync(confirmation).WaitAsync(Deadline);
        }

        // Restart with the same writable directory now exposing its parent filesystem.
        Assert.Equal(mounted, Config.LoadConfig(profile.Path).ConfirmedDownloadRoot);
        using DanbooruTestBinding reopenedBinding = new(stub);
        await using DesktopSessionHost reopened = await StartAsync(profile.Path, stub, () => reopenedBinding.Binding, writeConfig: false);
        BooruWorkbenchServices reopenedServices = reopened.BooruServices!;
        BooruPostView retry = (await reopenedServices.Search.ReadPostAsync(postId, default).WaitAsync(Deadline)).Value!;
        DownloadQueue queue = Field<DownloadQueue>(reopened, "_downloadQueue");
        Task<BooruLoadResult> waiting = reopenedServices.Queue.LoadOriginalAsync(retry, BooruLoadOrigin.OneShot, default);
        await WaitAsync(() => queue.TargetWaitStates.Any(state => state.Path == Path.Combine(rootA, "danbooru", postId)
            && state.Reason == "target-unavailable"), "the first original to wait for its confirmed volume");
        Assert.False(waiting.IsCompleted);
        BooruPostRecord pending = ReadCatalog(reopened).TryGetPost("danbooru", postId)!;
        Assert.Null(pending.OriginalOutputRoot);
        Assert.Null(pending.OriginalOutputVolume);
        Assert.Equal(0, stub.OriginalRequests);
        Assert.Empty(Directory.EnumerateFileSystemEntries(rootA));

        Config appearance = reopened.Config.Clone();
        appearance.Theme = "Dark";
        await reopened.ApplySettingsAsync(appearance).WaitAsync(Deadline);
        Assert.Equal(mounted, Config.LoadConfig(profile.Path).ConfirmedDownloadRoot);

        Directory.CreateDirectory(target);
        DownloadDestinationResult check = await DownloadDestinationValidator.Shared.CheckAsync(target, profile.Path, 0, TimeSpan.FromSeconds(5));
        Assert.True(check.CanApply, check.Status.ToString());
        DownloadRootBinding selected = Assert.IsType<DownloadRootBinding>(check.VerifiedRoot);
        Config newSelection = reopened.Config.Clone();
        newSelection.DownloadPath = target;
        newSelection.PendingDownloadRootBinding = selected;
        await reopened.ApplySettingsAsync(newSelection).WaitAsync(Deadline);

        Assert.Equal(BooruLoadStatus.Queued, (await waiting.WaitAsync(Deadline)).Status);
        Assert.Equal(selected, Config.LoadConfig(profile.Path).ConfirmedDownloadRoot);
        await WaitAsync(() => ReadCatalog(reopened).TryGetPost("danbooru", postId)!.OriginalIntent == BooruOriginalIntent.Linked,
            "the original to link in the explicitly confirmed target");
        BooruPostRecord linked = ReadCatalog(reopened).TryGetPost("danbooru", postId)!;
        Assert.Equal(selected.Path, linked.OriginalOutputRoot);
        Assert.Equal(Path.Combine(target, "danbooru", postId, postId + ".png"), linked.LocalPath);
        Assert.True(File.Exists(linked.LocalPath));
        Assert.Equal(1, stub.OriginalRequests);
        if (!reselectSamePath) Assert.Empty(Directory.EnumerateFileSystemEntries(rootA));
    }

    [Fact]
    public async Task ManualBackupExcludesHistoricalBoundMediaAfterRestart()
    {
        using TempDirectory directory = new();
        string profile = Directory.CreateDirectory(Path.Combine(directory.Path, "profile")).FullName;
        string rootA = Path.Combine(profile, "media");
        string rootB = Path.Combine(profile, "new-media");
        string original = Path.Combine(rootA, "danbooru", "5004", "5004.png");
        string manifest = Path.Combine(Path.GetDirectoryName(original)!, MediaStore.ManifestFileName);
        string journal = Path.Combine(profile, "notes", "unfinished.journal");
        using DanbooruStub stub = new();
        stub.Add(new(5004));
        using (DanbooruTestBinding binding = new(stub))
        await using (DesktopSessionHost host = await StartAsync(profile, stub, () => binding.Binding, paused: true))
        {
            await LoadOneShotAsync(host.BooruServices!, "5004");
            Assert.Equal(rootA, Assert.Single(ReadCatalog(host).Posts).OriginalOutputRoot);
            Directory.CreateDirectory(rootB);
            Config draft = host.Config.Clone();
            draft.DownloadPath = rootB;
            await host.ApplySettingsAsync(draft).WaitAsync(Deadline);
            await host.ApplySettingsAsync(host.Config.Clone()).WaitAsync(Deadline);
            var settings = ProfileMediaRelocation.ReadDownloadValues(profile);
            Assert.Equal(rootB, settings["settings.json"].GetString());
            Assert.Equal(rootB, settings["settings.json.bak"].GetString());
            Assert.Equal(0, stub.OriginalRequests);
        }

        using (DanbooruTestBinding binding = new(stub))
        await using (DesktopSessionHost host = await StartAsync(profile, stub, () => binding.Binding, writeConfig: false))
        {
            var recovered = Assert.Single(await host.BooruComposition!.WatcherHost.Recovery.WaitAsync(Deadline));
            await host.SetPausedAsync(false).WaitAsync(Deadline);
            var linked = await recovered.Completion.WaitAsync(Deadline);
            Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
            Assert.Equal(original, linked.LocalPath);
            Assert.Equal(1, stub.OriginalRequests);
            Assert.True(File.Exists(original));
            Assert.True(File.Exists(manifest));
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            await File.WriteAllTextAsync(journal, "profile data");
            ProfileUpgrade.Complete(host.ProfileLeaseForTests, []);
            await host.ScheduleProfileBackupAsync().WaitAsync(Deadline);
        }

        using ProfileLease opened = ProfileUpgrade.Open(profile, rootB, availableBytes: _ => long.MaxValue);
        ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(opened.ProfileDirectory);
        Assert.False(status.Pending);
        ProfileSnapshotEntry entry = Assert.Single(status.Entries);
        Assert.False(entry.BeforeUpgrade);
        ProfileSnapshot snapshot = ProfileSnapshot.Read(entry.Path);
        snapshot.VerifyData(entry.Path);
        string data = Path.Combine(entry.Path, ProfileSnapshot.DataName);
        Assert.DoesNotContain("media", snapshot.Directories);
        Assert.False(Directory.Exists(Path.Combine(data, "media")));
        Assert.Contains(snapshot.Files, file => file.Name == BooruCatalogStore.FileName);
        Assert.Equal("profile data", await File.ReadAllTextAsync(Path.Combine(data, Path.GetRelativePath(profile, journal))));
        Assert.True(File.Exists(original));
        Assert.True(File.Exists(manifest));
    }

    private static async Task LoadOneShotAsync(BooruWorkbenchServices services, string id)
    {
        BooruCallResult<BooruPostView> post = await services.Search.ReadPostAsync(id, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(BooruCallStatus.Ok, post.Status);
        BooruLoadResult admission = await services.Queue.LoadOriginalAsync(post.Value!, BooruLoadOrigin.OneShot,
            CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(BooruLoadStatus.Queued, admission.Status);
    }

    [Fact]
    public async Task ActiveBindingsExposeSeparateWatcherPortsAndCanBeDisabledIndependently()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding legacy = new(stub);
        SourceDescription source = legacy.Source with
        {
            SourceId = "test-source", Name = "Fixture", BooruProfile = BooruEndpointPolicy.Danbooru
        };
        using BooruHostHttp http = new(legacy.Transport, legacy.Policy, [source]);
        BooruHostServices services = new(legacy.Services, http);
        bool enabled = true;
        BooruProviderBinding second = new(source, services, legacy.Transport, legacy.Policy,
            _ => Task.FromResult<IPluginWorkerClient?>(null), () => Volatile.Read(ref enabled));
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => null, paused: true,
            bindings: [legacy.Binding, second]);
        await WaitAsync(() => host.ActiveBooruServices.Count == 2, "both Booru compositions");

        IReadOnlyList<BooruWorkbenchServices> active = host.ActiveBooruServices;
        Assert.Equal(["danbooru", "test-source"], active.Select(item => item.Search.ProviderId));
        foreach (BooruWorkbenchServices item in active)
            Assert.Equal(BooruWatcherCommandStatus.Done, (await item.Watchers.CreateAsync("cat", CancellationToken.None)).Status);
        string first = Assert.Single(await active[0].Watchers.ListAsync(CancellationToken.None)).WatcherId;
        string other = Assert.Single(await active[1].Watchers.ListAsync(CancellationToken.None)).WatcherId;
        Assert.NotEqual(first, other);
        Assert.Contains(ReadCatalog(host).Watchers, watcher => watcher.WatcherId == other && watcher.SourceId == "test-source");

        Volatile.Write(ref enabled, false);
        second.RaiseAvailabilityChanged();
        Assert.Same(active[0], Assert.Single(host.ActiveBooruServices));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task ADisabledOrMissingPluginConstructsNothingAndHidesTheWindowUntilEnabled()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        await using (DesktopSessionHost none = await StartAsync(profile.Path, stub, () => null))
        {
            Assert.Null(none.BooruComposition);
            Assert.Null(none.BooruServices);
        }

        using TempDirectory second = new();
        using DanbooruTestBinding binding = new(stub, enabled: false);
        await using DesktopSessionHost host = await StartAsync(second.Path, stub, () => binding.Binding);
        Assert.Null(host.BooruComposition);
        Assert.Null(host.BooruServices);
        Assert.False(File.Exists(Path.Combine(second.Path, BooruCatalogStore.FileName)));

        // Enabling the plugin in the running session composes then, still without a provider request.
        binding.SetEnabled(true);
        await WaitAsync(() => host.BooruServices != null, "composition after enable");
        Assert.True(host.BooruComposition!.WatcherHost.Scheduler.GetSnapshot().Running);
        // Disabling again hides the window; the search reports "unavailable" without a request.
        binding.SetEnabled(false);
        Assert.Null(host.BooruServices);
        BooruCallResult<BooruResultPage> search = await host.BooruComposition.Services.Search.SearchAsync("cat_ears", 1, BooruSearchModel.PageSize, CancellationToken.None);
        Assert.Equal(BooruCallStatus.Unavailable, search.Status);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task ShutdownStopsTheWatchersBeforeTheQueueAndTheRegistry()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub);
        DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        BooruSessionComposition composition = host.BooruComposition!;
        bool? queueStoppingWhenWatchersStopped = null;
        bool? schedulerRunningThen = null;
        host.AfterBooruStoppedForTests = queueStopping =>
        {
            queueStoppingWhenWatchersStopped = queueStopping;
            schedulerRunningThen = composition.WatcherHost.Scheduler.GetSnapshot().Running;
        };
        await host.StopAsync().WaitAsync(Deadline);
        await host.DisposeAsync();
        Assert.False(queueStoppingWhenWatchersStopped, "The queue was already stopping when the watchers stopped.");
        Assert.False(schedulerRunningThen);
        Assert.Null(host.BooruServices);
        Assert.Empty(stub.Violations);
    }

    [Fact]
    public async Task AfterShutdownTheCompositionIsUnavailableStopsIdempotentlyAndNeverComposesAgain()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub, enabled: false);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        binding.SetEnabled(true);
        await WaitAsync(() => host.BooruComposition != null, "composition after enable");
        BooruSessionComposition composition = host.BooruComposition!;
        await host.StopAsync().WaitAsync(Deadline);

        Assert.False(composition.IsAvailable);
        Assert.Null(host.BooruServices);
        // A second stop and a late transport release are harmless.
        await composition.StopAsync().WaitAsync(Deadline);
        composition.ReleaseTransport();
        // The availability event is unhooked at shutdown: toggling the plugin cannot revive anything.
        binding.SetEnabled(false);
        binding.SetEnabled(true);
        await Task.Delay(200);
        Assert.Same(composition, host.BooruComposition);
        Assert.Null(host.BooruServices);
        await host.DisposeAsync();
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbortedStartsRetainEveryUnpublishedTransportUntilSessionShutdown(bool cancelled)
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub, enabled: false);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, paused: true);
        await Field<Task>(host, "_booruStart").WaitAsync(Deadline); // Finish the initial disabled-binding probe.
        // The existing clock seam fails scheduler load before publication, without a new lifecycle test hook.
        host.BooruClockForTests = new AbortedStartClock(cancelled);
        List<BooruSessionComposition> aborted = new();
        List<HttpClient> clients = new();
        using CancellationTokenSource probe = new();
        probe.Cancel();
        const string original = "https://cdn.donmai.us/original/transport-lifetime.png";

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            if (attempt == 1) binding.SetEnabled(true);
            else binding.Binding.RaiseAvailabilityChanged(); // Retry an optional start, not a second shared queue.
            await WaitAsync(() => TransportOwners(host).Length == attempt, "the aborted composition's transport owner");
            SemaphoreSlim gate = Field<SemaphoreSlim>(host, "_booruGate");
            using CancellationTokenSource gateDeadline = new(Deadline);
            await gate.WaitAsync(gateDeadline.Token);
            try
            {
                // The gate is released only after the failed start's StopAsync cleanup really finished.
                BooruSessionComposition composition = TransportOwners(host)[^1];
                aborted.Add(composition);
                clients.Add(Field<HttpClient>(composition, "_mediaClient"));
                Assert.False(composition.IsAvailable);
                Assert.Null(host.BooruComposition);
                Assert.Null(host.BooruServices);
                Assert.Same(Field<DownloadQueue>(host, "_downloadQueue"),
                    Field<DownloadQueue>(composition.Originals, "_queue"));
            }
            finally { gate.Release(); }

            // An already-cancelled send probes HttpClient lifetime without reaching even the in-memory transport.
            foreach (HttpClient client in clients)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(original, probe.Token));
        }

        await host.StopAsync().WaitAsync(Deadline);
        Assert.Empty(TransportOwners(host));
        foreach (HttpClient client in clients)
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetAsync(original));
        // Session stop and a late composition cleanup remain idempotent.
        await host.StopAsync().WaitAsync(Deadline);
        foreach (BooruSessionComposition composition in aborted)
        {
            await composition.StopAsync().WaitAsync(Deadline);
            composition.ReleaseTransport();
        }
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Violations);
    }

    [Fact]
    public async Task GlobalPauseReachesAnUnpublishedCompositionBeforeItsFirstAutomaticCheck()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub, enabled: false);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        await Field<Task>(host, "_booruStart").WaitAsync(Deadline);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.BeforeBooruStartForTests = token =>
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(token);
        };
        binding.SetEnabled(true);
        try
        {
            await entered.Task.WaitAsync(Deadline);
            BooruSessionComposition pending = Assert.Single(TransportOwners(host));
            Assert.Null(host.BooruComposition);
            await host.SetPausedAsync(true).WaitAsync(Deadline);
            // The session must synchronize registered transport owners, not only the published composition.
            Assert.True(pending.WatcherHost.Scheduler.SessionPaused);
        }
        finally { release.TrySetResult(); }
        await WaitAsync(() => host.BooruComposition != null, "the paused composition after its start was released");
        DanbooruWatcherScheduler scheduler = host.BooruComposition!.WatcherHost.Scheduler;
        Assert.True(scheduler.SessionPaused); // the older pre-pause snapshot did not overwrite the confirmed pause
        Assert.True(scheduler.AddWatcher("cat_ears").Accepted);
        string watcher = scheduler.GetSnapshot().Watchers.Single().WatcherId;
        Assert.Null(await scheduler.RunNextAsync().WaitAsync(Deadline));
        Assert.Equal(0, stub.MetadataRequests);
        Assert.Null((await scheduler.CheckNowAsync(watcher).WaitAsync(Deadline)).Code);
        Assert.True(scheduler.SessionPaused);
        Assert.Equal(1, stub.MetadataRequests);
    }

    [Fact]
    public async Task StartupFailureAfterOpeningTheBooruGenerationDrainsItAndCannotLeaveReadyAuthority()
    {
        using TempDirectory profile = new(); // A genuine new profile reaches the post-Ready initial save seam.
        using DanbooruStub stub = new();
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile.Path, Array.Empty<IImageBoard>(),
            updateSessionFactory: (path, config) => new UpdateSession(path, config, stub.Client(), disableEnvironment: () => "1")));
        host.Config.AutomaticUpdateChecks = false;
        host.Config.SaveUrlsOnExit = false;
        host.Config.DownloadPath = Path.Combine(profile.Path, "media");
        bool observerUnderHostMonitor = false;
        host.BooruProducers.Changed += () => observerUnderHostMonitor |= Monitor.IsEntered(Field<object>(host, "_lifecycle"));
        host.BeforeStartupInitialSaveForTests = () =>
        {
            Assert.Equal(BooruProducerPhase.Open, host.BooruProducers.Phase);
            throw new InvalidOperationException("Synthetic post-activation startup failure.");
        };
        await host.StartAsync().WaitAsync(Deadline);
        Assert.Equal(DesktopSessionState.RecoveryFailed, host.State);
        Assert.Contains("Synthetic post-activation startup failure", host.StartupError);
        Assert.Equal((BooruProducerPhase.Stopped, 1L), (host.BooruProducers.Phase, host.BooruProducers.Generation));
        Assert.True(Field<ProfileLease>(host, "_profileLease").Admission.DrainAsync().IsCompletedSuccessfully);
        Assert.Throws<InvalidOperationException>(host.BooruProducers.Open);
        await host.StopAsync().WaitAsync(Deadline);
        Assert.False(observerUnderHostMonitor);
        Assert.Empty(stub.Requests);
    }

    private sealed class AbortedStartClock(bool cancelled) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            if (cancelled) throw new OperationCanceledException("Synthetic Booru start cancellation.");
            throw new InvalidOperationException("Synthetic Booru start failure.");
        }
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static BooruSessionComposition[] TransportOwners(DesktopSessionHost host)
    {
        lock (Field<object>(host, "_booruSync"))
            return Field<List<BooruSessionComposition>>(host, "_booruTransportOwners").ToArray();
    }

    [Fact]
    public async Task SearchPreviewsAndLoadOriginalRunThroughTheRealQueueExactlyOnce()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        DanbooruStubPost first = stub.Add(new(4003, Rating: "e", Color: 0xFFD94A4A));
        DanbooruStubPost second = stub.Add(new(4002, Rating: "s", Color: 0xFF4AD97A));
        DanbooruStubPost restricted = stub.Add(new(4001, Restricted: true));
        stub.Publish("cat_ears", first.Id, second.Id, restricted.Id);
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, paused: true);
        BooruWorkbenchServices services = host.BooruServices!;
        int changes = 0;
        services.Queue.LocalStatesChanged += () => Interlocked.Increment(ref changes);

        BooruCallResult<BooruResultPage> result = await services.Search.SearchAsync("cat_ears", 1, BooruSearchModel.PageSize, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(BooruCallStatus.Ok, result.Status);
        BooruResultPage page = result.Value!;
        Assert.Equal(new[] { "4003", "4002", "4001" }, page.Posts.Select(post => post.PostId));
        // No hidden rating filter: explicit, sensitive and general posts all come back, and the wire query is the user's.
        Assert.Equal("https://danbooru.donmai.us/posts.json?tags=cat_ears&page=1&limit=20", Assert.Single(stub.Requests));
        Assert.Equal(1, binding.Worker.SearchCalls);

        // Previews only through the bounded preview path, from the declared CDN host.
        byte[]? preview = await services.Previews.LoadPreviewAsync(page.Posts[0], CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(first.Preview, preview);
        Assert.Equal(first.Preview, await services.Previews.LoadPreviewAsync(page.Posts[0], CancellationToken.None)); // cached
        Assert.Equal(1, stub.PreviewRequests);
        Assert.Equal(0, stub.OriginalRequests + stub.SampleRequests);

        Assert.Empty(await services.Queue.GetLocalStatesAsync(["4003"], CancellationToken.None));
        Assert.Equal(new BooruResultLocalState(BooruLocalState.NotLoaded),
            (await services.Queue.GetResultLocalStatesAsync(page.Posts, CancellationToken.None))["4003"]);
        Assert.Empty(ReadCatalog(host).Posts);
        BooruLoadResult queued = await services.Queue.LoadOriginalAsync(page.Posts[0], BooruLoadOrigin.Search, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(BooruLoadStatus.Queued, queued.Status);
        BooruLoadResult again = await services.Queue.LoadOriginalAsync(page.Posts[0], BooruLoadOrigin.Search, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(BooruLoadStatus.AlreadyQueued, again.Status);
        BooruLoadResult withheld = await services.Queue.LoadOriginalAsync(page.Posts[2], BooruLoadOrigin.Search, CancellationToken.None);
        Assert.Equal(BooruLoadStatus.Restricted, withheld.Status);
        IReadOnlyDictionary<string, BooruLocalState> states = await services.Queue.GetLocalStatesAsync(new[] { "4003", "4002" }, CancellationToken.None);
        Assert.Equal(BooruLocalState.Queued, states["4003"]);
        Assert.False(states.ContainsKey("4002"));
        Assert.True(Volatile.Read(ref changes) > 0);
        Assert.Equal(1, host.BooruComposition!.Originals.ActiveCount);
        Assert.Equal(0, stub.OriginalRequests); // the queue is paused

        await host.SetPausedAsync(false);
        await WaitAsync(async () => (await services.Queue.GetLocalStatesAsync(new[] { "4003" }, CancellationToken.None))
            .GetValueOrDefault("4003") == BooruLocalState.Loaded, "the original to be linked");
        Assert.Equal(1, stub.OriginalRequests);
        Assert.Equal(0, stub.SampleRequests);
        Assert.Equal(BooruLoadStatus.AlreadyLoaded,
            (await services.Queue.LoadOriginalAsync(page.Posts[0], BooruLoadOrigin.OneShot, CancellationToken.None)).Status);
        Assert.Equal(1, stub.OriginalRequests);
        Assert.Empty(host.BooruComposition.Originals.GetPendingOriginals());
        await WaitAsync(async () => (await services.Queue.GetResultLocalStatesAsync(page.Posts, CancellationToken.None))["4003"]
            == new BooruResultLocalState(BooruLocalState.Loaded, first.Original.Length), "the verified size of a directly loaded original");
        BooruPostRecord record = Assert.Single(ReadCatalog(host).Posts, post => post.PostId == "4003");
        Assert.NotNull(record.LocalAssetId);
        Assert.Contains(record.Findings, finding => finding.Kind == BooruFindingKind.Search);
        Assert.Contains(record.Findings, finding => finding.Kind == BooruFindingKind.OneShot);
        Assert.True(File.Exists(record.LocalPath ?? throw new InvalidOperationException("no local path")));
        Assert.Empty(stub.Violations);
    }

    [Theory]
    [InlineData("danbooru", "cdn.donmai.us", 128L, "ASNFZ4mrze8BI0VniavN7w==", true)]
    [InlineData("safebooruorg", "safebooru.org", null, "ASNFZ4mrze8BI0VniavN7w==", false)]
    [InlineData("gelbooru", "img3.gelbooru.com", null, "ASNFZ4mrze8BI0VniavN7w==", false)]
    // The Philomena adapter never maps SHA-512 to the SDK's MD5 field.
    [InlineData(DerpibooruRules.SourceId, DerpibooruRules.MediaHost, 128L, null, false)]
    public void SearchResultRequiresOriginalIntegrityClaims(string sourceId, string mediaHost, long? size,
        string? md5, bool canLoad)
    {
        Uri originalUrl = new($"https://{mediaHost}/original.png");
        Uri previewUrl = new($"https://{mediaHost}/preview.png");
        BooruPost sdk = new(new BooruPostId(sourceId, "42"), BooruFieldPresence.Media,
            Media: [new(BooruMediaRole.Original, originalUrl, ".png", size, ExpectedMd5: md5),
                new(BooruMediaRole.Preview, previewUrl)]);
        var result = BooruSdkMapper.Map(new BooruSearchSnapshot(new BooruSearchPage(sourceId, "cat", 1, [sdk], true)));
        Assert.Equal(BooruCallStatus.Ok, result.Status);
        BooruPostView post = Assert.Single(result.Value!.Posts);
        BooruResultRowView row = new(post) { Local = new(BooruLocalState.NotLoaded) };

        Assert.Equal(canLoad ? BooruOriginalAccess.Available : BooruOriginalAccess.Restricted, post.OriginalAccess);
        Assert.Equal(!canLoad, post.LacksOriginalIntegrityClaims);
        Assert.Equal(canLoad, row.CanLoad);
        Assert.False(row.CanRetry);
        Assert.True((row with { Load = BooruRowLoad.AlreadyQueued }).CanCancel);
        Assert.False(post.WithdrawsOriginal);
        Assert.Equal(previewUrl, post.PreviewUrl);
        Assert.Equal(originalUrl, post.Original?.Url);
        Assert.Same(sdk, post.ObservedPost);
        Assert.True(post.ObservationStamp > 0);
        Assert.Equal(post.OriginalAccess, BooruSdkMapper.Map(new BooruPostSnapshot(sdk)).Value!.OriginalAccess);
    }

    [Fact]
    public async Task ReopenedPageProjectsUnavailableAndRefusedOriginalsFromTheCatalog()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        stub.Add(new(4004, MissingSize: true));
        stub.Add(new(4003, MissingMd5: true));
        stub.Add(new(4002));
        stub.Add(new(4001));
        stub.Publish("cat_ears", 4004, 4003, 4002, 4001);
        BooruSearchView snapshot;

        using (DanbooruTestBinding binding = new(stub))
        {
            await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, paused: true);
            BooruWorkbenchServices services = host.BooruServices!;
            using BooruSearchModel search = new(services.Search, services.Queue, services.Previews, services.Clock);
            await BooruTestSupport.SearchAsync(search, "cat_ears");
            Assert.Equal(4, search.View.Rows.Length);
            foreach (string id in new[] { "4004", "4003" })
            {
                BooruResultRowView row = search.View.Rows.Single(row => row.Post.PostId == id);
                BooruPostView post = row.Post;
                Assert.Equal(BooruOriginalAccess.Restricted, post.OriginalAccess);
                Assert.True(post.LacksOriginalIntegrityClaims);
                Assert.False(row.CanLoad || row.CanRetry);
                await search.LoadOriginalAsync(id, BooruResultTarget.From(search.View, row));
                Assert.False(host.BooruComposition!.Originals.Snapshot().ContainsKey(id));
                BooruLoadResult load = await services.Queue.LoadOriginalAsync(post, BooruLoadOrigin.Search, CancellationToken.None);
                Assert.Equal((BooruLoadStatus.Restricted, nameof(BooruOriginalSelectionError.MissingIntegrityClaims)), (load.Status, load.Code));
                Assert.Equal(BooruOriginalDownloadState.Unavailable, host.BooruComposition.Originals.Snapshot()[id].State);
                Assert.Equal(BooruOriginalIntent.Unavailable, ReadCatalog(host).TryGetPost(post.Identity)!.OriginalIntent);
            }
            BooruPostView refused = search.View.Rows.Single(row => row.Post.PostId == "4002").Post;
            BooruCatalogStore catalog = host.BooruComposition!.Catalog;
            catalog.UpsertPost(BooruClaimMapper.Map(refused.Post, refused.SourceId, refused.Identity.InstanceId), DateTimeOffset.UtcNow);
            catalog.SetOriginalIntent(refused.Identity, BooruOriginalIntent.NotAdmitted);
            await search.RefreshLocalStatesAsync();
            search.SetLoadFilter(BooruLoadFilter.ToLoad);
            snapshot = search.View;
            AssertProjection(snapshot);
        }

        int requests = stub.MetadataRequests;
        using DanbooruTestBinding reopenedBinding = new(stub);
        await using DesktopSessionHost reopened = await StartAsync(profile.Path, stub, () => reopenedBinding.Binding, writeConfig: false);
        Assert.Empty(reopened.BooruComposition!.Originals.Snapshot());
        BooruWorkbenchServices reopenedServices = reopened.BooruServices!;
        using BooruSearchModel restored = new(reopenedServices.Search, reopenedServices.Queue, reopenedServices.Previews, reopenedServices.Clock);
        restored.Restore(snapshot, 1);
        await restored.RefreshLocalStatesAsync();
        AssertProjection(restored.View);
        Assert.Equal(requests, stub.MetadataRequests);
        Assert.Equal(0, stub.OriginalRequests + stub.SampleRequests);

        // Learning the missing MD5 for the same URL is enough. An unchanged, incomplete post stays restricted.
        stub.Add(new(4003));
        await BooruTestSupport.SearchAsync(restored, "cat_ears");
        await restored.RefreshLocalStatesAsync();
        Assert.Equal(BooruSearchStatus.Results, restored.View.Status);
        Assert.Equal(new[] { "4003", "4001" }, restored.View.VisibleRows.Select(row => row.Post.PostId));
        BooruResultRowView eligible = restored.View.VisibleRows[0];
        Assert.Equal((BooruLocalState.NotLoaded, BooruRowLoad.Idle), (eligible.LocalState, eligible.Load));
        Assert.True(eligible.CanLoad);
        Assert.False(eligible.CanRetry);
        BooruPostRecord previous = ReadCatalog(reopened).TryGetPost(eligible.Post.Identity)!;
        Assert.Equal(BooruOriginalIntent.Unavailable, previous.OriginalIntent);
        Assert.Null(previous.Post.Media.Single(media => media.Role == BooruPostClaimMediaRole.Original).ExpectedMd5);
        Assert.Equal(0, stub.OriginalRequests + stub.SampleRequests);

        await reopened.SetPausedAsync(true);
        await restored.LoadOriginalAsync(eligible.Post.PostId, BooruResultTarget.From(restored.View, eligible));
        Assert.Equal(1, reopened.BooruComposition.Originals.ActiveCount);
        Assert.Equal(BooruOriginalIntent.Requested, ReadCatalog(reopened).TryGetPost(eligible.Post.Identity)!.OriginalIntent);
        await reopened.SetPausedAsync(false);
        await WaitAsync(() => ReadCatalog(reopened).TryGetPost(eligible.Post.Identity)?.LocalAssetId is not null,
            "the original with restored MD5 to be linked");
        Assert.Equal(1, stub.OriginalRequests);
        Assert.Equal(0, stub.SampleRequests);

        static void AssertProjection(BooruSearchView view)
        {
            Assert.Equal("4001", Assert.Single(view.VisibleRows).Post.PostId);
            foreach (BooruResultRowView row in view.Rows.Where(row => row.Post.PostId is "4004" or "4003"))
            {
                Assert.Equal((BooruLocalState.Unavailable, BooruRowLoad.Restricted), (row.LocalState, row.Load));
                Assert.False(row.CanLoad || row.CanRetry);
            }
            BooruResultRowView refused = view.Rows.Single(row => row.Post.PostId == "4002");
            Assert.Equal((BooruLocalState.NotAdmitted, BooruRowLoad.Failed, BooruCodes.NotAdmitted),
                (refused.LocalState, refused.Load, refused.LoadCode));
            Assert.True(refused.CanRetry);
        }
    }

    [Fact]
    public async Task FreshMetadataReopensUnavailableOriginalButKeepsAnHttpFailureRetryable()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new() { RefuseOriginals = true };
        stub.Add(new(4011, MissingMd5: true));
        DanbooruStubPost refused = stub.Add(new(4012));
        stub.Add(new(4013, MissingMd5: true));
        stub.Publish("cat_ears", 4013, 4012, 4011);
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        BooruWorkbenchServices services = host.BooruServices!;
        BooruOriginalQueue originals = host.BooruComposition!.Originals;
        ControlledQueueRead queue = new(services.Queue);
        using BooruSearchModel search = new(services.Search, queue, services.Previews, services.Clock);
        BooruSearchTabs tabs = new(search);
        await BooruTestSupport.SearchAsync(search, "cat_ears");
        await WaitAsync(() => search.View.Rows.Length == 3 && search.View.Rows.All(row => row.LocalState == BooruLocalState.NotLoaded),
            "the three initial search results");
        BooruResultRowView loadable = Assert.Single(search.View.Rows, row => row.CanLoad);
        Assert.Equal(refused.PostId, loadable.Post.PostId);
        await search.LoadOriginalAsync(loadable.Post.PostId, BooruResultTarget.From(search.View, loadable));
        // Recreate the unavailable records left by an explicit admission through an older client.
        foreach (BooruResultRowView row in search.View.Rows.Where(row => row.Post.PostId is "4011" or "4013"))
        {
            Assert.False(row.CanLoad || row.CanRetry);
            BooruLoadResult load = await queue.LoadOriginalAsync(row.Post, BooruLoadOrigin.Search, CancellationToken.None);
            Assert.Equal((BooruLoadStatus.Restricted, nameof(BooruOriginalSelectionError.MissingIntegrityClaims)), (load.Status, load.Code));
        }
        await WaitAsync(() => originals.Snapshot().GetValueOrDefault("4012")?.State == BooruOriginalDownloadState.DownloadFailed,
            "the refused HTTP transfer");
        Assert.Equal(BooruOriginalDownloadState.Unavailable, originals.Snapshot()["4011"].State);

        DanbooruStubPost fresh = stub.Add(new(4014));
        stub.Publish("cat_ears", fresh.Id);
        stub.Add(new(4011));
        DanbooruStubPost revised = stub.Add(new(4012, Color: 0xFFD94A4A));
        stub.Add(new(4013, MissingSize: true));
        Assert.NotEqual(refused.OriginalUrl, revised.OriginalUrl);
        await BooruTestSupport.SearchAsync(search, "cat_ears");
        await search.RefreshLocalStatesAsync();
        Assert.Equal(BooruSearchStatus.Results, search.View.Status);
        search.SetLoadFilter(BooruLoadFilter.ToLoad);
        Assert.Equal(new[] { "4014", "4011" }, search.View.VisibleRows.Select(row => row.Post.PostId));
        Assert.All(search.View.VisibleRows, row => Assert.True(row.CanLoad));
        search.SetLoadFilter(BooruLoadFilter.All);
        BooruResultRowView incomplete = search.View.VisibleRows.Single(row => row.Post.PostId == "4013");
        Assert.Equal(BooruOriginalAccess.Restricted, incomplete.Post.OriginalAccess);
        Assert.True(incomplete.Post.LacksOriginalIntegrityClaims);
        Assert.NotNull(incomplete.Post.Original?.ExpectedMd5);
        Assert.Null(incomplete.Post.Original?.ExpectedSize);
        Assert.Equal((BooruLocalState.Unavailable, BooruRowLoad.Restricted), (incomplete.LocalState, incomplete.Load));
        Assert.False(incomplete.CanLoad || incomplete.CanRetry);
        BooruResultRowView failed = search.View.VisibleRows.Single(row => row.Post.PostId == "4012");
        Assert.Equal(revised.OriginalUrl, failed.Post.Original?.Url?.AbsoluteUri);
        Assert.Equal((BooruLocalState.DownloadFailed, BooruRowLoad.DownloadFailed), (failed.LocalState, failed.Load));
        Assert.False(failed.CanLoad);
        Assert.True(failed.CanRetry);
        Assert.Equal(refused.OriginalUrl, Assert.Single(stub.Requests,
            url => url.StartsWith("https://cdn.donmai.us/original/", StringComparison.Ordinal)));
        Assert.Equal(0, stub.SampleRequests);

        Assert.True(tabs.Add(copyCurrent: false) > 0);
        TaskCompletionSource<IReadOnlyDictionary<string, BooruResultLocalState>> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.ReadOverride = read.Task;
        Assert.True(tabs.Select(BooruSearchTabs.PrimaryId));
        Task pending = search.RefreshLocalStatesAsync();
        try
        {
            await AssertCommandsBlocked();
        }
        finally { read.TrySetException(new IOException("Cannot read the local queue.")); }
        await pending.WaitAsync(Deadline);
        await AssertCommandsBlocked();

        queue.ReadOverride = null;
        await search.RefreshLocalStatesAsync();
        failed = search.View.Rows.Single(row => row.Post.PostId == "4012");
        Assert.Equal(BooruLocalState.DownloadFailed, failed.LocalState);
        Assert.True(failed.CanRetry);
        Assert.False(failed.CanLoad);

        stub.Add(new(4012, Color: 0xFFD94A4A, MissingMd5: true));
        await BooruTestSupport.SearchAsync(search, "cat_ears");
        await search.RefreshLocalStatesAsync();
        failed = search.View.Rows.Single(row => row.Post.PostId == "4012");
        Assert.True(failed.Post.LacksOriginalIntegrityClaims);
        Assert.True(failed.Local.CanRetryStoredOriginal);
        Assert.Equal(BooruLocalState.DownloadFailed, failed.LocalState);
        Assert.True(failed.CanRetry);
        Assert.False(failed.CanLoad);

        stub.RefuseOriginals = false;
        await search.RetryOriginalAsync(failed.Post.PostId, BooruResultTarget.From(search.View, failed));
        await WaitAsync(() => originals.Snapshot().GetValueOrDefault("4012")?.State == BooruOriginalDownloadState.Linked,
            "the stored original to be linked after an explicit retry");
        Assert.Equal(new[] { refused.OriginalUrl, refused.OriginalUrl }, stub.Requests
            .Where(url => url.StartsWith("https://cdn.donmai.us/original/", StringComparison.Ordinal)));
        BooruResultRowView newHit = search.View.Rows.Single(row => row.Post.PostId == fresh.PostId);
        Assert.Equal((BooruRowLoad.Idle, BooruLocalState.NotLoaded), (newHit.Load, newHit.LocalState));
        Assert.True(newHit.CanLoad);
        await search.LoadOriginalAsync(newHit.Post.PostId, BooruResultTarget.From(search.View, newHit));
        await WaitAsync(() => originals.Snapshot().GetValueOrDefault(fresh.PostId)?.State == BooruOriginalDownloadState.Linked,
            "the newly discovered original to be linked");
        Assert.Equal(new[] { refused.OriginalUrl, refused.OriginalUrl, fresh.OriginalUrl }, stub.Requests
            .Where(url => url.StartsWith("https://cdn.donmai.us/original/", StringComparison.Ordinal)));
        Assert.Equal(0, stub.SampleRequests);

        async Task AssertCommandsBlocked()
        {
            BooruSearchView view = search.View;
            Assert.Equal(BooruLoadFilter.All, view.LoadFilter);
            BooruResultRowView row = view.VisibleRows.Single(hit => hit.Post.PostId == "4012");
            Assert.Equal(revised.OriginalUrl, row.Post.Original?.Url?.AbsoluteUri);
            Assert.Equal(BooruLocalState.Unknown, row.LocalState);
            Assert.False(row.CanLoad || row.CanRetry || row.CanCancel);
            BooruResultTarget target = BooruResultTarget.From(view, row);
            await search.LoadOriginalAsync(row.Post.PostId, target);
            await search.RetryOriginalAsync(row.Post.PostId, target);
            Assert.Equal(3, queue.LoadCalls);
            Assert.Equal(0, queue.RetryCalls);
            Assert.Equal(1, stub.OriginalRequests);
        }
    }

    [Fact]
    public async Task ListReportsTheStoredOriginalLengthAfterRetryWithRevisedSearchMetadata()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new() { RefuseOriginals = true };
        DanbooruStubPost original = stub.Add(new(4012));
        stub.Publish("cat_ears", original.Id);
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        BooruOriginalQueue queue = host.BooruComposition!.Originals;

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using BooruPage page = new(host.BooruServices!);
            BooruSearchModel search = page.Model.Search;
            Window window = new() { Content = page, Width = 1800, Height = 820 };
            try
            {
                window.Show();
                window.Activate();
                page.View.SetResultView(BooruResultView.List, save: false);
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(search, "cat_ears"));
                BooruComponentDispatcher.WaitUntil(() => search.View.Rows.Single().CanLoad, "the initial original");
                BooruResultRowView first = Assert.Single(search.View.Rows);
                Assert.Equal(original.OriginalUrl, first.Post.Original?.Url?.AbsoluteUri);
                Assert.Equal(393L, first.Post.Original?.ExpectedSize);
                Dispatcher.UIThread.RunJobs();
                BooruResultActionsTests.Click(Find<Button>(BooruWorkbenchView.LoadPrefix));
                BooruComponentDispatcher.Wait(WaitAsync(
                    () => queue.Snapshot().GetValueOrDefault("4012")?.State == BooruOriginalDownloadState.DownloadFailed,
                    "the HTTP refusal for the first original"));

                DanbooruStubPost revised = stub.Add(new(4012, Color: 0xFFD94A4A));
                Assert.NotEqual(original.OriginalUrl, revised.OriginalUrl);
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(search, "cat_ears"));
                BooruComponentDispatcher.Wait(search.RefreshLocalStatesAsync());
                BooruResultRowView failed = Assert.Single(search.View.Rows);
                Assert.Equal(first.Post.Identity, failed.Post.Identity);
                Assert.Equal(revised.OriginalUrl, failed.Post.Original?.Url?.AbsoluteUri);
                Assert.Equal(388L, failed.Post.Original?.ExpectedSize);
                Assert.Equal(BooruRowLoad.DownloadFailed, failed.Load);
                Dispatcher.UIThread.RunJobs();
                Button retry = Find<Button>(BooruWorkbenchView.RetryLoadPrefix);
                Assert.True(retry.IsEffectivelyEnabled);
                stub.RefuseOriginals = false;
                BooruResultActionsTests.Click(retry);

                BooruComponentDispatcher.Wait(WaitAsync(
                    () => queue.Snapshot().GetValueOrDefault("4012")?.State == BooruOriginalDownloadState.Linked
                        && search.View.Rows.Single().LocalState == BooruLocalState.Loaded,
                    "a linked original and confirmed local state in the result row"));
                BooruComponentDispatcher.Wait(search.RefreshLocalStatesAsync());
                Assert.Equal(revised.OriginalUrl, search.View.Rows.Single().Post.Original?.Url?.AbsoluteUri);

                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                TextBlock status = Find<TextBlock>("BooruListStatus:");
                Assert.True(status.IsEffectivelyVisible);
                Assert.Equal(Texts.T("booru.ui.tile.local") + " · 393 B", status.Text);
                Assert.Equal(status.Text, AutomationProperties.GetName(status));
                Assert.Equal(status.Text, ToolTip.GetTip(status));
                Assert.Contains("388 B", Find<TextBlock>(BooruWorkbenchView.DetailsPrefix).Text);
            }
            finally { window.Close(); }

            T Find<T>(string prefix) where T : Control => Assert.Single(
                page.GetVisualDescendants().OfType<T>(), control => control.Name == prefix + "4012");
        }, timeout: Deadline);

        BooruOriginalDownloadOutcome linked = queue.Snapshot()["4012"];
        BooruPostRecord record = Assert.Single(ReadCatalog(host).Posts);
        Assert.Equal(linked.AssetId, record.LocalAssetId);
        Assert.Equal(linked.LocalPath, record.LocalPath);
        Assert.Equal(393L, linked.Length);
        Assert.Equal(original.Original, File.ReadAllBytes(record.LocalPath!));
        Assert.Equal(new[] { original.OriginalUrl, original.OriginalUrl }, stub.Requests
            .Where(url => url.StartsWith("https://cdn.donmai.us/original/", StringComparison.Ordinal)));
        Assert.Equal(0, stub.SampleRequests);
        Assert.Empty(stub.Violations);
    }

    private sealed class ControlledQueueRead(IBooruQueuePort queue) : IBooruQueuePort
    {
        internal Task<IReadOnlyDictionary<string, BooruResultLocalState>>? ReadOverride { get; set; }
        internal int LoadCalls { get; private set; }
        internal int RetryCalls { get; private set; }
        public event Action? LocalStatesChanged
        {
            add => queue.LocalStatesChanged += value;
            remove => queue.LocalStatesChanged -= value;
        }

        public Task<IReadOnlyDictionary<string, BooruResultLocalState>> GetResultLocalStatesAsync(
            IReadOnlyList<BooruPostView> posts, CancellationToken token) => ReadOverride ?? queue.GetResultLocalStatesAsync(posts, token);

        public Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(IReadOnlyList<string> ids, CancellationToken token) =>
            queue.GetLocalStatesAsync(ids, token);

        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken token) =>
            LoadOriginalAsync(post, origin, null, token);

        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, string? query, CancellationToken token)
        {
            LoadCalls++;
            return queue.LoadOriginalAsync(post, origin, query, token);
        }

        public Task<BooruLoadResult> RetryOriginalAsync(string postId, CancellationToken token)
        {
            RetryCalls++;
            return queue.RetryOriginalAsync(postId, token);
        }
    }

    [Fact]
    public async Task APostLinkReadsExactlyThatPost()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        stub.Add(new(4242));
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, paused: true);
        BooruCallResult<BooruPostView> post = await host.BooruServices!.Search.ReadPostAsync("4242", CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(BooruCallStatus.Ok, post.Status);
        Assert.Equal("4242", post.Value!.PostId);
        Assert.Equal("https://danbooru.donmai.us/posts/4242.json", Assert.Single(stub.Requests));
        Assert.Equal(BooruCallStatus.NotFound,
            (await host.BooruServices.Search.ReadPostAsync("4243", CancellationToken.None).WaitAsync(Deadline)).Status);
    }

    [Fact]
    public async Task SavingSixHourWatcherIntervalUpdatesNextCheckWithoutRestart()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        stub.Add(new(5001));
        stub.Publish("cat_ears", 5001);
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, useProfileInterval: true);
        IBooruWatcherPort watchers = host.BooruServices!.Watchers;
        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.CreateAsync("cat_ears", CancellationToken.None)).Status);
        await WaitAsync(async () => (await watchers.ListAsync(CancellationToken.None)).Single() is
            { BaselineEstablished: true, Status: BooruWatcherStatus.Active }, "the automatic baseline check");
        BooruWatcherView before = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        DateTimeOffset lastCheck = Assert.IsType<DateTimeOffset>(before.LastCheckedAt);
        Assert.Equal(lastCheck.AddHours(1), before.NextCheckAt);

        Config draft = host.Config.Clone();
        draft.BooruWatcherIntervalMinutes = 360;
        await host.ApplySettingsAsync(draft).WaitAsync(Deadline);

        BooruWatcherView after = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        Assert.Equal(lastCheck.AddHours(6), after.NextCheckAt);
        string sixHours = Texts.T("booru.watcher.time.future", Texts.T("reader.date.unit.h", 6));
        Assert.Contains(Texts.T("booru.ui.watcher.nextCheck", sixHours),
            BooruWorkbenchView.FormatWatcherSchedule(after, showNext: true, now: lastCheck.AddMinutes(1)));
        Assert.Equal(1, stub.MetadataRequests);
        Assert.Equal(360, Config.LoadConfig(profile.Path).BooruWatcherIntervalMinutes);
    }

    [Fact]
    public async Task WatcherCommandsRoundTripThroughTheScheduler()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        stub.Add(new(5001));
        stub.Publish("cat_ears", 5001);
        using DanbooruTestBinding binding = new(stub);
        // F3: a globally paused session no longer checks watchers. Admitted originals stay visibly queued because
        // the stub holds their transfer, not because the session is paused.
        stub.HoldOriginals();
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        IBooruWatcherPort watchers = host.BooruServices!.Watchers;
        int changed = 0;
        watchers.Changed += () => Interlocked.Increment(ref changed);
        Assert.Empty(await watchers.ListAsync(CancellationToken.None));

        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.CreateAsync("cat_ears", CancellationToken.None)).Status);
        BooruWatcherCommandResult duplicate = await watchers.CreateAsync("cat_ears", CancellationToken.None);
        Assert.Equal((BooruWatcherCommandStatus.Rejected, BooruCodes.WatcherExists), (duplicate.Status, duplicate.Code));
        BooruWatcherView created = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        Assert.Equal("cat_ears", created.Query);
        Assert.True(Volatile.Read(ref changed) > 0);

        // The scheduler's own first check only sets the baseline ("from now"): nothing is queued.
        await WaitAsync(async () => (await watchers.ListAsync(CancellationToken.None)).Single() is
            { BaselineEstablished: true, Status: BooruWatcherStatus.Active }, "the automatic baseline check");
        Assert.Equal(1, stub.MetadataRequests);
        Assert.Equal(0, host.BooruComposition!.Originals.ActiveCount);
        BooruWatcherCommandResult manual = await watchers.CheckNowAsync(created.WatcherId, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal((BooruWatcherCommandStatus.Done, 0, 0), (manual.Status, manual.NewPosts, manual.Queued));

        // A paused watcher may be checked once and stays paused; new posts go to the shared queue.
        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.PauseAsync(created.WatcherId, CancellationToken.None)).Status);
        Assert.Equal(BooruWatcherStatus.Paused, Assert.Single(await watchers.ListAsync(CancellationToken.None)).Status);
        stub.Add(new(5003));
        stub.Add(new(5002));
        stub.Publish("cat_ears", 5003, 5002);
        BooruWatcherCommandResult found = await watchers.CheckNowAsync(created.WatcherId, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal((BooruWatcherCommandStatus.Done, 2, 2), (found.Status, found.NewPosts, found.Queued));
        BooruWatcherView paused = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        Assert.Equal((BooruWatcherStatus.Paused, 2), (paused.Status, paused.HitCount));
        Assert.Equal(2, host.BooruComposition.Originals.ActiveCount);

        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.ResumeAsync(created.WatcherId, CancellationToken.None)).Status);
        BooruWatcherView resumed = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        Assert.Equal(BooruWatcherStatus.Active, resumed.Status);
        Assert.NotNull(resumed.NextCheckAt);

        // Restart from now replaces the watcher with a fresh one for the same query.
        BooruWatcherCommandResult restarted = await watchers.RestartFromNowAsync(created.WatcherId, CancellationToken.None);
        Assert.Equal(BooruWatcherCommandStatus.Done, restarted.Status);
        BooruWatcherView fresh = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        Assert.NotEqual(created.WatcherId, fresh.WatcherId);
        Assert.Equal("cat_ears", fresh.Query);

        // Removal stops observation only: the queued originals and their findings stay.
        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.RemoveAsync(fresh.WatcherId, CancellationToken.None)).Status);
        Assert.Empty(await watchers.ListAsync(CancellationToken.None));
        BooruWatcherCommandResult gone = await watchers.CheckNowAsync(fresh.WatcherId, CancellationToken.None);
        Assert.Equal((BooruWatcherCommandStatus.Rejected, BooruCodes.WatcherRemoved), (gone.Status, gone.Code));
        Assert.Equal(2, host.BooruComposition.Originals.ActiveCount);
        Assert.Equal(2, ReadCatalog(host).Posts.Count(post => post.Findings.Any(finding => finding.Kind == BooruFindingKind.Watcher)));
        Assert.Equal(new[] { "https://danbooru.donmai.us/posts.json?tags=cat_ears&page=1&limit=20" },
            stub.Requests.Where(url => new Uri(url).AbsolutePath.EndsWith(".json", StringComparison.Ordinal)).Distinct());
        // Baseline, one manual check, the paused one-time check and at most the new watcher's own baseline.
        Assert.InRange(stub.MetadataRequests, 3, 4);
        Assert.Empty(stub.Violations);
    }

    [Fact]
    public async Task TheGlobalSessionPauseHoldsAutomaticWatcherChecksButAllowsCheckNow()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        stub.Add(new(5001));
        stub.Publish("cat_ears", 5001);
        stub.Publish("dog", 5001);
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding, paused: true);
        DanbooruWatcherScheduler scheduler = host.BooruComposition!.WatcherHost.Scheduler;
        Assert.True(scheduler.SessionPaused); // set from the confirmed session pause before the first pick
        IBooruWatcherPort watchers = host.BooruServices!.Watchers;
        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.CreateAsync("cat_ears", CancellationToken.None)).Status);
        BooruWatcherView created = Assert.Single(await watchers.ListAsync(CancellationToken.None));
        Assert.Null(await scheduler.RunNextAsync().WaitAsync(Deadline));
        Assert.Equal(0, stub.MetadataRequests);
        Assert.Equal(BooruWatcherCommandStatus.Done,
            (await watchers.CheckNowAsync(created.WatcherId, CancellationToken.None).WaitAsync(Deadline)).Status);
        Assert.True(scheduler.SessionPaused);
        Assert.Equal(1, stub.MetadataRequests);
        Assert.True(Assert.Single(await watchers.ListAsync(CancellationToken.None)).BaselineEstablished);

        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.CreateAsync("dog", CancellationToken.None)).Status);
        Assert.Null(await scheduler.RunNextAsync().WaitAsync(Deadline));
        Assert.Equal(1, stub.MetadataRequests);
        await host.SetPausedAsync(false).WaitAsync(Deadline);
        Assert.False(scheduler.SessionPaused);
        await WaitAsync(async () => (await watchers.ListAsync(CancellationToken.None)).Single(w => w.Query == "dog").BaselineEstablished,
            "the automatic baseline after resume");
        Assert.Equal(2, stub.MetadataRequests);
        await host.SetPausedAsync(true).WaitAsync(Deadline);
        Assert.True(scheduler.SessionPaused);
        Assert.Equal(BooruWatcherCommandStatus.Done,
            (await watchers.CheckNowAsync(created.WatcherId, CancellationToken.None).WaitAsync(Deadline)).Status);
        Assert.True(scheduler.SessionPaused);
        Assert.Equal(3, stub.MetadataRequests);
        Assert.Empty(stub.Violations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AProfileExclusiveOperationDrainsABlockedWatcherCheckBeforeItsDelegate(bool safeToResume)
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        stub.Add(new(5001));
        stub.Publish("cat_ears", 5001);
        using DanbooruTestBinding binding = new(stub);
        await using DesktopSessionHost host = await StartAsync(profile.Path, stub, () => binding.Binding);
        DanbooruWatcherScheduler scheduler = host.BooruComposition!.WatcherHost.Scheduler;
        Task entered = stub.HoldMetadata();
        Assert.True(scheduler.AddWatcher("cat_ears").Accepted);
        await entered.WaitAsync(Deadline); // the automatic baseline is in flight
        Assert.Equal(1, host.BooruProducers.Generation);

        bool checkEndedBeforeDelegate = false;
        string? watcherStateWhileSuspended = null;
        ProfileExclusiveOutcome<int> outcome = await host.RunWithProfileProducerExclusiveAsync(_ =>
        {
            checkEndedBeforeDelegate = scheduler.GetSnapshot().CheckingWatcherId is null
                && host.BooruProducers.Phase == BooruProducerPhase.Suspended;
            watcherStateWhileSuspended = Assert.Single(ReadCatalog(host).Watchers).State;
            return Task.FromResult(safeToResume ? ProfileExclusiveOutcome<int>.SafeToResume(0)
                : ProfileExclusiveOutcome<int>.RecoveryRequired(0));
        }).WaitAsync(Deadline);
        Assert.True(checkEndedBeforeDelegate);
        Assert.Equal(nameof(DanbooruWatcherState.Active), watcherStateWhileSuspended);
        stub.ReleaseMetadata();
        if (safeToResume)
        {
            Assert.Equal((BooruProducerPhase.Open, 2L), (host.BooruProducers.Phase, host.BooruProducers.Generation));
            await WaitAsync(() => scheduler.GetSnapshot().Watchers.Single().BaselineEstablished, "the replayed baseline");
            Assert.Equal(2, stub.MetadataRequests); // the cut request and exactly one replay
        }
        else
        {
            Assert.Equal(BooruProducerPhase.RecoveryRequired, host.BooruProducers.Phase);
            Assert.Equal(1, stub.MetadataRequests);
        }
        Assert.Empty(stub.Violations);
    }

    [Fact]
    public async Task ASchedulerLoadFaultIsShownWithItsCodeInsteadOfAnEmptyList()
    {
        using TempDirectory profile = new();
        await File.WriteAllTextAsync(Path.Combine(profile.Path, BooruCatalogStore.FileName), "{ not json");
        using MeowChan.Persistence.ProfileLease lease = MeowChan.Persistence.ProfileLease.Acquire(profile.Path);
        BooruCatalogStore catalog = new(profile.Path, lease);
        lease.Admission.CompleteStartup();
        await using DanbooruWatcherScheduler scheduler = new(catalog, new NoSearch(), new NoAdmission());
        scheduler.Load();
        Assert.Equal(BooruCodes.CatalogUnreadable, scheduler.GetSnapshot().FaultCode);
        using BooruSchedulerWatcherPort port = new(scheduler, catalog);
        BooruPortException fault = await Assert.ThrowsAsync<BooruPortException>(() => port.ListAsync(CancellationToken.None));
        Assert.Equal(BooruCodes.CatalogUnreadable, fault.Code);
        BooruWatcherCommandResult create = await port.CreateAsync("cat_ears", CancellationToken.None);
        Assert.Equal((BooruWatcherCommandStatus.Rejected, BooruCodes.CatalogUnreadable), (create.Status, create.Code));
        using BooruWatcherListModel model = new(port, TimeProvider.System);
        await model.RefreshAsync();
        Assert.Equal((BooruWatcherListStatus.Failed, BooruCodes.CatalogUnreadable), (model.View.Status, model.View.Code));
    }

    private sealed class NoSearch : IDanbooruWatcherSearchPort
    {
        public int MaximumPage => 5;
        public int PageSize => 20;
        public DateTimeOffset? GetProviderCooldownUntilUtc() => null;
        public IDanbooruWatcherSearchSession OpenCheck() => throw new InvalidOperationException("No check may run.");
    }

    private sealed class NoAdmission : IDanbooruWatcherAdmissionPort
    {
        public Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Nothing may be admitted.");
    }

    [Fact]
    public async Task ThePreviewPathRefusesUndeclaredHostsRedirectsAndNonImages()
    {
        using DanbooruStub stub = new();
        using DanbooruTestBinding binding = new(stub);
        using BooruPreviewHttp previews = new(binding.Transport, binding.Source, productVersion: "1.1.0");
        Assert.Null(await previews.LoadAsync(new Uri("https://evil.example/preview.jpg")));
        Assert.Null(await previews.LoadAsync(new Uri("http://cdn.donmai.us/180x180/x.jpg")));
        Assert.Null(await previews.LoadAsync(new Uri("https://cdn.donmai.us:8443/180x180/x.jpg")));
        Assert.Null(await previews.LoadAsync(new Uri("https://user:pass@cdn.donmai.us/180x180/x.jpg")));
        Assert.Empty(stub.Requests);
        Assert.Null(await previews.LoadAsync(new Uri("https://cdn.donmai.us/180x180/missing.jpg")));
        Assert.Single(stub.Requests);
        Assert.False(BooruPreviewHttp.LooksLikeImage("<html>"u8));
        Assert.True(BooruPreviewHttp.LooksLikeImage(DanbooruStub.Png(4, 4, 0xFF000000, 1)));
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => previews.LoadAsync(new Uri("https://cdn.donmai.us/180x180/x.jpg"), cancelled.Token));
    }

    private static BooruCatalogSnapshot ReadCatalog(DesktopSessionHost host) => host.BooruComposition!.Catalog.Read();

    internal static void SaveTestConfig(string profile, bool paused, bool confirmed = true)
    {
        string media = Path.Combine(profile, "media");
        // The fixture creates media directly below its private profile on the same filesystem.
        var config = new Config
        {
            DownloadPath = media, DownloadsPaused = paused, SaveUrlsOnExit = true,
            AutomaticUpdateChecks = false, MinimizeToTray = false, CloseToTray = false,
            MaxParallelDownloads = 1, RecheckTimer = 3600, MinimumFreeSpaceGiB = 0,
            StoredDownloadRoot = confirmed ? new(media, Assert.IsType<string>(DownloadVolumeIdentity.Read(profile))) : null
        };
        config.SaveConfig(profile);
    }

    internal static async Task<DesktopSessionHost> StartAsync(string profile, DanbooruStub stub, Func<BooruProviderBinding?> binding,
        bool paused = false, bool writeConfig = true, DanbooruWatcherSchedulerOptions? options = null,
        BooruProviderBinding[]? bindings = null, bool useProfileInterval = false)
    {
        if (writeConfig) SaveTestConfig(profile, paused);
        Directory.CreateDirectory(Path.Combine(profile, "media"));
        DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile, Array.Empty<IImageBoard>(),
            updateSessionFactory: (path, config) => new UpdateSession(path, config, stub.Client(), disableEnvironment: () => "1"))
        {
            BooruBindingForTests = bindings is null ? binding : null,
            BooruBindingsForTests = bindings,
            BooruSchedulerOptionsForTests = useProfileInterval ? null
                : options ?? new DanbooruWatcherSchedulerOptions { Interval = TimeSpan.FromMinutes(30), CheckStartSpacing = TimeSpan.Zero }
        });
        try
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            if (binding() is { } live && live.IsEnabled())
                await WaitAsync(() => host.BooruComposition != null, "the Danbooru composition");
            return host;
        }
        catch { await host.DisposeAsync(); throw; }
    }

    internal static Task WaitAsync(Func<bool> condition, string what) => WaitAsync(() => Task.FromResult(condition()), what);

    internal static async Task WaitAsync(Func<Task<bool>> condition, string what)
    {
        using CancellationTokenSource deadline = new(Deadline);
        while (!await condition())
        {
            if (deadline.IsCancellationRequested) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }
}
