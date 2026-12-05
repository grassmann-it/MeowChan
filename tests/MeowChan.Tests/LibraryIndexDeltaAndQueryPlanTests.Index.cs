using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed partial class LibraryIndexDeltaAndQueryPlanTests
{
    // ---- P-057 · library index: keyset with cutoff, media-only reads, buffered cache ------------------------------------------

    private static async Task<List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)>> ThreadListAsync(string profile,
        Func<int, Task>? afterPage = null)
    {
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        int pages = 0;
        return await MediaLibraryIndexBuilder.ReadThreadListAsync(async (cursor, newer, token) =>
        {
            MediaIndexPage page = await reader.ReadMediaIndexPageAsync(cursor, newer, token);
            if (afterPage != null) await afterPage(++pages);
            return page;
        }, default);
    }

    private static Task<int> SqlAsync(string profile, string sql)
    {
        return Run();
        async Task<int> Run()
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            return await catalog.WriteAsync((connection, transaction) =>
            {
                using SqliteCommand command = ArchiveSql.Command(connection, transaction, sql);
                return command.ExecuteNonQuery();
            });
        }
    }

    [Fact]
    public async Task KeysetPagesListThreadsWithEqualCaptureTimesExactlyOnceInIdentityOrder()
    {
        using TempDirectory temp = new();
        // Every seeded thread has the same order key: only the identity tie breaker separates them across pages.
        int count = 2 * ArchiveReader.MediaIndexPageSize + 17;
        await MediaLibraryIndexTests.SeedMetadataThreadsAsync(temp.Path, count);

        List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)> threads = await ThreadListAsync(temp.Path);

        Assert.Equal(count, threads.Count);
        Assert.Equal(Enumerable.Range(1, count).Select(n => n.ToString("D5")), threads.Select(thread => thread.Summary.Id.Thread));
        Assert.All(threads, thread => Assert.NotNull(thread.Directories));
    }

    [Fact]
    public async Task AThreadCapturedBetweenPagesIsPickedUpOnceByTheCutoffPass()
    {
        using TempDirectory temp = new();
        int count = 2 * ArchiveReader.MediaIndexPageSize + 5;
        await MediaLibraryIndexTests.SeedMetadataThreadsAsync(temp.Path, count);
        string tail = count.ToString("D5"), head = 1.ToString("D5");
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);

        // After the first page, the last thread (not read yet) and the first (already read) are captured again: both move to the front.
        List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)> threads = await ThreadListAsync(temp.Path, async page =>
        {
            if (page != 1) return;
            await catalog.WriteAsync((connection, transaction) =>
            {
                using SqliteCommand command = ArchiveSql.Command(connection, transaction,
                    $"UPDATE archive_threads SET last_captured_at='2026-12-01T00:00:00.0000000+00:00',revision=revision+1 WHERE thread IN ('{tail}','{head}')");
                return command.ExecuteNonQuery();
            });
        });

        Assert.Equal(count, threads.Count);
        Assert.Equal(count, threads.Select(thread => thread.Summary.Id).Distinct().Count());
        // Both are listed in front with their newest summary, as a fresh list would order them.
        Assert.Equal(new[] { head, tail }, threads.Take(2).Select(thread => thread.Summary.Id.Thread));
        Assert.All(threads.Take(2), thread => Assert.Equal(1, thread.Summary.Revision));
        List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)> fresh = await ThreadListAsync(temp.Path);
        Assert.Equal(fresh.Select(thread => thread.Summary), threads.Select(thread => thread.Summary));
    }

    [Fact]
    public async Task TheKeysetPageUsesTheCaptureOrderIndexAndAnOldCatalogGetsIt()
    {
        using TempDirectory temp = new();
        await MediaLibraryIndexTests.SeedMetadataThreadsAsync(temp.Path, 3);
        string Plan(SqliteConnection connection, string where)
        {
            using SqliteCommand explain = connection.CreateCommand();
            explain.CommandText = "EXPLAIN QUERY PLAN SELECT t.source FROM archive_threads t " + where
                + $" ORDER BY {ArchiveSql.ThreadCaptureOrderKey} DESC,t.source,t.board,t.thread LIMIT 200";
            explain.Parameters.AddWithValue("$key", "2026-11-01T00:00:00.0000000+00:00");
            explain.Parameters.AddWithValue("$source", "metadata");
            explain.Parameters.AddWithValue("$board", "b");
            explain.Parameters.AddWithValue("$thread", "00001");
            using SqliteDataReader rows = explain.ExecuteReader();
            List<string> details = new();
            while (rows.Read()) details.Add(rows.GetString(3));
            return string.Join(" | ", details);
        }
        string keyset = $"WHERE ({ArchiveSql.ThreadCaptureOrderKey}<$key OR {ArchiveSql.ThreadCaptureOrderKey}=$key AND (t.source,t.board,t.thread)>($source,$board,$thread))";
        string database = Path.Combine(temp.Path, "archive.db");
        using (SqliteConnection connection = ArchiveSql.OpenConnection(database, SqliteOpenMode.ReadOnly))
        {
            foreach (string where in new[] { "", keyset })
            {
                string plan = Plan(connection, where);
                Assert.Contains("archive_thread_capture_order", plan, StringComparison.Ordinal);
                Assert.DoesNotContain("TEMP B-TREE", plan, StringComparison.Ordinal);
            }
        }
        List<ArchiveThreadSummary> before = (await ThreadListAsync(temp.Path)).Select(thread => thread.Summary).ToList();

        // A catalog saved before the index existed reads the same rows (by sorting) and gets the index on its next open.
        await SqlAsync(temp.Path, "DROP INDEX archive_thread_capture_order");
        using (SqliteConnection connection = ArchiveSql.OpenConnection(database, SqliteOpenMode.ReadOnly))
        {
            Assert.DoesNotContain("archive_thread_capture_order", Plan(connection, keyset), StringComparison.Ordinal);
        }
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path))
        {
            MediaIndexPage page = await reader.ReadMediaIndexPageAsync(null, null, default);
            Assert.Equal(before, page.Items);
        }
        await SqlAsync(temp.Path, "SELECT 1"); // opening the catalog for writing adds the index again
        using (SqliteConnection connection = ArchiveSql.OpenConnection(database, SqliteOpenMode.ReadOnly))
            Assert.Contains("archive_thread_capture_order", Plan(connection, keyset), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheMediaReadCarriesNoPostTextAndProjectsTheSameEntries()
    {
        using TempDirectory temp = new();
        await MediaLibraryIndexTests.SeedAsync(temp.Path);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        foreach (ResourceId id in new[] { MediaLibraryIndexTests.A, MediaLibraryIndexTests.B })
        {
            ArchivedThreadView full = (await reader.ReadThreadAsync(id))!;
            ArchivedThreadView media = (await reader.ReadThreadMediaAsync(id))!;

            Assert.Contains(full.Posts, post => post.Html != null);
            Assert.All(media.Posts, post => Assert.True(post.Html == null && post.Subject == null && post.Author == null));
            Assert.Equal(full.Summary, media.Summary);
            Assert.Equal(full.MediaDirectories, media.MediaDirectories);
            Assert.Equal(full.Posts.Select(post => (post.PostId, post.Ordinal, post.PostedAt, post.IsDeleted)),
                media.Posts.Select(post => (post.PostId, post.Ordinal, post.PostedAt, post.IsDeleted)));
            Assert.Equal(full.Posts.SelectMany(post => post.Attachments ?? []), media.Posts.SelectMany(post => post.Attachments ?? []));

            List<MeowChan.Storage.MediaAssetSnapshot> manifests = new();
            foreach (string directory in full.MediaDirectories) manifests.Add(await MeowChan.Storage.MediaAssetReader.OpenAsync(directory));
            Assert.Equal(MediaLibraryIndexBuilder.EntriesOf(full, manifests), MediaLibraryIndexBuilder.EntriesOf(media, manifests));
        }
        // The full build over media reads equals what it was before: the same entries as a fresh build of the same profile.
        MediaLibrarySnapshot built = await MediaLibraryIndexTests.BuildAsync(temp.Path);
        Assert.True(built.Complete);
        Assert.Equal(4, built.Entries.Count);
    }

    [Fact]
    public async Task ThePlainCacheLowerBoundNeverExceedsTheWrittenSizeAndAnEarlyPackedChoiceReadsBackTheSame()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "cache", MediaLibraryIndexCache.FileName);
        MediaLibrarySnapshot snapshot = MediaLibraryIndexBenchmark.Synthetic(3_000);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Written, (await MediaLibraryIndexCache.SaveAsync(path, snapshot, MediaLibraryIndexCache.DefaultLimitBytes)).Status);
        long plain = new FileInfo(path).Length;
        long bound = MediaLibraryIndexCache.PlainLowerBoundBytes(snapshot.Entries);
        Assert.InRange(bound, 1, plain);

        // A budget below the bound goes straight to the packed file; it reads back the same index.
        string packedPath = Path.Combine(temp.Path, "packed", MediaLibraryIndexCache.FileName);
        MediaLibraryIndexCacheWrite packed = await MediaLibraryIndexCache.SaveAsync(packedPath, snapshot, bound - 1);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Written, packed.Status);
        Assert.True(File.Exists(packedPath + ".gz"));
        Assert.False(File.Exists(packedPath));
        Assert.Equal(snapshot.Entries, MediaLibraryIndexCacheSync.Load(packedPath)!.Entries);
        Assert.Equal(snapshot.Entries, MediaLibraryIndexCacheSync.Load(path)!.Entries);
    }
}
