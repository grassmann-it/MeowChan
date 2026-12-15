using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

public sealed class DownloadSearchTests
{
    [Fact]
    public void SearchesTitleBoardIdAndUrlCaseInsensitivelyWithoutASearchLanguage()
    {
        using ThreadRow row = new(new DesktopThreadEntry(1, new ThreadSnapshot(new ResourceId("fixture", "g", "1234"),
            "https://fixture.invalid/g/thread/1234", "Literal [Example]", "/never/read", ThreadActivity.Pending,
            ThreadSourceState.Active, null, 0, 0, new Dictionary<string, FailureInfo>(), null, new DownloadCounts(0, 0)), "Fixture", "Technology"));
        Assert.True(new DownloadSearch.Query("  [EXAMPLE]  ").Matches(row));
        Assert.True(default(DownloadSearch.Query).Matches(row));
        foreach (string query in new[] { "[EXAMPLE]", "technOLOGY", "g", "1234", "FIXTURE.INVALID", "  " })
            Assert.True(DownloadSearch.Matches(row, query));
        Assert.False(DownloadSearch.Matches(row, ".*"));
        Assert.False(DownloadSearch.Matches(row, "unmatched"));
    }

    [Fact]
    public void BoardSnapshotsUseTheSameLiteralQueryAndMissingFieldsAreEmpty()
    {
        using BoardRow row = new(new DesktopBoardEntry(2, new BoardSnapshot(new ResourceId("fixture", "sci"),
            "https://fixture.invalid/sci/", "Science", "/never/read", null, null), "Fixture", ""));
        Assert.True(new DownloadSearch.Query("  SCIENCE  ").Matches(row));
        Assert.True(default(DownloadSearch.Query).Matches(row));
        Assert.True(DownloadSearch.Matches(row, "SCIENCE"));
        Assert.True(DownloadSearch.Matches(row, "sci/"));
        Assert.True(DownloadSearch.Matches(null, null, string.Empty));
        Assert.False(DownloadSearch.Matches("missing", null, string.Empty));
    }

    [Fact]
    public void SourceNameFindsRowsWhoseUrlUsesAnotherHost()
    {
        // The source name is the first word of the Source / board column; "8kun" must find its rows even when their URL names another host.
        using ThreadRow thread = new(new DesktopThreadEntry(3, new ThreadSnapshot(new ResourceId("eightkun", "tech", "99"),
            "https://mirror.invalid/tech/res/99.html", "Thread", "/never/read", ThreadActivity.Pending,
            ThreadSourceState.Active, null, 0, 0, new Dictionary<string, FailureInfo>(), null, new DownloadCounts(0, 0)), "8kun", "Technology"));
        using BoardRow board = new(new DesktopBoardEntry(4, new BoardSnapshot(new ResourceId("fourchan", "g"),
            "https://mirror.invalid/g/", "Technology", "/never/read", null, null), "4chan", "Technology"));
        Assert.True(DownloadSearch.Matches(thread, "8KUN"));
        Assert.True(DownloadSearch.Matches(board, "4chan"));
        Assert.False(DownloadSearch.Matches(thread, "4chan"));
        Assert.False(DownloadSearch.Matches(board, "8kun"));
    }
}
