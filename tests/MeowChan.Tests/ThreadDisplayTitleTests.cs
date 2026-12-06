using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

/// <summary>One display-title function for every surface: subject, else shortened opening text, else source /board/ number.</summary>
public sealed class ThreadDisplayTitleTests
{
    private static readonly ResourceId Id = new("4chan", "g", "123");

    private static ArchivedThreadView View(string title, string? openingHtml) => new(
        new ArchiveThreadSummary(Id, "https://boards.4chan.org/g/thread/123", title, "", ThreadSourceState.Active, true,
            DateTimeOffset.UnixEpoch, null, 1, 0),
        new[] { new CapturedPost("123", 0, PostFieldPresence.Html, Html: openingHtml) }, decimalPostOrder: true);

    [Fact]
    public void SubjectWinsOverOpeningText() =>
        Assert.Equal("Subject", View("Subject", "<p>Body text</p>").DisplayTitle);

    [Fact]
    public void ThreadWithoutSubjectShowsShortenedOpeningText()
    {
        string title = View("", "<p><a href=\"#p9\" class=\"quotelink\">&gt;&gt;9</a> Hello<br>world &amp; more</p>").DisplayTitle;
        Assert.Equal(title, ThreadTitleText.Display(Id, null, ArchiveText.PlainText("<p><a href=\"#p9\" class=\"quotelink\">&gt;&gt;9</a> Hello<br>world &amp; more</p>")));
        Assert.Equal("Hello world & more", title);
    }

    [Fact]
    public void LongOpeningTextIsShortenedToTheSharedLimit()
    {
        string title = View("  ", "<p>" + new string('x', 500) + "</p>").DisplayTitle;
        Assert.Equal(ThreadTitleText.MaximumTextElements + 1, title.Length);
        Assert.EndsWith("…", title);
    }

    [Fact]
    public void ThreadWithoutSubjectAndTextFallsBackToBoardAndNumber()
    {
        Assert.Equal("4chan /g/ 123", View("", null).DisplayTitle);
        Assert.Equal("4chan /g/ 123", ThreadTitleText.Display(Id, " ", " "));
    }

    [Theory]
    [InlineData(">>9 Hello", "Hello")]
    [InlineData(">>>/g/123 Hello see https://example.test/a?b=1 now", "Hello see now")]
    [InlineData("Hello www.example.test/x", "Hello")]
    [InlineData(">>9 >>10", "4chan /g/ 123")]
    public void QuoteReferencesAndUrlsAreNotPartOfTheTitle(string text, string expected) =>
        Assert.Equal(expected, ThreadTitleText.Display(Id, "", text));

    [Fact]
    public void ArchiveRowAndDownloadUseTheSameFunction()
    {
        const string text = "Opening words";
        Assert.Equal(ThreadTitleText.FromPlainText(text), ThreadTitleText.Display(Id, "", text));
    }
}
