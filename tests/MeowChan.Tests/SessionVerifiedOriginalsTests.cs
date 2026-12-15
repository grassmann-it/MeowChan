using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

// Storage without a durable file-version proof (every Unix filesystem) never yields a verification receipt. Every
// check of a watch then proposes each saved file for another full read, without end. With the setting on (it is off
// by default), a file measured in this session waits the configured hours while it keeps the measured identity;
// anything else is measured again as before.
public sealed class SessionVerifiedOriginalsTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string Volume = "fixture-volume";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Period = TimeSpan.FromHours(72);

    [Fact]
    public void EveryPartOfTheKeyCounts()
    {
        UInt128 key = SessionVerifiedOriginals.Key(["source", "board", "123", "media", "original", "/root/a.bin", "asset", "volume"]);
        Assert.Equal(key, SessionVerifiedOriginals.Key(["source", "board", "123", "media", "original", "/root/a.bin", "asset", "volume"]));
        Assert.NotEqual(key, SessionVerifiedOriginals.Key(["source", "board", "123", "media", "original", "/root/a.bin", "other", "volume"]));
        Assert.NotEqual(key, SessionVerifiedOriginals.Key(["source", "board", "123", "media", "original", "/root/a.bin", "asset", "other"]));
        Assert.NotEqual(key, SessionVerifiedOriginals.Key(["source", "board", "123", "media", "original", "/root/b.bin", "asset", "volume"]));
        // Parts never run into each other.
        Assert.NotEqual(SessionVerifiedOriginals.Key(["ab", "c"]), SessionVerifiedOriginals.Key(["a", "bc"]));
        Assert.NotEqual(SessionVerifiedOriginals.Key(["ab"]), SessionVerifiedOriginals.Key(["a", "b"]));
        // A key longer than the stack buffer takes the pooled path and stays deterministic.
        string longPart = new('x', 4_000);
        Assert.Equal(SessionVerifiedOriginals.Key([longPart, "a"]), SessionVerifiedOriginals.Key([longPart, "a"]));
        Assert.NotEqual(SessionVerifiedOriginals.Key([longPart, "a"]), SessionVerifiedOriginals.Key([longPart, "b"]));
    }

    [Fact]
    public void AMeasuredFileWaitsForThePeriodAndNoLonger()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "original.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        if (RegularProfileFile.TryGetIdentity(path) is not { } measured) return; // no file identity on this platform
        SessionVerifiedOriginals originals = new();
        UInt128 key = SessionVerifiedOriginals.Key(["a"]);
        int reads = 0;
        RegularProfileFileIdentity? Read() { reads++; return RegularProfileFile.TryGetIdentity(path); }

        Assert.False(originals.IsUnchanged(key, Start, Period, Read));
        Assert.Equal(0, reads); // an unknown file is not even looked at

        originals.Remember(key, measured, Start, Period);
        Assert.True(originals.IsUnchanged(key, Start, Period, Read));
        Assert.True(originals.IsUnchanged(key, Start + Period - TimeSpan.FromSeconds(1), Period, Read));
        Assert.Equal(1, originals.Count);

        // The period ends the wait even though the file is unchanged, and the entry is gone until the next measurement.
        Assert.False(originals.IsUnchanged(key, Start + Period, Period, Read));
        Assert.Equal(0, originals.Count);
        Assert.False(originals.IsUnchanged(key, Start, Period, Read));

        // A clock that went back does not make an old measurement young.
        originals.Remember(key, measured, Start, Period);
        Assert.False(originals.IsUnchanged(key, Start - TimeSpan.FromSeconds(1), Period, Read));
        Assert.Equal(0, originals.Count);
    }

    [Fact]
    public void AChangedReplacedOrMissingFileIsMeasuredAgain()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "original.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        if (RegularProfileFile.TryGetIdentity(path) is not { } measured) return; // no file identity on this platform
        SessionVerifiedOriginals originals = new();
        UInt128 key = SessionVerifiedOriginals.Key(["a"]);
        RegularProfileFileIdentity? Read() => RegularProfileFile.TryGetIdentity(path);

        originals.Remember(key, measured, Start, Period);
        File.AppendAllText(path, "more");
        Assert.False(originals.IsUnchanged(key, Start, Period, Read));
        Assert.Equal(0, originals.Count);

        // Another file of the same length under the same name is another file.
        RegularProfileFileIdentity grown = Assert.IsType<RegularProfileFileIdentity>(Read());
        originals.Remember(key, grown, Start, Period);
        string replacement = Path.Combine(directory.Path, "replacement.bin");
        File.WriteAllBytes(replacement, File.ReadAllBytes(path));
        File.Move(replacement, path, overwrite: true);
        Assert.False(originals.IsUnchanged(key, Start, Period, Read));

        originals.Remember(key, Assert.IsType<RegularProfileFileIdentity>(Read()), Start, Period);
        File.Delete(path);
        Assert.False(originals.IsUnchanged(key, Start, Period, Read));
        Assert.Equal(0, originals.Count);
    }

    [Fact]
    public void AFullRecordDropsExpiredEntriesFirstAndOtherwiseStartsOver()
    {
        RegularProfileFileIdentity file = new(1, 2, 3, 4, 5, 6, 7);
        SessionVerifiedOriginals originals = new(capacity: 2);
        UInt128 first = SessionVerifiedOriginals.Key(["1"]), second = SessionVerifiedOriginals.Key(["2"]),
            third = SessionVerifiedOriginals.Key(["3"]), fourth = SessionVerifiedOriginals.Key(["4"]);
        originals.Remember(first, file, Start, Period);
        originals.Remember(second, file, Start + TimeSpan.FromHours(1), Period);
        originals.Remember(second, file, Start + TimeSpan.FromHours(2), Period); // a known key never evicts
        Assert.Equal(2, originals.Count);

        // Only the first entry has expired by now.
        originals.Remember(third, file, Start + Period, Period);
        Assert.Equal(2, originals.Count);
        Assert.False(originals.IsUnchanged(first, Start + Period, Period, () => file));
        Assert.True(originals.IsUnchanged(second, Start + Period, Period, () => file));
        Assert.True(originals.IsUnchanged(third, Start + Period, Period, () => file));

        // Nothing has expired: forgetting everything is safe, the files are simply measured again.
        originals.Remember(fourth, file, Start + Period, Period);
        Assert.Equal(1, originals.Count);
        Assert.True(originals.IsUnchanged(fourth, Start + Period, Period, () => file));
        Assert.False(originals.IsUnchanged(second, Start + Period, Period, () => file));
    }

    [Fact]
    public async Task TheSettingIsOffByDefaultAndKeepsItsPlannedRange()
    {
        await using DownloadQueue queue = new(1, 1L << 30);
        Assert.Equal((0, 0, 720), (DownloadQueue.SessionVerifiedOriginalHoursDefault,
            DownloadQueue.SessionVerifiedOriginalHoursMinimum, DownloadQueue.SessionVerifiedOriginalHoursMaximum));
        Assert.Equal(0, queue.SessionVerifiedOriginalHours);
        queue.SessionVerifiedOriginalHours = 72;
        Assert.Equal(72, queue.SessionVerifiedOriginalHours);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.SessionVerifiedOriginalHours = -1; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.SessionVerifiedOriginalHours = 721; });
        Assert.Equal(72, queue.SessionVerifiedOriginalHours);
    }

    [Fact]
    public async Task TheQueueRemembersOnlyAResultWithoutAReceiptForTheFileItMeasured()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "m1.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        if (RegularProfileFile.TryGetIdentity(path) is not { } measured) return; // no file identity on this platform
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new()
            { Url = Url, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: new FixedClock(Start));
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        try
        {
            const string download = "https://stub.test/m1.bin";
            string asset = new('a', 64);
            DownloadItem item = new(new Uri(download), path, board, thread, "m1");
            MediaWork row = new()
            {
                ResourceUrl = owner.Url, Generation = owner.Generation, MediaIdentifier = "m1", DestinationPath = path,
                DownloadUrl = download, TargetVolume = Volume, Status = MediaWorkStatus.Succeeded, CommittedAssetId = asset
            };
            object job = Job(item);
            MediaCommitResult committed = new(path, 3, new string('b', 64), Reused: true) { AssetId = asset, MeasuredFile = measured };
            DateTimeOffset later = Start + TimeSpan.FromHours(1);

            // Off by default: nothing is remembered and every check proposes the file as before.
            thread.MarkMediaAsDownloaded("m1", path);
            Remember(queue, job, item, row, committed);
            Assert.Equal(0, queue.SessionVerifiedOriginalCount);
            Assert.False(Has(queue, item, owner, row, job, later));
            queue.SessionVerifiedOriginalHours = 72;
            Assert.False(Has(queue, item, owner, row, job, later));

            // A durable receipt governs on its own; a measurement of another file state proves nothing about this one.
            VerifiedMediaReceipt receipt = new(new VerifiedOriginalStamp(path, measured, measured, asset), Volume, Start);
            Remember(queue, job, item, row with { VerificationReceipt = receipt }, committed);
            Remember(queue, job, item, row, committed with { MeasuredFile = measured with { Size = measured.Size + 1 } });
            Remember(queue, job, item, row with { Status = MediaWorkStatus.Waiting }, committed);
            Remember(queue, job, item, row, committed with { MeasuredFile = null });
            Assert.Equal(0, queue.SessionVerifiedOriginalCount);

            Remember(queue, job, item, row, committed);
            Assert.Equal(1, queue.SessionVerifiedOriginalCount);
            Assert.True(Has(queue, item, owner, row, job, later));
            // Another committed asset or volume under the same job is another file as far as the record knows.
            Assert.False(Has(queue, item, owner, row with { CommittedAssetId = new string('c', 64) }, job, later));
            Assert.False(Has(queue, item, owner, row with { TargetVolume = "other-volume" }, job, later));
            Assert.True(Has(queue, item, owner, row, job, later));

            // The wait ends with the configured hours.
            queue.SessionVerifiedOriginalHours = 2;
            Assert.True(Has(queue, item, owner, row, job, later));
            Assert.False(Has(queue, item, owner, row, job, Start + TimeSpan.FromHours(2)));
            Assert.Equal(0, queue.SessionVerifiedOriginalCount);

            // A changed file is proposed for a full read again.
            Remember(queue, job, item, row, committed);
            Assert.True(Has(queue, item, owner, row, job, later));
            File.AppendAllText(path, "changed");
            Assert.False(Has(queue, item, owner, row, job, later));
            Assert.Equal(0, queue.SessionVerifiedOriginalCount);

            // Turning the setting off forgets everything at once.
            RegularProfileFileIdentity changed = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(path));
            Remember(queue, job, item, row, committed with { MeasuredFile = changed });
            Assert.Equal(1, queue.SessionVerifiedOriginalCount);
            queue.SessionVerifiedOriginalHours = 0;
            Assert.Equal(0, queue.SessionVerifiedOriginalCount);
            Assert.False(Has(queue, item, owner, row, job, later));

            // A file this queue just published counts as measured. Like a receipt, the record stands only while the
            // live watch counts that destination as saved.
            queue.SessionVerifiedOriginalHours = 72;
            const string secondDownload = "https://stub.test/m2.bin";
            string secondPath = Path.Combine(directory.Path, "m2.bin");
            File.WriteAllBytes(secondPath, [4, 5]);
            RegularProfileFileIdentity published = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(secondPath));
            DownloadItem second = new(new Uri(secondDownload), secondPath, board, thread, "m2");
            MediaWork secondRow = row with { MediaIdentifier = "m2", DestinationPath = secondPath, DownloadUrl = secondDownload };
            object secondJob = Job(second);
            Remember(queue, secondJob, second, secondRow,
                new MediaCommitResult(secondPath, 2, new string('d', 64), Reused: false) { AssetId = asset, PublishedFile = published });
            Assert.Equal(1, queue.SessionVerifiedOriginalCount);
            Assert.False(Has(queue, second, owner, secondRow, secondJob, later));
            thread.MarkMediaAsDownloaded("m2", secondPath);
            Assert.True(Has(queue, second, owner, secondRow, secondJob, later));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    private static object Job(DownloadItem item)
    {
        object prepared = typeof(DownloadQueue).GetMethod("Prepare", Hidden, [typeof(DownloadItem)])!.Invoke(null, [item])!;
        return prepared.GetType().GetProperty("Job")!.GetValue(prepared)!;
    }

    private static void Remember(DownloadQueue queue, object job, DownloadItem item, MediaWork row, MediaCommitResult committed) =>
        typeof(DownloadQueue).GetMethod("RememberSessionVerifiedOriginal", Hidden)!.Invoke(queue, [job, item, row, committed]);

    private static bool Has(DownloadQueue queue, DownloadItem item, WorkResource owner, MediaWork row, object job, DateTimeOffset now) =>
        (bool)typeof(DownloadQueue).GetMethod("HasSessionVerifiedOriginal", Hidden)!.Invoke(queue, [item, owner, row, job, now])!;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
