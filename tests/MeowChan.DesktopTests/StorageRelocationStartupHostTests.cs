using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class StorageRelocationStartupHostTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedGalleryPathSwitchLeavesProfileReadableOnNextStartup(bool interruptedLegacySwitch)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string sourceRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "A")).FullName;
        string targetRoot = Directory.CreateDirectory(Path.Combine(temp.Path, new string('B', 70))).FullName;
        new Config { DownloadPath = targetRoot, MinimumFreeSpaceGiB = 0, AutomaticUpdateChecks = false,
            DownloadsPaused = true, SaveUrlsOnExit = false }.SaveConfig(profile);
        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        string source = ArchiveCleanupFixtures.DirectoryFor(sourceRoot, thread);
        const string name = "image.jpg";
        byte[] content = [21, 33];
        await ArchiveCleanupFixtures.AssetsAsync(source, new ArchiveCleanupFixtures.Asset("41", "original", name, name, content));
        MediaAssetReference asset = Assert.Single((await MediaAssetReader.OpenAsync(source)).GetPage());
        await ArchiveCleanupFixtures.RegisterAsync(profile, sourceRoot, thread);

        string metadata = Path.Combine(profile, ProfileSnapshot.GalleryFileMetadataName);
        byte[] initial = MakeDocument(new string('f', ProfileSnapshot.GalleryFileMetadataMaximumBytes - 1 - MakeDocument("").Length));
        Assert.Equal(ProfileSnapshot.GalleryFileMetadataMaximumBytes - 1, initial.Length);
        Assert.Equal(thread, Assert.Single(GalleryFileMetadataStore.ReadProtectedThreadIds(initial)));
        File.WriteAllBytes(metadata, initial);
        var request = new StorageRelocationRequest(targetRoot, StorageRelocationScope.SelectedThreads, [thread], PreviousRoot: sourceRoot);
        string expectedDirectory = source;
        if (interruptedLegacySwitch)
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            expectedDirectory = SeedLegacySwitch(lease, request, thread, source, Guid.NewGuid(), name,
                failureDetail: "The gallery metadata store is full.");
        }
        else
        {
            await using DesktopSessionHost host = new(profile, providers: []);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(DesktopSessionState.Ready, host.State);
            StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            StorageRelocationStatus blocked = await service.StartAsync(request);
            Assert.Equal(StorageRelocationState.Blocked, blocked.State);
            Assert.Equal(0, blocked.SwitchedBytes);
            Assert.Contains(blocked.Findings, finding => finding.Detail.Contains("gallery metadata", StringComparison.Ordinal));
            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            Assert.Equal(source, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
        }

        for (int startup = 0; startup < 2; startup++)
        {
            await using DesktopSessionHost reopened = new(profile, providers: []);
            await reopened.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reopened.StartupError);
            Assert.Equal(DesktopSessionState.Ready, reopened.State);
            await using ArchiveReader reader = await reopened.OpenArchiveReaderAsync();
            Assert.Equal(expectedDirectory, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
            Assert.Equal(initial, File.ReadAllBytes(metadata));
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(source, name)));
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(expectedDirectory, name)));
            if (interruptedLegacySwitch)
            {
                StorageRelocationService service = Assert.IsType<StorageRelocationService>(reopened.StorageRelocation);
                StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
                Assert.Contains(status.Findings, finding => finding.Code == StorageRelocationIssueCode.ProtectedSource
                    && finding.Detail.Contains("gallery metadata", StringComparison.Ordinal));
            }
        }

        byte[] MakeDocument(string filler) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            entries = new[] { Entry(asset.AssetId, name), Entry(filler, "unrelated.jpg") }
        }, JsonSerializerOptions.Web);

        object Entry(string assetId, string publishedName) => new
        {
            file = new { thread, directory = source, assetId, publishedName, length = asset.Length, sha256 = asset.Sha256 },
            rotation = 90,
            marks = Array.Empty<GalleryVideoMark>()
        };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OversizedCatalogPathSwitchLeavesProfileReadableOnNextStartup(bool booru, bool interruptedLegacySwitch)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string sourceRoot = Directory.CreateDirectory(Path.Combine(temp.Path, "A")).FullName;
        string targetRoot = Directory.CreateDirectory(Path.Combine(temp.Path, new string('B', 95))).FullName;
        new Config { DownloadPath = targetRoot, MinimumFreeSpaceGiB = 0, AutomaticUpdateChecks = false,
            DownloadsPaused = true, SaveUrlsOnExit = false, ImportCatalogLimitMiB = Config.ImportCatalogLimitMiBMinimum,
            BooruCatalogLimitMiB = Config.BooruCatalogMinimumLimitMiB }.SaveConfig(profile);
        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        string source = ArchiveCleanupFixtures.DirectoryFor(sourceRoot, thread);
        Guid batchId = Guid.NewGuid(), itemId = Guid.NewGuid();
        string name = booru ? "image.jpg" : ManualImportIdentity.RequestedFileName(itemId, ".pdf");
        string mediaId = booru ? "41" : ManualImportIdentity.MediaIdentifier(itemId);
        byte[] content = [21, 33];
        await ArchiveCleanupFixtures.AssetsAsync(source, new ArchiveCleanupFixtures.Asset(mediaId, "original", name, name, content));
        MediaAssetReference asset = Assert.Single((await MediaAssetReader.OpenAsync(source)).GetPage());
        await ArchiveCleanupFixtures.RegisterAsync(profile, sourceRoot, thread);
        string catalogPath = Path.Combine(profile, booru ? BooruCatalogStore.FileName : ManualImportCatalogStore.FileName);
        string diagnostic = booru ? "Booru catalog" : "import catalog";
        var request = new StorageRelocationRequest(targetRoot, StorageRelocationScope.AllManaged, IncludeBooru: booru, PreviousRoot: sourceRoot);
        string expectedArchive = source;
        byte[] initial;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            using (ProfileAdmissionToken startup = lease.Admission.EnterStartupWriter())
            {
                if (!booru) SeedImportCatalog(lease, startup);
            }
            BooruPostKey[] posts = [];
            if (booru)
            {
                lease.Admission.CompleteStartup();
                BooruCatalogStore catalog = new(profile, lease);
                for (int id = 1; id <= 48; id++)
                {
                    string postId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    catalog.UpsertPost(new("danbooru", postId, BooruPostClaimPresence.None), DateTimeOffset.UtcNow);
                    catalog.LinkLocalAsset("danbooru", postId, asset.AssetId, asset.Path);
                }
                // Path growth across the selected links exceeds the state-change allowance after the limit is lowered.
                catalog.UpsertPost(new BooruPostClaim("danbooru", "95", BooruPostClaimPresence.Tags)
                {
                    Tags = Enumerable.Range(0, 560).Select(index => new BooruPostClaimTag(
                        FormattableString.Invariant($"{index:D4}") + new string('t', 15_000), BooruPostClaimTagCategory.General)).ToArray()
                }, DateTimeOffset.UtcNow);
                posts = catalog.Read().Posts.Where(post => post.LocalPath != null).Select(post => post.Identity).ToArray();
                Assert.True(catalog.GetUsage().DocumentBytes > BooruCatalogStore.MinimumDocumentLimitBytes);
            }
            initial = File.ReadAllBytes(catalogPath);
            if (interruptedLegacySwitch)
                expectedArchive = SeedLegacySwitch(lease, request, thread, source, Guid.NewGuid(), name,
                    failureDetail: diagnostic, booruPosts: posts, importBatches: booru ? [] : [batchId]);
        }

        if (!interruptedLegacySwitch)
        {
            await using DesktopSessionHost host = new(profile, providers: []);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(DesktopSessionState.Ready, host.State);
            StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            StorageRelocationStatus blocked = await service.StartAsync(request);
            Assert.Equal(StorageRelocationState.Blocked, blocked.State);
            Assert.Equal(0, blocked.SwitchedBytes);
            Assert.Contains(blocked.Findings, finding => finding.Detail.Contains(diagnostic, StringComparison.Ordinal));
            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            Assert.Equal(source, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
        }

        for (int startup = 0; startup < 2; startup++)
        {
            await using DesktopSessionHost host = new(profile, providers: []);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(host.StartupError);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            Assert.Equal(expectedArchive, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
            Assert.Equal(initial, File.ReadAllBytes(catalogPath));
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(source, name)));
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(expectedArchive, name)));
            if (booru)
            {
                var links = host.ReadBooruCatalog()!.Posts.Where(post => post.LocalAssetId != null).ToArray();
                Assert.Equal(48, links.Length);
                Assert.All(links, post => Assert.Equal(asset.Path, post.LocalPath));
            }
            else Assert.Equal(source, host.ReadManualImportCatalog()!.Find(batchId)!.Directory);

            if (interruptedLegacySwitch)
            {
                StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
                StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
                Assert.Contains(status.Findings, finding => finding.Code == StorageRelocationIssueCode.ProtectedSource
                    && finding.Path == source && finding.Detail.Contains(diagnostic, StringComparison.Ordinal));
            }
        }

        void SeedImportCatalog(ProfileLease lease, ProfileAdmissionToken startup)
        {
            var items = new List<ManualImportItem>
            {
                new(itemId, ManualImportItemState.Committed, asset.Sha256.ToLowerInvariant(), asset.Length,
                    "fixture.pdf", SavedMediaKind.Other, ".pdf", asset.AssetId)
            };
            const int fillerCount = 2_500;
            for (int i = 0; i < fillerCount; i++)
                items.Add(new(Guid.NewGuid(), ManualImportItemState.Failed, asset.Sha256.ToLowerInvariant(), asset.Length,
                    "f", SavedMediaKind.Other, ".pdf", Failure: ManualImportFailure.Store));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ManualImportBatch batch = new(batchId, "Fixture import", now, now, ManualImportBatchState.Completed,
                source, null, true, false, [], true, items);
            int remaining = ManualImportCatalogStore.MinimumDocumentLimitBytes - 1
                - ManualImportCatalogStore.Serialize(new(1, [batch])).Length;
            Assert.InRange(remaining, 0, fillerCount * (ManualImportCatalogStore.MaximumNameLength - 1));
            for (int i = 1; i < items.Count && remaining > 0; i++)
            {
                int padding = Math.Min(remaining, ManualImportCatalogStore.MaximumNameLength - 1);
                items[i] = items[i] with { Name = new string('f', 1 + padding) };
                remaining -= padding;
            }
            new ManualImportCatalogStore(profile, lease).PutBatchAdmitted(batch, 0, startup);
            Assert.Equal(ManualImportCatalogStore.MinimumDocumentLimitBytes - 1, new FileInfo(catalogPath).Length);
        }
    }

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
        Guid personId = Guid.NewGuid();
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
            using (var admission = lease.Admission.EnterStoreWriter())
                new MediaPersonStore(profile, lease).SetAdmitted(personId, new(personId, "Alex", null, []),
                    [new MediaTagSubject.Local(observation!, null)], true, 0, admission);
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
            var persons = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());
            Assert.Equal(target, Assert.Single(persons.LocalRegistry.Occurrences).Locator.Directory);
            Assert.Equal(personId, Assert.Single(persons.Assignments).PersonId);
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
            Assert.False(File.Exists(Path.Combine(restored, StorageRelocationJournal.LegacyFileName)));
            await using DesktopSessionHost recovered = new(restored, providers: []);
            await recovered.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(DesktopSessionState.Ready, recovered.State);
            await using ArchiveReader reader = await recovered.OpenArchiveReaderAsync();
            Assert.Equal(target, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
            Assert.Equal(target, Assert.Single((await recovered.LoadTagQueueAsync()).Items).Directory);
            var persons = Assert.IsType<MediaPersonSnapshot>(recovered.GetMediaPersonSnapshot());
            var locator = Assert.Single(persons.LocalRegistry.Occurrences).Locator;
            Assert.Equal(target, locator.Directory);
            Assert.Equal(new byte[] { 21, 33 }, File.ReadAllBytes(Path.Combine(locator.Directory, locator.RequestedFileName)));
            Assert.Equal(personId, Assert.Single(persons.Assignments).PersonId);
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
        string directory = Directory.CreateDirectory(Path.Combine(profile, StorageRelocationJournal.LegacyFileName)).FullName;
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
        Assert.Equal("keep", File.ReadAllText(Path.Combine(host.ProfileDirectory, StorageRelocationJournal.LegacyFileName, "notes.txt")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(directory, "notes.txt")));
    }

    [Theory]
    [InlineData(false, "storage-relocation.json")]
    [InlineData(false, "Storage-Relocation.json")]
    [InlineData(true, "storage-relocation.json")]
    [InlineData(true, "Storage-Relocation.json")]
    public async Task LegacyJournalNamedFileRemainsUserDataBeforeAndAfterUpgrade(bool alreadyUpgraded, string name)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "legacy");
        string downloads = Directory.CreateDirectory(Path.Combine(temp.Path, "downloads")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(temp.Path, "destination")).FullName;
        new Config { DownloadPath = destination, MinimumFreeSpaceGiB = 0, AutomaticUpdateChecks = false, DownloadsPaused = true,
            SaveUrlsOnExit = false }.SaveConfig(profile);
        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        string source = ArchiveCleanupFixtures.DirectoryFor(downloads, thread);
        await ArchiveCleanupFixtures.AssetsAsync(source, new ArchiveCleanupFixtures.Asset("41", "original", "image.bin", "image.bin", [21, 33]));
        await ArchiveCleanupFixtures.RegisterAsync(profile, downloads, thread);
        string userFile = Path.Combine(profile, name);
        byte[] expected = "{}"u8.ToArray();
        File.WriteAllBytes(userFile, expected);
        if (alreadyUpgraded)
        {
            using ProfileLease working = ProfileUpgrade.Open(profile, downloads);
            ProfileUpgrade.Complete(working, [downloads]);
            // Simulate the published generation from a build which copied this file as user data.
            File.WriteAllBytes(Path.Combine(working.ProfileDirectory, name), expected);
        }

        await using DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true);
        Assert.NotEqual(profile, host.ProfileDirectory);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(host.StartupError);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.True(host.CatalogReadable);
        StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
        Assert.Null(await service.GetStatusAsync());
        await using (ArchiveReader reader = await host.OpenArchiveReaderAsync())
            Assert.Equal(source, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
        StorageRelocationStatus moved = await service.StartAsync(new(destination, StorageRelocationScope.SelectedThreads, [thread],
            PreviousRoot: downloads)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Equal(StorageRelocationState.Completed, moved.State);
        Assert.True(File.Exists(Path.Combine(host.ProfileDirectory, StorageRelocationJournal.FileName)));
        Assert.Equal(expected, File.ReadAllBytes(userFile));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(host.ProfileDirectory, name)));
    }

    [Theory]
    [InlineData(nameof(StorageRelocationState.Paused), false, false)]
    [InlineData(nameof(StorageRelocationState.Copying), false, false)]
    [InlineData(nameof(StorageRelocationState.WaitingForTransfers), false, true)]
    [InlineData(nameof(StorageRelocationState.Switching), true, false)]
    public async Task ChangedProfileDeviceOnlyFencesStartupWhenSwitchReplayIsPending(
        string state, bool switching, bool legacy)
    {
        using TempDirectory temp = new();
        (string profile, string source, string destination, ResourceId thread) =
            await SeedCopyCheckpointAsync(temp.Path, Enum.Parse<StorageRelocationState>(state), switching);
        string journalPath = Path.Combine(profile, StorageRelocationJournal.FileName);
        if (legacy)
        {
            string oldPath = Path.Combine(profile, StorageRelocationJournal.LegacyFileName);
            File.Move(journalPath, oldPath);
            journalPath = oldPath;
        }
        string identity = ProfileDirectoryIdentity.Capture(profile).RelocationToken;
        string changedDevice = identity[..15] + (identity[15] == '0' ? "1" : "0") + identity[16..];
        string field = "\"profileIdentity\":";
        string before = File.ReadAllText(journalPath);
        Assert.Contains(field + "\"" + identity + "\"", before);
        File.WriteAllText(journalPath, before.Replace(field + "\"" + identity + "\"", field + "\"" + changedDevice + "\""));
        byte[] checkpoint = File.ReadAllBytes(journalPath);

        await using DesktopSessionHost host = new(profile, providers: []);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        if (switching)
        {
            Assert.Equal(DesktopSessionState.RecoveryFailed, host.State);
            Assert.False(host.CatalogReadable);
        }
        else
        {
            Assert.Null(host.StartupError);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.True(host.CatalogReadable);
            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            Assert.Equal(source, Assert.Single(await reader.GetMediaDirectoriesAsync(thread)));
            StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
            Assert.Equal(StorageRelocationState.Paused, status.State);
            Assert.Contains(status.Findings, finding => finding.Code == StorageRelocationIssueCode.DeviceChanged && finding.Path == profile);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.EndAsync());
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ResumeAsync());
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ReleaseSourcesAsync());
        }
        Assert.Equal(checkpoint, File.ReadAllBytes(journalPath));
        Assert.Equal(File.ReadAllBytes(Path.Combine(source, "image.bin")), File.ReadAllBytes(Path.Combine(destination, "image.bin")));
    }

    [Fact]
    public async Task DamagedCurrentJournalCannotFallBackToAValidLegacyJournal()
    {
        using TempDirectory temp = new();
        var (profile, _, _, _) = await SeedCopyCheckpointAsync(temp.Path, StorageRelocationState.Paused, false);
        string journalPath = Path.Combine(profile, StorageRelocationJournal.FileName);
        File.Copy(journalPath, Path.Combine(profile, StorageRelocationJournal.LegacyFileName));
        byte[] damaged = "{}"u8.ToArray();
        File.WriteAllBytes(journalPath, damaged);

        await using DesktopSessionHost host = new(profile, providers: []);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Equal(DesktopSessionState.RecoveryFailed, host.State);
        Assert.False(host.CatalogReadable);
        Assert.Equal(damaged, File.ReadAllBytes(journalPath));
    }

    [Fact]
    public async Task OpenTransferProtectsDestinationWhenSavingSettingsDirectly()
    {
        using TempDirectory temp = new();
        var (profile, _, target, _) = await SeedCopyCheckpointAsync(temp.Path, StorageRelocationState.Paused, false);
        await using DesktopSessionHost host = new(profile, providers: []);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Config draft = host.Config.Clone();
        draft.DownloadPath = Directory.CreateDirectory(Path.Combine(temp.Path, "C")).FullName;
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ApplySettingsAsync(draft));
        Assert.Equal(Path.GetDirectoryName(target), host.Config.CanonicalDownloadPath);
        Assert.Equal(StorageRelocationState.Completed, (await host.StorageRelocation!.EndAsync()).State);
        await host.ApplySettingsAsync(draft);
        Assert.Equal(draft.CanonicalDownloadPath, host.Config.CanonicalDownloadPath);
    }

    private static async Task<(string Profile, string Source, string Target, ResourceId Thread)> SeedCopyCheckpointAsync(
        string root, StorageRelocationState state, bool switching)
    {
        string profile = Path.Combine(root, "profile");
        string sourceRoot = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
        string targetRoot = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
        new Config { DownloadPath = targetRoot, MinimumFreeSpaceGiB = 0, AutomaticUpdateChecks = false,
            DownloadsPaused = true, SaveUrlsOnExit = false }.SaveConfig(profile);
        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        string source = ArchiveCleanupFixtures.DirectoryFor(sourceRoot, thread);
        const string name = "image.bin";
        byte[] content = [21, 33];
        await ArchiveCleanupFixtures.AssetsAsync(source, new ArchiveCleanupFixtures.Asset("41", "original", name, name, content));
        await ArchiveCleanupFixtures.RegisterAsync(profile, sourceRoot, thread);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        var stage = new RelocationStage(Guid.NewGuid(), source, StorageRelocationPaths.DirectoryIdentity(source).RelocationToken,
            "", [thread], [], [], [], [new(name, content.Length, Convert.ToHexString(SHA256.HashData(content)))], [name],
            Copied: true, Switching: switching);
        string target = Directory.CreateDirectory(stage.Target(targetRoot)).FullName;
        File.WriteAllBytes(Path.Combine(target, name), content);
        stage = stage with { TargetIdentity = StorageRelocationPaths.DirectoryIdentity(target).RelocationToken };
        RelocationJournal journal = new(1, Guid.NewGuid(), new(targetRoot, StorageRelocationScope.SelectedThreads, [thread],
            PreviousRoot: sourceRoot), ProfileDirectoryIdentity.Capture(profile).RelocationToken,
            StorageRelocationPaths.DirectoryIdentity(targetRoot).RelocationToken, new() { [source] = stage.SourceIdentity },
            new([thread], [], [], []), [], stage, state, false, []);
        using ProfileAdmissionToken startup = lease.Admission.EnterStartupWriter();
        new StorageRelocationJournal(lease).Write(journal, startup);
        return (profile, source, target, thread);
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
        string source, Guid operation, string name, string failureDetail = "The relocated tagging queue entry is invalid: directory.",
        BooruPostKey[]? booruPosts = null, Guid[]? importBatches = null)
    {
        string targetRoot = request.DestinationRoot;
        var stage = new RelocationStage(Guid.NewGuid(), source, StorageRelocationPaths.DirectoryIdentity(source).RelocationToken,
            "", [thread], [], booruPosts ?? [], importBatches ?? [], [DescribeFile(name), DescribeFile(MediaStore.ManifestFileName)],
            [name], Copied: true, Switching: true);
        string target = Directory.CreateDirectory(stage.Target(targetRoot)).FullName;
        foreach (RelocationFile file in stage.Files)
            File.Copy(Path.Combine(source, file.Name), Path.Combine(target, file.Name));
        stage = stage with { TargetIdentity = StorageRelocationPaths.DirectoryIdentity(target).RelocationToken };
        RelocationJournal journal = new(1, operation, request, ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).RelocationToken,
            StorageRelocationPaths.DirectoryIdentity(targetRoot).RelocationToken, new() { [source] = stage.SourceIdentity },
            new([thread], [], stage.Booru, stage.Imports), [], stage, StorageRelocationState.Blocked, false,
            [new(StorageRelocationIssueCode.IoFailure, targetRoot, failureDetail)]);
        using ProfileAdmissionToken admission = lease.Admission.Phase == ProfileAdmissionPhase.Starting
            ? lease.Admission.EnterStartupWriter() : lease.Admission.EnterStoreWriter();
        new StorageRelocationJournal(lease).Write(journal, admission);
        File.Move(Path.Combine(lease.ProfileDirectory, StorageRelocationJournal.FileName),
            Path.Combine(lease.ProfileDirectory, StorageRelocationJournal.LegacyFileName));
        // The legacy implementation had already committed the archive before the later store refused its update.
        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(lease.ProfileDirectory, "archive.db"), SqliteOpenMode.ReadWrite);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        ArchiveCatalog.SwitchStorageDirectory(connection, transaction, thread, stage, target, stage.Files.Select(file => file.Name).ToHashSet());
        transaction.Commit();
        return target;

        RelocationFile DescribeFile(string file)
        {
            byte[] content = File.ReadAllBytes(Path.Combine(source, file));
            return new(file, content.Length, Convert.ToHexString(SHA256.HashData(content)));
        }
    }
}
