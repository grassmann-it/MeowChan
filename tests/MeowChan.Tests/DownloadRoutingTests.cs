using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Boards.EightKun;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    private const string Url = "https://boards.4chan.org/g/thread/123";
    private static readonly ResourceId ThreadId = new("4chan", "g", "123");
    private static readonly byte[] Bytes = ChanImageFixture.Png;
    private static readonly string Md5 = Convert.ToBase64String(MD5.HashData(Bytes));

    [Fact]
    public void FrozenCaptureCopiesOnlyPostsAndAttachmentsWhoseDestinationsChange()
    {
        using TempDirectory directory = new();
        using StubImageBoard source = new();
        ProbeThread thread = new(source.Board, new Uri("https://stub.test/g/thread/123"));
        ResourceId id = new(source.Name, "g", "123");
        string oldRoot = Path.Combine(directory.Path, "old");
        string newRoot = Path.Combine(directory.Path, "new");
        string MediaPath(string root, string media) => StorageLayout.GetMediaPath(root, id.Source, id.Board, id.Thread!, media, ".png");

        var posts = Enumerable.Range(0, 300).Select(i =>
        {
            string media = (1000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new CapturedPost((123 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), i,
                PostFieldPresence.Html | PostFieldPresence.Attachments, Html: "observed",
                Attachments: i % 2 == 0 ? [new(0, media, Url: "https://stub.test/media.png", PlannedPath: MediaPath(oldRoot, media))] : []);
        }).ToArray();
        var snapshot = ArchiveCatalog.StampObservedAttachments(new(id, thread.Url, "", ThreadSourceState.Active,
            DateTimeOffset.UtcNow, StorageLayout.GetThreadDirectory(oldRoot, thread), posts));
        MethodInfo legacyRoute = typeof(BaseThread).GetMethod("RouteObservedCapture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = Assert.IsType<CapturedThreadSnapshot>(legacyRoute.Invoke(thread, [snapshot, oldRoot]));
        Assert.Equal(300, snapshot.Posts.Zip(original.Posts).Count(pair => !ReferenceEquals(pair.First, pair.Second)));
        Assert.Equal(150, snapshot.Posts.SelectMany(post => post.Attachments!)
            .Zip(original.Posts.SelectMany(post => post.Attachments!)).Count(pair => !ReferenceEquals(pair.First, pair.Second)));
        var same = thread.RouteFrozenObservedCapture(snapshot, oldRoot);
        Assert.Same(snapshot, same);
        Assert.Equal(300, same.Posts.Count);
        Assert.Equal(150, same.Posts.Sum(post => post.Attachments!.Count));

        // A prior admission retains its exact target when the default root moves.
        thread.RememberJournalDestination(new DownloadItem(new Uri("https://stub.test/media.png"),
            MediaPath(oldRoot, "1000"), source, thread, "1000"));
        var rebased = thread.RouteFrozenObservedCapture(snapshot, newRoot);
        var originalRebased = Assert.IsType<CapturedThreadSnapshot>(legacyRoute.Invoke(thread, [snapshot, newRoot]));
        int copiedPosts = 0, copiedAttachments = 0;
        for (int i = 0; i < snapshot.Posts.Count; i++)
        {
            CapturedPost before = snapshot.Posts[i], after = rebased.Posts[i];
            if (!ReferenceEquals(before, after)) copiedPosts++;
            if (before.Attachments!.Count == 0)
            {
                Assert.Same(before, after);
                continue;
            }
            CapturedAttachment previous = Assert.Single(before.Attachments), current = Assert.Single(after.Attachments!);
            if (!ReferenceEquals(previous, current)) copiedAttachments++;
            string expected = MediaPath(i == 0 ? oldRoot : newRoot, previous.MediaId!);
            Assert.Equal(MediaPath(oldRoot, previous.MediaId!), previous.PlannedPath);
            Assert.Equal(previous with { PlannedPath = expected }, current);
            Assert.Equal(Assert.Single(originalRebased.Posts[i].Attachments!), current);
        }
        Assert.Equal((149, 149), (copiedPosts, copiedAttachments));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public async Task SwitchAfterSnapshotPathsArePreparedBindsOnlyNewMediaToTheNewRoot(bool eightKun, bool capture, bool archived)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Path.Combine(downloads.Path, "a");
        string b = Path.Combine(downloads.Path, "b");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        await using ThreadContentRuntime? runtime = capture ? new(profile.Path, lease) : null;
        using RoutingTransport transport = new([777], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        IImageBoard provider = eightKun ? new EightKunImageBoard(client) : new FourChanImageBoard(client);
        string url = eightKun ? "https://8kun.top/g/res/123.html" : Url;
        ResourceId id = new(provider.Name, "g", "123");
        string oldPath = StorageLayout.GetMediaPath(a, id.Source, id.Board, "123", "777", ".png");
        string newPath = StorageLayout.GetMediaPath(b, id.Source, id.Board, "123", "778", ".png");
        string stalePath = StorageLayout.GetMediaPath(a, id.Source, id.Board, "123", "778", ".png");
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([provider], queue, a, TimeSpan.FromHours(1), 60,
            persistSession: false, contentRuntime: runtime, workStore: work);
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync(url)).Thread!;
        await TestWait.UntilAsync(() => work.LoadMedia(url, 1).Any(item => item.Status == MediaWorkStatus.Succeeded));
        Assert.Equal(oldPath, Assert.Single(work.LoadMedia(url, 1)).DestinationPath);
        await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);

        TaskCompletionSource prepared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        registry.BeforeChanMediaAdmission = token =>
        {
            prepared.TrySetResult();
            return release.Task.WaitAsync(token);
        };
        transport.SetSnapshot([777, 778], archived);
        Task check = thread.checkThreadAsync(queue);
        try
        {
            await prepared.Task.WaitAsync(TestWait.Timeout);
            Assert.Single(work.LoadMedia(url, 1));
            await registry.ApplyOptionsAsync(new SessionOptions { DownloadPath = b, RecheckInterval = TimeSpan.FromHours(1) },
                persistSession: false).WaitAsync(TestWait.Timeout);
        }
        finally
        {
            release.TrySetResult();
            await check.WaitAsync(TestWait.Timeout);
        }

        await TestWait.UntilAsync(() => work.LoadMedia(url, 1).Count(item => item.Status == MediaWorkStatus.Succeeded) == 2);
        Assert.Equal(new[] { oldPath, newPath }, work.LoadMedia(url, 1).OrderBy(item => item.MediaIdentifier).Select(item => item.DestinationPath));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(oldPath));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(newPath));
        Assert.False(File.Exists(stalePath));
        if (archived)
        {
            string json = Assert.Single(work.LoadResources()).FinalSnapshotJson!;
            CapturedThreadSnapshot final = Assert.IsType<CapturedThreadSnapshot>(JsonSerializer.Deserialize<CapturedThreadSnapshot>(json));
            Assert.Equal(new[] { oldPath, newPath }, final.Posts.Select(post => Assert.Single(post.Attachments!).PlannedPath));
        }
        if (runtime != null)
        {
            Assert.Equal(new[] { oldPath, newPath }, (await runtime.Catalog.GetDecisionsAsync(id))
                .OrderBy(item => item.Metadata.Key.MediaId).Select(item => item.Metadata.DestinationPath));
            await using ArchiveReader reader = await runtime.OpenReaderAsync();
            ArchivedThreadView stored = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(id));
            Assert.Equal(new[] { oldPath, newPath }, stored.GetPosts().Select(post => Assert.Single(post.Attachments!).PlannedPath));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryingCaptureAndSelectionKeepsOnlyAPreviouslyCommittedPath(bool captureCommitted)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Path.Combine(downloads.Path, "a");
        string b = Path.Combine(downloads.Path, "b");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        using RoutingTransport transport = new([777], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = CreateRegistry(client, a, lease, runtime, work, queue);
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync(Url)).Thread!;
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.Status == MediaWorkStatus.Succeeded));
        await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
        transport.SetSnapshot([777, 778]);
        int writes = 0;
        runtime.Catalog.BeforeWriteDispatchForTests = _ =>
        {
            if (Interlocked.Increment(ref writes) != 1 || !captureCommitted)
                throw new IOException("Fixture storage failure.");
        };
        try { await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout); }
        finally { runtime.Catalog.BeforeWriteDispatchForTests = null; }
        Assert.Single(await runtime.Catalog.GetDecisionsAsync(ThreadId));
        Assert.Single(work.LoadMedia(Url, 1));
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        Assert.Equal(captureCommitted ? 2 : 1, (await reader.ReadThreadAsync(ThreadId))!.PostCount);

        await registry.ApplyOptionsAsync(new SessionOptions { DownloadPath = b, RecheckInterval = TimeSpan.FromHours(1) },
            persistSession: true).WaitAsync(TestWait.Timeout);
        transport.NotModified = true;
        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Count(item => item.Status == MediaWorkStatus.Succeeded) == 2);

        string expected = FilePath(captureCommitted ? a : b, 778);
        Assert.Equal(expected, work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "778").DestinationPath);
        Assert.Equal(expected, (await runtime.Catalog.GetDecisionsAsync(ThreadId))
            .Single(item => item.Metadata.Key.MediaId == "778").Metadata.DestinationPath);
        Assert.Equal(expected, Assert.Single((await reader.ReadThreadAsync(ThreadId))!.GetPosts()
            .Single(post => post.PostId == "124").Attachments!).PlannedPath);
    }

    [Fact]
    public async Task UnconfirmedFirstJournalEntryKeepsItsPathAfterTheDownloadRootChanges()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Path.Combine(downloads.Path, "a");
        string b = Path.Combine(downloads.Path, "b");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        using RoutingTransport transport = new([777], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.VolumeOverride = path => path == ThreadDirectory(a) ? null : DownloadVolumeIdentity.Read(path);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, a, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work);
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync(Url)).Thread!;
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.Status == MediaWorkStatus.NeedsIntervention));
        await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
        MediaWork unconfirmed = Assert.Single(work.LoadMedia(Url, 1));
        Assert.Equal(FilePath(a, 777), unconfirmed.DestinationPath);
        Assert.Null(unconfirmed.TargetVolume);

        await registry.ApplyOptionsAsync(new SessionOptions { DownloadPath = b, RecheckInterval = TimeSpan.FromHours(1) },
            persistSession: false).WaitAsync(TestWait.Timeout);
        transport.SetSnapshot([777, 778]);
        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "778" && item.Status == MediaWorkStatus.Succeeded));
        Assert.Equal(unconfirmed, Assert.Single(work.LoadMedia(Url, 1), item => item.MediaIdentifier == "777"));
        Assert.False(transport.Requests.ContainsKey("777"));
        Assert.False(File.Exists(FilePath(b, 777)));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(b, 778)));
    }

    [Fact]
    public async Task ActiveThreadRoutesNewFindsWhileOldTargetsAreBlockedAndResumesOldJobsAfterRestart()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Path.Combine(downloads.Path, "a");
        string b = Path.Combine(a, "nested-b");
        Directory.CreateDirectory(b);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstRun = 1;
        int blockedA = 0;
        using RoutingTransport transport = new([776, 777, 778], async (media, token) =>
        {
            if (Volatile.Read(ref firstRun) == 1)
            {
                if (media == "777") return HttpStatusCode.NotFound;
                if (media == "778")
                {
                    running.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
            }
            return HttpStatusCode.OK;
        });
        using HttpClient client = new(transport, disposeHandler: false);
        DateTimeOffset? retryDue;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore work = new(profile.Path, lease);
            await using ThreadContentRuntime runtime = new(profile.Path, lease);
            await using DownloadQueue queue = new(3, 1L << 30);
            queue.TargetGate.ProbeOverride = (path, _, _, _) => Task.FromResult(
                path == ThreadDirectory(a) && Volatile.Read(ref blockedA) == 1 ? "target-unavailable" : (string?)null);
            await using Registry registry = CreateRegistry(client, a, lease, runtime, work, queue);
            await registry.StartAsync(lease);
            IThread thread = (await registry.AddAsync(Url)).Thread!;
            await running.Task.WaitAsync(TestWait.Timeout);
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "776" && item.Status == MediaWorkStatus.Succeeded)
                && work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "777" && item.Status == MediaWorkStatus.Waiting));
            retryDue = work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "777").DueAt;
            Assert.NotNull(retryDue);

            await registry.ApplyOptionsAsync(new SessionOptions { DownloadPath = b, RecheckInterval = TimeSpan.FromHours(1), MaxParallelDownloads = 3,
                BandwidthBytesPerSecond = 1L << 30 }, persistSession: true);
            Volatile.Write(ref blockedA, 1);
            transport.SetSnapshot([776, 777, 778, 779]);
            await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "779" && item.Status == MediaWorkStatus.Succeeded));
            Assert.Equal(ThreadDirectory(a), Assert.Single(queue.TargetWaitStates).Path);
            Assert.Equal(a, Assert.Single(work.LoadResources()).OutputRoot);
            Assert.Equal(FilePath(a, 778), work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "778").DestinationPath);
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(b, 779)));
            Assert.Equal(retryDue, work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "777").DueAt);
            await registry.StopAsync().WaitAsync(TestWait.Timeout);
        }

        Volatile.Write(ref firstRun, 0);
        transport.SetSnapshot([776, 777, 778, 779, 780]);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore work = new(profile.Path, lease);
            await using ThreadContentRuntime runtime = new(profile.Path, lease);
            await using DownloadQueue queue = new(3, 1L << 30);
            queue.TargetGate.ProbeOverride = (path, _, _, _) => Task.FromResult(
                path == ThreadDirectory(a) && Volatile.Read(ref blockedA) == 1 ? "target-unavailable" : (string?)null);
            await using Registry registry = CreateRegistry(client, b, lease, runtime, work, queue);
            using (FileStream oldManifest = new(Path.Combine(ThreadDirectory(a), MediaStore.ManifestFileName),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAnyAsync<IOException>(() => MediaAssetReader.OpenAsync(ThreadDirectory(a)));
                await registry.StartAsync(lease);
                await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "780" && item.Status == MediaWorkStatus.Succeeded));
                Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(b, 780)));
                Assert.Equal(ThreadDirectory(a), Assert.Single(queue.TargetWaitStates).Path);
                Assert.False(File.Exists(FilePath(a, 778)));
                Assert.Equal(1, transport.Requests["778"]);
                await using ArchiveReader lockedReader = await runtime.OpenReaderAsync();
                ArchiveHtmlExportResult partial = await ArchiveHtmlExporter.ExportAsync(lockedReader, ThreadId,
                    Path.Combine(profile.Path, "export-while-locked"));
                Assert.Equal(1, partial.FileCount);
                Assert.Equal(3, partial.Omissions.Count);
                Assert.Equal(2, (await File.ReadAllTextAsync(partial.IndexPath)).Split("class=\"thumb\" href=\"media/").Length - 1);
            }

            Volatile.Write(ref blockedA, 0);
            await queue.CheckTargetsAsync();
            IThread thread = Assert.Single(registry.Threads);
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "778" && item.Status == MediaWorkStatus.Succeeded));
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(a, 778)));
            Assert.Equal(retryDue, work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "777").DueAt);
            Assert.Equal(1, registry.RetryMissingMedia(thread));
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Count(item => item.Status == MediaWorkStatus.Succeeded) == 5);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(1, transport.Requests["776"]);
            Assert.Equal(2, transport.Requests["777"]);
            Assert.Equal(2, transport.Requests["778"]);
            Assert.Equal(1, transport.Requests["779"]);
            Assert.Equal(1, transport.Requests["780"]);
            Assert.False(File.Exists(FilePath(b, 777)));
            Assert.False(File.Exists(FilePath(b, 778)));
        }

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ArchivedThreadView archived = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(ThreadId));
        Assert.Equal(new[] { ThreadDirectory(a), ThreadDirectory(b) }.Order(StringComparer.Ordinal), archived.MediaDirectories);
        Assert.Equal(new[] { Path.Combine(a, "4chan", "g"), Path.Combine(b, "4chan", "g") }.Order(StringComparer.Ordinal),
            (await reader.GetBoardMediaDirectoriesAsync(new("4chan", "g"))).Order(StringComparer.Ordinal));
        MediaAssetSnapshot[] manifests = await Task.WhenAll(archived.MediaDirectories.Select(path => MediaAssetReader.OpenAsync(path)));
        foreach (CapturedPost post in archived.Posts)
        {
            CapturedAttachment attachment = Assert.Single(post.Attachments!);
            ResolvedMediaAttachment resolved = Assert.IsType<ResolvedMediaAttachment>(MediaAttachmentResolver.Resolve(manifests, ThreadId, post.PostId, attachment));
            int media = int.Parse(attachment.MediaId!, System.Globalization.CultureInfo.InvariantCulture);
            string expected = FilePath(media >= 779 ? b : a, media);
            Assert.Equal(expected, resolved.Asset.Path);
            Assert.Equal(expected, attachment.PlannedPath);
        }
        ArchiveHtmlExportResult exported = await ArchiveHtmlExporter.ExportAsync(reader, ThreadId, Path.Combine(profile.Path, "export"));
        Assert.Equal(1, exported.FileCount);
        Assert.Empty(exported.Omissions);
        Assert.Equal(5, (await File.ReadAllTextAsync(exported.IndexPath)).Split("class=\"thumb\" href=\"media/").Length - 1);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(exported.Directory, "media")))));
    }

    [Fact]
    public async Task DueChanRetryAfterRestartWaitsForItsJournaledVolumeAtTheSamePath()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Path.Combine(downloads.Path, "a");
        string b = Path.Combine(downloads.Path, "b");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        string volumeA = Assert.IsType<string>(DownloadVolumeIdentity.Read(a));
        BudgetTime clock = new();
        bool restarted = false;
        using RoutingTransport transport = new([777], (_, _) =>
            Task.FromResult(restarted ? HttpStatusCode.OK : HttpStatusCode.NotFound));
        using HttpClient client = new(transport, disposeHandler: false);
        MediaWork accepted;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore work = new(profile.Path, lease);
            await using ThreadContentRuntime runtime = new(profile.Path, lease);
            await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
            queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
            await using Registry registry = CreateRegistry(client, a, lease, runtime, work, queue);
            await registry.StartAsync(lease);
            await registry.AddAsync(Url);
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(media => media.Status == MediaWorkStatus.Waiting));
            accepted = Assert.Single(work.LoadMedia(Url, 1));
            Assert.Equal(volumeA, accepted.TargetVolume);
            Assert.Equal(FilePath(a, 777), accepted.DestinationPath);
            await registry.ApplyOptionsAsync(new SessionOptions { DownloadPath = b, RecheckInterval = TimeSpan.FromHours(1),
                MaxParallelDownloads = 1, BandwidthBytesPerSecond = 1L << 30 }, persistSession: true);
            await registry.StopAsync().WaitAsync(TestWait.Timeout);
        }

        restarted = true;
        clock.Advance(accepted.DueAt!.Value - clock.GetUtcNow());
        transport.SetSnapshot([777, 778]);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore work = new(profile.Path, lease);
            await using ThreadContentRuntime runtime = new(profile.Path, lease);
            await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
            int replaced = 1;
            queue.TargetGate.VolumeOverride = path => path == ThreadDirectory(a) && Volatile.Read(ref replaced) == 1
                ? "exposed-parent" : DownloadVolumeIdentity.Read(path);
            // Both paths otherwise look writable and have room; only identity may block A.
            queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
            await using Registry registry = CreateRegistry(client, b, lease, runtime, work, queue);
            await registry.StartAsync(lease);
            await TestWait.UntilAsync(() => queue.TargetWaitStates.Any(entry => entry.Path == ThreadDirectory(a))
                && work.LoadMedia(Url, 1).Any(media => media.MediaIdentifier == "778" && media.Status == MediaWorkStatus.Succeeded));
            Assert.Equal("target-unavailable", Assert.Single(queue.TargetWaitStates).Reason);
            Assert.Equal(accepted, work.LoadMedia(Url, 1).Single(media => media.MediaIdentifier == "777"));
            Assert.Equal(1, transport.Requests["777"]);
            Assert.False(Directory.Exists(ThreadDirectory(a)));
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(b, 778)));

            Volatile.Write(ref replaced, 0);
            await queue.CheckTargetsAsync();
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).All(media => media.Status == MediaWorkStatus.Succeeded));
            Assert.Equal(2, transport.Requests["777"]);
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(a, 777)));
            Assert.False(File.Exists(FilePath(b, 777)));
        }
    }

    [Fact]
    public async Task LegacyJournalAndCandidateOnlyAdmissionsKeepTheirPathsWhenRestoredWithNewDefault()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Path.Combine(downloads.Path, "a");
        string b = Path.Combine(downloads.Path, "b");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        await runtime.Catalog.RegisterThreadAsync(new ArchiveThreadRegistration(ThreadId, Url, "Legacy", ThreadDirectory(a), false));
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = a, Generation = 1, IsThread = true, Intent = WorkIntent.Watching });
        DateTimeOffset due = DateTimeOffset.UtcNow.AddHours(-1);
        Assert.True(work.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "777", DestinationPath = FilePath(a, 777),
            DownloadUrl = "https://i.4cdn.org/g/777.png", OriginalFileName = "fixture.png", ExpectedSize = Bytes.Length, ExpectedMd5 = Md5,
            Attempts = 1, ConsecutiveNotFound = 1, HttpStatus = 404, Status = MediaWorkStatus.Waiting, DueAt = due, ManualAttempt = true
        }));
        await runtime.Catalog.GetOrCreateDecisionAsync(new CandidateMetadata(new CandidateKey(ThreadId, "778"),
            new Uri("https://i.4cdn.org/g/778.png"), FilePath(a, 778), Bytes.Length, Md5, "fixture.png", extension: ".png"), runtime.Rules);
        await new SessionStore(profile.Path, lease).SaveAsync(new SessionSnapshot { ThreadUrls = [Url] });
        using RoutingTransport transport = new([777, 778, 779], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(2, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = CreateRegistry(client, b, lease, runtime, work, queue);
        await registry.StartAsync(lease);
        IThread thread = Assert.Single(registry.Threads);
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Count(item => item.Status == MediaWorkStatus.Succeeded) == 2);
        MediaWork waiting = work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "777");
        Assert.Equal(due, waiting.DueAt);
        Assert.Equal(1, waiting.Attempts);
        Assert.Equal(FilePath(a, 777), waiting.DestinationPath);
        Assert.False(transport.Requests.ContainsKey("777"));
        Assert.Equal(FilePath(a, 778), (await runtime.Catalog.GetDecisionsAsync(ThreadId)).Single(item => item.Metadata.Key.MediaId == "778").Metadata.DestinationPath);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(a, 778)));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(b, 779)));
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView archived = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(ThreadId));
        Assert.Empty(archived.Posts);
        Assert.Contains(ThreadDirectory(b), archived.MediaDirectories);
        Assert.Equal(0, registry.RetryMissingMedia(thread, "777"));
        string volume = Assert.IsType<string>(DownloadVolumeIdentity.Read(ThreadDirectory(a)));
        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
        {
            Assert.Equal(0, registry.RetryMissingMediaAdmitted(thread, "777", admission,
                new Dictionary<MediaWork, string> { [waiting] = "stale-volume" }));
            Assert.Equal(waiting, work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "777"));
            Assert.Equal(1, registry.RetryMissingMediaAdmitted(thread, "777", admission,
                new Dictionary<MediaWork, string> { [waiting] = volume }));
        }
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).All(item => item.Status == MediaWorkStatus.Succeeded));
        Assert.Equal(volume, work.LoadMedia(Url, 1).Single(item => item.MediaIdentifier == "777").TargetVolume);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(a, 777)));
        Assert.False(File.Exists(FilePath(b, 777)));
        Assert.False(File.Exists(FilePath(b, 778)));
    }

    private static Registry CreateRegistry(HttpClient client, string outputRoot, ProfileLease lease, ThreadContentRuntime runtime,
        WorkStateStore work, DownloadQueue queue) =>
        new(new[] { new FourChanImageBoard(client) }, queue, outputRoot, TimeSpan.FromHours(1), 60,
            new SessionStore(lease.ProfileDirectory, lease), contentRuntime: runtime, workStore: work);

    private static string FilePath(string root, int media) => Path.Combine(ThreadDirectory(root), $"{media}.png");
    private static string ThreadDirectory(string root) => StorageLayout.GetThreadDirectory(root, "4chan", "g", "123");

    private sealed class RoutingTransport : HttpMessageHandler
    {
        private readonly Func<string, CancellationToken, Task<HttpStatusCode>> _status;
        private string _snapshot = string.Empty;
        internal bool NotModified { get; set; }
        internal ConcurrentDictionary<string, int> Requests { get; } = new(StringComparer.Ordinal);

        internal RoutingTransport(int[] media, Func<string, CancellationToken, Task<HttpStatusCode>> status)
        {
            _status = status;
            SetSnapshot(media);
        }

        internal void SetSnapshot(int[] media, bool archived = false) => Volatile.Write(ref _snapshot, JsonSerializer.Serialize(new
        {
            posts = media.Select((id, index) => new { no = 123 + index, com = "fixture", tim = id, ext = ".png",
                filename = "fixture", fsize = Bytes.Length, md5 = Md5, archived = archived && index == 0 ? 1 : 0 })
        }));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/boards.json") return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(request.RequestUri.Host == "8kun.top"
                    ? """[{"uri":"g","title":"Technology"}]""" : """{"boards":[{"board":"g","title":"Technology"}]}""") };
            if (path.EndsWith(".json", StringComparison.Ordinal)) return NotModified
                ? new HttpResponseMessage(HttpStatusCode.NotModified)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Volatile.Read(ref _snapshot)) };
            string media = Path.GetFileNameWithoutExtension(path);
            Requests.AddOrUpdate(media, 1, (_, count) => count + 1);
            return new HttpResponseMessage(await _status(media, cancellationToken)) { Content = new ByteArrayContent(Bytes) };
        }
    }
}
