using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Secrets;

namespace MeowChan.DesktopTests;

public sealed class DanbooruUserAgentPreferenceTests
{
    [Fact]
    public void ConsentAndRevocationSurviveReopenAndConsentStaysOutOfBackups()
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

            var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, [], []);
            string backup = Path.Combine(root.Path, "snapshot");
            var snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, root.Path, _ => long.MaxValue, default);
            Assert.DoesNotContain(snapshot.Files, file => file.Name == BooruSecretReference.DanbooruUserAgentFileName);
            Assert.False(File.Exists(Path.Combine(backup, ProfileSnapshot.DataName, BooruSecretReference.DanbooruUserAgentFileName)));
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
}
