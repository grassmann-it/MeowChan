using System.Diagnostics;
using MeowChan.Archive;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;
using Xunit.Abstractions;

namespace MeowChan.Tests.Tags;

public sealed class TagPromotionTests(ITestOutputHelper output)
{
    private static readonly string Hash = new('a', 64);
    private static readonly TagSuggestionProvenance Model = new("adapter", "tagger", "1", "fixture", "r1");
    private static readonly TagRuleSet Direct = new([]);

    [Fact]
    public void CompareOrdinaryAndTypedPreviewOnTheSameVocabulary()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        var tags = new PrivateTagStore(temp.Path, lease, new PrivateTagLimits { TagLimit = PrivateTagLimits.MaximumTagLimit });
        File.WriteAllBytes(Path.Combine(temp.Path, PrivateTagStore.FileName), PrivateTagScaleDocument.Create(new(20_000, 0, 0, 0, 0)));
        var subject = Subject("1");
        var inputs = Enumerable.Range(0, 40).Select(i => new TagRuleInput("collection tag " + i, subject,
            new TagRuleOrigin.Booru(BooruPostClaimTagCategory.Artist))).ToArray();
        foreach (bool typed in new[] { false, true })
            for (int i = 0; i < 3; i++)
            {
                long start = Stopwatch.GetTimestamp();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                var preview = tags.PreviewTagRules(Direct, inputs, 1, promoteKinds: typed);
                output.WriteLine($"typed={typed}, pass={i}, ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}, bytes={GC.GetAllocatedBytesForCurrentThread() - allocated}");
                Assert.Equal(40, preview.Changes.Count);
                Assert.Equal(typed ? 40 : 0, preview.Targets.Count);
            }
    }

    [Fact]
    public void SourcePreviewKeepsOriginalCategoriesAndNeverReclassifiesExistingTargets()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        var store = new PrivateTagStore(temp.Path, lease);
        var subject = Subject("1");
        var other = Subject("2");
        var manual = store.DefineWithKind("manual", PrivateTagKind.Character, 0);
        store.SetMedia(manual.Tag, subject.Target, true);
        var before = store.AddAlias(manual.Tag, "source_alias", store.ReadSnapshot().Revision).Snapshot;

        TagRuleInput Claim(string name, BooruPostClaimTagCategory category, bool generalIsExplicit = false) =>
            new(name, subject, new TagRuleOrigin.Booru(category, generalIsExplicit));
        var preview = store.PreviewTagRules(Direct,
            [Claim("source_alias", BooruPostClaimTagCategory.Artist), Claim("new_artist", BooruPostClaimTagCategory.Artist),
            Claim("old_flat", BooruPostClaimTagCategory.General), Claim("known_general", BooruPostClaimTagCategory.General, true),
            Claim("unknown", BooruPostClaimTagCategory.Unknown), Claim("ambiguous", BooruPostClaimTagCategory.Artist),
            Claim("ambiguous", BooruPostClaimTagCategory.Character)], before.Revision, promoteKinds: true);

        Assert.Equal("source_alias", preview.Projections[0].Input.OriginalName);
        Assert.Equal(BooruPostClaimTagCategory.Artist, Assert.IsType<TagRuleOrigin.Booru>(preview.Projections[0].Input.Origin).Category);
        Assert.Equal(manual.Tag, preview.Targets[0]!.Existing);
        Assert.Equal("manual", preview.Targets[0]!.Name.Display);
        Assert.Equal(PrivateTagKind.Character, preview.Targets[0]!.Kind);
        Assert.Equal(before.Fingerprint, store.ReadSnapshot().Fingerprint);

        var applied = store.ApplyTagRules(preview);
        Assert.Equal(before.Revision + 1, applied.Commit.Snapshot.Revision);
        Assert.Equal(PrivateTagKind.Artist, applied.Commit.Snapshot.Resolve("new_artist", out _)!.Kind);
        Assert.Equal(PrivateTagKind.General, applied.Commit.Snapshot.Resolve("known_general", out _)!.Kind);
        Assert.All(new[] { "old_flat", "unknown", "ambiguous" }, name =>
            Assert.Equal(PrivateTagKind.Unassigned, applied.Commit.Snapshot.Resolve(name, out _)!.Kind));
        Assert.Empty(applied.Commit.Snapshot.TagsOf(other));
        Assert.Equal(PrivateTagKind.Character, applied.Commit.Snapshot.Find(manual.Tag)!.Kind);

        var undone = store.UndoTagRules(Assert.IsType<TagRuleUndo>(applied.Undo)).Snapshot;
        Assert.Equal(before.Tags, undone.Tags);
        Assert.Equal(before.MediaAssignments, undone.MediaAssignments);
        Assert.Equal(manual.Tag, undone.Resolve("source_alias", out _)!.Id);
    }

    [Fact]
    public void AcceptingAndUndoingABatchSurvivesRestartAndOnlyRemovesReviewAssignments()
    {
        using TempDirectory temp = new();
        var subject = Subject("1");
        var other = Subject("2");
        Guid accept = Guid.NewGuid();
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var tags = new PrivateTagStore(temp.Path, lease);
            var manual = tags.DefineWithKind("my_artist", PrivateTagKind.Copyright, 0);
            tags.SetMedia(manual.Tag, subject.Target, true);
            var before = tags.AddAlias(manual.Tag, "model_alias", tags.ReadSnapshot().Revision).Snapshot;
            var suggestions = new TagSuggestionStore(lease, privateTags: tags);
            var pending = Run(suggestions, new("model_alias", "Artist", .9), new("composer", "Artist", .8), new("safe", "Rating", .7));
            var accepted = suggestions.AcceptReview(accept, Preview(tags, pending, subject));
            Assert.Equal(pending.Revision + 1, accepted.Snapshot.Revision);
            Assert.Equal(3, accepted.Snapshot.Events.Count);
            Assert.All(accepted.Snapshot.Events, item => Assert.Equal(accept, item.OperationId));
            var saved = tags.ReadSnapshot();
            Assert.Equal(before.Revision + 1, saved.Revision);
            Assert.Equal(PrivateTagKind.Copyright, saved.Find(manual.Tag)!.Kind);
            Assert.Equal(PrivateTagKind.Artist, saved.Resolve("composer", out _)!.Kind);
            Assert.Equal(PrivateTagKind.Unassigned, saved.Resolve("safe", out _)!.Kind);
            tags.DefineAndSetMediaSubjects("composer", [other]);
        }

        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var tags = new PrivateTagStore(temp.Path, lease);
            var suggestions = new TagSuggestionStore(lease, privateTags: tags);
            var accepted = suggestions.Load();
            Assert.All(accepted.Suggestions, row => Assert.Equal(TagSuggestionState.Accepted, row.State));
            var undone = suggestions.UndoReview(Guid.NewGuid(), accept, accepted.Revision);
            Assert.Equal(3, undone.Snapshot.PendingFor(subject, 100, .35).Count);
            Assert.Equal(6, suggestions.Load().Events.Count);
            Assert.Equal("my_artist", Assert.Single(tags.ReadSnapshot().TagsOf(subject)).Name.Display);
            Assert.Equal("composer", Assert.Single(tags.ReadSnapshot().TagsOf(other)).Name.Display);
        }
    }

    [Fact]
    public void LoweredTagLimitAbortsTheConfirmedBatchBeforeEitherStoreChanges()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        var limits = new PrivateTagLimits();
        var tags = new PrivateTagStore(temp.Path, lease, limits);
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        byte[] prior = PrivateTagScaleDocument.Create(new(PrivateTagLimits.MinimumTagLimit - 1, 0, 0, 0, 0));
        File.WriteAllBytes(path, prior);
        var suggestions = new TagSuggestionStore(lease, privateTags: tags);
        var pending = Run(suggestions, new("artist", "Artist", .9), new("series", "Copyright", .8));
        byte[] journal = File.ReadAllBytes(suggestions.FilePath);
        var preview = Preview(tags, pending, Subject("1"));
        limits.TagLimit = PrivateTagLimits.MinimumTagLimit;

        Assert.Equal(PrivateTagStoreError.TagLimitReached,
            Assert.Throws<PrivateTagStoreException>(() => suggestions.AcceptReview(Guid.NewGuid(), preview)).Error);
        Assert.Equal(prior, File.ReadAllBytes(path));
        Assert.Equal(journal, File.ReadAllBytes(suggestions.FilePath));
        Assert.Null(suggestions.Load().PendingReview);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryPublishesEitherEveryBatchDecisionOrNone(bool published)
    {
        using TempDirectory temp = new();
        var subject = Subject("1");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var tags = new PrivateTagStore(temp.Path, lease)
            {
                WritePhaseForTests = phase =>
                {
                    if (phase == (published ? PrivateTagWritePhase.AfterReplace : PrivateTagWritePhase.BeforeReplace))
                        throw new IOException("Simulated stop");
                }
            };
            var suggestions = new TagSuggestionStore(lease, privateTags: tags);
            var pending = Run(suggestions, new("artist", "Artist", .9), new("series", "Copyright", .8));
            Assert.Throws<IOException>(() => suggestions.AcceptReview(Guid.NewGuid(), Preview(tags, pending, subject)));
            Assert.NotNull(suggestions.Load().PendingReview);
        }
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var tags = new PrivateTagStore(temp.Path, lease);
            var suggestions = new TagSuggestionStore(lease, privateTags: tags);
            var recovered = suggestions.RecoverReview();
            Assert.Null(recovered.PendingReview);
            Assert.Equal(published ? 2 : 0, recovered.Events.Count);
            Assert.Equal(published ? 2 : 0, tags.ReadSnapshot().TagsOf(subject).Count());
            Assert.All(suggestions.Load().Suggestions, row => Assert.Equal(
                published ? TagSuggestionState.Accepted : TagSuggestionState.Pending, row.State));
        }
    }

    private static TagSuggestionSnapshot Run(TagSuggestionStore suggestions, params TagSuggestionCandidate[] rows) =>
        suggestions.CommitRuns([new(Hash, 100, Model, TagSuggestionStore.TaggedOutcome, rows)]);

    private static TagRulePreview Preview(PrivateTagStore tags, TagSuggestionSnapshot pending, MediaTagSubject subject) =>
        tags.PreviewTagRules(Direct, pending.PendingFor(subject, 100, .35), tags.ReadSnapshot().Revision, promoteKinds: true);

    private static MediaTagSubject.Bound Subject(string post)
    {
        Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(new ResourceId("source", "board", "42"),
            post, 0, "att-v2:" + new string(post == "1" ? 'a' : 'b', 64)), "media-" + post, "original", TransferMediaRole.Original,
            Hash, out var target, out _));
        return new(target!);
    }
}
