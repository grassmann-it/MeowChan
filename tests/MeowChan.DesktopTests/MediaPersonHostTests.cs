using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovalAndUndoUseProofsFromTheOtherAuthoritativeManifest(bool registered) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using TempDirectory temp = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            string profile = Path.Combine(temp.Path, "profile");
            string root = Path.Combine(temp.Path, "downloads");
            string first = Path.Combine(root, "first");
            ResourceId resource = media.Binding!.Reference.Resource;
            string second = registered ? Path.Combine(root, "second")
                : StorageLayout.GetThreadDirectory(root, resource.Source, resource.Board, resource.Thread!);
            string missing = second + ".missing";
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            foreach (string file in Directory.GetFiles(media.Directory))
            {
                File.Copy(file, Path.Combine(first, Path.GetFileName(file)));
                File.Copy(file, Path.Combine(second, Path.GetFileName(file)));
            }
            MediaAttachmentBinding current = media.Binding!;
            MediaProviderMetadata oldProvider = current.Provider with { ExpectedMd5 = null };
            AttachmentRevisionReference reference = current.Reference;
            AttachmentRevisionReference oldReference = reference with
            {
                RevisionKey = MediaRevisionKeys.CreateAttachmentKey(reference.Resource, reference.PostId, reference.Position, oldProvider)
            };
            MediaAttachmentBinding historical = current with
            {
                Reference = oldReference,
                AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(reference.Resource, oldProvider),
                Provider = oldProvider
            };
            string secondDocument = Path.Combine(second, ".meowchan-manifest.json");
            JsonNode document = JsonNode.Parse(await File.ReadAllTextAsync(secondDocument))!;
            document["AttachmentBindings"]![oldReference.RevisionKey] = JsonSerializer.SerializeToNode(historical);
            await File.WriteAllTextAsync(secondDocument, document.ToJsonString());

            new Config { DownloadPath = root, FirstRunSetupVersion = 1, DownloadsPaused = true }.SaveConfig(profile);
            MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
            MediaPerson other = new(Guid.NewGuid(), "Sam", null, []);
            MediaTagSubject.Bound currentSubject = SubjectOf(current);
            MediaTagSubject.Bound oldSubject = SubjectOf(historical);
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            {
                ArchivedThreadView view = RateAndTagWindowFixture.View(media);
                await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
                    await catalog.CaptureAsync(new(reference.Resource, view.Summary.Url, view.Summary.Title,
                        ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, first, view.GetPosts()));
                if (registered)
                {
                    using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite);
                    using SqliteTransaction transaction = connection.BeginTransaction();
                    ArchiveSql.RegisterMediaDirectory(connection, transaction, reference.Resource, second);
                    transaction.Commit();
                }
                using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
                MediaPersonStore store = new(profile, lease);
                store.SetAdmitted(person.PersonId, person, [currentSubject, oldSubject], true, 0, admission);
            }

            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            await host.MediaTagReconcileForTests;
            MediaPersonOccurrence selected = new(currentSubject, first, media.Asset.AssetId);
            MediaPersonSnapshot before = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());
            Directory.Move(second, missing);
            var unproven = await Assert.ThrowsAsync<PrivateTagStoreException>(() =>
                host.SetMediaPersonAsync(person.PersonId, null, [selected], false, before.Revision, () => true, default));
            Assert.Equal(PrivateTagStoreError.TargetUnavailable, unproven.Error);
            MediaPersonCommit otherAssigned = await host.SetMediaPersonAsync(other.PersonId, other, [selected], true,
                before.Revision, () => true, default);
            MediaPersonCommit otherRemoved = await host.SetMediaPersonAsync(other.PersonId, null, [selected], false,
                otherAssigned.Snapshot.Revision, () => true, default);
            Assert.Single(otherRemoved.Removed);
            Directory.Move(missing, second);

            MediaPersonCommit removed = await host.SetMediaPersonAsync(person.PersonId, null, [selected], false,
                otherRemoved.Snapshot.Revision, () => true, default);
            Assert.True(removed.Removed.Select(item => item.Bound).ToHashSet().SetEquals([oldSubject.Target, currentSubject.Target]));
            await host.ReconcileMediaTagKeysAsync(default);
            Assert.Empty(host.GetPublishedMediaPersonSnapshot()!.Assignments);
            MediaPersonUndo undo = Assert.IsType<MediaPersonUndo>(MediaPersonUndo.For(removed, [selected]));

            string copy = Path.Combine(second, media.Asset.RequestedFileName);
            byte[] intact = await File.ReadAllBytesAsync(copy);
            byte[] replacement = intact.ToArray();
            replacement[0] ^= 0xff;
            await File.WriteAllBytesAsync(copy, replacement);
            var changed = await Assert.ThrowsAsync<PrivateTagStoreException>(() => host.UndoMediaPersonAsync(undo, () => true, default));
            Assert.Equal(PrivateTagStoreError.TargetUnavailable, changed.Error);
            Assert.Empty(host.GetPublishedMediaPersonSnapshot()!.Assignments);
            await File.WriteAllBytesAsync(copy, intact);

            MediaPersonCommit restored = await host.UndoMediaPersonAsync(undo, () => true, default);
            Assert.True(restored.Snapshot.Carries(person.PersonId, currentSubject));
            Assert.True(restored.Snapshot.Carries(person.PersonId, oldSubject));
            Assert.False(restored.Snapshot.Carries(other.PersonId, currentSubject));
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovalKeepsAProvenDifferentProviderUrlWhenTheConventionalManifestIsMissing(bool extended) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using TempDirectory profile = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, extended: extended);
            string root = Path.Combine(profile.Path, "downloads");
            MediaAttachmentBinding current = media.Binding!;
            AttachmentRevisionReference reference = current.Reference;
            MediaProviderMetadata oldProvider = current.Provider with { Url = "https://older.fixture.invalid/a.png" };
            AttachmentRevisionReference oldReference = reference with
            {
                RevisionKey = MediaRevisionKeys.CreateAttachmentKey(reference.Resource, reference.PostId, reference.Position, oldProvider)
            };
            MediaAttachmentBinding historical = current with
            {
                Reference = oldReference,
                AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(reference.Resource, oldProvider),
                Provider = oldProvider
            };
            string manifest = Path.Combine(media.Directory, ".meowchan-manifest.json");
            JsonNode document = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!;
            document["AttachmentBindings"]![oldReference.RevisionKey] = JsonSerializer.SerializeToNode(historical);
            await File.WriteAllTextAsync(manifest, document.ToJsonString());

            new Config { DownloadPath = root, FirstRunSetupVersion = 1, DownloadsPaused = true }.SaveConfig(profile.Path);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(media));
            MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
            MediaTagSubject.Bound currentSubject = SubjectOf(current);
            MediaTagSubject.Bound oldSubject = SubjectOf(historical);
            Assert.Equal(currentSubject.Target.Identity, oldSubject.Target.Identity);
            Assert.StartsWith(extended ? "att-v2:" : "att-v1:", oldReference.RevisionKey, StringComparison.Ordinal);

            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            {
                using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
                new MediaPersonStore(profile.Path, lease).SetAdmitted(person.PersonId, person,
                    [currentSubject, oldSubject], true, 0, admission);
            }

            await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
            await host.StartAsync();
            await host.MediaTagReconcileForTests;
            MediaPersonSnapshot before = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());
            string conventional = StorageLayout.GetThreadDirectory(root, reference.Resource.Source, reference.Resource.Board, reference.Resource.Thread!);
            Assert.False(Directory.Exists(conventional));
            MediaPersonOccurrence selected = new(currentSubject, media.Directory, media.Asset.AssetId);
            MediaPersonCommit removed = await host.SetMediaPersonAsync(person.PersonId, null, [selected], false,
                before.Revision, () => true, default);

            Assert.Equal(currentSubject.Target, Assert.Single(removed.Removed).Bound);
            Assert.True(removed.Snapshot.Carries(person.PersonId, oldSubject));
            Assert.False(removed.Snapshot.Carries(person.PersonId, currentSubject));
            await host.ReconcileMediaTagKeysAsync(default);
            Assert.Equal(oldSubject.Target, Assert.Single(host.GetPublishedMediaPersonSnapshot()!.Assignments).Bound);
        });

    private static MediaTagSubject.Bound SubjectOf(MediaAttachmentBinding binding)
    {
        Assert.True(PrivateMediaTagTarget.TryCreate(binding.Reference, binding.Provider.MediaId, binding.Provider.Variant,
            TransferMediaRole.Original, binding.Actual.Sha256, out PrivateMediaTagTarget? target, out _));
        return new(target!);
    }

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
