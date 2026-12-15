using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Secrets;

namespace MeowChan.DesktopTests;

public sealed class DanbooruUserAgentPreferenceTests
{
    [Fact]
    public void ConsentAndRevocationSurviveReopen()
    {
        const string id = "42";
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            DanbooruUserAgentPreference preference = new(lease, new object());
            Assert.Null(preference.UserId);
            Assert.Throws<ArgumentException>(() => preference.SetUserId("01"));
            Assert.Null(preference.UserId);
            preference.SetUserId(id);

            Assert.Equal(id, preference.UserId);
        }

        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            DanbooruUserAgentPreference preference = new(lease, new object());
            Assert.Equal(id, preference.UserId);
            preference.SetUserId(null);
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile);
        Assert.Null(new DanbooruUserAgentPreference(reopened, new object()).UserId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SnapshotsExcludeConsent(bool upgrade, bool alternateSpelling)
    {
        using TempDirectory root = new();
        string profile = Path.Combine(root.Path, "profile");
        string fileName = BooruSecretReference.DanbooruUserAgentFileName;
        using (ProfileLease original = ProfileLease.Acquire(profile))
            new DanbooruUserAgentPreference(original, new object()).SetUserId("42");

        if (alternateSpelling)
        {
            string staging = Path.Combine(profile, "rename-staging");
            File.Move(Path.Combine(profile, fileName), staging);
            fileName = fileName.ToUpperInvariant();
            File.Move(staging, Path.Combine(profile, fileName));
        }
        string pendingName = fileName + ".pending-" + Guid.NewGuid().ToString("N");
        if (alternateSpelling) pendingName = pendingName.ToUpperInvariant();
        File.Copy(Path.Combine(profile, fileName), Path.Combine(profile, pendingName));
        Assert.Contains(fileName, Directory.EnumerateFiles(profile).Select(Path.GetFileName));

        using ProfileLease lease = ProfileLease.Acquire(profile);
        Guid profileId = ProfileInstanceIdentity.TryRead(lease.ProfileDirectory)!.Id;
        var manifest = ProfileManifest.New(profileId, ProfileManifest.Preparing, [], []);
        string backup = Path.Combine(root.Path, "snapshot");
        var snapshot = upgrade
            ? ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, root.Path, _ => long.MaxValue, default)
            : ProfileSnapshot.CaptureManual(lease, backup, manifest, root.Path, _ => long.MaxValue, default);
        Assert.DoesNotContain(snapshot.Files, file => file.Name == fileName || file.Name == pendingName);
        Assert.False(File.Exists(Path.Combine(backup, ProfileSnapshot.DataName, fileName)));
        Assert.False(File.Exists(Path.Combine(backup, ProfileSnapshot.DataName, pendingName)));
        Assert.True(File.Exists(Path.Combine(profile, fileName)));
        Assert.True(File.Exists(Path.Combine(profile, pendingName)));
        if (!alternateSpelling || File.Exists(Path.Combine(profile, BooruSecretReference.DanbooruUserAgentFileName)))
            Assert.Equal("42", new DanbooruUserAgentPreference(lease, new object()).UserId);
    }

    [CaseInsensitiveProfileVolumeFact]
    public void ReopeningThroughAnotherSpellingRetainsConsentInBothDirections()
    {
        using TempDirectory root = new();
        string original = Path.Combine(root.Path, "Parent", "Profile");
        string alternate = Path.Combine(root.Path, "PARENT", "PROFILE");
        string consent = Path.Combine(original, BooruSecretReference.DanbooruUserAgentFileName);
        string v2;
        using (ProfileLease lease = ProfileLease.Acquire(original))
        {
            Guid profileId = ProfileInstanceIdentity.ReadOrCreate(lease).Id;
            v2 = JsonSerializer.Serialize(new
            {
                version = 2, userId = "42", profileId, directoryFingerprint = LegacyDirectoryFingerprint(original)
            });
            File.WriteAllText(consent, v2);
        }

        Assert.True(ProfileDirectoryIdentity.Capture(original).Matches(alternate));
        using (ProfileLease alias = ProfileLease.Acquire(alternate))
        {
            var preference = new DanbooruUserAgentPreference(alias, new object());
            Assert.Equal("42", preference.UserId);
            Assert.Equal(v2, File.ReadAllText(consent));
            preference.SetUserId("73");
        }
        using ProfileLease reopened = ProfileLease.Acquire(original);
        Assert.Equal("73", new DanbooruUserAgentPreference(reopened, new object()).UserId);
    }

    [Fact]
    public void MovingTheSamePhysicalProfileStillRequiresNewConsent()
    {
        using TempDirectory root = new();
        string original = Path.Combine(root.Path, "Profile");
        string moved = Path.Combine(root.Path, "Moved");
        using (ProfileLease lease = ProfileLease.Acquire(original))
            new DanbooruUserAgentPreference(lease, new object()).SetUserId("42");

        var identity = ProfileDirectoryIdentity.Capture(original);
        Directory.Move(original, moved);
        Assert.True(identity.Matches(moved));
        using ProfileLease reopened = ProfileLease.Acquire(moved);
        Assert.Null(new DanbooruUserAgentPreference(reopened, new object()).UserId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualCopyRequiresItsOwnConsentEvenWithTheOriginalProfileIdentity(bool reuseOriginalPath)
    {
        using TempDirectory root = new();
        string original = Path.Combine(root.Path, "profile");
        using (ProfileLease lease = ProfileLease.Acquire(original))
        {
            ProfileInstanceIdentity.ReadOrCreate(lease);
            new DanbooruUserAgentPreference(lease, new object()).SetUserId("42");
        }

        string copy = Directory.CreateDirectory(Path.Combine(root.Path, "copy")).FullName;
        foreach (string file in Directory.GetFiles(original))
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        if (reuseOriginalPath)
        {
            Directory.Move(original, Path.Combine(root.Path, "parked"));
            Directory.Move(copy, original);
            copy = original;
        }

        using (ProfileLease lease = ProfileLease.Acquire(copy))
        {
            DanbooruUserAgentPreference preference = new(lease, new object());
            Assert.Null(preference.UserId);
            preference.SetUserId("73");
        }
        using (ProfileLease reopened = ProfileLease.Acquire(copy))
            Assert.Equal("73", new DanbooruUserAgentPreference(reopened, new object()).UserId);

        if (reuseOriginalPath)
        {
            Directory.Move(copy, Path.Combine(root.Path, "copy"));
            Directory.Move(Path.Combine(root.Path, "parked"), original);
        }
        using ProfileLease source = ProfileLease.Acquire(original);
        Assert.Equal("42", new DanbooruUserAgentPreference(source, new object()).UserId);
    }

    [Fact]
    public void CopyingAnotherProfileIntoTheApprovedDirectoryRequiresNewConsent()
    {
        using TempDirectory root = new();
        string target = Path.Combine(root.Path, "profile-a");
        string source = Path.Combine(root.Path, "profile-b");
        string downloads = Path.Combine(root.Path, "downloads");
        using (ProfileLease lease = ProfileUpgrade.Open(target, downloads))
        {
            ProfileUpgrade.Complete(lease, []);
            new DanbooruUserAgentPreference(lease, new object()).SetUserId("42");
        }
        using (ProfileLease lease = ProfileUpgrade.Open(source, downloads))
            ProfileUpgrade.Complete(lease, []);

        Guid incomingId = ProfileInstanceIdentity.TryRead(source)!.Id;
        Assert.NotEqual(ProfileInstanceIdentity.TryRead(target)!.Id, incomingId);
        string consent = Path.Combine(target, BooruSecretReference.DanbooruUserAgentFileName);
        byte[] previousConsent = File.ReadAllBytes(consent);
        string directoryToken = ProfileDirectoryIdentity.Capture(target).DiscardToken;
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);

        using (ProfileLease lease = ProfileUpgrade.Open(target, downloads))
        {
            Assert.Equal(directoryToken, ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).DiscardToken);
            Assert.Equal(incomingId, ProfileManifest.Read(lease.ProfileDirectory)!.ProfileId);
            DanbooruUserAgentPreference preference = new(lease, new object());
            Assert.Null(preference.UserId);
            Assert.Equal(previousConsent, File.ReadAllBytes(consent));
            preference.SetUserId("73");
        }
        using ProfileLease reopened = ProfileUpgrade.Open(target, downloads);
        Assert.Equal("73", new DanbooruUserAgentPreference(reopened, new object()).UserId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    public void OpeningConsentRequiresAReadableProfileIdentity(string? replacement)
    {
        using TempDirectory profile = new();
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            new DanbooruUserAgentPreference(lease, new object()).SetUserId("42");

        string identity = Path.Combine(profile.Path, ProfileInstanceIdentity.FileName);
        if (replacement is null) File.Delete(identity);
        else File.WriteAllText(identity, replacement);

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        Assert.Null(new DanbooruUserAgentPreference(reopened, new object()).UserId);
        if (replacement is null) Assert.False(File.Exists(identity));
        else Assert.Equal(replacement, File.ReadAllText(identity));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpeningLegacyConsentLeavesItUntouchedUntilANewChoice(bool directoryBound)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        string path = Path.Combine(root.Path, BooruSecretReference.DanbooruUserAgentFileName);
        ProfileInstanceIdentity.ReadOrCreate(lease);
        string legacy = "\"42\"";
        if (directoryBound)
            legacy = JsonSerializer.Serialize(new { version = 1, userId = "42", directoryFingerprint = LegacyDirectoryFingerprint(root.Path) });
        File.WriteAllText(path, legacy);

        DanbooruUserAgentPreference preference = new(lease, new object());
        Assert.Null(preference.UserId);
        Assert.Equal(legacy, File.ReadAllText(path));
        preference.SetUserId("42");
        Assert.Equal("42", new DanbooruUserAgentPreference(lease, new object()).UserId);
    }

    private static string LegacyDirectoryFingerprint(string directory)
    {
        string pathHash = ProfileInstanceIdentity.PathFingerprint(directory);
        string token = ProfileDirectoryIdentity.Capture(directory).DiscardToken;
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(pathHash + ":" + token)));
    }
}

public sealed class CaseInsensitiveProfileVolumeFactAttribute : FactAttribute
{
    public CaseInsensitiveProfileVolumeFactAttribute()
    {
        using TempDirectory root = new();
        Directory.CreateDirectory(Path.Combine(root.Path, "Profile"));
        if (!Directory.Exists(Path.Combine(root.Path, "PROFILE")))
            Skip = "The test profile volume does not support reopening a directory with different casing.";
    }
}
