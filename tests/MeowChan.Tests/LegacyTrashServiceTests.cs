using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class LegacyTrashServiceTests
{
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedParkingReconcilesWithoutAnotherMove(bool moved) => WithFixture((service, backend, admission) =>
    {
        LegacyTrashSnapshot approved = Prepare(service, backend);
        backend.RenameBehavior = moved ? RenameBehavior.InterruptAfterMove : RenameBehavior.InterruptBeforeMove;
        Assert.Throws<IOException>(() => Park(service, approved, admission));
        Assert.Equal(LegacyTrashPhase.Parking, Assert.Single(service.Read()).Phase);

        IReadOnlyList<LegacyTrashEntry> recovered = service.Recover(admission, default);
        if (moved) Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(recovered).Phase);
        else Assert.Empty(recovered);
        Assert.Equal(1, backend.MoveCalls);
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
        Assert.Equal(Replacement, backend.Get(Path.Combine(row.Payload.AbsoluteDirectory, row.Payload.Name)));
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
    });

    private static readonly LegacyTrashFileEvidence Original = new(new("volume", "inode-original", "birth"), 1024, new string('A', 64), 1);
    private static readonly LegacyTrashFileEvidence Replacement = Original with { Identity = Original.Identity with { FileId = "inode-replacement" } };

    private static LegacyTrashSnapshot Prepare(LegacyTrashService service, FakeBackend backend) =>
        service.Prepare(backend.Root, backend.OriginalPath, Original.Sha256, Original.Length, default);

    private static LegacyTrashEntry Park(LegacyTrashService service, LegacyTrashSnapshot approved, ProfileAdmissionToken admission) =>
        service.Park(approved, "archive owner revision", ["attachment"], () => { }, admission, default);

    private static void WithFixture(Action<LegacyTrashService, FakeBackend, ProfileAdmissionToken> test)
    {
        string directory = Directory.CreateTempSubdirectory("meowchan-legacy-trash-").FullName;
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(Path.Combine(directory, "profile"));
            using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
            var backend = new FakeBackend(Path.Combine(directory, "downloads"));
            var service = new LegacyTrashService(lease, backend: backend);
            test(service, backend, admission);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private enum RenameBehavior { Normal, InterruptBeforeMove, InterruptAfterMove, Displace }

    private sealed class FakeBackend : ILegacyTrashBackend
    {
        private readonly Dictionary<string, string> _directories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LegacyTrashFileEvidence> _files = new(StringComparer.Ordinal);
        internal string Root { get; }
        internal string OriginalPath { get; }
        internal RenameBehavior RenameBehavior { get; set; }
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
        internal void Set(string path, LegacyTrashFileEvidence evidence) => _files[path] = evidence;
        internal void Remove(string path) => _files.Remove(path);
        internal LegacyTrashFileEvidence? Get(string path) => _files.GetValueOrDefault(path);

        public string CaptureDirectoryToken(string directory) => _directories.GetValueOrDefault(directory)
            ?? throw new IOException("Simulated missing directory.");

        public string CreateStageDirectory(string directory, string directoryToken, string stageName)
        {
            string path = VerifiedPath(new(directory, directoryToken, stageName));
            _directories.Add(path, stageName);
            return stageName;
        }

        public LegacyTrashEntryObservation Inspect(LegacyTrashLocation location)
        {
            string path = VerifiedPath(location);
            if (Get(path) is { } file) return new(LegacyTrashEntryKind.Regular, file.Identity);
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
                string destination = owner.VerifiedPath(target);
                if (owner.RenameBehavior == RenameBehavior.InterruptBeforeMove) throw new IOException("Simulated interruption.");
                owner.Remove(path);
                if (owner.RenameBehavior == RenameBehavior.Displace)
                {
                    owner.Set(destination, Replacement);
                    LegacyTrashEntryObservation displaced = new(LegacyTrashEntryKind.Regular, Replacement.Identity);
                    recordDisplaced(displaced);
                    return new(LegacyTrashNativeOutcome.ReturnConflict, displaced);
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
