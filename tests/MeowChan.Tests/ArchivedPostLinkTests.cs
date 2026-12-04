using MeowChan.Archive;

namespace MeowChan.Tests;

public sealed class ArchivedPostLinkTests
{
    [Theory]
    [InlineData("https://boards.4chan.org/g/thread/123#p124", "4chan", "g", "123", "124")]
    [InlineData(" https://boards.4channel.org/G/thread/123/title?x=1#p124 ", "4chan", "g", "123", "124")]
    [InlineData("https://boards.4chan.org/b/thread/123#p124", "4chan", "b", "123", "124")]
    [InlineData("https://8kun.top/g/res/123.html#124", "8kun", "g", "123", "124")]
    [InlineData("http://www.8kun.top/g/res/00123.html#p00124", "8kun", "g", "00123", "00124")]
    public void ParsesTheCompleteArchiveIdentity(string link, string source, string board, string thread, string post)
    {
        Assert.True(ArchivedPostLink.TryParse(link, out ArchivePostId? target));
        Assert.Equal(new ArchivePostId(new ResourceId(source, board, thread), post), target);
    }

    [Theory]
    [InlineData("https://boards.4chan.org/g/thread/123")]
    [InlineData("https://boards.4chan.org/g/thread/123#124")]
    [InlineData("https://8kun.top/g/res/123.html#")]
    [InlineData("https://8kun.top/g/res/123.html#catalog")]
    [InlineData("https://boards.4chan.org.example/g/thread/123#p124")]
    [InlineData("https://user@boards.4chan.org/g/thread/123#p124")]
    [InlineData("https://boards.4chan.org:8080/g/thread/123#p124")]
    [InlineData("https://8kun.top/g/thread/123#124")]
    [InlineData("https://boards.4chan.org/g/res/123.html#p124")]
    [InlineData("https://boards.4chan.org/K/thread/123#p124")]
    public void RefusesLinksWithoutAnExactSupportedPostIdentity(string link)
    {
        Assert.False(ArchivedPostLink.TryParse(link, out ArchivePostId? target));
        Assert.Null(target);
    }
}
