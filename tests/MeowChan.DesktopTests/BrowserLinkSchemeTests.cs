using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class BrowserLinkSchemeTests
{
    [Theory]
    [InlineData("chan", null)]
    [InlineData("A+.0-b", null)]
    [InlineData("4c", "syntax")]
    [InlineData("a", "syntax")]
    [InlineData("", "syntax")]
    [InlineData("üa", "syntax")]
    [InlineData("ｃhan", "syntax")]
    [InlineData("ch_an", "syntax")]
    [InlineData("c h", "syntax")]
    [InlineData("c\nh", "syntax")]
    [InlineData("a:b", "syntax")]
    [InlineData("a/b", "syntax")]
    [InlineData("a\\b", "syntax")]
    [InlineData("chan;", "syntax")]
    [InlineData("MEOWCHAN", "reserved")]
    [InlineData("Meow-Add", "reserved")]
    [InlineData("MEOW-OPEN", "reserved")]
    [InlineData("mS-settings", "reserved")]
    [InlineData("X-test", "reserved")]
    [InlineData("Chrome-extension", "reserved")]
    public void NamesRequireSafeAscii(string name, string? error) =>
        Assert.Equal(error, BrowserLinkNames.Error(name, Config.CustomSchemeLengthDefault));

    [Fact]
    public void StandardAndKnownExternalHandlersAreNeverCustom()
    {
        foreach (string name in ("http https file ftp mailto data javascript about blob chrome edge tel sms irc magnet " +
            "steam zoommtg ssh smb ws wss shell search-ms view-source").Split(' '))
            Assert.Equal("reserved", BrowserLinkNames.Error(name.ToUpperInvariant(), 32));
        Assert.Null(BrowserLinkNames.Error("ab", 2));
        Assert.Equal("length", BrowserLinkNames.Error("abc", 2));
        Assert.Null(BrowserLinkNames.Error(new string('a', 64), 64));
        Assert.Equal("length", BrowserLinkNames.Error(new string('a', 65), 65));
    }

    [Fact]
    public void ProfileRepairsBoundsAndFiltersInvalidAndDuplicateSchemes()
    {
        using TempDirectory folder = new();
        File.WriteAllText(Path.Combine(folder.Path, "settings.json"), """
            {"CustomSchemeCount":33,"CustomSchemeLength":1,"CustomBrowserSchemes":[null,
            {"Name":"C4","Action":"add"},{"Name":"c4","Action":"open"},{"Name":"xxx","Action":"open"},
            {"Name":"xx","Action":"other"},{"Name":"4c","Action":"open"}]}
            """);
        var config = Config.LoadConfig(folder.Path);
        Assert.Equal(32, config.CustomSchemeCount);
        Assert.Equal(2, config.CustomSchemeLength);
        Assert.Equal(new BrowserLinkScheme("c4", "add"), Assert.Single(config.CustomBrowserSchemes));
        Assert.Equal(["meowchan", "meow-open", "meow-add", "c4"], config.ActiveBrowserSchemes());
        config.CustomSchemeCount = 0;
        Assert.Throws<ArgumentException>(config.Validate);
        Assert.Equal(["meowchan", "meow-open", "meow-add"], config.ActiveBrowserSchemes());
    }

    [Fact]
    public void SettingsTransferAndClonePreserveTheListAndIndividualSwitches()
    {
        Config source = new()
        {
            EnableMeowOpen = false, EnableMeowAdd = false, EnableMeowChan = false,
            CustomSchemeCount = 2, CustomSchemeLength = 6, CustomBrowserSchemes = [new("chan", "open"), new("arch", "add")]
        };
        string json = SettingsTransfer.Export(source).ToJsonString();
        Config restored = Assert.IsType<Config>(SettingsTransfer.TryImport(json).Settings);
        Config copy = new();
        copy.CopyFrom(source);
        foreach (Config config in new[] { source.Clone(), restored, copy })
        {
            Assert.NotSame(source.CustomBrowserSchemes, config.CustomBrowserSchemes);
            Assert.Equal(source.CustomBrowserSchemes, config.CustomBrowserSchemes);
            Assert.Equal(["chan", "arch"], config.ActiveBrowserSchemes());
            Assert.Equal(2, config.CustomSchemeCount);
            Assert.Equal(6, config.CustomSchemeLength);
        }
        foreach (string replacement in new[] { "CHAN", "http", "4c", "toolong" })
            Assert.False(SettingsTransfer.TryImport(json.Replace("\"arch\"", $"\"{replacement}\"")).IsSuccess);
    }
}
