using System.Security.Cryptography;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ProfileUpgradeOwnershipTests
{
    private const string LegacyEpochName = ".meowchan-relocation-owner-v1";
    private const string LegacyPayload = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void UpgradeReclaimsOnlyItsInterruptedAttemptBeforeCheckingFreeSpace()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy")).FullName;
        File.WriteAllText(Path.Combine(source, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(source, "legacy-data.txt"), LegacyPayload);
        string prefix = source + ".1.2.0.pending-";
        string interrupted = prefix + Guid.NewGuid().ToString("N");
        IOException stop = new("Simulated interruption before publication.");
        Assert.Same(stop, Assert.Throws<IOException>(() => ProfileUpgrade.Open(source, temp.Path,
            availableBytes: _ => long.MaxValue, beforePublish: () =>
            {
                string staging = Assert.Single(Directory.EnumerateDirectories(temp.Path, "legacy.1.2.0.pending-*"));
                Directory.Move(staging, interrupted); // Leave the staged data behind the normal exception cleanup.
                throw stop;
            }).Dispose()));
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        string snapshot = Path.Combine(interrupted, ProfileUpgrade.SnapshotDirectoryName);
        Assert.True(File.Exists(Path.Combine(snapshot, ProfileSnapshot.DataName, "legacy-data.txt")));

        string foreign = Directory.CreateDirectory(prefix + Guid.NewGuid().ToString("N")).FullName;
        File.WriteAllText(Path.Combine(foreign, "keep.txt"), "foreign");
        // Even a copy of the marker doesn't confer ownership of a different staging directory.
        foreach (string file in Directory.EnumerateFiles(interrupted))
            File.Copy(file, Path.Combine(foreign, Path.GetFileName(file)));

        using ProfileLease upgraded = ProfileUpgrade.Open(source, temp.Path,
            availableBytes: _ => Directory.Exists(interrupted) ? 0 : long.MaxValue);
        Assert.False(Directory.Exists(interrupted));
        Assert.Equal("foreign", File.ReadAllText(Path.Combine(foreign, "keep.txt")));
        Assert.Equal(LegacyPayload, File.ReadAllText(Path.Combine(source, "legacy-data.txt")));
        Assert.Equal(LegacyPayload, File.ReadAllText(Path.Combine(upgraded.ProfileDirectory, "legacy-data.txt")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UpgradeKeepsWholeLegacyProfileUntouched(bool directoryCollision, bool hasProtocol)
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy")).FullName;
        if (hasProtocol)
        {
            using ProfileLease legacy = ProfileLease.Acquire(source);
        }
        File.WriteAllText(Path.Combine(source, "settings.json"), "{}");
        string[] members = new[] { LegacyEpochName, StorageRelocationOwnership.EpochName }
            .Select(name => directoryCollision ? Path.Combine(name, "data.txt") : name).ToArray();
        foreach (string member in members)
        {
            string path = Path.Combine(source, member);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, LegacyPayload);
        }
        var before = Inventory(source);

        Assert.Throws<ProfileCopySpaceException>(() => ProfileUpgrade.Open(source, temp.Path, availableBytes: _ => 0));
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Empty(Directory.EnumerateDirectories(temp.Path, "*.pending-*"));
        Assert.Equal(before, Inventory(source));

        using CancellationTokenSource canceled = new();
        Assert.ThrowsAny<OperationCanceledException>(() => ProfileUpgrade.Open(source, temp.Path,
            availableBytes: _ => long.MaxValue, beforePublish: canceled.Cancel, token: canceled.Token));
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Empty(Directory.EnumerateDirectories(temp.Path, "*.pending-*"));
        Assert.Equal(before, Inventory(source));

        using (ProfileLease work = ProfileUpgrade.Open(source, temp.Path, out bool legacyChanged, availableBytes: _ => long.MaxValue))
        {
            Assert.False(legacyChanged);
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(work.ProfileDirectory));
            foreach (string member in members)
            {
                Assert.Equal(LegacyPayload, File.ReadAllText(Path.Combine(backup, ProfileSnapshot.DataName, member)));
                Assert.Equal(LegacyPayload, File.ReadAllText(Path.Combine(work.ProfileDirectory, member)));
            }
            Assert.Null(StorageRelocationOwnership.CurrentEpoch(work.ProfileDirectory));
        }
        Assert.Equal(before, Inventory(source));
    }

    [Fact]
    public void MovingTheRollbackCopyDoesNotBlockACompletedUpgradeOrAdmitAPreparingOne()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy")).FullName;
        File.WriteAllText(Path.Combine(source, "settings.json"), "{}");
        string working;
        string backup;
        Guid generation;
        using (ProfileLease first = ProfileUpgrade.Open(source, temp.Path))
        {
            working = first.ProfileDirectory;
            backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
            generation = ProfileManifest.Read(working)!.Generation;
        }

        string offDrive = Path.Combine(temp.Path, "offline-backup");
        Directory.Move(backup, offDrive);
        Assert.ThrowsAny<IOException>(() => ProfileUpgrade.Open(source, temp.Path).Dispose());
        Assert.Equal(ProfileManifest.Preparing, ProfileManifest.Read(working)!.State);

        Directory.Move(offDrive, backup);
        using (ProfileLease verified = ProfileUpgrade.Open(source, temp.Path))
        {
            ProfileUpgrade.Complete(verified, []);
            File.WriteAllText(Path.Combine(working, "only-in-working-copy.txt"), "keep this");
        }
        Directory.Move(backup, offDrive);

        using ProfileLease reopened = ProfileUpgrade.Open(source, temp.Path);
        Assert.Equal(working, reopened.ProfileDirectory);
        Assert.Equal(generation, ProfileManifest.Read(working)!.Generation);
        Assert.Equal("keep this", File.ReadAllText(Path.Combine(working, "only-in-working-copy.txt")));
        Assert.Null(ProfileUpgrade.SnapshotFor(working));
        Assert.Equal(generation, ProfileSnapshot.Read(offDrive).Profile.Generation);
    }

    [Fact]
    public void MissingRollbackIndexStillBlocksACompletedUpgradeWhenTheDirectoryExists()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy")).FullName;
        File.WriteAllText(Path.Combine(source, "settings.json"), "{}");
        string working;
        string backup;
        using (ProfileLease first = ProfileUpgrade.Open(source, temp.Path))
        {
            working = first.ProfileDirectory;
            backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
            ProfileUpgrade.Complete(first, []);
        }

        File.Delete(Path.Combine(backup, ProfileSnapshot.FileName));
        Assert.True(Directory.Exists(backup));
        Assert.Throws<FileNotFoundException>(() => ProfileUpgrade.Open(source, temp.Path).Dispose());
        Assert.Throws<FileNotFoundException>(() => ProfileUpgrade.Open(working, temp.Path).Dispose());
        Assert.Equal(ProfileManifest.Ready, ProfileManifest.Read(working)!.State);
    }

    [Fact]
    public void UpgradeRespectsExistingLegacyLeaseWithoutChangingSource()
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Path, "legacy");
        using ProfileLease owner = ProfileLease.Acquire(source);
        File.WriteAllText(Path.Combine(source, LegacyEpochName), LegacyPayload);

        IOException error = Assert.Throws<IOException>(() => ProfileUpgrade.Open(source, temp.Path));
        Assert.True(ProfileLease.IsLockConflict(error));
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Equal(LegacyPayload, File.ReadAllText(Path.Combine(source, LegacyEpochName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyTheMatchingOwnerCanReuseOrRotateTheEpoch(bool currentSchema)
    {
        using TempDirectory temp = new();
        using ProfileLease original = ProfileLease.Acquire(Path.Combine(temp.Path, "original"));
        File.WriteAllText(Path.Combine(original.ProfileDirectory, LegacyEpochName), LegacyPayload);
        StorageRelocationOwnership ownership = new(original);
        Assert.Null(ownership.CurrentEpoch());
        original.RunExclusive(() => { ownership.RevokeForProfileCopy(); return true; });
        Assert.False(File.Exists(Path.Combine(original.ProfileDirectory, StorageRelocationOwnership.EpochName)));
        using ProfileAdmissionToken originalWriter = original.Admission.EnterStartupWriter();
        Guid epoch = ownership.OpenPrivateEpoch(originalWriter);
        Assert.Equal<Guid?>(epoch, ownership.CurrentEpoch());

        using ProfileLease copy = ProfileLease.Acquire(Path.Combine(temp.Path, "copy"));
        string path = Path.Combine(copy.ProfileDirectory, StorageRelocationOwnership.EpochName);
        string foreign = currentSchema
            ? File.ReadAllText(Path.Combine(original.ProfileDirectory, StorageRelocationOwnership.EpochName))
            : LegacyPayload;
        File.WriteAllText(path, foreign);
        StorageRelocationOwnership other = new(copy);
        Assert.Null(other.CurrentEpoch());
        copy.RunExclusive(() => { other.RevokeForProfileCopy(); return true; });
        using ProfileAdmissionToken copyWriter = copy.Admission.EnterStartupWriter();
        Assert.ThrowsAny<IOException>(() => other.OpenPrivateEpoch(copyWriter));
        Assert.Equal(foreign, File.ReadAllText(path));

        original.RunExclusive(() => { ownership.RevokeForProfileCopy(); return true; });
        Assert.NotEqual(epoch, ownership.OpenPrivateEpoch(originalWriter));
        Assert.Equal(LegacyPayload, File.ReadAllText(Path.Combine(original.ProfileDirectory, LegacyEpochName)));
    }

    private static (string Name, string? Sha256, DateTime Written)[] Inventory(string root) =>
        Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => (Path.GetRelativePath(root, path),
                Directory.Exists(path) ? null : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
                File.GetLastWriteTimeUtc(path)))
            .ToArray();
}
