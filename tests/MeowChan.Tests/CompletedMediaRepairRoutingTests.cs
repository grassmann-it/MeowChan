using System.Collections;
using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// Real faults of saved originals take the download path at once; the throttled background lane (start delay, read
// budget, idle downloads only) is for renewals of files that look unchanged.
public sealed class CompletedMediaRepairRoutingTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string Download = "https://stub.test/m1.bin";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(3, false)] // expected size, no receipt: an ordinary renewal for the lane
    [InlineData(2, true)]  // truncated without a receipt: no restore accepts it, so it is repaired at once
    [InlineData(5, true)]  // extended without a receipt
    public async Task AnOriginalOfTheWrongSizeWithoutAReceiptIsRepairedAtOnce(int length, bool repair)
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "m1.bin");
        await File.WriteAllBytesAsync(path, new byte[length]);
        await using Fixture fixture = new(directory.Path, path, row => row);

        await fixture.ObserveAsync();
        Assert.Equal(repair ? 1 : 0, fixture.Pending);
        Assert.Equal(repair ? 0 : 1, fixture.ScheduledRechecks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConfirmedLegacyCompletionWhoseFileIsGoneIsRepairedAtOnce(bool deleted)
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "m1.bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        RegularProfileFileIdentity measured = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(path));
        await using Fixture fixture = new(directory.Path, path, row => row with
        {
            LegacyTarget = new LegacyCompletionTarget(measured, new string('a', 64), DateTimeOffset.UtcNow)
        });
        if (deleted) File.Delete(path);

        await fixture.ObserveAsync();
        // An unchanged, freshly confirmed file needs nothing; a deleted one is not left to the throttled lane.
        Assert.Equal(deleted ? 1 : 0, fixture.Pending);
        Assert.Equal(0, fixture.ScheduledRechecks);
        if (deleted) Assert.NotNull(Assert.Single(fixture.Store.LoadMedia(Url, 1)).LegacyTarget); // kept until the worker commits
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConfirmedLegacyCompletionWhoseFileIsGoneOrReplacedRepairsEndToEnd(bool deleted)
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "m1.bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        RegularProfileFileIdentity measured = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(path));
        await using Fixture fixture = new(directory.Path, path, row => row with
        {
            CommittedAssetId = null,
            LegacyTarget = new LegacyCompletionTarget(measured, new string('a', 64), DateTimeOffset.UtcNow)
        });
        string volume = Assert.Single(fixture.Store.LoadMedia(Url, 1)).TargetVolume!;
        fixture.Queue.TargetGate.VolumeOverride = _ => volume;
        fixture.Queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        if (deleted) File.Delete(path);
        else await File.WriteAllBytesAsync(path, new byte[] { 9, 8 });

        await fixture.ObserveAsync();
        Assert.Equal(1, fixture.Pending);
        Assert.Equal(0, fixture.ScheduledRechecks);

        await fixture.Queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
        await fixture.Queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork repaired = Assert.Single(fixture.Store.LoadMedia(Url, 1));
        Assert.Equal(MediaWorkStatus.Succeeded, repaired.Status);
        Assert.Null(repaired.LegacyTarget);
        Assert.NotNull(repaired.CommittedAssetId);
        if (deleted)
        {
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path));
        }
        else
        {
            Assert.Equal(new byte[] { 9, 8 }, await File.ReadAllBytesAsync(path));
            string saved = Assert.Single(Directory.GetFiles(directory.Path, "m1.*.bin"));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(saved));
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly StubImageBoard _board = new();
        private readonly DownloadItem _observed;

        internal Fixture(string directory, string path, Func<MediaWork, MediaWork> shape)
        {
            Store = new MemoryWorkStateStore();
            WorkResource owner = Store.CommitIntent(new()
                { Url = Url, OutputRoot = directory, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
            ProbeThread thread = new(_board.Board, new Uri(Url));
            Queue = new DownloadQueue(1, 1L << 30);
            Queue.SetPaused(true); // nothing starts: the decision stays visible in the schedule and the download list
            Queue.CheckInactiveMediaOnlyOnChange = false;
            Queue.ConfigureWorkState(Store);
            Queue.BindWork(thread, owner);
            Assert.True(Store.CommitMedia(shape(new MediaWork
            {
                ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = path, DownloadUrl = Download,
                TargetVolume = DownloadVolumeIdentity.Read(directory) ?? "fixture-volume", ExpectedSize = 3,
                Status = MediaWorkStatus.Succeeded, CommittedAssetId = new string('a', 64)
            })));
            _observed = new DownloadItem(new Uri(Download), path, _board, thread, "m1", expectedSize: 3);
        }

        internal DownloadQueue Queue { get; }
        internal MemoryWorkStateStore Store { get; }

        internal int Pending => ((ICollection)typeof(DownloadQueue).GetField("_pendingDownloads", Hidden)!.GetValue(Queue)!).Count;

        internal int ScheduledRechecks => ((IDictionary)typeof(DownloadQueue).GetField("_scheduled", Hidden)!.GetValue(Queue)!)
            .Values.Cast<object>().Count(entry => (bool)entry.GetType().GetProperty("VerifyCompleted")!.GetValue(entry)!);

        internal async Task ObserveAsync()
        {
            // The routing is decided within the observation: a repair is admitted to the (paused) download list,
            // a renewal waits in the schedule.
            await Queue.EnqueueObservedMediaAsync(_observed, CancellationToken.None).WaitAsync(TestWait.Timeout);
        }

        public async ValueTask DisposeAsync()
        {
            try { await Queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
            finally
            {
                await Queue.DisposeAsync();
                _board.Dispose();
            }
        }
    }
}
