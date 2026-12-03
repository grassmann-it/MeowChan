using System.Security.Cryptography;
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
        MediaOriginalDragFile offer = Assert.IsType<MediaOriginalDragFile>(
            await MediaOriginalDragFile.VerifyAsync(Manifest(original), original, default));
        Assert.Equal(path, offer.Path);
        Assert.True(offer.StillNamesVerifiedFile());

        File.Move(path, path + ".kept");
        await File.WriteAllBytesAsync(path, bytes);
        Assert.False(offer.StillNamesVerifiedFile());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path + ".kept"));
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

    private static MediaAssetReference MakeAsset(string path, byte[] bytes) => new("file", "file", "original",
        Path.GetFileName(path), path, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)), "", null, true);

    private static MediaAssetSnapshot Manifest(MediaAssetReference asset) =>
        new(Path.GetDirectoryName(asset.Path)!, MediaManifestStatus.Available, 1, "generation", [asset]);
}
