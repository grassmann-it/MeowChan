using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

public sealed class FocusTagTransferTests
{
    [Fact]
    public void ChecklistAcceptsOnlyAnAppliedTagFromTheDisplayedOccurrence()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var current = Occurrence("42");
        var other = Occurrence("43");
        TagId suggestion = store.Define("portrait").Tag;
        TagId existing = store.Define("old").Tag;
        store.SetMediaSubjects(suggestion, [other.Subject], true);
        store.SetMediaSubjects(existing, [current.Subject], true);
        string[] checklist = ["portrait", "animal"];

        Assert.False(TagQueueActions.ChecklistSatisfied(null, current.Subject, checklist));
        Assert.False(TagQueueActions.ChecklistSatisfied(store.ReadSnapshot(), current.Subject, checklist));
        store.SetMediaSubjects(suggestion, [current.Subject], true);
        Assert.True(TagQueueActions.ChecklistSatisfied(store.ReadSnapshot(), current.Subject, checklist));
        store.SetMediaSubjects(suggestion, [current.Subject], false);
        Assert.False(TagQueueActions.ChecklistSatisfied(store.ReadSnapshot(), current.Subject, checklist));
        Assert.Equal(existing, Assert.Single(store.ReadSnapshot().TagsOf(current.Subject)).Id);
    }

    [Fact]
    public void TheOfferTracksOnlyNetOwnTagAdditionsAtTheExactPreviousOccurrence()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var previous = Occurrence("42");
        var current = Occurrence("43");
        TagId preexisting = store.Define("existing").Tag;
        TagId added = store.Define("added").Tag;
        TagId removed = store.Define("removed").Tag;
        TagId other = store.Define("elsewhere").Tag;
        store.SetMediaSubjects(preexisting, [previous.Subject], true);

        FocusTagTransfer transfer = new();
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        Assert.Empty(transfer.Offer(store.ReadSnapshot()));

        store.SetMediaSubjects(added, [previous.Subject], true);
        store.SetMediaSubjects(removed, [previous.Subject], true);
        store.SetMediaSubjects(removed, [previous.Subject], false);
        store.SetMediaSubjects(other, [current.Subject], true);
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());

        transfer.Show(current.Key, current.Subject, store.ReadSnapshot());

        Assert.Equal(added, Assert.Single(transfer.Offer(store.ReadSnapshot())).Id);
        store.SetMediaSubjects(added, [previous.Subject], false);
        Assert.Empty(transfer.Offer(store.ReadSnapshot()));

        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        Assert.Empty(transfer.Offer(store.ReadSnapshot()));
    }

    [Fact]
    public void ReplacingTheOccurrenceBehindTheSameGalleryKeyClearsTheOffer()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var previous = Occurrence("42");
        var current = Occurrence("43");
        MediaTagSubject replacement = Occurrence("44").Subject;
        TagId added = store.Define("added").Tag;
        TagId carried = store.Define("already-on-replacement").Tag;
        store.SetMediaSubjects(carried, [replacement], true);
        FocusTagTransfer transfer = new();
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        store.SetMediaSubjects(added, [previous.Subject], true);
        transfer.Show(current.Key, current.Subject, store.ReadSnapshot());
        Assert.Equal(added, Assert.Single(transfer.Offer(store.ReadSnapshot())).Id);

        transfer.Show(current.Key, replacement, store.ReadSnapshot());

        Assert.Empty(transfer.Offer(store.ReadSnapshot()));
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        Assert.Empty(transfer.Offer(store.ReadSnapshot()));
    }

    [Fact]
    public void ReplacingThePreviousOccurrenceClearsTheOfferWhileTheDestinationStaysOpen()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var previous = Occurrence("42");
        var current = Occurrence("43");
        MediaTagSubject replacement = Occurrence("44").Subject;
        TagId added = store.Define("added").Tag;
        FocusTagTransfer transfer = new();
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        store.SetMediaSubjects(added, [previous.Subject, replacement], true);
        transfer.Show(current.Key, current.Subject, store.ReadSnapshot());

        transfer.RetainEntries(new HashSet<GalleryEntryKey> { previous.Key, current.Key });
        transfer.RetainSource(previous.Subject, store.ReadSnapshot());
        Assert.Equal(added, Assert.Single(transfer.Offer(store.ReadSnapshot())).Id);

        transfer.RetainSource(replacement, store.ReadSnapshot());

        Assert.Empty(transfer.Offer(store.ReadSnapshot()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FilteringEitherOccurrenceDiscardsTheOffer(bool keepsSource)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var previous = Occurrence("42");
        var current = Occurrence("43");
        TagId added = store.Define("added").Tag;
        FocusTagTransfer transfer = new();
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        store.SetMediaSubjects(added, [previous.Subject], true);
        transfer.Show(current.Key, current.Subject, store.ReadSnapshot());
        Assert.Equal(added, Assert.Single(transfer.Offer(store.ReadSnapshot())).Id);

        transfer.RetainEntries(new HashSet<GalleryEntryKey> { keepsSource ? previous.Key : current.Key });

        Assert.Empty(transfer.Offer(store.ReadSnapshot()));
    }

    [Fact]
    public async Task OneUndoRemovesOnlyTheTagsAddedByTheTransferAtTheDestination()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var previous = Occurrence("42");
        var current = Occurrence("43");
        TagId shared = store.Define("shared").Tag;
        TagId first = store.Define("first").Tag;
        TagId second = store.Define("second").Tag;
        store.SetMediaSubjects(shared, [current.Subject], true);
        using QuickTagSession session = new(Target(current.Subject));
        await session.AddAsync("manual");
        TagDialogChange manual = Assert.Single(session.UndoSteps);

        FocusTagTransfer transfer = new();
        transfer.Show(previous.Key, previous.Subject, store.ReadSnapshot());
        foreach (TagId tag in new[] { shared, first, second })
            store.SetMediaSubjects(tag, [previous.Subject], true);
        transfer.Show(current.Key, current.Subject, store.ReadSnapshot());

        await session.ApplyFocusTagsAsync(transfer.Offer(store.ReadSnapshot()));

        Assert.Equal(new[] { "first", "manual", "second", "shared" }, Names(current.Subject));
        Assert.Collection(session.UndoSteps, step => Assert.Same(manual, step), step => Assert.Equal(2, step.Parts.Count));

        await session.ApplyFocusTagsAsync(transfer.Offer(store.ReadSnapshot()));

        Assert.Equal(2, session.UndoSteps.Count);
        session.Retarget(Target(previous.Subject));
        await session.UndoAsync();

        Assert.Equal(new[] { "manual", "shared" }, Names(current.Subject));
        Assert.Equal(new[] { "first", "second", "shared" }, Names(previous.Subject));
        Assert.Same(manual, Assert.Single(session.UndoSteps));

        IQuickTagTarget Target(MediaTagSubject subject) => QuickTagTarget.For(new MediaTagSession(subject,
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            (name, target, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, [target], null, token)),
            (id, target, assigned, token) => Task.FromResult(store.SetMediaSubjects(id, [target], assigned, null, token))));

        IEnumerable<string> Names(MediaTagSubject subject) =>
            store.ReadSnapshot().TagsOf(subject).Select(tag => tag.Name.Display).Order();
    }

    [Fact]
    public async Task ASelectionCannotReceiveTagsFromThePreviousOccurrence()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        var previous = Occurrence("42");
        MediaTagSubject[] selected = [Occurrence("43").Subject, Occurrence("44").Subject];
        TagId added = store.Define("added").Tag;
        store.SetMediaSubjects(added, [previous.Subject], true);
        MediaSelectionTagSession target = MediaSelectionTagSession.ForSubjects(selected,
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            (name, subjects, revision, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, subjects, revision, token)),
            (id, subjects, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(id, subjects, assigned, revision, token)));
        using QuickTagSession session = new(QuickTagTarget.For(target));

        await session.ApplyFocusTagsAsync(store.ReadSnapshot().TagsOf(previous.Subject));

        Assert.All(selected, subject => Assert.Empty(store.ReadSnapshot().TagsOf(subject)));
        Assert.False(session.CanUndo);
    }

    private static (GalleryEntryKey Key, MediaTagSubject Subject) Occurrence(string postId)
    {
        // Both posts reference the same file. Each owns its own tag assignments.
        string hash = new('a', 64);
        ResourceId thread = new("fixture", "g", "42");
        AttachmentRevisionReference reference = new(thread, postId, 0, "att-v1:" + hash);
        Assert.True(PrivateMediaTagTarget.TryCreate(reference, "image", "original", TransferMediaRole.Original, hash, out var target, out _));
        return (new GalleryEntryKey(new GalleryAssetKey(thread, "/media/42", "image"), postId, 0), new MediaTagSubject.Bound(target!));
    }
}
