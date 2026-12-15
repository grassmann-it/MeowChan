using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class ProfileSnapshotRetentionTests
{
    [Fact]
    public void RetentionOnlyDeletesVerifiedCopiesWithoutExtraEntries()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using (ProfileLease lease = ProfileLease.Acquire(profile))
            ProfileUpgrade.Complete(lease, []);

        string annotated = Backup();
        string note = Path.Combine(annotated, "Notiz.txt");
        File.WriteAllText(note, "keep");
        string clean = Backup();
        string retired = Retire(Backup());
        string retiredNote = Path.Combine(retired, "Notiz.txt");
        File.WriteAllText(retiredNote, "keep");
        string damaged = Retire(Backup());
        string extra = Path.Combine(damaged, ProfileSnapshot.DataName, "extra");
        File.WriteAllText(extra, "keep");
        string ignoredByProfileInventory = Path.Combine(Backup(), ProfileSnapshot.DataName, ".meowchan-profile.lock");
        File.WriteAllText(ignoredByProfileInventory, "keep");
        string cleanRetired = Retire(Backup());

        string current = Backup(retention: 1);

        Assert.True(Directory.Exists(current));
        Assert.False(Directory.Exists(clean));
        Assert.False(Directory.Exists(cleanRetired));
        foreach (string file in new[] { note, retiredNote, extra, ignoredByProfileInventory })
            Assert.Equal("keep", File.ReadAllText(file));

        string Backup(int retention = ProfileSnapshotRequest.MaximumRetention)
        {
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            using (ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter())
            {
                ProfileSnapshotRequest.SetRetention(lease, admission, retention);
                ProfileSnapshotRequest.Schedule(lease, admission);
            }
            var before = ProfileSnapshotRequest.ReadStatus(profile).Entries.Select(entry => entry.Path).ToHashSet();
            using ProfileLease opened = ProfileUpgrade.Open(profile, Path.Combine(temp.Path, "downloads"));
            var status = ProfileSnapshotRequest.ReadStatus(profile);
            Assert.False(status.Pending);
            return Assert.Single(status.Entries, entry => !before.Contains(entry.Path)).Path;
        }

        static string Retire(string path)
        {
            string retired = Path.Combine(Path.GetDirectoryName(path)!, ".retired-" + Path.GetFileName(path));
            Directory.Move(path, retired);
            return retired;
        }
    }
}
