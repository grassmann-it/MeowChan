namespace MeowChan.DesktopTests;

// F2/R2 and R3: a gallery suspended behind the reader ("Show in thread", T) is a legal state of the reader.
public sealed class GalleryReaderSuspendedStateTests
{
    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    [Fact]
    public void ReaderRefreshAndItsShortcutsAcceptASuspendedGallery()
    {
        Assert.Contains("private bool GalleryAllowsReader => _gallery == null || _gallerySuspended;", Source("Desktop/Shell/MainWindow.Gallery.cs"));
        Assert.Contains("ReaderRefreshAllowed = () => !_isClosing && GalleryAllowsReader &&", Source("Desktop/Shell/MainWindow.Navigation.cs"));
        Assert.Contains("bool ReaderShown() => GalleryAllowsReader && !HasBlockingPageDecision()", Source("Desktop/Shell/MainWindow.Shortcuts.cs"));
    }

    [Fact]
    public void ShowInMediaLeavesASuspendedGalleryAndTheReaderWithoutReturningToIt()
    {
        string media = Source("Desktop/Shell/MainWindow.ThreadMedia.cs");
        Assert.Contains("if (_gallerySuspended) CloseGallery(restoreOrigin: false);", media);
        Assert.Contains("if (_gallery == null) CloseLargeReader(restoreOrigin: false);", media);
        Assert.DoesNotContain("if (_largeReaderOpen && _gallery == null) CloseLargeReader", media);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(media, "LeaveReaderForMedia\\(\\);").Count);
    }
}
