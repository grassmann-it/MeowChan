using System.Net;
using System.Reflection;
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
        await TestWait.UntilAsync(() => queue.CompletedMediaVerificationDelay > TimeSpan.FromSeconds(30)
            && work.LoadMedia(Url, 1).Count(row => row.TargetVolume == root.Volume) == 1);
        Assert.Equal(1, Volatile.Read(ref hashes));
        Assert.Equal(1, queue.DeferredLegacyTargetCount);
        Assert.Single(work.LoadMedia(Url, 1), row => row.TargetVolume == root.Volume && row.Status == MediaWorkStatus.Succeeded);

        queue.CompletedMediaVerificationsPerMinute = 600;
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).All(row => row.TargetVolume == root.Volume));
        Assert.Equal(2, Volatile.Read(ref hashes));
        Assert.Equal(0, queue.DeferredLegacyTargetCount);
        Assert.Empty(transport.Requests);
    }

    // A missing original needs no read: it is decided at the restore, so the work status shows it before its thread can
    // end, and the observation of its watch is not held for the lane. The opt-in tray profile does not hold the lane.
    [Fact]
    public async Task DeferredLegacyTargetsDecideMissingFilesAtOnceAndKeepRunningInTheTray()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        string missing = SeedCompletedLegacyRows(profile.Path, downloads.Path, badSecond: false)[1];
        File.Delete(missing);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0;
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes)));
        queue.DeferCompletedMediaVerification = true; // hidden in the tray with the opt-in background profile
        queue.DeferLegacyTargetChecks = true;
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease);

        Assert.Equal(0, Volatile.Read(ref hashes));
        Assert.Equal(1, queue.DeferredLegacyTargetCount);
        MediaWork gone = Assert.Single(work.LoadMedia(Url, 1), row => row.MediaIdentifier == "2");
        Assert.Equal(MediaWorkStatus.NeedsIntervention, gone.Status);
        Assert.True(gone.RequiresTargetConfirmation);

        queue.DeferLegacyTargetChecks = false;
        await TestWait.UntilAsync(() => queue.AutomaticStorageProgress == null
            && work.LoadMedia(Url, 1).Any(row => row.MediaIdentifier == "1" && row.TargetVolume == root.Volume));
        Assert.Equal(1, Volatile.Read(ref hashes));
        Assert.Empty(transport.Requests);
    }

    // An explicit confirmation of a row the lane is measuring cancels that measurement and waits for it, so the
    // lane's result with the root of the restore cannot overtake the confirmation and make its commit fail.
    [Fact]
    public async Task AnExplicitConfirmationTakesOverTheRowTheLaneIsMeasuring()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        SeedCompletedLegacyRows(profile.Path, downloads.Path, badSecond: false);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0;
        using ManualResetEventSlim laneHashing = new(), release = new();
        using RoutingTransport transport = new([], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30, new MediaStore(File.Move, onFileHashStarting: _ =>
        {
            if (Interlocked.Increment(ref hashes) != 1) return;
            laneHashing.Set();
            release.Wait(TestWait.Timeout); // the lane's first read is in flight
        }));
        queue.DeferLegacyTargetChecks = true;
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease);
        Assert.Equal(2, queue.DeferredLegacyTargetCount);

        queue.DeferLegacyTargetChecks = false;
        Assert.True(laneHashing.Wait(TestWait.Timeout));
        Task confirmation = registry.ConfirmStorageAsync(root, new Dictionary<string, long> { [Url] = 1 }, null, CancellationToken.None);
        object sync = typeof(DownloadQueue).GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(queue)!;
        FieldInfo inFlight = typeof(DownloadQueue).GetField("_legacyTargetInFlight", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await TestWait.UntilAsync(() =>
        {
            lock (sync)
                return inFlight.GetValue(queue) is { } check && ((CancellationTokenSource)check.GetType()
                    .GetProperty("Cancel")!.GetValue(check)!).IsCancellationRequested;
        });
        Assert.False(confirmation.IsCompleted); // it waits for the cancelled measurement
        release.Set();
        await confirmation.WaitAsync(TestWait.Timeout);

        // The cancelled lane read committed nothing; the confirmation measured and confirmed both rows.
        Assert.Equal(3, Volatile.Read(ref hashes));
        Assert.Equal(0, queue.DeferredLegacyTargetCount);
        Assert.All(work.LoadMedia(Url, 1), row =>
            Assert.Equal((MediaWorkStatus.Succeeded, root.Volume), (row.Status, row.TargetVolume)));
    }

    private static string[] SeedCompletedLegacyRows(string profile, string downloads, bool badSecond)
    {
        using ProfileLease seed = ProfileLease.Acquire(profile);
        WorkStateStore work = new(profile, seed);
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = downloads, Generation = 1, IsThread = true,
            Intent = WorkIntent.Completed });
        Directory.CreateDirectory(ThreadDirectory(downloads));
        string[] paths = [FilePath(downloads, 1), FilePath(downloads, 2)];
        byte[] second = (byte[])Bytes.Clone();
        if (badSecond) second[^1] ^= 0xff; // Same length: only the digest can refuse it.
        File.WriteAllBytes(paths[0], Bytes);
        File.WriteAllBytes(paths[1], second);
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
            queue.CompletedMediaVerificationsPerMinute = 600;
            await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads, TimeSpan.FromHours(1), 60,
                persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
            await registry.StartAsync(lease);
            await TestWait.UntilAsync(() => queue.AutomaticStorageProgress == null);
        }
        return (Volatile.Read(ref hashes), work.LoadMedia(Url, 1));
    }
}
