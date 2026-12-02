using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class StorageRelocationStartupHostTests
{
    [Fact]
    public async Task ScheduledBackupWaitsForInterruptedSwitchThenRestoresConsistentReferences()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string sourceRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "A")).FullName;
        string targetRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "B")).FullName;
        new Config { DownloadPath = targetRoot, MinimumFreeSpaceGiB = 0, AutomaticUpdateChecks = false,
            DownloadsPaused = true, SaveUrlsOnExit = false }.SaveConfig(profile);
        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        string source = ArchiveCleanupFixtures.DirectoryFor(sourceRoot, thread);
        const string name = "image.bin", mediaId = "41";
        await ArchiveCleanupFixtures.AssetsAsync(source, new ArchiveCleanupFixtures.Asset(mediaId, "original", name, name, [21, 33]));
        MediaAssetReference asset = Assert.Single((await MediaAssetReader.OpenAsync(source)).GetPage());
        await ArchiveCleanupFixtures.RegisterAsync(profile, sourceRoot, thread);
        string target;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            ProfileUpgrade.Complete(lease, [sourceRoot, targetRoot]);
            using (ProfileAdmissionToken startup = lease.Admission.EnterStartupWriter())
                ProfileSnapshotRequest.Schedule(lease, startup);

            PrivateTagStore tags = new(profile, lease);
            Assert.True(LocalMediaObservation.TryCreate(thread, source, name, asset.AssetId, asset.Length, asset.Sha256,
                out LocalMediaObservation? observation));
            tags.SetMediaSubjects(tags.Define("local").Tag, [new MediaTagSubject.Local(observation!, null)], assigned: true);
            TagQueueStore queue = new(profile, lease);
            Assert.Equal(1, queue.Add([new(thread, source, asset.AssetId, asset.Sha256.ToLowerInvariant(), asset.Length,
                mediaId, "original", null, null, null, null, false, name, name, SavedMediaKind.Other,
                TagQueueState.Open, DateTimeOffset.UtcNow)]).Added);
            target = SeedLegacySwitch(lease, new(targetRoot, StorageRelocationScope.SelectedThreads, [thread],
                PreviousRoot: sourceRoot), thread, source, Guid.NewGuid(), name);
            Assert.Equal(source, Assert.Single(tags.ReadSnapshot().LocalRegistry.Occurrences).Locator.Directory);
            Assert.Equal(source, Assert.Single(queue.Read().Items).Directory);
        }
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile))
            Assert.Equal(target, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));

        await using (DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true))
        {
            Assert.True(host.ProfileBackupDeferred);
            Assert.Empty(ProfileSnapshotRequest.ReadStatus(host.ProfileDirectory).Entries);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.True(host.CatalogReadable);
            Assert.Equal(target, Assert.Single((await host.LoadTagQueueAsync()).Items).Directory);
            Assert.Equal(target, Assert.Single(host.GetPrivateTagSnapshot().Snapshot!.LocalRegistry.Occurrences).Locator.Directory);
            ProfileSnapshotStatus pending = await host.ReadProfileBackupsAsync();
            Assert.True(pending.Pending);
            Assert.Empty(pending.Entries);
        }

        await using (DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true))
        {
            Assert.False(host.ProfileBackupDeferred);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(DesktopSessionState.Ready, host.State);
            ProfileSnapshotStatus done = await host.ReadProfileBackupsAsync();
            Assert.False(done.Pending);
            string backup = Assert.Single(done.Entries).Path;
            string restored = Path.Combine(temp.Path, "restored");
            ProfileSnapshot.Read(backup).Restore(backup, restored);
            Assert.False(File.Exists(Path.Combine(restored, StorageRelocationJournal.FileName)));
            await using DesktopSessionHost recovered = new(restored, providers: []);
            await recovered.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(DesktopSessionState.Ready, recovered.State);
            await using ArchiveReader reader = await recovered.OpenArchiveReaderAsync();
            Assert.Equal(target, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
            Assert.Equal(target, Assert.Single((await recovered.LoadTagQueueAsync()).Items).Directory);
            Assert.Equal(target, Assert.Single(recovered.GetPrivateTagSnapshot().Snapshot!.LocalRegistry.Occurrences).Locator.Directory);
        }
    }

    [Fact]
    public async Task UpgradedLegacyProfileWithOrdinaryJournalNamedDirectoryPublishesReadableArchive()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "legacy");
        string downloads = Directory.CreateDirectory(Path.Combine(temp.Path, "downloads")).FullName;
        new Config { DownloadPath = downloads, AutomaticUpdateChecks = false, DownloadsPaused = true,
            SaveUrlsOnExit = false }.SaveConfig(profile);
        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        await ArchiveCleanupFixtures.RegisterAsync(profile, downloads, thread);
        string directory = Directory.CreateDirectory(Path.Combine(profile, StorageRelocationJournal.FileName)).FullName;
        File.WriteAllText(Path.Combine(directory, "notes.txt"), "keep");
        Assert.Null(ProfileManifest.Read(profile));

        await using DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true);
        Assert.NotEqual(profile, host.ProfileDirectory);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(host.StartupError);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.True(host.CatalogReadable);
        Assert.Null(await Assert.IsType<StorageRelocationService>(host.StorageRelocation).GetStatusAsync());
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        Assert.Single(await reader.GetMediaDirectoriesAsync(thread));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(host.ProfileDirectory, StorageRelocationJournal.FileName, "notes.txt")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(directory, "notes.txt")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LongTagQueuePathSurvivesRelocationAndLegacySwitchReplay(bool interrupted, bool privateTagsAlreadySwitched)
    {
        if (!OperatingSystem.IsLinux()) return; // Exercise a path beyond 1024 on a filesystem that accepts it.
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string sourceRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "A")).FullName;
        string targetRoot = Path.Combine(temp.Path, "B");
        while (targetRoot.Length < 999)
            targetRoot = Path.Combine(targetRoot, new string('b', Math.Min(120, 999 - targetRoot.Length)));
        Directory.CreateDirectory(targetRoot);
        new Config { DownloadPath = targetRoot, MinimumFreeSpaceGiB = 0, AutomaticUpdateChecks = false,
            DownloadsPaused = true, SaveUrlsOnExit = false }.SaveConfig(profile);

        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        string source = ArchiveCleanupFixtures.DirectoryFor(sourceRoot, thread);
        const string name = "image.bin";
        const string mediaId = "41";
        byte[] bytes = [21, 33, 89, 144];
        await ArchiveCleanupFixtures.AssetsAsync(source, new ArchiveCleanupFixtures.Asset(mediaId, "original", name, name, bytes));
        MediaAssetReference asset = Assert.Single((await MediaAssetReader.OpenAsync(source)).GetPage());
        await ArchiveCleanupFixtures.RegisterAsync(profile, sourceRoot, thread);
        StorageRelocationRequest request = new(targetRoot, StorageRelocationScope.SelectedThreads, [thread], PreviousRoot: sourceRoot);
        Guid operation = Guid.NewGuid();
        string? target = null;
        TagQueueSnapshot queueBefore;
        PrivateTagStoreSnapshot tagsBefore;
        string queueFile = Path.Combine(profile, TagQueueStore.FileName);
        string tagFile = Path.Combine(profile, PrivateTagStore.FileName);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            if (interrupted)
                target = SeedLegacySwitch(lease, request, thread, source, operation, name);

            PrivateTagStore tags = new(profile, lease);
            Assert.True(LocalMediaObservation.TryCreate(thread, privateTagsAlreadySwitched ? target : source, name,
                asset.AssetId, asset.Length, asset.Sha256, out LocalMediaObservation? observation));
            tags.SetMediaSubjects(tags.Define("local").Tag, [new MediaTagSubject.Local(observation!, null)], assigned: true);
            tagsBefore = tags.ReadSnapshot();

            TagQueueStore queue = new(profile, lease);
            TagQueueItem item = new(thread, source, asset.AssetId, asset.Sha256.ToLowerInvariant(), asset.Length,
                mediaId, "original", null, null, null, null, false, name, name, SavedMediaKind.Other,
                TagQueueState.Open, DateTimeOffset.UtcNow);
            Assert.Equal(2, queue.Add([item, item with { Thread = ArchiveCleanupFixtures.Id("43") }]).Added);
            queue.CreateGroup("Work list", [item.Key]);
            queueBefore = queue.SetStates([new(item.Key, TagQueueState.Skipped)], DateTimeOffset.UtcNow, TagQueueCursorTarget.At(1));
        }

        byte[] originalQueue = File.ReadAllBytes(queueFile);
        byte[] originalTags = File.ReadAllBytes(tagFile);
        byte[] manifest = File.ReadAllBytes(Path.Combine(source, MediaStore.ManifestFileName));
        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            byte[]? queueAtCatalogPublication = null;
            host.CatalogReadableChanged += () => queueAtCatalogPublication = File.ReadAllBytes(queueFile);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(host.StartupError);
            Assert.True(host.CatalogReadable);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            if (start == 0 && !interrupted)
            {
                Assert.True((await service.PreviewAsync(request)).CanStart);
                StorageRelocationStatus moved = await service.StartAsync(request).WaitAsync(TimeSpan.FromSeconds(45));
                Assert.Equal(StorageRelocationState.Completed, moved.State);
                operation = moved.OperationId;
            }
            StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
            Assert.Equal(operation, status.OperationId);
            Assert.True(status.SwitchedBytes > bytes.Length);
            Assert.Equal(status.CopiedBytes, status.SwitchedBytes);
            Assert.False(status.ReleaseRequested);

            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            string directory = Assert.Single(await reader.GetMediaDirectoriesAsync(thread));
            target ??= directory;
            Assert.Equal(target, directory);
            Assert.Equal(targetRoot, Path.GetDirectoryName(directory));
            Assert.True(directory.Length > 1024, directory);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory, name)));
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(source, name)));
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(directory, MediaStore.ManifestFileName)));
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(source, MediaStore.ManifestFileName)));

            TagQueueSnapshot queueAfter = await host.LoadTagQueueAsync();
            Assert.Equal(queueBefore.Revision + 1, queueAfter.Revision);
            Assert.Equal(queueBefore.Cursor, queueAfter.Cursor);
            Assert.Equal(Assert.Single(queueBefore.Groups).Id, Assert.Single(queueAfter.Groups).Id);
            Assert.Equal(new[] { queueBefore.Items[0] with { Directory = directory }, queueBefore.Items[1] }, queueAfter.Items.ToArray());
            Assert.Equal(originalQueue, File.ReadAllBytes(queueFile + ".bak"));
            if (interrupted || start != 0)
                Assert.Equal(File.ReadAllBytes(queueFile), queueAtCatalogPublication);

            PrivateTagStoreSnapshot tagsAfter = Assert.IsType<PrivateTagStoreSnapshot>(host.GetPrivateTagSnapshot().Snapshot);
            Assert.Equal(tagsBefore.Revision + (privateTagsAlreadySwitched ? 0 : 1), tagsAfter.Revision);
            Assert.Equal(Assert.Single(tagsBefore.LocalAssignments), Assert.Single(tagsAfter.LocalAssignments));
            LocalMediaOccurrence occurrence = Assert.Single(tagsAfter.LocalRegistry.Occurrences);
            Assert.Equal(Assert.Single(tagsBefore.LocalRegistry.Occurrences).Id, occurrence.Id);
            Assert.Equal(directory, occurrence.Locator.Directory);
            Assert.Equal(originalTags, File.ReadAllBytes(privateTagsAlreadySwitched ? tagFile : tagFile + ".bak"));
        }
    }

    private static string SeedLegacySwitch(ProfileLease lease, StorageRelocationRequest request, ResourceId thread,
        string source, Guid operation, string name)
    {
        string targetRoot = request.DestinationRoot;
        var stage = new RelocationStage(Guid.NewGuid(), source, StorageRelocationPaths.DirectoryIdentity(source).RelocationToken,
            "", [thread], [], [], [], [DescribeFile(name), DescribeFile(MediaStore.ManifestFileName)], [name], Copied: true, Switching: true);
        string target = Directory.CreateDirectory(stage.Target(targetRoot)).FullName;
        foreach (RelocationFile file in stage.Files)
            File.Copy(Path.Combine(source, file.Name), Path.Combine(target, file.Name));
        stage = stage with { TargetIdentity = StorageRelocationPaths.DirectoryIdentity(target).RelocationToken };
        RelocationJournal journal = new(1, operation, request, ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).RelocationToken,
            StorageRelocationPaths.DirectoryIdentity(targetRoot).RelocationToken, new() { [source] = stage.SourceIdentity },
            new([thread], [], [], []), [], stage, StorageRelocationState.Blocked, false,
            [new(StorageRelocationIssueCode.IoFailure, targetRoot, "The relocated tagging queue entry is invalid: directory.")]);
        using ProfileAdmissionToken startup = lease.Admission.EnterStartupWriter();
        new StorageRelocationJournal(lease).Write(journal, startup);
        // The legacy implementation had already committed the archive before refusing the queue entry.
        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(lease.ProfileDirectory, "archive.db"), SqliteOpenMode.ReadWrite);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        ArchiveCatalog.SwitchStorageDirectory(connection, transaction, thread, source, target, stage.Files.Select(file => file.Name).ToHashSet());
        transaction.Commit();
        return target;

        RelocationFile DescribeFile(string file)
        {
            byte[] content = File.ReadAllBytes(Path.Combine(source, file));
            return new(file, content.Length, Convert.ToHexString(SHA256.HashData(content)));
        }
    }
}
