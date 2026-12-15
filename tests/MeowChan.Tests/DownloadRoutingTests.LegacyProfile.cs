using System.Globalization;
using System.Net;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    // Both owners have pre-volume SQLite payloads. The completed one is never bound to a watch.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyProfileUsesMetadataBeforeTheBackgroundLaneRuns(bool missingFile)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        const string completedUrl = "https://boards.4chan.org/g/thread/456";
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        using (ProfileLease seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore work = new(profile.Path, seed);
            foreach (var (url, intent, id, count) in new[] {
                (Url, WorkIntent.Watching, "123", 143), (completedUrl, WorkIntent.Completed, "456", 95) })
            {
                work.CommitIntent(new WorkResource { Url = url, OutputRoot = downloads.Path,
                    Generation = 1, IsThread = true, Intent = intent });
                string directory = Directory.CreateDirectory(Path.Combine(downloads.Path, "4chan", "g", id)).FullName;
                for (int i = 0; i < count; i++)
                {
                    string media = i.ToString(CultureInfo.InvariantCulture);
                    string target = Path.Combine(directory, media + ".png");
                    if (!(missingFile && intent == WorkIntent.Completed && i == 0))
                        await File.WriteAllBytesAsync(target, Bytes);
                    Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = url, Generation = 1, MediaIdentifier = media,
                        DestinationPath = target, DownloadUrl = "https://i.4cdn.org/g/" + media + ".png",
                        Status = MediaWorkStatus.Succeeded, ExpectedSize = Bytes.Length, ExpectedMd5 = Md5 }));
                }
            }
        }

        // Keep one monotonic clock across simulated restarts so persisted CheckedAt timestamps never lie in the future.
        BudgetTime clock = new();
        for (int start = 0; start < 2; start++)
        {
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            WorkStateStore work = new(profile.Path, lease);
            int hashes = 0;
            await using DownloadQueue queue = new(1, 1L << 30,
                new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes)), timeProvider: clock);
            await queue.SetPausedAsync(true);
            await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
                new SessionStore(profile.Path, lease), workStore: work) { ConfirmedDownloadRoot = root };
            await registry.StartAsync(lease);
            Assert.Equal(0, Volatile.Read(ref hashes));
            await queue.SetPausedAsync(false);
            // Bound stalls while the real journal commits hundreds of individual rows.
            // Advance the queue clock as we wait for each batch of publications.
            while (queue.AutomaticStorageProgress is { } pending)
            {
                int next = Math.Min(pending.Total, pending.Done + DownloadQueue.StorageCommitBatchSize);
                await TestWait.UntilAsync(() =>
                {
                    clock.Advance(TimeSpan.FromSeconds(2));
                    return queue.AutomaticStorageProgress is not { } current || current.Done >= next;
                }, $"Legacy storage reconciliation did not advance to {next} of {pending.Total} rows.");
            }
            await TestWait.UntilAsync(() =>
            {
                clock.Advance(TimeSpan.FromSeconds(2));
                return queue.AutomaticStorageProgress == null && registry.GetWorkSnapshots().Single(row => row.Url == Url).SavedMedia == 143
                    && registry.GetWorkSnapshots().Single(row => row.Url == completedUrl).SavedMedia == (missingFile ? 94 : 95);
            });
            var active = Assert.Single(registry.GetSnapshot().Threads);
            Assert.Equal(143, active.Work!.SavedMedia);
            Assert.Equal(0, active.Work.UnconfirmedTargets);
            var completed = Assert.Single(registry.GetWorkSnapshots(), snapshot => snapshot.Url == completedUrl);
            Assert.Equal(WorkIntent.Completed, completed.Intent);
            Assert.Equal(missingFile ? 94 : 95, completed.SavedMedia);
            Assert.Equal(missingFile ? 1 : 0, completed.ErrorMedia);
            var rows = work.LoadMedia(Url, 1).Concat(work.LoadMedia(completedUrl, 1)).ToArray();
            Assert.Equal(missingFile ? 1 : 0, rows.Count(row => row.Status == MediaWorkStatus.NeedsIntervention));
            foreach (MediaWork row in rows.Where(row => row.Status == MediaWorkStatus.Succeeded))
            {
                Assert.Equal(root.Volume, row.TargetVolume);
                Assert.False(row.CanRequestRetry);
                Assert.Equal(Bytes, await File.ReadAllBytesAsync(row.DestinationPath));
            }
            if (missingFile)
            {
                MediaWork pending = Assert.Single(rows, row => row.RequiresTargetConfirmation);
                Assert.Null(pending.TargetVolume);
                Assert.False(File.Exists(pending.DestinationPath));
                Assert.Equal(0, await registry.RetryCompletedMediaAsync(completedUrl));
            }
            Assert.Equal(start == 0 ? completed.SavedMedia + active.Work.SavedMedia : 0, hashes);
            Assert.Empty(transport.Requests);
            Assert.Equal(0, registry.ReceivedMediaBytes);
        }
    }

    [Fact]
    public async Task ActiveWatchReobservesARecoveredFileWithoutFetchingIt()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = downloads.Path,
            Generation = 1, IsThread = true, Intent = WorkIntent.Watching });
        string path = FilePath(downloads.Path, 777);
        Directory.CreateDirectory(ThreadDirectory(downloads.Path));
        await File.WriteAllBytesAsync(path, Bytes);
        MediaWork old = new() { ResourceUrl = Url, Generation = 1, MediaIdentifier = "777", DestinationPath = path,
            DownloadUrl = "https://i.4cdn.org/g/777.png", OriginalFileName = "fixture.png",
            ExpectedSize = Bytes.Length, ExpectedMd5 = Md5, Status = MediaWorkStatus.Succeeded };
        Assert.True(work.CommitMedia(old));
        using RoutingTransport transport = new([777, 778], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
            new SessionStore(profile.Path, lease), workStore: work) { ConfirmedDownloadRoot = DownloadRootBinding.Capture(downloads.Path) };
        await registry.StartAsync(lease);
        // The genuinely new media file proves the provider observation and the workers ran.
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Count(row => row.Status == MediaWorkStatus.Succeeded && !row.RequiresTargetConfirmation) == 2);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        var thread = Assert.Single(registry.Threads);
        var provider = new MediaProviderMetadata("777", "original", old.DownloadUrl, old.OriginalFileName, Bytes.Length, Md5, null);
        var revision = new DownloadItem(new Uri(old.DownloadUrl), path, thread.Board.ImageBoard, thread, "777",
            Bytes.Length, Md5, old.OriginalFileName) { AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(ThreadId, provider) };
        Assert.False(await queue.EnqueueObservedMediaAsync(revision, CancellationToken.None));
        Assert.False(transport.Requests.ContainsKey("777"));
        Assert.Equal(1, transport.Requests["778"]);
        Assert.Null(Assert.Single(work.LoadMedia(Url, 1), row => row.MediaIdentifier == "777").AcquisitionRevisionKey);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task ConfirmingTheRootRecoversOnlyMatchingFilesFromTheBlockedGeneration()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using TempDirectory elsewhere = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = downloads.Path, Generation = 1,
            IsThread = true, Intent = WorkIntent.Completed });
        Directory.CreateDirectory(ThreadDirectory(downloads.Path));
        string valid = FilePath(downloads.Path, 1);
        MediaWork row = new() { ResourceUrl = Url, Generation = 1, MediaIdentifier = "1", DestinationPath = valid,
            DownloadUrl = "https://i.4cdn.org/g/1.png", Status = MediaWorkStatus.Succeeded,
            ExpectedSize = Bytes.Length, ExpectedMd5 = Md5 };
        await File.WriteAllBytesAsync(valid, Bytes);
        // Only the saved path and exact length survive in this older successful payload.
        Assert.True(work.CommitMedia(row with { ExpectedMd5 = null }));
        string changed = FilePath(downloads.Path, 2);
        byte[] other = [9, 8, 7, 6];
        await File.WriteAllBytesAsync(changed, other);
        Assert.True(work.CommitMedia(row with { MediaIdentifier = "2", DestinationPath = changed }));
        string outside = Path.Combine(elsewhere.Path, "3.png");
        await File.WriteAllBytesAsync(outside, Bytes);
        Assert.True(work.CommitMedia(row with { MediaIdentifier = "3", DestinationPath = outside }));

        string nominal = FilePath(downloads.Path, 4);
        string conflict = Path.ChangeExtension(nominal, new string('a', 64) + ".png");
        await File.WriteAllBytesAsync(nominal, other);
        await File.WriteAllBytesAsync(conflict, Bytes);
        Assert.True(work.CommitMedia(row with { MediaIdentifier = "4", DestinationPath = nominal, ExpectedMd5 = null }));
        Assert.True(work.CommitMedia(row with { MediaIdentifier = "5", DestinationPath = conflict }));

        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path,
            TimeSpan.FromHours(1), 60, persistSession: false, workStore: work);
        await registry.StartAsync(lease);
        Assert.Equal(5, Assert.Single(registry.GetWorkSnapshots()).UnconfirmedTargets);
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        await registry.ApplyOptionsAsync(new() { DownloadPath = downloads.Path, ConfirmedDownloadRoot = root }, persistSession: false);
        await TestWait.UntilAsync(() => queue.AutomaticStorageProgress == null && registry.GetWorkSnapshots().Single().SavedMedia == 1);
        var snapshot = Assert.Single(registry.GetWorkSnapshots());
        Assert.Equal(1, snapshot.SavedMedia);
        Assert.Equal(4, snapshot.UnconfirmedTargets);
        Assert.Equal(root.Volume, Assert.Single(work.LoadMedia(Url, 1), item => item.Status == MediaWorkStatus.Succeeded).TargetVolume);
        Assert.Equal(other, await File.ReadAllBytesAsync(changed));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(outside));
        Assert.Equal(other, await File.ReadAllBytesAsync(nominal));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(conflict));
        Assert.Empty(transport.Requests);
    }
}
