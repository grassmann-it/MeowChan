using MeowChan.Desktop.Booru;
using Xunit;

namespace MeowChan.DesktopTests;

public sealed class BooruTitleSourceTests
{
    [Fact]
    public void BoundSearchTabShowsItsDisplayName() =>
        Assert.Equal("Gelbooru", BooruWorkbenchModel.TitleSourceName(false, "Other", "  Gelbooru ", true));

    [Fact]
    public void RestoredTabWithMissingOrDisabledSourceNeverShowsTheRawSourceId() =>
        Assert.Null(BooruWorkbenchModel.TitleSourceName(false, "Danbooru", "removed-source-id", false));

    [Fact]
    public void WatchersTabNamesTheDisplayedWatcherBindingNotTheSearchName()
    {
        Assert.Equal("Danbooru", BooruWorkbenchModel.TitleSourceName(true, "Danbooru", "Gelbooru", true));
        Assert.Equal("Danbooru", BooruWorkbenchModel.TitleSourceName(true, "Danbooru", "removed-source-id", false));
    }

    [Theory]
    [InlineData(false, null, "", true)]
    [InlineData(true, " ", "Gelbooru", true)]
    public void BlankNamesFallBackToTheNeutralPageName(bool watchers, string? watcher, string view, bool bound) =>
        Assert.Null(BooruWorkbenchModel.TitleSourceName(watchers, watcher, view, bound));
}
