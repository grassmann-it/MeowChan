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

        List<Exception> failures = [];
        ProfileLease Open() => ProfileUpgrade.Open(profile, root.Path,
            availableBytes: _ => cancel ? long.MaxValue : 0, beforePublish: interruption.Cancel,
            token: interruption.Token, backupFailed: failures.Add);
        if (cancel)
        {
            Assert.Throws<OperationCanceledException>(() => { using ProfileLease lease = Open(); });
            Assert.Empty(failures);
        }
        else
        {
            using ProfileLease opened = Open();
            Assert.Equal(profile, opened.ProfileDirectory);
            Assert.Contains("insufficient space", Assert.IsType<IOException>(Assert.Single(failures)).Message,
                StringComparison.Ordinal);
        }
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
    public void AnUnexpectedSpaceProbeFailureStillOpensTheProfileAndKeepsTheRequest()
    {
        // DriveInfo throws ArgumentException for UNC paths on Windows; a backup must never block the start.
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile);
        List<Exception> failures = [];
        using (ProfileLease opened = ProfileUpgrade.Open(profile, root.Path,
            availableBytes: _ => throw new ArgumentException("UNC paths have no drive."), backupFailed: failures.Add))
        {
            Assert.Equal(profile, opened.ProfileDirectory);
        }
        Assert.IsType<ArgumentException>(Assert.Single(failures));
        Assert.True(ProfileSnapshotRequest.ReadStatus(profile).Pending);
    }

    [Fact]
    public void AReadyProfileHasStartupBackupWorkOnlyWhenABackupIsScheduled()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Assert.Equal(ProfileUpgrade.StartupWork.Open, ProfileUpgrade.StartupWorkFor(profile));
        Schedule(profile);
        Assert.Equal(ProfileUpgrade.StartupWork.Backup, ProfileUpgrade.StartupWorkFor(profile));
        using ProfileLease opened = ProfileUpgrade.Open(profile, root.Path);
        Assert.Equal(ProfileUpgrade.StartupWork.Open, ProfileUpgrade.StartupWorkFor(profile));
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
    public void ManualBackupSkipsTheLegacyDefaultWhenSettingsOmitDownloadPath()
    {
        using TempDirectory home = new();
        string profile = Path.Combine(home.Path, "Downloads");
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            File.WriteAllText(Path.Combine(profile, "settings.json"), "{}");
            ProfileUpgrade.Complete(lease, []);
        }
        string legacyDefault = Directory.CreateDirectory(Path.Combine(profile, "oChan")).FullName;
        string file = Path.Combine(legacyDefault, "large.bin");
        using (FileStream media = File.Create(file)) media.SetLength(1L << 30);
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(legacyDefault, "offline"), Path.Combine(home.Path, "missing"));
        Schedule(profile);

        using ProfileLease opened = ProfileUpgrade.Open(profile, legacyDefault, availableBytes: _ => 1024 * 1024,
            progress: (path, _) => Assert.False(path.StartsWith(legacyDefault + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
        var status = ProfileSnapshotRequest.ReadStatus(opened.ProfileDirectory);
        Assert.False(status.Pending);
        string backup = Assert.Single(status.Entries).Path;
        Assert.False(Directory.Exists(Path.Combine(backup, "data", "oChan")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(backup, "data", "settings.json")));
        Assert.Equal(1L << 30, new FileInfo(file).Length);
    }

    [Theory]
    [InlineData("saved_urls.json", "{\"DownloadDirectories\":{\"watch\":{0}}}")]
    [InlineData("booru-catalog.json", "{\"posts\":[{\"localPath\":{0}}]}")]
    [InlineData("private-tags.json", "{\"LocalOccurrences\":[{\"Directory\":{0}}]}")]
    [InlineData("local-imports.json", "{\"Batches\":[{\"Directory\":{0}}]}")]
    [InlineData("tag-queue.json", "{\"Items\":[{\"Directory\":{0}}]}")]
    public void ManualBackupSkipsDirectoryTargetsFromProfileDocuments(string document, string template)
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        File.WriteAllText(Path.Combine(profile, "settings.json"),
            JsonSerializer.Serialize(new { DownloadPath = Path.Combine(root.Path, "external") }));
        string media = Directory.CreateDirectory(Path.Combine(profile, "old-target")).FullName;
        using (FileStream large = File.Create(Path.Combine(media, "large.bin"))) large.SetLength(1L << 30);
        File.WriteAllText(Path.Combine(profile, document), template.Replace("{0}", JsonSerializer.Serialize(media), StringComparison.Ordinal));
        Schedule(profile);

        using ProfileLease opened = ProfileUpgrade.Open(profile, root.Path, availableBytes: _ => 1024 * 1024);
        ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(opened.ProfileDirectory);
        Assert.False(status.Pending);
        string backup = Assert.Single(status.Entries).Path;
        Assert.False(Directory.Exists(Path.Combine(backup, "data", "old-target")));
        Assert.True(File.Exists(Path.Combine(backup, "data", document)));
    }

    [Fact]
    public void DownloadExclusionMatchesTheCaseSensitivityOfTheProfileVolume()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: true);
        string actual = Directory.CreateDirectory(Path.Combine(profile, "Downloads")).FullName;
        string configured = Path.Combine(profile, "downloads");
        bool sameDirectory = Directory.Exists(configured);
        File.WriteAllText(Path.Combine(profile, "settings.json"), JsonSerializer.Serialize(new { DownloadPath = configured }));
        File.WriteAllText(Path.Combine(actual, "original.png"), "media");

        using (ProfileLease working = ProfileUpgrade.Open(profile, root.Path))
        {
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            Assert.Equal(!sameDirectory, Directory.Exists(Path.Combine(backup, "data", "Downloads")));
        }

        using (ProfileLease original = ProfileLease.Acquire(profile))
        {
            ProfileUpgrade.Complete(original, []);
            var profileManifest = Assert.IsType<ProfileManifest>(ProfileManifest.Read(profile));
            string backup = Path.Combine(root.Path, "manual");
            var snapshot = ProfileSnapshot.CaptureManual(original, backup, profileManifest, root.Path, _ => long.MaxValue, default);
            Assert.Equal(!sameDirectory, snapshot.Directories.Contains("Downloads", StringComparer.Ordinal));
        }
    }

    [UnixLinksFact]
    public void CaseInsensitiveDownloadExclusionMatchesTheLinkItself()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        string actual = Path.Combine(profile, "Downloads");
        string configured = Path.Combine(profile, "downloads");
        string missingTarget = Path.Combine(root.Path, "offline");
        Directory.CreateSymbolicLink(actual, missingTarget);
        File.WriteAllText(Path.Combine(profile, "settings.json"), JsonSerializer.Serialize(new { DownloadPath = configured }));
        Assert.NotNull(ProfileDirectoryIdentity.TryCaptureEntry(actual));
        Assert.Null(ProfileDirectoryIdentity.TryCapture(actual));

        ProfileDirectoryIdentity? CaptureEntry(string path) =>
            ProfileDirectoryIdentity.TryCaptureEntry(path == configured ? actual : path);

        ProfileSnapshot.CheckProfileTree(profile, root.Path, default, CaptureEntry);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        var manifest = Assert.IsType<ProfileManifest>(ProfileManifest.Read(profile));
        var operation = new ProfileCopyOperation { CaptureEntryIdentity = CaptureEntry };
        string backup = Path.Combine(root.Path, "manual");
        var snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, root.Path, _ => long.MaxValue, operation);
        Assert.DoesNotContain("Downloads", snapshot.Directories);
        Assert.False(Path.Exists(Path.Combine(backup, ProfileSnapshot.DataName, "Downloads")));

        string ordinaryLink = Path.Combine(profile, "ordinary-link");
        Directory.CreateSymbolicLink(ordinaryLink, missingTarget);
        var error = Assert.Throws<ProfileLinkedEntryException>(() =>
            ProfileSnapshot.CheckProfileTree(profile, root.Path, default, CaptureEntry));
        Assert.Equal(ordinaryLink, error.Path);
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
        string request = Path.Combine(profile, ".meowchan-profile-backup-request");
        string savedRequest = Path.Combine(root.Path, "saved-request");
        List<Exception> failures = [];
        using (ProfileUpgrade.Open(profile, root.Path, beforePublish: () =>
        {
            File.Move(request, savedRequest);
            Directory.CreateDirectory(request);
        }, backupFailed: failures.Add)) { }
        Assert.Single(failures);
        Directory.Delete(request);
        File.Move(savedRequest, request);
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
    public async Task ARepeatedBackupLocationFailureDefersTheRequestAndStillOpensStores()
    {
        using TempDirectory root = new();
        string legacy = CreateProfile(root.Path, legacy: true);
        string profile;
        using (ProfileLease upgraded = ProfileUpgrade.Open(legacy, root.Path))
        {
            profile = upgraded.ProfileDirectory;
            ProfileUpgrade.Complete(upgraded, []);
        }
        Schedule(profile);
        string blocked = profile + ".backups";
        await File.WriteAllTextAsync(blocked, "user data");

        int opened = 0;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await using DesktopSessionHost host = new(legacy, providers: [], admitProfileUpgrade: true,
                sessionStoreFactory: (directory, lease) =>
                {
                    opened++;
                    Assert.Equal(profile, directory);
                    return new SessionStore(directory, lease);
                });
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.True(host.ProfileBackupDeferred);
            Assert.True(ProfileSnapshotRequest.HasPending(profile));
        }
        Assert.Equal(2, opened);
        Assert.Equal("user data", await File.ReadAllTextAsync(blocked));

        File.Delete(blocked);
        using ProfileLease retry = ProfileUpgrade.Open(legacy, root.Path);
        ProfileSnapshotStatus completed = ProfileSnapshotRequest.ReadStatus(retry.ProfileDirectory);
        Assert.False(completed.Pending);
        Assert.Single(completed.Entries, entry => !entry.BeforeUpgrade);
    }

    [Fact]
    public void RetentionRemovesOnlySnapshotsOwnedByTheCurrentProfileGeneration()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile, retention: 1);
        using (ProfileUpgrade.Open(profile, root.Path)) { }
        string first = Assert.Single(ProfileSnapshotRequest.ReadStatus(profile).Entries).Path;
        string backups = profile + ".backups";
        string ownedRetired = Path.Combine(backups, ".retired-" + Path.GetFileName(first));
        Directory.Move(first, ownedRetired);
        ProfileSnapshot owned = ProfileSnapshot.Read(ownedRetired);

        string unknownRetired = AddForeign(".retired-0123456789abcdef0123456789abcdef");
        string foreignRetired = AddForeign(".retired-" + Guid.NewGuid().ToString("N"));
        (owned with { Profile = owned.Profile with { ProfileId = Guid.NewGuid() } }).Write(foreignRetired);
        string foreignPublished = AddForeign(Guid.NewGuid().ToString("N"));
        (owned with { Profile = owned.Profile with { Generation = Guid.NewGuid() } }).Write(foreignPublished);

        Schedule(profile);
        Guid request = JsonSerializer.Deserialize<Guid>(File.ReadAllText(Path.Combine(profile, ".meowchan-profile-backup-request")));
        string foreignStaging = AddForeign(".pending-" + request.ToString("N"));
        using ProfileLease restarted = ProfileUpgrade.Open(profile, root.Path);
        ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(profile);
        Assert.False(status.Pending);
        Assert.Equal(request.ToString("N"), Path.GetFileName(Assert.Single(status.Entries).Path));
        Assert.False(Directory.Exists(ownedRetired));
        foreach (string foreign in new[] { unknownRetired, foreignRetired, foreignPublished, foreignStaging })
            Assert.Equal("user data", File.ReadAllText(Path.Combine(foreign, "original.png")));

        string AddForeign(string name)
        {
            string directory = Directory.CreateDirectory(Path.Combine(backups, name)).FullName;
            File.WriteAllText(Path.Combine(directory, "original.png"), "user data");
            return directory;
        }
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
        Assert.Equal(ProfileUpgrade.StartupWork.Upgrade, ProfileUpgrade.StartupWorkFor(legacy));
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
    public async Task AManualSnapshotMigratesBooruTabsAndTheReleasedWriterCanEditTheOtherLegacyData()
    {
        using TempDirectory root = new();
        string legacy = Path.Combine(root.Path, "legacy");
        string downloads = Path.Combine(legacy, "downloads");
        const string name = "original.png";
        byte[] original = BooruUiFixtures.Png(5);
        using Legacy113ProfileWriter released = new();
        await released.WriteAsync(legacy, downloads, name);
        Directory.CreateDirectory(downloads);
        await File.WriteAllBytesAsync(Path.Combine(downloads, name), original);
        string large = Path.Combine(downloads, "large.bin");
        using (FileStream file = File.Create(large)) file.SetLength(1L << 30);
        await released.WriteTabsAsync(legacy, draft: false);
        using (ProfileLease lease = ProfileLease.Acquire(legacy))
            ProfileUpgrade.Complete(lease, []);
        Schedule(legacy);

        long profileBytes = Directory.EnumerateFiles(legacy).Where(path => Path.GetFileName(path) is not
            (".meowchan-profile.lock" or ".ochan-profile.lock" or ".meowchan-profile-backup-request"))
            .Sum(path => new FileInfo(path).Length);
        using ProfileLease opened = ProfileUpgrade.Open(legacy, downloads, availableBytes: _ => 2 * profileBytes);
        Assert.Equal(legacy, opened.ProfileDirectory);
        ProfileSnapshotEntry backup = Assert.Single(ProfileSnapshotRequest.ReadStatus(legacy).Entries);
        Assert.False(backup.BeforeUpgrade);
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup.Path);
        Assert.Equal(profileBytes, snapshot.Files.Sum(file => file.SourceLength ?? file.Length));
        Assert.Equal(snapshot.Files.Sum(file => file.Length), backup.Bytes);
        Assert.Equal(BooruTabDocument.Version, snapshot.Profile.Parts[BooruTabDocument.FileName].Version);
        Assert.False(Directory.Exists(Path.Combine(backup.Path, ProfileSnapshot.DataName, "downloads")));
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup.Path, restored);
        Assert.False(Directory.Exists(Path.Combine(restored, "downloads")));
        Legacy113ProfileWriter.CheckMigratedBooruTabs(restored);
        released.CheckAndEditNonTabData(restored, downloads, name, edit: true);
        released.CheckAndEditNonTabData(restored, downloads, name, edit: false);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(downloads, name)));
        Assert.Equal(1L << 30, new FileInfo(large).Length);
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
