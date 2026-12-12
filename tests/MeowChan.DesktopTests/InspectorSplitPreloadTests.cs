using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class InspectorSplitPreloadTests
{
    [Theory]
    [InlineData(900, 1800, 1, 245, 490)]
    [InlineData(900, 1800, 1.5, 368, 735)]
    [InlineData(1800, 900, 1, 450, 225)]
    [InlineData(1800, 900, 1.5, 675, 338)]
    public void TwoAttachmentsPreloadForTheEntireSplitFrame(int width, int height, double scale, int pixelsWide, int pixelsHigh)
        => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var source = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false,
            image: StabilityStubSite.Png(width, height));
        GalleryEntry first = DownloadsLocalPreviewPrivacyTests.Entry(source);
        GalleryEntry second = first with { Attachment = source.Attachment with { Position = 1 } };
        Size frame = new(450, 490);
        // Keep the list attached for render scaling without starting row thumbnail loads.
        InspectorRecentPostList list = new() { SplitMode = true, SplitMediaViewport = () => frame, IsVisible = false };
        Window window = new() { Content = list };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            list.SetPosts([new("1", "", "", "", "", ""), new("2", "", "", "", "", "")], openingPostId: "1");
            list.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>> { ["2"] = [first, second] });
            int before = PreviewPixelBudget.Shared.Snapshot(PreviewOwner.InspectorInline).Leases;
            list.SetDecodePaused(false);
            await BooruTestSupport.WaitAsync(() => PreviewPixelBudget.Shared.Snapshot(PreviewOwner.InspectorInline).Leases > before,
                "the next post's preloaded bitmap");
            var preload = Assert.IsType<InspectorPostMediaPreload>(list.TakePreloaded(first, frame, scale));
            try { Assert.Equal(new PixelSize(pixelsWide, pixelsHigh), preload.Bitmap.PixelSize); }
            finally { GalleryImageCache.Shared.Release(preload.Bitmap); }
        }
        finally { window.Close(); }
    });
}
