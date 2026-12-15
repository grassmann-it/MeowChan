using MeowChan.Booru;

namespace MeowChan.Tests.Booru;

public sealed class BooruContentBlacklistAppendTests
{
    [Theory]
    [InlineData("cat")]
    [InlineData("long_hair")]
    [InlineData("1girl")]
    [InlineData("blue_eyes_(tag)")]
    [InlineData("foo-bar")]
    [InlineData("猫")]
    public void IsStandaloneTagAcceptsValidSingleTags(string tag) =>
        Assert.True(BooruContentBlacklist.IsStandaloneTag(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" cat")]
    [InlineData("cat ")]
    [InlineData("cat\n")]
    [InlineData("cat dog")]
    [InlineData("cat\tdog")]
    [InlineData("cat\ndog")]
    [InlineData("-cat")]
    [InlineData("rating:general")]
    [InlineData("rating:safe")]
    [InlineData("rating:s")]
    [InlineData("RATING:E")]
    [InlineData("score:<5")]
    [InlineData("score:<-2")]
    [InlineData("tag:meta")]
    [InlineData("*wild*")]
    [InlineData("a+b")]
    [InlineData("a~b")]
    [InlineData("a?b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("a=b")]
    [InlineData("a\"b")]
    [InlineData("cat\u0007")]
    public void IsStandaloneTagRejectsInvalidOrCompositeExpressions(string? tag) =>
        Assert.False(BooruContentBlacklist.IsStandaloneTag(tag));

    [Fact]
    public void ContainsStandaloneTagMatchesExactAndCaseInsensitiveSingleTagRulesOnly()
    {
        Assert.True(BooruContentBlacklist.ContainsStandaloneTag("cat\ndog", "cat"));
        Assert.True(BooruContentBlacklist.ContainsStandaloneTag("  cat  \ndog", "cat"));
        Assert.True(BooruContentBlacklist.ContainsStandaloneTag("Cat\ndog", "cat"));
        Assert.True(BooruContentBlacklist.ContainsStandaloneTag("cat\ndog", "CAT"));

        Assert.False(BooruContentBlacklist.ContainsStandaloneTag("cat dog", "cat"));
        Assert.False(BooruContentBlacklist.ContainsStandaloneTag("cat -dog", "cat"));
        Assert.False(BooruContentBlacklist.ContainsStandaloneTag("-cat", "cat"));
        Assert.False(BooruContentBlacklist.ContainsStandaloneTag("dog\nbird", "cat"));
        Assert.False(BooruContentBlacklist.ContainsStandaloneTag(string.Empty, "cat"));
        Assert.False(BooruContentBlacklist.ContainsStandaloneTag("cat\ntag:invalid", "cat"));
    }

    [Fact]
    public void TryAppendStandaloneTagAppendsToEmptyWithoutAndWithTrailingNewline()
    {
        Assert.True(BooruContentBlacklist.TryAppendStandaloneTag(string.Empty, "spoiler_tag", out string fromEmpty));
        Assert.Equal("spoiler_tag", fromEmpty);

        Assert.True(BooruContentBlacklist.TryAppendStandaloneTag("cat\ndog", "spoiler_tag", out string withoutNewline));
        Assert.Equal("cat\ndog\nspoiler_tag", withoutNewline);

        Assert.True(BooruContentBlacklist.TryAppendStandaloneTag("cat\n", "spoiler_tag", out string withLf));
        Assert.Equal("cat\nspoiler_tag", withLf);

        Assert.True(BooruContentBlacklist.TryAppendStandaloneTag("cat\r\n", "spoiler_tag", out string withCrLf));
        Assert.Equal("cat\r\nspoiler_tag", withCrLf);

        Assert.True(BooruContentBlacklist.TryAppendStandaloneTag("cat dog", "cat", out string alongsideComposite));
        Assert.Equal("cat dog\ncat", alongsideComposite);
    }

    [Fact]
    public void TryAppendStandaloneTagRejectsDuplicatesInvalidTagsAndBrokenExistingRules()
    {
        Assert.False(BooruContentBlacklist.TryAppendStandaloneTag("cat\ndog", "cat", out string exactDuplicate));
        Assert.Equal("cat\ndog", exactDuplicate);

        Assert.False(BooruContentBlacklist.TryAppendStandaloneTag("Cat\ndog", "cat", out string caseDuplicate));
        Assert.Equal("Cat\ndog", caseDuplicate);

        Assert.False(BooruContentBlacklist.TryAppendStandaloneTag("cat", "-bad", out string negatedTag));
        Assert.Equal("cat", negatedTag);

        Assert.False(BooruContentBlacklist.TryAppendStandaloneTag("cat", "rating:safe", out string ratingTag));
        Assert.Equal("cat", ratingTag);

        Assert.False(BooruContentBlacklist.TryAppendStandaloneTag("cat", "two words", out string spacedTag));
        Assert.Equal("cat", spacedTag);

        Assert.False(BooruContentBlacklist.TryAppendStandaloneTag("tag:broken", "cat", out string brokenExisting));
        Assert.Equal("tag:broken", brokenExisting);
    }
}
