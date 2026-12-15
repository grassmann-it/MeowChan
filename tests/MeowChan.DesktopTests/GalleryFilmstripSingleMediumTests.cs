using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

// V4 (polish plan 04.12.2026): no full-width filmstrip band for exactly one medium; it returns as soon as there is a choice.
public sealed class GalleryFilmstripSingleMediumTests
{
    [Fact]
    public void TheBandStandsOnlyWhileItOffersAChoice()
    {
        Assert.False(GalleryViewer.FilmstripHasChoice(count: 0, hasMore: false));
        Assert.False(GalleryViewer.FilmstripHasChoice(count: 0, hasMore: true));
        Assert.False(GalleryViewer.FilmstripHasChoice(count: 1, hasMore: false));
        // One medium with further media to load keeps the band: its "load more" tile is the way on.
        Assert.True(GalleryViewer.FilmstripHasChoice(count: 1, hasMore: true));
        Assert.True(GalleryViewer.FilmstripHasChoice(count: 2, hasMore: false));
    }

    [Fact]
    public void TheViewerAsksForAChoiceInsteadOfAnyEntry()
    {
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(SourceDirectory(), "../..", "Desktop/GalleryViewer.Filmstrip.cs")));
        Assert.Contains("FilmstripHasChoice(_filmstrip.Count, _filmstrip.HasMore) && !_terminalRetirement", source);
        Assert.DoesNotContain("_filmstrip.Count > 0 && !_terminalRetirement", source);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
