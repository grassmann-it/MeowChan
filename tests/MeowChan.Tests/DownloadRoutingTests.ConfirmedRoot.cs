using System.Net;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task LegacyCompletedMediaRecoversOnlyOnItsConfirmedVolume(bool matchingVolume, bool originalPresent)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding confirmed = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        using RoutingTransport transport = new([777], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        int hashes = 0;
        MediaStore media = new(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes));
        await using DownloadQueue queue = new(1, 1L << 30, media);
        // Exercise legacy target recovery with explicit observations of a stopped watch.
        queue.CheckInactiveMediaOnlyOnChange = false;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = confirmed };
        await registry.StartAsync(lease);
        IThread thread = Assert.IsAssignableFrom<IThread>((await registry.AddAsync(Url)).Thread);
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(row => row.Status == MediaWorkStatus.Succeeded));
        await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork downloaded = Assert.Single(work.LoadMedia(Url, 1));
        MediaWork legacy = downloaded with { TargetVolume = null, VerificationReceipt = null };
        Assert.True(work.CommitMedia(legacy));
        if (!matchingVolume)
            queue.TargetGate.VolumeOverride = path => path == ThreadDirectory(downloads.Path)
                ? "fixture:replacement-volume" : DownloadVolumeIdentity.Read(path);
        if (!originalPresent) File.Delete(downloaded.DestinationPath);
        transport.NotModified = true;
        int initialHashes = Volatile.Read(ref hashes);

        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        if (matchingVolume && originalPresent)
            await TestWait.UntilAsync(() => Volatile.Read(ref hashes) > initialHashes);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() => queue.AutomaticStorageProgress == null);
        MediaWork afterFirstCheck = Assert.Single(work.LoadMedia(Url, 1));
        if (matchingVolume && originalPresent)
        {
            Assert.Equal(confirmed.Volume, afterFirstCheck.TargetVolume);
            Assert.Equal(MediaWorkStatus.Succeeded, afterFirstCheck.Status);
            Assert.False(afterFirstCheck.RequiresTargetConfirmation);
            Assert.Equal(downloaded.CommittedAssetId, afterFirstCheck.CommittedAssetId);
            Assert.Equal(initialHashes + 1, Volatile.Read(ref hashes));
        }
        else
        {
            Assert.Equal(legacy with { Status = MediaWorkStatus.NeedsIntervention, LegacyTarget = new(null, null, null) }, afterFirstCheck);
            Assert.True(afterFirstCheck.RequiresTargetConfirmation);
            Assert.Equal(initialHashes, Volatile.Read(ref hashes));
        }

        int hashesAfterFirstCheck = Volatile.Read(ref hashes);
        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(afterFirstCheck, Assert.Single(work.LoadMedia(Url, 1)));
        Assert.Equal(hashesAfterFirstCheck, Volatile.Read(ref hashes));
        Assert.Equal(1, transport.Requests["777"]);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task FirstChanJournalUsesTheConfirmedRootVolume(bool newWatch, bool capture, bool separateChildMount)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string a = Directory.CreateDirectory(Path.Combine(downloads.Path, "a")).FullName;
        string b = Directory.CreateDirectory(Path.Combine(downloads.Path, "b")).FullName;
        DownloadRootBinding confirmedA = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(a));
        DownloadRootBinding confirmedB = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(b));
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        await using ThreadContentRuntime? runtime = capture ? new(profile.Path, lease) : null;
        using RoutingTransport transport = new(newWatch ? [777] : [776], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        int replaced = 1;
        queue.TargetGate.VolumeOverride = path =>
            Volatile.Read(ref replaced) != 0 && (path == ThreadDirectory(b) || path == b && !separateChildMount)
                ? "replacement-volume" : DownloadVolumeIdentity.Read(path);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        DownloadRootBinding initial = newWatch ? confirmedB : confirmedA;
        await using Registry registry = new([new FourChanImageBoard(client)], queue, initial.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, contentRuntime: runtime, workStore: work) { ConfirmedDownloadRoot = initial };
        await registry.StartAsync(lease);
        IThread thread = (await registry.AddAsync(Url)).Thread!;
        if (!newWatch)
        {
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.Status == MediaWorkStatus.Succeeded));
            await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
            await registry.ApplyOptionsAsync(new SessionOptions
            {
                DownloadPath = b, ConfirmedDownloadRoot = confirmedB, RecheckInterval = TimeSpan.FromHours(1)
            }, persistSession: false).WaitAsync(TestWait.Timeout);
            transport.SetSnapshot([776, 777]);
            await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
            Assert.Equal(confirmedA.Volume, Assert.Single(work.LoadMedia(Url, 1), item => item.DestinationPath == FilePath(a, 776)).TargetVolume);
        }

        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "777"));
        MediaWork accepted = Assert.Single(work.LoadMedia(Url, 1), item => item.MediaIdentifier == "777");
        Assert.Equal(FilePath(b, 777), accepted.DestinationPath);
        if (separateChildMount)
        {
            Assert.Null(accepted.TargetVolume);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, accepted.Status);
        }
        else
        {
            Assert.Equal(confirmedB.Volume, accepted.TargetVolume);
            await TestWait.UntilAsync(() => queue.TargetWaitStates.Any(entry => entry.Path == ThreadDirectory(b)));
        }
        Assert.False(transport.Requests.ContainsKey("777"));
        Assert.False(File.Exists(FilePath(b, 777)));
        Volatile.Write(ref replaced, 0);
        await queue.CheckTargetsAsync();
        if (separateChildMount)
        {
            await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
            Assert.Equal(accepted, Assert.Single(work.LoadMedia(Url, 1), item => item.MediaIdentifier == "777"));
            Assert.False(transport.Requests.ContainsKey("777"));
        }
        else
        {
            await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(item => item.MediaIdentifier == "777" && item.Status == MediaWorkStatus.Succeeded));
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(FilePath(b, 777)));
        }
    }

    [Fact]
    public async Task BoundLegacyCompletionRecheckDoesNotDemoteWhenVolumeIsOffline()
    {
        using TempDirectory downloads = new();
        string directory = Directory.CreateDirectory(ThreadDirectory(downloads.Path)).FullName;
        string path = FilePath(downloads.Path, 777);
        await File.WriteAllBytesAsync(path, Bytes);
        RegularProfileFileIdentity measured = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(path));
        string boundVolume = DownloadVolumeIdentity.Read(directory) ?? "fixture:bound-volume";
        LegacyCompletionTarget legacyTarget = new(measured, new string('a', 64), DateTimeOffset.UtcNow.AddHours(-80));

        const string stubUrl = "https://stub.test/g/thread/123";
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = stubUrl, OutputRoot = downloads.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Watching
        });
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(stubUrl));
        int volumeProbes = 0;
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.CheckInactiveMediaOnlyOnChange = false;
        queue.TargetGate.VolumeOverride = target =>
        {
            if (target == directory) Interlocked.Increment(ref volumeProbes);
            return "fixture:offline-volume";
        };
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = stubUrl, Generation = 1, MediaIdentifier = "777", DestinationPath = path,
            TargetVolume = boundVolume, DownloadUrl = "https://stub.test/777.png",
            ExpectedSize = Bytes.Length, ExpectedMd5 = Md5, Status = MediaWorkStatus.Succeeded,
            LegacyTarget = legacyTarget
        }));

        DownloadItem observed = new(new Uri("https://stub.test/777.png"), path, board, thread, "777",
            expectedSize: Bytes.Length, expectedMd5: Md5);
        Assert.False(await queue.EnqueueObservedMediaAsync(observed, CancellationToken.None).WaitAsync(TestWait.Timeout));
        await TestWait.UntilAsync(() => Volatile.Read(ref volumeProbes) > 0
            && queue.GetVerificationDiagnostics().PendingTotal == 0);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork preserved = Assert.Single(store.LoadMedia(stubUrl, 1));
        Assert.Equal(MediaWorkStatus.Succeeded, preserved.Status);
        Assert.Equal(boundVolume, preserved.TargetVolume);
        Assert.Equal(legacyTarget, preserved.LegacyTarget);
    }
}
