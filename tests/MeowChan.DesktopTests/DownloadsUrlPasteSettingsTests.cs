using System.Text.Json;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DownloadsUrlPasteSettingsTests
{
    [Theory]
    [InlineData("https://boards.4chan.org/g/thread/123", true)]
    [InlineData(" https://boards.4chan.org/g/ ", true)]
    [InlineData("https://danbooru.donmai.us/posts/123?q=a%20b", true)]
    [InlineData("https://danbooru.donmai.us/posts?tags=rating:g,s", true)]
    [InlineData("https://boards.4chan.org/g/\n", true)]
    [InlineData("https://example.test/one\r\n\r\nhttp://example.test/two", true)]
    [InlineData("https://example.test/one\nnot a URL", false)]
    [InlineData("https://example.test/one\nftp://example.test/two", false)]
    [InlineData("\r\n  ", false)]
    [InlineData("https://example.test/ https://example.test/second", false)]
    [InlineData("https://example.test/,https://example.test/second", false)]
    [InlineData("not a URL", false)]
    [InlineData("https://", false)]
    [InlineData("https://example.test/a b", false)]
    [InlineData("ftp://example.test", false)]
    public void EveryNonblankLineMustBeAWellFormedHttpUrl(string text, bool eligible) =>
        Assert.Equal(eligible, MainWindow.ArePastedUrls(text));

    [Fact]
    public void TheOptInSurvivesProfileStorageAndPortableRoundTrip()
    {
        Config legacy = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.False(legacy.SubmitUrlsOnPaste);
        using TempDirectory profile = new();
        legacy.SubmitUrlsOnPaste = true;
        legacy.SaveConfig(profile.Path);
        Config saved = Config.LoadConfig(profile.Path);
        Assert.True(saved.SubmitUrlsOnPaste);
        Assert.True(saved.Clone().SubmitUrlsOnPaste);

        Config imported = JsonSerializer.Deserialize(SettingsTransfer.Export(saved).ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.True(imported.SubmitUrlsOnPaste);
        Assert.False(SettingsTransfer.Export(new Config())[nameof(Config.SubmitUrlsOnPaste)]!.GetValue<bool>());
    }
}
