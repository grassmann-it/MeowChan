using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ArchiveFilenameSearchPagingRegressionTests
{
    private const string LiteralName = "same%_original.jpg";
    private const string WildcardDecoyName = "sameZXoriginal.jpg";

    [Fact]
    public async Task LargeMetadataCatalogHasExactDisjointOrderedPagesAndLiteralWildcardCounts()
    {
        using TempDirectory directory = new();
        ArchiveFilenameHit[] named = await SeedMetadata(directory.Path);
        ArchiveFilenameHit[] literal = named.Where(hit => hit.OriginalName == LiteralName).ToArray();
        ArchiveFilenameHit[] decoys = named.Where(hit => hit.OriginalName == WildcardDecoyName).ToArray();
        Assert.Equal(1152, named.Length); // 1224 attachments, including 72 unknown original names.
        Assert.Equal(1080, literal.Length); // More than two maximum-size pages, not a one-page fixture.
        Assert.Equal(72, decoys.Length);
        Assert.Equal(3, literal.Select(hit => hit.Thread.Source).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(18, literal.Select(hit => hit.Thread).Distinct().Count());
        Assert.Contains(literal, hit => hit.PostIsDeleted && hit.AttachmentIsDeleted);
        Assert.Contains(literal, hit => !hit.PostIsDeleted && !hit.AttachmentIsDeleted);
        Assert.Contains(literal, hit => hit.AttachmentRevisionKey == null);
        Assert.Contains(literal, hit => hit.AttachmentRevisionKey != null);
        Assert.Contains(literal, hit => hit.Variant == "preview");
        Assert.Contains(literal, hit => hit.Variant == "original");

        await using var reader = await ArchiveReader.OpenAsync(directory.Path);
        // An independent fixture oracle, not the query's own first page, defines the whole result.
        // 500 yields 500/500/80; 137 cuts within posts and at different source/thread boundaries.
        await AssertPages(reader, "SAME%_ORIGINAL", literal, 500);
        await AssertPages(reader, "SAME%_ORIGINAL", literal, 137);
        // Percent and underscore must stay literal even when a SQL-LIKE implementation would
        // expand each search to all named attachments, including the 72 ordinary-name decoys.
        foreach (string text in new[] { "%", "_", "%_" })
            await AssertPages(reader, text, literal, 500);
        await AssertPages(reader, WildcardDecoyName, decoys, 500);
        await AssertPages(reader, "", named, 500);

        // All 1224 planned paths contain this marker AND LiteralName; they are not name evidence.
        var pathOnly = await reader.SearchFilenamesAsync(new("path-only-marker"), limit: 500);
        Assert.Equal(0L, pathOnly.TotalCount);
        Assert.Empty(pathOnly.Items);
    }

    [Fact]
    public async Task EmptyFilenamePagesSkipThePageSelectAndPreserveUnicodeCountsAndCancellation()
    {
        using TempDirectory directory = new();
        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        await using (var catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease)) { }
        string databasePath = Path.Combine(directory.Path, "archive.db");
        using (SqliteConnection write = ArchiveSql.OpenConnection(databasePath, SqliteOpenMode.ReadWrite))
        using (SqliteTransaction writeTx = write.BeginTransaction())
        {
            using SqliteCommand seed = ArchiveSql.Command(write, writeTx, """
                INSERT INTO archive_threads(source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,revision)
                VALUES('4chan','g','100','https://example.org/thread/100','unicode',$media,2,0,'2026-11-05T00:00:00.0000000+00:00',4);
                INSERT INTO archive_posts(source,board,thread,post,ordinal,fields,is_deleted)
                VALUES('4chan','g','100','100',0,0,0);
                INSERT INTO archive_attachments(source,board,thread,post,position,variant,original_name,planned_path,is_deleted,attachment_revision_key)
                VALUES('4chan','g','100','100',0,'original','ÄΩ-é_first.jpg',$path,0,'rev-0'),
                      ('4chan','g','100','100',1,'original','äω-É_second.jpg',$path,0,'rev-1'),
                      ('4chan','g','100','100',2,'original','猫_bild.png',$path,0,'rev-2'),
                      ('4chan','g','100','100',3,'original',NULL,$path,0,NULL);
                """);
            seed.Parameters.AddWithValue("$media", Path.Combine(directory.Path, "absent-media"));
            seed.Parameters.AddWithValue("$path", Path.Combine(directory.Path, "absent-media", "path-only.jpg"));
            seed.ExecuteNonQuery();
            writeTx.Commit();
        }

        using SqliteConnection connection = ArchiveSql.OpenConnection(databasePath, SqliteOpenMode.ReadOnly);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        List<string> statements = new();
        SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)((_, sql) =>
        {
            if (!string.IsNullOrEmpty(sql)) statements.Add(sql);
        }), null);

        // Zero hits (Unicode): only the count statement runs; zero page SELECTs.
        ArchiveFilenamePage none = ArchiveSql.SearchFilenames(connection, transaction, new("不存在"), offset: 0, limit: 100, CancellationToken.None);
        Assert.Equal(0L, none.TotalCount);
        Assert.Equal(0, none.Offset);
        Assert.Empty(none.Items);
        Assert.Single(statements);
        Assert.DoesNotContain(statements, sql => sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase));

        // Offset equals total (Unicode case-insensitive): zero page SELECTs.
        statements.Clear();
        ArchiveFilenamePage atEnd = ArchiveSql.SearchFilenames(connection, transaction, new("äω-é"), offset: 2, limit: 100, CancellationToken.None);
        Assert.Equal(2L, atEnd.TotalCount);
        Assert.Equal(2, atEnd.Offset);
        Assert.Empty(atEnd.Items);
        Assert.Single(statements);
        Assert.DoesNotContain(statements, sql => sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase));

        // Offset beyond total: zero page SELECTs, requested offset preserved.
        statements.Clear();
        ArchiveFilenamePage beyond = ArchiveSql.SearchFilenames(connection, transaction, new("äω-é"), offset: 25, limit: 100, CancellationToken.None);
        Assert.Equal(2L, beyond.TotalCount);
        Assert.Equal(25, beyond.Offset);
        Assert.Empty(beyond.Items);
        Assert.Single(statements);
        Assert.DoesNotContain(statements, sql => sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase));

        // Real follow-up page (Unicode): count + schema pragma + 1 page SELECT.
        statements.Clear();
        ArchiveFilenamePage followUp = ArchiveSql.SearchFilenames(connection, transaction, new("ÄΩ-É"), offset: 1, limit: 1, CancellationToken.None);
        Assert.Equal(2L, followUp.TotalCount);
        Assert.Equal(1, followUp.Offset);
        ArchiveFilenameHit item = Assert.Single(followUp.Items);
        Assert.Equal("äω-É_second.jpg", item.OriginalName);
        Assert.Equal(1, item.Position);
        Assert.Equal(1, statements.Count(sql => sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase)));

        // Cancellation triggered during the count is still observed before returning an empty page.
        using CancellationTokenSource cancellation = new();
        int traced = 0;
        SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)((_, _) =>
        {
            if (++traced == 1) cancellation.Cancel();
        }), null);
        OperationCanceledException canceled = Assert.Throws<OperationCanceledException>(() =>
            ArchiveSql.SearchFilenames(connection, transaction, new("不存在"), offset: 0, limit: 100, cancellation.Token));
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.Equal(1, traced);

        // The same contract applies when SQLite calls the predicate during the page SELECT.
        using CancellationTokenSource pageCancellation = new();
        int tracedPages = 0;
        SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)((_, sql) =>
        {
            if (sql?.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) == true)
            {
                tracedPages++;
                pageCancellation.Cancel();
            }
        }), null);
        OperationCanceledException canceledPage = Assert.Throws<OperationCanceledException>(() =>
            ArchiveSql.SearchFilenames(connection, transaction, new("ÄΩ-É"), offset: 1, limit: 1, pageCancellation.Token));
        Assert.Equal(pageCancellation.Token, canceledPage.CancellationToken);
        Assert.Equal(1, tracedPages);
    }

    [Fact]
    public void BatchedMediaDirectoriesForSixHundredThreadsExecuteExactlyTwoDirectorySelects()
    {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        using (SqliteCommand seed = connection.CreateCommand())
        {
            seed.CommandText = """
                CREATE TABLE archive_media_directories(source TEXT,board TEXT,thread TEXT,directory TEXT);
                WITH RECURSIVE n(i) AS (SELECT 2 UNION ALL SELECT i+1 FROM n WHERE i<599)
                INSERT INTO archive_media_directories SELECT '4chan','g',printf('%04d',i),'/media/'||printf('%04d',i) FROM n;
                INSERT INTO archive_media_directories VALUES('4chan','g','0000','/z/root2'),('4chan','g','0000','/a/root1');
                """;
            seed.ExecuteNonQuery();
        }

        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        ResourceId[] ids = Enumerable.Range(0, 600).Select(index => new ResourceId("4chan", "g", index.ToString("D4"))).ToArray();
        List<string> statements = new();
        SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)((_, sql) =>
        {
            if (!string.IsNullOrEmpty(sql)) statements.Add(sql);
        }), null);

        IReadOnlyDictionary<ResourceId, IReadOnlyList<string>> batch =
            ArchiveSql.ReadMediaDirectoriesBatch(connection, transaction, ids, CancellationToken.None);

        Assert.Equal(2, statements.Count);
        Assert.All(statements, sql => Assert.Contains("archive_media_directories", sql, StringComparison.Ordinal));
        Assert.Equal(600, batch.Count);
        Assert.Equal(new[] { "/a/root1", "/z/root2" }, batch[ids[0]]);
        Assert.Empty(batch[ids[1]]);
        foreach (ResourceId id in ids)
            Assert.Equal(ArchiveSql.ReadMediaDirectories(connection, transaction, id), batch[id]);
    }

    [Fact]
    public async Task GalleryResolutionAcrossMultipleThreadsAndRootsPreservesOrderAndPostText()
    {
        using TempDirectory profile = new();
        ResourceId first = new("4chan", "g", "10");
        ResourceId second = new("4chan", "g", "20");
        ResourceId third = new("4chan", "g", "30");
        string firstRootA = Path.Combine(profile.Path, "media", "10-a");
        string firstRootB = Path.Combine(profile.Path, "media", "10-b");
        string secondRoot = Path.Combine(profile.Path, "media", "20");
        string thirdRoot = Path.Combine(profile.Path, "media", "30");

        byte[] bytesA = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 };
        byte[] bytesB = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2 };
        byte[] bytesC = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 3 };
        byte[] bytesD = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 4 };

        await MediaLibraryIndexTests.WriteManifestAsync(firstRootA, first, new MediaLibraryIndexTests.File_("d_rootA.png", "m1", bytesA, "100", 0));
        await MediaLibraryIndexTests.WriteManifestAsync(firstRootB, first, new MediaLibraryIndexTests.File_("b_rootB.png", "m2", bytesB, "101", 0));
        await MediaLibraryIndexTests.WriteManifestAsync(secondRoot, second, new MediaLibraryIndexTests.File_("c_second.png", "m3", bytesC, "200", 0));
        await MediaLibraryIndexTests.WriteManifestAsync(thirdRoot, third, new MediaLibraryIndexTests.File_("a_third.png", "m4", bytesD, "300", 0));

        await MediaLibraryIndexTests.CaptureAsync(profile.Path, first, "Thread 10", firstRootA,
            new CapturedPost("100", 0, PostFieldPresence.All, Subject: "Subject 10A", Html: "body 10A",
                Attachments: [MediaLibraryIndexTests.Attachment(0, "m1", "d_rootA.png", bytesA)]),
            new CapturedPost("101", 1, PostFieldPresence.All, Subject: "Subject 10B", Html: "body 10B",
                Attachments: [MediaLibraryIndexTests.Attachment(0, "m2", "b_rootB.png", bytesB)]));
        await MediaLibraryIndexTests.CaptureAsync(profile.Path, second, "Thread 20", secondRoot,
            new CapturedPost("200", 0, PostFieldPresence.All, Subject: "Subject 20", Html: "body 20",
                Attachments: [MediaLibraryIndexTests.Attachment(0, "m3", "c_second.png", bytesC)]));
        await MediaLibraryIndexTests.CaptureAsync(profile.Path, third, "Thread 30", thirdRoot,
            new CapturedPost("300", 0, PostFieldPresence.All, Subject: "Subject 30", Html: "body 30",
                Attachments: [MediaLibraryIndexTests.Attachment(0, "m4", "a_third.png", bytesD)]));

        using (SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile.Path, "archive.db"), SqliteOpenMode.ReadWrite))
        using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            ArchiveSql.RegisterMediaDirectory(connection, transaction, first, firstRootB);
            transaction.Commit();
        }

        MediaLibrarySnapshot snapshot = await MediaLibraryIndexTests.BuildAsync(profile.Path);
        MediaLibraryEntry[] shown = MediaLibraryView.Select(snapshot.Entries, MediaLibrarySort.Name, includeMissing: false).ToArray();
        Assert.Equal(new[] { "a_third.png", "b_rootB.png", "c_second.png", "d_rootA.png" }, shown.Select(entry => entry.Name));

        List<string> openedDirectories = new();
        IReadOnlyList<GalleryEntry> resolved = await MediaLibraryGallery.ResolveAsync(shown,
            token => ArchiveReader.OpenAsync(profile.Path, token),
            (dir, token) =>
            {
                openedDirectories.Add(dir);
                return MediaAssetReader.OpenAsync(dir, profile.Path, token);
            });

        Assert.Equal(4, resolved.Count);
        Assert.Equal(shown.Select(entry => (entry.Thread, entry.AssetId, entry.PostId)),
            resolved.Select(entry => (entry.Key.Thread, (string?)entry.Key.AssetId, entry.Post?.PostId)));
        Assert.Equal(new[] { "Subject 30", "Subject 10B", "Subject 20", "Subject 10A" },
            resolved.Select(entry => entry.Post?.Subject));
        Assert.Equal(new[] { "body 30", "body 10B", "body 20", "body 10A" },
            resolved.Select(entry => entry.Post?.Html));
        Assert.Contains(firstRootA, openedDirectories);
        Assert.Contains(firstRootB, openedDirectories);
        Assert.Equal(4, openedDirectories.Count);
    }

    private static async Task AssertPages(ArchiveReader reader, string text,
        ArchiveFilenameHit[] expected, int limit)
    {
        var query = new ArchiveFilenameSearch(text);
        var seen = new HashSet<(string Source, string Board, string Thread, string Post, int Position)>();
        var union = new List<ArchiveFilenameHit>();
        for (int offset = 0; offset < expected.Length; offset += limit)
        {
            ArchiveFilenamePage page = await reader.SearchFilenamesAsync(query, offset, limit);
            Assert.Equal(expected.LongLength, page.TotalCount);
            Assert.Equal(offset, page.Offset);
            Assert.Equal(expected.Skip(offset).Take(limit).ToArray(), page.Items.ToArray());
            foreach (ArchiveFilenameHit hit in page.Items)
            {
                Assert.True(seen.Add(Identity(hit)), "An attachment identity occurred on more than one page.");
                union.Add(hit);
            }
        }
        Assert.Equal(expected.Length, seen.Count);
        Assert.Equal(expected, union.ToArray()); // Count equals the complete, ordered disjoint union.

        ArchiveFilenamePage end = await reader.SearchFilenamesAsync(query, expected.Length, limit);
        Assert.Equal(expected.LongLength, end.TotalCount);
        Assert.Equal(expected.Length, end.Offset);
        Assert.Empty(end.Items);

        int replayOffset = expected.Length > limit ? limit : 0;
        ArchiveFilenamePage replay = await reader.SearchFilenamesAsync(query, replayOffset, limit);
        Assert.Equal(expected.LongLength, replay.TotalCount);
        Assert.Equal(replayOffset, replay.Offset);
        Assert.Equal(expected.Skip(replayOffset).Take(limit).ToArray(), replay.Items.ToArray());
    }

    private static (string Source, string Board, string Thread, string Post, int Position) Identity(ArchiveFilenameHit hit)
        => (hit.Thread.Source, hit.Thread.Board, hit.Thread.Thread!, hit.Post, hit.Position);

    private static async Task<ArchiveFilenameHit[]> SeedMetadata(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using (var catalog = await ArchiveCatalog.OpenAsync(profile, lease)) { }
        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite);
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand thread = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_threads(source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,revision)
            VALUES($source,$board,$thread,'https://example.org/thread/1','synthetic metadata',$media,2,0,'2026-11-05T00:00:00.0000000+00:00',$revision)
            """);
        thread.Parameters.AddWithValue("$source", "");
        thread.Parameters.AddWithValue("$board", "");
        thread.Parameters.AddWithValue("$thread", "");
        thread.Parameters.AddWithValue("$media", Path.Combine(profile, "absent-media"));
        thread.Parameters.AddWithValue("$revision", 0L);
        using SqliteCommand post = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_posts(source,board,thread,post,ordinal,fields,is_deleted)
            VALUES($source,$board,$thread,$post,$ordinal,0,$deleted)
            """);
        post.Parameters.AddWithValue("$source", "");
        post.Parameters.AddWithValue("$board", "");
        post.Parameters.AddWithValue("$thread", "");
        post.Parameters.AddWithValue("$post", "");
        post.Parameters.AddWithValue("$ordinal", 0);
        post.Parameters.AddWithValue("$deleted", 0);
        using SqliteCommand attachment = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_attachments(source,board,thread,post,position,variant,original_name,planned_path,is_deleted,attachment_revision_key)
            VALUES($source,$board,$thread,$post,$position,$variant,$name,$path,$deleted,$revision)
            """);
        attachment.Parameters.AddWithValue("$source", "");
        attachment.Parameters.AddWithValue("$board", "");
        attachment.Parameters.AddWithValue("$thread", "");
        attachment.Parameters.AddWithValue("$post", "");
        attachment.Parameters.AddWithValue("$position", 0);
        attachment.Parameters.AddWithValue("$variant", "");
        attachment.Parameters.Add("$name", SqliteType.Text);
        attachment.Parameters.AddWithValue("$path", Path.Combine(profile, "absent-media", "path-only-marker-" + LiteralName));
        attachment.Parameters.AddWithValue("$deleted", 0);
        attachment.Parameters.Add("$revision", SqliteType.Text);

        var named = new List<ArchiveFilenameHit>();
        long revision = 10;
        // Deliberately not BINARY/numeric order. The same post and thread labels recur in
        // different scopes; post ordinal and insertion order are NOT the search sort key.
        foreach (string source in new[] { "a", "B", "A" })
        foreach (string board in new[] { "g", "G" })
        foreach (string threadId in new[] { "2", "10", "1" })
        {
            var id = new ResourceId(source, board, threadId);
            revision++;
            SetThread(thread, id);
            thread.Parameters["$revision"].Value = revision;
            thread.ExecuteNonQuery();
            string[] postIds = { "3", "11", "2", "10" };
            for (int postIndex = 0; postIndex < postIds.Length; postIndex++)
            {
                string postId = postIds[postIndex];
                bool postDeleted = postIndex % 2 == 0;
                SetThread(post, id);
                post.Parameters["$post"].Value = postId;
                post.Parameters["$ordinal"].Value = postIndex;
                post.Parameters["$deleted"].Value = postDeleted ? 1 : 0;
                post.ExecuteNonQuery();
                for (int position = 16; position >= 0; position--)
                {
                    string? originalName = position == 16 ? null : position == 15 ? WildcardDecoyName : LiteralName;
                    string variant = position % 2 == 0 ? "original" : "preview";
                    bool attachmentDeleted = position % 4 == 0;
                    string? revisionKey = position % 3 == 0 ? null : "catalog-observation";
                    SetThread(attachment, id);
                    attachment.Parameters["$post"].Value = postId;
                    attachment.Parameters["$position"].Value = position;
                    attachment.Parameters["$variant"].Value = variant;
                    attachment.Parameters["$name"].Value = (object?)originalName ?? DBNull.Value;
                    attachment.Parameters["$deleted"].Value = attachmentDeleted ? 1 : 0;
                    attachment.Parameters["$revision"].Value = (object?)revisionKey ?? DBNull.Value;
                    attachment.ExecuteNonQuery();
                    if (originalName != null)
                        named.Add(new(id, postId, position, revisionKey, variant, originalName,
                            postDeleted, attachmentDeleted, revision));
                }
            }
        }
        transaction.Commit();
        // No media file, measured digest or expected-byte claim is used to construct this oracle.
        return named.OrderBy(hit => hit.Thread.Source, StringComparer.Ordinal)
            .ThenBy(hit => hit.Thread.Board, StringComparer.Ordinal)
            .ThenBy(hit => hit.Thread.Thread, StringComparer.Ordinal)
            .ThenBy(hit => hit.Post, StringComparer.Ordinal)
            .ThenBy(hit => hit.Position).ToArray();
    }

    private static void SetThread(SqliteCommand command, ResourceId id)
    {
        command.Parameters["$source"].Value = id.Source;
        command.Parameters["$board"].Value = id.Board;
        command.Parameters["$thread"].Value = id.Thread!;
    }
}
