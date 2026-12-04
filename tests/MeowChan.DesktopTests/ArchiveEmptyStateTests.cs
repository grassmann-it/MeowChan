using MeowChan.Archive;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

public sealed class ArchiveEmptyStateTests
{
    [Fact]
    public void SortingAloneDoesNotTurnAnEmptyCollectionIntoAFilteredResult()
    {
        foreach (ArchiveThreadSort sort in Enum.GetValues<ArchiveThreadSort>())
            Assert.False(ArchivePage.HasArchiveConstraints(new ArchiveThreadQuery(Sort: sort), 0));
        Assert.False(ArchivePage.HasArchiveConstraints(new ArchiveThreadQuery(Text: " \t "), 0));
    }

    [Fact]
    public void EveryRestrictiveAppliedInputExplainsNullResultsAsFiltered()
    {
        ArchiveThreadQuery[] queries =
        {
            new(Text: "needle"), new(Source: "source"), new(Board: "board"),
            new(SourceState: ThreadSourceState.NotFound), new(CaptureEnabled: false), new(HasPosts: false)
        };
        Assert.All(queries, query => Assert.True(ArchivePage.HasArchiveConstraints(query, 0)));
        foreach (int workFilter in Enumerable.Range(1, 5))
            Assert.True(ArchivePage.HasArchiveConstraints(new ArchiveThreadQuery(), workFilter));
    }

    [Fact]
    public void TheReaderSelectHintStandsOnlyWhileThereIsAThreadToSelect()
    {
        // A1: a loaded list with threads and no open thread shows the hint.
        Assert.True(ArchivePage.ShowsArchiveSelectHint(threadShown: false, busy: false, listLoaded: true, listTotal: 3));
        // Before the first load the hint keeps its old place (the list may still bring threads).
        Assert.True(ArchivePage.ShowsArchiveSelectHint(threadShown: false, busy: false, listLoaded: false, listTotal: 0));
        // An empty archive has its one empty state in the list; the reader stays empty.
        Assert.False(ArchivePage.ShowsArchiveSelectHint(threadShown: false, busy: false, listLoaded: true, listTotal: 0));
        Assert.False(ArchivePage.ShowsArchiveSelectHint(threadShown: true, busy: false, listLoaded: true, listTotal: 3));
        Assert.False(ArchivePage.ShowsArchiveSelectHint(threadShown: false, busy: true, listLoaded: true, listTotal: 3));
    }

    [Fact]
    public void TheListFooterStandsOnlyWhileItShowsAPagerOrTheSelection()
    {
        // A5: no empty bordered strip ("0–0 of 0") under an empty or one-page list.
        Assert.False(ArchivePage.ShowsArchiveResultsBar(pagerShown: false, selectionSummaryShown: false));
        Assert.True(ArchivePage.ShowsArchiveResultsBar(pagerShown: true, selectionSummaryShown: false));
        Assert.True(ArchivePage.ShowsArchiveResultsBar(pagerShown: false, selectionSummaryShown: true));
        Assert.Equal(0, ArchivePage.ResultsPageCount(0));
        Assert.Equal(1, ArchivePage.ResultsPageCount(1));
    }
}
