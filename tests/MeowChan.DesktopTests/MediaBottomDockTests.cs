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
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right }, save: false);
            Assert.Equal("MediaBodyRow", Assert.IsType<Grid>(page.Content).Name);
            Assert.Contains(page.GetLogicalDescendants().OfType<Border>(), border => border.Name == "MediaGridSurface");
            Assert.NotNull(page.Panel);
            Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());
        });
    }
}
