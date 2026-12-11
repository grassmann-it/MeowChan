using MeowChan.Downloader;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ArchivePreviewFileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalRetiresOnlyUnchangedPreviewBytes(bool replace)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        string path = Path.Combine(directory.Path, "456~preview.jpg");
        DownloadItem preview = new(new Uri("https://stub.test/thumb.jpg"), path, board, thread, "456",
            null, null, null, null, ArchivePreviewMedia.Variant) { PreviewOnly = true };
        DownloadItem original = new(new Uri("https://stub.test/original.jpg"),
            Path.Combine(directory.Path, "456.jpg"), board, thread, "456");
        MediaStore store = new();
        using MemoryStream thumb = new([1, 2, 3]);
        await store.CommitAsync(preview, thumb, CancellationToken.None);
        Assert.True(File.Exists(path));
        byte[] replacement = [3, 2, 1];
        if (replace) File.WriteAllBytes(path, replacement);

        using MemoryStream body = new([4, 5, 6, 7]);
        await store.CommitAsync(original, body, CancellationToken.None);

        Assert.Equal(body.ToArray(), File.ReadAllBytes(original.DestinationPath));
        if (replace) Assert.Equal(replacement, File.ReadAllBytes(path));
        else Assert.False(File.Exists(path));
        Assert.DoesNotContain(ArchivePreviewMedia.Variant, File.ReadAllText(Path.Combine(directory.Path, MediaStore.ManifestFileName)));
    }
}
