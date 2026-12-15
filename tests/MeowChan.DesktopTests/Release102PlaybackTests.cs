using MeowChan.Desktop;
using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

public sealed class Release102PlaybackTests
{
    [Theory]
    [InlineData("gallery.overlay-autohide-toggle", null)]
    [InlineData("gallery.post-overlay-toggle", "A")]
    public void OverlayActionsHaveTheirDocumentedDefaultsAndCanBeRebound(string id, string? defaultKey)
    {
        var defaults = CommandCatalog.Get(id).DefaultGestures;
        if (defaultKey is null) Assert.Empty(defaults);
        else
        {
            ShortcutGesture gesture = Assert.Single(defaults);
            Assert.Equal(defaultKey, gesture.Key);
            Assert.Equal(new[] { "Shift" }, gesture.Modifiers);
        }
        var section = new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("Primary+Shift+F9")]);
        foreach (var platform in Enum.GetValues<ShortcutPlatform>())
        {
            var effective = EffectiveShortcutBindings.Build(section, platform);
            Assert.DoesNotContain(effective.Issues, issue => issue.BlocksSave);
            Assert.True(EffectiveShortcutBindings.Equivalent(ShortcutGesture.Parse("Primary+Shift+F9"), Assert.Single(effective.For(id)), platform));
            Assert.Equal(CommandScope.Gallery, CommandCatalog.Get(id).Scope);
        }
    }

    [Fact]
    public void SlideshowHasTheShiftDDefaultAndCanStillBeRebound()
    {
        // UX-LEDGER-17: Shift+D starts the slideshow; D marks tagging entries done. Saved bindings still replace the default.
        Assert.Contains(CommandCatalog.Get("gallery.slideshow-toggle").DefaultGestures, gesture => gesture.Key == "D" && gesture.Modifiers.SequenceEqual(new[] { "Shift" }));
        var section = new ShortcutBindingsSection().Set("gallery.slideshow-toggle", [ShortcutGesture.Parse("Primary+Shift+F9")]);
        foreach (var platform in Enum.GetValues<ShortcutPlatform>())
        {
            var effective = EffectiveShortcutBindings.Build(section, platform);
            Assert.DoesNotContain(effective.Issues, issue => issue.BlocksSave);
            Assert.Single(effective.For("gallery.slideshow-toggle"));
        }
    }

    private static SlideshowStatusInput Ready => new(true, false, false, false, true, false, false, false, false, false, true, false);
    [Fact]
    public void StoredModeIsReadyAndCurrentBlockingFactsHavePriority()
    {
        Assert.Equal(SlideshowStatus.Ready, Ready.Resolve());
        Assert.Equal(SlideshowStatus.Running, (Ready with { Running = true }).Resolve());
        Assert.Equal(SlideshowStatus.Failed, (Ready with { Failed = true, Loading = true, Context = true }).Resolve());
        Assert.Equal(SlideshowStatus.NoMedia, (Ready with { HasMedia = false }).Resolve());
        Assert.Equal(SlideshowStatus.Loading, (Ready with { Loading = true, Running = true }).Resolve());
        Assert.Equal(SlideshowStatus.Context, (Ready with { Context = true }).Resolve());
        Assert.Equal(SlideshowStatus.Help, (Ready with { Help = true }).Resolve());
        Assert.Equal(SlideshowStatus.Menu, (Ready with { Menu = true }).Resolve());
        Assert.Equal(SlideshowStatus.Inactive, (Ready with { Active = false }).Resolve());
    }
    [Fact]
    public void ClosingContextDoesNotRetainAFalseBlockOrInventRunning()
    {
        var state = Ready with { Started = true, Context = true };
        Assert.Equal(SlideshowStatus.Context, state.Resolve());
        Assert.Equal(SlideshowStatus.Paused, (state with { Context = false }).Resolve());
        Assert.Equal(SlideshowStatus.SeekPaused, (Ready with { Started = true, SeekPaused = true }).Resolve());
        Assert.Equal(SlideshowStatus.Ended, (Ready with { Started = true, Terminal = true }).Resolve());
        Assert.Equal(SlideshowStatus.None, (Ready with { Selected = false, Started = true }).Resolve());
    }
}
