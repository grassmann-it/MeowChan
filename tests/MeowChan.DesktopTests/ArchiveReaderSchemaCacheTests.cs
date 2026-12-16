using MeowChan.Archive;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Background performance")]
public sealed class ArchiveReaderSchemaCacheTests
{
    [Fact]
    public async Task WarmReadsReuseExpectedSchemaDataAndStillSeeNewPostsAndCorruption()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        ResourceId id = new("4chan", "g", "42");
        CapturedThreadSnapshot capture = new(id, "https://boards.4chan.org/g/thread/42", "Fixture",
            ThreadSourceState.Active, DateTimeOffset.UnixEpoch, Path.Combine(profile.Path, "media"),
            [new("42", 0, PostFieldPresence.Html, Html: "first")]);
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease))
            await catalog.CaptureAsync(capture);

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        Assert.Single(Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(id)).Posts);
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease))
            await catalog.CaptureAsync(capture with
            {
                CapturedAt = capture.CapturedAt.AddSeconds(1),
                Posts = [new("43", 1, PostFieldPresence.Html, Html: "new reply")]
            });

        int identifierBuilds, expectedSqlBuilds;
        using (var trace = PerformanceDiagnostics.BeginRun("archive-schema", "", "", countEveryEvent: true))
        {
            for (int read = 0; read < 2; read++)
            {
                var thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(id));
                Assert.Equal(["42", "43"], thread.Posts.Select(post => post.PostId));
                Assert.Equal("new reply", thread.Posts[1].Html);
            }
            PerformanceEvent[] events = trace.Snapshot().Events;
            identifierBuilds = events.Count(item => item.Phase == "archive.schema.media-transfer.identifiers");
            expectedSqlBuilds = events.Count(item => item.Phase == "archive.schema.media-transfer.expected-sql");
        }

        using (SqliteConnection connection = ArchiveSql.OpenConnection(reader.DatabasePath, SqliteOpenMode.ReadWrite))
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER unexpected_transfer_trigger AFTER INSERT ON archive_media_import_receipts
                BEGIN SELECT 1; END
                """;
            command.ExecuteNonQuery();
            var trigger = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadThreadAsync(id));
            Assert.Contains("Unexpected media transfer", trigger.Message);

            command.CommandText = """
                DROP TRIGGER unexpected_transfer_trigger;
                PRAGMA foreign_keys=OFF;
                INSERT INTO local_items(collection_id,item_id,ordinal)
                VALUES('10000000-0000-0000-0000-000000000001','20000000-0000-0000-0000-000000000002',0)
                """;
            command.ExecuteNonQuery();
            var foreignKey = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadThreadAsync(id));
            Assert.Contains("Invalid local collection foreign key", foreignKey.Message);
        }
        Assert.True(identifierBuilds == 0 && expectedSqlBuilds == 0,
            $"Two warm reads built {identifierBuilds} identifier sets and {expectedSqlBuilds} expected SQL definitions.");
    }
}
