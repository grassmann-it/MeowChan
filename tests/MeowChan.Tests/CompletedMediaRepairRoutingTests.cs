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
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkerStartReadsOnlyTheFencedOwnerAndExactMediaRow(bool existingFile)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        using StubImageBoard board = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.SetPaused(true);
        queue.ConfigureWorkState(store);
        ProbeThread thread = new(board.Board, new Uri(Url));
        WorkResource owner = store.CommitIntent(new()
            { Url = Url, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        queue.BindWork(thread, owner);
        string path = Path.Combine(directory.Path, "m1.bin");
        string alternatePath = Path.Combine(directory.Path, "m1-other.bin");
        if (existingFile) await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var row = new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = path, DownloadUrl = Download,
            TargetVolume = DownloadVolumeIdentity.Read(directory.Path) ?? "fixture-volume", ExpectedSize = 3,
            Status = MediaWorkStatus.Ready, Attempts = 1, LastAttemptAt = DateTimeOffset.UtcNow
        };
        Assert.True(store.CommitMedia(row));
        Assert.True(store.CommitMedia(row with { Variant = "archive-preview", Attempts = 2 }));
        Assert.True(store.CommitMedia(row with { DestinationPath = alternatePath, Attempts = 3 }));
        DownloadItem Item(string destination, long generation, string variant = "original") =>
            new DownloadItem(new(Download), destination, board, thread, "m1", 3, null, null, null, variant)
                .WithWorkAuthority(Url, generation).WithTargetVolume(row.TargetVolume);
        var item = Item(path, 1);
        var access = WorkStateAccess.For(store);

        using (access.Enter(Url))
        {
            long media = store.QueryCounts.MediaPointReads, owners = store.OwnerFactReads;
            Assert.True(queue.TryBeginDurableJobLocked(item, null, null, out var returned));
            Assert.Equal(1, store.QueryCounts.MediaPointReads - media);
            Assert.Equal(1, store.OwnerFactReads - owners);
            if (existingFile) Assert.Equal((row, owner.OutputRoot), returned!.Value);
            else Assert.Null(returned);

            Assert.True(queue.TryBeginDurableJobLocked(Item(path, 1, "archive-preview"), null, null, out var preview));
            if (existingFile) Assert.Equal(row with { Variant = "archive-preview", Attempts = 2 }, preview!.Value.Work);
            else Assert.Null(preview);
            Assert.False(queue.TryBeginDurableJobLocked(Item(path, 2), null, null, out _));
            Assert.False(queue.TryBeginDurableJobLocked(Item(path, 1, "different"), null, null, out _));
            Assert.False(queue.TryBeginDurableJobLocked(Item(Path.Combine(directory.Path, "absent-row.bin"), 1), null, null, out _));
        }

        // A replacement made while measurement owns no URL fence must be rejected on reentry.
        Assert.True(store.CommitMedia(row with { TargetVolume = "different-volume" }));
        Assert.True(store.CommitMedia(row with { DestinationPath = alternatePath, TargetVolume = "different-volume" }));
        using (access.Enter(Url))
        {
            Assert.False(queue.TryBeginDurableJobLocked(item, null, row, out _));
            Assert.False(queue.TryBeginDurableJobLocked(item.WithTargetVolume("different-volume"), null, row, out _));
            Assert.False(queue.TryBeginDurableJobLocked(Item(alternatePath, 1), null, row, out _));
        }
        queue.RetireWorkOwner(thread);
        using (access.Enter(Url))
        {
            long owners = store.OwnerFactReads;
            Assert.False(queue.TryBeginDurableJobLocked(item, null, null, out _));
            Assert.Equal(owners, store.OwnerFactReads);
        }
    }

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
