using MeowChan.Desktop;
using static MeowChan.Desktop.ArchivePagerPanel;

namespace MeowChan.DesktopTests;

public sealed class ArchiveFooterLayoutTests
{
    [Fact]
    public void WiderFooterOffersMorePagesAndAccountsForLargerNumbers()
    {
        Assert.Equal(5, PageSlots(160, 12));
        Assert.Equal(10, PageSlots(336, 12));
        Assert.Equal(18, PageSlots(560, 12));
        Assert.Equal(11, PageSlots(560, 1200));
        Assert.Equal(19, PageSlots(double.PositiveInfinity, 12));
        Assert.Equal(Enumerable.Range(1, 12), PageButtons(1, 12, 18).Select(button => button.Target));
        Assert.Empty(PageButtons(1, 0, 5));
    }

    [Theory]
    [InlineData(1, new int[] { 1, 2, 3, 4, 5, 6, 12 }, new int[] { 5 })]
    [InlineData(6, new int[] { 1, 2, 5, 6, 7, 11, 12 }, new int[] { 1, 5 })]
    [InlineData(12, new int[] { 1, 7, 8, 9, 10, 11, 12 }, new int[] { 1 })]
    public void BoundaryAndMiddleKeepTheCurrentPageAndJumpIntoOmittedPages(int page, int[] targets, int[] gaps)
    {
        IReadOnlyList<PageButton> buttons = PageButtons(page, 12, 7);
        Assert.Equal(targets, buttons.Select(button => button.Target));
        Assert.Equal(gaps, buttons.Select((button, index) => (button, index))
            .Where(item => item.button.Kind != ButtonKind.Page).Select(item => item.index));
        Assert.Contains(new PageButton(ButtonKind.Page, page), buttons);
    }

    [Fact]
    public void NarrowFooterUsesOneNumberBetweenTwoGapsAtLargeOffsets()
    {
        IReadOnlyList<PageButton> buttons = PageButtons(20_000_000, 42_949_673, 5);
        Assert.Equal(new[]
        {
            new PageButton(ButtonKind.Page, 1), new PageButton(ButtonKind.BackwardGap, 19_999_995),
            new PageButton(ButtonKind.Page, 20_000_000), new PageButton(ButtonKind.ForwardGap, 20_000_005),
            new PageButton(ButtonKind.Page, 42_949_673)
        }, buttons);
    }
}
