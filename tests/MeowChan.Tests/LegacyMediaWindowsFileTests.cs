using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Transfer;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Tests;

public sealed class LegacyMediaWindowsFileTests
{
    private const string AfterWindowsRename = "windows-parking-after-native-rename";
    private static readonly byte[] CrashOriginal = [1, 3, 5, 7];
    private static readonly byte[] CrashReplacement = [2, 4, 6, 8];

    [WindowsLegacyTrashFact]
    public void ExistingBytesKeepTheirPhysicalIdentityAcrossTrashRestoreAndPurge()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            DriveInfo volume = new(Path.GetPathRoot(folder.Path)!);
            Assert.Equal("NTFS", volume.DriveFormat, StringComparer.OrdinalIgnoreCase);
        }
        string existing = Path.Combine(folder.Path, new string('a', 100), new string('b', 100), new string('c', 80));
        Directory.CreateDirectory(existing);
        LegacyTrashLocation source = Location(existing, "image.png");
        LegacyTrashLocation trash = Stage(folder.Path);
        byte[] bytes = [1, 21, 86, 255];
        File.WriteAllBytes(PathOf(source), bytes);
        LegacyTrashFileEvidence consent = Capture(source);
        Assert.Equal(bytes.Length, consent.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), consent.Sha256);
        Assert.Equal(1u, consent.LinkCount);

        DirectorySecurity acl = new DirectoryInfo(trash.AbsoluteDirectory).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        Assert.Equal(current.User, acl.GetOwner(typeof(SecurityIdentifier)));
        FileSystemAccessRule ownerRule = Assert.Single(acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>());
        Assert.Equal(current.User, ownerRule.IdentityReference);
        Assert.Equal(FileSystemRights.FullControl, ownerRule.FileSystemRights);

        using (ILegacyTrashFile file = Confirmed(source, consent))
            Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, Move(file, trash));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(source).Kind);
        Assert.Equal(consent, Capture(trash));
        Assert.Equal(bytes, File.ReadAllBytes(PathOf(trash)));

        using (ILegacyTrashFile file = Confirmed(trash, consent))
            Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, Move(file, source));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(trash).Kind);
        Assert.Equal(consent, Capture(source));
        Assert.Equal(bytes, File.ReadAllBytes(PathOf(source)));

        using (ILegacyTrashFile file = Confirmed(source, consent))
            Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, Move(file, trash));
        using (ILegacyTrashFile file = Confirmed(trash, consent)) file.Purge();
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(trash).Kind);
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(source).Kind);
    }

    [WindowsLegacyTrashFact]
    public void JournaledPurgePreservesBusyPayloadOccupiedNameAndUnknownStageEntries()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string profile = Directory.CreateDirectory(Path.Combine(folder.Path, "profile")).FullName;
        string root = Path.Combine(folder.Path, "legacy");
        string directory = Directory.CreateDirectory(Path.Combine(root, "thread")).FullName;
        string original = Path.Combine(directory, "original.bin");
        File.WriteAllBytes(original, CrashOriginal);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease);
        var snapshot = service.Prepare(root, original, Convert.ToHexString(SHA256.HashData(CrashOriginal)), CrashOriginal.Length, default);
        LegacyTrashEntry parked = service.Park(snapshot, "owner", ["archive/media"], () => { }, admission, default);

        string payload = PathOf(parked.Payload);
        using (FileStream open = new(payload, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() => service.VerifyParkedForPurge(parked, default));
            Assert.Throws<IOException>(() => service.Purge(parked.Id, _ => { }, admission, default));
        }
        Assert.Equal(CrashOriginal, File.ReadAllBytes(payload));

        string sibling = Path.Combine(parked.Payload.AbsoluteDirectory, "unrelated.bin");
        File.WriteAllBytes(sibling, CrashReplacement);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.VerifyParkedForPurge(parked, default));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Purge(parked.Id, _ => { }, admission, default));
        Assert.Equal(CrashOriginal, File.ReadAllBytes(payload));
        Assert.Equal(CrashReplacement, File.ReadAllBytes(sibling));
        File.Delete(sibling);

        DirectoryInfo stage = new(parked.Payload.AbsoluteDirectory);
        DirectorySecurity permissions = stage.GetAccessControl(AccessControlSections.Access);
        FileSystemAccessRule otherReader = new(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.ListDirectory, AccessControlType.Allow);
        permissions.AddAccessRule(otherReader);
        stage.SetAccessControl(permissions);
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.VerifyParkedForPurge(parked, default));
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() => service.Purge(parked.Id, _ => { }, admission, default));
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
        Assert.Equal(CrashOriginal, File.ReadAllBytes(payload));
        permissions.RemoveAccessRuleSpecific(otherReader);
        stage.SetAccessControl(permissions);

        service.VerifyParkedForPurge(parked, default);
        bool intentCommitted = false;
        Assert.Throws<LegacyTrashRecoveryRequiredException>(() =>
            LegacyMediaWindowsFile.CheckOrPurgeParked(parked, () =>
            {
                intentCommitted = true;
                permissions.AddAccessRule(otherReader);
                stage.SetAccessControl(permissions);
            }, default));
        Assert.True(intentCommitted);
        Assert.Equal(CrashOriginal, File.ReadAllBytes(payload));
        permissions.RemoveAccessRuleSpecific(otherReader);
        stage.SetAccessControl(permissions);

        File.WriteAllBytes(original, CrashReplacement);
        Assert.Throws<LegacyTrashNameConflictException>(() => service.VerifyParkedForPurge(parked, default));
        Assert.Throws<LegacyTrashNameConflictException>(() => service.Purge(parked.Id, _ => { }, admission, default));
        Assert.Equal(CrashReplacement, File.ReadAllBytes(original));
        Assert.Equal(CrashOriginal, File.ReadAllBytes(payload));
        File.Move(original, original + ".saved");

        service.VerifyParkedForPurge(parked, default);
        Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(service.Read()).Phase);
        using CancellationTokenSource late = new();
        service.BeforePurgeJournalWriteForTests = phase => { if (phase == LegacyTrashPhase.Purging) late.Cancel(); };
        service.Purge(parked.Id, _ => { }, admission, late.Token);
        Assert.True(late.IsCancellationRequested);
        Assert.Equal(LegacyTrashPhase.Purged, service.FindByOriginalPath(original)?.Phase);
        Assert.False(File.Exists(payload));
        Assert.Equal(CrashReplacement, File.ReadAllBytes(original + ".saved"));
    }

    [WindowsLegacyTrashFact]
    public void RestoreRetainsBothObjectsWhenAnUnrelatedFileUsesTheOriginalName()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        LegacyTrashLocation source = Location(folder.Path, "image.png");
        LegacyTrashLocation trash = Stage(folder.Path);
        byte[] original = [1, 2, 3];
        byte[] replacement = [4, 5, 6];
        File.WriteAllBytes(PathOf(source), original);
        LegacyTrashFileEvidence consent = Capture(source);
        using (ILegacyTrashFile file = Confirmed(source, consent))
            Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, Move(file, trash));
        File.WriteAllBytes(PathOf(source), replacement);
        LegacyTrashFileEvidence replacementIdentity = Capture(source);

        using (ILegacyTrashFile file = Confirmed(trash, consent))
            Assert.Equal(LegacyTrashNativeOutcome.NotMoved, Move(file, source));

        Assert.Equal(consent, Capture(trash));
        Assert.Equal(replacementIdentity, Capture(source));
        Assert.Equal(original, File.ReadAllBytes(PathOf(trash)));
        Assert.Equal(replacement, File.ReadAllBytes(PathOf(source)));
    }

    [WindowsLegacyTrashFact]
    public void SameBytesAtAReusedNameDoNotQualifyForThePriorConfirmation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        LegacyTrashLocation trash = Stage(folder.Path);
        byte[] bytes = [5, 8, 41];
        File.WriteAllBytes(PathOf(trash), bytes);
        LegacyTrashFileEvidence consent = Capture(trash);
        string former = Path.Combine(trash.AbsoluteDirectory, "same-object-different-name");
        File.Move(PathOf(trash), former);
        File.WriteAllBytes(PathOf(trash), bytes);
        Assert.NotEqual(consent.Identity, Capture(trash).Identity);

        Assert.Throws<InvalidDataException>(() =>
        {
            using ILegacyTrashFile? file = LegacyMediaWindowsFile.OpenVerified(trash, consent, default);
            file?.Purge();
        });
        Assert.Equal(bytes, File.ReadAllBytes(PathOf(trash)));
        Assert.Equal(bytes, File.ReadAllBytes(former));
    }

    [WindowsLegacyTrashFact]
    public void DirectoryReplacementFailsThePinnedLocationEvenWithIdenticalNamesAndBytes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string copiedDirectory = Path.Combine(folder.Path, "download");
        Directory.CreateDirectory(copiedDirectory);
        LegacyTrashLocation source = Location(copiedDirectory, "image.png");
        byte[] bytes = [4, 123, 200];
        File.WriteAllBytes(PathOf(source), bytes);
        LegacyTrashFileEvidence consent = Capture(source);
        string savedDirectory = Path.Combine(folder.Path, "previous-download");
        Directory.Move(copiedDirectory, savedDirectory);
        Directory.CreateDirectory(copiedDirectory);
        File.WriteAllBytes(PathOf(source), bytes);

        Assert.Throws<InvalidDataException>(() => LegacyMediaWindowsFile.Inspect(source));
        Assert.Throws<InvalidDataException>(() =>
        {
            using ILegacyTrashFile? file = LegacyMediaWindowsFile.OpenVerified(source, consent, default);
            file?.Purge();
        });
        Assert.Equal(bytes, File.ReadAllBytes(PathOf(source)));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(savedDirectory, source.Name)));
    }

    [WindowsLegacyTrashFact]
    public void SharedFilesystemLinksRemainAtBothNames()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        LegacyTrashLocation source = Location(folder.Path, "image.png");
        LegacyTrashLocation trash = Stage(folder.Path);
        File.WriteAllBytes(PathOf(source), [21]);
        string other = Path.Combine(folder.Path, "second-link.png");
        Assert.True(CreateHardLink(other, PathOf(source), IntPtr.Zero), Marshal.GetLastPInvokeError().ToString());
        LegacyTrashFileEvidence evidence = Capture(source);
        Assert.Equal(2u, evidence.LinkCount);

        using (ILegacyTrashFile file = Confirmed(source, evidence))
        {
            Assert.Throws<InvalidDataException>(() => Move(file, trash));
            Assert.Throws<InvalidDataException>(file.Purge);
        }
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(trash).Kind);
        Assert.Equal(evidence, Capture(source));
        Assert.Equal(evidence, Capture(Location(folder.Path, "second-link.png")));
    }

    [WindowsLegacyTrashFact]
    public void ExistingDataHandlePreventsExclusiveConfirmation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        LegacyTrashLocation source = Location(folder.Path, "image.png");
        File.WriteAllBytes(PathOf(source), [21]);
        LegacyTrashFileEvidence evidence = Capture(source);
        using (FileStream reader = new(PathOf(source), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.Throws<IOException>(() =>
            {
                using ILegacyTrashFile? file = LegacyMediaWindowsFile.OpenVerified(source, evidence, default);
                file?.Purge();
            });
            Assert.Equal(21, reader.ReadByte());
        }
        Assert.Equal(evidence, Capture(source));
    }

    [WindowsLegacyTrashFact]
    public void DataHandleThroughAnotherHardLinkAlsoBlocksExclusiveConfirmation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        LegacyTrashLocation source = Location(folder.Path, "image.png");
        File.WriteAllBytes(PathOf(source), [21]);
        string alias = Path.Combine(folder.Path, "second-link");
        Assert.True(CreateHardLink(alias, PathOf(source), IntPtr.Zero), Marshal.GetLastPInvokeError().ToString());
        LegacyTrashFileEvidence evidence = Capture(source);
        using (FileStream reader = new(alias, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.Throws<IOException>(() =>
            {
                using ILegacyTrashFile? file = LegacyMediaWindowsFile.OpenVerified(source, evidence, default);
                file?.Purge();
            });
            Assert.Equal(21, reader.ReadByte());
        }
        Assert.Equal(evidence, Capture(source));
        Assert.Equal(evidence, Capture(Location(folder.Path, "second-link")));
    }

    [WindowsLegacyTrashFact]
    public void AttributeOnlyWriterInvalidatesProofHeldByTheDataHandle()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        LegacyTrashLocation source = Location(folder.Path, "image.png");
        LegacyTrashLocation trash = Stage(folder.Path);
        File.WriteAllBytes(PathOf(source), [21]);
        LegacyTrashFileEvidence evidence = Capture(source);
        using SafeFileHandle metadata = RegularProfileFile.WindowsCreateFile(PathOf(source), 0x100 /* FILE_WRITE_ATTRIBUTES */,
            7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        Assert.False(metadata.IsInvalid);

        using (ILegacyTrashFile file = Confirmed(source, evidence))
        {
            long differentWriteTime = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc).ToFileTimeUtc();
            Assert.True(SetWriteTime(metadata, IntPtr.Zero, IntPtr.Zero, ref differentWriteTime), Marshal.GetLastPInvokeError().ToString());
            Assert.Throws<InvalidDataException>(() => Move(file, trash));
            Assert.Throws<InvalidDataException>(file.Purge);
        }
        Assert.Equal(evidence, Capture(source));
        Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(trash).Kind);
    }

    [WindowsLegacyTrashCrashFact]
    public async Task KillingTheProcessAfterNativeRenameRecoversTheExactParkedOriginal()
    {
        if (!OperatingSystem.IsWindows()) return;
        string child = nameof(LegacyMediaWindowsFileTests) + "." + nameof(ChildParksWindowsOriginalUntilTheCheckpoint);
        string root = await NativeV2ImportCrashTests.KillAtCheckpointAsync(child, AfterWindowsRename);
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(Path.Combine(root, "profile"));
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            LegacyTrashService service = new(lease);
            LegacyTrashEntry pending = Assert.Single(service.Read());
            Assert.Equal(LegacyTrashPhase.Parking, pending.Phase);
            LegacyTrashLocation original = pending.Snapshot.Original;
            LegacyTrashFileEvidence expected = pending.Snapshot.Evidence;
            Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(original).Kind);
            Assert.Equal(expected, Capture(pending.Payload));
            Assert.Equal(CrashOriginal, File.ReadAllBytes(PathOf(pending.Payload)));

            using (FileStream replacement = new(PathOf(original), FileMode.CreateNew, FileAccess.Write))
                replacement.Write(CrashReplacement);
            // Give both objects the same birth time so NTFS name tunneling cannot affect the restore assertion.
            File.SetCreationTimeUtc(PathOf(original), File.GetCreationTimeUtc(PathOf(pending.Payload)));
            LegacyTrashFileEvidence occupant = Capture(original);
            Assert.NotEqual(expected.Identity, occupant.Identity);

            LegacyTrashEntry parked = Assert.Single(service.Recover(admission, default));
            Assert.Equal(pending.Id, parked.Id);
            Assert.Equal(LegacyTrashPhase.Parked, parked.Phase);
            Assert.Equal(expected, Capture(parked.Payload));
            Assert.Throws<LegacyTrashNameConflictException>(() => service.Restore(parked.Id,
                _ => Assert.Fail("Recovery must leave the occupied original name alone."), admission, default));
            Assert.Equal(occupant, Capture(original));
            Assert.Equal(CrashReplacement, File.ReadAllBytes(PathOf(original)));

            LegacyTrashLocation saved = original with { Name = "saved-replacement.bin" };
            File.Move(PathOf(original), PathOf(saved));
            service.Restore(parked.Id, _ => { }, admission, default);

            Assert.Empty(service.Read());
            Assert.Equal(expected, Capture(original));
            Assert.Equal(CrashOriginal, File.ReadAllBytes(PathOf(original)));
            Assert.Equal(occupant, Capture(saved));
            Assert.Equal(CrashReplacement, File.ReadAllBytes(PathOf(saved)));
            Assert.Equal(LegacyTrashEntryKind.Missing, LegacyMediaWindowsFile.Inspect(parked.Payload).Kind);
        }
        finally { TestDirectoryCleanup.Delete(root); }
    }

    [CrashChildFact]
    public void ChildParksWindowsOriginalUntilTheCheckpoint()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Assert.Equal(AfterWindowsRename, Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_CHILD"));
        using TempDirectory folder = new();
        string profile = Directory.CreateDirectory(Path.Combine(folder.Path, "profile")).FullName;
        string media = Path.Combine(folder.Path, "legacy");
        string directory = Directory.CreateDirectory(Path.Combine(media, "thread")).FullName;
        string original = Path.Combine(directory, "original.bin");
        File.WriteAllBytes(original, CrashOriginal);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        LegacyTrashService service = new(lease, backend: new CrashCheckpointBackend(() =>
            NativeV2ImportCrashTests.HoldAtCheckpoint(folder.Path)));
        LegacyTrashSnapshot approved = service.Prepare(media, original,
            Convert.ToHexString(SHA256.HashData(CrashOriginal)), CrashOriginal.Length, default);

        service.Park(approved, "owner", ["archive/media"], () => { }, admission, default);
        throw new InvalidOperationException("The Windows parking checkpoint was not reached.");
    }

    [SupportedOSPlatform("windows")]
    private static LegacyTrashLocation Stage(string parent)
    {
        string name = $"trash-{Guid.NewGuid():N}";
        string token = LegacyMediaWindowsFile.CreateStageDirectory(parent, LegacyMediaWindowsFile.CaptureDirectoryToken(parent), name);
        return new(Path.Combine(parent, name), token, "payload");
    }

    [SupportedOSPlatform("windows")]
    private static LegacyTrashLocation Location(string directory, string name)
        => new(directory, LegacyMediaWindowsFile.CaptureDirectoryToken(directory), name);

    private static string PathOf(LegacyTrashLocation location) => Path.Combine(location.AbsoluteDirectory, location.Name);

    [SupportedOSPlatform("windows")]
    private static LegacyTrashFileEvidence Capture(LegacyTrashLocation location)
    {
        using ILegacyTrashFile? file = LegacyMediaWindowsFile.OpenVerified(location, null, default);
        Assert.NotNull(file);
        return file.Evidence;
    }

    [SupportedOSPlatform("windows")]
    private static ILegacyTrashFile Confirmed(LegacyTrashLocation location, LegacyTrashFileEvidence evidence)
        => LegacyMediaWindowsFile.OpenVerified(location, evidence, default)
            ?? throw new InvalidOperationException("The synthetic file was missing.");

    private static LegacyTrashNativeOutcome Move(ILegacyTrashFile file, LegacyTrashLocation target)
        => file.RenameNoReplace(target, _ => Assert.Fail("Windows file rename cannot displace a source entry."), default).Outcome;

    private sealed class WindowsLegacyTrashFactAttribute : FactAttribute
    {
        public WindowsLegacyTrashFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Requires native Windows file identity and namespace operations.";
        }
    }

    private sealed class WindowsLegacyTrashCrashFactAttribute : FactAttribute
    {
        public WindowsLegacyTrashCrashFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Requires native Windows file rename and process termination.";
            else if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" &&
                     Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_RUN") != "1")
                Skip = "Native process termination runs in GitHub Actions. To run locally, set MEOWCHAN_CRASH_RUN=1.";
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed class CrashCheckpointBackend(Action checkpoint) : ILegacyTrashBackend
    {
        public bool CanPurge => true;
        public void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token) =>
            LegacyMediaWindowsFile.CheckOrPurgeParked(parked, commitIntent, token);
        public string CaptureDirectoryToken(string directory) => LegacyMediaWindowsFile.CaptureDirectoryToken(directory);
        public string CreateStageDirectory(string directory, string token, string name) =>
            LegacyMediaWindowsFile.CreateStageDirectory(directory, token, name);
        public bool IsStageEmpty(string directory, string token) => LegacyMediaWindowsFile.IsStageEmpty(directory, token);
        public LegacyTrashEntryObservation Inspect(LegacyTrashLocation location) => LegacyMediaWindowsFile.Inspect(location);

        public ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token)
        {
            ILegacyTrashFile? file = LegacyMediaWindowsFile.OpenVerified(location, expected, token);
            try
            {
                if (file is null) return null;
                CheckedFile wrapped = new(file, checkpoint);
                file = null; // CheckedFile now owns the native file.
                return wrapped;
            }
            finally { file?.Dispose(); }
        }

        private sealed class CheckedFile(ILegacyTrashFile file, Action checkpoint) : ILegacyTrashFile
        {
            public LegacyTrashFileEvidence Evidence => file.Evidence;
            public bool CanParkUnder(string root, string rootIdentity) => file.CanParkUnder(root, rootIdentity);
            public void Purge() => file.Purge();
            public void Dispose() => file.Dispose();

            public LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
                Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token)
            {
                LegacyTrashNativeResult result = file.RenameNoReplace(target, recordDisplaced, token);
                Assert.Equal(LegacyTrashNativeOutcome.VerifiedMoved, result.Outcome);
                checkpoint();
                return result;
            }
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newPath, string existingPath, IntPtr reserved);

    [DllImport("kernel32.dll", EntryPoint = "SetFileTime", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWriteTime(SafeFileHandle file, IntPtr creation, IntPtr access, ref long write);
}
