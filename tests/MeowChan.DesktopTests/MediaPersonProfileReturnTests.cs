using System.Security.Cryptography;
using MeowChan.Desktop;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;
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
        Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(owner, "42", 0, "att-v2:" + new string('a', 64)),
            "image-42", "original", TransferMediaRole.Original, digest, out var bound, out _));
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
            VerifyPerson(Assert.IsType<MediaPersonSnapshot>(current.GetMediaPersonSnapshot()));
        }
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            VerifyAssignments(lease);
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
                VerifyAssignments(copy);
            }
        }

        void VerifyAssignments(ProfileLease lease)
        {
            var snapshot = new MediaPersonStore(lease.ProfileDirectory, lease).ReadSnapshot();
            VerifyPerson(snapshot);
            Assert.Contains(new PrivateTagStore(lease.ProfileDirectory, lease).ReadSnapshot().Tags,
                t => t.Name.Display == "written-by-113");
        }

        void VerifyPerson(MediaPersonSnapshot snapshot)
        {
            MediaPerson person = Assert.Single(snapshot.Persons);
            Assert.Equal(personId, person.PersonId);
            Assert.Equal("Alex", person.DisplayName);
            Assert.Equal("film", person.Qualifier);
            Assert.Equal("A", Assert.Single(person.Aliases));
            Assert.Equal(2, snapshot.Assignments.Count);
            Assert.All(snapshot.Assignments, a => Assert.Equal(personId, a.PersonId));
            Assert.True(snapshot.Carries(personId, new MediaTagSubject.Bound(bound!)));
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
