using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class ManagedImageHostTests
{
    private static readonly byte[] Image = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aNSsAAAAASUVORK5CYII=");

    [Fact]
    public async Task DirectImageImportAndExportLeaveTheSelectedExternalFileUntouched()
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        string downloads = Path.Combine(folder.Path, "downloads");
        string selected = Path.Combine(folder.Path, "selected.png");
        string output = Path.Combine(folder.Path, "exported.png");
        await File.WriteAllBytesAsync(selected, Image);
        Configure(profile, downloads);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);

        ManagedMediaEntry imported = await host.ImportManagedImagePathAsync(selected, default);
        Assert.Equal("selected.png", imported.DisplayName);
        Assert.Equal("image/png", imported.MediaType);
        Assert.Null(imported.SourceReference);
        ManagedMediaEntry active = Assert.Single(await host.ListManagedImagesAsync(false, default));
        Assert.Equal((imported.Id, imported.Revision, imported.Sha256), (active.Id, active.Revision, active.Sha256));
        Assert.False(Directory.Exists(ManualImportIdentity.ImportRoot(downloads)));
        await using (Stream opened = await host.OpenManagedImageAsync(imported, default))
        {
            byte[] bytes = new byte[Image.Length];
            await opened.ReadExactlyAsync(bytes);
            Assert.Equal(Image, bytes);
            Assert.Equal(-1, opened.ReadByte());
        }

        await Assert.ThrowsAsync<IOException>(() => host.ExportManagedImagePathAsync(imported, selected, default));
        await host.ExportManagedImagePathAsync(imported, output, default);
        Assert.Equal(Image, await File.ReadAllBytesAsync(output));
        Assert.Equal(Image, await File.ReadAllBytesAsync(selected));
        Assert.Empty(Directory.GetFiles(folder.Path, ".meowchan-image-*.pending"));
    }

    [UnixLinksFact]
    public void PosixExportPublicationRenamesTheStageAndLeavesOccupiedEntriesUntouched()
    {
        using TempDirectory folder = new();
        string parent = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder.Path).Path;
        const string stageName = ".meowchan-image-original.pending";
        const string occupiedName = "occupied.png";
        const string linkName = "linked.png";
        const string freeName = "original.png";
        string stage = Path.Combine(parent, stageName);
        string occupied = Path.Combine(parent, occupiedName);
        string link = Path.Combine(parent, linkName);
        string missingTarget = Path.Combine(parent, "missing.png");
        byte[] existing = [1, 2, 3];
        using var directory = ProfileDirectoryIdentity.Capture(parent).OpenMatchingDirectory(parent);
        using FileStream output = new(stage, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete);
        output.Write(Image);
        output.Flush();

        File.WriteAllBytes(occupied, existing);
        File.CreateSymbolicLink(link, missingTarget);
        Assert.Throws<IOException>(() => DesktopSessionHost.PublishManagedImageNoOverwrite(directory, stageName, occupiedName));
        Assert.Throws<IOException>(() => DesktopSessionHost.PublishManagedImageNoOverwrite(directory, stageName, linkName));
        Assert.Equal(Image, File.ReadAllBytes(stage));
        Assert.Equal(existing, File.ReadAllBytes(occupied));
        Assert.Equal(missingTarget, new FileInfo(link).LinkTarget);
        Assert.False(File.Exists(missingTarget));

        DesktopSessionHost.PublishManagedImageNoOverwrite(directory, stageName, freeName);

        Assert.False(File.Exists(stage));
        string published = Path.Combine(parent, freeName);
        Assert.Equal(Image, File.ReadAllBytes(published));
        Assert.Equal(RegularProfileFile.TryGetIdentity(output), RegularProfileFile.TryGetIdentity(published));
    }

    [Fact]
    public async Task AnOldRegisteredImageCanBeCopiedOnceAndRetainedInAnotherProfileDuringPurge()
    {
        using TempDirectory folder = new();
        string first = Path.Combine(folder.Path, "profile-a");
        string second = Path.Combine(folder.Path, "profile-b");
        string downloads = Path.Combine(folder.Path, "shared-downloads");
        string source = Directory.CreateDirectory(Path.Combine(folder.Path, "source")).FullName;
        string selected = Path.Combine(source, "legacy.png");
        await File.WriteAllBytesAsync(selected, Image);
        Configure(first, downloads);
        Configure(second, downloads);
        await using DesktopSessionHost a = new(first, Array.Empty<IImageBoard>());
        await a.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, a.State);
        ManualImportPlan plan = await a.PlanManualImportAsync(new ManualImportRequest([source]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
        ManualImportOutcome old = await a.RunManualImportAsync(plan, new("Old album", []), null, default);
        ManualImportItem item = Assert.Single(old.Batch.Items);
        Assert.Equal(ManualImportItemState.Committed, item.State);

        // Model a metadata-only profile copy that still points to the same external imported asset.
        File.Copy(Path.Combine(first, ManualImportCatalogStore.FileName), Path.Combine(second, ManualImportCatalogStore.FileName));
        await using DesktopSessionHost b = new(second, Array.Empty<IImageBoard>());
        await b.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, b.State);
        Assert.Equal(item.AssetId, b.ReadManualImportCatalog()!.Find(old.Batch.Id)!.Find(item.Id)!.AssetId);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(old.Batch.Directory);
        MediaAssetReference asset = manifest.FindById(item.AssetId!)!;
        GalleryEntry selection = new(new(old.Batch.Thread, old.Batch.Directory, asset.AssetId), manifest,
            asset, null, null, Historical: false, Unassigned: true);

        // Replace the object under the selected path with same-length different bytes before the command.
        string original = asset.Path + ".original";
        File.Move(asset.Path, original);
        byte[] replacement = Image.ToArray();
        replacement[^1] ^= 1;
        await File.WriteAllBytesAsync(asset.Path, replacement);
        await Assert.ThrowsAsync<InvalidDataException>(() => a.CopyImportToManagedImageAsync(selection, default));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(asset.Path));
        Assert.Empty(await a.ListManagedImagesAsync(false, default));
        File.Move(asset.Path, asset.Path + ".replacement");
        File.Move(original, asset.Path);

        ManagedMediaEntry registered = await a.CopyImportToManagedImageAsync(selection, default);
        Assert.Equal($"manual-import:{old.Batch.Id:N}:{item.Id:N}:{asset.AssetId}", registered.SourceReference);
        Assert.Equal(registered.Id, (await a.CopyImportToManagedImageAsync(selection, default)).Id);
        Assert.Single(await a.ListManagedImagesAsync(false, default));
        ManagedMediaEntry trashed = await a.MoveManagedImageToTrashAsync(registered, default);
        Assert.Equal(trashed.Id, Assert.Single(await a.ListManagedImagesAsync(true, default)).Id);
        await a.PurgeManagedImageAsync(trashed, default);
        Assert.Empty(await a.ListManagedImagesAsync(true, default));
        Assert.Empty(await b.ListManagedImagesAsync(false, default));
        Assert.Equal(Image, await File.ReadAllBytesAsync(asset.Path));
        Assert.Equal(Image, await File.ReadAllBytesAsync(selected));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(asset.Path + ".replacement"));
        Assert.Equal(item.AssetId, b.ReadManualImportCatalog()!.Find(old.Batch.Id)!.Find(item.Id)!.AssetId);
    }

    [Fact]
    public async Task CopyRequiresTheRegisteredImportPathAtPublicationWhenRelocationRetainsTheOldBytes()
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        string downloads = Path.Combine(folder.Path, "downloads");
        string target = Directory.CreateDirectory(Path.Combine(folder.Path, "target")).FullName;
        string source = Directory.CreateDirectory(Path.Combine(folder.Path, "source")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(source, "source.png"), Image);
        Configure(profile, downloads);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest([source]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
        ManualImportOutcome old = await host.RunManualImportAsync(plan, new("Old album", []), null, default);
        ManualImportItem item = Assert.Single(old.Batch.Items);
        Assert.Equal(ManualImportItemState.Committed, item.State);

        async Task<GalleryEntry> Selection(ManualImportBatch batch)
        {
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(batch.Directory);
            MediaAssetReference asset = Assert.IsType<MediaAssetReference>(manifest.FindById(item.AssetId!));
            return new(new(batch.Thread, batch.Directory, asset.AssetId), manifest, asset,
                null, null, Historical: false, Unassigned: true);
        }

        GalleryEntry picked = await Selection(old.Batch);
        Config settings = host.Config.Clone();
        settings.DownloadPath = target;
        await host.ApplySettingsAsync(settings);
        StorageRelocationService relocation = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
        host.BeforeManagedImageSourcePublishForTests = async () =>
        {
            host.BeforeManagedImageSourcePublishForTests = null;
            StorageRelocationStatus moved = await relocation.StartAsync(new(target, StorageRelocationScope.AllManaged,
                PreviousRoot: downloads), releaseSources: false);
            Assert.Equal(StorageRelocationState.Completed, moved.State);
            Assert.NotEqual(old.Batch.Directory, host.ReadManualImportCatalog()!.Find(old.Batch.Id)!.Directory);
            Assert.Equal(Image, await File.ReadAllBytesAsync(picked.Asset.Path));
        };

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            host.CopyImportToManagedImageAsync(picked, default));
        Assert.Contains("registration changed", error.Message, StringComparison.Ordinal);
        Assert.Empty(await host.ListManagedImagesAsync(false, default));

        ManualImportBatch current = Assert.IsType<ManualImportBatch>(host.ReadManualImportCatalog()!.Find(old.Batch.Id));
        GalleryEntry moved = await Selection(current);
        ManagedMediaEntry imported = await host.CopyImportToManagedImageAsync(moved, default);
        Assert.Equal(moved.Asset.Sha256, imported.Sha256);
        Assert.Equal(Image, await File.ReadAllBytesAsync(moved.Asset.Path));
        Assert.Equal(Image, await File.ReadAllBytesAsync(picked.Asset.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStaleImportClickCannotCopyEqualBytesFromAnotherOwnersReservedName(bool renamedDirectory)
    {
        using TempDirectory folder = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder.Path).Path;
        string profile = Path.Combine(root, "profile"), copy = Path.Combine(root, "copy");
        string downloads = Path.Combine(root, "downloads"), selected = Path.Combine(root, "source.png");
        await File.WriteAllBytesAsync(selected, Image);
        Configure(profile, downloads);
        Configure(copy, downloads);
        await using DesktopSessionHost owner = new(profile, Array.Empty<IImageBoard>());
        await owner.StartAsync();
        var (batch, occurrence, picked) = await ImportLegacyImageAsync(owner, selected);

        await owner.ParkLegacyTrashAsync(await owner.PrepareLegacyTrashAsync(occurrence));
        LegacyTrashEntry parked = Assert.Single(await owner.ReadLegacyTrashAsync());
        string original = parked.OriginalPath;
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        Assert.False(File.Exists(original));
        Assert.Equal(Image, await File.ReadAllBytesAsync(payload));

        if (renamedDirectory)
        {
            string alias = batch.Directory + "-renamed";
            Directory.Move(batch.Directory, alias);
            batch = batch with { Directory = alias };
        }
        await File.WriteAllBytesAsync(Path.Combine(copy, ManualImportCatalogStore.FileName),
            ManualImportCatalogStore.Serialize(new(1, [batch])));
        File.Copy(Path.Combine(profile, LegacyTrashStore.FileName), Path.Combine(copy, LegacyTrashStore.FileName));
        await using DesktopSessionHost olderProfile = new(copy, Array.Empty<IImageBoard>());
        await olderProfile.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, olderProfile.State);
        Assert.Empty(await olderProfile.ReadLegacyTrashAsync()); // Reservation is recorded for the other owner.

        if (renamedDirectory)
        {
            MediaAssetSnapshot aliasManifest = await MediaAssetReader.OpenAsync(batch.Directory);
            Assert.Equal(picked.Manifest.Generation, aliasManifest.Generation);
            MediaAssetReference alias = Assert.IsType<MediaAssetReference>(aliasManifest.FindById(picked.Asset.AssetId));
            picked = picked with { Key = picked.Key with { Directory = batch.Directory }, Manifest = aliasManifest, Asset = alias };
            Assert.NotEqual(original, picked.Asset.Path); // Only the native directory identity and leaf match here.
        }

        string replacement = picked.Asset.Path;
        await File.WriteAllBytesAsync(replacement, Image);
        var oldObject = RegularProfileFile.TryGetIdentity(payload);
        var newObject = RegularProfileFile.TryGetIdentity(replacement);
        Assert.NotNull(oldObject);
        Assert.NotNull(newObject);
        Assert.NotEqual((oldObject.Value.Device, oldObject.Value.Inode, oldObject.Value.InodeHigh),
            (newObject.Value.Device, newObject.Value.Inode, newObject.Value.InodeHigh));

        bool reachedPublication = false;
        olderProfile.BeforeManagedImageSourcePublishForTests = () => { reachedPublication = true; return Task.CompletedTask; };
        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => olderProfile.CopyImportToManagedImageAsync(picked, default));
        Assert.False(reachedPublication);
        Assert.Empty(await olderProfile.ListManagedImagesAsync(false, default));
        Assert.Equal(oldObject, RegularProfileFile.TryGetIdentity(payload));
        Assert.Equal(newObject, RegularProfileFile.TryGetIdentity(replacement));
        Assert.Equal(Image, await File.ReadAllBytesAsync(payload));
        Assert.Equal(Image, await File.ReadAllBytesAsync(replacement));

        ManagedMediaEntry selectedFile = await olderProfile.ImportManagedImagePathAsync(replacement, default);
        Assert.Null(selectedFile.SourceReference);
        Assert.Equal(selectedFile.Id, Assert.Single(await olderProfile.ListManagedImagesAsync(false, default)).Id);
        Assert.Equal(oldObject, RegularProfileFile.TryGetIdentity(payload));
        Assert.Equal(newObject, RegularProfileFile.TryGetIdentity(replacement));
    }

    [Fact]
    public async Task AReservationCommittedAfterReadingStillRefusesCopyAtPublication()
    {
        using TempDirectory folder = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder.Path).Path;
        string profile = Path.Combine(root, "profile"), selected = Path.Combine(root, "source.png");
        await File.WriteAllBytesAsync(selected, Image);
        Configure(profile, Path.Combine(root, "downloads"));
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        var (_, occurrence, picked) = await ImportLegacyImageAsync(host, selected);
        var approved = await host.PrepareLegacyTrashAsync(occurrence);

        var intent = new LegacyTrashEntry(Guid.NewGuid(), approved.Snapshot, null, approved.Selection.OwnerRevision,
            [.. approved.Selection.References], DateTimeOffset.UtcNow, LegacyTrashPhase.Preparing);
        host.BeforeManagedImageSourcePublishForTests = () =>
        {
            // A persisted parking intent reserves the name before the physical rename, even with no change to the bytes.
            new LegacyTrashStore(host.ProfileLeaseForTests).Insert(intent);
            return Task.CompletedTask;
        };

        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => host.CopyImportToManagedImageAsync(picked, default));
        Assert.Equal(intent.Id, Assert.Single(await host.ReadLegacyTrashAsync()).Id);
        Assert.Empty(await host.ListManagedImagesAsync(false, default));
        Assert.Equal(Image, await File.ReadAllBytesAsync(picked.Asset.Path));
    }

    private static async Task<(ManualImportBatch Batch, MediaLibraryEntry Occurrence, GalleryEntry Picked)> ImportLegacyImageAsync(
        DesktopSessionHost host, string path)
    {
        Assert.Equal(DesktopSessionState.Ready, host.State);
        var plan = await host.PlanManualImportAsync(new ManualImportRequest([path]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
        ManualImportOutcome imported = await host.RunManualImportAsync(plan, new("Earlier import", []), null, default);
        var catalog = Assert.IsType<ManualImportCatalogSnapshot>(host.ReadManualImportCatalog());
        var (entries, _) = await ManualImportMediaProjection.EntriesAsync(catalog, MediaAssetReader.OpenAsync);
        MediaLibraryEntry occurrence = Assert.Single(entries);
        var picked = Assert.IsType<GalleryEntry>(await ManualImportMediaGallery.ResolveAsync(occurrence, catalog, MediaAssetReader.OpenAsync));
        return (imported.Batch, occurrence, picked);
    }

    private static void Configure(string profile, string downloads) => new Config
    {
        DownloadPath = downloads, DownloadsPaused = true, AutomaticUpdateChecks = false, MinimumFreeSpaceGiB = 0
    }.SaveConfig(profile);
}
