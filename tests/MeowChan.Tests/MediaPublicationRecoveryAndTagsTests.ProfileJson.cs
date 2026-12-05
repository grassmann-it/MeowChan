using System.Globalization;
using System.Text;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V8 / P-062: profile JSON snapshots and backups validated once per file identity.</summary>
public sealed partial class MediaPublicationRecoveryAndTagsTests
{
    private static ResourceId JsonThread(int number) => new("source", "board", number.ToString(CultureInfo.InvariantCulture));

    [Fact]
    public void Utf8WriteNormalizesLineEndingsLikeTheTextOverload()
    {
        byte[] plain = Encoding.UTF8.GetBytes("{\"a\":\"ä\"}\n");
        Assert.Same(plain, AtomicJsonFile.NormalizeLineEndings(plain));
        byte[] windows = Encoding.UTF8.GetBytes("{\r\n  \"a\": \"\r\"\r\n}\r\n");
        Assert.Equal(Encoding.UTF8.GetBytes("{\r\n  \"a\": \"\r\"\r\n}\r\n".Replace("\r\n", "\n", StringComparison.Ordinal)),
            AtomicJsonFile.NormalizeLineEndings(windows));

        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "doc.json");
        AtomicJsonFile.WriteAllUtf8(path, windows, backupCurrentFile: true);
        AtomicJsonFile.WriteAllUtf8(path, plain, backupCurrentFile: true);
        Assert.Equal(plain, File.ReadAllBytes(path));
        Assert.Equal("{\n  \"a\": \"\r\"\n}\n", File.ReadAllText(path + ".bak"));
    }

    [Fact]
    public void TagSnapshotIsSharedAcrossInstancesUntilThePrimaryChanges()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        TagId cat = new PrivateTagStore(temp.Path, lease).Define("cat").Tag;
        new PrivateTagStore(temp.Path, lease).SetThread(cat, JsonThread(1), true);

        List<string> first = [], second = [];
        var warm = new PrivateTagStore(temp.Path, lease) { DocumentParsedForTests = first.Add }.ReadSnapshot();
        var shared = new PrivateTagStore(temp.Path, lease) { DocumentParsedForTests = second.Add }.ReadSnapshot();
        Assert.Single(first);
        Assert.Empty(second);
        Assert.Same(warm, shared);

        // An external edit of the primary (same content, new identity) is read and validated afresh.
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        byte[] bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path + ".external", bytes);
        File.Move(path + ".external", path, overwrite: true);
        second.Clear();
        var reread = new PrivateTagStore(temp.Path, lease) { DocumentParsedForTests = second.Add }.ReadSnapshot();
        Assert.Single(second);
        Assert.Equal(warm.Revision, reread.Revision);
    }

    [Fact]
    public void DefectivePrimaryIsRejectedEvenWithAValidatedBackup()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        var store = new PrivateTagStore(temp.Path, lease);
        TagId cat = store.Define("cat").Tag;
        store.SetThread(cat, JsonThread(1), true);
        store.SetThread(cat, JsonThread(2), true);
        Assert.NotNull(store.ReadSnapshot());
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        byte[] backup = File.ReadAllBytes(path + ".bak");

        File.WriteAllText(path, "{ damaged");
        Assert.Throws<InvalidDataException>(() => new PrivateTagStore(temp.Path, lease).ReadSnapshot());
        Assert.Throws<InvalidDataException>(() => new PrivateTagStore(temp.Path, lease).SetThread(cat, JsonThread(3), true));
        // The backup was neither rotated away nor changed by the refused write.
        Assert.Equal(backup, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public void ParallelTagMutationsThroughSeparateInstancesKeepEveryChange()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        TagId cat = new PrivateTagStore(temp.Path, lease).Define("cat").Tag;
        Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 4 }, index =>
        {
            var store = new PrivateTagStore(temp.Path, lease);
            Assert.True(store.SetThread(cat, JsonThread(index), true).Changed);
            _ = store.ReadSnapshot();
        });
        var final = new PrivateTagStore(temp.Path, lease).ReadSnapshot();
        Assert.Equal(40, final.ThreadAssignments.Count);
        Assert.Equal(41, final.Revision);
    }

    [Fact]
    public void PersonBackupIsValidatedOnceAndSnapshotsAreShared()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        using var admission = lease.Admission.EnterStoreWriter();
        ResourceId thread = JsonThread(5);
        Guid person = Guid.NewGuid();
        new MediaPersonStore(temp.Path, lease).SetAdmitted(person, new(person, "Alex", null, []),
            [new MediaTagSubject.Bound(CarryTarget(thread, 'a'))], true, 0, admission);
        for (int i = 0; i < 3; i++)
        {
            var store = new MediaPersonStore(temp.Path, lease);
            long revision = store.ReadSnapshot().Revision;
            store.SetAdmitted(person, null, [new MediaTagSubject.Bound(CarryTarget(thread, (char)('b' + i)))], true, revision, admission);
        }
        ValidatedProfileDocuments.ReusedOnThread = 0;
        var reader = new MediaPersonStore(temp.Path, lease);
        var snapshot = reader.ReadSnapshot();
        Assert.Same(snapshot, new MediaPersonStore(temp.Path, lease).ReadSnapshot());
        Assert.Equal(4, snapshot.Assignments.Count);

        // A damaged backup is still refused before the next write rotates it away.
        string backup = Path.Combine(temp.Path, MediaPersonStore.FileName + ".bak");
        File.WriteAllText(backup, "{ damaged");
        Assert.ThrowsAny<Exception>(() => new MediaPersonStore(temp.Path, lease).SetAdmitted(person, null,
            [new MediaTagSubject.Bound(CarryTarget(thread, 'z'))], true, snapshot.Revision, admission));
        Assert.Equal("{ damaged", File.ReadAllText(backup));
    }
}
