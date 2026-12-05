using System.Net;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class DownloadRoutingTests
{
    [Theory]
    [InlineData("missing-id")]
    [InlineData("missing-original")]
    [InlineData("conflict-name")]
    public async Task LegacyCompletionRequiresExactConsentBeforeVerificationOrRepair(string legacyCase)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        string nominal = FilePath(downloads.Path, 777);
        Directory.CreateDirectory(Path.GetDirectoryName(nominal)!);
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        byte[] collision = [1, 2, 3, 4];
        if (legacyCase == "conflict-name") await File.WriteAllBytesAsync(nominal, collision);
        using RoutingTransport transport = new([777], (_, _) => Task.FromResult(HttpStatusCode.OK));
        using HttpClient client = new(transport, disposeHandler: false);
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([new FourChanImageBoard(client)], queue, downloads.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease);
        IThread thread = Assert.IsAssignableFrom<IThread>((await registry.AddAsync(Url)).Thread);
        MediaWork Read() => Assert.Single(work.LoadMedia(Url, 1));
        await TestWait.UntilAsync(() => work.LoadMedia(Url, 1).Any(row => row.Status == MediaWorkStatus.Succeeded));
        await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork downloaded = Read();
        Assert.NotNull(downloaded.CommittedAssetId);
        MediaWork legacy = downloaded with { TargetVolume = null, VerificationReceipt = null,
            CommittedAssetId = legacyCase == "missing-id" ? null : downloaded.CommittedAssetId };
        Assert.True(work.CommitMedia(legacy));
        if (legacyCase != "missing-id") File.Delete(nominal); // the conflict asset, if any, keeps its own name
        transport.NotModified = true;
        await thread.checkThreadAsync(queue).WaitAsync(TestWait.Timeout);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        MediaWork intervention = Read();
        Assert.Equal(MediaWorkStatus.NeedsIntervention, intervention.Status);
        Assert.Null(intervention.TargetVolume);
        Assert.True(intervention.RequiresTargetConfirmation);
        Assert.Equal(1, transport.Requests["777"]);
        Assert.Equal(0, registry.RetryMissingMedia(thread));
        Assert.Equal(intervention, Read());

        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            Assert.Equal(0, registry.RetryMissingMediaAdmitted(thread, null, admission,
                new Dictionary<MediaWork, string> { [legacy] = root.Volume }));
            Assert.Equal(0, registry.RetryMissingMediaAdmitted(thread, null, admission,
                new Dictionary<MediaWork, string> { [intervention] = "fixture:wrong-confirmed-volume" }));
            Assert.Equal(intervention, Read());
            Assert.Equal(1, registry.RetryMissingMediaAdmitted(thread, null, admission,
                new Dictionary<MediaWork, string> { [intervention] = root.Volume }));
        }
        await TestWait.UntilAsync(() => Read().Status == MediaWorkStatus.Succeeded);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        MediaWork repaired = Read();
        Assert.Equal(root.Volume, repaired.TargetVolume);
        Assert.Equal(downloaded.CommittedAssetId, repaired.CommittedAssetId);
        if (legacyCase == "conflict-name")
        {
            Assert.False(File.Exists(nominal));
            string actual = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(nominal)!, "*.png"));
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(actual));
        }
        else Assert.Equal(Bytes, await File.ReadAllBytesAsync(nominal));
        Assert.Equal(legacyCase == "missing-original" ? 2 : 1, transport.Requests["777"]);
    }
}
