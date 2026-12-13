using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Transfer;
using Xunit.Abstractions;

namespace MeowChan.Tests.Storage;

public sealed class LegacyTrashPosixTests(ITestOutputHelper output)
{
    private const string BeforeMove = "parking-before-native-move";
    private const string AfterMove = "parking-after-native-move";
    private const string AfterDisplacement = "parking-after-durable-displacement";

    [LegacyTrashPosixFact]
    public void ParkAndRestoreMoveTheAcceptedInodeAndPreserveAnOccupiedOriginal()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease);
        LegacyTrashSnapshot approved = files.Prepare(service);

        LegacyTrashEntry parked = service.Park(approved, "owner", ["archive/media"], () => { }, admission, default);

        Assert.Equal(LegacyTrashPhase.Parked, parked.Phase);
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaPosixFile.Inspect(approved.Original).Kind);
        Assert.Equal(approved.Evidence, EvidenceAt(parked.Payload));

        LegacyTrashFileEvidence occupant = files.OccupyOriginal();
        bool authorized = false;
        Assert.Throws<LegacyTrashNameConflictException>(() => service.Restore(parked.Id, _ => authorized = true, admission, default));
        Assert.False(authorized);
        Assert.Equal(occupant, EvidenceAt(approved.Original));
        Assert.Equal(approved.Evidence, EvidenceAt(parked.Payload));

        File.Move(files.OriginalPath, files.SavedOccupantPath);
        service.Restore(parked.Id, _ => { }, admission, default);

        Assert.Empty(service.Read());
        Assert.Equal(approved.Evidence, EvidenceAt(approved.Original));
        Assert.Equal(occupant, EvidenceAt(files.At(files.SavedOccupantPath)));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaPosixFile.Inspect(parked.Payload).Kind);
    }

    [LegacyTrashPosixFact]
    public void IdenticalBytesFromAnotherInodeAreReturnedAfterTheLastSourceCheck()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease, backend: new PosixBackend(beforeRename: files.SwapOriginalForRival));
        LegacyTrashSnapshot approved = files.Prepare(service);
        LegacyTrashFileEvidence rival = EvidenceAt(files.At(files.RivalPath));
        Assert.Equal(approved.Evidence.Sha256, rival.Sha256);
        Assert.NotEqual(approved.Evidence.Identity, rival.Identity);

        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, approved, admission));

        LegacyTrashEntry conflict = Assert.Single(service.Read());
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, conflict.Phase);
        Assert.Equal(LegacyTrashRecoveryReason.MismatchReturned, conflict.RecoveryReason);
        Assert.Equal(rival.Identity, conflict.Displaced?.Identity);
        Assert.Equal(rival, EvidenceAt(approved.Original));
        Assert.Equal(approved.Evidence, EvidenceAt(files.At(files.SavedOriginalPath)));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaPosixFile.Inspect(conflict.Payload).Kind);
    }

    [LegacyTrashPosixFact]
    public void ReleasesRestoredOriginalOnlyAfterEnumeratingTheEntirePinnedStage()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease, backend: new PosixBackend(beforeRename: files.SwapOriginalForRival));
        LegacyTrashSnapshot approved = files.Prepare(service);
        LegacyTrashFileEvidence rival = EvidenceAt(files.At(files.RivalPath));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, approved, admission));
        LegacyTrashEntry returned = Assert.Single(service.Read());
        Assert.Equal(LegacyTrashRecoveryReason.MismatchReturned, returned.RecoveryReason);

        File.Move(files.OriginalPath, files.SavedOccupantPath);
        File.Move(files.SavedOriginalPath, files.OriginalPath);
        string stage = returned.Payload.AbsoluteDirectory;
        string stageToken = returned.Payload.DirectoryIdentity;
        string hidden = Path.Combine(stage, ".other-file");
        File.WriteAllBytes(hidden, MediaFiles.NewOccupant);
        Assert.False(LegacyMediaPosixFile.IsStageEmpty(stage, stageToken));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.PrepareReleaseOriginal(returned.Id, returned.RecoveryRevision, default));
        Assert.Equal(MediaFiles.NewOccupant, File.ReadAllBytes(hidden));
        Assert.True(service.ContainsOriginalPath(files.OriginalPath));
        File.Delete(hidden);
        Assert.True(LegacyMediaPosixFile.IsStageEmpty(stage, stageToken));

        LegacyTrashReleasePreview release = service.PrepareReleaseOriginal(returned.Id, returned.RecoveryRevision, default);
        service.ReleaseOriginal(release, entry => Assert.Equal(returned.OwnerRevision, entry.OwnerRevision), admission, default);
        Assert.Empty(service.Read());
        Assert.False(service.ContainsOriginalPath(files.OriginalPath));
        Assert.Equal(approved.Evidence, EvidenceAt(approved.Original));
        Assert.Equal(rival, EvidenceAt(files.At(files.SavedOccupantPath)));
        Assert.True(Directory.Exists(stage));
    }

    [LegacyTrashPosixFact]
    public void ANewOccupantBlocksCompensationAndTheExactDisplacedInodeCanBeReturnedToAnotherName()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        LegacyTrashFileEvidence rival = EvidenceAt(files.At(files.RivalPath));
        LegacyTrashFileEvidence? occupant = null;
        Guid recoveryId;
        LegacyTrashFileEvidence original;
        using (ProfileLease lease = ProfileLease.Acquire(files.Profile))
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            LegacyTrashService journal = new(lease);
            PosixBackend racingBackend = new(beforeRename: files.SwapOriginalForRival, afterDisplacement: _ =>
            {
                LegacyTrashEntry recorded = Assert.Single(journal.Read());
                Assert.Equal(LegacyTrashRecoveryReason.Displacement, recorded.RecoveryReason);
                Assert.Equal(rival.Identity, recorded.Displaced?.Identity);
                occupant = files.OccupyOriginal();
            });
            LegacyTrashService service = new(lease, backend: racingBackend);
            LegacyTrashSnapshot approved = files.Prepare(service);
            original = approved.Evidence;

            Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, approved, admission));

            LegacyTrashEntry blocked = Assert.Single(service.Read());
            Assert.Equal(LegacyTrashPhase.RecoveryRequired, blocked.Phase);
            Assert.Equal(LegacyTrashRecoveryReason.ReturnConflict, blocked.RecoveryReason);
            Assert.True(blocked.CanReturn);
            recoveryId = blocked.Id;
        }

        using ProfileLease reopened = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken recoveredAdmission = reopened.Admission.EnterStoreWriter();
        LegacyTrashService fresh = new(reopened);
        LegacyTrashEntry conflict = Assert.Single(fresh.Recover(recoveredAdmission, default));
        Assert.Equal(recoveryId, conflict.Id);
        Assert.Equal(LegacyTrashRecoveryReason.ReturnConflict, conflict.RecoveryReason);
        Assert.Equal(new LegacyTrashConflictObservation(Occupied: true, Retained: true), fresh.InspectConflict(conflict));
        File.Move(files.OriginalPath, files.SavedOccupantPath);
        Assert.Equal(new LegacyTrashConflictObservation(Occupied: false, Retained: true), fresh.InspectConflict(conflict));
        File.Move(files.SavedOccupantPath, files.OriginalPath);
        Assert.Equal(rival, EvidenceAt(conflict.Payload));
        Assert.Equal(occupant, EvidenceAt(files.At(files.OriginalPath)));
        Assert.Equal(original, EvidenceAt(files.At(files.SavedOriginalPath)));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => fresh.Purge(conflict.Id, _ => throw new InvalidOperationException(), recoveredAdmission, default));

        const string alternateName = "returned-rival.bin";
        Assert.Throws<LegacyTrashReturnNameException>(() => fresh.PrepareReturn(conflict.Id, conflict.RecoveryRevision,
            Path.GetFileName(files.OriginalPath), default));
        LegacyTrashReturnPreview preview = fresh.PrepareReturn(conflict.Id, conflict.RecoveryRevision, alternateName, default);
        Assert.Equal(rival, preview.Evidence);
        const string savedAlternateName = "saved-alternate-occupant.bin";
        File.WriteAllBytes(preview.TargetPath, MediaFiles.NewOccupant);
        LegacyTrashFileEvidence alternateOccupant = EvidenceAt(preview.Target);
        Assert.Throws<LegacyTrashNameConflictException>(() => fresh.Return(preview, _ => throw new InvalidOperationException(),
            recoveredAdmission, default));
        Assert.Equal(alternateOccupant, EvidenceAt(preview.Target));
        Assert.Equal(rival, EvidenceAt(conflict.Payload));
        string savedAlternate = Path.Combine(preview.Target.AbsoluteDirectory, savedAlternateName);
        File.Move(preview.TargetPath, savedAlternate);
        fresh.Return(preview, _ => { }, recoveredAdmission, default);

        LegacyTrashEntry returned = Assert.Single(fresh.Read());
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, returned.Phase);
        Assert.Equal(LegacyTrashRecoveryReason.Returned, returned.RecoveryReason);
        Assert.False(returned.CanReturn);
        Assert.Equal(default, fresh.InspectConflict(conflict));
        Assert.Equal(preview.TargetPath, returned.DisplacedPath);
        Assert.Equal(rival, EvidenceAt(preview.Target));
        Assert.Equal(alternateOccupant, EvidenceAt(files.At(savedAlternate)));
        Assert.Equal(occupant, EvidenceAt(files.At(files.OriginalPath)));
        Assert.Equal(original, EvidenceAt(files.At(files.SavedOriginalPath)));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaPosixFile.Inspect(conflict.Payload).Kind);
    }

    [Fact]
    public void RecursiveSourcesSeeSubtreeBindsThroughTheirOwnRoot()
    {
        if (!OperatingSystem.IsLinux()) return;
        var mounts = LegacyMediaPosixFile.ParseLinuxMountDirectories([
            "20 1 8:1 / / rw - ext4 /dev/sda1 rw",
            "21 20 8:1 /downloads/pictures /source/copies rw - ext4 /dev/sda1 rw",
            "22 20 8:2 / /other rw - ext4 /dev/sda2 rw",
            "23 20 0:4 net:[4026531992] /source/network-namespace rw - nsfs nsfs rw"
        ]);
        Assert.True(LegacyMediaPosixFile.LinuxMountSharesDirectory(mounts, "/source", "/downloads/pictures/album", recursive: true));
        Assert.False(LegacyMediaPosixFile.LinuxMountSharesDirectory(mounts, "/source", "/downloads/pictures/album", recursive: false));
        Assert.True(LegacyMediaPosixFile.LinuxMountSharesDirectory(mounts, "/source/copies", "/downloads/pictures", recursive: false));
        Assert.False(LegacyMediaPosixFile.LinuxMountSharesDirectory(mounts, "/source", "/downloads/pictures-backup", recursive: true));
        Assert.False(LegacyMediaPosixFile.LinuxMountSharesDirectory(mounts, "/source", "/other/downloads/pictures/album", recursive: true));
    }

    [Theory]
    [InlineData("41 21 8:1 / /media rw - ext4 /dev/sda1 rw", true)]
    [InlineData("41 21 8:1 /@ /media rw - btrfs /dev/sda1 rw,subvolid=256,subvol=/@", true)]
    [InlineData("41 21 8:1 /@/data /media rw - btrfs /dev/sda1 rw,subvolid=256,subvol=/@", false)]
    [InlineData("41 21 8:1 /@ /media rw - btrfs /dev/sda1 rw,subvol=/@", false)]
    [InlineData("41 21 0:44 / /temp rw - tmpfs tmpfs rw", true)]
    [InlineData("41 21 8:1 /protected/subtree /media rw - ext4 /dev/sda1 rw", false)]
    [InlineData("41 21 0:44 / /media rw - nfs4 host:/volume rw", false)]
    [InlineData("41 21 0:44 / /media rw - fuse.sshfs host:/volume rw", false)]
    [InlineData("41 21 0:44 / /media rw - overlay overlay rw", false)]
    [InlineData("41 21 8:1 / /media ro - ext4 /dev/sda1 rw", false)]
    [InlineData("41 21 8:1 / /media rw - ext4 /dev/sda1 ro", false)]
    [InlineData("42 21 8:1 / /media rw - ext4 /dev/sda1 rw", false)]
    [InlineData("41 21 8:1", false)]
    public void PurgeRequiresAKnownWritableLinuxMountRoot(string record, bool allowed)
    {
        Assert.Equal(allowed, LegacyMediaPosixFile.IsLocalLinuxPurgeMount([record], 41));
        Assert.False(LegacyMediaPosixFile.IsLocalLinuxPurgeMount([record, record], 41));
    }

    [LegacyTrashPosixFact]
    public void CancellationBeforeIntentLeavesPayloadRestorableAndAfterIntentFinishesPurge()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        using CancellationTokenSource early = new(), late = new();
        LegacyTrashService service = new(lease, backend: new PosixBackend(purgeCheckpoint: late.Cancel));
        LegacyTrashEntry parked = Park(service, files.Prepare(service), admission);

        Assert.Throws<OperationCanceledException>(() => service.Purge(parked.Id, _ => early.Cancel(), admission, early.Token));
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
        Assert.Equal(parked.Snapshot.Evidence, EvidenceAt(parked.Payload));

        service.Purge(parked.Id, _ => { }, admission, late.Token);
        Assert.True(late.IsCancellationRequested);
        Assert.Equal(LegacyTrashPhase.Purged, service.FindByOriginalPath(files.OriginalPath)?.Phase);
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaPosixFile.Inspect(parked.Payload).Kind);
    }

    [LegacyTrashPosixFact]
    public void DeletesOnlyTheJournaledPayloadAndRetainsItsTombstone()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease);
        LegacyTrashSnapshot approved = files.Prepare(service);
        LegacyTrashEntry parked = Park(service, approved, admission);

        Assert.True(service.CanPurge);
        Assert.False(LegacyTrashService.SupportsAutomaticRetention);
        service.VerifyParkedForPurge(parked, default);
        Assert.Equal(parked.Snapshot.Evidence, EvidenceAt(parked.Payload));
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
        service.Purge(parked.Id, current => Assert.Equal(parked.Id, current.Id), admission, default);

        Assert.Equal(LegacyTrashPhase.Purged, new LegacyTrashService(lease).FindByOriginalPath(files.OriginalPath)?.Phase);
        Assert.True(LegacyTrashService.ReadReservedPaths(files.Profile).Contains(files.OriginalPath));
        Assert.True(LegacyMediaPosixFile.IsStageEmpty(parked.Payload.AbsoluteDirectory, parked.StageIdentity!));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaPosixFile.Inspect(approved.Original).Kind);
        Assert.Equal(new byte[] { 1, 3, 5, 7 }, File.ReadAllBytes(files.RivalPath));
    }

    [LegacyTrashPosixFact]
    public void AGenericPosixHandleCannotDeleteAnOriginalOrPayload()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease);
        LegacyTrashSnapshot approved = files.Prepare(service);
        using (ILegacyTrashFile original = LegacyMediaPosixFile.OpenVerified(approved.Original, approved.Evidence, default)!)
            Assert.Throws<PlatformNotSupportedException>(original.Purge);
        LegacyTrashEntry parked = Park(service, approved, admission);
        using ILegacyTrashFile payload = LegacyMediaPosixFile.OpenVerified(parked.Payload, approved.Evidence, default)!;
        Assert.Throws<PlatformNotSupportedException>(payload.Purge);
        Assert.Equal(approved.Evidence, EvidenceAt(parked.Payload));
    }

    [LegacyTrashPosixFact]
    public void PurgeRefusesChangedFilesUnsafeStagesAndOccupiedNames()
    {
        foreach (string change in new[] { "identity", "hash", "stage", "sibling", "mode", "symlink", "hardlink", "occupied" })
        {
            using TempDirectory temp = new();
            MediaFiles files = new(temp.Path);
            files.Seed();
            using ProfileLease lease = ProfileLease.Acquire(files.Profile);
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            LegacyTrashService service = new(lease);
            LegacyTrashEntry parked = Park(service, files.Prepare(service), admission);
            string stage = parked.Payload.AbsoluteDirectory;
            string payload = Path.Combine(stage, parked.Payload.Name);
            string rival = files.RivalPath;
            byte[] accepted = File.ReadAllBytes(payload);
            string? spare = null;
            switch (change)
            {
                case "identity":
                    spare = payload + ".saved";
                    File.Move(payload, spare);
                    File.Copy(rival, payload);
                    break;
                case "hash":
                    File.WriteAllBytes(payload, [9, 8, 7, 6]);
                    break;
                case "stage":
                    Directory.Move(stage, stage + ".saved");
                    Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    spare = Path.Combine(stage + ".saved", "payload");
                    File.Copy(spare, payload);
                    break;
                case "sibling":
                    spare = Path.Combine(stage, "unknown");
                    File.Copy(rival, spare);
                    break;
                case "mode":
                    File.SetUnixFileMode(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute);
                    break;
                case "symlink":
                    spare = payload + ".saved";
                    File.Move(payload, spare);
                    File.CreateSymbolicLink(payload, rival);
                    break;
                case "hardlink":
                    spare = Path.Combine(temp.Path, "unrelated-link");
                    Assert.Equal(0, Link(payload, spare));
                    break;
                case "occupied":
                    files.OccupyOriginal();
                    break;
            }
            byte[] previousPayload = File.ReadAllBytes(payload);
            Exception? rejected = Record.Exception(() => service.VerifyParkedForPurge(parked, default));
            Assert.True(rejected is IOException or InvalidDataException, change);
            Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
            Exception? error = Record.Exception(() => service.Purge(parked.Id, _ => { }, admission, default));
            Assert.True(error is IOException or InvalidDataException, change);
            Assert.Equal(previousPayload, File.ReadAllBytes(payload));
            Assert.Equal(accepted, File.ReadAllBytes(rival));
            if (spare != null) Assert.Equal(accepted, File.ReadAllBytes(spare));
            if (change == "occupied") Assert.Equal(MediaFiles.NewOccupant, File.ReadAllBytes(files.OriginalPath));
            if (change == "symlink") Assert.Equal(rival, new FileInfo(payload).LinkTarget);
            Assert.NotEqual(LegacyTrashPhase.Purged, service.FindByOriginalPath(files.OriginalPath)?.Phase);
        }
    }

    [LegacyTrashPosixFact]
    public void PathsWithAnIntermediateSymlinkCannotSupplyAnOriginal()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        string alias = Path.Combine(temp.Path, "alias");
        Directory.CreateSymbolicLink(alias, files.RegisteredRoot);
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        LegacyTrashService service = new(lease);
        byte[] bytes = File.ReadAllBytes(files.OriginalPath);
        Assert.Throws<IOException>(() => service.Prepare(temp.Path, Path.Combine(alias, "thread", "original.bin"),
            Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length, default));
        Assert.Equal(bytes, File.ReadAllBytes(files.OriginalPath));
        Assert.Empty(service.Read());
    }

    [LegacyTrashPosixFact]
    public void ReplacingThePayloadWithIdenticalBytesAtTheIntentBoundaryKeepsBothObjects()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease);
        var parked = Park(service, files.Prepare(service), admission);
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        byte[] bytes = File.ReadAllBytes(payload);
        service.BeforePurgeJournalWriteForTests = phase =>
        {
            if (phase != LegacyTrashPhase.Purging) return;
            File.Move(payload, files.SavedOriginalPath);
            File.Copy(files.RivalPath, payload);
        };

        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Purge(parked.Id, _ => { }, admission, default));
        Assert.Equal(LegacyTrashPhase.Purging, Assert.Single(service.Read()).Phase);
        Assert.Equal(bytes, File.ReadAllBytes(files.SavedOriginalPath));
        Assert.Equal(bytes, File.ReadAllBytes(payload));
        Assert.Equal(bytes, File.ReadAllBytes(files.RivalPath));
    }

    [LegacyTrashPosixFact]
    public void FullJournalNeverReportsSuccessBeforeOrAfterUnlink()
    {
        foreach (bool afterUnlink in new[] { false, true })
        {
            using TempDirectory temp = new();
            MediaFiles files = new(temp.Path);
            files.Seed();
            LegacyTrashEntry parked;
            using (ProfileLease lease = ProfileLease.Acquire(files.Profile))
            using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
            {
                LegacyTrashService service = new(lease);
                parked = Park(service, files.Prepare(service), admission);
                service.BeforePurgeJournalWriteForTests = phase =>
                {
                    if (phase == (afterUnlink ? LegacyTrashPhase.Purged : LegacyTrashPhase.Purging))
                        throw new Microsoft.Data.Sqlite.SqliteException("Simulated SQLITE_FULL at the journal write.", 13, 13);
                };
                var error = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => service.Purge(parked.Id, _ => { }, admission, default));
                Assert.Equal(13, error.SqliteErrorCode);
                Assert.Equal(afterUnlink ? LegacyTrashPhase.Purging : LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
            }

            using ProfileLease reopened = ProfileLease.Acquire(files.Profile);
            using ProfileAdmissionToken recovery = reopened.Admission.EnterStoreWriter();
            var recovered = Assert.Single(new LegacyTrashService(reopened).Recover(recovery, default));
            Assert.Equal(afterUnlink ? LegacyTrashPhase.RecoveryRequired : LegacyTrashPhase.Parked, recovered.Phase);
            Assert.Equal(afterUnlink ? LegacyTrashRecoveryReason.PurgeUncertain : LegacyTrashRecoveryReason.None, recovered.RecoveryReason);
            Assert.Equal(!afterUnlink, File.Exists(Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name)));
            Assert.Equal(new byte[] { 1, 3, 5, 7 }, File.ReadAllBytes(files.RivalPath));
        }
    }

    [LegacyTrashPosixFact]
    public void ReopenedJournalReconcilesUnlinkCheckpointsWithoutReplayingDeletion()
    {
        foreach (bool afterUnlink in new[] { false, true })
        {
            using TempDirectory temp = new();
            MediaFiles files = new(temp.Path);
            files.Seed();
            LegacyTrashEntry parked;
            using (ProfileLease lease = ProfileLease.Acquire(files.Profile))
            using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
            {
                LegacyTrashService service = new(lease, backend: new PosixBackend(purgeCheckpoint: () =>
                    throw new InterruptedOperationException(), afterUnlink: afterUnlink));
                parked = Park(service, files.Prepare(service), admission);
                Assert.Throws<InterruptedOperationException>(() => service.Purge(parked.Id, _ => { }, admission, default));
                Assert.Equal(LegacyTrashPhase.Purging, Assert.Single(service.Read()).Phase);
            }
            using ProfileLease reopened = ProfileLease.Acquire(files.Profile);
            using ProfileAdmissionToken recoveredAdmission = reopened.Admission.EnterStoreWriter();
            LegacyTrashEntry recovered = Assert.Single(new LegacyTrashService(reopened).Recover(recoveredAdmission, default));
            Assert.Equal(afterUnlink ? LegacyTrashPhase.RecoveryRequired : LegacyTrashPhase.Parked, recovered.Phase);
            Assert.Equal(afterUnlink ? LegacyTrashRecoveryReason.PurgeUncertain : LegacyTrashRecoveryReason.None, recovered.RecoveryReason);
            Assert.True(LegacyTrashService.ReadReservedPaths(files.Profile).Contains(files.OriginalPath));
            Assert.Equal(!afterUnlink, File.Exists(Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name)));
            Assert.Equal(new byte[] { 1, 3, 5, 7 }, File.ReadAllBytes(files.RivalPath));
        }
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string source, [MarshalAs(UnmanagedType.LPUTF8Str)] string alias);

    [LegacyTrashPosixFact]
    public void ACompletedNativeMoveWithoutFinalJournalUpdateIsRecoveredWhenTheLeaseReopens()
    {
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        LegacyTrashFileEvidence accepted = EvidenceAt(files.At(files.OriginalPath));
        using (ProfileLease lease = ProfileLease.Acquire(files.Profile))
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            LegacyTrashService service = new(lease, backend: new PosixBackend(afterRename: result =>
            {
                Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, result.Outcome);
                throw new InterruptedOperationException();
            }));
            LegacyTrashSnapshot approved = files.Prepare(service);
            Assert.Throws<InterruptedOperationException>(() => Park(service, approved, admission));
            Assert.Equal(LegacyTrashPhase.Parking, Assert.Single(service.Read()).Phase);
        }

        AssertRecovered(temp.Path, AfterMove);
        Assert.Equal(accepted, EvidenceAt(files.At(files.OriginalPath)));
    }

    [LegacyTrashPosixCrashTheory]
    [InlineData(BeforeMove)]
    [InlineData(AfterMove)]
    [InlineData(AfterDisplacement)]
    public async Task KillingTheProcessAtAParkingCheckpointPreservesTheCorrectInodes(string checkpoint)
    {
        string child = nameof(LegacyTrashPosixTests) + "." + nameof(ChildParksUntilTheCheckpointAndWaits);
        string root = await NativeV2ImportCrashTests.KillAtCheckpointAsync(child, checkpoint, output);

        try { AssertRecovered(root, checkpoint); }
        finally { Directory.Delete(root, recursive: true); }
    }

    [CrashChildFact]
    public void ChildParksUntilTheCheckpointAndWaits()
    {
        string checkpoint = Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_CHILD")!;
        NativeV2ImportCrashTests.RecordCheckpointProgress($"Entered POSIX child for {checkpoint}.");
        using TempDirectory temp = new();
        MediaFiles files = new(temp.Path);
        files.Seed();
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashFileEvidence? rival = checkpoint == AfterDisplacement ? EvidenceAt(files.At(files.RivalPath)) : null;
        PosixBackend backend = new(
            beforeRename: () =>
            {
                NativeV2ImportCrashTests.RecordCheckpointProgress("Reached the native rename boundary.");
                if (checkpoint == BeforeMove) NativeV2ImportCrashTests.HoldAtCheckpoint(temp.Path);
                if (checkpoint == AfterDisplacement) files.SwapOriginalForRival();
            },
            afterDisplacement: observed =>
            {
                NativeV2ImportCrashTests.RecordCheckpointProgress($"Displacement journaled: {observed}");
                if (checkpoint != AfterDisplacement) return;
                LegacyTrashFileEvidence occupant = files.OccupyOriginal();
                DisplacementEvidence displaced = new(Assert.IsType<LegacyTrashFileEvidence>(rival), occupant);
                File.WriteAllText(files.DisplacementEvidencePath, JsonSerializer.Serialize(displaced));
                NativeV2ImportCrashTests.HoldAtCheckpoint(temp.Path);
            },
            afterRename: result =>
            {
                NativeV2ImportCrashTests.RecordCheckpointProgress($"Native rename completed: {result}");
                if (checkpoint != AfterMove) return;
                Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, result.Outcome);
                NativeV2ImportCrashTests.HoldAtCheckpoint(temp.Path);
            });
        LegacyTrashService service = new(lease, backend: backend);

        LegacyTrashSnapshot approved = files.Prepare(service);
        NativeV2ImportCrashTests.RecordCheckpointProgress($"Prepared {approved.OriginalPath}: {approved.Evidence}");
        Park(service, approved, admission);
        throw new InvalidOperationException("The selected POSIX parking checkpoint was not reached.");
    }

    private void AssertRecovered(string root, string checkpoint)
    {
        MediaFiles files = new(root);
        using ProfileLease lease = ProfileLease.Acquire(files.Profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease);
        var journal = service.Read();
        output.WriteLine($"{checkpoint} before recovery: {DescribeJournal(journal)}");
        LegacyTrashEntry recorded = Assert.Single(journal);
        LegacyTrashFileEvidence accepted = recorded.Snapshot.Evidence;
        var originalBefore = Observe(recorded.Snapshot.Original);
        var payloadBefore = Observe(recorded.Payload);
        IReadOnlyList<LegacyTrashEntry> recovered = service.Recover(admission, default);
        output.WriteLine($"{checkpoint} after recovery: {DescribeJournal(recovered)}");

        if (checkpoint == BeforeMove)
        {
            Assert.Equal(LegacyTrashPhase.Parking, recorded.Phase);
            Assert.Equal(new(LegacyTrashEntryKind.Regular, accepted.Identity), originalBefore);
            Assert.Equal(LegacyTrashEntryKind.Missing, payloadBefore.Kind);
            Assert.Empty(recovered);
            Assert.Equal(accepted, EvidenceAt(files.At(files.OriginalPath)));
            Assert.Equal(LegacyTrashEntryKind.Missing, Observe(recorded.Payload).Kind);
            return;
        }

        LegacyTrashEntry remaining = Assert.Single(recovered);
        if (checkpoint == AfterMove)
        {
            Assert.Equal(LegacyTrashPhase.Parking, recorded.Phase);
            Assert.Equal(LegacyTrashEntryKind.Missing, originalBefore.Kind);
            Assert.Equal(new(LegacyTrashEntryKind.Regular, accepted.Identity), payloadBefore);
            Assert.Equal(LegacyTrashPhase.Parked, remaining.Phase);
            Assert.Equal(accepted, EvidenceAt(remaining.Payload));
            Assert.Equal(LegacyTrashEntryKind.Missing, Observe(recorded.Snapshot.Original).Kind);
            service.Restore(remaining.Id, _ => { }, admission, default);
            Assert.Empty(service.Read());
            Assert.Equal(accepted, EvidenceAt(files.At(files.OriginalPath)));
            Assert.Equal(LegacyTrashEntryKind.Missing, Observe(remaining.Payload).Kind);
            return;
        }

        DisplacementEvidence expected = Assert.IsType<DisplacementEvidence>(
            JsonSerializer.Deserialize<DisplacementEvidence>(File.ReadAllText(files.DisplacementEvidencePath)));
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, recorded.Phase);
        Assert.Equal(LegacyTrashRecoveryReason.Displacement, recorded.RecoveryReason);
        Assert.Equal(new(LegacyTrashEntryKind.Regular, expected.Occupant.Identity), originalBefore);
        Assert.Equal(new(LegacyTrashEntryKind.Regular, expected.Rival.Identity), payloadBefore);
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, remaining.Phase);
        Assert.Equal(LegacyTrashRecoveryReason.Displacement, remaining.RecoveryReason);
        Assert.True(remaining.CanReturn);
        Assert.Equal(recorded.Snapshot.Original, remaining.DisplacedFrom);
        Assert.Equal(recorded.Payload, remaining.DisplacedLocation);
        LegacyTrashFileEvidence captured = EvidenceAt(remaining.Payload);
        Assert.Equal(remaining.Displaced?.Identity, captured.Identity);
        Assert.Equal(expected.Rival, captured);
        Assert.Equal(accepted.Sha256, captured.Sha256);
        Assert.NotEqual(accepted.Identity, captured.Identity);
        Assert.NotEqual(expected.Occupant.Identity, captured.Identity);
        Assert.NotEqual(expected.Occupant.Identity, accepted.Identity);
        Assert.Equal(accepted, EvidenceAt(files.At(files.SavedOriginalPath)));
        Assert.Equal(expected.Occupant, EvidenceAt(recorded.Snapshot.Original));
        Assert.Equal(MediaFiles.NewOccupant, File.ReadAllBytes(files.OriginalPath));

        LegacyTrashEntryObservation Observe(LegacyTrashLocation location)
        {
            string path = Path.Combine(location.AbsoluteDirectory, location.Name);
            output.WriteLine($"{checkpoint} inspecting {path}");
            LegacyTrashEntryObservation observation = LegacyMediaPosixFile.Inspect(location);
            output.WriteLine($"{checkpoint} {path}: {observation}");
            return observation;
        }
    }

    private static string DescribeJournal(IReadOnlyList<LegacyTrashEntry> entries) => entries.Count == 0 ? "(empty)"
        : string.Join(Environment.NewLine, entries.Select(entry => $"{entry.Id}: {entry.Phase}/{entry.RecoveryReason} "
            + $"revision={entry.RecoveryRevision} original={entry.OriginalPath} expected={entry.Snapshot.Evidence} "
            + $"displaced={entry.Displaced} from={entry.DisplacedFrom} to={entry.DisplacedLocation}"));

    private sealed record DisplacementEvidence(LegacyTrashFileEvidence Rival, LegacyTrashFileEvidence Occupant);

    private static LegacyTrashEntry Park(LegacyTrashService service, LegacyTrashSnapshot original, ProfileAdmissionToken admission)
        => service.Park(original, "owner", ["archive/media"], () => { }, admission, default);

    private static LegacyTrashFileEvidence EvidenceAt(LegacyTrashLocation location)
    {
        using ILegacyTrashFile? opened = LegacyMediaPosixFile.OpenVerified(location, null, default);
        LegacyMediaPosixFile file = Assert.IsType<LegacyMediaPosixFile>(opened);
        return file.Evidence;
    }

    private sealed class MediaFiles(string root)
    {
        private static readonly byte[] Accepted = [1, 3, 5, 7];
        internal static readonly byte[] NewOccupant = [2, 4, 6, 8, 10];
        internal string RegisteredRoot => Path.Combine(root, "legacy");
        private string OriginalDirectory => Path.Combine(RegisteredRoot, "thread");
        internal string Profile => Path.Combine(root, "profile");
        internal string OriginalPath => Path.Combine(OriginalDirectory, "original.bin");
        internal string RivalPath => Path.Combine(OriginalDirectory, "rival.bin");
        internal string SavedOriginalPath => Path.Combine(OriginalDirectory, "saved-original.bin");
        internal string SavedOccupantPath => Path.Combine(OriginalDirectory, "saved-occupant.bin");
        internal string DisplacementEvidencePath => Path.Combine(root, "displacement-evidence.json");

        internal void Seed()
        {
            Directory.CreateDirectory(Profile);
            Directory.CreateDirectory(OriginalDirectory);
            File.WriteAllBytes(OriginalPath, Accepted);
            File.WriteAllBytes(RivalPath, Accepted);
        }

        internal LegacyTrashSnapshot Prepare(LegacyTrashService service) =>
            service.Prepare(RegisteredRoot, OriginalPath, Convert.ToHexString(SHA256.HashData(Accepted)), Accepted.Length, default);

        internal LegacyTrashLocation At(string path)
        {
            string parent = Path.GetDirectoryName(path)!;
            return new(parent, LegacyMediaPosixFile.CaptureDirectoryToken(parent), Path.GetFileName(path));
        }

        internal void SwapOriginalForRival()
        {
            File.Move(OriginalPath, SavedOriginalPath);
            File.Move(RivalPath, OriginalPath);
        }

        internal LegacyTrashFileEvidence OccupyOriginal()
        {
            using (FileStream file = new(OriginalPath, FileMode.CreateNew, FileAccess.Write))
                file.Write(NewOccupant);
            return EvidenceAt(At(OriginalPath));
        }
    }

    private sealed class PosixBackend(
        Action? beforeRename = null,
        Action<LegacyTrashEntryObservation>? afterDisplacement = null,
        Action<LegacyTrashNativeResult>? afterRename = null,
        Action? purgeCheckpoint = null, bool afterUnlink = false) : ILegacyTrashBackend
    {
        public bool CanPurge => purgeCheckpoint != null;
        public void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token)
        {
            LegacyMediaPosixFile.CheckOrPurgeParked(parked, commitIntent == null ? null : () =>
            {
                commitIntent();
                if (!afterUnlink) purgeCheckpoint?.Invoke();
            }, token);
            if (commitIntent != null && afterUnlink) purgeCheckpoint?.Invoke();
        }
        public string CaptureDirectoryToken(string directory) => LegacyMediaPosixFile.CaptureDirectoryToken(directory);
        public string CreateStageDirectory(string directory, string token, string name) =>
            LegacyMediaPosixFile.CreateStageDirectory(directory, token, name);
        public bool IsStageEmpty(string directory, string token) => LegacyMediaPosixFile.IsStageEmpty(directory, token);
        public LegacyTrashEntryObservation Inspect(LegacyTrashLocation location) => LegacyMediaPosixFile.Inspect(location);
        public ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token)
        {
            ILegacyTrashFile? opened = LegacyMediaPosixFile.OpenVerified(location, expected, token);
            return opened is LegacyMediaPosixFile file ? new ObservedFile(file, beforeRename, afterDisplacement, afterRename) : opened;
        }

        private sealed class ObservedFile(LegacyMediaPosixFile file, Action? beforeRename,
            Action<LegacyTrashEntryObservation>? afterDisplacement, Action<LegacyTrashNativeResult>? afterRename) : ILegacyTrashFile
        {
            public LegacyTrashFileEvidence Evidence => file.Evidence;
            public bool CanParkUnder(string root, string rootIdentity) => file.CanParkUnder(root, rootIdentity);
            public void Purge() => file.Purge();
            public void Dispose() => file.Dispose();

            public LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
                Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token)
            {
                LegacyTrashNativeResult result = file.RenameNoReplace(target, displaced =>
                {
                    recordDisplaced(displaced);
                    afterDisplacement?.Invoke(displaced);
                }, token, beforeRename);
                afterRename?.Invoke(result);
                return result;
            }
        }
    }

    private sealed class InterruptedOperationException : Exception { }
}

public sealed class LegacyTrashPosixFactAttribute : FactAttribute
{
    public LegacyTrashPosixFactAttribute()
    {
        if (!IsSupported) Skip = "The native POSIX backend supports Linux and macOS on x64 and arm64.";
    }

    internal static bool IsSupported => (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;
}

public sealed class LegacyTrashPosixCrashTheoryAttribute : TheoryAttribute
{
    public LegacyTrashPosixCrashTheoryAttribute()
    {
        if (!LegacyTrashPosixFactAttribute.IsSupported)
            Skip = "The native POSIX backend supports Linux and macOS on x64 and arm64.";
        else if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" &&
                 Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_RUN") != "1")
            Skip = "Real SIGKILL tests run in GitHub Actions. To run locally, set MEOWCHAN_CRASH_RUN=1.";
    }
}
