using System.Text.Json;
using Avalonia;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

public sealed class MediaPostDockTests
{
    [Theory]
    [InlineData(320)]
    [InlineData(360)]
    [InlineData(420)]
    public void TheSideDockAllocatesOneClosedRowAndKeepsAtLeastFortyFourPercentForTheStage(int width)
    {
        Size size = new(width, 420);
        Assert.Equal(new Rect(0, 380, width, 40), MediaPostDock.PostBounds(size, bottom: false, expanded: false));
        Rect expanded = MediaPostDock.PostBounds(size, bottom: false, expanded: true);
        Assert.Equal(width, expanded.Width);
        Assert.Equal(size.Height, expanded.Bottom);
        Assert.InRange(expanded.Height, 180, size.Height * 0.56);
        Assert.True(expanded.Top >= size.Height * 0.44);
    }

    [Theory]
    [InlineData(1920, 691.2)]
    [InlineData(1380, 496.8)]
    [InlineData(900, 340)]
    public void TheBottomDockKeepsThePostBesideTheStage(double width, double expectedPostWidth)
    {
        Size size = new(width, 280);
        Rect post = MediaPostDock.PostBounds(size, bottom: true, expanded: true);
        Assert.Equal(expectedPostWidth, post.Width, 2);
        Assert.Equal(0, post.Top);
        Assert.Equal(size.Height, post.Height);
        Assert.Equal(size.Width, post.Right);
        Assert.True(post.Left > 300);
        Assert.Equal(new Rect(0, 240, width, 40), MediaPostDock.PostBounds(size, bottom: true, expanded: false));
    }

    [Fact]
    public void VeryNarrowBottomDockStillLeavesRoomForTheStage()
    {
        Rect post = MediaPostDock.PostBounds(new Size(420, 270), bottom: true, expanded: true);
        Assert.Equal(420, post.Width);
        Assert.True(post.Top > 110);
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void MediaPostUsesPlainPAndGalleryKeepsShiftP(ShortcutPlatform platform)
    {
        var media = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get("media.post.toggle"), platform));
        Assert.Equal(ShortcutGesture.Parse("P").Resolve(platform), media.Resolve(platform));
        Assert.Contains(EffectiveShortcutBindings.Defaults(CommandCatalog.Get("gallery.context-toggle"), platform),
            gesture => gesture.Resolve(platform).Equals(ShortcutGesture.Parse("Shift+P").Resolve(platform)));
    }

    [Fact]
    public void PostExpansionSurvivesPersistenceAndOrdinarySettingsSaves()
    {
        Config config = new() { MediaSidebarPostExpanded = true };
        var persisted = JsonSerializer.Deserialize(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Config copied = new();
        copied.CopyFrom(persisted.Clone());
        copied.CopySettingsFieldsFrom(new Config());
        Assert.True(copied.MediaSidebarPostExpanded);
        Assert.False(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!.MediaSidebarPostExpanded);
    }
}
