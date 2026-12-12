using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Tests.GoalFixtures;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ArchiveThreadReadCancellationTests
{
    [Fact]
    public void UnindexedQuoteReadStopsDuringPostProjectionAndCanRetryInSameTransaction()
    {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        using CancellationTokenSource cancellation = new();
        int projected = 0;
        connection.CreateFunction<string, string>("observe_html", html =>
        {
            if (++projected == 3) cancellation.Cancel();
            return html;
        });
        using (var schema = new StreamReader(typeof(ArchiveThreadReadCancellationTests).Assembly
            .GetManifestResourceStream("MeowChan.Tests.Fixtures.archive-schema-1.sql")!))
        using (var seed = connection.CreateCommand())
        {
            // The schema's post-order index lets SQLite project one row at a time.
            seed.CommandText = schema.ReadToEnd() + """
                INSERT INTO archive_threads VALUES('4chan','g','123','https://boards.4chan.org/g/thread/123',
                    'title','media',1,0,'2026-10-01T00:00:00.0000000+00:00',NULL,1);
                WITH RECURSIVE n(i) AS (SELECT 123 UNION ALL SELECT i+1 FROM n WHERE i<142)
                INSERT INTO archive_posts SELECT '4chan','g','123',i,i,8,NULL,NULL,NULL,'&gt;&gt;123',0 FROM n;
                CREATE TEMP VIEW archive_posts AS
                    SELECT source,board,thread,post,ordinal,fields,posted_at,subject,author,observe_html(html) AS html,is_deleted
                    FROM main.archive_posts;
                """;
            seed.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction(deferred: true);
        ArchivePostId origin = new(new("4chan", "g", "123"), "142");
        ArchiveQuotePage Read(CancellationToken token) =>
            ArchiveSql.ReadQuotes(connection, transaction, origin, false, 0, 10, token);
        var error = Assert.Throws<OperationCanceledException>(() => Read(cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(3, projected);

        ArchiveQuote quote = Assert.Single(Read(CancellationToken.None).Items);
        Assert.Equal(origin, quote.Origin);
        Assert.Equal(new ArchivePostId(origin.Thread, "123"), quote.Target);
        Assert.Equal(23, projected);
    }

    [Fact]
    public async Task ResolvedQuoteAndNativeTransferKeepTextOrderAndAttachments()
    {
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        using CancellationTokenSource cancellation = new();
        var id = fixture.ThreadId;
        var expected = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(id, cancellation.Token));
        ArchiveQuote quote = new(new(id, "7002"), new(id, "7001"), ">>7001", null);
        var resolved = await reader.ResolveQuoteAsync(quote, cancellation.Token);
        Assert.Equal(ArchiveQuoteState.Captured, resolved.State);
        var transfer = await reader.ReadNativeTransferAsync(id, cancellation.Token);
        foreach (var view in new[] { resolved.View, transfer })
        {
            Assert.NotNull(view);
            Assert.Equal(expected.Summary, view.Summary);
            Assert.Equal(expected.MediaDirectories, view.MediaDirectories);
            Assert.Equal(JsonSerializer.Serialize(expected.GetPosts()), JsonSerializer.Serialize(view.GetPosts()));
        }
    }
}
