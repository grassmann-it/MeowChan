using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class BoardTitleHistoryTests
{
    [Fact]
    public async Task ReadsOnlyTitledThreadsForTheExactBoardOrderedByFirstSight()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using var catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
        DateTimeOffset origin = DateTimeOffset.UnixEpoch;
        ResourceId untitled = new("4chan", "p", "1");
        ResourceId older = new("4chan", "p", "2");
        ResourceId latest = new("4chan", "p", "3");
        await Capture(older, "/rpt/ #2", origin);
        await Capture(latest, "/rpt/ #3", origin.AddDays(1));
        await Capture(older, "/rpt/ #2", origin.AddDays(2));
        await Capture(untitled, string.Empty, origin.AddDays(3), [new("1", 0, PostFieldPresence.Html, Html: "/rpt/ only in the opening post")]);
        await Capture(new("4chan", "g", "3"), "Other board", origin.AddDays(4));
        await Capture(new("8kun", "p", "3"), "Other source", origin.AddDays(4));

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        var missingSubject = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(untitled));
        Assert.Equal(string.Empty, missingSubject.Summary.Title);
        Assert.Single(missingSubject.Posts);
        Assert.Equal(latest.Thread, Assert.Single(ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "p", 1)).Thread);
        var history = ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "p", 50);
        Assert.Equal(new[] { latest.Thread, older.Thread }, history.Select(row => row.Thread));
        Assert.Equal("/rpt/ #2", history[1].Title);
        Assert.Equal(origin, history[1].FirstSeenAt);
        Assert.Equal(origin.AddDays(2), history[1].LastCapturedAt);
        Assert.Empty(ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "missing", 1));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "p", 50, canceled.Token));

        Task Capture(ResourceId id, string title, DateTimeOffset when, CapturedPost[]? posts = null) =>
            catalog.CaptureAsync(new(id, $"https://example.invalid/{id.Board}/thread/{id.Thread}", title,
                ThreadSourceState.Archived, when, profile.Path, posts ?? []));
    }

    [Fact]
    public async Task SingleReadRemainsPassiveAndRequiresTheFullCatalogSchema()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, "archive.db");
        Assert.Throws<FileNotFoundException>(() => ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "p", 1));
        Assert.False(File.Exists(path));
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using (var catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease))
            Assert.Empty(ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "p", 1));

        // The title SELECT still works on this database. An unrelated missing catalog table must prevent its use.
        using (var db = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadWrite))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "ALTER TABLE archive_media_directories RENAME TO missing_directories;";
            command.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => ArchiveReader.ReadBoardTitleHistory(profile.Path, "4chan", "p", 1));
    }
}
