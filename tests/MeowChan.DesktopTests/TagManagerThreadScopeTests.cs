using MeowChan.Desktop;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

// "Only tags of this thread" in the tag manager: the reader opens it narrowed to the open thread and its media.
public sealed class TagManagerThreadScopeTests
{
    private static ResourceId Thread(string id) => new("source", "board", id);

    private static PrivateMediaTagTarget Media(string thread)
    {
        Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(Thread(thread), "p", 0, "att-v2:" + new string('a', 64)),
            "m", "original", TransferMediaRole.Original, new string('c', 64), out PrivateMediaTagTarget? target, out _));
        return target!;
    }

    private static TagManagerSession Session(PrivateTagStore store, ResourceId? scope) => new(
        () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
        (id, name, revision, token) => Task.FromResult(store.Rename(id, name, revision, token)),
        (id, revision, token) => Task.FromResult(store.Delete(id, revision, token)),
        merge: new TagMergeCommands(
            (target, merged, revision, token) => Task.FromResult(store.Merge(target, merged, revision, token)),
            (undo, token) => Task.FromResult(store.UndoMerge(undo, token)),
            (tag, name, revision, token) => Task.FromResult(store.AddAlias(tag, name, revision, token)),
            (name, revision, token) => Task.FromResult(store.RemoveAlias(name, revision, token))), scopeThread: scope);

    [Fact]
    public void ScopeKeepsTagsOnTheThreadOrItsMediaAndDropsTheRest()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId onThread = store.Define("onthread").Tag, onMedia = store.Define("onmedia").Tag,
            elsewhere = store.Define("elsewhere").Tag, unused = store.Define("unused").Tag;
        store.SetThread(onThread, Thread("1"), true);
        store.SetMedia(onMedia, Media("1"), true);
        store.SetThread(elsewhere, Thread("2"), true);
        store.SetMedia(elsewhere, Media("2"), true);

        TagManagerSession scoped = Session(store, Thread("1"));
        Assert.True(scoped.ScopeActive);
        Assert.Equal(new[] { "onmedia", "onthread" }, scoped.ScopedRows().Select(row => row.Name).Order().ToArray());
        // The full list stays available for merges and counts.
        Assert.Equal(4, scoped.Rows.Count);

        scoped.SetScopeActive(false);
        Assert.Equal(4, scoped.ScopedRows().Count);
        scoped.SetScopeActive(true);
        Assert.Equal(2, scoped.ScopedRows().Count);
        Assert.DoesNotContain(unused, scoped.ScopeTagIds());
    }

    [Fact]
    public void WithoutAThreadThereIsNoScope()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        store.SetThread(store.Define("a").Tag, Thread("1"), true);
        TagManagerSession session = Session(store, null);
        Assert.False(session.ScopeActive);
        session.SetScopeActive(true);
        Assert.False(session.ScopeActive);
        Assert.Single(session.ScopedRows());
    }

    [Fact]
    public async Task ScopeFollowsTheStoreAfterATagIsDeleted()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag, b = store.Define("b").Tag;
        store.SetThread(a, Thread("1"), true); store.SetThread(b, Thread("1"), true);
        TagManagerSession session = Session(store, Thread("1"));
        Assert.Equal(2, session.ScopedRows().Count);
        await session.DeleteAsync(a);
        Assert.Equal("b", session.ScopedRows().Single().Name);
    }

    [Fact]
    public async Task MergeRechecksTheSourceAndTargetWhenASharedTagLeavesScope()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId local = store.Define("cat").Tag, shared = store.Define("/cat/").Tag;
        PrivateMediaTagTarget media = Media("1");
        store.SetThread(local, Thread("1"), true);
        store.SetMedia(shared, media, true);
        store.SetThread(shared, Thread("2"), true);

        TagManagerSession session = Session(store, Thread("1"));
        TagId[] tags = [local, shared];
        Assert.NotNull(session.Preview(tags, local));
        long revision = store.SetMedia(shared, media, false).Snapshot.Revision;
        session.Reload();

        await session.MergeAsync(tags, local);
        Assert.Equal(revision, store.ReadSnapshot().Revision);
        await session.MergeAsync([local], shared);
        Assert.Equal(revision, store.ReadSnapshot().Revision);
        Assert.Null(session.Preview(tags, local));
        Assert.Null(session.Preview([local], shared));

        store.SetMedia(shared, media, true);
        session.Reload();
        await session.MergeAsync(tags, local);

        PrivateTagStoreSnapshot merged = store.ReadSnapshot();
        Assert.Null(merged.Find(shared));
        Assert.Equal(local, Assert.Single(merged.TagsOf(Thread("2"))).Id);
    }
}
