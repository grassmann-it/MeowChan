using System.Collections.Immutable;
using System.Numerics;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class PerceptualHashTests
{
    [Theory]
    [InlineData(0, 0x0000000000000000UL)]
    [InlineData(1, 0x3CE05615CB98E5E3UL)]
    [InlineData(2, 0x763D5F04BF0172A4UL)]
    [InlineData(3, 0x9AF74544A2B556A9UL)]
    public void PhotoDctV1ReferenceVectors(int pattern, ulong expected)
    {
        byte[] luma = new byte[32 * 32];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                luma[y * 32 + x] = (byte)(pattern switch
                {
                    0 => 200,
                    1 => 13 * x * x + 17 * y + 3 * x * y + 51,
                    2 => 9 * x + 23 * y + x * y,
                    _ => 9 * y + 23 * (31 - x) + y * (31 - x)
                } & 255);
        Assert.Equal("photo-dct-v1", PerceptualHash.Algorithm);
        Assert.Equal(expected, PerceptualHash.Compute(luma));
    }

    [Fact]
    public void BoundedRankingScansLargeCatalogWithStableTiesAndInclusiveThreshold()
    {
        var source = new MediaLibraryEntry(new ResourceId("test", "g", "42"), "", 1, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, "dir", "id", new string('a', 64), 100, "media", "original", "image.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        var high = new PhotoHashKey(new string('f', 64), 100);
        var candidates = Enumerable.Range(0, 100_000).Reverse().Select(i =>
            (new PhotoHashKey(i.ToString("x64"), 100),
                i == 2 ? 0UL : i == 1 ? 3UL : 1UL << 63, source with { Name = i.ToString() }, i == 2 ? 4 : 1));
        var result = PerceptualHash.Rank(0, 1, 3, candidates.Append((high, 0UL, source with { Name = "last" }, 1)), CancellationToken.None);
        Assert.Equal(new[] { "2", "last", "0" }, result.Select(item => item.Entry.Name));
        Assert.Equal(new[] { 0, 0, 1 }, result.Select(item => item.Distance));
        Assert.Equal(4, result[0].OccurrenceCount);
        Assert.Single(PerceptualHash.Rank(0, 64, 1, new[] { (high, ulong.MaxValue, source, 1) }, CancellationToken.None));

        Assert.NotNull(PhotoHashKey.Of(source, 100));
        Assert.Null(PhotoHashKey.Of(source with { Sha256 = null }, 100));
        Assert.Null(PhotoHashKey.Of(source with { Length = 101 }, 100));
        Assert.Null(PhotoHashKey.Of(source with { Historical = true }, 100));
        Assert.Null(PhotoHashKey.Of(source with { Variant = "preview" }, 100));
        Assert.Null(PhotoHashKey.Of(source with { Kind = SavedMediaKind.Video }, 100));
        Assert.Null(PhotoHashKey.Of(source with { Presence = MediaLibraryPresence.Missing }, 100));
    }

    [Fact]
    public void ReadViewMatchesAFullScanAndPinsRankingsToSourceParametersAndCommittedHashes()
    {
        MediaLibraryEntry source = new(new ResourceId("test", "g", "42"), "", 1, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, "dir", "source", new string('0', 64), 100, "media", "original", "source.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibraryEntry alias = source with { AssetId = "alias" };
        MediaLibraryEntry hidden = source with { AssetId = "hidden", Sha256 = new string('f', 64) };
        MediaLibraryEntry[] entries = Enumerable.Range(1, 4096).Select(i => source with { AssetId = $"asset-{i}", Sha256 = i.ToString("x64") })
            .Prepend(alias).Prepend(source).Append(hidden).ToArray();
        PhotoHashReadView view = new(entries, 100, entry => !ReferenceEquals(entry, hidden), CancellationToken.None);
        var requested = PhotoHashOccurrence.Of(source);
        Assert.True(view.TryGetSource(requested, out var found));
        Assert.False(view.TryGetSource(PhotoHashOccurrence.Of(hidden), out _));
        var hashes = entries.Where(entry => entry != alias).Select((entry, i) => (Key: PhotoHashKey.Of(entry, 100)!.Value,
            Hash: i == 1 ? 0x0001000100010001UL : (ulong)i)).ToImmutableDictionary(pair => pair.Key, pair => pair.Hash);
        var skipped = ImmutableHashSet<PhotoHashKey>.Empty;
        var expected = entries.Where(entry => entry != source && entry != hidden)
            .Select(entry => (Entry: entry, Key: PhotoHashKey.Of(entry, 100)!.Value))
            .Select(pair => (pair.Entry, pair.Key, Distance: BitOperations.PopCount(hashes[pair.Key])))
            .Where(pair => pair.Distance <= 4).OrderBy(pair => pair.Distance).ThenBy(pair => pair.Key).ToArray();
        var ranked = view.Rank(requested, found.Entry, found.Key, 0, 4, 500, hashes, skipped, CancellationToken.None);
        Assert.Equal(expected.Take(500).Select(pair => (pair.Entry, pair.Distance)), ranked.Matches.Select(match => (match.Entry, match.Distance)));
        Assert.Equal(4097, ranked.Indexed);
        Assert.Equal(4097, ranked.Eligible);
        Assert.Equal(1, ranked.Matches[0].OccurrenceCount);
        Assert.Same(alias, ranked.Matches[0].Entry);
        Assert.Same(ranked, view.Rank(requested, found.Entry, found.Key, 0, 4, 500, hashes, skipped, CancellationToken.None));

        var onlyAlias = view.Rank(requested, found.Entry, found.Key, 0, 0, 1, hashes, skipped, CancellationToken.None);
        Assert.Same(alias, Assert.Single(onlyAlias.Matches).Entry);
        var after = view.RankAfter(found.Entry, found.Key, 0, 4, (0, found.Key), hashes, skipped, CancellationToken.None).ToArray();
        Assert.Equal(expected.Skip(1).Select(pair => pair.Entry), after.Select(match => match.Entry));

        var withoutHash = hashes.Remove(expected[1].Key);
        Assert.Equal(ranked.Indexed - 1, view.Rank(requested, found.Entry, found.Key, 0, 4, 500, withoutHash, skipped, CancellationToken.None).Indexed);
        var withSkip = skipped.Add(expected[1].Key);
        Assert.Equal(ranked.Eligible - 1, view.Rank(requested, found.Entry, found.Key, 0, 4, 500, hashes, withSkip, CancellationToken.None).Eligible);
        Assert.True(view.TryGetSource(PhotoHashOccurrence.Of(alias), out var aliasSource));
        var reversed = view.Rank(PhotoHashOccurrence.Of(alias), aliasSource.Entry, aliasSource.Key, 0, 0, 1, hashes, skipped, CancellationToken.None);
        Assert.Same(source, Assert.Single(reversed.Matches).Entry);
    }

    [Fact]
    public void OldCacheUpgradesAndOnlyTheExactByteKeyIsReusableAfterRestart()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, PerceptualHashStore.FileName);
        ExecuteSql(path, "PRAGMA user_version=0; VACUUM");
        PerceptualHashStore first = new(profile.Path, 8);
        Assert.True(first.Initialize(CancellationToken.None));
        PhotoHashKey key = new(new string('a', 64), 123);
        first.Remember(key, 0xFEDCBA9876543210UL);
        Assert.Equal(1L, ExecuteSql(path, "PRAGMA user_version"));
        Assert.Equal("FEDCBA9876543210", ExecuteSql(path, "SELECT hex(hash) FROM photo_hashes"));
        PerceptualHashStore reopened = new(profile.Path, 8);
        Assert.True(reopened.Initialize(CancellationToken.None));
        Assert.Equal(0xFEDCBA9876543210UL, reopened.Hashes[key]);
        Assert.False(reopened.Hashes.ContainsKey(key with { Length = 124 }));
        Assert.False(reopened.Hashes.ContainsKey(key with { Sha256 = new string('b', 64) }));
    }

    [Fact]
    public void BatchPublishesOnlyCommittedHashesAndKeepsTheFirstValueForADuplicate()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, PerceptualHashStore.FileName);
        PerceptualHashStore store = new(profile.Path, 8);
        Assert.True(store.Initialize(CancellationToken.None));
        PhotoHashKey first = new(new string('a', 64), 1), second = new(new string('b', 64), 2);
        ExecuteSql(path, """
            CREATE TRIGGER fail_second BEFORE INSERT ON photo_hashes WHEN NEW.length=2
            BEGIN SELECT RAISE(ABORT, 'test write failure'); END;
            """);
        Assert.Throws<SqliteException>(() => store.RememberBatch([(first, 1UL), (second, 2UL)]));
        Assert.Empty(store.Hashes);
        Assert.Equal(0L, ExecuteSql(path, "SELECT count(*) FROM photo_hashes"));

        ExecuteSql(path, "DROP TRIGGER fail_second");
        var previous = store.Hashes;
        store.RememberBatch([(first, 1UL), (first, 99UL), (second, 2UL)]);
        PerceptualHashStore reopened = new(profile.Path, 8);
        Assert.True(reopened.Initialize(CancellationToken.None));
        Assert.Equal(2, reopened.Hashes.Count);
        Assert.Empty(previous);
        Assert.Equal(2, store.Hashes.Count);
        Assert.Equal(1UL, store.Hashes[first]);
        Assert.Equal(1UL, reopened.Hashes[first]);
        Assert.Equal(2UL, reopened.Hashes[second]);
    }

    [Fact]
    public void BatchAtSqlitePageLimitDoesNotPublishRolledBackRows()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, PerceptualHashStore.FileName);
        PerceptualHashStore store = new(profile.Path, 8);
        Assert.True(store.Initialize(CancellationToken.None));
        PhotoHashKey existing = new(new string('e', 64), 1);
        store.Remember(existing, 42);
        // One oversized row forces SQLITE_FULL after a small row has already been inserted.
        store.RememberBatch([(new(new string('a', 64), 1), 1UL), (new(new string('b', 8 * 1024 * 1024), 1), 2UL)]);
        Assert.True(store.Full);
        Assert.Equal(existing, Assert.Single(store.Hashes).Key);
        Assert.Equal(1L, ExecuteSql(path, "SELECT count(*) FROM photo_hashes"));
    }

    [Fact]
    public void CorruptCacheIsRebuiltButAnUnknownNewerCacheIsPreservedByteForByte()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, PerceptualHashStore.FileName);
        File.WriteAllBytes(path, new byte[4096]);
        Assert.True(new PerceptualHashStore(profile.Path, 8).Initialize(CancellationToken.None));
        Assert.Equal(1L, ExecuteSql(path, "PRAGMA user_version"));
        ExecuteSql(path, "PRAGMA user_version=9");
        byte[] future = File.ReadAllBytes(path);
        Assert.False(new PerceptualHashStore(profile.Path, 8).Initialize(CancellationToken.None));
        Assert.Equal(future, File.ReadAllBytes(path));
    }

    [Fact]
    public void VideoPosterAndPhotoRowsCoexistInV1AndRequireBothExactDigests()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, PerceptualHashStore.FileName);
        var original = new PhotoHashKey(new string('a', 64), 123);
        var poster = original with { PosterSha256 = new string('b', 64) };
        PerceptualHashStore v1 = new(profile.Path, 8);
        Assert.True(v1.Initialize(CancellationToken.None));
        v1.Remember(original, 17);
        PerceptualHashStore writer = new(profile.Path, 8);
        Assert.True(writer.Initialize(CancellationToken.None));
        writer.Remember(poster, 23);
        PerceptualHashStore reopened = new(profile.Path, 8);
        Assert.True(reopened.Initialize(CancellationToken.None));
        Assert.Equal(17UL, reopened.Hashes[original]);
        Assert.Equal(23UL, reopened.Hashes[poster]);
        Assert.False(reopened.Hashes.ContainsKey(poster with { Sha256 = new string('c', 64) }));
        Assert.False(reopened.Hashes.ContainsKey(poster with { PosterSha256 = new string('c', 64) }));
        Assert.Equal(1L, ExecuteSql(path, "SELECT count(*) FROM photo_hashes WHERE kind='photo'"));
        Assert.Equal(1L, ExecuteSql(path, "PRAGMA user_version"));
    }

    [Fact]
    public void TwoConsumersCannotEachSpendTheSameReadCredit()
    {
        TestClock clock = new();
        LocalMediaReadBudget bucket = new(clock) { MiBPerMinute = 1 };
        int successes = 0;
        Parallel.For(0, 2, ignored =>
        {
            if (bucket.TryTake(LocalMediaReadBudget.BlockBytes, out _)) Interlocked.Increment(ref successes);
        });
        Assert.Equal(1, successes);
        Assert.False(bucket.TryTake(LocalMediaReadBudget.BlockBytes, out TimeSpan untilBlock));
        Assert.Equal(TimeSpan.FromSeconds(15), untilBlock);
        clock.Now += TimeSpan.FromSeconds(15);
        Assert.True(bucket.TryTake(LocalMediaReadBudget.BlockBytes, out _));
        Assert.False(bucket.TryTake(1, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmallPhotoReadsCannotPassAFolderBlockButCancellationUnblocksThem(bool cancelFolder)
    {
        BudgetTime clock = new();
        LocalMediaReadBudget bucket = new(clock) { MiBPerMinute = 1 };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        using CancellationTokenSource folderCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        await bucket.ReserveAsync(LocalMediaReadBudget.BlockBytes, deadline.Token);
        Task folder = bucket.ReserveAsync(LocalMediaReadBudget.BlockBytes, folderCancellation.Token);
        await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(15));

        clock.Advance(TimeSpan.FromSeconds(3.75));
        Task photo = bucket.ReserveAsync(64 * 1024, deadline.Token);
        Assert.False(photo.IsCompleted);
        Assert.False(bucket.TryTake(8, out _));

        if (cancelFolder)
        {
            folderCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => folder);
        }
        else
        {
            clock.Advance(TimeSpan.FromSeconds(11.25));
            await folder;
            Assert.False(photo.IsCompleted);
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(18.75));
            clock.Advance(TimeSpan.FromSeconds(3.75));
        }
        await photo;
        Assert.False(bucket.TryTake(1, out _));
    }

    private sealed class TestClock : TimeProvider
    {
        internal TimeSpan Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }

    private static object? ExecuteSql(string path, string sql)
    {
        using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
