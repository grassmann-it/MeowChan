using System.Reflection;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class DeltaCaptureGapTests
{
    private static readonly ResourceId ThreadId = new("stub", "g", "123");
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task QuoteRowsSkipNonHtmlEditsAndRewriteBothObservedAndRetainedPostsOnUrlChange()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
        string mediaDir = Directory.CreateDirectory(Path.Combine(profile.Path, "media")).FullName;
        const string initialUrl = "https://stub.test/g/thread/123";
        const string slugUrl = "https://stub.test/g/thread/123/renamed-slug";

        CapturedPost op = new("123", 0, PostFieldPresence.All, BaseTime, "Subject", "OP", "Opening body", false, []);
        CapturedPost reply1 = new("124", 1, PostFieldPresence.All, BaseTime.AddSeconds(1), null, "Anon1",
            "<a href=\"#p123\">&gt;&gt;123</a> first reply", false, []);
        CapturedPost reply2 = new("125", 2, PostFieldPresence.All, BaseTime.AddSeconds(2), null, "Anon2",
            "<a href=\"#p124\">&gt;&gt;124</a> second reply", false, []);

        await catalog.CaptureAsync(new(ThreadId, initialUrl, "Title", ThreadSourceState.Active, BaseTime, mediaDir, [op, reply1, reply2]));
        InstallWriteTriggers(catalog.DatabasePath);

        // Step A: editing only Author leaves Html unchanged -> post 124 updates, zero quote writes occur.
        CapturedPost reply1RenamedAuthor = reply1 with { Author = "Anon1-Edited" };
        await catalog.CaptureAsync(new(ThreadId, initialUrl, "Title", ThreadSourceState.Active, BaseTime.AddSeconds(10),
            mediaDir, [op, reply1RenamedAuthor, reply2]));
        Assert.Equal(["post.update:124"], ReadWrites(catalog.DatabasePath));
        ClearWrites(catalog.DatabasePath);

        // Step B: editing Html on post 125 rewrites quotes ONLY for post 125 (post 124's quote row is untouched).
        CapturedPost reply2EditedHtml = reply2 with { Html = "<a href=\"#p123\">&gt;&gt;123</a> now quotes op" };
        await catalog.CaptureAsync(new(ThreadId, initialUrl, "Title", ThreadSourceState.Active, BaseTime.AddSeconds(20),
            mediaDir, [op, reply1RenamedAuthor, reply2EditedHtml]));
        Assert.Equal(["post.update:125", "quote.delete:125", "quote.insert:125"], ReadWrites(catalog.DatabasePath));
        ClearWrites(catalog.DatabasePath);

        // Step C: changing the thread URL while omitting historical post 124 rewrites quotes for BOTH 125 and retained 124.
        await catalog.CaptureAsync(new(ThreadId, slugUrl, "Title", ThreadSourceState.Active, BaseTime.AddSeconds(30),
            mediaDir, [op, reply2EditedHtml]));
        List<string> urlChangeWrites = ReadWrites(catalog.DatabasePath);
        Assert.Contains("quote.delete:124", urlChangeWrites);
        Assert.Contains("quote.insert:124", urlChangeWrites);
        Assert.Contains("quote.delete:125", urlChangeWrites);
        Assert.Contains("quote.insert:125", urlChangeWrites);
        Assert.DoesNotContain(urlChangeWrites, w => w.StartsWith("post.", StringComparison.Ordinal));

        Dictionary<string, string?> quoteUrls = ReadQuoteUrls(catalog.DatabasePath);
        Assert.Equal(slugUrl + "#p123", quoteUrls["124"]);
        Assert.Equal(slugUrl + "#p123", quoteUrls["125"]);
    }

    [Fact]
    public async Task ReplayingCompactedCommittedSnapshotWritesZeroPostsAttachmentsAndQuotes()
    {
        using TempDirectory profile = new();
        using StubImageBoard source = OfflineStub();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        string mediaDir = Directory.CreateDirectory(Path.Combine(profile.Path, "media")).FullName;

        DeltaCaptureThread thread = new(source.Board);
        await runtime.BindAsync(thread, mediaDir, restored: false);

        CapturedThreadSnapshot initial = new(ThreadId, thread.Url, "Thread Title", ThreadSourceState.Active, BaseTime, mediaDir,
        [
            new("123", 0, PostFieldPresence.All, BaseTime, "OpSubj", "OP", "<b>Opening</b> body", false, []),
            new("124", 1, PostFieldPresence.All, BaseTime.AddSeconds(1), null, "A", "<a href=\"#p123\">&gt;&gt;123</a> reply one", false, []),
            new("125", 2, PostFieldPresence.All, BaseTime.AddSeconds(2), null, "B", "<a href=\"#p124\">&gt;&gt;124</a> reply two", false,
                [new(0, "m1", Url: "https://stub.test/m1.png", PlannedPath: Path.Combine(mediaDir, "m1.png"), ExpectedSize: 4)])
        ]);
        await thread.ObserveAsync(initial);

        ThreadContentContext content = ContentOf(thread);
        CapturedThreadSnapshot compact = content.LatestForTests!;
        Assert.True(content.IsCommitted(compact));
        Assert.All(compact.Posts.Where(post => post.PostId != "123"), post =>
        {
            Assert.Null(post.Html);
            Assert.False(post.Fields.HasFlag(PostFieldPresence.Html));
        });

        InstallWriteTriggers(runtime.Catalog.DatabasePath);

        // Replaying the compacted marker snapshot must write zero post, attachment, or quote rows.
        await content.CaptureAsync(null, CancellationToken.None, forceLatest: true);
        Assert.Empty(ReadWrites(runtime.Catalog.DatabasePath));

        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView archived = (await reader.ReadThreadAsync(ThreadId))!;
        Assert.Equal("<a href=\"#p123\">&gt;&gt;123</a> reply one", archived.Posts.Single(p => p.PostId == "124").Html);
        Assert.Equal("<a href=\"#p124\">&gt;&gt;124</a> reply two", archived.Posts.Single(p => p.PostId == "125").Html);
    }

    [Fact]
    public async Task NoOpNullCaptureAfterConfirmedCommitSkipsArchiveWritesAndRevisionIncrement()
    {
        using TempDirectory profile = new();
        using StubImageBoard source = OfflineStub();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        string mediaDir = Directory.CreateDirectory(Path.Combine(profile.Path, "media")).FullName;

        DeltaCaptureThread thread = new(source.Board);
        await runtime.BindAsync(thread, mediaDir, restored: false);

        await thread.ObserveAsync(new(ThreadId, thread.Url, "Thread Title", ThreadSourceState.Active, BaseTime, mediaDir,
            [new("123", 0, PostFieldPresence.All, BaseTime, null, null, "OP text", false, [])]));

        long revisionBefore;
        await using (ArchiveReader reader = await runtime.OpenReaderAsync())
            revisionBefore = (await reader.ReadThreadAsync(ThreadId))!.Summary.Revision;

        Execute(runtime.Catalog.DatabasePath,
            "CREATE TRIGGER forbid_thread_update BEFORE UPDATE ON archive_threads BEGIN SELECT RAISE(ABORT,'no-op null capture wrote archive_threads'); END;");
        InstallWriteTriggers(runtime.Catalog.DatabasePath);

        // Null observation with forceLatest: false after an already-committed capture must not touch archive.db.
        await ContentOf(thread).CaptureAsync(null, CancellationToken.None, forceLatest: false);
        Assert.Empty(ReadWrites(runtime.Catalog.DatabasePath));

        await using (ArchiveReader reader = await runtime.OpenReaderAsync())
            Assert.Equal(revisionBefore, (await reader.ReadThreadAsync(ThreadId))!.Summary.Revision);
    }

    [Fact]
    public async Task MultipleFailedObservationsMergePendingDeltasAndCompactOnlyAfterCommitSucceeds()
    {
        using TempDirectory profile = new();
        using StubImageBoard source = OfflineStub();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        string mediaDir = Directory.CreateDirectory(Path.Combine(profile.Path, "media")).FullName;

        DeltaCaptureThread thread = new(source.Board);
        await runtime.BindAsync(thread, mediaDir, restored: false);
        ThreadContentContext content = ContentOf(thread);

        Execute(runtime.Catalog.DatabasePath,
            "CREATE TRIGGER fail_capture BEFORE INSERT ON archive_posts BEGIN SELECT RAISE(ABORT,'capture blocked'); END;");

        CapturedThreadSnapshot obs1 = new(ThreadId, thread.Url, "Thread Title", ThreadSourceState.Active, BaseTime, mediaDir,
        [
            new("123", 0, PostFieldPresence.All, BaseTime, null, null, "OP", false, []),
            new("124", 1, PostFieldPresence.All, BaseTime.AddSeconds(1), null, null, "v1-124", false, []),
            new("125", 2, PostFieldPresence.All, BaseTime.AddSeconds(2), null, null, "v1-125", false, [])
        ]);
        await thread.ObserveAsync(obs1);
        Assert.NotNull(thread.GetSnapshot(new()).Content!.CaptureFailure);
        Assert.False(content.IsCommitted(content.LatestForTests!));
        Assert.Equal("v1-124", content.LatestForTests!.Posts.Single(p => p.PostId == "124").Html);

        // Observation 2 omits post 124, updates post 125 and adds post 126 while capture is still failing.
        CapturedThreadSnapshot obs2 = new(ThreadId, thread.Url, "Thread Title", ThreadSourceState.Active, BaseTime.AddSeconds(5), mediaDir,
        [
            new("123", 0, PostFieldPresence.All, BaseTime, null, null, "OP", false, []),
            new("125", 2, PostFieldPresence.All, BaseTime.AddSeconds(2), null, null, "v2-125", false, []),
            new("126", 3, PostFieldPresence.All, BaseTime.AddSeconds(4), null, null, "new-126", false, [])
        ]);
        await thread.ObserveAsync(obs2);
        Assert.NotNull(thread.GetSnapshot(new()).Content!.CaptureFailure);
        Assert.False(content.IsCommitted(content.LatestForTests!));
        Assert.Equal("v2-125", content.LatestForTests!.Posts.Single(p => p.PostId == "125").Html);

        // Once storage recovers, retrying commits the merged delta (retaining omitted 124 + edited 125 + added 126).
        Execute(runtime.Catalog.DatabasePath, "DROP TRIGGER fail_capture;");
        await thread.ObserveAsync(null);

        Assert.Null(thread.GetSnapshot(new()).Content!.CaptureFailure);
        Assert.True(content.IsCommitted(content.LatestForTests!));
        Assert.All(content.LatestForTests!.Posts.Where(p => p.PostId != "123"), p => Assert.Null(p.Html));

        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView stored = (await reader.ReadThreadAsync(ThreadId))!;
        Assert.Equal(["123", "124", "125", "126"], stored.Posts.Select(p => p.PostId).ToArray());
        Assert.Equal("v1-124", stored.Posts.Single(p => p.PostId == "124").Html);
        Assert.Equal("v2-125", stored.Posts.Single(p => p.PostId == "125").Html);
        Assert.Equal("new-126", stored.Posts.Single(p => p.PostId == "126").Html);
    }

    [Fact]
    public void ArchiveCaptureMergePreservesOmittedFieldsDimensionsAndDeletedAttachmentMetadata()
    {
        CapturedAttachment att0 = new(0, "m0", "original", "https://stub.test/m0.png", "m0.png", "/tmp/m0.png", 10, null, false)
        {
            Width = 800, Height = 600, AttachmentRevisionKey = "att-v1:0"
        };
        CapturedAttachment att1 = new(1, "m1", "original", "https://stub.test/m1.png", "m1.png", "/tmp/m1.png", 20, null, false)
        {
            Width = 1024, Height = 768, AttachmentRevisionKey = "att-v1:1"
        };
        CapturedPost previous = new("124", 1, PostFieldPresence.All, BaseTime, "Original Subject", "Alice", "<p>old</p>", false, [att0, att1]);

        // Delta omits Subject/Author/Html, preserves att0 dimensions when omitted, marks att1 deleted, and adds att2.
        CapturedAttachment att0Partial = new(0, "m0", "original", "https://stub.test/m0.png", "m0.png", "/tmp/m0.png", 10, null, false);
        CapturedAttachment att1Deleted = new(1, null, IsDeleted: true);
        CapturedAttachment att2New = new(2, "m2", "original", "https://stub.test/m2.png", "m2.png", "/tmp/m2.png", 30, null, false)
        {
            Width = 320, Height = 240
        };
        CapturedPost partialUpdate = new("124", 1, PostFieldPresence.Attachments, Attachments: [att2New, att1Deleted, att0Partial]);

        CapturedPost merged = ArchiveCaptureMerge.MergePost(previous, partialUpdate);
        Assert.Equal(PostFieldPresence.All, merged.Fields);
        Assert.Equal("Original Subject", merged.Subject);
        Assert.Equal("Alice", merged.Author);
        Assert.Equal("<p>old</p>", merged.Html);
        Assert.Equal([0, 1, 2], merged.Attachments!.Select(a => a.Position).ToArray());
        Assert.Equal((800, 600), (merged.Attachments![0].Width, merged.Attachments![0].Height));
        Assert.True(merged.Attachments![1].IsDeleted);
        Assert.Equal("m1", merged.Attachments![1].MediaId);
        Assert.Equal("att-v1:1", merged.Attachments![1].AttachmentRevisionKey);
        Assert.Equal((320, 240), (merged.Attachments![2].Width, merged.Attachments![2].Height));

        // Explicit field presence with null clears Subject; changing MediaId does not carry over old dimensions.
        CapturedAttachment att0DifferentMedia = new(0, "m0-new", "original", "https://stub.test/m0-new.png", "m0-new.png", "/tmp/m0-new.png", 12, null, false);
        CapturedPost clearSubjectAndReplaceMedia = new("124", 1, PostFieldPresence.Subject | PostFieldPresence.Attachments,
            Subject: null, Attachments: [att0DifferentMedia]);
        CapturedPost merged2 = ArchiveCaptureMerge.MergePost(merged, clearSubjectAndReplaceMedia);
        Assert.Null(merged2.Subject);
        Assert.Null(merged2.Attachments![0].Width);
        Assert.Null(merged2.Attachments![0].Height);
    }

    private static void InstallWriteTriggers(string databasePath) => Execute(databasePath, """
        CREATE TABLE IF NOT EXISTS test_writes(kind TEXT NOT NULL);
        DELETE FROM test_writes;
        CREATE TRIGGER IF NOT EXISTS delta_post_insert AFTER INSERT ON archive_posts BEGIN INSERT INTO test_writes VALUES('post.insert:' || NEW.post); END;
        CREATE TRIGGER IF NOT EXISTS delta_post_update AFTER UPDATE ON archive_posts BEGIN INSERT INTO test_writes VALUES('post.update:' || NEW.post); END;
        CREATE TRIGGER IF NOT EXISTS delta_att_insert AFTER INSERT ON archive_attachments BEGIN INSERT INTO test_writes VALUES('attachment.insert:' || NEW.post || ':' || NEW.position); END;
        CREATE TRIGGER IF NOT EXISTS delta_att_update AFTER UPDATE ON archive_attachments BEGIN INSERT INTO test_writes VALUES('attachment.update:' || NEW.post || ':' || NEW.position); END;
        CREATE TRIGGER IF NOT EXISTS delta_quote_delete AFTER DELETE ON archive_quotes BEGIN INSERT INTO test_writes VALUES('quote.delete:' || OLD.post); END;
        CREATE TRIGGER IF NOT EXISTS delta_quote_insert AFTER INSERT ON archive_quotes BEGIN INSERT INTO test_writes VALUES('quote.insert:' || NEW.post); END;
        """);

    private static void ClearWrites(string databasePath) => Execute(databasePath, "DELETE FROM test_writes;");

    private static List<string> ReadWrites(string databasePath)
    {
        using SqliteConnection connection = new(ConnectionString(databasePath));
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT kind FROM test_writes ORDER BY kind";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read()) rows.Add(reader.GetString(0));
        return rows;
    }

    private static Dictionary<string, string?> ReadQuoteUrls(string databasePath)
    {
        using SqliteConnection connection = new(ConnectionString(databasePath));
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT post, url FROM archive_quotes ORDER BY post";
        using SqliteDataReader reader = command.ExecuteReader();
        Dictionary<string, string?> urls = new(StringComparer.Ordinal);
        while (reader.Read()) urls[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        return urls;
    }

    private static void Execute(string databasePath, string sql)
    {
        using SqliteConnection connection = new(ConnectionString(databasePath));
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string ConnectionString(string databasePath) =>
        new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();

    private static ThreadContentContext ContentOf(BaseThread thread) => (ThreadContentContext)typeof(BaseThread)
        .GetField("_content", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(thread)!;

    private static StubImageBoard OfflineStub() => new((_, _) =>
        throw new InvalidOperationException("Delta capture fixture must not access the network."));

    private sealed class DeltaCaptureThread(IBoard board) : BaseThread
    {
        public override IBoard Board => board;
        public override string ThreadId => "123";
        public override string NiceName => Title;
        public override Uri ThreadUri => new("https://stub.test/g/thread/123");
        public override bool SupportsContent => true;
        internal Task ObserveAsync(CapturedThreadSnapshot? observation, CancellationToken token = default) => CaptureContentAsync(observation, token);
    }
}
