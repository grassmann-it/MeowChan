using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;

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

    [Fact]
    public void TableUsesOneDisplayedOccurrenceAndKeepsUnknownNumbersBlank()
    {
        MediaLibraryEntry shown = new(new ResourceId("test", "board", "thread"), "Thread", 1, default, null,
            "1", 1, null, 0, null, "/files", "1", new string('a', 64), 0, "1", "original", "Shown.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibraryEntry hidden = shown with { Name = "Hidden.png", PostId = "2" };
        MediaLibraryEntry missing = shown with { Presence = MediaLibraryPresence.Missing, Name = "Missing.png", Length = null };
        MediaLibraryTileRow first = new(new(shown, [shown, hidden]), 0,
            _ => new(MediaLibraryFlag.Unknown, true, 3, false, [], [], null));
        MediaLibraryTileRow second = new(new(missing, [missing]), 1);
        Assert.Equal("File\tBytes\tStars\tColor\r\nShown.png\t0\t3\t\r\nMissing.png\t\t\t",
            MediaPage.SelectionTableText(["File", "Bytes", "Stars", "Color"], [first, second]));
    }
}
