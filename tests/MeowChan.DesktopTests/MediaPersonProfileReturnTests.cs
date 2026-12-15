using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using SkiaSharp;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class MediaPersonProfileReturnTests(ITestOutputHelper output)
{
    [Legacy113WriterFact]
    public async Task ReleasedHostWritesFreeTagInSameProfileThenBothSnapshotsRestorePersonsAndOriginal()
    {
        using TempDirectory temp = new();
        string profile = Directory.CreateDirectory(Path.Combine(temp.Path, "profile")).FullName;
        string media = Directory.CreateDirectory(Path.Combine(temp.Path, "external-media")).FullName;
        string personFile = Path.Combine(profile, MediaPersonStore.FileName);
        new Config { DownloadPath = media, AutomaticUpdateChecks = false, DownloadsPaused = true }.SaveConfig(profile);
        Guid personId = Guid.NewGuid();
        const string filename = "performer.png";
        byte[] content = BooruUiFixtures.Png(42);
        string digest = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        ResourceId owner = new("4chan", "g", "42");
        string looseDirectory = ArchiveCleanupFixtures.DirectoryFor(media, owner);
        await ArchiveCleanupFixtures.AssetsAsync(looseDirectory, new ArchiveCleanupFixtures.Asset("image-42", "original", filename, filename, content));
        await ArchiveCleanupFixtures.RegisterAsync(profile, media, owner);
        var asset = Assert.Single((await MediaAssetReader.OpenAsync(looseDirectory)).GetPage());
        Assert.True(LocalMediaObservation.TryCreate(owner, looseDirectory, filename, asset.AssetId, content.Length, digest, out var observation));
        ResourceId boundOwner = new("4chan", "g", "43");
        byte[] boundContent = BooruUiFixtures.Png(43);
        string boundAssetId = await SeedBoundAsync(profile, media, boundOwner, boundContent);
        PrivateMediaTagTarget bound;
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile))
        {
            var originalEntry = await ReadGalleryEntryAsync(reader, boundOwner);
            bound = Assert.IsType<PrivateMediaTagTarget>(GalleryMediaTagTarget.Resolve(originalEntry, out _));
            Assert.Equal(boundAssetId, originalEntry.Asset.AssetId);
        }
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        using (var admission = lease.Admission.EnterStoreWriter())
            new MediaPersonStore(profile, lease).SetAdmitted(personId, new(personId, "Alex", "film", ["A"]),
                [new MediaTagSubject.Local(observation!, null), new MediaTagSubject.Bound(bound!)], true, 0, admission);
        byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(personFile));
        output.WriteLine("1.1.3 DesktopSessionHost opens {0} with person catalog SHA256 {1}", profile, Convert.ToHexString(before));
        using (Legacy113ProfileWriter old = new())
            await old.DefineFreeTagWithDesktopHostAsync(profile, "written-by-113");
        Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(personFile)));
        await VerifyInHostAsync(profile);
        string generations = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshots")).FullName;
        foreach (bool manual in new[] { true, false })
        {
            string name = manual ? "manual" : "upgrade";
            string backup = Path.Combine(generations, name);
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            {
                var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, ProfileManifest.Inspect(profile), [media]);
                ProfileSnapshot.CreatePrivateDirectory(backup, lease.ProfileDirectory, temp.Path);
                ProfileSnapshot snapshot = manual
                    ? ProfileSnapshot.CaptureManual(lease, backup, manifest, media, null, new())
                    : ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, media, null, new());
                snapshot.Write(backup);
            }
            string restored = Path.Combine(temp.Path, "restored-" + name);
            output.WriteLine("{0} capture from {1} restored through {2} to {3}, external media {4}", name, profile, backup, restored, media);
            Assert.Equal(0, Program.Main(["--restore-profile", backup, restored]));
            await VerifyInHostAsync(restored);
        }

        async Task VerifyInHostAsync(string directory)
        {
            output.WriteLine("1.2 DesktopSessionHost opens {0}", directory);
            await using DesktopSessionHost host = new(directory, providers: []);
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            await host.MediaTagReconcileForTests;
            var snapshot = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());
            Assert.Contains(host.GetPrivateTagSnapshot().Snapshot!.Tags, t => t.Name.Display == "written-by-113");
            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            MediaPerson person = Assert.Single(snapshot.Persons);
            Assert.Equal(personId, person.PersonId);
            Assert.Equal("Alex", person.DisplayName);
            Assert.Equal("film", person.Qualifier);
            Assert.Equal("A", Assert.Single(person.Aliases));
            Assert.Equal(2, snapshot.Assignments.Count);
            Assert.All(snapshot.Assignments, a => Assert.Equal(personId, a.PersonId));
            GalleryEntry entry = await ReadGalleryEntryAsync(reader, boundOwner);
            Assert.Equal(boundAssetId, entry.Asset.AssetId);
            var resolved = Assert.IsType<PrivateMediaTagTarget>(GalleryMediaTagTarget.Resolve(entry, out _));
            Assert.Equal(bound, resolved);
            Assert.True(snapshot.Carries(personId, new MediaTagSubject.Bound(resolved)));
            await VerifyImageAsync(entry, boundContent);
            GalleryEntry loose = await ReadGalleryEntryAsync(reader, owner);
            Assert.Equal(asset.AssetId, loose.Asset.AssetId);
            var local = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(loose));
            Assert.Equal(observation!.Locator, local.Observation.Locator);
            Assert.True(snapshot.Carries(personId, local));
            Assert.Equal(local.Observation.Locator, Assert.Single(snapshot.LocalRegistry.Occurrences).Locator);
            await VerifyImageAsync(loose, content);
        }
    }

    [Legacy113WriterFact]
    public async Task PreUpgradeAndMixedRestoresPreserveVisibleTabsAcrossReleasedAndCurrentHosts()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "profile")).FullName;
        string media = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        const string filename = "danbooru-123.png";
        const string tag = "after-restore-113";
        string original = Path.Combine(media, filename);
        byte[] image = BooruUiFixtures.Png(123);
        await File.WriteAllBytesAsync(original, image);
        new Config { DownloadPath = media, AutomaticUpdateChecks = false, DownloadsPaused = true }.SaveConfig(source);
        using Legacy113ProfileWriter old = new();
        await old.WriteAsync(source, media, filename);
        await old.WriteTabsAsync(source, draft: false);
        old.CheckLegacyBooruTabs(source);
        byte[] sourceTabs = await File.ReadAllBytesAsync(Path.Combine(source, BooruTabDocument.FileName));
        byte[] sourceCatalog = await File.ReadAllBytesAsync(Path.Combine(source, BooruCatalogStore.FileName));

        ResourceId personThread = new("4chan", "g", "73");
        string personDirectory = ArchiveCleanupFixtures.DirectoryFor(media, personThread);
        const string portrait = "portrait.png";
        byte[] portraitBytes = BooruUiFixtures.Png(73);
        await ArchiveCleanupFixtures.AssetsAsync(personDirectory, new ArchiveCleanupFixtures.Asset("portrait", "original", portrait, portrait, portraitBytes));
        var asset = Assert.Single((await MediaAssetReader.OpenAsync(personDirectory)).GetPage());
        Assert.True(LocalMediaObservation.TryCreate(personThread, personDirectory, portrait, asset.AssetId, asset.Length,
            asset.Sha256, out var observation));
        Guid personId = Guid.NewGuid();
        string working;
        using (ProfileLease lease = ProfileUpgrade.Open(source, media))
        {
            working = lease.ProfileDirectory;
            Assert.NotEqual(source, working);
            using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
            new MediaPersonStore(working, lease).SetAdmitted(personId, new(personId, "Alex", null, ["A"]),
                [new MediaTagSubject.Local(observation!, null)], true, 0, admission);
            ProfileUpgrade.Complete(lease, [media]);
            ProfileSnapshotRequest.Schedule(lease, admission);
        }
        await ArchiveCleanupFixtures.RegisterAsync(working, media, personThread);
        string preUpgrade;
        string compatibleManual;
        using (ProfileLease lease = ProfileUpgrade.Open(working, media))
        {
            var entries = ProfileSnapshotRequest.ReadStatus(working).Entries;
            preUpgrade = Assert.Single(entries, entry => entry.BeforeUpgrade).Path;
            compatibleManual = Assert.Single(entries, entry => !entry.BeforeUpgrade).Path;
            var catalog = new BooruCatalogStore(working, lease);
            catalog.UpsertPost(new("e621", "123", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit,
                RawRating: "e"), DateTimeOffset.UnixEpoch);
            catalog.UpsertWatcher(new("watch-123", "danbooru", "cat", "Paused", DateTimeOffset.UnixEpoch,
                HighWaterMark: "123", BaselineEstablished: true));
            ProfileUpgrade.Complete(lease, [media]);
            using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
            ProfileSnapshotRequest.Schedule(lease, admission);
        }
        using (ProfileUpgrade.Open(working, media)) { }
        byte[] mixedCatalog = await File.ReadAllBytesAsync(Path.Combine(working, BooruCatalogStore.FileName));
        byte[] persons = await File.ReadAllBytesAsync(Path.Combine(working, MediaPersonStore.FileName));
        var backups = ProfileSnapshotRequest.ReadStatus(working).Entries;
        string mixedManual = Assert.Single(backups, entry => !entry.BeforeUpgrade && entry.Path != compatibleManual).Path;
        foreach (var (backup, name, containsPersons, mixedSources) in new[]
        {
            (preUpgrade, "before-upgrade", false, false),
            (compatibleManual, "manual-compatible", true, false),
            (mixedManual, "manual-mixed-sources", true, true)
        })
        {
            var snapshot = ProfileSnapshot.Read(backup);
            Assert.Equal(mixedSources ? 2 : 1, snapshot.Profile.Parts[BooruCatalogStore.FileName].Version);
            Assert.Equal(BooruTabDocument.Version, snapshot.Profile.Parts[BooruTabDocument.FileName].Version);
            string restored = Path.Combine(temp.Path, "restored-" + name);
            Assert.Equal(0, Program.Main(["--restore-profile", backup, restored]));
            string tabFile = Path.Combine(restored, BooruTabDocument.FileName);
            string catalogFile = Path.Combine(restored, BooruCatalogStore.FileName);
            string personFile = Path.Combine(restored, MediaPersonStore.FileName);
            byte[] tabs = await File.ReadAllBytesAsync(tabFile);
            byte[] expectedCatalog = mixedSources ? mixedCatalog : sourceCatalog;
            Assert.Equal(expectedCatalog, await File.ReadAllBytesAsync(catalogFile));
            Legacy113ProfileWriter.CheckMigratedBooruTabs(restored);
            await old.CheckMigratedTabsResistLegacySaveAsync(source, restored);
            output.WriteLine("1.1.3 DesktopSessionHost opens {0} restored from {1}", restored, backup);
            if (mixedSources)
                Assert.Equal("The Booru catalog schema is not supported.", await old.ReadDesktopRecoveryErrorAsync(restored));
            else
                await old.DefineFreeTagWithDesktopHostAsync(restored, tag);
            Assert.Equal(tabs, await File.ReadAllBytesAsync(tabFile));
            Assert.Equal(expectedCatalog, await File.ReadAllBytesAsync(catalogFile));
            if (containsPersons) Assert.Equal(persons, await File.ReadAllBytesAsync(personFile));
            else Assert.False(File.Exists(personFile));

            foreach (bool firstOpen in new[] { true, false })
                await CheckRestoredHostAsync(restored, containsPersons, mixedSources, firstOpen);
            Assert.Equal(expectedCatalog, await File.ReadAllBytesAsync(catalogFile));
            snapshot.VerifyData(backup);
        }
        Assert.Equal(sourceCatalog, await File.ReadAllBytesAsync(Path.Combine(source, BooruCatalogStore.FileName)));
        Assert.Equal(sourceTabs, await File.ReadAllBytesAsync(Path.Combine(source, BooruTabDocument.FileName)));
        Assert.Equal(mixedCatalog, await File.ReadAllBytesAsync(Path.Combine(working, BooruCatalogStore.FileName)));

        async Task CheckRestoredHostAsync(string restored, bool containsPersons, bool mixedSources, bool firstOpen)
        {
            DesktopSessionHost host = new(restored, providers: []);
            try
            {
                await host.StartAsync();
                Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
                Assert.Equal(restored, host.ProfileDirectory);
                Assert.Equal(!mixedSources, host.GetPrivateTagSnapshot().Snapshot!.Tags.Any(item => item.Name.Display == tag));
                BooruCatalogSnapshot catalog = Assert.IsType<BooruCatalogSnapshot>(host.ReadBooruCatalog());
                Assert.Equal(mixedSources ? 2 : 1, catalog.Posts.Count);
                var legacy = Assert.Single(catalog.Posts, post => post.SourceId == "danbooru");
                Assert.Equal("123", legacy.PostId);
                Assert.Equal("fixture-asset", legacy.LocalAssetId);
                Assert.Equal(original, legacy.LocalPath);
                Assert.Equal(image, await File.ReadAllBytesAsync(legacy.LocalPath!));
                if (mixedSources)
                {
                    var second = Assert.Single(catalog.Posts, post => post.SourceId == "e621");
                    Assert.Equal("123", second.PostId);
                    Assert.Equal(BooruPostClaimRating.Explicit, second.Post.Rating);
                    Assert.Null(second.LocalPath);
                    var watcher = Assert.Single(catalog.Watchers);
                    Assert.Equal(("watch-123", "Paused", "123"), (watcher.WatcherId, watcher.State, watcher.HighWaterMark));
                }
                else Assert.Empty(catalog.Watchers);
                var people = Assert.IsType<MediaPersonSnapshot>(host.GetMediaPersonSnapshot());
                if (containsPersons)
                {
                    Assert.Equal(personId, Assert.Single(people.Persons).PersonId);
                    await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
                    var entry = await ReadGalleryEntryAsync(reader, personThread);
                    Assert.True(people.Carries(personId, Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry))));
                    await VerifyImageAsync(entry, portraitBytes);
                }
                else Assert.Empty(people.Persons);
                await BooruSearchTabPersistenceTests.CheckVisibleLegacyPageAsync(host.CreateBooruSearchTabStore(), restored, firstOpen);
            }
            finally
            {
                await host.DisposeAsync();
            }
        }
    }

    private static async Task VerifyImageAsync(GalleryEntry entry, byte[] expected)
    {
        using Stream verified = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId);
        using MemoryStream copy = new();
        await verified.CopyToAsync(copy);
        Assert.Equal(expected, copy.ToArray());
        copy.Position = 0;
        using SKBitmap image = SKBitmap.Decode(copy);
        Assert.NotNull(image);
        Assert.Equal((96, 96), (image.Width, image.Height));
    }

    private static async Task<string> SeedBoundAsync(string profile, string root, ResourceId owner, byte[] bytes)
    {
        const string filename = "777.png";
        const string url = "https://boards.4chan.org/g/thread/43";
        string directory = StorageLayout.GetThreadDirectory(root, owner.Source, owner.Board, owner.Thread!);
        string path = Path.Combine(directory, filename);
        var provider = new MediaProviderMetadata("777", "original", "https://i.4cdn.org/g/777.png", filename, bytes.Length,
            null, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        string key = MediaRevisionKeys.CreateAttachmentKey(owner, "43", 0, provider);
        CapturedAttachment attachment = new(0, provider.MediaId, provider.Variant, provider.Url, filename, path,
            bytes.Length) { ExpectedSha256 = provider.ExpectedSha256, AttachmentRevisionKey = key };
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CapturePreservingRevisionsAsync(new(owner, url, "Fixture", ThreadSourceState.Archived,
            DateTimeOffset.UnixEpoch, directory, [new CapturedPost("43", 43, PostFieldPresence.All, Attachments: [attachment])]));
        FourChanImageBoard board = new();
        var item = new DownloadItem(new Uri(provider.Url), path, board, board.GetThread(new Uri(url)),
            provider.MediaId, bytes.Length, originalFileName: filename)
        {
            ExpectedSha256 = provider.ExpectedSha256,
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(owner, provider),
            AttachmentReferences = [new(owner, "43", 0, key)]
        };
        using MemoryStream input = new(bytes, writable: false);
        var commit = await new MediaStore().CommitAsync(item, input, CancellationToken.None);
        return Assert.IsType<string>(commit.AssetId);
    }

    private static async Task<GalleryEntry> ReadGalleryEntryAsync(ArchiveReader reader, ResourceId owner)
    {
        ArchivedThreadView view = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(owner));
        string directory = Assert.Single(await reader.GetMediaDirectoriesAsync(owner));
        var manifest = await MediaAssetReader.OpenAsync(directory);
        return Assert.Single(GallerySelection.Build(view, [manifest], includeOtherMedia: true).Entries);
    }

    [Fact]
    public void UpgradeRestoreRebindsOnlyCapturedRequestedFileInPrimaryAndBackup()
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Path, "profile");
        string external = Path.Combine(temp.Path, "shared");
        string backup = Path.Combine(temp.Path, "snapshots", "selected-files");
        string data = Directory.CreateDirectory(Path.Combine(backup, ProfileSnapshot.DataName)).FullName;
        string original = Directory.CreateDirectory(Path.Combine(backup, "media", "0")).FullName;
        const string filename = "selected.png";
        byte[] content = [1, 3, 5];
        string digest = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        ResourceId thread = new("4chan", "g", "42");
        Guid personId = Guid.NewGuid();
        Assert.True(LocalMediaObservation.TryCreate(thread, external, filename, digest, content.Length, digest, out var observation));
        using (ProfileLease lease = ProfileLease.Acquire(source))
        using (var admission = lease.Admission.EnterStoreWriter())
            new MediaPersonStore(source, lease).SetAdmitted(personId, new(personId, "Alex", null, []),
                [new MediaTagSubject.Local(observation!, null)], true, 0, admission);
        string file = MediaPersonStore.FileName;
        byte[] catalog = File.ReadAllBytes(Path.Combine(source, file));
        foreach (string name in new[] { file, file + ".bak" }) File.WriteAllBytes(Path.Combine(data, name), catalog);
        File.WriteAllBytes(Path.Combine(original, filename), content);
        ProfileSnapshotFile Entry(string name, byte[] bytes) =>
            new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        new ProfileSnapshot(ProfileSnapshot.UpgradeVersion, source, DateTimeOffset.UtcNow,
            ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, [], []), [],
            [Entry(file, catalog), Entry(file + ".bak", catalog)],
            LegacyDownloads: external, ManagedMedia: [new(external, [Entry(filename, content)], [], [filename])], MediaRelocationVersion: 1).Write(backup);
        string restored = Path.Combine(temp.Path, "restored");
        Assert.Equal(0, Program.Main(["--restore-profile", backup, restored]));
        foreach (string name in new[] { file, file + ".bak" })
        {
            var persons = MediaPersonStore.ParseDocumentBytes(File.ReadAllBytes(Path.Combine(restored, name)));
            var target = Assert.Single(persons.LocalRegistry.Occurrences).Locator;
            Assert.Equal(Path.Combine(restored, "upgrade-downloads", "1"), target.Directory);
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(target.Directory, target.RequestedFileName)));
            Assert.Equal(personId, Assert.Single(persons.Assignments).PersonId);
        }
    }

}
