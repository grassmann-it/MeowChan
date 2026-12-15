using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// P-043: the live reader polls only the thread revision by primary key.
public partial class ArchiveProjectionDeltaTests
{
    private static readonly ResourceId ReaderRevisionThread = new("4chan", "g", "43000");

    [Fact]
    public async Task ReaderRevisionProbeFollowsEveryVisibleChangeAndReportsADeletedThread()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
        string media = Path.Combine(profile.Path, "media");
        await catalog.CaptureAsync(ReaderRevisionSnapshot(media, 2));

        long first;
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path))
        {
            Assert.Null(await reader.ReadThreadRevisionAsync(ReaderRevisionThread with { Thread = "43001" }));
            first = Assert.IsType<long>(await reader.ReadThreadRevisionAsync(ReaderRevisionThread));
            Assert.Equal((await reader.ReadThreadSummaryAsync(ReaderRevisionThread))!.Revision, first);
            // A stable catalog keeps the probe stable.
            Assert.Equal(first, await reader.ReadThreadRevisionAsync(ReaderRevisionThread));
        }

        // New posts, an edit at constant count, a deleted post and a switched capture all move the revision.
        await catalog.CaptureAsync(ReaderRevisionSnapshot(media, 3));
        long added = await ReaderRevisionAsync(profile.Path);
        Assert.True(added > first);

        CapturedThreadSnapshot edited = ReaderRevisionSnapshot(media, 3);
        await catalog.CaptureAsync(edited with
        {
            Posts = edited.Posts.Select(post => post.PostId == "43000" ? post with { Html = "<p>Edited</p>" } : post).ToArray()
        });
        long afterEdit = await ReaderRevisionAsync(profile.Path);
        Assert.True(afterEdit > added);

        await catalog.CaptureAsync(edited with
        {
            Posts = edited.Posts.Select(post => post.PostId == "43001" ? post with { IsDeleted = true } : post).ToArray()
        });
        long afterDeletion = await ReaderRevisionAsync(profile.Path);
        Assert.True(afterDeletion > afterEdit);

        await catalog.SetCaptureEnabledAsync(ReaderRevisionThread, false);
        long afterSwitch = await ReaderRevisionAsync(profile.Path);
        Assert.True(afterSwitch > afterDeletion);

        await catalog.DeleteThreadsAsync(new[] { ReaderRevisionThread });
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path))
            Assert.Null(await reader.ReadThreadRevisionAsync(ReaderRevisionThread));
    }

    [Fact]
    public async Task ReaderRevisionProbeIsAPrimaryKeyLookupWithoutPostCount()
    {
        Assert.DoesNotContain("count(", ArchiveSql.ReaderThreadRevisionSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("archive_posts", ArchiveSql.ReaderThreadRevisionSql, StringComparison.Ordinal);

        using TempDirectory profile = new();
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease))
            await catalog.CaptureAsync(ReaderRevisionSnapshot(Path.Combine(profile.Path, "media"), 2));

        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile.Path, "archive.db"), SqliteOpenMode.ReadOnly);
        using SqliteCommand plan = ArchiveSql.Command(connection, null, "EXPLAIN QUERY PLAN " + ArchiveSql.ReaderThreadRevisionSql);
        ArchiveSql.AddId(plan, ReaderRevisionThread);
        List<string> details = [];
        using (SqliteDataReader rows = plan.ExecuteReader())
            while (rows.Read()) details.Add(rows.GetString(rows.FieldCount - 1));
        string step = Assert.Single(details);
        Assert.StartsWith("SEARCH", step, StringComparison.Ordinal);
        Assert.Contains("archive_threads", step, StringComparison.Ordinal);
        Assert.Contains("source=? AND board=? AND thread=?", step, StringComparison.Ordinal);
    }

    private static async Task<long> ReaderRevisionAsync(string profile)
    {
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        return Assert.IsType<long>(await reader.ReadThreadRevisionAsync(ReaderRevisionThread));
    }

    private static CapturedThreadSnapshot ReaderRevisionSnapshot(string media, int count) => new(ReaderRevisionThread,
        "https://boards.4chan.org/g/thread/43000", "Reader revision", ThreadSourceState.Active, DateTimeOffset.UtcNow, media,
        Enumerable.Range(43000, count).Select((post, index) => new CapturedPost(post.ToString(System.Globalization.CultureInfo.InvariantCulture),
            index, PostFieldPresence.All, Html: "<p>Saved post " + post + "</p>")).ToArray());
}
