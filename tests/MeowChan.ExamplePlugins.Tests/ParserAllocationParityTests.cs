using System.Text;
using MeowChan.PluginSdk;
using MeowChan.Plugins.Examples.Fchan;
using MeowChan.Plugins.Examples.SevenChan;

namespace MeowChan.ExamplePlugins.Tests;

// P-054: Fchan/SevenChan scan the shared page from a start index with static, time-bounded patterns. These cases pin
// the observable parser rules (order, duplicates, nesting, Unicode, broken HTML) on large and malformed pages.
public sealed class ParserAllocationParityTests
{
    private const int PostCount = 500;

    [Fact]
    public async Task FchanParsesALargePageWithNestedElementsInSourceOrder()
    {
        string html = FchanThread(PostCount, extraPadding: 2000);
        Assert.True(Encoding.Latin1.GetByteCount(html) >= 1024 * 1024);
        ThreadSnapshot thread = Assert.IsType<ThreadSnapshot>(await ReadFchan(html, "1000"));
        Assert.Equal(Enumerable.Range(0, PostCount).Select(index => (1000 + index).ToString()),
            thread.Snapshot.Posts.Select(post => post.PostId));
        Assert.Equal("text 0 <div>nested</div>", thread.Snapshot.Posts[0].Text);
        Assert.Equal("text 499 <div>nested</div>", thread.Snapshot.Posts[^1].Text);
        Assert.Equal("author 250", thread.Snapshot.Posts[250].Author);
    }

    [Fact]
    public async Task FchanKeepsTheFirstOccurrenceOfARepeatedPostId()
    {
        string html = "<!doctype html><div id=\"whole_thread7\">"
            + "<div id=\"thread7\"><span class=\"postername\">op</span><blockquote>first</blockquote></div>"
            + "<td id=\"reply8\"><span class=\"postername\">a</span><blockquote>original</blockquote></td>"
            + "<td id=\"reply8\"><span class=\"postername\">b</span><blockquote>repeat</blockquote></td></div>";
        ThreadSnapshot thread = Assert.IsType<ThreadSnapshot>(await ReadFchan(html, "7"));
        Assert.Equal(new[] { "7", "8" }, thread.Snapshot.Posts.Select(post => post.PostId));
        Assert.Equal("original", thread.Snapshot.Posts[1].Text);
    }

    [Fact]
    public async Task FchanDecodesLatin1AndKeepsUppercaseTags()
    {
        string html = "<!doctype html><div id=\"whole_thread9\"><DIV id=\"thread9\"><span class=\"subject\">Grüße &amp; ß</span>"
            + "<span class=\"postername\">ä</span><BLOCKQUOTE>Hällo</BLOCKQUOTE></DIV></div>";
        ThreadSnapshot thread = Assert.IsType<ThreadSnapshot>(await ReadFchan(html, "9"));
        Assert.Equal("Grüße & ß", thread.Snapshot.Posts[0].Subject);
        Assert.Equal("Hällo", thread.Snapshot.Posts[0].Text);
    }

    [Theory]
    [InlineData("<div id=\"thread5\"><blockquote>open")]
    [InlineData("<div id=\"thread5\"><div><blockquote>x</blockquote></div>")]
    [InlineData("<td id=\"reply5\"><blockquote>x</blockquote>")]
    public async Task FchanRejectsUnbalancedPostElementsAsInvalidPayload(string html)
    {
        ThreadFailure failure = Assert.IsType<ThreadFailure>(await ReadFchan("<!doctype html>" + html, "5"));
        Assert.Equal("invalid_payload", failure.Failure.Code);
    }

    [Fact]
    public async Task SevenChanParsesALargePageWithNestedDivsInSourceOrder()
    {
        string html = SevenChanThread(PostCount, extraPadding: 2000);
        Assert.True(Encoding.UTF8.GetByteCount(html) >= 1024 * 1024);
        ThreadSnapshot thread = Assert.IsType<ThreadSnapshot>(await ReadSevenChan(html, "2000"));
        Assert.Equal(Enumerable.Range(0, PostCount).Select(index => (2000 + index).ToString()),
            thread.Snapshot.Posts.Select(post => post.PostId));
        Assert.Equal(Enumerable.Range(0, PostCount).Select(index => (long)index), thread.Snapshot.Posts.Select(post => post.Ordinal));
        Assert.Equal("Subject 0 · ünïcødé 🐱", thread.Snapshot.Posts[0].Subject);
        Assert.Equal("message 499", thread.Snapshot.Posts[^1].Text);
        SourceAttachment attachment = Assert.Single(thread.Snapshot.Posts[10].Attachments!);
        Assert.Equal("https://7chan.org/x/src/file10.png", attachment.Url!.AbsoluteUri);
    }

    [Fact]
    public async Task SevenChanStillRejectsARepeatedPostId()
    {
        string html = "<!doctype html><div class=\"post\" id=\"1\"><span class=\"subject\">s</span></div>"
            + "<div class=\"post reply\" id=\"2\"><p class=\"message\">a</p></div>"
            + "<div class=\"post reply\" id=\"2\"><p class=\"message\">b</p></div>";
        ThreadFailure failure = Assert.IsType<ThreadFailure>(await ReadSevenChan(html, "1"));
        Assert.Equal("invalid_payload", failure.Failure.Code);
    }

    [Theory]
    [InlineData("<div class=\"post\" id=\"1\"><div>open")]
    [InlineData("<div class=\"post\" id=\"1\">")]
    public async Task SevenChanRejectsUnbalancedPostsAsInvalidPayload(string html)
    {
        ThreadFailure failure = Assert.IsType<ThreadFailure>(await ReadSevenChan("<!doctype html>" + html, "1"));
        Assert.Equal("invalid_payload", failure.Failure.Code);
    }

    [Fact]
    public async Task SevenChanCatalogKeepsNumberRulesAndSkipsRepeatedThreads()
    {
        string tile(string id, string replies) => $"<a class=\"cattile\" href=\"/x/res/{id}.html\"><span class=\"catsubject\">S{id}</span>"
            + $"<span class=\"catreplies\">{replies}</span><span class=\"catimages\">3 images</span></a>";
        string html = "<!doctype html><!-- kusaba. -->" + tile("10", "R: 12") + tile("11", "99999999999") + tile("10", "R: 1") + tile("012", "1");
        CatalogSnapshot catalog = Assert.IsType<CatalogSnapshot>(await ReadSevenChanCatalog(html));
        Assert.Equal(new[] { "10", "11" }, catalog.Snapshot.Threads.Select(thread => thread.Id.ThreadId));
        Assert.Equal(12, catalog.Snapshot.Threads[0].ReplyCount);
        Assert.Null(catalog.Snapshot.Threads[1].ReplyCount);
        Assert.Equal(3, catalog.Snapshot.Threads[0].AttachmentCount);
    }

    private static string FchanThread(int posts, int extraPadding)
    {
        StringBuilder html = new StringBuilder("<!doctype html><div id=\"whole_thread1000\">");
        string padding = new string('x', extraPadding);
        for (int index = 0; index < posts; index++)
        {
            string tag = index == 0 ? "div" : "td";
            string prefix = index == 0 ? "thread" : "reply";
            html.Append('<').Append(tag).Append(" id=\"").Append(prefix).Append(1000 + index).Append("\">")
                .Append("<span class=\"postername\">author ").Append(index).Append("</span>")
                .Append("<blockquote>text ").Append(index).Append(" <div>nested</div></blockquote>")
                .Append("<p>").Append(padding).Append("</p>")
                .Append("</").Append(tag).Append('>');
        }
        return html.Append("</div>").ToString();
    }

    private static string SevenChanThread(int posts, int extraPadding)
    {
        StringBuilder html = new StringBuilder("<!doctype html><body>");
        string padding = new string('y', extraPadding);
        for (int index = 0; index < posts; index++)
        {
            html.Append("<div class=\"post").Append(index == 0 ? "" : " reply").Append("\" id=").Append(2000 + index).Append('>')
                .Append("<div class=\"post_header\"><span class=\"subject\">Subject ").Append(index).Append(" · ünïcødé 🐱</span></div>")
                .Append("<p class=\"message\">message ").Append(index).Append("</p>")
                .Append("<a href=\"/x/src/file").Append(index).Append(".png\">file").Append(index).Append(".png</a>")
                .Append("<div><div>").Append(padding).Append("</div></div>")
                .Append("</div>");
        }
        return html.Append("</body>").ToString();
    }

    private static Task<ThreadReadResult> ReadFchan(string html, string thread)
        => new FchanPlugin().ReadThreadAsync(new ThreadReadRequest(new SourceThreadId("fchan", "f", thread)),
            Context("fchan", Encoding.Latin1.GetBytes(html)));

    private static Task<ThreadReadResult> ReadSevenChan(string html, string thread)
        => new SevenChanPlugin().ReadThreadAsync(new ThreadReadRequest(new SourceThreadId("sevenchan", "x", thread)),
            Context("sevenchan", Encoding.UTF8.GetBytes(html)));

    private static Task<CatalogReadResult> ReadSevenChanCatalog(string html)
        => new SevenChanPlugin().ReadCatalogAsync(new CatalogReadRequest(new SourceBoardId("sevenchan", "x")),
            Context("sevenchan", Encoding.UTF8.GetBytes(html)));

    private static PluginCallContext Context(string source, byte[] body)
    {
        SettingsSnapshot empty = new SettingsSnapshot("1", Array.Empty<SettingValue>());
        NoOtherServices services = new NoOtherServices();
        return new PluginCallContext(new PluginConfiguration("fixture", empty,
            new Dictionary<string, SettingsSnapshot> { [source] = empty }), new StubHttp(body), services, services, services);
    }

    private sealed class StubHttp(byte[] body) : IHostHttp
    {
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult<HostHttpResult>(new HostHttpResponse(200, request.Url, new Dictionary<string, string>(), body, null));
    }

    private sealed class NoOtherServices : IImageAssetReader, IPluginResources, IPluginLog
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public string? ResolvePath(string logicalName) => throw new InvalidOperationException();
        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException();
    }
}
