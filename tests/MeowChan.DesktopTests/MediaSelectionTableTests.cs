using MeowChan;
using Xunit;

namespace MeowChan.DesktopTests;

public sealed class MediaSelectionTableTests
{
    [Theory]
    [InlineData("Page 2.png", "Page 2.png")]
    [InlineData("a\tb\r\nc", "a b  c")]
    [InlineData("=1+1.png", "'=1+1.png")]
    [InlineData("\t @risk", "'  @risk")]
    [InlineData("\uFEFF＋risk", "'\uFEFF＋risk")]
    [InlineData("\"quoted\".png", "'\"quoted\".png")]
    [InlineData(null, "")]
    public void TextCellsKeepOneColumnAndCannotOpenAFormula(string? filename, string expected) =>
        Assert.Equal(expected, MediaPage.TableCell(filename));
}
