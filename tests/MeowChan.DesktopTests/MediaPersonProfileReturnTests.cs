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
    public async Task RestoredMixedProfileKeepsVisibleTabsAcrossReleasedHostWriteAndTwoCurrentReopens()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "profile")).FullName;
        string media = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string restored = Path.Combine(temp.Path, "restored");
        new Config { DownloadPath = media, AutomaticUpdateChecks = false, DownloadsPaused = true }.SaveConfig(source);
        using Legacy113ProfileWriter old = new();
        await old.WriteTabsAsync(source, draft: false);
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            var catalog = new BooruCatalogStore(source, lease);
            foreach (string provider in new[] { "danbooru", "e621" })
                catalog.UpsertPost(new BooruPostClaim(provider, "123", BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            ProfileUpgrade.Complete(lease, []);
            using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
            ProfileSnapshotRequest.Schedule(lease, admission);
        }
        using (ProfileUpgrade.Open(source, media)) { }
        string backup = Assert.Single(ProfileSnapshotRequest.ReadStatus(source).Entries).Path;
        Assert.Equal(BooruTabDocument.Version, ProfileSnapshot.Read(backup).Profile.Parts[BooruTabDocument.FileName].Version);
        Assert.Equal(0, Program.Main(["--restore-profile", backup, restored]));
        string tabFile = Path.Combine(restored, BooruTabDocument.FileName);
        string catalogFile = Path.Combine(restored, BooruCatalogStore.FileName);
        Legacy113ProfileWriter.CheckMigratedBooruTabs(restored);
        byte[] tabs = await File.ReadAllBytesAsync(tabFile);
        byte[] mixedCatalog = await File.ReadAllBytesAsync(catalogFile);
        await old.CheckMigratedTabsResistLegacySaveAsync(source, restored);
        await old.DefineFreeTagWithDesktopHostAsync(restored, "after-restore-113");
        Assert.Equal(tabs, await File.ReadAllBytesAsync(tabFile));
        Assert.Equal(mixedCatalog, await File.ReadAllBytesAsync(catalogFile));
        await using (DesktopSessionHost host = new(restored, providers: []))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.Contains(host.GetPrivateTagSnapshot().Snapshot!.Tags, tag => tag.Name.Display == "after-restore-113");
        }
        await BooruSearchTabPersistenceTests.ReopenLegacyPageWithKnownEndAsync(restored, editDeferredTab: true);
        await BooruSearchTabPersistenceTests.ReopenLegacyPageWithKnownEndAsync(restored, editDeferredTab: false);
        ProfileSnapshot.Read(backup).VerifyData(backup);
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
