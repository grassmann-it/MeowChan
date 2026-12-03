using System.Security.Cryptography;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MeowChan.Desktop;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class MediaOriginalDragTests
{
    [Fact]
    public async Task OriginalPathIsOfferedOnlyWhileItNamesTheVerifiedFile()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "saved original #1.bin");
        byte[] bytes = [1, 2, 3];
        await File.WriteAllBytesAsync(path, bytes);
        MediaAssetReference original = MakeAsset(path, bytes);
        MediaAssetSnapshot manifest = Manifest(original);
        MediaOriginalDragFile offer = Assert.IsType<MediaOriginalDragFile>(
            await MediaOriginalDragFile.VerifyAsync(manifest, original, default));
        using DragStorageFile nativeFile = new(path);
        DataTransferItem item = offer.CreateHandoffItem(nativeFile, manifest, () => true, Registered);
        DataTransferItem delayedItem = offer.CreateHandoffItem(nativeFile, manifest, () => true, Registered);
        Assert.Equal(path, offer.Path);
        Assert.Same(nativeFile, item.TryGetRaw(DataFormat.File));

        File.Move(path, path + ".kept");
        await File.WriteAllBytesAsync(path, bytes);

        Assert.False(offer.StillNamesVerifiedFile());
        Assert.Null(delayedItem.TryGetRaw(DataFormat.File));
        Assert.Null(item.TryGetRaw(DataFormat.File));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path + ".kept"));
    }

    [Fact]
    public async Task AReservationCommittedBeforeTheNativeRequestRefusesTheOriginal()
    {
        using TempDirectory folder = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder.Path).Path;
        string downloads = Path.Combine(root, "downloads");
        string directory = Directory.CreateDirectory(Path.Combine(downloads, "archive")).FullName;
        string path = Path.Combine(directory, "asset.bin");
        byte[] bytes = [1, 2, 3];
        await File.WriteAllBytesAsync(path, bytes);
        using ProfileLease lease = ProfileLease.Acquire(Path.Combine(root, "profile"));
        MediaAssetReference asset = MakeAsset(path, bytes);
        MediaAssetSnapshot manifest = Manifest(asset).ForProfile(lease.ProfileDirectory);
        MediaOriginalDragFile offer = Assert.IsType<MediaOriginalDragFile>(
            await MediaOriginalDragFile.VerifyAsync(manifest, asset, default));
        using DragStorageFile nativeFile = new(path);
        DataTransferItem item = offer.CreateHandoffItem(nativeFile, manifest, () => true, Registered);

        LegacyTrashSnapshot approved = new LegacyTrashService(lease).Prepare(downloads, path, asset.Sha256, asset.Length, default);
        new LegacyTrashStore(lease).Insert(new LegacyTrashEntry(Guid.NewGuid(), approved, null, "media-revision",
            ["archive/media"], DateTimeOffset.UtcNow, LegacyTrashPhase.Preparing));

        Assert.True(offer.StillNamesVerifiedFile());
        Assert.Throws<LegacyTrashMediaUnavailableException>(() => manifest.RequireReadableOriginal(path));
        Assert.Null(item.TryGetRaw(DataFormat.File));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task AFolderRemovedBeforeTheNativeRequestRefusesTheStillPresentOriginal()
    {
        using TempDirectory folder = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder.Path).Path;
        string profile = Path.Combine(root, "profile");
        string directory = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        string path = Path.Combine(directory, "asset.png");
        byte[] bytes = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 3, 1, 4];
        await File.WriteAllBytesAsync(path, bytes);
        new Config
        {
            DownloadPath = Directory.CreateDirectory(Path.Combine(root, "downloads")).FullName,
            DownloadsPaused = true, AutomaticUpdateChecks = false, FolderSourceBackgroundHashing = false
        }.SaveConfig(profile);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);

        FolderSourceCatalog catalog = host.FolderSourceCatalogForTests;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        FolderSourceRoot source = catalog.AddRoot(directory, "Drag test", false, now);
        catalog.ApplyScan(source.Id, FolderSourceScanner.Scan(directory, false, 10, []), now);
        FolderSourceItem sourceItem = Assert.Single(catalog.Read().Items);
        Assert.Equal(FolderSourceHashOutcome.Hashed,
            (await host.HashFolderItemAsync(sourceItem.Id, FolderSourceHashPriority.UserAction)).Outcome);
        MediaLibraryEntry indexed = Assert.Single(FolderSourceProjection.EntriesOf(catalog.Read()));
        GalleryEntry picked = Assert.IsType<GalleryEntry>(
            await FolderSourceMediaGallery.ResolveAsync(indexed, MediaAssetReader.OpenForPreviewAsync));
        MediaOriginalDragFile offer = Assert.IsType<MediaOriginalDragFile>(
            await MediaOriginalDragFile.VerifyAsync(picked.Manifest, picked.Asset, default));
        using DragStorageFile nativeFile = new(path);
        Task<bool> RegistrationCurrent(CancellationToken token) =>
            MediaOriginalDragFile.IsRegistrationCurrentAsync(host, indexed, picked.Asset, token);
        Assert.True(await offer.CanHandoffAsync(picked.Manifest, RegistrationCurrent, default));
        DataTransferItem item = offer.CreateHandoffItem(nativeFile, picked.Manifest, () => true, RegistrationCurrent);

        await host.RemoveFolderSourceAsync(source.Id);

        Assert.True(offer.StillNamesVerifiedFile());
        Assert.False(await RegistrationCurrent(default));
        Assert.Null(item.TryGetRaw(DataFormat.File));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task APreviewOrChangedOriginalCannotBeOffered()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "asset.bin");
        byte[] bytes = [1, 2, 3];
        await File.WriteAllBytesAsync(path, bytes);
        MediaAssetReference original = MakeAsset(path, bytes);
        MediaAssetReference preview = original with { Variant = "preview" };
        Assert.Null(await MediaOriginalDragFile.VerifyAsync(Manifest(preview), preview, default));

        await File.WriteAllBytesAsync(path, [3, 2, 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MediaOriginalDragFile.VerifyAsync(Manifest(original), original, default));
    }

    [UnixLinksFact]
    public async Task AReplacementSymlinkCannotBeOfferedEvenWithOriginalBytesAtItsTarget()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "asset.bin");
        string target = Path.Combine(folder.Path, "target.bin");
        byte[] bytes = [1, 2, 3];
        await File.WriteAllBytesAsync(target, bytes);
        File.CreateSymbolicLink(path, target);
        MediaAssetReference original = MakeAsset(path, bytes);

        Assert.Null(await MediaOriginalDragFile.VerifyAsync(Manifest(original), original, default));
        Assert.Equal(target, new FileInfo(path).LinkTarget);
    }

    private static Task<bool> Registered(CancellationToken _) => Task.FromResult(true);

    private sealed class DragStorageFile(string path) : IStorageFile
    {
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public Uri Path { get; } = new(path);
        public bool CanBookmark => false;
        public void Dispose() { }
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }

    private static MediaAssetReference MakeAsset(string path, byte[] bytes) => new("file", "file", "original",
        Path.GetFileName(path), path, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)), "", null, true);

    private static MediaAssetSnapshot Manifest(MediaAssetReference asset) =>
        new(Path.GetDirectoryName(asset.Path)!, MediaManifestStatus.Available, 1, "generation", [asset]);
}
