using Avalonia;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

// MR-03: opened post media is decoded at its physical panel size, never enlarged, and released by its owner.
public sealed class InspectorPostMediaTests
{
    [Theory]
    [InlineData(456, 228, 1, 456, 228)]
    [InlineData(456, 228, 1.5, 684, 342)]
    [InlineData(456, 228, 2, 912, 456)]
    public void TheRequestUsesPhysicalPanelPixels(double width, double height, double scaling, int pixelsWide, int pixelsHigh)
    {
        GalleryDecodeRequest.Fit request = InspectorPostMedia.Request(new Size(width, height), scaling);
        Assert.Equal(new GalleryDecodeRequest.Fit(pixelsWide, pixelsHigh), request);
    }

    [Fact]
    public void TheTargetFitsTheCellAtTheDisplayScale()
    {
        GalleryImageInfo source = new(4000, 2000, "Png", false);
        Assert.Equal(new PixelSize(684, 342), InspectorPostMedia.Target(source, new Size(456, 228), 1.5));
    }

    [Fact]
    public void TheTargetNeverUpscalesASmallerSource()
    {
        GalleryImageInfo source = new(160, 90, "Png", false);
        Assert.Equal(new PixelSize(160, 90), InspectorPostMedia.Target(source, new Size(456, 228), 2));
    }

    [Fact]
    public void ADecodeThatDoesNotCoverThePhysicalCellIsRefreshed()
    {
        GalleryImageInfo source = new(4000, 2000, "Png", false);
        Size cell = new(456, 228);
        Assert.False(InspectorPostMedia.Covers(new PixelSize(683, 342), source, cell, 1.5));
        Assert.True(InspectorPostMedia.Covers(new PixelSize(684, 342), source, cell, 1.5));
    }

    [Fact]
    public void TheTargetStaysInsideTheDecodePixelCap()
    {
        GalleryImageInfo source = new(10_000, 10_000, "Png", false);
        PixelSize target = InspectorPostMedia.Target(source, new Size(720, 720), 10);
        Assert.Equal(new PixelSize(4000, 4000), target);
        Assert.True((long)target.Width * target.Height <= GalleryFitTarget.MaximumPixels);
    }

    [Fact]
    public void InvalidScalingFallsBackToOne()
    {
        foreach (double scaling in new[] { 0, -1, double.NaN, double.PositiveInfinity })
            Assert.Equal(new GalleryDecodeRequest.Fit(456, 228), InspectorPostMedia.Request(new Size(456, 228), scaling));
    }

    [Fact]
    public void TheDrawnBitmapNeverUpscalesPastOnePhysicalPixelPerSourcePixel()
    {
        Assert.Equal(new Size(160, 90), InspectorPostMedia.DisplaySize(new PixelSize(160, 90), new Size(456, 228), 1));
        Size highDpi = InspectorPostMedia.DisplaySize(new PixelSize(160, 90), new Size(456, 228), 1.5);
        Assert.Equal(160d / 1.5, highDpi.Width, 6);
        Assert.Equal(90d / 1.5, highDpi.Height, 6);
    }

    [Fact]
    public void TheDrawnBitmapShrinksToTheCellWhenTheDecodeIsLarger()
    {
        Assert.Equal(new Size(456, 228), InspectorPostMedia.DisplaySize(new PixelSize(912, 456), new Size(456, 228), 2));
    }

    [Fact]
    public void ReplacingAndClearingALeaseReleasesEachBitmapOnce()
    {
        List<Preview> released = new();
        InspectorPostMediaLease<Preview> lease = new(released.Add);
        Preview first = new(), second = new();

        lease.Set(first);
        lease.Set(second);
        Assert.Collection(released, item => Assert.Same(first, item));
        Assert.Same(second, lease.Value);

        lease.Clear();
        Assert.Null(lease.Value);
        Assert.Collection(released, item => Assert.Same(first, item), item => Assert.Same(second, item));
        lease.Clear();
        Assert.Collection(released, item => Assert.Same(first, item), item => Assert.Same(second, item));
    }

    [Fact]
    public void OnlyLargeCellsAskForPanelSizedDecodes()
    {
        Assert.Equal(0, InspectorPostMedia.LargeSlotCount(0));
        Assert.Equal(1, InspectorPostMedia.LargeSlotCount(1));
        Assert.Equal(1, InspectorPostMedia.LargeSlotCount(2));
        Assert.Equal(1, InspectorPostMedia.LargeSlotCount(3));
        Assert.Equal(1, InspectorPostMedia.LargeSlotCount(9));
    }

    [Fact]
    public void TheInspectorHasTwoDocumentedPreviewSlots()
    {
        Assert.Equal(2, ThumbnailDecodeGate.InspectorPostMediaSlots);
        Assert.Equal(ThumbnailDecodeGate.InspectorPostMediaSlots, new ThumbnailDecodeGate(ThumbnailDecodeGate.InspectorPostMediaSlots).Free);
    }

    [Fact]
    public void TheReadingPaneGivesTheFullWidthToTheCurrentImageAndReservesSpaceForTheFilmstrip()
    {
        Size pane = new(450, 490);
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.ArrangeInPane(2, pane, 4);
        Assert.Equal(3, cells.Count);
        Assert.Equal(new Rect(0, 0, 450, 438), cells[0].Bounds);
        Assert.Equal(new Rect(0, 442, 64, 48), cells[1].Bounds);
        Assert.Equal(new Rect(68, 442, 64, 48), cells[2].Bounds);
        Assert.Equal(new[] { 0, 1 }, PostMediaView.FilmstripOrder(2));
        cells = InspectorPostMediaLayout.ArrangeInPane(8, new Size(300, 58), 4);
        Assert.Equal(9, cells.Count);
        Assert.All(cells, cell => Assert.Equal(0, cell.HiddenAfter));
        Assert.Equal(58, InspectorPostMediaLayout.Height(cells), 5);
    }

    private sealed class Preview { }
}
