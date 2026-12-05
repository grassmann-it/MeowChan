using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Boards.EightKun;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ContentRuntimeTests
{
    private const string Url = "https://boards.4chan.org/g/thread/123";
    private static readonly ResourceId Id = new ResourceId("4chan", "g", "123");

    [Fact]
    public async Task ExplicitTerminalRetrySavesMissingSelectedMediaWithoutRefetchingOrReevaluatingExclusions()
    {
        using TempDirectory profile = new TempDirectory();
        using ContentTransport transport = new ContentTransport
        {
            MediaStatus = HttpStatusCode.Forbidden,
            Json = ThreadJson(new { no = 123, archived = 1, com = "terminal", tim = 777, ext = ".png", filename = "image",
                fsize = ContentTransport.Payload.Length, md5 = Convert.ToBase64String(MD5.HashData(ContentTransport.Payload)) },
                new { no = 124, tim = 778, ext = ".webm", filename = "excluded", fsize = 4 })
        };
        using HttpClient client = new(transport, disposeHandler: false);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new ThreadContentRuntime(profile.Path, lease);
        await runtime.InitializeAsync();
        await runtime.Rules.SaveAsync(new[] { new MediaRule(MediaRuleScope.Global,
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { ".png" })) });
        await using DownloadQueue queue = new DownloadQueue(1, 1L << 30);
        await using Registry registry = Registry(client, queue, Path.Combine(profile.Path, "media"), runtime);
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync(Url)).Thread!;
        await TestWait.UntilAsync(() => thread.MediaFailures.Count == 1);
        Assert.Equal(ThreadSourceState.Archived, thread.SourceState);
        Assert.Equal(1, thread.GetSnapshot(new DownloadCounts()).Content!.ExcludedMedia);
        int metadataRequests = transport.ThreadRequests;
        await runtime.Rules.SaveAsync(Array.Empty<MediaRule>());
        transport.MediaStatus = HttpStatusCode.OK;
        Assert.Equal(1, registry.RetryMissingMedia(thread));
        await TestWait.UntilAsync(() => thread.DownloadedMediaCount == 1 && thread.MediaFailures.Count == 0);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(metadataRequests, transport.ThreadRequests);
        Assert.Equal(1, thread.GetSnapshot(new DownloadCounts()).Content!.ExcludedMedia);
        Assert.Equal(2, transport.MediaRequests);
    }

    [Fact]
    public async Task ExclusionSurvivesRuleChangesRemoveRestartAnd404WhileNewMediaUsesNewRules()
    {
        using TempDirectory profile = new TempDirectory();
        using ContentTransport transport = new ContentTransport { Json = ThreadJson(Post(123, "first", 777)) };
        using HttpClient client = new(transport, disposeHandler: false);
        string output = Path.Combine(profile.Path, "media");
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ThreadContentRuntime runtime = new ThreadContentRuntime(profile.Path, lease);
            await runtime.InitializeAsync();
            await runtime.Rules.SaveAsync(new[] { new MediaRule(MediaRuleScope.Global, types: new MediaTypeSelection(MediaTypeSelectionMode.Selected)) });
            await using DownloadQueue queue = new DownloadQueue(2, 1L << 30);
            await using Registry registry = Registry(client, queue, output, runtime);
            await registry.StartAsync(lease);
            IThread thread = (await registry.AddAsync(Url)).Thread!;
            await TestWait.UntilAsync(() => thread.GetSnapshot(new DownloadCounts()).Content?.ExcludedMedia == 1);
            await thread.StopMonitoringAsync();
            Assert.Equal(ThreadActivity.Finished, thread.Activity);
            Assert.Equal(0, thread.DownloadedMediaCount);
            Assert.Equal(0, transport.MediaRequests);
            await runtime.Rules.SaveAsync(Array.Empty<MediaRule>());
            transport.Json = ThreadJson(Post(123, "changed", 777), Post(124, "new", 778));
            await thread.checkThreadAsync(queue);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(1, transport.MediaRequests);
            Assert.Equal(1, thread.GetSnapshot(new DownloadCounts()).Content!.ExcludedMedia);
            Assert.Equal(1, thread.DownloadedMediaCount);
            Assert.Equal(ThreadActivity.Finished, thread.Activity);
            await registry.RemoveThreadAsync(thread);
        }
        transport.Status = HttpStatusCode.NotFound;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ThreadContentRuntime runtime = new ThreadContentRuntime(profile.Path, lease);
            await runtime.InitializeAsync();
            await using DownloadQueue queue = new DownloadQueue(2, 1L << 30);
            await using Registry registry = Registry(client, queue, output, runtime);
            await registry.StartAsync(lease);
            IThread restored = (await registry.AddAsync(Url)).Thread!;
            await TestWait.UntilAsync(() => restored.SourceState == ThreadSourceState.NotFound && restored.DownloadedMediaCount == 1);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(1, transport.MediaRequests);
            Assert.Equal(1, restored.DownloadedMediaCount);
            Assert.Equal(1, restored.GetSnapshot(new DownloadCounts()).Content!.ExcludedMedia);
        }
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ArchivedThreadView archived = (await reader.ReadThreadAsync(Id))!;
        Assert.Equal(new[] { "changed", "new" }, archived.GetPosts().Select(post => post.Html));
        MediaAssetSnapshot assets = await MediaAssetReader.OpenAsync(archived.Summary.MediaDirectory);
        MediaAssetReference asset = Assert.Single(assets.GetPage());
        await using Stream stream = await assets.OpenVerifiedReadAsync(asset.AssetId);
        Assert.Equal(ContentTransport.Payload.Length, stream.Length);
    }

    [Fact]
    public async Task CaptureFailureDoesNotBlockDownloadsAndRetriedTerminalSnapshotKeepsMissingPosts()
    {
        using TempDirectory profile = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new ThreadContentRuntime(profile.Path, lease);
        await runtime.InitializeAsync();
        Sql(profile.Path, "CREATE TRIGGER fail_capture BEFORE INSERT ON archive_posts BEGIN SELECT RAISE(ABORT, 'Fixture capture failure'); END;");
        using ContentTransport transport = new ContentTransport { Json = ThreadJson(Post(123, "retained", 777)) };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new DownloadQueue(1, 1L << 30);
        await using Registry registry = Registry(client, queue, Path.Combine(profile.Path, "media"), runtime);
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync(Url)).Thread!;
        await TestWait.UntilAsync(() => thread.GetSnapshot(new DownloadCounts()).Content?.CaptureFailure != null);
        // Capture failure is published before durable selection/admission. Stopping at that point
        // legitimately cancels work not yet admitted, so await the intended successful transfer.
        await TestWait.UntilAsync(() => thread.DownloadedMediaCount == 1);
        Assert.NotNull(thread.GetSnapshot(new DownloadCounts()).Content?.CaptureFailure);
        await thread.StopMonitoringAsync();
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(1, thread.DownloadedMediaCount);
        transport.Json = ThreadJson(new { no = 124, com = "later", archived = 1 });
        await thread.checkThreadAsync(queue);
        Assert.Equal(ThreadSourceState.Archived, thread.SourceState);
        Assert.NotNull(thread.GetSnapshot(new DownloadCounts()).Content!.CaptureFailure);
        Sql(profile.Path, "DROP TRIGGER fail_capture;");
        await thread.checkThreadAsync(queue); // Terminal paths retry pending content without fetching another snapshot.
        Assert.Null(thread.GetSnapshot(new DownloadCounts()).Content!.CaptureFailure);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ArchivedThreadView archive = (await reader.ReadThreadAsync(Id))!;
        Assert.Equal(new[] { "retained", "later" }, archive.GetPosts().OrderBy(post => post.PostId).Select(post => post.Html));
    }

    [Fact]
    public async Task RestoredLegacyWatchNeedsExplicitCaptureOptInAndNoPostIsInventedFromMedia()
    {
        using TempDirectory profile = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        SessionStore sessions = new SessionStore(profile.Path, lease);
        await sessions.SaveAsync(new SessionSnapshot { ThreadUrls = new[] { Url } });
        await using ThreadContentRuntime runtime = new ThreadContentRuntime(profile.Path, lease);
        await runtime.InitializeAsync();
        using ContentTransport transport = new ContentTransport { Json = ThreadJson(Post(123, "previous watch", 777)) };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new DownloadQueue(1, 1L << 30);
        await using Registry registry = new Registry(new IImageBoard[] { new FourChanImageBoard(client) }, queue,
            Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 60, sessions, contentRuntime: runtime);
        await registry.StartAsync(lease);
        IThread thread = registry.Threads.Single();
        await TestWait.UntilAsync(() => thread.TotalMediaCount == 1);
        await thread.StopMonitoringAsync();
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView before = (await reader.ReadThreadAsync(Id))!;
        Assert.False(before.Summary.CaptureEnabled);
        Assert.Empty(before.GetPosts());
        await ((MeowChan.Boards.Base.BaseThread)thread).SetCaptureEnabledAsync(true);
        ArchivedThreadView after = (await reader.ReadThreadAsync(Id))!;
        Assert.True(after.Summary.CaptureEnabled);
        Assert.Equal("previous watch", Assert.Single(after.GetPosts()).Html);
    }

    [Fact]
    public async Task RestoredSettledTerminalWatchCanArchiveItsRepliesAfterCaptureIsEnabled()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore journal = new(profile.Path, lease);
        string output = Path.Combine(profile.Path, "media");
        string target = StorageLayout.GetMediaPath(output, Id.Source, Id.Board, Id.Thread!, "777", ".png");
        const string mediaUrl = "https://i.4cdn.org/g/777.png";
        string md5 = Convert.ToBase64String(MD5.HashData(ContentTransport.Payload));
        CapturedThreadSnapshot final = new(Id, Url, "Terminal", ThreadSourceState.Archived, DateTimeOffset.UtcNow,
            Path.GetDirectoryName(target)!,
            [new CapturedPost("123", 0, PostFieldPresence.All, Html: "opening"),
             new CapturedPost("124", 1, PostFieldPresence.All, Html: "<b>uncaptured reply</b>",
                 Attachments: [new CapturedAttachment(0, "777", Url: mediaUrl, PlannedPath: target,
                     ExpectedSize: ContentTransport.Payload.Length, ExpectedMd5: md5)])]);
        // The terminal barrier had settled while capture was disabled; the work journal is the only copy.
        journal.CommitIntent(new WorkResource { Url = Url, OutputRoot = output, Generation = 1, Intent = WorkIntent.Watching,
            IsThread = true, Source = ThreadSourceStateValue.Archived, EndObservedAt = final.CapturedAt,
            CapturePending = false, FinalSnapshotJson = JsonSerializer.Serialize(ArchiveCatalog.StampObservedAttachments(final)) });
        // An unresolved transfer keeps the terminal watch in the registry after startup.
        Assert.True(journal.CommitMedia(new MediaWork { ResourceUrl = Url, Generation = 1, MediaIdentifier = "777",
            DestinationPath = target, DownloadUrl = mediaUrl, ExpectedSize = ContentTransport.Payload.Length, ExpectedMd5 = md5,
            Status = MediaWorkStatus.NeedsIntervention, Failure = "Fixture requires manual media retry" }));
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        using ContentTransport transport = new() { Status = HttpStatusCode.NotFound };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await queue.SetPausedAsync(true);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, output, TimeSpan.FromHours(1), 60,
            contentRuntime: runtime, workStore: journal);
        await registry.StartAsync(lease);
        var thread = Assert.IsAssignableFrom<MeowChan.Boards.Base.BaseThread>(Assert.Single(registry.Threads));
        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        Assert.Equal(ThreadSourceState.Archived, thread.SourceState);
        Assert.False(Assert.Single(journal.LoadResources()).CapturePending);

        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView before = (await reader.ReadThreadAsync(Id))!;
        Assert.False(before.Summary.CaptureEnabled);
        Assert.Empty(before.GetPosts());

        await thread.SetCaptureEnabledAsync(true);

        ArchivedThreadView after = (await reader.ReadThreadAsync(Id))!;
        Assert.True(after.Summary.CaptureEnabled);
        Assert.Equal("<b>uncaptured reply</b>", Assert.Single(after.GetPosts(), post => post.PostId == "124").Html);
        Assert.Equal(0, transport.ThreadRequests);
        Assert.Equal(0, transport.MediaRequests);
    }

    [Fact]
    public async Task EightKunTextOnlyAndMultipleAttachmentsUseSameOfflineContract()
    {
        using TempDirectory profile = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new ThreadContentRuntime(profile.Path, lease);
        await runtime.InitializeAsync();
        await runtime.Rules.SaveAsync(new[] { new MediaRule(MediaRuleScope.Global, types: new MediaTypeSelection(MediaTypeSelectionMode.Selected)) });
        using ContentTransport transport = new ContentTransport
        {
            Json = ThreadJson(new { no = 123, com = "eight", tim = "777", ext = ".png", filename = "first", extra_files = new[] { new { tim = "778", ext = ".png", filename = "second" } } },
                new { no = 124, com = "text only" })
        };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new DownloadQueue(1, 1L << 30);
        await using Registry registry = new Registry(new IImageBoard[] { new EightKunImageBoard(client) }, queue,
            Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 60, persistSession: false, contentRuntime: runtime);
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync("https://8kun.top/test/res/123.html")).Thread!;
        await TestWait.UntilAsync(() => thread.GetSnapshot(new DownloadCounts()).Content?.ExcludedMedia == 2
            || thread.LastCheckFailure != null || thread.GetSnapshot(new DownloadCounts()).Content?.SelectionFailure != null);
        Assert.True(thread.GetSnapshot(new DownloadCounts()).Content?.ExcludedMedia == 2,
            JsonSerializer.Serialize(thread.GetSnapshot(new DownloadCounts())));
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView view = (await reader.ReadThreadAsync(new ResourceId("8kun", "test", "123")))!;
        Assert.Equal(2, view.PostCount);
        Assert.Equal(new[] { "777", "778" }, view.GetPosts()[0].Attachments!.Select(attachment => attachment.MediaId));
        Assert.Empty(view.GetPosts()[1].Attachments!);
        Assert.Equal(0, transport.MediaRequests);
    }

    [Fact]
    public async Task OneTimeArchiveKeepsLiveSourceStateAndDoesNotReplaceExistingWatch()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore journal = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        using ContentTransport transport = new() { Json = ThreadJson(Post(123, "captured", 777)) };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([new FourChanImageBoard(client)], queue,
            Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 60, contentRuntime: runtime, workStore: journal);
        await registry.StartAsync(lease);

        // Different 4chan host and a post fragment resolve to the already-owned thread.
        const string alias = "https://boards.4channel.org/g/thread/123#p124";
        using (ProfileAdmissionToken command = lease.Admission.EnterStoreWriter())
        {
            AdmissionResult[] results = await Task.WhenAll(registry.AddAdmittedAsync(Url, command, archiveOnce: true),
                registry.AddAdmittedAsync(alias, command, archiveOnce: true));
            Assert.Equal(AdmissionStatus.Added, results[0].Status);
            Assert.Equal(AdmissionStatus.AlreadyPresent, results[1].Status);
        }
        await TestWait.UntilAsync(() => journal.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);

        WorkResource archived = Assert.Single(journal.LoadResources());
        Assert.True(archived.ArchiveOnce);
        Assert.Equal(ThreadSourceStateValue.Active, archived.Source);
        Assert.Null(archived.EndObservedAt);
        Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(journal.LoadMedia(Url, archived.Generation)).Status);
        Assert.Equal(1, transport.ThreadRequests);
        Assert.Equal(1, transport.MediaRequests);
        await using (ArchiveReader reader = await runtime.OpenReaderAsync())
            Assert.Equal("captured", Assert.Single((await reader.ReadThreadAsync(Id))!.GetPosts()).Html);

        IThread activeWatch = (await registry.AddAsync(Url)).Thread!;
        using (ProfileAdmissionToken command = lease.Admission.EnterStoreWriter())
        {
            AdmissionResult duplicate = await registry.AddAdmittedAsync(alias, command, archiveOnce: true);
            Assert.Equal(AdmissionStatus.AlreadyPresent, duplicate.Status);
            Assert.Same(activeWatch, duplicate.Thread);
        }
        Assert.False(Assert.Single(journal.LoadResources()).ArchiveOnce);
        Assert.Equal(WorkIntent.Watching, journal.LoadResources().Single().Intent);
    }

    [Fact]
    public async Task ARegularWatchRequestCannotResumeAnOrphanedOneTimeArchive()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore journal = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        using ContentTransport transport = new() { Json = ThreadJson(new { no = 123, com = "resumed" }) };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([new FourChanImageBoard(client)], queue,
            Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 60, contentRuntime: runtime, workStore: journal);
        await registry.StartAsync(lease);
        Sql(profile.Path, "CREATE TRIGGER fail_bind BEFORE INSERT ON archive_threads BEGIN SELECT RAISE(ABORT, 'Fixture bind failure'); END;");
        using (ProfileAdmissionToken command = lease.Admission.EnterOrdinaryWriter())
            await Assert.ThrowsAsync<SqliteException>(() => registry.AddAdmittedAsync(Url, command, archiveOnce: true));
        Assert.Empty(registry.Threads);
        WorkResource orphan = Assert.Single(journal.LoadResources());
        Assert.True(orphan.ArchiveOnce);
        Sql(profile.Path, "DROP TRIGGER fail_bind;");

        AdmissionResult normal = await registry.AddAsync(Url);
        Assert.Equal(AdmissionStatus.ArchiveOncePending, normal.Status);
        Assert.Null(normal.Thread);
        Assert.Equal(orphan, Assert.Single(journal.LoadResources()));
        Assert.Equal(AdmissionStatus.ArchiveOncePending, (await registry.LookupDownloadLinkAsync(Url, default)).Status);
        Assert.Equal(0, transport.ThreadRequests);

        using (ProfileAdmissionToken command = lease.Admission.EnterOrdinaryWriter())
            Assert.Equal(AdmissionStatus.Added, (await registry.AddAdmittedAsync(Url, command, archiveOnce: true)).Status);
        await TestWait.UntilAsync(() => journal.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);
        Assert.Equal(orphan.Generation, Assert.Single(journal.LoadResources()).Generation);
        Assert.Equal(1, transport.ThreadRequests);

        Assert.Equal(AdmissionStatus.Added, (await registry.AddAsync(Url)).Status);
        Assert.False(Assert.Single(journal.LoadResources()).ArchiveOnce);
        Assert.Equal(orphan.Generation + 1, journal.LoadResources().Single().Generation);
    }

    [Fact]
    public async Task RestartRepairsFrozenOneTimeArchiveWithoutReadingSourceOrRestoringOrdinaryWatches()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore journal = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        string output = Path.Combine(profile.Path, "media");
        string target = StorageLayout.GetMediaPath(output, Id.Source, Id.Board, Id.Thread!, "777", ".png");
        CapturedThreadSnapshot snapshot = new(Id, Url, "Frozen", ThreadSourceState.Active, DateTimeOffset.UtcNow,
            Path.GetDirectoryName(target)!, [new CapturedPost("123", 0, PostFieldPresence.All, Html: "saved before exit",
                Attachments: [new CapturedAttachment(0, "777", Url: "https://i.4cdn.org/g/777.png", PlannedPath: target,
                    ExpectedSize: ContentTransport.Payload.Length,
                    ExpectedMd5: Convert.ToBase64String(MD5.HashData(ContentTransport.Payload)))])]);
        journal.CommitIntent(new WorkResource { Url = Url, OutputRoot = output, Generation = 1, Intent = WorkIntent.Watching,
            IsThread = true, ArchiveOnce = true, CapturePending = true,
            FinalSnapshotJson = JsonSerializer.Serialize(ArchiveCatalog.StampObservedAttachments(snapshot)) });
        const string ordinaryUrl = "https://boards.4chan.org/g/thread/124";
        journal.CommitIntent(new WorkResource { Url = ordinaryUrl, OutputRoot = output, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true });
        using ContentTransport transport = new() { Status = HttpStatusCode.NotFound };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([new FourChanImageBoard(client)], queue,
            output, TimeSpan.FromHours(1), 60, persistSession: false, contentRuntime: runtime, workStore: journal);
        await registry.StartAsync(lease);
        await TestWait.UntilAsync(() => journal.LoadResources().Single(item => item.Url == Url).Intent == WorkIntent.Completed);

        Assert.Equal(0, transport.ThreadRequests);
        Assert.Equal(1, transport.MediaRequests);
        Assert.DoesNotContain(registry.Threads, thread => thread.Url == ordinaryUrl);
        Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(journal.LoadMedia(Url, 1)).Status);
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        Assert.Equal("saved before exit", Assert.Single((await reader.ReadThreadAsync(Id))!.GetPosts()).Html);
    }

    [Fact]
    public async Task ASessionWithoutArchiveServicesLeavesTheOneTimeRequestIntact()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore journal = new(profile.Path, lease);
        string output = Path.Combine(profile.Path, "media");
        WorkResource pending = journal.CommitIntent(new WorkResource { Url = Url, OutputRoot = output, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true, ArchiveOnce = true, CapturePending = true });
        using ContentTransport transport = new() { Json = ThreadJson(new { no = 123, com = "must not be discarded" }) };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([new FourChanImageBoard(client)], queue,
            output, TimeSpan.FromHours(1), 60, persistSession: false, workStore: journal);

        await registry.StartAsync(lease);

        Assert.Empty(registry.Threads);
        Assert.Equal(pending, Assert.Single(journal.LoadResources()));
        Assert.Contains(registry.GetSnapshot().Warnings, warning => warning.Contains("requires thread archive services", StringComparison.Ordinal));
        Assert.Equal(AdmissionStatus.ArchiveOncePending, (await registry.AddAsync(Url)).Status);
        Assert.Equal(0, transport.ThreadRequests);
    }

    [Fact]
    public async Task OneTimeArchiveReportsAFailedReadAndOnlyRetriesByRequest()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore journal = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        using ContentTransport transport = new() { Status = HttpStatusCode.Forbidden };
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([new FourChanImageBoard(client)], queue,
            Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 60, contentRuntime: runtime, workStore: journal);
        await registry.StartAsync(lease);
        IThread thread;
        using (ProfileAdmissionToken command = lease.Admission.EnterStoreWriter())
            thread = (await registry.AddAdmittedAsync(Url, command, archiveOnce: true)).Thread!;
        await TestWait.UntilAsync(() => thread is MeowChan.Boards.Base.BaseThread { CanRequestSourceCheck: true });
        Assert.Equal(HttpStatusCode.Forbidden, journal.LoadResources().Single().ArchiveOnceFailure?.HttpStatusCode);
        Assert.Equal(1, transport.ThreadRequests);
        Assert.Empty(journal.LoadMedia(Url, 1));

        transport.Json = ThreadJson(new { no = 123, com = "captured on request" });
        transport.Status = HttpStatusCode.OK;
        Assert.Equal(CheckRequestStatus.Scheduled, registry.RequestCheck(thread));
        await TestWait.UntilAsync(() => journal.LoadResources().Single().Intent == WorkIntent.Completed);
        Assert.Null(journal.LoadResources().Single().ArchiveOnceFailure);
        Assert.Equal(2, transport.ThreadRequests);
    }

    private static Registry Registry(HttpClient client, DownloadQueue queue, string output, ThreadContentRuntime runtime) =>
        new Registry(new IImageBoard[] { new FourChanImageBoard(client) }, queue, output, TimeSpan.FromHours(1), 60,
            persistSession: false, contentRuntime: runtime);
    private static object Post(int id, string text, int media) => new { no = id, com = text, tim = media, ext = ".png", filename = "fixture", fsize = ContentTransport.Payload.Length, md5 = Convert.ToBase64String(MD5.HashData(ContentTransport.Payload)) };
    private static string ThreadJson(params object[] posts) => JsonSerializer.Serialize(new { posts });
    private static void Sql(string profile, string sql)
    {
        using SqliteConnection connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(profile, "archive.db"), Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
    private sealed class ContentTransport : HttpMessageHandler
    {
        internal static readonly byte[] Payload = new byte[] { 1, 2, 3, 4 };
        internal string Json = "{\"posts\":[]}";
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal int MediaRequests;
        internal int ThreadRequests;
        internal HttpStatusCode MediaStatus = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("boards.json", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"boards\":[{\"board\":\"g\",\"title\":\"Technology\"},{\"uri\":\"test\",\"title\":\"Test\"}]}") });
            if (path.EndsWith(".json", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref ThreadRequests);
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Json) });
            }
            Interlocked.Increment(ref MediaRequests);
            return Task.FromResult(new HttpResponseMessage(MediaStatus) { Content = new ByteArrayContent(Payload) });
        }
    }
}
