using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

/// <summary>Shared display title priority and the existing Downloads truncation.</summary>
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
        Assert.Equal(title, ThreadTitleText.Display(Id, null, ThreadTitleText.FromHtml("<p><a href=\"#p9\" class=\"quotelink\">&gt;&gt;9</a> Hello<br>world &amp; more</p>")));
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
    public void ThreadWithoutSubjectAndTextFallsBackToPostNumber()
    {
        Assert.Equal("No. 123", View("", null).DisplayTitle);
        Assert.Equal("No. 123", ThreadTitleText.Display(Id, " ", ThreadTitleText.FromHtml(" ")));
    }

    [Theory]
    [InlineData("&gt;&gt;9 Hello", "Hello")]
    [InlineData("&gt;&gt;&gt;/g/123 Hello see https://example.test/a?b=1 now", "Hello see now")]
    [InlineData("Hello www.example.test/x", "Hello")]
    [InlineData("&gt;&gt;9 &gt;&gt;10", "No. 123")]
    [InlineData("<blockquote>quote</blockquote><a href='/post/42'>link label</a>&gt;quote line", "No. 123")]
    [InlineData("<s>hidden spoiler</s>", "No. 123")]
    [InlineData("visible<br><span class='spoiler'><a href='/edge'>hidden link</a>secret</span><br>next", "visible next")]
    public void QuoteReferencesAndUrlsAreNotPartOfTheTitle(string text, string expected) =>
        Assert.Equal(expected, View("", text).DisplayTitle);

    [Fact]
    public void SpoilersCanContributeWhenAlwaysShown()
    {
        Assert.Equal("Opening secret words", ThreadTitleText.FromHtml("Opening <s>secret</s> words", showSpoilers: true));
    }
}
