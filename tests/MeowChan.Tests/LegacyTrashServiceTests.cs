using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Testing;

namespace MeowChan.Tests;

public sealed class LegacyTrashServiceTests
{
    [Fact]
    public void DirectoryMutationPreventsNewParkAndDoesNotReserveOtherDirectories()
        => WithFixture((service, backend, admission, lease) =>
        {
            var approved = Prepare(service, backend);
            string affected = approved.Original.AbsoluteDirectory;
            string unaffected = Path.Combine(backend.Root, "another-thread");
            using (LegacyTrashStore.ReserveDirectories(lease, [affected]))
            {
                var busy = Assert.Throws<LegacyTrashDirectoryReservedException>(() => Park(service, approved, admission));
                Assert.False(busy.IsLegacyReservation);
                Assert.Equal(0, backend.MoveCalls);
                using var independent = LegacyTrashStore.ReserveDirectories(lease, [unaffected]);
                Assert.Empty(service.Read());
            }
            Park(service, approved, admission);
            var reserved = Assert.Throws<LegacyTrashDirectoryReservedException>(() => LegacyTrashStore.ReserveDirectories(lease, [affected]));
            Assert.True(reserved.IsLegacyReservation);
            Assert.Equal(affected, reserved.Directory);
            using var after = LegacyTrashStore.ReserveDirectories(lease, [unaffected]);
        });

    [Fact]
    public void ReplacingConfirmedObjectWithIdenticalBytesDoesNotAuthorizeItsMove() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashSnapshot approved = Prepare(service, backend);
        backend.Set(backend.OriginalPath, Replacement);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, approved, admission));
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath));
        Assert.Equal(0, backend.MoveCalls);
        Assert.Empty(service.Read());
    });

    [Fact]
    public void CancellationAfterParkingIntentStillParksTheOriginal() => WithFixture((service, backend, admission) =>
    {
        using CancellationTokenSource cancellation = new();
        backend.BeforeRename = () =>
        {
            Assert.Equal(LegacyTrashPhase.Parking, Assert.Single(service.Read()).Phase);
            cancellation.Cancel();
        };

        LegacyTrashEntry parked = service.Park(Prepare(service, backend), "archive owner revision", ["attachment"],
            () => { }, admission, cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
        Assert.Null(backend.Get(backend.OriginalPath));
        Assert.Equal(Original, backend.Get(Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name)));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InterruptedParkingReconcilesWithoutAnotherMove(bool moved, bool sourceReoccupied) => WithFixture((service, backend, admission) =>
    {
        LegacyTrashSnapshot approved = Prepare(service, backend);
        backend.RenameBehavior = moved ? RenameBehavior.InterruptAfterMove : RenameBehavior.InterruptBeforeMove;
        Assert.Throws<IOException>(() => Park(service, approved, admission));
        Assert.Equal(LegacyTrashPhase.Parking, Assert.Single(service.Read()).Phase);
        if (sourceReoccupied) backend.Set(backend.OriginalPath, OtherOccupant);

        IReadOnlyList<LegacyTrashEntry> recovered = service.Recover(admission, default);
        if (moved) Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(recovered).Phase);
        else Assert.Empty(recovered);
        if (sourceReoccupied) Assert.Equal(OtherOccupant, backend.Get(backend.OriginalPath));
        Assert.Equal(1, backend.MoveCalls);
    });

    [Fact]
    public void InterruptedStageCreationCanReleaseOnlyTheStillExactOriginal() => WithFixture((service, backend, admission) =>
    {
        backend.InterruptAfterStageCreation = true;
        Assert.Throws<IOException>(() => Park(service, Prepare(service, backend), admission));
        LegacyTrashEntry row = Assert.Single(service.Recover(admission, default));
        Assert.Equal(LegacyTrashPhase.Preparing, row.Phase);
        Assert.True(row.CanReleaseOriginal);
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));
        string stage = Path.Combine(row.Snapshot.Root, row.StageName);
        string unknown = Path.Combine(stage, "unknown.bin");
        backend.Set(unknown, OtherOccupant);

        LegacyTrashReleasePreview preview = service.PrepareReleaseOriginal(row.Id, row.RecoveryRevision, default);
        Assert.Null(preview.StageIdentity);
        backend.Set(backend.OriginalPath, Replacement);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.ReleaseOriginal(preview, _ => { }, admission, default));
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath));
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));

        backend.Set(backend.OriginalPath, Original);
        service.ReleaseOriginal(preview, current => Assert.Equal(row.Id, current.Id), admission, default);
        Assert.False(service.ContainsOriginalPath(backend.OriginalPath));
        Assert.Empty(service.Read());
        Assert.Equal(Original, backend.Get(backend.OriginalPath));
        Assert.Equal(OtherOccupant, backend.Get(unknown));
        Assert.Equal(row.StageName, backend.CaptureDirectoryToken(stage));
        Assert.Equal(0, backend.MoveCalls);
        Assert.Equal(0, backend.PurgeCalls);
    });

    [Fact]
    public void AmbiguousDisplacedFilePersistsRecoveryAndCannotBePurged() => WithFixture((service, backend, admission) =>
    {
        backend.RenameBehavior = RenameBehavior.Displace;
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, Prepare(service, backend), admission));
        LegacyTrashEntry row = Assert.Single(service.Recover(admission, default));
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, row.Phase);
        Assert.Equal(LegacyTrashRecoveryReason.ReturnConflict, row.RecoveryReason);
        Assert.Equal(Replacement.Identity, row.Displaced?.Identity);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Purge(row.Id, _ => { }, admission, default));
        Assert.Equal(0, backend.PurgeCalls);
        Assert.Equal(OtherOccupant, backend.Get(backend.OriginalPath));
        Assert.Equal(Replacement, backend.Get(Path.Combine(row.Payload.AbsoluteDirectory, row.Payload.Name)));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ShowsTheActualReturnedNameEvenIfCompensationInterruptedBeforeJournalUpdate(bool interrupted, bool targetReoccupied)
        => WithFixture((service, backend, admission) =>
    {
        backend.RenameBehavior = interrupted ? RenameBehavior.CompensateThenInterrupt : RenameBehavior.Compensate;
        LegacyTrashSnapshot approved = Prepare(service, backend);
        if (interrupted) Assert.Throws<IOException>(() => Park(service, approved, admission));
        else Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, approved, admission));
        LegacyTrashEntry pending = Assert.Single(service.Read());
        Assert.Equal(interrupted ? LegacyTrashRecoveryReason.Displacement : LegacyTrashRecoveryReason.MismatchReturned, pending.RecoveryReason);
        string payload = Path.Combine(pending.Payload.AbsoluteDirectory, pending.Payload.Name);
        if (targetReoccupied) backend.Set(payload, OtherOccupant);

        LegacyTrashEntry returned = Assert.Single(service.Recover(admission, default));
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, returned.Phase);
        Assert.Equal(LegacyTrashRecoveryReason.MismatchReturned, returned.RecoveryReason);
        Assert.False(returned.CanReturn);
        Assert.Equal(backend.OriginalPath, returned.DisplacedPath);
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath));
        Assert.Equal(targetReoccupied ? OtherOccupant : null, backend.Get(payload));
        Assert.Equal(1, backend.MoveCalls);
        Assert.Equal(0, backend.PurgeCalls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompensationCannotBeInferredWhenPayloadIsStillLinkedOrItsIdentityIsUnknown(bool unknown)
        => WithFixture((service, backend, admission) =>
    {
        backend.RenameBehavior = RenameBehavior.CompensateThenInterrupt;
        Assert.Throws<IOException>(() => Park(service, Prepare(service, backend), admission));
        LegacyTrashEntry pending = Assert.Single(service.Read());
        string payload = Path.Combine(pending.Payload.AbsoluteDirectory, pending.Payload.Name);
        backend.Set(payload, Replacement);
        if (unknown) backend.UnknownIdentityPath = payload;

        LegacyTrashEntry retained = Assert.Single(service.Recover(admission, default));
        Assert.Equal(LegacyTrashRecoveryReason.Displacement, retained.RecoveryReason);
        Assert.Equal(pending.RecoveryRevision, retained.RecoveryRevision);
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath));
        Assert.Equal(Replacement, backend.Get(payload));
        Assert.Equal(1, backend.MoveCalls);
        Assert.Equal(0, backend.PurgeCalls);
    });

    [Fact]
    public void ReturnsOnlyTheConfirmedDisplacedObjectToAnAlternateName() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry conflict = CreateConflict(service, backend, admission);
        Assert.True(conflict.CanReturn);
        Assert.Throws<LegacyTrashReturnNameException>(() => service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "../elsewhere", default));
        Assert.Throws<LegacyTrashReturnNameException>(() => service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "image.jpg", default));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.PrepareReturn(conflict.Id, conflict.RecoveryRevision - 1, "returned.jpg", default));

        LegacyTrashReturnPreview approved = service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "returned.jpg", default);
        Assert.Equal(Replacement, approved.Evidence);
        Assert.Equal(conflict.DisplacedPath, approved.SourcePath);
        backend.RenameBehavior = RenameBehavior.Normal;
        service.Return(approved, _ => { }, admission, default);

        LegacyTrashEntry returned = Assert.Single(service.Read());
        Assert.Equal(LegacyTrashRecoveryReason.Returned, returned.RecoveryReason);
        Assert.Equal(approved.TargetPath, returned.DisplacedPath);
        Assert.False(returned.CanReturn);
        Assert.Null(backend.Get(approved.SourcePath));
        Assert.Equal(Replacement, backend.Get(approved.TargetPath));
        Assert.Equal(OtherOccupant, backend.Get(backend.OriginalPath));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Return(approved, _ => { }, admission, default));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnfinishedReturnReconcilesWithoutRepeatingPhysicalMove(bool moved) => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry conflict = CreateConflict(service, backend, admission);
        LegacyTrashReturnPreview approved = service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "returned.jpg", default);
        backend.RenameBehavior = moved ? RenameBehavior.InterruptAfterMove : RenameBehavior.InterruptBeforeMove;
        Assert.Throws<IOException>(() => service.Return(approved, _ => { }, admission, default));
        Assert.Equal(LegacyTrashPhase.Returning, Assert.Single(service.Read()).Phase);
        LegacyTrashEntry reloaded = Assert.Single(service.Recover(admission, default));
        Assert.Equal(moved ? LegacyTrashRecoveryReason.Returned : LegacyTrashRecoveryReason.ReturnConflict, reloaded.RecoveryReason);
        Assert.Equal(moved ? approved.TargetPath : approved.SourcePath, reloaded.DisplacedPath);
        Assert.Equal(Replacement, backend.Get(reloaded.DisplacedPath!));
        Assert.Equal(2, backend.MoveCalls);
    });

    [Fact]
    public void AnotherReturnCollisionKeepsThePriorEvidenceAndRefusesDeletion() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry conflict = CreateConflict(service, backend, admission);
        LegacyTrashReturnPreview approved = service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "returned.jpg", default);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Return(approved, _ => { }, admission, default));
        LegacyTrashEntry repeated = Assert.Single(service.Read());
        Assert.True(repeated.CanReturn);
        Assert.Equal(LegacyTrashRecoveryReason.ReturnConflict, repeated.RecoveryReason);
        Assert.Equal(AdditionalDisplaced.Identity, repeated.Displaced?.Identity);
        Assert.Equal(approved.TargetPath, repeated.DisplacedPath);
        Assert.Equal(new LegacyTrashDisplacement(approved.Source, conflict.Displaced!, conflict.DisplacedFrom),
            Assert.Single(repeated.PreviousDisplacements!.Value));
        Assert.Equal(OtherOccupant, backend.Get(backend.OriginalPath));
        Assert.Equal(Replacement, backend.Get(approved.SourcePath + ".elsewhere"));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Purge(repeated.Id, _ => { }, admission, default));
        Assert.Equal(0, backend.PurgeCalls);
    });

    [Fact]
    public void ReturnRejectsChangedSourceOrNewDestinationOccupant() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry conflict = CreateConflict(service, backend, admission);
        LegacyTrashReturnPreview approved = service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "returned.jpg", default);
        backend.Set(approved.TargetPath, OtherOccupant);
        Assert.Throws<LegacyTrashNameConflictException>(() => service.Return(approved, _ => { }, admission, default));
        Assert.Equal(OtherOccupant, backend.Get(approved.TargetPath));
        backend.Remove(approved.TargetPath);
        backend.Set(approved.SourcePath, AdditionalDisplaced);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Return(approved, _ => { }, admission, default));
        Assert.Null(backend.Get(approved.TargetPath));
        Assert.Equal(AdditionalDisplaced, backend.Get(approved.SourcePath));
        Assert.Equal(1, backend.MoveCalls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReleasesOnlyTheReservationWhenExactOriginalWasPutBackAndStageIsEmpty(bool alternateReturn)
        => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry terminal = CompleteConflict(service, backend, admission, alternateReturn);
        Assert.True(terminal.CanReleaseOriginal);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() =>
            service.PrepareReleaseOriginal(terminal.Id, terminal.RecoveryRevision - 1, default));
        LegacyTrashReleasePreview preview = service.PrepareReleaseOriginal(terminal.Id, terminal.RecoveryRevision, default);
        Assert.Equal(Original, preview.Evidence);
        Assert.Equal(backend.OriginalPath, preview.OriginalPath);
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));
        int moves = backend.MoveCalls;

        int authorizations = 0;
        service.ReleaseOriginal(preview, verified =>
        {
            Assert.Equal(terminal.Id, verified.Id);
            authorizations++;
        }, admission, default);
        Assert.Equal(1, authorizations);
        Assert.False(service.ContainsOriginalPath(backend.OriginalPath));
        Assert.Empty(service.Read());
        Assert.Equal(Original, backend.Get(backend.OriginalPath));
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath + ".saved-by-user"));
        Assert.Equal(moves, backend.MoveCalls);
        Assert.Equal(0, backend.PurgeCalls);
    });

    [Theory]
    [InlineData("replacement")]
    [InlineData("hash")]
    [InlineData("length")]
    [InlineData("extra stage entry")]
    [InlineData("other stage identity")]
    [InlineData("missing stage")]
    public void KeepsReservationWhenOriginalOrEntireStageCannotBeProven(string difference) => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry terminal = CompleteConflict(service, backend, admission, alternateReturn: false);
        LegacyTrashReleasePreview preview = service.PrepareReleaseOriginal(terminal.Id, terminal.RecoveryRevision, default);
        string stage = terminal.Payload.AbsoluteDirectory;
        switch (difference)
        {
            case "replacement": backend.Set(backend.OriginalPath, Replacement); break;
            case "hash": backend.Set(backend.OriginalPath, Original with { Sha256 = new('B', 64) }); break;
            case "length": backend.Set(backend.OriginalPath, Original with { Length = Original.Length + 1 }); break;
            case "extra stage entry": backend.Set(Path.Combine(stage, ".hidden-extra"), OtherOccupant); break;
            case "other stage identity": backend.SetDirectory(stage, "foreign stage"); break;
            case "missing stage": backend.RemoveDirectory(stage); break;
        }

        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.ReleaseOriginal(preview, _ => { }, admission, default));
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));
        Assert.Equal(1, backend.MoveCalls);
        Assert.Equal(0, backend.PurgeCalls);
    });

    [Fact]
    public void ReleaseRechecksContentsAfterHostAuthorization() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry terminal = CompleteConflict(service, backend, admission, alternateReturn: false);
        LegacyTrashReleasePreview preview = service.PrepareReleaseOriginal(terminal.Id, terminal.RecoveryRevision, default);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.ReleaseOriginal(preview,
            _ => backend.Set(backend.OriginalPath, Replacement), admission, default));
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath));
    });

    [Fact]
    public void ReleaseCannotRetireAnObjectStillReferencedByAnotherOperation() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry terminal = CompleteConflict(service, backend, admission, alternateReturn: false);
        LegacyTrashSnapshot savedDisplaced = service.Prepare(backend.Root, backend.OriginalPath + ".saved-by-user",
            Replacement.Sha256, Replacement.Length, default);
        backend.RenameBehavior = RenameBehavior.Normal;
        Park(service, savedDisplaced, admission);

        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.PrepareReleaseOriginal(terminal.Id, terminal.RecoveryRevision, default));
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));
    });

    [Fact]
    public void CopiedProfileCannotReleaseTheOriginalProfilesReservation() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry terminal = CompleteConflict(service, backend, admission, alternateReturn: false);
        LegacyTrashReleasePreview preview = service.PrepareReleaseOriginal(terminal.Id, terminal.RecoveryRevision, default);
        string root = Path.GetDirectoryName(backend.Root)!;
        string clone = Path.Combine(root, "clone");
        Directory.CreateDirectory(clone);
        File.Copy(Path.Combine(root, "profile", LegacyTrashStore.FileName), Path.Combine(clone, LegacyTrashStore.FileName));
        using ProfileLease cloneLease = ProfileLease.Acquire(clone);
        using ProfileAdmissionToken cloneAdmission = cloneLease.Admission.EnterStartupWriter();
        var cloneService = new LegacyTrashService(cloneLease, backend: backend);

        Assert.Empty(cloneService.Read());
        Assert.True(LegacyTrashService.ReadReservedPaths(clone).Contains(backend.OriginalPath));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => cloneService.ReleaseOriginal(preview, _ => { }, cloneAdmission, default));
        Assert.True(service.ContainsOriginalPath(backend.OriginalPath));
        Assert.Equal(Original, backend.Get(backend.OriginalPath));
    });

    [Fact]
    public void RestoreKeepsAnOccupiedNameThenReturnsExactBytesWhenItIsVacant() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry parked = Park(service, Prepare(service, backend), admission);
        backend.Set(backend.OriginalPath, Replacement);
        Assert.Throws<LegacyTrashNameConflictException>(() => service.Restore(parked.Id, _ => { }, admission, default));
        Assert.Equal(Replacement, backend.Get(backend.OriginalPath));
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);

        backend.Remove(backend.OriginalPath);
        service.Restore(parked.Id, entry => Assert.Equal(parked.OwnerRevision, entry.OwnerRevision), admission, default);
        Assert.Equal(Original, backend.Get(backend.OriginalPath));
        Assert.Empty(service.Read());
        Assert.False(service.ContainsOriginalPath(backend.OriginalPath));
    });

    [Fact]
    public void DefaultGateBlocksManualAndExpiredPurgeButAllowsRestore() => WithFixture((service, backend, admission) =>
    {
        Assert.False(service.CanPurge);
        LegacyTrashEntry parked = Park(service, Prepare(service, backend), admission);
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);

        Assert.Throws<PlatformNotSupportedException>(() => service.Purge(parked.Id,
            _ => Assert.Fail("Disabled purge reached authorization."), admission, default));
        Assert.Empty(service.PurgeExpired([parked], () => throw new InvalidOperationException(),
            parked.DeletedAt.AddDays(60), (_, _) => Assert.Fail("Disabled retention reached authorization."),
            error => Assert.Fail(error.Message), admission, default));
        Assert.Equal(0, backend.PurgeCalls);
        Assert.Equal(parked.Id, Assert.Single(service.Read()).Id);
        Assert.Equal(Original, backend.Get(payload));

        service.Restore(parked.Id, _ => { }, admission, default);
        Assert.Equal(Original, backend.Get(backend.OriginalPath));
        Assert.Empty(service.Read());
    }, enablePurge: false);

    [Fact]
    public void PurgeNeverUnlinksReplacedStageAndKeepsItsRecoveryEntry() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry parked = Park(service, Prepare(service, backend), admission);
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        backend.Set(payload, Replacement);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Purge(parked.Id, _ => { }, admission, default));
        Assert.Equal(0, backend.PurgeCalls);
        Assert.Equal(Replacement, backend.Get(payload));
        Assert.Equal(LegacyTrashPhase.RecoveryRequired, Assert.Single(service.Read()).Phase);
    });

    [Fact]
    public void PurgeRequiresFreshApprovalAndKeepsReacquisitionTombstone() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry parked = Park(service, Prepare(service, backend), admission);
        Assert.Throws<UnauthorizedAccessException>(() => service.Purge(parked.Id,
            _ => throw new UnauthorizedAccessException(), admission, default));
        Assert.Equal(0, backend.PurgeCalls);
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Recover(admission, default)).Phase);

        service.Purge(parked.Id, _ => { }, admission, default);
        Assert.Equal(1, backend.PurgeCalls);
        Assert.Empty(service.Read());
        Assert.Equal(LegacyTrashPhase.Purged, service.FindByOriginalPath(backend.OriginalPath)?.Phase);
        string profile = Path.Combine(Path.GetDirectoryName(backend.Root)!, "profile");
        Assert.True(LegacyTrashService.ReadReservedPaths(profile).Contains(backend.OriginalPath));
        Assert.True(LegacyTrashService.ReadReservedPaths(profile, Path.GetDirectoryName(backend.OriginalPath)!).Contains(backend.OriginalPath));
        // The fake backend keeps its directories in memory. Give the read-only physical lookup
        // a real, independent parent so it can also prove this other directory is available.
        Directory.CreateDirectory(backend.Root);
        Assert.Empty(LegacyTrashService.ReadReservedPaths(profile, backend.Root));
    });

    [Fact]
    public void RetentionPurgesOnlyAnExpiredAuthorizedEntryAndKeepsItsReservation() => WithFixture((service, backend, admission) =>
    {
        LegacyTrashEntry parked = Park(service, Prepare(service, backend), admission);
        MediaTrashPolicy enabled = new(7, 1, 80);
        DateTimeOffset expires = parked.DeletedAt.AddDays(7);
        List<Exception> errors = new();

        IReadOnlyList<LegacyTrashEntry> Sweep(DateTimeOffset now, MediaTrashPolicy policy, Action authorize,
            MediaTrashPolicy? revised = null, bool visible = true)
        {
            int reads = 0;
            return service.PurgeExpired(visible ? [parked] : [], () => reads++ == 0 ? policy : revised ?? policy,
                now, (_, _) => authorize(), errors.Add, admission, default);
        }

        Assert.Empty(Sweep(expires.AddTicks(-1), enabled, () => Assert.Fail("Unexpired entry was authorized.")));
        Assert.Empty(Sweep(expires, enabled with { Days = 0 }, () => Assert.Fail("Disabled retention authorized a purge.")));
        Assert.Empty(Sweep(expires, enabled, () => Assert.Fail("A hidden entry was authorized."), visible: false));
        Assert.Empty(Sweep(expires, enabled, () => Assert.Fail("Stale settings authorized a purge."), revised: enabled with { Days = 8 }));
        Assert.IsType<InvalidDataException>(Assert.Single(errors));
        errors.Clear();
        Assert.Empty(Sweep(expires, enabled, () => throw new UnauthorizedAccessException()));
        Assert.IsType<UnauthorizedAccessException>(Assert.Single(errors));
        Assert.Equal(Original, backend.Get(Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name)));
        Assert.Equal(parked.Id, Assert.Single(Sweep(expires, enabled, () => { })).Id);
        Assert.Empty(service.Read());
        Assert.Equal(LegacyTrashPhase.Purged, service.FindByOriginalPath(backend.OriginalPath)?.Phase);
        Assert.Null(backend.Get(Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name)));
    });

    [Fact]
    public void MaximumSizeAndWarningHaveInclusiveBoundaries()
    {
        MediaTrashPolicy policy = new(30, 2, 80);
        Assert.True(policy.CanAdd(10, policy.Capacity - 10));
        Assert.False(policy.CanAdd(11, policy.Capacity - 10));
        Assert.False(policy.CanAdd(0, policy.Capacity + 1));
        long threshold = policy.Capacity * 80 / 100;
        Assert.False(policy.WarnsAt(threshold - 1));
        Assert.True(policy.WarnsAt(threshold));
    }

    private static readonly LegacyTrashFileEvidence Original = new(new("volume", "inode-original", "birth"), 1024, new string('A', 64), 1);
    private static readonly LegacyTrashFileEvidence Replacement = Original with { Identity = Original.Identity with { FileId = "inode-replacement" } };
    private static readonly LegacyTrashFileEvidence OtherOccupant = Original with { Identity = Original.Identity with { FileId = "other-occupant" } };
    private static readonly LegacyTrashFileEvidence AdditionalDisplaced = Original with { Identity = Original.Identity with { FileId = "additional-displaced" } };

    private static LegacyTrashSnapshot Prepare(LegacyTrashService service, FakeBackend backend) =>
        service.Prepare(backend.Root, backend.OriginalPath, Original.Sha256, Original.Length, default);

    private static LegacyTrashEntry Park(LegacyTrashService service, LegacyTrashSnapshot approved, ProfileAdmissionToken admission) =>
        service.Park(approved, "archive owner revision", ["attachment"], () => { }, admission, default);

    private static LegacyTrashEntry CreateConflict(LegacyTrashService service, FakeBackend backend, ProfileAdmissionToken admission)
    {
        backend.RenameBehavior = RenameBehavior.Displace;
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, Prepare(service, backend), admission));
        return Assert.Single(service.Read());
    }

    private static LegacyTrashEntry CompleteConflict(LegacyTrashService service, FakeBackend backend, ProfileAdmissionToken admission,
        bool alternateReturn)
    {
        if (alternateReturn)
        {
            LegacyTrashEntry conflict = CreateConflict(service, backend, admission);
            LegacyTrashReturnPreview approved = service.PrepareReturn(conflict.Id, conflict.RecoveryRevision, "returned.jpg", default);
            backend.RenameBehavior = RenameBehavior.Normal;
            service.Return(approved, _ => { }, admission, default);
        }
        else
        {
            backend.RenameBehavior = RenameBehavior.Compensate;
            Assert.Throws<LegacyTrashRecoveryRequiredException>(() => Park(service, Prepare(service, backend), admission));
        }
        LegacyTrashEntry terminal = Assert.Single(service.Read());
        string displaced = terminal.DisplacedPath!;
        backend.Set(backend.OriginalPath + ".saved-by-user", backend.Get(displaced)!);
        backend.Remove(displaced);
        backend.Set(backend.OriginalPath, backend.Get(backend.OriginalPath + ".elsewhere")!);
        backend.Remove(backend.OriginalPath + ".elsewhere");
        return terminal;
    }

    private static void WithFixture(Action<LegacyTrashService, FakeBackend, ProfileAdmissionToken> test, bool enablePurge = true) =>
        WithFixture((service, backend, admission, _) => test(service, backend, admission), enablePurge);

    private static void WithFixture(Action<LegacyTrashService, FakeBackend, ProfileAdmissionToken, ProfileLease> test, bool enablePurge = true)
    {
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-legacy-trash-");
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(Path.Combine(directory, "profile"));
            using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
            var backend = new FakeBackend(Path.Combine(directory, "downloads"));
            var service = new LegacyTrashService(lease, backend: backend);
            if (enablePurge) service.EnablePurgeForTests();
            test(service, backend, admission, lease);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private enum RenameBehavior { Normal, InterruptBeforeMove, InterruptAfterMove, Displace, Compensate, CompensateThenInterrupt }

    private sealed class FakeBackend : ILegacyTrashBackend
    {
        private readonly Dictionary<string, string> _directories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LegacyTrashFileEvidence> _files = new(StringComparer.Ordinal);
        internal string Root { get; }
        internal string OriginalPath { get; }
        internal RenameBehavior RenameBehavior { get; set; }
        internal Action? BeforeRename { get; set; }
        internal bool InterruptAfterStageCreation { get; set; }
        internal string? UnknownIdentityPath { get; set; }
        internal int MoveCalls { get; private set; }
        internal int PurgeCalls { get; private set; }

        internal FakeBackend(string root)
        {
            Root = root;
            string originalDirectory = Path.Combine(root, "thread");
            _directories.Add(root, "root");
            _directories.Add(originalDirectory, "parent");
            OriginalPath = Path.Combine(originalDirectory, "image.jpg");
            Set(OriginalPath, Original);
        }

        public bool CanPurge => true;
        public void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token)
        {
            using ILegacyTrashFile file = OpenVerified(parked.Payload, parked.Snapshot.Evidence, token)!;
            if (commitIntent == null) return;
            commitIntent();
            file.Purge();
        }
        internal void Set(string path, LegacyTrashFileEvidence evidence) => _files[path] = evidence;
        internal void Remove(string path) => _files.Remove(path);
        internal void SetDirectory(string path, string identity) => _directories[path] = identity;
        internal void RemoveDirectory(string path) => _directories.Remove(path);
        internal LegacyTrashFileEvidence? Get(string path) => _files.GetValueOrDefault(path);

        public string CaptureDirectoryToken(string directory) => _directories.GetValueOrDefault(directory)
            ?? throw new IOException("Simulated missing directory.");

        public string CreateStageDirectory(string directory, string directoryToken, string stageName)
        {
            string path = VerifiedPath(new(directory, directoryToken, stageName));
            _directories.Add(path, stageName);
            if (InterruptAfterStageCreation) throw new IOException("Simulated interruption after stage creation.");
            return stageName;
        }

        public bool IsStageEmpty(string directory, string directoryToken) => _directories.GetValueOrDefault(directory) == directoryToken
            && !_files.Keys.Any(path => Path.GetDirectoryName(path) == directory)
            && !_directories.Keys.Any(path => Path.GetDirectoryName(path) == directory);

        public LegacyTrashEntryObservation Inspect(LegacyTrashLocation location)
        {
            string path = VerifiedPath(location);
            if (Get(path) is { } file) return new(LegacyTrashEntryKind.Regular, path == UnknownIdentityPath ? null : file.Identity);
            return new(_directories.ContainsKey(path) ? LegacyTrashEntryKind.Directory : LegacyTrashEntryKind.Missing, null);
        }

        public ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token)
        {
            string path = VerifiedPath(location);
            LegacyTrashFileEvidence? evidence = Get(path);
            if (evidence == null) return null;
            if (expected != null && evidence != expected) throw new LegacyTrashRecoveryRequiredException();
            return new FakeFile(this, path, evidence);
        }

        private string VerifiedPath(LegacyTrashLocation location) => CaptureDirectoryToken(location.AbsoluteDirectory) == location.DirectoryIdentity
            ? Path.Combine(location.AbsoluteDirectory, location.Name) : throw new IOException("Simulated changed directory.");

        private sealed class FakeFile(FakeBackend owner, string path, LegacyTrashFileEvidence evidence) : ILegacyTrashFile
        {
            public LegacyTrashFileEvidence Evidence => evidence;

            public LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target, Action<LegacyTrashEntryObservation> recordDisplaced,
                CancellationToken token)
            {
                owner.MoveCalls++;
                owner.BeforeRename?.Invoke();
                token.ThrowIfCancellationRequested();
                string destination = owner.VerifiedPath(target);
                if (owner.RenameBehavior == RenameBehavior.InterruptBeforeMove) throw new IOException("Simulated interruption.");
                if (owner.Get(destination) != null) return new(LegacyTrashNativeOutcome.NotMoved);
                owner.Remove(path);
                if (owner.RenameBehavior is RenameBehavior.Displace or RenameBehavior.Compensate or RenameBehavior.CompensateThenInterrupt)
                {
                    LegacyTrashFileEvidence different = evidence == Original ? Replacement : AdditionalDisplaced;
                    owner.Set(path + ".elsewhere", evidence);
                    owner.Set(destination, different);
                    LegacyTrashEntryObservation displaced = new(LegacyTrashEntryKind.Regular, different.Identity);
                    recordDisplaced(displaced);
                    if (owner.RenameBehavior == RenameBehavior.Displace)
                    {
                        owner.Set(path, OtherOccupant);
                        return new(LegacyTrashNativeOutcome.ReturnConflict, displaced);
                    }
                    owner.Remove(destination);
                    owner.Set(path, different);
                    if (owner.RenameBehavior == RenameBehavior.CompensateThenInterrupt) throw new IOException("Simulated post-return interruption.");
                    return new(LegacyTrashNativeOutcome.MismatchReturned, displaced);
                }
                owner.Set(destination, evidence);
                if (owner.RenameBehavior == RenameBehavior.InterruptAfterMove) throw new IOException("Simulated interruption.");
                return new(LegacyTrashNativeOutcome.VerifiedMoved);
            }

            public void Purge()
            {
                owner.PurgeCalls++;
                owner.Remove(path);
            }

            public void Dispose() { }
        }
    }
}
