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

    [Theory]
    [InlineData(31)]
    [InlineData(4096)]
    public void PagedProjectionMatchesAFullScanWithABoundedPageAndDuplicateFallback(int librarySize)
    {
        const int pageSize = 16;
        CancellationToken token = CancellationToken.None;
        using TempDirectory profile = new();
        PerceptualHashStore store = new(profile.Path, 8, maxWarmBytes: 1024);
        Assert.True(store.Initialize(token));
        MediaLibraryEntry source = new(new ResourceId("test", "g", "42"), "", 1, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, "dir", "source", new string('0', 64), 100, "media", "original", "source.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibraryEntry alias = source with { AssetId = "alias", ImportItemId = "import-id" };
        MediaLibraryEntry hidden = source with { AssetId = "hidden", Directory = "hidden", Sha256 = new string('f', 64) };
        MediaLibraryEntry[] entries = Enumerable.Range(1, librarySize)
            .Select(i => source with { AssetId = $"asset-{i}", Sha256 = i.ToString("x64") })
            .Prepend(alias).Prepend(source).Append(hidden).ToArray();

        using PhotoLibraryProjection view = new(photoFileBytes: 100);
        foreach (MediaLibraryEntry entry in entries) view.Add(entry);
        view.Add(alias); // Repeated projection of the same occurrence.
        view.AddManifest(new("dir", "generation"));
        view.AddManifest(new("hidden", "original-generation"));
        view.AddManifest(new("hidden", "different-generation")); // This occurrence cannot authorize a read.
        view.Seal();
        var found = Assert.IsType<PhotoLibraryOccurrence>(view.Find(PhotoHashOccurrence.Of(source)));
        Assert.Null(view.Find(PhotoHashOccurrence.Of(hidden)));
        var hashes = entries.Where(entry => entry != alias).Select((entry, i) =>
            (Key: PhotoHashKey.Of(entry, 100)!.Value, Hash: (ulong)i)).ToDictionary(pair => pair.Key, pair => pair.Hash);
        foreach (var batch in hashes.Select(pair => (pair.Key, pair.Value)).Chunk(128)) store.RememberBatch(batch);
        Assert.InRange(store.WarmBytes, 1, 1024);

        int read = 0, largest = 0;
        long cursor = 0;
        while (view.ReadPage(cursor, pageSize, videos: false, token) is { Count: > 0 } page)
        {
            read += page.Count;
            largest = Math.Max(largest, page.Count);
            cursor = page[^1].Row;
        }
        Assert.Equal(librarySize + 2, read);
        Assert.Equal(pageSize, largest);

        var expected = entries.Where(entry => entry != source && entry != hidden)
            .Select(entry => (Entry: entry, Key: PhotoHashKey.Of(entry, 100)!.Value))
            .Select(pair => (pair.Entry, pair.Key, Distance: BitOperations.PopCount(hashes[pair.Key])))
            .Where(pair => pair.Distance <= 4).OrderBy(pair => pair.Distance).ThenBy(pair => pair.Key).ToArray();
        var ranked = Rank(limit: 16, distance: 4, after: null, skip: null, remove: null);
        Assert.Equal(expected.Take(16).Select(pair => (pair.Key, pair.Distance)), ranked.Matches);
        Assert.Equal(librarySize + 1, ranked.Indexed);
        Assert.Equal(librarySize + 1, ranked.Eligible);
        Assert.Equal(ranked.Matches, Rank(16, 4, null, null, null).Matches);

        var onlyAlias = Rank(1, 0, null, null, null);
        PhotoHashKey aliasKey = Assert.Single(onlyAlias.Matches).Key;
        var sibling = Assert.Single(view.ReadSiblings(aliasKey, video: false, after: 0, exclude: found.Row, pageSize, token));
        Assert.Equal(alias, sibling.Entry);
        Assert.Equal(alias.ImportItemId, sibling.Entry.ImportItemId);
        Assert.Equal("generation", sibling.Generation);
        var aliasSource = Assert.IsType<PhotoLibraryOccurrence>(view.Find(PhotoHashOccurrence.Of(alias)));
        Assert.Equal(source, Assert.Single(view.ReadSiblings(aliasKey, false, 0, aliasSource.Row, pageSize, token)).Entry);

        Assert.Equal(expected.Skip(1).Take(16).Select(pair => (pair.Key, pair.Distance)),
            Rank(16, 4, (0, aliasKey), null, null).Matches);
        Assert.Equal(ranked.Indexed - 1, Rank(16, 4, null, null, expected[1].Key).Indexed);
        Assert.Equal(ranked.Eligible - 1, Rank(16, 4, null, expected[1].Key, null).Eligible);

        (List<(PhotoHashKey Key, int Distance)> Matches, int Eligible, int Indexed) Rank(int limit, int distance,
            (int, PhotoHashKey)? after, PhotoHashKey? skip, PhotoHashKey? remove)
        {
            var top = new PhotoHashTopMatches<(PhotoHashKey, int)>(0, distance, limit, after);
            int eligible = 0, indexed = 0;
            PhotoHashKey afterKey = new("", 0);
            using var persisted = store.ReadPhotos(pageSize, token).GetEnumerator();
            bool more = persisted.MoveNext();
            while (view.ReadGroups(false, afterKey, found.Row, pageSize, token) is { Count: > 0 } groupPage)
            {
                Assert.InRange(groupPage.Count, 1, pageSize);
                afterKey = groupPage[^1].Key;
                foreach (var (key, occurrences) in groupPage)
                {
                    Assert.Equal(1, occurrences);
                    if (key == skip) continue;
                    eligible++;
                    while (more && persisted.Current.Key.CompareTo(key) < 0) more = persisted.MoveNext();
                    if (!more || persisted.Current.Key != key || key == remove) continue;
                    indexed++;
                    top.Add(key, persisted.Current.Hash, key, static (candidate, d) => (candidate, d));
                }
            }
            return (top.Ordered(), eligible, indexed);
        }
    }

    [Fact]
    public void DroppingTheProjectionClosesSqliteAfterTheLastReader()
    {
        using PhotoLibraryProjection projection = new(photoFileBytes: 100);
        projection.Seal();
        using var reader = projection.TryRetain();
        Assert.NotNull(reader);
        projection.Dispose();
        Assert.Null(projection.TryRetain());
        Assert.True(projection.IsOpenForTests);
        Assert.Empty(projection.ReadPage(0, 16, false, CancellationToken.None));
        reader.Dispose();
        Assert.False(projection.IsOpenForTests);
    }

    [Fact]
    public void WarmHashBudgetCanBeClearedOrDisabledWithoutRemovingSqliteRows()
    {
        using TempDirectory profile = new();
        PerceptualHashStore store = new(profile.Path, 8, maxWarmBytes: 1024);
        Assert.True(store.Initialize(CancellationToken.None));
        var entries = Enumerable.Range(1, 64).Select(i => (new PhotoHashKey(i.ToString("x64"), i), (ulong)i)).ToArray();
        store.RememberBatch(entries);
        Assert.InRange(store.WarmBytes, 1, 1024);
        store.ClearWarm();
        Assert.Equal(0, store.WarmBytes);
        Assert.True(store.TryGet(entries[0].Item1, out ulong first));
        Assert.Equal(1UL, first);
        Assert.InRange(store.WarmBytes, 1, 1024);

        PerceptualHashStore diskOnly = new(profile.Path, 8, maxWarmBytes: 0);
        Assert.True(diskOnly.Initialize(CancellationToken.None));
        Assert.Equal(entries.Length, diskOnly.ReadPhotos(16, CancellationToken.None).Count());
        Assert.True(diskOnly.TryGet(entries[^1].Item1, out ulong last));
        Assert.Equal(64UL, last);
        Assert.Equal(0, diskOnly.WarmBytes);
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
        Assert.True(reopened.TryGet(key, out ulong hash));
        Assert.Equal(0xFEDCBA9876543210UL, hash);
        Assert.False(reopened.TryGet(key with { Length = 124 }, out _));
        Assert.False(reopened.TryGet(key with { Sha256 = new string('b', 64) }, out _));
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
        Assert.Empty(store.ReadPhotos(1, CancellationToken.None));
        Assert.Equal(0L, ExecuteSql(path, "SELECT count(*) FROM photo_hashes"));

        ExecuteSql(path, "DROP TRIGGER fail_second");
        var previous = store.ReadPhotos(1, CancellationToken.None).ToArray();
        store.RememberBatch([(first, 1UL), (first, 99UL), (second, 2UL)]);
        PerceptualHashStore reopened = new(profile.Path, 8);
        Assert.True(reopened.Initialize(CancellationToken.None));
        Assert.Equal(2, reopened.ReadPhotos(1, CancellationToken.None).Count());
        Assert.Empty(previous);
        Assert.Equal(2, store.ReadPhotos(1, CancellationToken.None).Count());
        Assert.True(store.TryGet(first, out ulong firstHash));
        Assert.True(reopened.TryGet(first, out ulong reopenedFirst));
        Assert.True(reopened.TryGet(second, out ulong reopenedSecond));
        Assert.Equal(1UL, firstHash);
        Assert.Equal(1UL, reopenedFirst);
        Assert.Equal(2UL, reopenedSecond);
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
        Assert.Equal(existing, Assert.Single(store.ReadPhotos(1, CancellationToken.None)).Key);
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
        Assert.True(reopened.TryGet(original, out ulong originalHash));
        Assert.True(reopened.TryGet(poster, out ulong posterHash));
        Assert.Equal(17UL, originalHash);
        Assert.Equal(23UL, posterHash);
        Assert.False(reopened.TryGet(poster with { Sha256 = new string('c', 64) }, out _));
        Assert.False(reopened.TryGet(poster with { PosterSha256 = new string('c', 64) }, out _));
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
