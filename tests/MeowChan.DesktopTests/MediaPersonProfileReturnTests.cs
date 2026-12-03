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
        await ArchiveCleanupFixtures.AssetsAsync(media, new ArchiveCleanupFixtures.Asset("image-42", "original", filename, filename, content));
        var asset = Assert.Single((await MediaAssetReader.OpenAsync(media)).GetPage());
        ResourceId owner = new("4chan", "g", "42");
        Assert.True(LocalMediaObservation.TryCreate(owner, media, filename, asset.AssetId, content.Length, digest, out var observation));
        ResourceId boundOwner = new("4chan", "g", "43");
        byte[] boundContent = BooruUiFixtures.Png(43);
        string boundAssetId = await SeedBoundAsync(profile, media, boundOwner, boundContent);
        var originalEntry = await ReadBoundGalleryEntryAsync(profile, boundOwner);
        var bound = Assert.IsType<PrivateMediaTagTarget>(GalleryMediaTagTarget.Resolve(originalEntry, out _));
        Assert.Equal(boundAssetId, originalEntry.Asset.AssetId);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        using (var admission = lease.Admission.EnterStoreWriter())
            new MediaPersonStore(profile, lease).SetAdmitted(personId, new(personId, "Alex", "film", ["A"]),
                [new MediaTagSubject.Local(observation!, null), new MediaTagSubject.Bound(bound!)], true, 0, admission);
        byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(personFile));
        output.WriteLine("1.1.3 DesktopSessionHost opens {0} with person catalog SHA256 {1}", profile, Convert.ToHexString(before));
        using (Legacy113ProfileWriter old = new())
            await old.DefineFreeTagWithDesktopHostAsync(profile, "written-by-113");
        Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(personFile)));
        output.WriteLine("1.2 DesktopSessionHost reopens {0}", profile);
        await using (DesktopSessionHost current = new(profile, providers: []))
        {
            await current.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, current.State);
            await VerifyPersonAsync(profile, Assert.IsType<MediaPersonSnapshot>(current.GetMediaPersonSnapshot()));
        }
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await VerifyAssignmentsAsync(lease);
            var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, ProfileManifest.Inspect(profile), [media]);
            string generations = Directory.CreateDirectory(Path.Combine(temp.Path, "snapshots")).FullName;
            foreach (bool manual in new[] { true, false })
            {
                string name = manual ? "manual" : "upgrade";
                string backup = Path.Combine(generations, name);
                ProfileSnapshot snapshot = manual
                    ? ProfileSnapshot.CaptureManual(lease, backup, manifest, media, null, new())
                    : ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, media, null, new());
                snapshot.Write(backup);
                string restored = Path.Combine(temp.Path, "restored-" + name);
                output.WriteLine("{0} capture from {1} restored through {2} to {3}, external media {4}", name, profile, backup, restored, media);
                Assert.Equal(0, Program.Main(["--restore-profile", backup, restored]));
                using ProfileLease copy = ProfileLease.Acquire(restored);
                await VerifyAssignmentsAsync(copy);
            }
        }

        async Task VerifyAssignmentsAsync(ProfileLease lease)
        {
            var snapshot = new MediaPersonStore(lease.ProfileDirectory, lease).ReadSnapshot();
            await VerifyPersonAsync(lease.ProfileDirectory, snapshot);
            Assert.Contains(new PrivateTagStore(lease.ProfileDirectory, lease).ReadSnapshot().Tags,
                t => t.Name.Display == "written-by-113");
        }

        async Task VerifyPersonAsync(string directory, MediaPersonSnapshot snapshot)
        {
            MediaPerson person = Assert.Single(snapshot.Persons);
            Assert.Equal(personId, person.PersonId);
            Assert.Equal("Alex", person.DisplayName);
            Assert.Equal("film", person.Qualifier);
            Assert.Equal("A", Assert.Single(person.Aliases));
            Assert.Equal(2, snapshot.Assignments.Count);
            Assert.All(snapshot.Assignments, a => Assert.Equal(personId, a.PersonId));
            GalleryEntry entry = await ReadBoundGalleryEntryAsync(directory, boundOwner);
            Assert.Equal(boundAssetId, entry.Asset.AssetId);
            var resolved = Assert.IsType<PrivateMediaTagTarget>(GalleryMediaTagTarget.Resolve(entry, out _));
            Assert.Equal(bound, resolved);
            Assert.True(snapshot.Carries(personId, new MediaTagSubject.Bound(resolved)));
            using Stream boundStream = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId);
            using MemoryStream copy = new();
            await boundStream.CopyToAsync(copy);
            Assert.Equal(boundContent, copy.ToArray());
            copy.Position = 0;
            using SKBitmap boundImage = SKBitmap.Decode(copy);
            Assert.NotNull(boundImage);
            Assert.Equal((96, 96), (boundImage.Width, boundImage.Height));
            Assert.True(snapshot.Carries(personId, new MediaTagSubject.Local(observation!, null)));
            var locator = Assert.Single(snapshot.LocalRegistry.Occurrences).Locator;
            string imagePath = Path.Combine(locator.Directory, locator.RequestedFileName);
            Assert.Equal(content, File.ReadAllBytes(imagePath));
            using SKBitmap image = SKBitmap.Decode(imagePath);
            Assert.NotNull(image);
            Assert.Equal(96, image.Width);
            Assert.Equal(96, image.Height);
        }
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

    private static async Task<GalleryEntry> ReadBoundGalleryEntryAsync(string profile, ResourceId owner)
    {
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ArchivedThreadView view = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(owner));
        string directory = Assert.Single(await reader.GetMediaDirectoriesAsync(owner));
        var manifest = await MediaAssetReader.OpenAsync(directory);
        var entry = Assert.Single(GallerySelection.Build(view, [manifest], includeOtherMedia: true).Entries);
        var binding = Assert.Single(manifest.AttachmentBindings).Value;
        Assert.Equal(owner, binding.Reference.Resource);
        Assert.Equal(entry.Asset.AssetId, binding.AssetId);
        return entry;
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
