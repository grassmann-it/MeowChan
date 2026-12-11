using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Shared;
using Microsoft.Data.Sqlite;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.DesktopTests;

public sealed class ProfileSnapshotRequestTests
{
    [Theory]
    [InlineData("ordinary file")]
    [InlineData("directory")]
    [InlineData("foreign SQLite")]
    [InlineData("sidecars only")]
    public async Task ForeignMediaJournalNamesSurviveUpgradeScheduledBackupAndRestore(string conflict)
    {
        using TempDirectory folder = new();
        // Keep the manual trial restore over MAX_PATH for the foreign staging
        // journal even when the Windows runner uses a short temp location.
        const int minimumWindowsParentLength = 70;
        string parent = folder.Path;
        if (OperatingSystem.IsWindows() && parent.Length < minimumWindowsParentLength)
            parent = Path.Combine(parent, new string('p', Math.Max(1, minimumWindowsParentLength - parent.Length - 1)));
        string profile = CreateProfile(parent, legacy: true);
        string image = Path.Combine(folder.Path, "import.bmp");
        await File.WriteAllBytesAsync(image, CompressibleBmp());
        Dictionary<string, byte[]> expected = new(StringComparer.Ordinal);
        foreach (string name in new[] { ManagedMediaDatabase.FileName, LegacyTrashStore.FileName })
        {
            string path = Path.Combine(profile, name);
            switch (conflict)
            {
                case "directory":
                    Directory.CreateDirectory(path);
                    await WriteAsync(Path.Combine(name, "personal-data.txt"));
                    break;
                case "foreign SQLite":
                    using (SqliteConnection sqlite = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
                    {
                        sqlite.Open();
                        using SqliteCommand command = sqlite.CreateCommand();
                        command.CommandText = "CREATE TABLE personal_notes (message TEXT); INSERT INTO personal_notes VALUES ('retain');";
                        command.ExecuteNonQuery();
                    }
                    expected.Add(name, await File.ReadAllBytesAsync(path));
                    break;
                case "ordinary file":
                    await WriteAsync(name);
                    break;
            }
            await WriteAsync(name + "-wal");
            await WriteAsync(name + "-shm");
            await WriteAsync(name + "-journal");
        }
        string staging = ".managed-media.sqlite.pending-" + Guid.NewGuid().ToString("N");
        await WriteAsync(staging);
        await WriteAsync(staging + "-journal");

        await using (DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.NotEqual(profile, host.ProfileDirectory);
            await CheckBytesAsync(host.ProfileDirectory);
            ProfileSnapshotEntry upgrade = Assert.Single((await host.ReadProfileBackupsAsync()).Entries);
            Assert.True(upgrade.BeforeUpgrade);
            string oldCopy = Path.Combine(folder.Path, "restored-legacy");
            ProfileSnapshot.Read(upgrade.Path).Restore(upgrade.Path, oldCopy);
            await CheckBytesAsync(oldCopy);
            await host.ScheduleProfileBackupAsync();
        }

        string restored = Path.Combine(folder.Path, "restored-current");
        bool copiedLongTrialJournal = false;
        BackupFailureLog backupLog = new();
        using var logger = new LoggerConfiguration().WriteTo.Sink(backupLog).CreateLogger();
        await using (DesktopSessionHost host = new(profile, providers: [], logger: logger, admitProfileUpgrade: true,
            upgradeProgress: (path, bytes) =>
            {
                if (bytes > 0 && path.Length >= 260 && Path.GetFileName(path) == staging + "-journal"
                    && Path.GetFileName(Path.GetDirectoryName(path))?.StartsWith("trial-restore.pending-", StringComparison.Ordinal) == true)
                    copiedLongTrialJournal = true;
            }))
        {
            await host.StartAsync();
            ProfileSnapshotStatus status = await host.ReadProfileBackupsAsync();
            Assert.False(status.Pending, backupLog.Failure);
            if (OperatingSystem.IsWindows()) Assert.True(copiedLongTrialJournal);
            ProfileSnapshotEntry manual = Assert.Single(status.Entries.Where(entry => !entry.BeforeUpgrade));
            ProfileSnapshot.Read(manual.Path).Restore(manual.Path, restored);
            await CheckBytesAsync(restored);
        }
        await using (DesktopSessionHost clone = new(restored, providers: [], admitProfileUpgrade: true))
        {
            await clone.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, clone.State);
            Assert.Empty(await clone.ReadLegacyTrashAsync());
            InvalidDataException failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
                clone.ImportManagedImagePathAsync(image, default));
            Assert.Contains("already in use", failure.Message, StringComparison.Ordinal);
            await CheckBytesAsync(clone.ProfileDirectory);
        }
        await CheckBytesAsync(profile);

        async Task WriteAsync(string name)
        {
            byte[] data = System.Text.Encoding.UTF8.GetBytes("user data for " + name);
            await File.WriteAllBytesAsync(Path.Combine(profile, name), data);
            expected.Add(name, data);
        }

        async Task CheckBytesAsync(string current)
        {
            foreach ((string name, byte[] bytes) in expected)
                Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(current, name)));
            if (conflict == "sidecars only")
            {
                Assert.False(Path.Exists(Path.Combine(current, ManagedMediaDatabase.FileName)));
                Assert.False(Path.Exists(Path.Combine(current, LegacyTrashStore.FileName)));
            }
        }
    }

    [Fact]
    public void ScheduledBackupInspectsAndRestoresAnchoredBookmarksAndTheirMarkedBackup()
    {
        using TempDirectory folder = new();
        string profile = CreateProfile(folder.Path, legacy: false);
        const string bookmarkName = "post-bookmarks.json";
        PostBookmarkKey key = new(new("4chan", "g", "100"), "102");
        const string text = "Local bookmarked sentence.";
        PostBookmarkTextAnchor anchor = PostBookmarkTextAnchor.Create(text, 0, text.Length)!;
        byte[] markedBytes;

        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            PostBookmarkStore store = new(profile, lease);
            using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
                store.SaveTextAnchorAdmitted(key, anchor, admission);
            Guid operation = Guid.NewGuid();
            string plan = new string('b', 64);
            PrivateStoreBatch batch = store.PrepareAdditiveBatch(operation, plan,
                [new PostBookmark(new PostBookmarkKey(key.Thread, "103"), "imported note")]);
            Assert.Equal(PrivateStoreBatchInspection.ExactAfterWithMarker, store.CommitPreparedBatch(batch));
            markedBytes = File.ReadAllBytes(store.Path);
            File.WriteAllBytes(store.Path + ".bak", markedBytes);
            Assert.Equal(PrivateStoreMarkerRetirementResult.Retired,
                store.RetirePreparedBatchMarker(batch, operation, plan, batch.Fence.Kind, batch.Fence.ExpectedAfter, null));
        }

        Schedule(profile);
        string restored = Path.Combine(folder.Path, "restored");
        using (ProfileLease opened = ProfileUpgrade.Open(profile, folder.Path))
        {
            ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(opened.ProfileDirectory);
            Assert.False(status.Pending);
            var entry = Assert.Single(status.Entries);
            var snapshot = ProfileSnapshot.Read(entry.Path);
            Assert.Equal(new ProfilePartFormat(3, "1.2.0", "1.2.0"), snapshot.Profile.Parts[bookmarkName]);
            Assert.Equal(new ProfilePartFormat(4, "1.2.0", "1.2.0"), snapshot.Profile.Parts[bookmarkName + ".bak"]);
            snapshot.Restore(entry.Path, restored);
        }

        using (ProfileLease restoredLease = ProfileLease.Acquire(restored))
        {
            PostBookmarkSnapshot bookmarks = PostBookmarkStore.ReadOnly(restored, restoredLease);
            Assert.Equal(anchor, bookmarks.Bookmarks.Single(bookmark => bookmark.Key == key).TextAnchor);
        }

        string backup = Path.Combine(restored, bookmarkName + ".bak");
        Assert.Equal(markedBytes, File.ReadAllBytes(backup));
        string future = File.ReadAllText(backup).Replace("\"schemaVersion\":4", "\"schemaVersion\":5", StringComparison.Ordinal);
        File.WriteAllText(backup, future);
        Assert.Throws<InvalidDataException>(() => ProfileManifest.Inspect(restored));
    }

    private sealed class BackupFailureLog : ILogEventSink
    {
        internal string? Failure { get; private set; }

        public void Emit(LogEvent logEvent)
        {
            if (logEvent.MessageTemplate.Text == "The scheduled profile backup failed and will be retried on the next startup."
                && logEvent.Exception is { } error)
                Failure = $"{error.GetType().Name} (HRESULT 0x{error.HResult:X8})";
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnedMediaJournalWithWalDefersBackupAndPreservesTheExistingFiles(bool managed)
    {
        using TempDirectory folder = new();
        string profile = CreateProfile(folder.Path, legacy: false);
        string name = managed ? ManagedMediaDatabase.FileName : LegacyTrashStore.FileName;
        string db = Path.Combine(profile, name);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            if (managed)
            {
                ManagedMediaDatabase.Create(lease, ProfileInstanceIdentity.ReadOrCreateAdmitted(lease, admission).Id);
                ManagedMediaDatabase.PrepareProfileCopy(profile, recover: true);
            }
            else
            {
                string mediaRoot = Path.Combine(folder.Path, "external");
                LegacyTrashSnapshot selection = new(mediaRoot, "root", new(Path.Combine(mediaRoot, "album"), "album", "image.bin"),
                    new(new("volume", "file", null), 1, new string('a', 64), 1));
                LegacyTrashEntry pending = new(Guid.NewGuid(), selection, null, "selection", [],
                    DateTimeOffset.UtcNow, LegacyTrashPhase.Preparing);
                lease.RunStoreWrite(admission, () =>
                {
                    new LegacyTrashStore(lease).Insert(pending);
                    return true;
                });
                LegacyTrashStore.PrepareProfileCopy(profile);
            }
        }
        byte[] before = await File.ReadAllBytesAsync(db);
        byte[] sidecar = "unexpected managed SQLite WAL"u8.ToArray();
        await File.WriteAllBytesAsync(db + "-wal", sidecar);
        Schedule(profile);

        await using DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true);
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        ProfileSnapshotStatus status = await host.ReadProfileBackupsAsync();
        Assert.True(status.Pending);
        Assert.Empty(status.Entries);
        Assert.Equal(before, await File.ReadAllBytesAsync(db));
        Assert.Equal(sidecar, await File.ReadAllBytesAsync(db + "-wal"));
    }

    [Fact]
    public async Task ScheduledBackupRestoresManagedBytesWithoutInheritingExternalTrashAuthority()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        string mediaRoot = Directory.CreateDirectory(Path.Combine(root.Path, "shared-downloads")).FullName;
        string album = Directory.CreateDirectory(Path.Combine(mediaRoot, "album")).FullName;
        string original = Path.Combine(album, "external.bmp");
        byte[] image = CompressibleBmp();
        await File.WriteAllBytesAsync(original, image);

        LegacyTrashEntry parked;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            Config settings = Config.LoadConfig(profile, lease);
            settings.DownloadPath = mediaRoot;
            settings.MinimumFreeSpaceGiB = 0;
            settings.SaveConfig(profile);
            LegacyTrashService trash = new(lease);
            LegacyTrashSnapshot selection = trash.Prepare(mediaRoot, original, Convert.ToHexString(SHA256.HashData(image)),
                image.Length, default);
            parked = trash.Park(selection, "source archive", ["source image"], () => { }, admission, default);
        }

        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        Assert.False(File.Exists(original));
        Assert.Equal(image, await File.ReadAllBytesAsync(payload));
        ManagedMediaEntry compressed;
        ManagedMediaEntry managedTrash;
        string input = Path.Combine(root.Path, "managed.bmp");
        await File.WriteAllBytesAsync(input, image);
        await using (DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            ManagedMediaEntry active = await host.ImportManagedImagePathAsync(input, default);
            compressed = Assert.IsType<ManagedMediaEntry>((await host.CompressManagedImageAsync(active, default)).Entry);
            Assert.True(compressed.IsCompressed);
            managedTrash = await host.MoveManagedImageToTrashAsync(
                await host.ImportManagedImagePathAsync(input, default), default);
            await host.ScheduleProfileBackupAsync();
        }

        await using DesktopSessionHost source = new(profile, providers: [], admitProfileUpgrade: true);
        await source.StartAsync();
        ProfileSnapshotStatus status = await source.ReadProfileBackupsAsync();
        Assert.False(status.Pending);
        ProfileSnapshotEntry backup = Assert.Single(status.Entries);
        Assert.False(backup.BeforeUpgrade);
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup.Path);
        snapshot.VerifyData(backup.Path);
        Assert.Contains(snapshot.Files, file => file.Name == ManagedMediaDatabase.FileName);
        Assert.Contains(snapshot.Files, file => file.Name == LegacyTrashStore.FileName);
        Assert.DoesNotContain(snapshot.Files, file => file.Name.Contains(parked.StageName, StringComparison.Ordinal));
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup.Path, restored);

        using (ProfileLease restoredLease = ProfileLease.Acquire(restored))
        {
            LegacyTrashService restoredTrash = new(restoredLease);
            Assert.Throws<LegacyTrashRecoveryRequiredException>(() => restoredTrash.Prepare(mediaRoot, original,
                parked.Snapshot.Evidence.Sha256, image.Length, default));
        }
        await using DesktopSessionHost clone = new(restored, providers: [], admitProfileUpgrade: true);
        clone.EnableLegacyTrashPurgeForTests();
        await clone.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, clone.State);
        Assert.Equal(mediaRoot, clone.Config.DownloadPath);
        Assert.True(LegacyTrashService.ReadReservedPaths(restored, album).Contains(original));
        Assert.Null(LegacyTrashService.FindByOriginalPath(restored, original));
        Assert.Empty(await clone.ReadLegacyTrashAsync());
        Assert.Empty(await clone.RecoverLegacyTrashAsync());
        await Assert.ThrowsAsync<LegacyTrashRecoveryRequiredException>(() => clone.RestoreLegacyTrashAsync(parked));
        if (clone.CanPurgeLegacyTrash)
            await Assert.ThrowsAsync<LegacyTrashRecoveryRequiredException>(() => clone.PurgeLegacyTrashAsync(parked));
        Assert.Equal(parked.Id, Assert.Single(await source.ReadLegacyTrashAsync()).Id);
        Assert.False(File.Exists(original));
        Assert.Equal(image, await File.ReadAllBytesAsync(payload));

        ManagedMediaEntry retained = Assert.Single(await clone.ListManagedImagesAsync(false, default));
        Assert.Equal(compressed, retained);
        await using Stream opened = await clone.OpenManagedImageAsync(retained, default);
        byte[] decoded = new byte[image.Length];
        await opened.ReadExactlyAsync(decoded);
        Assert.Equal(image, decoded);
        Assert.Equal(managedTrash, Assert.Single(await clone.ListManagedImagesAsync(true, default)));
        await clone.PurgeManagedImageAsync(managedTrash, default);
        Assert.Empty(await clone.ListManagedImagesAsync(true, default));
        Assert.Equal(managedTrash, Assert.Single(await source.ListManagedImagesAsync(true, default)));
        Assert.Equal(image, await File.ReadAllBytesAsync(payload));
    }

    [Fact]
    public async Task AnUnsettledLegacyMoveDefersTheScheduledBackupWithoutBlockingStartup()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        string mediaRoot = Directory.CreateDirectory(Path.Combine(root.Path, "shared-downloads")).FullName;
        string album = Directory.CreateDirectory(Path.Combine(mediaRoot, "album")).FullName;
        string original = Path.Combine(album, "external.bmp");
        byte[] image = CompressibleBmp();
        await File.WriteAllBytesAsync(original, image);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            LegacyTrashService trash = new(lease);
            LegacyTrashSnapshot approved = trash.Prepare(mediaRoot, original, Convert.ToHexString(SHA256.HashData(image)),
                image.Length, default);
            LegacyTrashEntry parked = trash.Park(approved, "source archive", ["source image"], () => { }, admission, default);
            // A crash leaves the completed physical rename and its pre-completion journal phase.
            lease.RunStoreWrite(admission, () =>
            {
                new LegacyTrashStore(lease).Update(parked, parked with { Phase = LegacyTrashPhase.Parking });
                ProfileSnapshotRequest.Schedule(lease, admission);
                return true;
            });
        }

        await using (DesktopSessionHost deferred = new(profile, providers: [], admitProfileUpgrade: true))
        {
            await deferred.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, deferred.State);
            Assert.True((await deferred.ReadProfileBackupsAsync()).Pending);
            Assert.Empty((await deferred.ReadProfileBackupsAsync()).Entries);
            Assert.Equal(LegacyTrashPhase.Parked, Assert.Single(await deferred.RecoverLegacyTrashAsync()).Phase);
        }
        await using DesktopSessionHost settled = new(profile, providers: [], admitProfileUpgrade: true);
        await settled.StartAsync();
        ProfileSnapshotStatus completed = await settled.ReadProfileBackupsAsync();
        Assert.False(completed.Pending);
        Assert.Single(completed.Entries);
        Assert.False(File.Exists(original));
    }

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
    public void FailedBackupPublicationFlushDoesNotRetireThePreviousBackup()
    {
        if (OperatingSystem.IsWindows()) return; // Directory fsync is the POSIX publication barrier.
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile, retention: 1);
        using (ProfileUpgrade.Open(profile, root.Path)) { }
        string first = Assert.Single(ProfileSnapshotRequest.ReadStatus(profile).Entries).Path;

        string nested = Path.Combine("extra", "nested");
        Directory.CreateDirectory(Path.Combine(profile, nested));
        File.WriteAllText(Path.Combine(profile, nested, "payload.txt"), "new data");
        Schedule(profile);
        string backups = profile + ".backups";
        string destination = Path.Combine(backups, RequestId(profile).ToString("N"));
        string? staging = null;
        List<string> flushes = [];
        List<Exception> failures = [];
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            ProfileCopyOperation operation = new(null, null, default)
            {
                BeforeBackupDirectoryFlushForTests = path =>
                {
                    flushes.Add(path);
                    if (path != backups)
                    {
                        staging ??= Assert.Single(Directory.EnumerateDirectories(backups, ".pending-*"));
                        Assert.False(Directory.Exists(destination));
                        return;
                    }
                    Assert.True(Directory.Exists(destination));
                    Assert.True(Directory.Exists(first));
                    throw new IOException("Synthetic backup publication flush failure.");
                }
            };
            ProfileSnapshotRequest.Process(lease, ProfileManifest.Read(profile)!, root.Path, null, null, operation, failures.Add);
        }
        Assert.IsType<IOException>(Assert.Single(failures));
        string staged = Assert.IsType<string>(staging);
        string data = Path.Combine(staged, ProfileSnapshot.DataName);
        string[] directories = ProfileSnapshot.Read(destination).Directories;
        Assert.Contains(nested, directories);
        Assert.Equal(directories.OrderDescending(StringComparer.Ordinal).Select(child => Path.Combine(data, child))
            .Concat(new[] { data, staged, backups }), flushes);
        ProfileSnapshotStatus deferred = ProfileSnapshotRequest.ReadStatus(profile);
        Assert.True(deferred.Pending);
        Assert.Equal(2, deferred.Entries.Count);
        Assert.True(Directory.Exists(first));
        string replacement = Assert.Single(deferred.Entries, entry => entry.Path != first).Path;

        using ProfileLease retry = ProfileUpgrade.Open(profile, root.Path,
            availableBytes: _ => throw new InvalidOperationException("The same snapshot must be reused."));
        ProfileSnapshotStatus completed = ProfileSnapshotRequest.ReadStatus(retry.ProfileDirectory);
        Assert.False(completed.Pending);
        Assert.Equal(replacement, Assert.Single(completed.Entries).Path);
        Assert.False(Directory.Exists(first));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacementRequestKeepsTheOlderRestorableBackupWhenTheNewerPayloadIsInvalid(bool missingPayload)
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        const string payload = "unfinished.journal";
        string live = Path.Combine(profile, payload);
        File.WriteAllText(live, "older copy");
        Schedule(profile, retention: 2);
        using (ProfileUpgrade.Open(profile, root.Path)) { }
        string first = Assert.Single(ProfileSnapshotRequest.ReadStatus(profile).Entries).Path;
        // Make the ordering independent of clock resolution and adjustments.
        ProfileSnapshot previous = ProfileSnapshot.Read(first) with { CreatedUtc = DateTimeOffset.UnixEpoch };
        previous.Write(first);

        File.WriteAllText(live, "interrupted copy");
        Schedule(profile);
        Guid interrupted = RequestId(profile);
        using (ProfileUpgrade.Open(profile, root.Path)) { }
        string backups = profile + ".backups";
        string incomplete = Path.Combine(backups, interrupted.ToString("N"));
        // The published index is intact, but the payload is missing or fails its checksum.
        string damaged = Path.Combine(incomplete, ProfileSnapshot.DataName, payload);
        Assert.Equal("interrupted copy", File.ReadAllText(damaged));
        if (missingPayload) File.Delete(damaged);
        else File.WriteAllText(damaged, "Interrupted copy");
        File.WriteAllText(Path.Combine(profile, ".meowchan-profile-backup-request"), JsonSerializer.Serialize(interrupted));
        string foreign = Directory.CreateDirectory(Path.Combine(backups, Guid.NewGuid().ToString("N"))).FullName;
        (previous with { Profile = previous.Profile with { ProfileId = Guid.NewGuid() } }).Write(foreign);
        string sentinel = Path.Combine(foreign, "keep.txt");
        File.WriteAllText(sentinel, "foreign data");

        List<Exception> failures = [];
        using (ProfileUpgrade.Open(profile, root.Path, backupFailed: failures.Add)) { }
        Assert.IsType<InvalidDataException>(Assert.Single(failures));
        Assert.True(ProfileSnapshotRequest.HasPending(profile));
        previous.VerifyData(first);

        File.WriteAllText(live, "fresh copy");
        Schedule(profile);
        Guid replacement = RequestId(profile);
        Assert.NotEqual(interrupted, replacement);
        failures.Clear();
        using (ProfileUpgrade.Open(profile, root.Path, backupFailed: failures.Add)) { }
        Assert.Empty(failures);
        Assert.False(ProfileSnapshotRequest.HasPending(profile));
        string fresh = Path.Combine(backups, replacement.ToString("N"));
        ProfileSnapshot.Read(fresh).VerifyData(fresh);
        Assert.Equal("fresh copy", File.ReadAllText(Path.Combine(fresh, ProfileSnapshot.DataName, payload)));
        Assert.True(Directory.Exists(incomplete));
        RestoreAndCheck(first, "restore-older", "older copy");
        RestoreAndCheck(fresh, "restore-fresh", "fresh copy");
        Assert.Equal("foreign data", File.ReadAllText(sentinel));

        void RestoreAndCheck(string backup, string target, string expected)
        {
            string restored = Path.Combine(root.Path, target);
            ProfileSnapshot.Read(backup).Restore(backup, restored);
            Assert.Equal(expected, File.ReadAllText(Path.Combine(restored, payload)));
        }
    }

    [Fact]
    public void PermanentParentFlushFailureAllowsTwoDifferentRequestsWithoutRetiringCopies()
    {
        if (OperatingSystem.IsWindows()) return; // Directory fsync is the POSIX publication barrier.
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        Schedule(profile, retention: 1);
        using (ProfileUpgrade.Open(profile, root.Path)) { }
        string first = Assert.Single(ProfileSnapshotRequest.ReadStatus(profile).Entries).Path;
        string backups = profile + ".backups";
        const string payload = "unfinished.journal";
        string live = Path.Combine(profile, payload);
        string parent = Path.GetDirectoryName(backups)!;
        Guid? previous = null;

        foreach (string content in new[] { "first request", "second request" })
        {
            File.WriteAllText(live, content);
            Schedule(profile);
            Guid request = RequestId(profile);
            Assert.NotEqual<Guid?>(previous, request);
            previous = request;
            string destination = Path.Combine(backups, request.ToString("N"));
            List<Exception> failures = [];
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            {
                ProfileCopyOperation operation = new(null, null, default)
                {
                    BeforeBackupDirectoryFlushForTests = path =>
                    {
                        if (path != parent) return;
                        Assert.True(Directory.Exists(destination));
                        Assert.True(Directory.Exists(first));
                        throw new IOException("Permanent parent flush failure.");
                    }
                };
                ProfileSnapshotRequest.Process(lease, ProfileManifest.Read(profile)!, root.Path, null, null, operation, failures.Add);
            }
            Assert.Equal("Permanent parent flush failure.", Assert.IsType<IOException>(Assert.Single(failures)).Message);
            Assert.True(ProfileSnapshotRequest.HasPending(profile));
            Assert.Equal(content, File.ReadAllText(Path.Combine(destination, ProfileSnapshot.DataName, payload)));
            ProfileSnapshot.Read(first).VerifyData(first);
        }
        Assert.Equal(3, ProfileSnapshotRequest.ReadStatus(profile).Entries.Count);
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

    [Theory]
    [InlineData("scoped")]
    [InlineData("global")]
    [InlineData("pending")]
    public void BooruFenceSurvivesSnapshotAndRestoreWithoutOtherEvidence(string fence)
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        BooruPostKey pendingKey = BooruPostKey.FromLegacy("e621", "42");
        BooruPostKey otherKey = BooruPostKey.FromLegacy("e621", "99");
        string scopedName = Path.GetFileName(BooruPendingContentStore.MarkerPath(profile, pendingKey.SourceId, pendingKey.InstanceId));
        string fenceName = fence switch
        {
            "scoped" => scopedName,
            "global" => BooruPendingContentStore.ProcessingFile,
            _ => BooruPendingContentStore.FileName
        };
        string evidence = fence switch
        {
            "scoped" => "{\"Posts\":[\"42\"]}",
            "global" => "1",
            _ => JsonSerializer.Serialize(new[] { new { Post = pendingKey, Fields = BooruPostClaimPresence.Rating } })
        };
        File.WriteAllText(Path.Combine(profile, fenceName), evidence);
        string[] stagingNames = ["." + scopedName + ".tmp", "." + BooruPendingContentStore.ProcessingFile + ".tmp",
            BooruPendingContentStore.TemporaryFileName];
        foreach (string name in stagingNames) File.WriteAllText(Path.Combine(profile, name), "unpublished");

        string backup = Path.Combine(root.Path, "backup");
        ProfileSnapshot snapshot;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            ProfileManifest manifest = Assert.IsType<ProfileManifest>(ProfileManifest.Read(profile));
            snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, root.Path, _ => long.MaxValue, default);
        }
        Assert.Equal(fenceName, Assert.Single(snapshot.Files.Where(file => BooruPendingContentStore.IsPublishedFence(file.Name))).Name);
        foreach (string name in stagingNames) Assert.DoesNotContain(snapshot.Files, file => file.Name == name);

        // Older inventories can list staging files. Verify the checksums but do not restore them.
        byte[] residue = "unpublished"u8.ToArray();
        foreach (string name in stagingNames) File.WriteAllBytes(Path.Combine(backup, ProfileSnapshot.DataName, name), residue);
        ProfileSnapshot older = snapshot with
        {
            Files = snapshot.Files.Concat(stagingNames.Select(name =>
                new ProfileSnapshotFile(name, residue.LongLength, Convert.ToHexString(SHA256.HashData(residue)))))
                .OrderBy(file => file.Name, StringComparer.Ordinal).ToArray()
        };
        string restored = Path.Combine(root.Path, "restored");
        older.RestoreData(backup, restored, default);
        Assert.Equal(evidence, File.ReadAllText(Path.Combine(restored, fenceName)));
        foreach (string name in stagingNames) Assert.False(File.Exists(Path.Combine(restored, name)));
        using ProfileLease restoredLease = ProfileLease.Acquire(restored);
        BooruCatalogStore catalog = new(restored, restoredLease);
        Assert.True(catalog.NeedsContentConfirmation(pendingKey));
        Assert.Equal(fence == "global", catalog.NeedsContentConfirmation(otherKey));

        string legacy = Path.Combine(root.Path, "legacy");
        Assert.Throws<InvalidDataException>(() => older.RestoreData(backup, legacy, default, forLegacy113: true));
        Assert.False(Directory.Exists(legacy));
    }

    [Fact]
    public void ProfileSnapshotRestoreStripsForeignDownloadResumeReceiptsWhileKeepingSourceIntact()
    {
        using TempDirectory root = new();
        string profile = CreateProfile(root.Path, legacy: false);
        string media = Directory.CreateDirectory(Path.Combine(root.Path, "shared-media")).FullName;
        string destination = Path.Combine(media, "video.mp4");
        string resourceUrl = "https://stub.test/g/thread/123";
        MediaDownloadResumeReceipt receipt = new(".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part",
            "rev-1", DownloadVolumeIdentity.Read(media, true) ?? "vol-1", "https://stub.test/media/video.mp4", 2048,
            "\"etag\"", null, new RegularProfileFileIdentity(1, 2, 1024, 10, 0, 10, 0),
            new string('a', 64), ProfileDirectoryIdentity.Capture(profile).RelocationToken,
            DownloadVolumeIdentity.Read(profile, true));

        string backup = Path.Combine(root.Path, "backup");
        ProfileSnapshot snapshot;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            WorkStateStore store = new(profile, lease);
            lease.Admission.CompleteStartup();
            store.CommitIntent(new() { Url = resourceUrl, Generation = 1, OutputRoot = media, Intent = WorkIntent.Watching, IsThread = true });
            Assert.True(store.CommitMedia(new()
            {
                ResourceUrl = resourceUrl, Generation = 1, MediaIdentifier = "video", Variant = "original",
                DestinationPath = destination, TargetVolume = receipt.TargetVolume, DownloadUrl = receipt.ResponseUri,
                Status = MediaWorkStatus.Waiting, ResumeReceipt = receipt
            }));
            ProfileManifest manifest = Assert.IsType<ProfileManifest>(ProfileManifest.Read(profile));
            snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, root.Path, _ => long.MaxValue, default);
            Assert.Equal(receipt, Assert.Single(store.LoadMedia(resourceUrl, 1)).ResumeReceipt);
        }

        string restored = Path.Combine(root.Path, "restored");
        snapshot.RestoreData(backup, restored, default);
        using ProfileLease restoredLease = ProfileLease.Acquire(restored);
        WorkStateStore restoredStore = new(restored, restoredLease);
        MediaWork restoredRow = Assert.Single(restoredStore.LoadMedia(resourceUrl, 1));
        Assert.Null(restoredRow.ResumeReceipt);
        Assert.Equal(destination, restoredRow.DestinationPath);
        Assert.Equal(MediaWorkStatus.Waiting, restoredRow.Status);
    }

    private static byte[] CompressibleBmp()
    {
        const int edge = 256;
        byte[] bytes = new byte[54 + edge * edge * 3];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), edge);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), edge);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(34), bytes.Length - 54);
        return bytes;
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

    private static Guid RequestId(string profile) =>
        JsonSerializer.Deserialize<Guid>(File.ReadAllText(Path.Combine(profile, ".meowchan-profile-backup-request")));
}
