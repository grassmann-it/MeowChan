using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class GalleryFileMetadataStoreTests
{
    [Fact]
    public async Task RepeatedRotationReadsParseLargeDocumentOnceAndSeeEditsReplacementAndRemoval()
    {
        using TempDirectory profile = new();
        string directory = Path.Combine(profile.Path, "media");
        GalleryEntry image = Entry(profile.Path, directory, "image", "photo.jpg");
        GalleryEntry video = Entry(profile.Path, directory, "video", "clip.webm");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        GalleryFileMetadataStore store = new(lease);
        await store.SetRotationAsync(image, 90, default);
        string path = Path.Combine(profile.Path, ProfileSnapshot.GalleryFileMetadataName);
        JsonNode document = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        JsonArray entries = document["entries"]!.AsArray();
        for (int i = 0; i < 7500; i++)
        {
            JsonNode item = entries[0]!.DeepClone();
            item["file"]!["assetId"] = $"fixture-{i:D6}";
            entries.Add(item);
        }
        await File.WriteAllTextAsync(path, document.ToJsonString());
        Assert.True(new FileInfo(path).Length >= 2 * 1024 * 1024);
        bool stable;
        using (FileStream opened = RegularProfileFile.OpenRead(path))
            stable = OperatingSystem.IsWindows()
                ? RegularProfileFile.TryGetStableWindowsHandleIdentity(opened, deniesWriters: true) != null
                : RegularProfileFile.TryGetIdentity(opened) != null;

        for (int i = 0; i < 6; i++) Assert.Equal(90, await store.ReadRotationAsync(image, default));
        Assert.Equal(stable ? 1 : 6, store.RotationDocumentParses);

        await store.SetRotationAsync(image, 270, default);
        await store.AddVideoMarkAsync(video, 123, "Opening", default);
        Assert.Equal(270, await store.ReadRotationAsync(image, default));
        Assert.Equal(123L, Assert.Single(await store.ReadVideoMarksAsync(video, default)).PositionMs);

        string valid = await File.ReadAllTextAsync(path);
        string replacement = valid.Replace("\"rotation\":270", "\"rotation\":180", StringComparison.Ordinal);
        Assert.NotEqual(valid, replacement);
        await File.WriteAllTextAsync(path + ".replacement", replacement);
        File.SetLastWriteTimeUtc(path + ".replacement", File.GetLastWriteTimeUtc(path));
        Assert.Equal(new FileInfo(path).Length, new FileInfo(path + ".replacement").Length);
        File.Move(path + ".replacement", path, overwrite: true);
        Assert.Equal(180, await store.ReadRotationAsync(image, default));

        const string invalidDocument = """{"schemaVersion":2,"entries":[]}""";
        await File.WriteAllTextAsync(path + ".replacement", invalidDocument);
        File.SetLastWriteTimeUtc(path + ".replacement", File.GetLastWriteTimeUtc(path));
        File.Move(path + ".replacement", path, overwrite: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadRotationAsync(image, default));
        File.Delete(path);
        Assert.Equal(0, await store.ReadRotationAsync(image, default));
    }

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
        Assert.Equal("Scene two", Assert.Single((await saved.RemoveVideoMarkAsync(video, firstMark, CancellationToken.None)).Marks).Name);
        await saved.SetRotationAsync(image, 0, CancellationToken.None);
        Assert.Equal(0, await saved.ReadRotationAsync(image, CancellationToken.None));
        Assert.Single(await saved.ReadVideoMarksAsync(video, CancellationToken.None));
    }

    [Fact]
    public async Task RemovedVideoMarkUndoRestoresOnlyTheExactMarkAndOriginal()
    {
        using TempDirectory profile = new();
        string directory = Path.Combine(profile.Path, "media");
        GalleryEntry original = Entry(profile.Path, directory, "video", "clip.webm");
        GalleryEntry replacement = Entry(profile.Path, directory, "video", "clip.webm", digestDigit: 'B');
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        GalleryFileMetadataStore store = new(lease);

        GalleryVideoMark removed = Assert.Single(await store.AddVideoMarkAsync(original, 1_234, "Opening", default));
        await store.AddVideoMarkAsync(original, 1_234, "Same time", default);
        var removal = await store.RemoveVideoMarkAsync(original, removed.Id, default);
        GalleryVideoMark other = Assert.Single(removal.Marks);
        var undo = removal.Undo;
        Assert.NotNull(undo);
        Assert.Null((await store.RemoveVideoMarkAsync(original, removed.Id, default)).Undo);

        await store.AddVideoMarkAsync(original, 3_000, "Later", default);
        await store.AddVideoMarkAsync(replacement, 4_000, "Replacement", default);
        using CancellationTokenSource retired = new();
        retired.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => undo(retired.Token));
        Assert.DoesNotContain(await store.ReadVideoMarksAsync(original, default), mark => mark.Id == removed.Id);

        await undo(default);
        await undo(default);
        IReadOnlyList<GalleryVideoMark> persisted = await store.ReadVideoMarksAsync(original, default);
        Assert.Equal(removed, Assert.Single(persisted, mark => mark.Id == removed.Id));
        Assert.Contains(other, persisted);
        Assert.Equal(new long[] { 1_234, 1_234, 3_000 }, persisted.Select(mark => mark.PositionMs));
        Assert.Equal("Replacement", Assert.Single(await store.ReadVideoMarksAsync(replacement, default)).Name);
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
        string backup = Path.Combine(Directory.CreateDirectory(Path.Combine(root.Path, "backups")).FullName, "backup");
        string media = Path.Combine(profile, "registered");
        Directory.CreateDirectory(media);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            GalleryFileMetadataStore store = new(lease);
            await store.SetRotationAsync(Entry(profile, media, "image", "photo.jpg"), 90, CancellationToken.None);
            string stagingName = "." + ProfileSnapshot.GalleryFileMetadataName + ".tmp";
            File.WriteAllText(Path.Combine(profile, stagingName), "interrupted");
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureUpgrade(lease, backup, manifest,
                Path.Combine(root.Path, "downloads"), _ => long.MaxValue, default)
                with { MediaRelocationVersion = 1 };
            Assert.DoesNotContain(snapshot.Files, file => file.Name == stagingName);
            snapshot.Restore(backup, target, availableBytes: _ => long.MaxValue);
        }
        using ProfileLease restored = ProfileLease.Acquire(target);
        var movedEntry = Entry(target, Path.Combine(target, "registered"), "image", "photo.jpg");
        Assert.Equal(90, await new GalleryFileMetadataStore(restored).ReadRotationAsync(movedEntry, CancellationToken.None));
    }

    [Fact]
    public async Task FolderItemKeepsItsMarksWhenManualRestoreChangesTheVirtualDirectory()
    {
        using TempDirectory root = new();
        string profile = Path.Combine(root.Path, "profile");
        string target = Path.Combine(root.Path, "target");
        string backup = Path.Combine(Directory.CreateDirectory(Path.Combine(root.Path, "backups")).FullName, "manual");
        Guid folderId = Guid.NewGuid(), itemId = Guid.NewGuid();
        GalleryEntry FolderVideo(string owner) => Entry(owner, FolderSourceIdentity.VirtualDirectory(owner, folderId, itemId),
            FolderSourceIdentity.AssetId(itemId), "sample.webm", thread: FolderSourceIdentity.Thread(folderId));
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await new GalleryFileMetadataStore(lease).AddVideoMarkAsync(
                FolderVideo(profile), 123, "Opening", CancellationToken.None);
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
            ProfileSnapshot.CaptureManual(lease, backup, manifest, Path.Combine(root.Path, "downloads"), _ => long.MaxValue, default)
                .Restore(backup, target, availableBytes: _ => long.MaxValue);
        }

        using ProfileLease restored = ProfileLease.Acquire(target);
        var marks = await new GalleryFileMetadataStore(restored).ReadVideoMarksAsync(FolderVideo(target), CancellationToken.None);
        Assert.Equal(123L, Assert.Single(marks).PositionMs);
    }

    [Fact]
    public async Task VerifiedStorageSwitchMovesOnlyExactStagedFilesAndCanReplay()
    {
        using TempDirectory profile = new();
        string source = Path.Combine(profile.Path, "source");
        string target = Path.Combine(profile.Path, "target");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        GalleryFileMetadataStore store = new(lease);
        GalleryEntry image = Entry(profile.Path, source, "image", "photo.jpg");
        GalleryEntry video = Entry(profile.Path, source, "video", "clip.webm");
        GalleryEntry targetVideo = Entry(profile.Path, target, "video", "clip.webm");
        GalleryEntry unrelated = Entry(profile.Path, source, "equal-copy", "copy.jpg");
        await store.SetRotationAsync(image, 90, CancellationToken.None);
        await store.SetRotationAsync(unrelated, 180, CancellationToken.None);
        GalleryVideoMark opening = Assert.Single(await store.AddVideoMarkAsync(video, 333, "Opening", CancellationToken.None));
        GalleryVideoMark ending = Assert.Single(await store.AddVideoMarkAsync(targetVideo, 900, "Ending", CancellationToken.None));
        RelocationFile[] files = [
            new("photo.jpg", 42, image.Asset.Sha256),
            new("clip.webm", 42, video.Asset.Sha256),
            new("copy.jpg", 42, new string('B', 64))
        ];

        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        lease.RunStoreWrite(admission, () =>
        {
            HashSet<ResourceId> threads = [image.Key.Thread];
            Assert.IsType<Action>(store.PrepareStorageDirectorySwitch(source, target, threads, files))();
            Assert.Null(store.PrepareStorageDirectorySwitch(source, target, threads, files));
            return true;
        });

        Assert.Equal(0, await store.ReadRotationAsync(image, CancellationToken.None));
        Assert.Equal(90, await store.ReadRotationAsync(Entry(profile.Path, target, "image", "photo.jpg"), CancellationToken.None));
        Assert.Equal(180, await store.ReadRotationAsync(unrelated, CancellationToken.None));
        Assert.Equal(0, await store.ReadRotationAsync(Entry(profile.Path, target, "equal-copy", "copy.jpg"), CancellationToken.None));
        Assert.Empty(await store.ReadVideoMarksAsync(video, CancellationToken.None));
        Assert.Equal(new[] { opening, ending }, await store.ReadVideoMarksAsync(targetVideo, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StorageSwitchReportsConflictingMetadataBeforeEitherStandChanges(bool rotation)
    {
        using TempDirectory profile = new();
        string source = Path.Combine(profile.Path, "source");
        string target = Path.Combine(profile.Path, "target");
        string name = rotation ? "photo.jpg" : "clip.webm";
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        GalleryFileMetadataStore store = new(lease);
        GalleryEntry from = Entry(profile.Path, source, "original", name);
        GalleryEntry to = Entry(profile.Path, target, "original", name);
        string document = Path.Combine(profile.Path, ProfileSnapshot.GalleryFileMetadataName);
        if (rotation)
        {
            await store.SetRotationAsync(from, 90, CancellationToken.None);
            await store.SetRotationAsync(to, 180, CancellationToken.None);
        }
        else
        {
            var oldMark = Assert.Single(await store.AddVideoMarkAsync(from, 333, "Opening", CancellationToken.None));
            var changedMark = Assert.Single(await store.AddVideoMarkAsync(to, 900, "Ending", CancellationToken.None));
            // Both restored stores have the same mark ID, with a different value.
            string json = await File.ReadAllTextAsync(document);
            await File.WriteAllTextAsync(document, json.Replace(changedMark.Id.ToString(), oldMark.Id.ToString(), StringComparison.Ordinal));
        }
        byte[] before = await File.ReadAllBytesAsync(document);
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        var error = Assert.Throws<GalleryMetadataRelocationException>(() => lease.RunStoreWrite(admission, () =>
            store.PrepareStorageDirectorySwitch(source, target, new HashSet<ResourceId> { from.Key.Thread },
                [new(name, from.Asset.Length, from.Asset.Sha256)])));
        Assert.Contains(rotation ? "conflicting gallery rotations" : "conflicting video marks", error.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(document));
    }

    [Fact]
    public async Task RelocationMergesBothVideoMarkSetsAndReplayKeepsEachMarkOnce()
    {
        using TempDirectory profile = new();
        string source = Path.Combine(profile.Path, "source"), target = Path.Combine(profile.Path, "target");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        GalleryFileMetadataStore store = new(lease);
        GalleryEntry original = Entry(profile.Path, source, "video", "clip.webm");
        GalleryEntry relocated = Entry(profile.Path, target, "video", "clip.webm");
        GalleryVideoMark later = Assert.Single(await store.AddVideoMarkAsync(original, 5_000, "Source mark", CancellationToken.None));
        GalleryVideoMark earlier = Assert.Single(await store.AddVideoMarkAsync(relocated, 2_000, "Destination mark", CancellationToken.None));
        RelocationFile[] files = [new("clip.webm", original.Asset.Length, original.Asset.Sha256)];
        var threads = new HashSet<ResourceId> { original.Key.Thread };

        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        lease.RunStoreWrite(admission, () =>
        {
            Assert.IsType<Action>(store.PrepareStorageDirectorySwitch(source, target, threads, files))();
            Assert.Null(store.PrepareStorageDirectorySwitch(source, target, threads, files));
            return true;
        });

        Assert.Empty(await store.ReadVideoMarksAsync(original, CancellationToken.None));
        Assert.Equal(new[] { earlier, later }, await store.ReadVideoMarksAsync(relocated, CancellationToken.None));
    }

    private static GalleryEntry Entry(string profile, string directory, string id, string name, char digestDigit = 'A',
        ResourceId? thread = null)
    {
        var asset = new MediaAssetReference(id, id, "original", name, Path.Combine(directory, name),
            42, new string(digestDigit, 64), string.Empty, name, true);
        var manifest = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 1, "fixture", [asset]).ForProfile(profile);
        return new(new GalleryAssetKey(thread ?? new ResourceId("fixture", "g", "42"), directory, id),
            manifest, asset, null, null, false, true);
    }
}
