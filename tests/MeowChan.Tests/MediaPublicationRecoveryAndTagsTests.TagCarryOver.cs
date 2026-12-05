using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V8 / P-037: thread → tagged keys index shared across completions per document state.</summary>
public sealed partial class MediaPublicationRecoveryAndTagsTests
{
    private const string CarrySha = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private static string CarryKey(char c) => "att-v2:" + new string(c, 64);

    private static PrivateMediaTagTarget CarryTarget(ResourceId thread, char key)
    {
        Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(thread, "100", 0, CarryKey(key)), "m1", "original",
            TransferMediaRole.Original, CarrySha, out PrivateMediaTagTarget? target, out _));
        return target!;
    }

    [Fact]
    public void ManyThreadCompletionsShareOneTagIndexReadPerDocumentState()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId tag = store.Define("cat").Tag;
        ResourceId tagged = new("source", "board", "1");
        Assert.True(store.SetMedia(tag, CarryTarget(tagged, 'a'), true).Changed);

        MediaTagKeyCarryOver.ThreadIndexBuildsOnThread = 0;
        for (int i = 0; i < 148; i++)
        {
            ResourceId thread = new("source", "board", (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            var keys = MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Tags, thread);
            if (i == 0) Assert.Equal(new[] { CarryKey('a') }, keys);
            else Assert.Empty(keys);
        }
        Assert.Equal(1, MediaTagKeyCarryOver.ThreadIndexBuildsOnThread);

        // A new document state (another writer, here the same process) is seen on the next question.
        Assert.True(store.SetMedia(tag, CarryTarget(tagged, 'b'), true).Changed);
        Assert.Equal(new[] { CarryKey('a'), CarryKey('b') },
            MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Tags, tagged).Order());
        Assert.Equal(2, MediaTagKeyCarryOver.ThreadIndexBuildsOnThread);
    }

    [Fact]
    public void ClosingLeaseReleasesThreadIndexAndReopeningRebuildsIt()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId tag = store.Define("cat").Tag;
        ResourceId thread = new("source", "board", "1");
        Assert.True(store.SetMedia(tag, CarryTarget(thread, 'a'), true).Changed);

        const MediaTagKeyCarryOver.TaggedKeyKind kind = MediaTagKeyCarryOver.TaggedKeyKind.Tags;
        MediaTagKeyCarryOver.ThreadIndexBuildsOnThread = 0;
        var original = MediaTagKeyCarryOver.TaggedKeysOfThread(lease, kind, thread);
        Assert.Equal(new[] { CarryKey('a') }, original);
        Assert.True(MediaTagKeyCarryOver.HasThreadIndexCacheForTests(lease));
        Assert.Equal(1, MediaTagKeyCarryOver.ThreadIndexBuildsOnThread);

        lease.Dispose();
        Assert.False(MediaTagKeyCarryOver.HasThreadIndexCacheForTests(lease));
        Assert.Throws<ObjectDisposedException>(() => MediaTagKeyCarryOver.TaggedKeysOfThread(lease, kind, thread));
        Assert.False(MediaTagKeyCarryOver.HasThreadIndexCacheForTests(lease));

        using ProfileLease reopened = ProfileLease.Acquire(temp.Path);
        var rebuilt = MediaTagKeyCarryOver.TaggedKeysOfThread(reopened, kind, thread);
        Assert.Equal(new[] { CarryKey('a') }, rebuilt);
        Assert.Equal(2, MediaTagKeyCarryOver.ThreadIndexBuildsOnThread);
    }

    [Fact]
    public void ExternallyReplacedTagDocumentIsReadAfresh()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId tag = store.Define("cat").Tag;
        ResourceId thread = new("source", "board", "7");
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        byte[] untagged = File.ReadAllBytes(path);
        Assert.True(store.SetMedia(tag, CarryTarget(thread, 'a'), true).Changed);
        Assert.Single(MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Tags, thread));

        // An external edit (e.g. a restored backup copied over the primary) changes the file identity.
        string replacement = path + ".external";
        File.WriteAllBytes(replacement, untagged);
        File.Move(replacement, path, overwrite: true);
        Assert.Empty(MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Tags, thread));
    }

    [Fact]
    public void PersonIndexIsSeparateAndMissingDocumentsMeanNoKeys()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        using var admission = lease.Admission.EnterStoreWriter();
        ResourceId thread = new("source", "board", "9");
        Assert.Empty(MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Persons, thread));
        Assert.Empty(MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Tags, thread));

        MediaPersonStore persons = new(temp.Path, lease);
        Guid person = Guid.NewGuid();
        persons.SetAdmitted(person, new(person, "Alex", null, []), [new MediaTagSubject.Bound(CarryTarget(thread, 'c'))], true, 0, admission);
        Assert.Equal(new[] { CarryKey('c') }, MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Persons, thread));
        Assert.Empty(MediaTagKeyCarryOver.TaggedKeysOfThread(lease, MediaTagKeyCarryOver.TaggedKeyKind.Tags, thread));
    }
}
