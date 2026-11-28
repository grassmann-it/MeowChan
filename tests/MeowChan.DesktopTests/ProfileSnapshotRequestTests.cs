using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed class ProfileSnapshotRequestTests
{
    [Fact]
    public async Task SchedulingCreatesExactlyOneVerifiedBackupBeforeTheNextHostOpensItsStores()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        string journal = Path.Combine(profile, "unfinished.journal");
        await File.WriteAllTextAsync(journal, "before startup");
        await using (DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.Equal(3, (await host.ReadProfileBackupsAsync()).Retention);
            await host.ScheduleProfileBackupAsync();
            await host.ScheduleProfileBackupAsync();
            ProfileSnapshotStatus pending = await host.ReadProfileBackupsAsync();
            Assert.True(pending.Pending);
            Assert.Empty(pending.Entries);
        }

        int opened = 0;
        await using (DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true,
            sessionStoreFactory: (directory, lease) =>
            {
                opened++;
                ProfileSnapshotStatus completed = ProfileSnapshotRequest.ReadStatus(directory);
                Assert.False(completed.Pending);
                ProfileSnapshotEntry backup = Assert.Single(completed.Entries);
                Assert.True(backup.Bytes > 0);
                Assert.False(backup.BeforeUpgrade);
                ProfileSnapshot snapshot = ProfileSnapshot.Read(backup.Path);
                snapshot.VerifyData(backup.Path);
                string restored = Path.Combine(root.Path, "restored");
                snapshot.Restore(backup.Path, restored);
                Assert.Equal("before startup", File.ReadAllText(Path.Combine(restored, "unfinished.journal")));
                Assert.False(ProfileSnapshotRequest.ReadStatus(restored).Pending);
                return new SessionStore(directory, lease);
            }))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
        }
        Assert.Equal(1, opened);
        using ProfileLease reopened = ProfileUpgrade.Open(profile, root.Path);
        Assert.Single(ProfileSnapshotRequest.ReadStatus(reopened.ProfileDirectory).Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LowSpaceOrCancellationLeavesTheProfileAndRequestUntouched(bool cancel)
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile);
        string settings = Path.Combine(profile, "settings.json");
        byte[] original = File.ReadAllBytes(settings);
        using CancellationTokenSource interruption = new();

        var failure = Assert.Throws<ProfileSnapshotRequestException>(() => ProfileUpgrade.Open(profile, root.Path,
            availableBytes: _ => cancel ? long.MaxValue : 0,
            beforePublish: interruption.Cancel, token: interruption.Token));
        Assert.Contains("still pending", failure.Message, StringComparison.Ordinal);
        if (cancel) Assert.IsType<OperationCanceledException>(failure.InnerException);
        else Assert.Contains("insufficient space", failure.InnerException!.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(settings));
        ProfileSnapshotStatus untouched = ProfileSnapshotRequest.ReadStatus(profile);
        Assert.True(untouched.Pending);
        Assert.Empty(untouched.Entries);
        Assert.Empty(Directory.EnumerateDirectories(profile + ".backups"));

        using ProfileLease retry = ProfileUpgrade.Open(profile, root.Path);
        ProfileSnapshotStatus completed = ProfileSnapshotRequest.ReadStatus(retry.ProfileDirectory);
        Assert.False(completed.Pending);
        Assert.Single(completed.Entries);
    }

    [Fact]
    public void AReadyProfileUsesTheCopyWindowOnlyWhenABackupIsScheduled()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Assert.False(App.NeedsProfileCopyWindow(profile));
        Schedule(profile);
        Assert.True(App.NeedsProfileCopyWindow(profile));
        using ProfileLease opened = ProfileUpgrade.Open(profile, root.Path);
        Assert.False(App.NeedsProfileCopyWindow(profile));
    }

    [Fact]
    public void ManualBackupUsesNativePathsAndProtectsThePublishedDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        const string name = "scan:01\\negative.png";
        byte[] content = BooruUiFixtures.Png(7);
        File.WriteAllBytes(Path.Combine(profile, name), content);
        Schedule(profile);

        using ProfileLease opened = ProfileUpgrade.Open(profile, root.Path);
        ProfileSnapshotEntry backup = Assert.Single(ProfileSnapshotRequest.ReadStatus(profile).Entries);
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Assert.Equal(ownerOnly, File.GetUnixFileMode(backup.Path));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup.Path).Restore(backup.Path, restored);
        Assert.Equal(ownerOnly, File.GetUnixFileMode(restored));
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(restored, name)));
    }

    [Fact]
    public void HostCancellationDuringCopyKeepsTheRequestAndDoesNotOpenStores()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        string journal = Path.Combine(profile, "unfinished.journal");
        File.WriteAllBytes(journal, new byte[1024 * 1024]);
        Schedule(profile);
        using CancellationTokenSource interruption = new();
        int opened = 0;

        Assert.Throws<OperationCanceledException>(() => new DesktopSessionHost(profile, providers: [],
            admitProfileUpgrade: true, upgradeCancellation: interruption.Token,
            upgradeProgress: (path, bytes) =>
            {
                if (path == journal && bytes > 0) interruption.Cancel();
            },
            sessionStoreFactory: (directory, lease) =>
            {
                opened++;
                return new SessionStore(directory, lease);
            }));

        Assert.True(interruption.IsCancellationRequested);
        Assert.Equal(0, opened);
        Assert.Equal(1024 * 1024, new FileInfo(journal).Length);
        ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(profile);
        Assert.True(status.Pending);
        Assert.Empty(status.Entries);
        Assert.Empty(Directory.EnumerateDirectories(profile + ".backups"));
    }

    [Fact]
    public void RetryAcceptsAPreviousVersionOneBackupAndRestoresItsPayload()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile);
        Guid request = JsonSerializer.Deserialize<Guid>(File.ReadAllText(Path.Combine(profile, ".meowchan-profile-backup-request")));
        string backup = Path.Combine(profile + ".backups", request.ToString("N"));
        string data = Directory.CreateDirectory(Path.Combine(backup, ProfileSnapshot.DataName)).FullName;
        const string name = "unfinished.journal";
        byte[] content = "data from X06 before the A inventory"u8.ToArray();
        File.WriteAllBytes(Path.Combine(data, name), content);
        File.WriteAllText(Path.Combine(backup, ProfileSnapshot.FileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            SourceDirectory = profile,
            CreatedUtc = DateTimeOffset.UtcNow,
            Profile = ProfileManifest.Read(profile),
            Directories = Array.Empty<string>(),
            Files = new[] { new ProfileSnapshotFile(name, content.Length, Convert.ToHexString(SHA256.HashData(content))) },
            ExternalMedia = (object?)null
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        using ProfileLease retry = ProfileUpgrade.Open(profile, root.Path,
            availableBytes: _ => throw new InvalidOperationException("A published backup must not be recaptured."));
        ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(retry.ProfileDirectory);
        Assert.False(status.Pending);
        Assert.Equal(backup, Assert.Single(status.Entries).Path);

        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(restored, name)));
    }

    [Fact]
    public void RetryAfterPublicationReusesTheVerifiedBackup()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile);
        string incomplete = Directory.CreateDirectory(Path.Combine(profile + ".backups", Guid.NewGuid().ToString("N"))).FullName;
        Assert.Throws<ProfileSnapshotRequestException>(() => ProfileUpgrade.Open(profile, root.Path));
        Directory.Delete(incomplete);
        ProfileSnapshotStatus published = ProfileSnapshotRequest.ReadStatus(profile);
        Assert.True(published.Pending);
        string backup = Assert.Single(published.Entries).Path;

        using ProfileLease retry = ProfileUpgrade.Open(profile, root.Path,
            availableBytes: _ => throw new InvalidOperationException("A published backup must not be recaptured."));
        ProfileSnapshotStatus completed = ProfileSnapshotRequest.ReadStatus(retry.ProfileDirectory);
        Assert.False(completed.Pending);
        Assert.Equal(backup, Assert.Single(completed.Entries).Path);
    }

    [Fact]
    public void RetentionAppliesOnlyToManualBackupsWhenStartupRedirectsToTheWorkingProfile()
    {
        using TempDirectory root = new();
        string legacy = CreateProfile(root.Path, legacy: true);
        Schedule(legacy);
        string profile;
        string beforeUpgrade;
        using (ProfileLease upgraded = ProfileUpgrade.Open(legacy, root.Path))
        {
            profile = upgraded.ProfileDirectory;
            Assert.NotEqual(legacy, profile);
            beforeUpgrade = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(profile));
            Assert.True(ProfileSnapshotRequest.ReadStatus(legacy).Pending);
            Assert.Empty(ProfileSnapshotRequest.ReadStatus(legacy).Entries);
            using ProfileAdmissionToken admission = upgraded.Admission.EnterStartupWriter();
            Assert.Throws<ArgumentOutOfRangeException>(() => ProfileSnapshotRequest.SetRetention(upgraded, admission, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProfileSnapshotRequest.SetRetention(upgraded, admission, 21));
            ProfileSnapshotRequest.SetRetention(upgraded, admission, 20);
            Assert.Equal(20, ProfileSnapshotRequest.ReadStatus(profile).Retention);
        }

        Schedule(profile);
        using (ProfileLease preparing = ProfileUpgrade.Open(legacy, root.Path))
        {
            Assert.Equal(ProfileManifest.Preparing, ProfileManifest.Read(profile)?.State);
            ProfileSnapshotStatus deferred = ProfileSnapshotRequest.ReadStatus(profile);
            Assert.True(deferred.Pending);
            Assert.True(Assert.Single(deferred.Entries).BeforeUpgrade);
            ProfileUpgrade.Complete(preparing, []);
        }
        using (ProfileUpgrade.Open(legacy, root.Path)) { }
        ProfileSnapshotStatus first = ProfileSnapshotRequest.ReadStatus(profile);
        string firstManual = Assert.Single(first.Entries, entry => !entry.BeforeUpgrade).Path;

        Schedule(profile, retention: 1);
        using ProfileLease restarted = ProfileUpgrade.Open(legacy, root.Path);
        ProfileSnapshotStatus second = ProfileSnapshotRequest.ReadStatus(restarted.ProfileDirectory);
        Assert.False(second.Pending);
        Assert.Equal(1, second.Retention);
        Assert.Equal(2, second.Entries.Count);
        Assert.Equal(beforeUpgrade, Assert.Single(second.Entries, entry => entry.BeforeUpgrade).Path);
        Assert.NotEqual(firstManual, Assert.Single(second.Entries, entry => !entry.BeforeUpgrade).Path);
        Assert.False(Directory.Exists(firstManual));
        ProfileSnapshot.Read(beforeUpgrade).VerifyData(beforeUpgrade);
    }

    [Legacy113WriterFact]
    public async Task AManualSnapshotOfReadyLegacyCompatibleDataReopensWithTheReleasedWriter()
    {
        using TempDirectory root = new();
        string legacy = Path.Combine(root.Path, "legacy");
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        const string name = "original.png";
        byte[] original = BooruUiFixtures.Png(5);
        await File.WriteAllBytesAsync(Path.Combine(downloads, name), original);
        using Legacy113ProfileWriter released = new();
        await released.WriteAsync(legacy, downloads, name);
        await released.WriteTabsAsync(legacy, draft: false);
        using (ProfileLease lease = ProfileLease.Acquire(legacy))
            ProfileUpgrade.Complete(lease, []);
        Schedule(legacy);

        using ProfileLease opened = ProfileUpgrade.Open(legacy, downloads);
        Assert.Equal(legacy, opened.ProfileDirectory);
        ProfileSnapshotEntry backup = Assert.Single(ProfileSnapshotRequest.ReadStatus(legacy).Entries);
        Assert.False(backup.BeforeUpgrade);
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup.Path).Restore(backup.Path, restored);
        released.CheckAndEdit(restored, downloads, name, edit: true);
        released.CheckAndEdit(restored, downloads, name, edit: false);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(downloads, name)));
    }

    private static string CreateProfile(string parent, bool legacy)
    {
        string profile = Path.Combine(parent, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        Config settings = Config.LoadConfig(profile, lease);
        settings.DownloadPath = Path.Combine(profile, "downloads");
        settings.AutomaticUpdateChecks = false;
        settings.SaveConfig(profile);
        if (!legacy) ProfileUpgrade.Complete(lease, []);
        return profile;
    }

    private static void Schedule(string profile, int? retention = null)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
        if (retention is { } limit) ProfileSnapshotRequest.SetRetention(lease, admission, limit);
        ProfileSnapshotRequest.Schedule(lease, admission);
    }
}
