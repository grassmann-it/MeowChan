using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MeowChan.Tests;

public sealed partial class LibraryIndexDeltaAndQueryPlanTests
{
    // ---- P-095 · search and catalog queries: narrow page selection, sort index ---------------------------------------------------

    private static async Task SeedSearchAsync(string profile, int threads, int postsPerThread)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        for (int index = 0; index < threads; index++)
        {
            string id = index.ToString("D4");
            // Every third title, every fifth opening post and every seventh later post carries the word; capture days repeat.
            string title = index % 3 == 0 ? "needle thread " + id : "thread " + id;
            CapturedPost[] posts = Enumerable.Range(0, postsPerThread).Select(ordinal => new CapturedPost(id + "-" + ordinal, ordinal,
                PostFieldPresence.All, Html: ordinal == 0 && index % 5 == 0 || ordinal > 0 && index % 7 == 0 ? "a needle here" : "hay")).ToArray();
            await catalog.CaptureAsync(new CapturedThreadSnapshot(new ResourceId("src", index % 2 == 0 ? "a" : "b", id), "https://fixture.invalid/" + id,
                title, ThreadSourceState.Archived, new DateTimeOffset(2026, 11, 1 + index % 4, 0, 0, 0, TimeSpan.Zero), profile, posts));
        }
    }

    [Fact]
    public async Task NarrowSearchPagesEqualTheFullOrderedResultForTextShortTextAndEmptyResults()
    {
        using TempDirectory temp = new();
        await SeedSearchAsync(temp.Path, 60, 3);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        List<ArchiveSearchSpec> specs = [];
        foreach (ArchiveThreadSort sort in Enum.GetValues<ArchiveThreadSort>())
            foreach (string text in new[] { "", "ne", "needle", "absent-word" })
                foreach (ArchiveSearchScope scope in Enum.GetValues<ArchiveSearchScope>())
                    specs.Add(new ArchiveSearchSpec(text, sort: sort).WithScope(scope));

        foreach (ArchiveSearchSpec spec in specs)
        {
            ArchiveSearchRequest request = ArchiveSearchRequest.Create(spec);
            IReadOnlyList<ArchiveRankedThread> full = await reader.SelectRankedThreadSummariesBySpecAsync(request);
            List<ArchiveThreadSummary> paged = [];
            List<ArchiveSearchMatchTier> tiers = [];
            ArchiveThreadPage page;
            do
            {
                page = await reader.SearchThreadsBySpecAsync(request, paged.Count, 7);
                Assert.Equal(full.Count, page.TotalCount);
                paged.AddRange(page.Items);
                if (page.MatchTiers is { } pageTiers) tiers.AddRange(pageTiers);
            }
            while (page.Items.Count > 0 && paged.Count < page.TotalCount);
            Assert.Equal(full.Select(item => item.Summary), paged);
            if (spec.RanksByMatchTier) Assert.Equal(full.Select(item => item.Tier!.Value), tiers);
            if (spec.Text == "absent-word") Assert.Empty(paged);
            // A page past the end is empty with the same total.
            Assert.Empty((await reader.SearchThreadsBySpecAsync(request, full.Count + 3, 7)).Items);
        }
        // The plain list pages agree with the keyset order of the media index.
        List<ArchiveThreadSummary> listed = [];
        for (int offset = 0; ; offset += 9)
        {
            ArchiveThreadPage page = await reader.ListThreadsAsync(offset, 9);
            listed.AddRange(page.Items);
            if (page.Items.Count < 9) break;
        }
        Assert.Equal((await ThreadListAsync(temp.Path)).Select(thread => thread.Summary), listed);
    }

    [Fact]
    public async Task ANarrowPageComputesPostCountsForItsRowsOnly()
    {
        using TempDirectory temp = new();
        await SeedSearchAsync(temp.Path, 200, 12);
        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(temp.Path, "archive.db"), SqliteOpenMode.ReadOnly);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        ArchiveSearchRequest request = ArchiveSearchRequest.Create(new ArchiveSearchSpec(sort: ArchiveThreadSort.Title));
        long Steps(Action run)
        {
            long steps = 0;
            raw.sqlite3_progress_handler(connection.Handle!, 10, _ => { steps++; return 0; }, null);
            try { run(); }
            finally { raw.sqlite3_progress_handler(connection.Handle!, 0, null, null); }
            return steps;
        }
        ArchiveThreadPage narrow = null!;
        long narrowSteps = Steps(() => narrow = ArchiveSql.SearchPage(connection, transaction, request, 50, 10, default));
        // The former page statement: the summary columns, with the correlated post count, selected straight into the sorter.
        List<ResourceId> wide = [];
        long wideSteps = Steps(() =>
        {
            using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
                SELECT t.source,t.board,t.thread,t.url,t.title,t.media_directory,t.source_state,t.capture_enabled,t.first_seen_at,t.last_captured_at,t.revision,
                  (SELECT count(*) FROM archive_posts p WHERE p.source=t.source AND p.board=t.board AND p.thread=t.thread)
                FROM archive_threads t WHERE (1) ORDER BY meowchan_text(t.title) COLLATE meowchan_case ASC,t.source,t.board,t.thread LIMIT 10 OFFSET 50
                """);
            // The count statement the page also runs, so both sides do the same work besides the page itself.
            using SqliteCommand count = ArchiveSql.Command(connection, transaction, "SELECT count(*) FROM archive_threads t WHERE (1)");
            count.ExecuteScalar();
            using SqliteDataReader rows = command.ExecuteReader();
            while (rows.Read()) wide.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)));
        });

        Assert.Equal(wide, narrow.Items.Select(item => item.Id));
        Assert.All(narrow.Items, item => Assert.Equal(12, item.PostCount));
        Assert.True(narrowSteps * 2 < wideSteps, narrowSteps + " vs " + wideSteps);
        transaction.Commit();
    }

    [Fact]
    public async Task LatestCaptureAndPlainRelevancePagesUseTheCaptureOrderIndex()
    {
        using TempDirectory temp = new();
        await SeedSearchAsync(temp.Path, 5, 1);
        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(temp.Path, "archive.db"), SqliteOpenMode.ReadOnly);
        foreach (ArchiveThreadSort sort in new[] { ArchiveThreadSort.LatestCapture, ArchiveThreadSort.Relevance })
        {
            ArchiveSearchCompiler compiled = new(ArchiveSearchRequest.Create(new ArchiveSearchSpec(sort: sort)), "1", false);
            using SqliteCommand explain = connection.CreateCommand();
            explain.CommandText = "EXPLAIN QUERY PLAN " + ArchiveSql.NarrowPageSelect("", $"{compiled.Where} ORDER BY {compiled.Order}");
            compiled.Bind(explain);
            explain.Parameters.AddWithValue("$limit", 100);
            explain.Parameters.AddWithValue("$offset", 0);
            using SqliteDataReader rows = explain.ExecuteReader();
            List<string> plan = [];
            while (rows.Read()) plan.Add(rows.GetString(3));
            Assert.Contains(plan, line => line.Contains("archive_thread_capture_order", StringComparison.Ordinal));
            Assert.DoesNotContain(plan, line => line.Contains("TEMP B-TREE", StringComparison.Ordinal));
        }
    }
}
