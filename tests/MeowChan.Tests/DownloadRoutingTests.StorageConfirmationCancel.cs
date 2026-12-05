using System.Net;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    private sealed class CancelAfterFirstThread(CancellationTokenSource source) : IProgress<int>
    {
        public void Report(int value) { if (value == 1) source.Cancel(); }
    }

    [Fact]
    public async Task CanceledBulkConfirmationKeepsFinishedThreadsAndLeavesTheRestWaiting()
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
        var otherRow = row with { ResourceUrl = other, DestinationPath = Path.Combine(root.Path, "4chan", "g", "456", "777.png") };
        Assert.True(work.CommitMedia(row));
        Assert.True(work.CommitMedia(otherRow));
        await File.WriteAllBytesAsync(row.DestinationPath, Bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(otherRow.DestinationPath)!);
        await File.WriteAllBytesAsync(otherRow.DestinationPath, Bytes);
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await queue.SetPausedAsync(true);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, root.Path, TimeSpan.FromHours(1), 60, workStore: work);
        await registry.StartAsync(lease);
        var scope = new Dictionary<string, long> { [Url] = 1, [other] = 1 };

        // A cancel that arrives before the command gets its turn changes nothing, not even the stored root.
        int persisted = 0;
        using (var admission = lease.Admission.EnterStoreWriter())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                registry.ConfirmStorageAsync(root, scope, () => persisted++, admission, new CancellationToken(canceled: true)));
        Assert.Equal(0, persisted);
        Assert.True(Assert.Single(work.LoadMedia(Url, 1)).RequiresTargetConfirmation);

        // A cancel while the first thread is checked lets that thread finish and stops before the next one.
        using CancellationTokenSource cancel = new();
        StorageConfirmationResult stopped;
        using (var admission = lease.Admission.EnterStoreWriter())
            stopped = await registry.ConfirmStorageAsync(root, scope, () => persisted++, admission, cancel.Token,
                new CancelAfterFirstThread(cancel));
        Assert.True(stopped.Canceled);
        Assert.Equal(1, stopped.CheckedThreads);
        Assert.Equal(1, stopped.Adopted);
        Assert.Equal(1, persisted);
        Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(work.LoadMedia(Url, 1)).Status);
        Assert.True(Assert.Single(work.LoadMedia(other, 1)).RequiresTargetConfirmation);

        // The rest is still a candidate: a later run without a cancel finishes it.
        using var repeat = lease.Admission.EnterStoreWriter();
        var rest = await registry.ConfirmStorageAsync(root, scope, () => { }, repeat);
        Assert.False(rest.Canceled);
        Assert.Equal(2, rest.CheckedThreads);
        Assert.Equal(1, rest.Adopted);
        Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(work.LoadMedia(other, 1)).Status);
        Assert.Empty(transport.Requests);
    }
}
