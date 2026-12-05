using System.Net;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    // A failed legacy reconciliation used to hash the same unchanged file again at every start.
    [Fact]
    public async Task AMeasuredLegacyMismatchIsNotHashedAgainWhileTheFileIsUnchanged()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        string bad = SeedCompletedLegacyRows(profile.Path, downloads.Path, badSecond: true)[1];

        (int hashes, IReadOnlyList<MediaWork> rows) = await StartLegacyRestoreAsync(profile.Path, downloads.Path, root);
        Assert.Equal(2, hashes);
        MediaWork failed = Assert.Single(rows, row => row.MediaIdentifier == "2");
        Assert.Equal(MediaWorkStatus.NeedsIntervention, failed.Status);
        Assert.True(failed.CanRecoverLegacyTarget);
        Assert.Equal(RegularProfileFile.TryGetIdentity(bad), failed.LegacyTarget!.Mismatch);

        // The confirmed row needs no read, and the unchanged mismatched file is left for intervention.
        (hashes, rows) = await StartLegacyRestoreAsync(profile.Path, downloads.Path, root);
        Assert.Equal(0, hashes);
        Assert.Equal(failed, Assert.Single(rows, row => row.MediaIdentifier == "2"));

        // Restored bytes are a changed file: it is measured once more and confirmed.
        await File.WriteAllBytesAsync(bad, Bytes);
        (hashes, rows) = await StartLegacyRestoreAsync(profile.Path, downloads.Path, root);
        Assert.Equal(1, hashes);
        MediaWork recovered = Assert.Single(rows, row => row.MediaIdentifier == "2");
        Assert.Equal((MediaWorkStatus.Succeeded, root.Volume), (recovered.Status, recovered.TargetVolume));
        Assert.Null(recovered.LegacyTarget!.Mismatch);
    }

    // The desktop host holds migrated completions for the background lane instead of hashing them before ready.
    [Fact]
    public async Task DeferredLegacyTargetsWaitForReleaseAndShareTheRecheckSlot()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        SeedCompletedLegacyRows(profile.Path, downloads.Path, badSecond: false);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0;
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes)));
        queue.CompletedMediaVerificationsPerMinute = 1;
        queue.DeferLegacyTargetChecks = true;
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease);
        Assert.Equal(0, Volatile.Read(ref hashes));
        Assert.Equal(2, queue.DeferredLegacyTargetCount);
        Assert.Equal(2, Assert.Single(registry.GetWorkSnapshots()).UnconfirmedTargets);

        // Released: the first file is measured at once; it takes the recheck slot, so the second waits for the file rate.
        queue.DeferLegacyTargetChecks = false;
        await TestWait.UntilAsync(() => queue.CompletedMediaVerificationDelay > TimeSpan.FromSeconds(30));
        Assert.Equal(1, Volatile.Read(ref hashes));
        Assert.Equal(1, queue.DeferredLegacyTargetCount);
        Assert.Single(work.LoadMedia(Url, 1), row => row.TargetVolume == root.Volume && row.Status == MediaWorkStatus.Succeeded);

        queue.CompletedMediaVerificationsPerMinute = 600;
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).All(row => row.TargetVolume == root.Volume));
        Assert.Equal(2, Volatile.Read(ref hashes));
        Assert.Equal(0, queue.DeferredLegacyTargetCount);
        Assert.Empty(transport.Requests);
    }

    private static string[] SeedCompletedLegacyRows(string profile, string downloads, bool badSecond)
    {
        using ProfileLease seed = ProfileLease.Acquire(profile);
        WorkStateStore work = new(profile, seed);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = downloads, Generation = 1, IsThread = true,
            Intent = WorkIntent.Completed });
        Directory.CreateDirectory(ThreadDirectory(downloads));
        string[] paths = [FilePath(downloads, 1), FilePath(downloads, 2)];
        File.WriteAllBytes(paths[0], Bytes);
        File.WriteAllBytes(paths[1], badSecond ? new byte[] { 9, 8, 7, 6 } : Bytes); // same length: only the digest can refuse it
        for (int index = 0; index < paths.Length; index++)
            Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = Url, Generation = 1, MediaIdentifier = $"{index + 1}",
                DestinationPath = paths[index], DownloadUrl = $"https://i.4cdn.org/g/{index + 1}.png",
                Status = MediaWorkStatus.Succeeded, ExpectedSize = Bytes.Length, ExpectedMd5 = Md5 }));
        return paths;
    }

    private static async Task<(int Hashes, IReadOnlyList<MediaWork> Rows)> StartLegacyRestoreAsync(string profile,
        string downloads, DownloadRootBinding root)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        WorkStateStore work = new(profile, lease);
        int hashes = 0;
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using (DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes))))
        {
            await queue.SetPausedAsync(true);
            await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads, TimeSpan.FromHours(1), 60,
                persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
            await registry.StartAsync(lease);
        }
        return (Volatile.Read(ref hashes), work.LoadMedia(Url, 1));
    }
}
