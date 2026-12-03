using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class GalleryFileMetadataStoreTests
{
    [Fact]
    public async Task ReopenKeepsExactFileRotationAndChronologicalVideoMarks()
    {
        using TempDirectory profile = new();
        string directory = Path.Combine(profile.Path, "media");
        GalleryEntry image = Entry(profile.Path, directory, "image", "photo.jpg");
        GalleryEntry video = Entry(profile.Path, directory, "video", "clip.webm");
        Guid firstMark;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            GalleryFileMetadataStore store = new(lease);
            await store.SetRotationAsync(image, 270, CancellationToken.None);
            await store.AddVideoMarkAsync(video, 84_012, "Scene two", CancellationToken.None);
            firstMark = (await store.AddVideoMarkAsync(video, 1, "Opening", CancellationToken.None))[0].Id;
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        GalleryFileMetadataStore saved = new(reopened);
        Assert.Equal(270, await saved.ReadRotationAsync(image, CancellationToken.None));
        Assert.Equal(0, await saved.ReadRotationAsync(
            Entry(profile.Path, Path.Combine(profile.Path, "other-media"), "image", "photo.jpg"), CancellationToken.None));
        Assert.Equal(0, await saved.ReadRotationAsync(Entry(profile.Path, directory, "copy", "copy.jpg"), CancellationToken.None));
        Assert.Equal(0, await saved.ReadRotationAsync(
            Entry(profile.Path, directory, "image", "photo.jpg", digestDigit: 'B'), CancellationToken.None));
        Assert.Equal(new long[] { 1, 84_012 },
            (await saved.ReadVideoMarksAsync(video, CancellationToken.None)).Select(mark => mark.PositionMs));
        Assert.Equal("Scene two", Assert.Single(await saved.RemoveVideoMarkAsync(video, firstMark, CancellationToken.None)).Name);
        await saved.SetRotationAsync(image, 0, CancellationToken.None);
        Assert.Equal(0, await saved.ReadRotationAsync(image, CancellationToken.None));
        Assert.Single(await saved.ReadVideoMarksAsync(video, CancellationToken.None));
    }

    [Fact]
    public async Task ProfileDataRejectsUnboundViewsAndPreservesAnUnknownDocument()
    {
        using TempDirectory profile = new();
        using TempDirectory separate = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        string directory = Path.Combine(profile.Path, "media");
        GalleryFileMetadataStore store = new(lease);
        Assert.False(store.CanUse(Entry(separate.Path, directory, "image", "photo.jpg")));
        GalleryEntry image = Entry(profile.Path, directory, "image", "photo.jpg");
        Assert.True(store.CanUse(image));

        string path = Path.Combine(profile.Path, ProfileSnapshot.GalleryFileMetadataName);
        const string futureDocument = """{"schemaVersion":2,"entries":[]}""";
        File.WriteAllText(path, futureDocument);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SetRotationAsync(image, 90, CancellationToken.None));
        Assert.Equal(futureDocument, File.ReadAllText(path));
    }

    [Fact]
    public async Task ReboundProfileKeepsFileMetadataAndOmitsTheAtomicStage()
    {
        using TempDirectory root = new();
        string profile = Path.Combine(root.Path, "profile");
        string target = Path.Combine(root.Path, "restored");
        string backup = Path.Combine(root.Path, "backup");
        string media = Path.Combine(profile, "registered");
        Directory.CreateDirectory(media);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            GalleryFileMetadataStore store = new(lease);
            await store.SetRotationAsync(Entry(profile, media, "image", "photo.jpg"), 90, CancellationToken.None);
            string stagingName = "." + ProfileSnapshot.GalleryFileMetadataName + ".tmp";
            File.WriteAllText(Path.Combine(profile, stagingName), "interrupted");
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest,
                Path.Combine(root.Path, "downloads"), _ => long.MaxValue, default);
            Assert.DoesNotContain(snapshot.Files, file => file.Name == stagingName);
            snapshot.RestoreData(backup, target, default, rebindPaths: true);
        }
        using ProfileLease restored = ProfileLease.Acquire(target);
        var movedEntry = Entry(target, Path.Combine(target, "registered"), "image", "photo.jpg");
        Assert.Equal(90, await new GalleryFileMetadataStore(restored).ReadRotationAsync(movedEntry, CancellationToken.None));
    }

    private static GalleryEntry Entry(string profile, string directory, string id, string name, char digestDigit = 'A')
    {
        var asset = new MediaAssetReference(id, id, "original", name, Path.Combine(directory, name),
            42, new string(digestDigit, 64), string.Empty, name, true);
        var manifest = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 1, "fixture", [asset]).ForProfile(profile);
        return new(new GalleryAssetKey(new ResourceId("fixture", "g", "42"), directory, id),
            manifest, asset, null, null, false, true);
    }
}
