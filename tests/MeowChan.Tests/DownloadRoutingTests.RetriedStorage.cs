using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoreCountsAll88OriginalsAfterIntR4Retry(bool storedRootBinding)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        const string url = "https://boards.4chan.org/s/thread/22501690";
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource { Url = url, OutputRoot = root.Path, Generation = 1, IsThread = true,
            Intent = WorkIntent.Repairing, Source = ThreadSourceStateValue.NotFound, EndObservedAt = DateTimeOffset.UtcNow.AddDays(-16) });
        string directory = Directory.CreateDirectory(Path.Combine(root.Path, "4chan", "s", "22501690")).FullName;
        var originalTimestamp = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 88; i++)
        {
            string id = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string name = id + ".png";
            string path = Path.Combine(directory, name);
            await File.WriteAllBytesAsync(path, Bytes);
            File.SetLastWriteTimeUtc(path, originalTimestamp);
            bool saved = i < 13;
            // The INT-R4 retry kept the published asset id, cleared all three receipts
            // and set Ready + ManualAttempt. Some attempts have since waited or failed.
            var status = saved ? MediaWorkStatus.Succeeded : (i % 3) switch
            {
                0 => MediaWorkStatus.Ready, 1 => MediaWorkStatus.Waiting, _ => MediaWorkStatus.NeedsIntervention
            };
            var sha = Convert.ToHexStringLower(SHA256.HashData(Bytes));
            var assetId = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { name, id, name, sha })));
            Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = url, Generation = 1, MediaIdentifier = id,
                DestinationPath = path, TargetVolume = root.Volume, DownloadUrl = "https://i.4cdn.org/s/" + name,
                Status = status, ManualAttempt = !saved && status != MediaWorkStatus.NeedsIntervention, CommittedAssetId = assetId,
                Attempts = status == MediaWorkStatus.NeedsIntervention ? 1 : 0, ExpectedSize = Bytes.Length, ExpectedMd5 = Md5,
                DueAt = status == MediaWorkStatus.Waiting ? DateTimeOffset.UtcNow.AddHours(1) : null,
                Failure = status == MediaWorkStatus.NeedsIntervention ? "failed" : null }));
        }
        Assert.Equal(13, work.LoadMedia(url, 1).Count(row => row.Status == MediaWorkStatus.Succeeded));
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        BudgetTime clock = new();
        await using DownloadQueue queue = new(2, 1L << 30, timeProvider: clock);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, root.Path, TimeSpan.FromHours(1), 60,
            workStore: work) { ConfirmedDownloadRoot = storedRootBinding ? root : null };
        await registry.StartAsync(lease);
        await TestWait.UntilAsync(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            return registry.GetWorkSnapshots().Single().SavedMedia == 88;
        });
        var snapshot = Assert.Single(registry.GetWorkSnapshots());
        Assert.Equal(88, snapshot.SavedMedia);
        Assert.Equal(0, snapshot.ErrorMedia);
        Assert.All(work.LoadMedia(url, 1), row =>
        {
            Assert.Equal(originalTimestamp, File.GetLastWriteTimeUtc(row.DestinationPath));
            Assert.False(row.ManualAttempt);
            Assert.Null(row.DueAt);
            Assert.False(row.HasFailure);
            Assert.Equal(root.Volume, row.TargetVolume);
        });
        Assert.Empty(transport.Requests);
        Assert.Equal(0, registry.ReceivedMediaBytes);
    }

    [Fact]
    public async Task ObservationAdoptsAnOriginalThatReturnedAfterRestore()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        using RoutingTransport transport = new([777], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Watching });
        var row = new MediaWork { ResourceUrl = Url, Generation = 1, MediaIdentifier = "777", OriginalFileName = "fixture.png",
            DestinationPath = FilePath(root.Path, 777), DownloadUrl = "https://i.4cdn.org/g/777.png", Status = MediaWorkStatus.NeedsIntervention,
            TargetVolume = null, Attempts = 1, Failure = "previous failure", ExpectedMd5 = Md5, ExpectedSize = Bytes.Length };
        Assert.True(work.CommitMedia(row));
        // A deleted post is absent from every provider response but still has a journal destination.
        var omitted = row with { MediaIdentifier = "778", DownloadUrl = "https://i.4cdn.org/g/778.png",
            DestinationPath = FilePath(root.Path, 778) };
        Assert.True(work.CommitMedia(omitted));
        await using Registry registry = new([new FourChanImageBoard(client)], queue, root.Path,
            TimeSpan.FromHours(1), 60, new SessionStore(profile.Path, lease), workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease);
        var thread = Assert.Single(registry.Threads);
        await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(row, Assert.Single(work.LoadMedia(Url, 1), item => item.MediaIdentifier == "777"));
        Directory.CreateDirectory(ThreadDirectory(root.Path));
        await File.WriteAllBytesAsync(row.DestinationPath, Bytes);
        await File.WriteAllBytesAsync(omitted.DestinationPath, Bytes);
        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() => queue.AutomaticStorageProgress == null);
        Assert.All(work.LoadMedia(Url, 1), saved => Assert.Equal(MediaWorkStatus.Succeeded, saved.Status));
        Assert.True(thread.IsMediaDownloaded("777"));
        Assert.True(thread.IsMediaDownloaded("778"));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task BulkConfirmsOnlySelectedGenerationsAndTransfersOnlyTheMissingOriginal()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        const string other = "https://boards.4chan.org/g/thread/456";
        foreach (var url in new[] { Url, other })
            work.CommitIntent(new WorkResource { Url = url, OutputRoot = root.Path, Generation = 1, IsThread = true,
                Intent = WorkIntent.Completed, Source = ThreadSourceStateValue.NotFound, EndObservedAt = DateTimeOffset.UtcNow.AddDays(-16) });
        Directory.CreateDirectory(ThreadDirectory(root.Path));
        var row = new MediaWork { ResourceUrl = Url, Generation = 1, MediaIdentifier = "777", OriginalFileName = "fixture.png",
            DestinationPath = FilePath(root.Path, 777), DownloadUrl = "https://i.4cdn.org/g/777.png", Status = MediaWorkStatus.NeedsIntervention,
            LastAttemptAt = DateTimeOffset.UtcNow.AddDays(-16), ExpectedMd5 = Md5, ExpectedSize = Bytes.Length };
        // The retry pinned a different volume. The explicit current-root check still
        // requires both the actual root/child volume and this original's digest.
        Assert.True(work.CommitMedia(row with { TargetVolume = "fixture:old-volume", ManualAttempt = true }));
        Assert.True(work.CommitMedia(row with { MediaIdentifier = "778", DestinationPath = FilePath(root.Path, 778), DownloadUrl = "https://i.4cdn.org/g/778.png" }));
        Assert.True(work.CommitMedia(row with { MediaIdentifier = "779", DestinationPath = FilePath(root.Path, 779) }));
        Assert.True(work.CommitMedia(row with { ResourceUrl = other, DestinationPath = Path.Combine(root.Path, "4chan", "g", "456", "777.png") }));
        await File.WriteAllBytesAsync(row.DestinationPath, Bytes);
        await File.WriteAllBytesAsync(FilePath(root.Path, 779), new byte[Bytes.Length]);
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await queue.SetPausedAsync(true);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, root.Path, TimeSpan.FromHours(1), 60, workStore: work);
        await registry.StartAsync(lease);
        int persisted = 0;
        using (var admission = lease.Admission.EnterStoreWriter())
            await registry.BindStorageRootAsync(root, () => persisted++, admission, CancellationToken.None);
        var result = await registry.ConfirmStorageAsync(root, new Dictionary<string, long> { [Url] = 1, [other] = 2 }, null, CancellationToken.None);
        Assert.Equal(1, persisted);
        Assert.Equal(1, result.Adopted);
        Assert.Equal(1, result.Missing);
        Assert.Equal(1, result.Scheduled);
        Assert.Equal(1, result.Unresolved);
        Assert.Equal(0, result.Downloaded);
        Assert.True(Assert.Single(work.LoadMedia(other, 1)).RequiresTargetConfirmation);
        Assert.True(Assert.Single(work.LoadMedia(Url, 1), x => x.MediaIdentifier == "779").RequiresTargetConfirmation);
        Assert.Empty(transport.Requests);
        await queue.SetPausedAsync(false);
        await TestWait.UntilAsync(() => result.Downloaded == 1);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal("778", Assert.Single(transport.Requests).Key);
        Assert.Equal(1, transport.Requests["778"]);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(root.Path, 778)));
        Assert.Equal(new byte[Bytes.Length], await File.ReadAllBytesAsync(FilePath(root.Path, 779)));

        var remaining = Assert.Single(work.LoadMedia(other, 1));
        Directory.CreateDirectory(Path.GetDirectoryName(remaining.DestinationPath)!);
        await File.WriteAllBytesAsync(remaining.DestinationPath, Bytes);
        var all = await registry.ConfirmStorageAsync(root, new Dictionary<string, long> { [Url] = 1, [other] = 1 }, null, CancellationToken.None);
        Assert.Equal(1, all.Adopted);
        Assert.Equal(0, all.Missing);
        Assert.Equal(0, all.Scheduled);
        Assert.Equal(0, all.Downloaded);
        Assert.Equal(1, all.Unresolved);
        Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(work.LoadMedia(other, 1)).Status);
        Assert.Single(transport.Requests);
    }
}
