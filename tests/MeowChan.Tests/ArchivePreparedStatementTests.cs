using MeowChan.Archive;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Rules;

namespace MeowChan.Tests;

public sealed class ArchivePreparedStatementTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "9001");
    private const string ThreadUrl = "https://boards.4chan.org/g/thread/9001";

    [Fact]
    public async Task CapturesDecisionsWatchBindingsAndValidatorsReusePreparedStatements()
    {
        using TempDirectory temp = new();
        string mediaDir = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        MediaRuleStore rules = new(temp.Path, lease);
        await rules.LoadAsync();

        DateTimeOffset t1 = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        List<CapturedPost> initialPosts = new();
        for (int i = 0; i < 25; i++)
        {
            string postId = (9001 + i).ToString();
            string html = i == 0
                ? "Opening post"
                : $"<a href=\"#p9001\" class=\"quotelink\">&gt;&gt;9001</a> reply {i} <a href=\"#p{9000 + i}\" class=\"quotelink\">&gt;&gt;{9000 + i}</a>";
            CapturedAttachment[] attachments =
            [
                new(0, $"img-{i}", "original", $"https://i.4cdn.org/g/img-{i}.png", $"file-{i}.png",
                    Path.Combine(mediaDir, $"file-{i}.png"), 1024 + i) { Width = 800, Height = 600 }
            ];
            initialPosts.Add(new CapturedPost(postId, i, PostFieldPresence.All, t1.AddSeconds(i),
                i == 0 ? "Initial Subject" : null, "Anonymous", html, false, attachments));
        }

        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, ThreadUrl, "Initial Title",
            ThreadSourceState.Active, t1, mediaDir, initialPosts) { DecimalPostOrder = true });

        // Second capture adds replies and updates one existing post's HTML + attachment size.
        DateTimeOffset t2 = t1.AddMinutes(2);
        List<CapturedPost> nextPosts = new(initialPosts)
        {
            [1] = initialPosts[1] with { Html = "<a href=\"#p9001\" class=\"quotelink\">&gt;&gt;9001</a> edited reply 1" }
        };
        for (int i = 25; i < 35; i++)
        {
            string postId = (9001 + i).ToString();
            nextPosts.Add(new CapturedPost(postId, i, PostFieldPresence.All, t2.AddSeconds(i),
                null, "Anonymous", $"<a href=\"#p9001\" class=\"quotelink\">&gt;&gt;9001</a> follow-up {i}", false,
                [new CapturedAttachment(0, $"img-{i}", "original", $"https://i.4cdn.org/g/img-{i}.png", $"file-{i}.png",
                    Path.Combine(mediaDir, $"file-{i}.png"), 2048 + i)]));
        }
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, ThreadUrl, "Updated Title",
            ThreadSourceState.Active, t2, mediaDir, nextPosts) { DecimalPostOrder = true });

        // Batch decision creation and metadata refresh across two transactions.
        CandidateDecisionRequest[] batch = Enumerable.Range(0, 15).Select(i =>
            new CandidateDecisionRequest(new CandidateMetadata(
                new CandidateKey(ThreadId, $"img-{i}"),
                new Uri($"https://i.4cdn.org/g/img-{i}.png"),
                Path.Combine(mediaDir, $"file-{i}.png"),
                expectedSize: 1024 + i, originalFileName: $"file-{i}.png", extension: "png"), false)).ToArray();
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            IReadOnlyList<CandidateDecision> created = await catalog.GetOrCreateDecisionsAdmittedAsync(admission, batch, rules);
            Assert.Equal(15, created.Count);
            CandidateDecisionRequest[] refreshed = batch.Select(req => new CandidateDecisionRequest(
                new CandidateMetadata(req.Candidate.Key, req.Candidate.DownloadUri, req.Candidate.DestinationPath,
                    expectedSize: req.Candidate.ExpectedSize + 100, originalFileName: req.Candidate.OriginalFileName,
                    extension: req.Candidate.Extension), false)).ToArray();
            IReadOnlyList<CandidateDecision> updated = await catalog.GetOrCreateDecisionsAdmittedAsync(admission, refreshed, rules);
            Assert.Equal(15, updated.Count);
            Assert.Equal(1124, updated[0].Metadata.ExpectedSize);

            WatchHttpValidators validators = new("\"etag-v2\"", t2, "rev-2");
            Assert.True(await catalog.WriteWatchValidatorsAdmittedAsync(admission, ThreadId, ThreadUrl, 1, "json", t2, validators, CancellationToken.None));
        }

        // Repeated session reader queries hit cached prepared statements.
        for (int round = 0; round < 4; round++)
        {
            Assert.True(await catalog.GetCaptureEnabledAsync(ThreadId));
            Assert.Equal(15, (await catalog.GetDecisionsAsync(ThreadId)).Count);
            ArchiveWatchBinding? binding = await catalog.ReadWatchBindingAsync(ThreadId, CancellationToken.None);
            Assert.NotNull(binding);
            Assert.Equal("Opening post", binding!.OpeningHtml);
            Assert.Equal(35, binding.AttachmentPosts.Count);
            Assert.Equal(15, binding.Decisions.Count);
            Assert.Equal(mediaDir, Assert.Single(await catalog.ReadInventoryDirectoriesAsync(ThreadId, CancellationToken.None)));
            var claims = await catalog.ReadInventoryClaimsAsync(ThreadId, CancellationToken.None);
            Assert.Equal("Updated Title", claims!.Summary.Title);
            var (savedValidators, capturedAt) = await catalog.ReadWatchValidatorsAsync(ThreadId, ThreadUrl, 1, "json", CancellationToken.None);
            Assert.Equal("\"etag-v2\"", savedValidators?.EntityTag);
            Assert.Equal(t2, capturedAt);
        }

        var counters = catalog.DatabaseSession.Counters;
        var prepared = catalog.DatabaseSession.PreparedStats;
        Assert.Equal((1L, 1L), (counters.WriterOpens, counters.ReaderOpens));
        Assert.Equal(2L, catalog.SchemaValidations);
        Assert.True(prepared.Hits >= 120, $"Expected high prepared statement reuse, got {prepared}.");
        Assert.InRange(prepared.CachedCount, 1, ProfileSqliteSession.MaxPreparedCommandsPerConnection * 2);

        // Passive ArchiveReader verifies prepared backlink prefix batching and stored capture fidelity.
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        ArchivedThreadView? view = await reader.ReadThreadAsync(ThreadId);
        Assert.NotNull(view);
        Assert.Equal(35, view!.Posts.Count);
        Assert.Contains("edited reply 1", view.Posts[1].Html);

        ArchiveQuotePage[] backlinks = await reader.ReadBacklinkPrefixesAsync(ThreadId,
            [("9001", 10), ("9002", 5), ("9035", 5), ("9001", 0)], CancellationToken.None);
        Assert.Equal(4, backlinks.Length);
        Assert.Equal(34, backlinks[0].TotalCount); // posts 1..34 quote 9001
        Assert.Equal(10, backlinks[0].Items.Count);
        Assert.Equal(1, backlinks[1].TotalCount);  // post 2 quotes 9002
        Assert.Equal(0, backlinks[2].TotalCount);  // last post has no backlinks
        Assert.Equal(34, backlinks[3].TotalCount); // zero-length prefix still reports exact total count
        Assert.Empty(backlinks[3].Items);

        // Drain finalizes every prepared statement and leaves a single clean DELETE-mode file.
        lease.RunExclusive(() => { using var drain = lease.DrainDatabaseSessions(); return true; });
        Assert.Equal(0L, catalog.DatabaseSession.PreparedStats.CachedCount);
        Assert.False(File.Exists(catalog.DatabasePath + "-wal"));
        Assert.False(File.Exists(catalog.DatabasePath + "-shm"));
        Assert.True(await catalog.GetCaptureEnabledAsync(ThreadId));
        Assert.True(catalog.DatabaseSession.PreparedStats.CachedCount > 0);
    }
}
