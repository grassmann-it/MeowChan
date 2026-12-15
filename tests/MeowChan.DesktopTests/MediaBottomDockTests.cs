using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaBottomDockTests
{
    [Fact]
    public void MediaLibraryKeepsItsGridAndRightDetailsWithoutABottomDock()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        MediaTileEnterTests.Run(fixture =>
        {
            MediaPage page = fixture.Page;
            // The fixture seeds its tiles after the initial layout. Open Details from a closed state.
            page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right }, save: false);
            Assert.Equal("MediaBodyRow", Assert.IsType<Grid>(page.Content).Name);
            Border surface = Assert.Single(page.GetLogicalDescendants().OfType<Border>(), border => border.Name == "MediaGridSurface");
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            Assert.True(panel.IsVisible);
            Assert.Equal(0, Grid.GetColumn(surface));
            Assert.Equal(2, Grid.GetColumn(panel));
            Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());
        });
    }
}
