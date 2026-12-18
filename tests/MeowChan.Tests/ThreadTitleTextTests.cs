using System.Globalization;
using MeowChan.Archive;
using Xunit.Abstractions;

namespace MeowChan.Tests;

public sealed class ThreadTitleTextTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(null, "")]
    [InlineData(" \r\n\t ", "")]
    [InlineData("<b>Hello &amp; world</b><br>next\nline<script>hidden()</script>", "Hello & world next line")]
    [InlineData("A\u202E\u0001 B &lt;literal&gt;", "A B <literal>")]
    public void HtmlBecomesInertSingleLine(string? html, string expected) =>
        Assert.Equal(expected, ThreadTitleText.FromPlainText(ArchiveText.PlainText(html)));

    [Fact]
    public void ShorteningPreservesCombiningCharactersAndJoinedEmoji()
    {
        const string grapheme = "👩🏽‍💻";
        string text = new string('x', ThreadTitleText.MaximumTextElements - 1) + grapheme + "e\u0301";
        string title = ThreadTitleText.FromPlainText(text);
        Assert.Equal(new string('x', ThreadTitleText.MaximumTextElements - 1) + grapheme + "…", title);
        Assert.Equal(ThreadTitleText.MaximumTextElements + 1, new StringInfo(title).LengthInTextElements);
        Assert.Equal("e\u0301 " + grapheme, ThreadTitleText.FromPlainText("e\u0301 " + grapheme));
    }

    [Fact]
    public void PlainCatalogTextIsNotParsedAgainAsHtml() =>
        Assert.Equal("<b>literal &amp; text</b>", ThreadTitleText.FromPlainText("<b>literal &amp; text</b>"));

    [Fact]
    public void RestoringAKnownOpeningTitleAllocatesOnlyTheCallerPlainText()
    {
        using StubImageBoard source = new();
        ProbeThread thread = new(source.Board, new Uri("https://stub.test/g/thread/123"));
        thread.SetOpeningTitle("Live opening");
        string html = string.Concat(Enumerable.Repeat("<s>Archived spoiler</s> Archived opening<br>", 4000));

        void Restore() => thread.RestoreTitleMetadata("", ArchiveText.PlainText(html), html);
        Restore();
        long start = GC.GetAllocatedBytesForCurrentThread();
        _ = ArchiveText.PlainText(html);
        long plainBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        _ = ThreadTitleText.FromPlainText(ArchiveText.PlainText(html));
        _ = ThreadTitleText.FromHtml(html);
        _ = ThreadTitleText.FromHtml(html, showSpoilers: true);
        long fullTitleBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        Restore();
        long restoreBytes = GC.GetAllocatedBytesForCurrentThread() - start;

        output.WriteLine($"Plain text {plainBytes:N0} bytes, all title forms {fullTitleBytes:N0} bytes, ignored restore {restoreBytes:N0} bytes.");
        Assert.InRange(restoreBytes, plainBytes, plainBytes + 1024);
        Assert.True(restoreBytes < fullTitleBytes);
        Assert.Equal("Live opening", thread.Title);
    }

    [Fact]
    public void RestoreFillsAnEmptyTitleAndLiveExplicitEmptyStillClearsIt()
    {
        using StubImageBoard source = new();
        ProbeThread thread = new(source.Board, new Uri("https://stub.test/g/thread/123"));
        string fallback = thread.Title;
        thread.RestoreTitleMetadata("", "", null);
        Assert.Equal(fallback, thread.Title);
        thread.RestoreTitleMetadata("", "Archived opening", "<b>Archived opening</b>");
        Assert.Equal("Archived opening", thread.Title);
        thread.SetOpeningTitle("", html: "");
        Assert.Equal(fallback, thread.Title);
        thread.RestoreTitleMetadata("", "New opening", "<b>New opening</b>");
        Assert.Equal("New opening", thread.Title);
    }

    [Fact]
    public void PartialSnapshotFirstReplyIsNotAnOpeningPost()
    {
        ResourceId id = new("source", "b", "42");
        Assert.Null(ThreadTitleText.OpeningHtml(id, [new("43", 0, PostFieldPresence.Html, Html: "reply")]));
        Assert.Null(ThreadTitleText.OpeningHtml(id, [new("42", 0, PostFieldPresence.None, Html: "absent field")]));
        Assert.Equal("OP", ThreadTitleText.OpeningHtml(id, [new("43", 0, PostFieldPresence.Html, Html: "reply"),
            new("42", 10, PostFieldPresence.Html, Html: "OP")]));
    }
}
