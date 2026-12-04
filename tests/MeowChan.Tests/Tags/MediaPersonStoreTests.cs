using System.Text;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Tests.Tags;

public sealed class MediaPersonStoreTests
{
    private static readonly Guid Alex = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private const string Fixture = """
        {
          "Version":1,"Revision":7,
          "Persons":[
            {"PersonId":"00000000-0000-0000-0000-000000000001","DisplayName":"Alex","Qualifier":"A","Aliases":["Lex"]},
            {"PersonId":"00000000-0000-0000-0000-000000000002","DisplayName":"Alex","Qualifier":"B","Aliases":["Lex"]}
          ],
          "Assignments":[
            {"PersonId":"00000000-0000-0000-0000-000000000001","Role":"performer","Origin":"manual","Target":{
              "Kind":"bound","Source":"source","Board":"board","Thread":"42","Post":"43","Position":0,
              "RevisionKey":"att-v2:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
              "MediaId":"image","Variant":"original","Role":"original","Sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}},
            {"PersonId":"00000000-0000-0000-0000-000000000002","Role":"performer","Origin":"manual","Target":{
              "Kind":"local","Occurrence":"00000000-0000-0000-0000-000000000003","Revision":"00000000-0000-0000-0000-000000000004"}}
          ],
          "LocalOccurrences":[{"Id":"00000000-0000-0000-0000-000000000003","Source":"source","Board":"board","Thread":"42",
            "Directory":"media","RequestedFile":"loose.jpg","Revisions":[{"Id":"00000000-0000-0000-0000-000000000004",
            "AssetId":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","Length":3,
            "Sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"}]}]
        }
        """;

    private static MediaTagSubject.Local Loose(string slot = "loose.jpg")
    {
        Assert.True(LocalMediaObservation.TryCreate(new("source","board","42"), "media", slot, new string('c', 64), 3,
            new string('d', 64), out var observation));
        return new(observation!, null);
    }

    [Fact]
    public void MissingFileAndAtomicMixedBatchRoundTrip()
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var store = new MediaPersonStore(temp.Path, lease);
        Assert.Equal(0, store.ReadSnapshot().Revision);
        Assert.False(File.Exists(Path.Combine(temp.Path, MediaPersonStore.FileName)));
        var fixture = MediaPersonStore.ParseDocumentBytes(Encoding.UTF8.GetBytes(Fixture));
        MediaTagSubject.Bound bound = new(fixture.Assignments.Single(a => a.Bound != null).Bound!);
        var loose = Loose();
        using var admission = lease.Admission.EnterStoreWriter();
        var commit = store.SetAdmitted(Alex, new(Alex, " Alex ", null, ["Lex","lex"]), [bound, loose, loose], true, 0, admission);
        Assert.Equal(2, commit.Added.Count);
        var reopened = new MediaPersonStore(temp.Path, lease).ReadSnapshot();
        Assert.Equal(1, reopened.Revision);
        Assert.True(reopened.Carries(Alex, loose));
        Assert.True(reopened.Carries(Alex, bound));
        Assert.Equal("Alex", reopened.Find(Alex)!.DisplayName);
        Assert.Equal("Lex", Assert.Single(reopened.Find(Alex)!.Aliases));
        Assert.False(store.SetAdmitted(Alex, null, [loose, bound], true, 1, admission).Changed);
        Assert.Equal(PrivateTagStoreError.StaleRevision,
            Assert.Throws<PrivateTagStoreException>(() => store.SetAdmitted(Alex, null, [bound], false, 0, admission)).Error);
        var undo = store.UndoAdmitted(commit, admission);
        Assert.Empty(undo.Snapshot.Assignments);
        Assert.Single(undo.Snapshot.Persons);
    }

    private static MediaTagSubject.Bound BoundAt(string post)
    {
        var fixture = MediaPersonStore.ParseDocumentBytes(Encoding.UTF8.GetBytes(Fixture));
        var target = fixture.Assignments.Single(a => a.Bound != null).Bound!;
        Assert.True(PrivateMediaTagTarget.TryCreate(target.Reference with { PostId = post }, target.MediaId,
            target.Variant, target.Role, target.Sha256, out var bound, out _));
        return new(bound!);
    }

    [Fact]
    public async Task ConcurrentMixedCreatesPublishOneCompleteBatchAtCapturedRevision()
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var firstStore = new MediaPersonStore(temp.Path, lease);
        var secondStore = new MediaPersonStore(temp.Path, lease);
        long revision = firstStore.ReadSnapshot().Revision;
        Guid other = Guid.NewGuid();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<MediaPersonCommit?> Attempt(MediaPersonStore store, Guid id, string post, string slot)
        {
            using var admission = lease.Admission.EnterStoreWriter();
            MediaTagSubject[] subjects = [BoundAt(post), Loose(slot)];
            await start.Task.ConfigureAwait(false);
            try { return store.SetAdmitted(id, new(id, "Alex", slot, []), subjects, true, revision, admission); }
            catch (PrivateTagStoreException e) when (e.Error == PrivateTagStoreError.StaleRevision) { return null; }
        }

        // Both admitted calls are suspended at the same gate before either can write.
        var first = Attempt(firstStore, Alex, "100", "first.jpg");
        var second = Attempt(secondStore, other, "200", "second.jpg");
        start.SetResult();
        var results = await Task.WhenAll(first, second);
        var winner = Assert.Single(results.OfType<MediaPersonCommit>());
        Assert.Single(results.Where(result => result == null));
        var winnerPerson = Assert.Single(winner.Snapshot.Persons);
        bool firstWon = winnerPerson.PersonId == Alex;
        var persisted = new MediaPersonStore(temp.Path, lease).ReadSnapshot();
        Assert.Equal(revision + 1, persisted.Revision);
        Assert.True(Assert.Single(persisted.Persons).SameFields(winnerPerson));
        Assert.Null(persisted.Find(firstWon ? other : Alex));
        Assert.Equal(2, winner.Added.Count);
        Assert.True(winner.Added.ToHashSet().SetEquals(persisted.Assignments));
        Assert.True(persisted.Carries(winnerPerson.PersonId, BoundAt(firstWon ? "100" : "200")));
        var local = Loose(firstWon ? "first.jpg" : "second.jpg");
        Assert.True(persisted.Carries(winnerPerson.PersonId, local));
        var occurrence = Assert.Single(persisted.LocalRegistry.Occurrences);
        Assert.Equal(local.Observation.Locator, occurrence.Locator);
        var expected = Assert.Single(winner.Snapshot.LocalRegistry.Occurrences);
        Assert.Equal(expected.Id, occurrence.Id);
        Assert.Equal(Assert.Single(expected.Revisions), Assert.Single(occurrence.Revisions));
    }

    [Fact]
    public void PreCancelledMixedCreatePublishesNothing()
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var store = new MediaPersonStore(temp.Path, lease);
        using var admission = lease.Admission.EnterStoreWriter();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => store.SetAdmitted(Alex, new(Alex, "Alex", null, []),
            [BoundAt("100"), Loose()], true, 0, admission, cancellation.Token));
        var snapshot = new MediaPersonStore(temp.Path, lease).ReadSnapshot();
        Assert.Equal(0, snapshot.Revision);
        Assert.Empty(snapshot.Persons);
        Assert.Empty(snapshot.Assignments);
        Assert.Empty(snapshot.LocalRegistry.Occurrences);
        string path = Path.Combine(temp.Path, MediaPersonStore.FileName);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void AmbiguousAliasesPartialCoverageDeltaAndRename()
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        File.WriteAllText(Path.Combine(temp.Path, MediaPersonStore.FileName), Fixture);
        var store = new MediaPersonStore(temp.Path, lease);
        var initial = store.ReadSnapshot();
        Assert.Equal(2, initial.Resolve("lex").Count);
        Assert.Equal(2, initial.Resolve(" alex ").Count);
        var bound = new MediaTagSubject.Bound(initial.Assignments.Single(a => a.Bound != null).Bound!);
        using var admission = lease.Admission.EnterStoreWriter();
        var commit = store.SetAdmitted(Alex, null, [bound, Loose()], true, 7, admission);
        Assert.Single(commit.Added);
        var undone = store.UndoAdmitted(commit, admission).Snapshot;
        Assert.True(undone.Carries(Alex, bound));
        Assert.False(undone.Carries(Alex, Loose()));
        var rename = store.UpdateAdmitted(undone.Find(Alex)! with { DisplayName = "Kit" }, undone.Revision, admission);
        Assert.True(rename.Snapshot.Carries(Alex, bound));
        Assert.Equal(Alex, Assert.Single(rename.Snapshot.Resolve("Kit")).PersonId);
    }

    [Theory]
    [InlineData("Alex (Photo)")]
    [InlineData("alex (photo)")]
    public void SharedAliasDisambiguatesIdenticalFormattedLabels(string literalName)
    {
        MediaPerson qualified = new(Alex, "Alex", "Photo", ["Lex"]);
        MediaPerson literal = new(Guid.NewGuid(), literalName, null, ["Lex"]);
        MediaPerson distinct = new(Guid.NewGuid(), "Alex", "Video", []);
        MediaPersonSnapshot snapshot = new(0, [qualified, literal, distinct], [], LocalMediaRegistry.Empty);

        IReadOnlyList<MediaPerson> matches = snapshot.Resolve("lex");
        Assert.Equal(2, matches.Count);
        Assert.Contains(qualified, matches);
        Assert.Contains(literal, matches);
        Assert.Equal($"Alex (Photo) [{qualified.PersonId:D}]", snapshot.Label(qualified));
        Assert.Equal($"{literalName} [{literal.PersonId:D}]", snapshot.Label(literal));
        Assert.Equal("Alex (Video)", snapshot.Label(distinct));
    }

    [Theory]
    [InlineData("unknown-version")]
    [InlineData("bad-reference")]
    [InlineData("duplicate-field")]
    [InlineData("unknown-field")]
    [InlineData("truncated")]
    public void UnavailableCatalogIsPreserved(string corruption)
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var path = Path.Combine(temp.Path, MediaPersonStore.FileName);
        string broken = corruption switch
        {
            "unknown-field" => Fixture.Replace("\"Kind\":\"local\"", "\"Extra\":0,\"Kind\":\"local\""),
            "unknown-version" => Fixture.Replace("\"Version\":1", "\"Version\":9"),
            "duplicate-field" => Fixture.Replace("\"Revision\":7", "\"Revision\":6,\"Revision\":7"),
            "bad-reference" => Fixture.Replace("\"Occurrence\":\"00000000-0000-0000-0000-000000000003", "\"Occurrence\":\"00000000-0000-0000-0000-000000000005"),
            _ => Fixture[..^1]
        };
        File.WriteAllText(path, broken);
        var store = new MediaPersonStore(temp.Path, lease);
        Assert.Throws<InvalidDataException>(() => store.ReadSnapshot());
        using var admission = lease.Admission.EnterStoreWriter();
        Assert.Throws<InvalidDataException>(() => store.SetAdmitted(Alex, null, [Loose()], true, 7, admission));
        Assert.Equal(broken, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void CreatingPersonRequiresAnAddedRelationship(bool assigned, bool includeSubject)
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var store = new MediaPersonStore(temp.Path, lease);
        using var admission = lease.Admission.EnterStoreWriter();
        MediaTagSubject[] subjects = includeSubject ? [Loose()] : [];
        var failure = Assert.Throws<PrivateTagStoreException>(() =>
            store.SetAdmitted(Alex, new(Alex, "Alex", null, []), subjects, assigned, 0, admission));
        Assert.Equal(PrivateTagStoreError.InvalidTarget, failure.Error);
        var snapshot = store.ReadSnapshot();
        Assert.Equal(0, snapshot.Revision);
        Assert.Empty(snapshot.Persons);
        Assert.Empty(snapshot.LocalRegistry.Occurrences);
        Assert.False(File.Exists(Path.Combine(temp.Path, MediaPersonStore.FileName)));
    }

    [Fact]
    public void UnsupportedBackupSurvivesAttemptedRotationAndMissingPrimary()
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var store = new MediaPersonStore(temp.Path, lease);
        string path = Path.Combine(temp.Path, MediaPersonStore.FileName);
        string future = Fixture.Replace("\"Version\":1", "\"Version\":2");
        File.WriteAllText(path, Fixture);
        File.WriteAllText(path + ".bak", future);
        using var admission = lease.Admission.EnterStoreWriter();
        Assert.Throws<InvalidDataException>(() => store.SetAdmitted(Alex, null, [Loose()], true, 7, admission));
        Assert.Equal(Fixture, File.ReadAllText(path));
        Assert.Equal(future, File.ReadAllText(path + ".bak"));
        File.Delete(path);
        Assert.Throws<InvalidDataException>(() => store.ReadSnapshot());
        Assert.False(File.Exists(path));
        Assert.Equal(future, File.ReadAllText(path + ".bak"));
    }

    [Fact]
    public void RejectedLastSubjectPreservesPrimaryAndSkipsRegistration()
    {
        using TempDirectory temp = new();
        using var lease = ProfileLease.Acquire(temp.Path);
        var path = Path.Combine(temp.Path, MediaPersonStore.FileName);
        File.WriteAllText(path, Fixture);
        var store = new MediaPersonStore(temp.Path, lease);
        using var admission = lease.Admission.EnterStoreWriter();
        var stale = Loose() with { Expected = new(new(Guid.NewGuid()), new(Guid.NewGuid())) };
        Assert.Throws<PrivateTagStoreException>(() => store.SetAdmitted(Alex, null, [Loose("new.jpg"), stale], true, 7, admission));
        Assert.Equal(Fixture, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
    }
}
