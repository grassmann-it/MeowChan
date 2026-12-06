using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using MeowChan.Persistence;
using MeowChan.Tags;
using Xunit.Abstractions;

namespace MeowChan.Tests.Tags;

public sealed class PrivateTagKindTests(ITestOutputHelper output)
{
    private static readonly Guid Owner = new("f0000000-0000-4000-8000-000000000001");
    private static readonly Guid FormerAlias = new("f0000000-0000-4000-8000-000000000002");
    private static readonly Guid FormerNameless = new("f0000000-0000-4000-8000-000000000003");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void LegacyReadAndNoOpAreReadOnlyAndFirstTypedWriteIsLossless(int version)
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        string backup = Path.Combine(temp.Path, PrivateTagStore.PreKindBackupFileName);
        // Preserve BOM + CRLF in the original as well as its data, even after normal backup rotation.
        byte[] original = Encoding.UTF8.GetBytes("\uFEFF" + Legacy(version).ToJsonString().Replace("{", "{\r\n"));
        File.WriteAllBytes(path, original);
        PrivateTagStoreSnapshot before;
        TagId tag;
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var store = new PrivateTagStore(temp.Path, lease);
            before = store.ReadSnapshot();
            tag = before.Tags[0].Id;
            Assert.Equal(version, before.FormatVersion);
            Assert.All(before.Tags, definition => Assert.Equal(PrivateTagKind.Unassigned, definition.Kind));
            Assert.Empty(before.TagsOfKind(PrivateTagKind.General));
            Assert.False(store.SetKind(tag, PrivateTagKind.Unassigned, before.Revision).Changed);
            Assert.False(store.DefineWithKind(version >= 3 ? "former name" : before.Tags[0].Name.Display, PrivateTagKind.Artist).Changed);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.GetFiles(temp.Path, "private-tags*"));

            PrivateTagCommit commit = store.SetKind(tag, PrivateTagKind.Artist, before.Revision);
            Assert.True(commit.Changed);
            Assert.Equal(5, commit.Snapshot.FormatVersion);
            Assert.Equal(before.Revision + 1, commit.Snapshot.Revision);
            Assert.Equal(original, File.ReadAllBytes(path + ".bak"));
            Assert.Equal(original, File.ReadAllBytes(backup));
        }

        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var store = new PrivateTagStore(temp.Path, lease);
            PrivateTagStoreSnapshot after = store.ReadSnapshot();
            Assert.Equal(before.Tags.Select(item => (item.Id, item.Name)), after.Tags.Select(item => (item.Id, item.Name)));
            Assert.Equal(tag, Assert.Single(after.TagsOfKind(PrivateTagKind.Artist)).Id);
            Assert.Same(after.TagsOfKind(PrivateTagKind.Artist), after.TagsOfKind(PrivateTagKind.Artist));
            Assert.Single(after.TagsOfKind(PrivateTagKind.Unassigned));
            Assert.Equal(before.ThreadAssignments.ToArray(), after.ThreadAssignments.ToArray());
            Assert.Equal(before.MediaAssignments.ToArray(), after.MediaAssignments.ToArray());
            Assert.Equal(before.LocalAssignments.ToArray(), after.LocalAssignments.ToArray());
            Assert.Equal(before.Aliases.ToArray(), after.Aliases.ToArray());
            Assert.Equal(before.Formers.ToArray(), after.Formers.ToArray());
            if (version >= 2)
            {
                var priorOccurrence = Assert.Single(before.LocalRegistry.Occurrences);
                var occurrence = Assert.Single(after.LocalRegistry.Occurrences);
                Assert.Equal(priorOccurrence.Id, occurrence.Id);
                Assert.Equal(priorOccurrence.Locator, occurrence.Locator);
                Assert.Equal(priorOccurrence.Revisions.ToArray(), occurrence.Revisions.ToArray());
            }
            if (version >= 3)
            {
                Assert.Equal(tag, after.Resolve("former name", out _)!.Id);
                Assert.Equal(tag, after.ResolveId(new(FormerAlias)));
                Assert.Equal(tag, after.ResolveId(new(FormerNameless)));
            }
            Assert.Equal(version == 4 ? new PrivateTagReviewReceipt(Owner, 1) : null, store.LastReviewReceipt());
            var parts = ProfileManifest.Inspect(lease);
            Assert.Equal(new ProfilePartFormat(5, "1.2.0", "1.2.0"), parts[PrivateTagStore.FileName]);
            Assert.Equal(version, parts[PrivateTagStore.FileName + ".bak"].Version);
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, parts, []);
            manifest.Write(temp.Path);
            Assert.Equal(5, ProfileManifest.Read(temp.Path)!.Parts[PrivateTagStore.FileName].Version);

            Assert.Equal(PrivateTagKind.Artist, store.Rename(tag, "another spelling").Snapshot.Find(tag)!.Kind);
            Assert.Equal(original, File.ReadAllBytes(backup));
            Assert.Equal(5, store.SetKind(tag, PrivateTagKind.Unassigned).Snapshot.FormatVersion);
            Assert.Empty(store.ReadSnapshot().TagsOfKind(PrivateTagKind.Artist));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedMigrationCommitsAllOrNothingAndCanBeRetriedAfterRestart(bool published)
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        string backup = Path.Combine(temp.Path, PrivateTagStore.PreKindBackupFileName);
        byte[] original = Encoding.UTF8.GetBytes(Legacy(4).ToJsonString());
        File.WriteAllBytes(path, original);
        TagId tag;
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var store = new PrivateTagStore(temp.Path, lease)
            {
                WritePhaseForTests = phase =>
                {
                    if (phase == (published ? PrivateTagWritePhase.AfterReplace : PrivateTagWritePhase.BeforeReplace))
                        throw new IOException("Simulated interruption");
                }
            };
            tag = store.ReadSnapshot().Tags[0].Id;
            Assert.Throws<IOException>(() => store.SetKind(tag, PrivateTagKind.Artist));
        }
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            var store = new PrivateTagStore(temp.Path, lease);
            Assert.Equal(original, File.ReadAllBytes(backup));
            Assert.Equal(published ? 5 : 4, store.ReadSnapshot().FormatVersion);
            if (!published)
            {
                Assert.Equal(original, File.ReadAllBytes(path));
                // A legacy mutation after an interrupted attempt must not make the retained original stale.
                store.Define("added between attempts");
                original = File.ReadAllBytes(path);
            }
            Assert.Equal(!published, store.SetKind(tag, PrivateTagKind.Artist).Changed);
            Assert.Equal(tag, Assert.Single(store.ReadSnapshot().TagsOfKind(PrivateTagKind.Artist)).Id);
            Assert.Equal(original, File.ReadAllBytes(backup));
            Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        }
    }

    [Fact]
    public void FirstParentLinkUpgradesV5WithoutLosingAnyV5Fields()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        string backup = Path.Combine(temp.Path, PrivateTagStore.PreHierarchyBackupFileName);
        File.WriteAllText(path, Legacy(4).ToJsonString());

        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        PrivateTagStoreSnapshot initial = store.ReadSnapshot();
        TagId child = initial.Tags[0].Id;
        TagId parent = initial.Tags[1].Id;
        store.SetKind(child, PrivateTagKind.Artist);
        var (kind, _) = store.CreateCustomKind("Attribution");
        store.SetKind(parent, kind);
        byte[] v5 = File.ReadAllBytes(path);
        Assert.Equal(5, store.ReadSnapshot().FormatVersion);
        Assert.Empty(store.ReadSnapshot().ParentLinks);
        Assert.Equal(v5, File.ReadAllBytes(path));
        Assert.False(File.Exists(backup));

        store.AddParent(child, parent);

        PrivateTagStoreSnapshot v6 = new PrivateTagStore(temp.Path, lease).ReadSnapshot();
        Assert.Equal(6, v6.FormatVersion);
        Assert.Equal(parent, Assert.Single(v6.ParentsOf(child)));
        Assert.Equal(child, v6.Resolve("former name", out _)!.Id);
        Assert.Equal(child, Assert.Single(v6.TagsOfKind(PrivateTagKind.Artist)).Id);
        Assert.Equal(parent, Assert.Single(v6.TagsOfKind(kind)).Id);
        JsonObject before = JsonNode.Parse(v5)!.AsObject();
        JsonObject after = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        foreach (var (name, value) in before)
            if (name is not ("Version" or "Revision")) Assert.True(JsonNode.DeepEquals(value, after[name]), name);
        Assert.Equal(new ProfilePartFormat(6, "1.2.0", "1.2.0"), ProfileManifest.Inspect(lease)[PrivateTagStore.FileName]);
        Assert.Equal(v5, File.ReadAllBytes(path + ".bak"));
        store.RemoveParent(child, parent);
        Assert.Equal(6, store.ReadSnapshot().FormatVersion);
        Assert.Equal(v5, File.ReadAllBytes(backup));
    }

    [Fact]
    public void CustomKindRenameKeepsStableIdentityAndLowerLimitDoesNotDeleteOrBlockExistingKinds()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagLimits limits = new();
        Assert.Equal((16, 1, 128), (limits.CustomKindLimit, PrivateTagLimits.MinimumCustomKindLimit, PrivateTagLimits.MaximumCustomKindLimit));
        Assert.Throws<ArgumentOutOfRangeException>(() => limits.CustomKindLimit = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => limits.CustomKindLimit = 129);
        var store = new PrivateTagStore(temp.Path, lease, limits);
        var (kind, created) = store.CreateCustomKind("Attribution");
        Assert.Equal(5, created.FormatVersion);
        var (other, _) = store.CreateCustomKind("Other kind");
        Assert.True(kind.IsCustom);
        Assert.NotEqual(other, kind);
        limits.CustomKindLimit = 1;
        Assert.Equal(PrivateTagStoreError.CustomKindLimitReached,
            Assert.Throws<PrivateTagStoreException>(() => store.CreateCustomKind("One too many")).Error);
        PrivateTagCommit tag = store.DefineWithKind("test tag", kind);
        Assert.False(store.DefineWithKind("test tag", PrivateTagKind.Artist).Changed);
        Assert.Equal(PrivateTagStoreError.UnknownKind, Assert.Throws<PrivateTagStoreException>(() =>
            store.SetKind(tag.Tag, PrivateTagKind.Custom(Guid.NewGuid()))).Error);
        Assert.Equal(PrivateTagStoreError.StaleRevision, Assert.Throws<PrivateTagStoreException>(() =>
            store.RenameCustomKind(kind, "stale", created.Revision)).Error);
        var renamed = store.RenameCustomKind(kind, "Creator roles", tag.Snapshot.Revision);
        Assert.True(renamed.Changed);
        Assert.False(store.RenameCustomKind(kind, "Creator roles").Changed);
        var readBack = new PrivateTagStore(temp.Path, lease, limits).ReadSnapshot();
        Assert.Equal([kind, other], readBack.CustomKinds.Select(item => item.Id));
        Assert.Equal("Creator roles", readBack.CustomKinds[0].Name.Display);
        Assert.Equal(tag.Tag, Assert.Single(readBack.TagsOfKind(kind)).Id);
        Assert.Empty(readBack.TagsOfKind(PrivateTagKind.Artist));
    }

    [Fact]
    public void InvalidV5KindsAreNotReinterpretedOrOverwritten()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        var store = new PrivateTagStore(temp.Path, lease);
        store.DefineWithKind("artist name", PrivateTagKind.Artist);
        JsonObject root = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        foreach (var invalidKey in new[] { "Artist", "unknown", PrivateTagKind.Custom(FormerAlias).Key })
        {
            root["Tags"]![0]!["Kind"] = invalidKey;
            byte[] bytes = Encoding.UTF8.GetBytes(root.ToJsonString());
            File.WriteAllBytes(path, bytes);
            Assert.Throws<InvalidDataException>(() => new PrivateTagStore(temp.Path, lease).ReadSnapshot());
            Assert.Throws<InvalidDataException>(() => store.Define("must not be written"));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public void KindLookupEvidenceOnTheSameVocabulary()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string path = Path.Combine(temp.Path, PrivateTagStore.FileName);
        File.WriteAllBytes(path, PrivateTagScaleDocument.Create(new(20_000, 0, 0, 0, 0)));
        var store = new PrivateTagStore(temp.Path, lease);
        // Warm the code paths on a throwaway typed snapshot before sampling a freshly parsed one.
        var standard = store.ReadSnapshot();
        var tagged = store.SetKind(standard.Tags[^1].Id, PrivateTagKind.Artist).Snapshot;
        Assert.Single(tagged.TagsOfKind(PrivateTagKind.Artist));
        var typed = store.ReadSnapshot();
        TagId target = standard.Tags[^1].Id;
        (double coldUs, long coldBytes) = Measure(() => typed.TagsOfKind(PrivateTagKind.Artist).Count, 1);
        (double warmUs, long warmBytes) = Measure(() => typed.TagsOfKind(PrivateTagKind.Artist).Count, 1024);
        (double legacyUs, long legacyBytes) = Measure(() => standard.Find(target) == null ? 0 : 1, 1024);
        (double typedUs, long typedBytes) = Measure(() => typed.Find(target) == null ? 0 : 1, 1024);
        output.WriteLine(FormattableString.Invariant(
            $"20k definitions, µs and bytes per lookup: cold kind {coldUs:F2}/{coldBytes}, warm kind {warmUs:F2}/{warmBytes}, default ID legacy {legacyUs:F2}/{legacyBytes}, default ID typed {typedUs:F2}/{typedBytes}"));
    }

    private static (double Microseconds, long Bytes) Measure(Func<int> lookup, int iterations)
    {
        int matches = 0;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) matches += lookup();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.Equal(iterations, matches);
        return (elapsed.TotalMicroseconds / iterations, bytes / iterations);
    }

    private static JsonObject Legacy(int version)
    {
        var root = JsonNode.Parse(PrivateTagScaleDocument.Create(new(2, 1, 1, 1, 1)))!.AsObject();
        root["Version"] = version;
        if (version == 1)
        {
            root.Remove("LocalOccurrences");
            root.Remove("LocalMedia");
        }
        if (version >= 3)
            root["Aliases"] = new JsonArray(
                new JsonObject { ["Name"] = "former name", ["Tag"] = PrivateTagScaleDocument.TagId(0), ["Former"] = FormerAlias.ToString("D") },
                new JsonObject { ["Name"] = null, ["Tag"] = PrivateTagScaleDocument.TagId(0), ["Former"] = FormerNameless.ToString("D") });
        if (version == 4)
        {
            root["LastReview"] = new JsonObject { ["OperationId"] = Owner.ToString("D"), ["Revision"] = 1 };
            root["Media"]![0]!["ReviewOwner"] = Owner.ToString("D");
            root["LocalMedia"]![0]!["ReviewOwner"] = Owner.ToString("D");
        }
        return root;
    }
}
