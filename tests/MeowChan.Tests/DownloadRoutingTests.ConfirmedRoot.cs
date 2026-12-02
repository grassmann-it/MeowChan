using System.Net;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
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
        DownloadQueue queue = new(1, 1L << 30);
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
}
