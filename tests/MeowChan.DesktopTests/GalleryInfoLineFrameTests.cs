using Avalonia.Media;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

// V2 (polish plan 04.12.2026): the gallery's info line is no second framed bar under the toolbar.
public sealed class GalleryInfoLineFrameTests
{
    [Fact]
    public void DockedTheInfoLineHasNoPlateOverThePictureItKeepsItsTranslucentOne()
    {
        IBrush plate = new SolidColorBrush(Color.FromArgb(232, 27, 30, 34));
        Assert.Same(Brushes.Transparent, GalleryViewer.InfoLineBackground(overlay: false, plate));
        Assert.Same(plate, GalleryViewer.InfoLineBackground(overlay: true, plate));
    }

    [Fact]
    public void TheInfoLineHasNoFrameOfItsOwn()
    {
        string viewer = File.ReadAllText(Path.GetFullPath(Path.Combine(SourceDirectory(), "../..", "Desktop/GalleryViewer.cs")));
        int start = viewer.IndexOf("_infoOverlay = new()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string declaration = viewer[start..viewer.IndexOf("};", start, StringComparison.Ordinal)];
        Assert.Contains("BorderThickness = new Thickness(0)", declaration);
        Assert.Contains("Background = Brushes.Transparent", declaration);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
