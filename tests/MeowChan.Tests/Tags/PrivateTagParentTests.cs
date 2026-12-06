using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Tests.Tags;

public sealed class PrivateTagParentTests
{
    [Fact]
    public void AddParentLinksSurviveReload()
    {
        using TempDirectory temp = new();
        TagId child, parent;
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            PrivateTagStore store = new(temp.Path, lease);
            child = store.Define("child").Tag;
            parent = store.Define("parent").Tag;
            PrivateTagCommit commit = store.AddParent(child, parent);
            Assert.True(commit.Changed);
            Assert.Single(commit.Snapshot.ParentLinks);
        }

        using ProfileLease reopened = ProfileLease.Acquire(temp.Path);
        PrivateTagStoreSnapshot snapshot = new PrivateTagStore(temp.Path, reopened).ReadSnapshot();

        Assert.Equal(2, snapshot.Tags.Count);
        Assert.Single(snapshot.ParentLinks);
        Assert.Equal(parent, Assert.Single(snapshot.ParentsOf(child)));
        Assert.Equal(child, Assert.Single(snapshot.ChildrenOf(parent)));
    }

    [Fact]
    public void RemoveParentIsIdempotent()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId child = store.Define("child").Tag;
        TagId parent = store.Define("parent").Tag;
        store.AddParent(child, parent);

        Assert.True(store.RemoveParent(child, parent).Changed);
        Assert.False(store.RemoveParent(child, parent).Changed);
        Assert.Empty(store.ReadSnapshot().ParentLinks);
    }

    [Fact]
    public void DirectCycleIsRejected()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        store.AddParent(a, b);

        PrivateTagStoreException error = Assert.Throws<PrivateTagStoreException>(() => store.AddParent(b, a));
        Assert.Equal(PrivateTagStoreError.ParentCycle, error.Error);
        Assert.Single(store.ReadSnapshot().ParentLinks);
    }

    [Fact]
    public void TransitiveCycleIsRejected()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        TagId c = store.Define("c").Tag;
        store.AddParent(a, b);
        store.AddParent(b, c);

        PrivateTagStoreException error = Assert.Throws<PrivateTagStoreException>(() => store.AddParent(c, a));
        Assert.Equal(PrivateTagStoreError.ParentCycle, error.Error);
        Assert.Equal(2, store.ReadSnapshot().ParentLinks.Count);
    }

    [Fact]
    public void SelfParentIsRejected()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;

        PrivateTagStoreException error = Assert.Throws<PrivateTagStoreException>(() => store.AddParent(a, a));
        Assert.Equal(PrivateTagStoreError.InvalidTarget, error.Error);
    }

    [Fact]
    public void ParentLimitIsEnforced()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease, new PrivateTagLimits { MaximumParentsPerTag = 2 });
        TagId child = store.Define("child").Tag;
        TagId p1 = store.Define("p1").Tag;
        TagId p2 = store.Define("p2").Tag;
        TagId p3 = store.Define("p3").Tag;
        store.AddParent(child, p1);
        store.AddParent(child, p2);

        PrivateTagStoreException error = Assert.Throws<PrivateTagStoreException>(() => store.AddParent(child, p3));
        Assert.Equal(PrivateTagStoreError.ParentLimitReached, error.Error);
        Assert.Equal(2, store.ReadSnapshot().ParentLinks.Count(link => link.Child == child));
    }

    [Fact]
    public void SetParentsReplacesAllParentsAndRejectsCycles()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        TagId c = store.Define("c").Tag;
        store.AddParent(a, b);

        PrivateTagCommit commit = store.SetParents(a, [c, b]);
        Assert.True(commit.Changed);
        Assert.Equal(2, commit.Snapshot.ParentsOf(a).Count);

        PrivateTagStoreException error = Assert.Throws<PrivateTagStoreException>(() => store.SetParents(a, [b, c, a]));
        Assert.Equal(PrivateTagStoreError.InvalidTarget, error.Error);

        error = Assert.Throws<PrivateTagStoreException>(() => store.SetParents(b, [a]));
        Assert.Equal(PrivateTagStoreError.ParentCycle, error.Error);
    }

    [Fact]
    public void DeleteRemovesParentLinks()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        TagId c = store.Define("c").Tag;
        store.AddParent(a, b);
        store.AddParent(c, b);

        store.Delete(b);

        PrivateTagStoreSnapshot snapshot = store.ReadSnapshot();
        Assert.Empty(snapshot.ParentLinks);
    }

    [Fact]
    public void MergeRemapsParentLinks()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        TagId c = store.Define("c").Tag;
        TagId d = store.Define("d").Tag;
        store.AddParent(a, c);
        store.AddParent(b, d);

        PrivateTagMergeCommit merge = store.Merge(a, [b]);
        Assert.True(merge.Commit.Changed);

        PrivateTagStoreSnapshot snapshot = store.ReadSnapshot();
        Assert.Equal(2, snapshot.ParentsOf(a).Count);
        Assert.Contains(c, snapshot.ParentsOf(a));
        Assert.Contains(d, snapshot.ParentsOf(a));
    }

    [Fact]
    public void MergeThatWouldCloseACycleLeavesThePriorGraphIntact()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        TagId c = store.Define("c").Tag;
        store.AddParent(a, b);
        store.AddParent(b, c);
        string before = store.ReadSnapshot().Fingerprint;

        var error = Assert.Throws<PrivateTagStoreException>(() => store.Merge(a, [c]));

        Assert.Equal(PrivateTagStoreError.ParentCycle, error.Error);
        Assert.Equal(before, store.ReadSnapshot().Fingerprint);
    }

    [Fact]
    public void AncestorsAreReturnedToConfiguredDepth()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId a = store.Define("a").Tag;
        TagId b = store.Define("b").Tag;
        TagId c = store.Define("c").Tag;
        store.AddParent(a, b);
        store.AddParent(b, c);

        PrivateTagStoreSnapshot snapshot = store.ReadSnapshot();
        Assert.Equal([c, b], snapshot.AncestorsOf(a));
        Assert.Equal([c], snapshot.AncestorsOf(a, maxDepth: 1));
    }
}
