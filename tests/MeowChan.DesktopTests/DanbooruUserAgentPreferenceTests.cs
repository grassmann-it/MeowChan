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
    [InlineData(false)]
    [InlineData(true)]
    public void SnapshotsExcludeConsent(bool upgrade)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(Path.Combine(root.Path, "profile"));
        new DanbooruUserAgentPreference(lease, new object()).SetUserId("42");

        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, [], []);
        string backup = Path.Combine(root.Path, "snapshot");
        var snapshot = upgrade
            ? ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, root.Path, _ => long.MaxValue, default)
            : ProfileSnapshot.CaptureManual(lease, backup, manifest, root.Path, _ => long.MaxValue, default);
        Assert.DoesNotContain(snapshot.Files, file => file.Name == BooruSecretReference.DanbooruUserAgentFileName);
        Assert.False(File.Exists(Path.Combine(backup, ProfileSnapshot.DataName, BooruSecretReference.DanbooruUserAgentFileName)));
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
    public void OpeningLegacyConsentLeavesItUntouchedUntilANewChoice()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        string path = Path.Combine(root.Path, BooruSecretReference.DanbooruUserAgentFileName);
        const string legacy = "\"42\"";
        File.WriteAllText(path, legacy);

        DanbooruUserAgentPreference preference = new(lease, new object());
        Assert.Null(preference.UserId);
        Assert.Equal(legacy, File.ReadAllText(path));
        preference.SetUserId("42");
        Assert.Equal("42", new DanbooruUserAgentPreference(lease, new object()).UserId);
    }
}
