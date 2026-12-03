using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaPersonHostTests
{
    [Fact]
    public void UndoInvertsOnlyTheChangedPartOfAnExactBatch() =>
        RateAndTagWindowFixture.RunMediaPage(async (_, page, host) =>
        {
            MediaPersonOccurrence[] occurrences = Occurrences(page);
            MediaPerson person = new(Guid.NewGuid(), "Alex", "Actor", ["Shared"]);
            MediaPersonSnapshot initial = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());
            MediaPersonCommit first = await host.SetMediaPersonAsync(person.PersonId, person, [occurrences[0]], true,
                initial.Revision, () => true, default);
            MediaPersonCommit added = await host.SetMediaPersonAsync(person.PersonId, null, occurrences, true,
                first.Snapshot.Revision, () => true, default);

            Assert.Single(added.Added);
            Assert.Equal(2, added.Snapshot.Assignments.Count);
            MediaPersonUndo undo = Assert.IsType<MediaPersonUndo>(MediaPersonUndo.For(added, occurrences));
            Assert.Equal(occurrences[1], Assert.Single(undo.Occurrences));

            MediaPersonCommit redundant = await host.SetMediaPersonAsync(person.PersonId, null, occurrences, true,
                added.Snapshot.Revision, () => true, default);
            Assert.False(redundant.Changed);
            Assert.Null(MediaPersonUndo.For(redundant, occurrences));
            Assert.Equal(added.Snapshot.Revision, redundant.Snapshot.Revision);

            MediaPersonCommit reverted = await host.UndoMediaPersonAsync(undo, () => true, default);
            Assert.True(reverted.Snapshot.Carries(person.PersonId, occurrences[0].Subject));
            Assert.False(reverted.Snapshot.Carries(person.PersonId, occurrences[1].Subject));
            Assert.NotNull(reverted.Snapshot.Find(person.PersonId));

            MediaPersonCommit removed = await host.SetMediaPersonAsync(person.PersonId, null, occurrences, false,
                reverted.Snapshot.Revision, () => true, default);
            Assert.Single(removed.Removed);
            MediaPersonCommit restored = await host.UndoMediaPersonAsync(MediaPersonUndo.For(removed, occurrences)!,
                () => true, default);
            Assert.True(restored.Snapshot.Carries(person.PersonId, occurrences[0].Subject));
            Assert.False(restored.Snapshot.Carries(person.PersonId, occurrences[1].Subject));
            var stale = await Assert.ThrowsAsync<PrivateTagStoreException>(() => host.UndoMediaPersonAsync(undo, () => true, default));
            Assert.Equal(PrivateTagStoreError.StaleRevision, stale.Error);
        }, duplicateBytes: true);

    [Fact]
    public void ReplacedBytesRefuseAWholeBoundBatchAndUndo() =>
        RateAndTagWindowFixture.RunMediaPage(async (_, page, host) =>
        {
            MediaPersonOccurrence[] occurrences = Occurrences(page);
            MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
            MediaPersonSnapshot initial = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());
            MediaPersonCommit assigned = await host.SetMediaPersonAsync(person.PersonId, person, occurrences, true,
                initial.Revision, () => true, default);
            var manifest = await host.OpenMediaManifestAsync(occurrences[1].Directory!, default);
            string file = manifest.FindById(occurrences[1].AssetId!)!.Path;
            byte[] replacement = await File.ReadAllBytesAsync(file);
            replacement[0] ^= 0xff;
            await File.WriteAllBytesAsync(file, replacement);

            MediaPerson second = new(Guid.NewGuid(), "Sam", null, []);
            var refusedBatch = await Assert.ThrowsAsync<PrivateTagStoreException>(() =>
                host.SetMediaPersonAsync(second.PersonId, second, occurrences, true, assigned.Snapshot.Revision, () => true, default));
            var refusedUndo = await Assert.ThrowsAsync<PrivateTagStoreException>(() =>
                host.UndoMediaPersonAsync(MediaPersonUndo.For(assigned, occurrences)!, () => true, default));
            Assert.Equal(PrivateTagStoreError.TargetUnavailable, refusedBatch.Error);
            Assert.Equal(PrivateTagStoreError.TargetUnavailable, refusedUndo.Error);

            MediaPersonSnapshot unchanged = Assert.IsType<MediaPersonSnapshot>(host.GetMediaPersonSnapshot());
            Assert.Equal(assigned.Snapshot.Revision, unchanged.Revision);
            Assert.Null(unchanged.Find(second.PersonId));
            Assert.Equal(2, unchanged.Assignments.Count);
        }, duplicateBytes: true);

    [Fact]
    public void UndoOfHistoricalRemovalRequiresFreshProofForItsExactRevision()
    {
        AttachmentRevisionReference present = new(new("4chan", "g", "123"), "124", 0, "att-v2:" + new string('a', 64));
        string previous = "att-v2:" + new string('b', 64);
        string digest = new('c', 64);
        Assert.True(PrivateMediaTagTarget.TryCreate(present, "media-1", "original", TransferMediaRole.Original,
            digest, out PrivateMediaTagTarget? target, out _));
        var handover = new MediaTagKeyHandover(previous, present, digest) { MediaId = "media-1", Variant = "original" };
        PrivateMediaTagTarget historical = Assert.IsType<PrivateMediaTagTarget>(handover.PredecessorOf(target!));
        MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
        MediaPersonSnapshot snapshot = new(7, [person], [], LocalMediaRegistry.Empty);
        MediaPersonCommit commit = new(snapshot, [], [new(person.PersonId, historical, null)], true) { Handovers = [handover] };
        MediaPersonOccurrence occurrence = new(new MediaTagSubject.Bound(target!), "manifest-directory", "asset");
        MediaPersonUndo undo = Assert.IsType<MediaPersonUndo>(MediaPersonUndo.For(commit, [occurrence]));

        Assert.Equal(occurrence, Assert.Single(undo.Occurrences));
        Assert.False(undo.CoversDelta([]));
        Assert.False(undo.CoversDelta([handover with { FromRevisionKey = "att-v2:" + new string('d', 64) }]));
        Assert.True(undo.CoversDelta([handover]));
    }

    private static MediaPersonOccurrence[] Occurrences(MediaPage page)
    {
        MediaLibraryTile tile = Assert.Single(page.Tiles);
        Assert.Equal(2, tile.Occurrences.Count);
        return tile.Occurrences.Select(entry => new MediaPersonOccurrence(
            Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(entry)), entry.Directory, entry.AssetId)).ToArray();
    }
}
