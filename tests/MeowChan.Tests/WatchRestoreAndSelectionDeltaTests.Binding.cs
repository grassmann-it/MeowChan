using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Rules;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// P-018: narrow watch binding, one shared decision list per binding, no-op registration.
public sealed partial class WatchRestoreAndSelectionDeltaTests
{
    private static readonly ResourceId BindThread = new("stub", "g", "123");

    [Fact]
    public async Task NarrowBindingMatchesFullSnapshotWithoutReplyHtml()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        await runtime.Catalog.CaptureAsync(BindingSnapshot(profile.Path));
        await runtime.Catalog.GetOrCreateDecisionAsync(new CandidateMetadata(new CandidateKey(BindThread, "m1"),
            new Uri("https://stub.test/m1.png"), Path.Combine(profile.Path, "m1.png"), 4, null, "m1.png"), runtime.Rules);

        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView full = (await reader.ReadThreadAsync(BindThread))!;
        ArchiveWatchBinding binding = (await reader.ReadWatchBindingAsync(BindThread))!;

        Assert.Equal(ThreadTitleText.OpeningHtml(BindThread, full.Posts), binding.OpeningHtml);
        CapturedPost[] expected = full.Posts.Where(post => post.Attachments is { Count: > 0 }).ToArray();
        Assert.Equal(expected.Select(post => post.PostId), binding.AttachmentPosts.Select(post => post.PostId));
        for (int index = 0; index < expected.Length; index++)
            Assert.Equal(expected[index].Attachments!, binding.AttachmentPosts[index].Attachments!);
        Assert.All(binding.AttachmentPosts, post => Assert.Null(post.Html));
        CandidateDecision decision = Assert.Single(binding.Decisions);
        Assert.Equal("m1", decision.Metadata.Key.MediaId);
        Assert.Null(await reader.ReadWatchBindingAsync(new ResourceId("stub", "g", "missing")));
    }

    [Fact]
    public async Task BoundDecisionListServesOneRestoreAndIsDiscardedByRelocationOrRuleChange()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        await runtime.Catalog.CaptureAsync(BindingSnapshot(profile.Path));
        ArchiveThreadSummary summary = await runtime.Catalog.RegisterThreadAsync(new(BindThread,
            "https://stub.test/g/thread/123", "fixture", profile.Path, true));

        await runtime.Catalog.GetOrCreateDecisionAsync(new CandidateMetadata(new CandidateKey(BindThread, "m1"),
            new Uri("https://stub.test/m1.png"), Path.Combine(profile.Path, "m1.png"), 4, null, "m1.png"), runtime.Rules);
        ThreadContentContext context = new(runtime, summary);
        await context.InitializeFiltersAsync(CancellationToken.None);
        Assert.Equal("Opening words", context.OpeningTitle);
        Assert.Equal("m1", Assert.Single(context.TakeBoundDecisionsForTests()!).Metadata.Key.MediaId);
        Assert.Null(context.TakeBoundDecisionsForTests()); // serves exactly one restore

        // A rule change between bind and restore makes the bound list stale; the restore rereads instead.
        ThreadContentContext second = new(runtime, summary);
        await second.InitializeFiltersAsync(CancellationToken.None);
        Assert.True(second.HasBoundDecisionsForTests);
        await runtime.Rules.SaveAsync([new MediaRule(MediaRuleScope.Global, sizeLimit: MediaSizeLimit.Unlimited)]);
        Assert.Null(second.TakeBoundDecisionsForTests());
        Assert.NotNull(second.FindDecision("m1", "original"));

        // A cancelled bind never publishes a bound list.
        ThreadContentContext cancelled = new(runtime, summary);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.InitializeFiltersAsync(new CancellationToken(true)));
        Assert.False(cancelled.HasBoundDecisionsForTests);
    }

    [Fact]
    public async Task WatchBindingsReuseTheLeaseReaderAndValidateOnlyOnFirstUse()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        ArchiveThreadSummary summary;
        await using (ArchiveCatalog seed = await ArchiveCatalog.OpenAsync(profile.Path, lease))
        {
            await seed.CaptureAsync(BindingSnapshot(profile.Path));
            summary = await seed.RegisterThreadAsync(new(BindThread, "https://stub.test/g/thread/123", "fixture", profile.Path, true));
        }

        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        ArchiveCatalog catalog = runtime.Catalog;
        long before = catalog.DatabaseSession.Counters.ReaderOpens;
        for (int i = 0; i < 16; i++)
        {
            ThreadContentContext context = new(runtime, summary);
            await context.InitializeFiltersAsync(CancellationToken.None);
            Assert.Equal("Opening words", context.OpeningTitle);
        }

        Assert.Equal(before + 1, catalog.DatabaseSession.Counters.ReaderOpens);
        Assert.Equal(1L, catalog.SchemaValidations);
    }

    [Fact]
    public async Task IdenticalRegistrationWritesNoRowButChangedMasterDataStillUpdates()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        ArchiveThreadRegistration registration = new(BindThread, "https://stub.test/g/thread/123", "Title", profile.Path, true);
        ArchiveThreadSummary first = await runtime.Catalog.RegisterThreadAsync(registration);

        using SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = runtime.Catalog.DatabasePath, Pooling = false
        }.ToString());
        connection.Open();
        using (SqliteCommand trigger = connection.CreateCommand())
        {
            trigger.CommandText = "CREATE TRIGGER no_register_write BEFORE UPDATE ON archive_threads BEGIN SELECT RAISE(ABORT,'identical registration wrote'); END";
            trigger.ExecuteNonQuery();
        }
        ArchiveThreadSummary again = await runtime.Catalog.RegisterThreadAsync(registration);
        Assert.Equal(first, again);
        // Same title from a non-observing registration of an already titled thread is a no-op too.
        await runtime.Catalog.RegisterThreadAsync(registration with { Title = "Other title" });

        using (SqliteCommand drop = connection.CreateCommand())
        {
            drop.CommandText = "DROP TRIGGER no_register_write";
            drop.ExecuteNonQuery();
        }
        ArchiveThreadSummary moved = await runtime.Catalog.RegisterThreadAsync(registration with { Url = "https://stub.test/g/thread/123#moved" });
        Assert.Equal("https://stub.test/g/thread/123#moved", moved.Url);
        Assert.Equal("Title", moved.Title);
    }

    private static CapturedThreadSnapshot BindingSnapshot(string directory) => new(BindThread,
        "https://stub.test/g/thread/123", "fixture", ThreadSourceState.Active, DateTimeOffset.UtcNow, directory,
        [
            new CapturedPost("123", 0, PostFieldPresence.Html | PostFieldPresence.Attachments, Html: "<b>Opening</b> words",
                Attachments: [new CapturedAttachment(0, "m1", Url: "https://stub.test/m1.png", OriginalFileName: "m1.png", ExpectedSize: 4)]),
            new CapturedPost("124", 1, PostFieldPresence.Html | PostFieldPresence.Attachments, Html: new string('r', 4096),
                Attachments: Array.Empty<CapturedAttachment>()),
            new CapturedPost("125", 2, PostFieldPresence.Html | PostFieldPresence.Attachments, Html: "reply with media",
                Attachments: [new CapturedAttachment(0, "m2", Url: "https://stub.test/m2.png", OriginalFileName: "m2.png", ExpectedSize: 8),
                    new CapturedAttachment(1, "m3", Url: "https://stub.test/m3.png", OriginalFileName: "m3.png", ExpectedSize: 9)]),
        ]);
}
