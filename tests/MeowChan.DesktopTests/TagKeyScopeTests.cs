using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using Xunit;

namespace MeowChan.DesktopTests;

public sealed class TagKeyScopeTests
{
    [Theory]
    [InlineData((int)TagKeyLayer.Picture, Key.D4, KeyModifiers.None, "4", true, false, false, (int)TagKeyAction.Rating)]
    [InlineData((int)TagKeyLayer.Picture, Key.D0, KeyModifiers.None, "0", true, false, false, (int)TagKeyAction.Rating)]
    [InlineData((int)TagKeyLayer.Picture, Key.D6, KeyModifiers.None, "6", true, false, false, (int)TagKeyAction.PassToGallery)]
    [InlineData((int)TagKeyLayer.Picture, Key.F, KeyModifiers.None, "f", true, false, false, (int)TagKeyAction.PassToGallery)]
    [InlineData((int)TagKeyLayer.Picture, Key.S, KeyModifiers.None, "s", true, false, false, (int)TagKeyAction.Walk)]
    [InlineData((int)TagKeyLayer.Picture, Key.Back, KeyModifiers.None, null, true, false, false, (int)TagKeyAction.Walk)]
    [InlineData((int)TagKeyLayer.Picture, Key.Space, KeyModifiers.None, " ", true, false, false, (int)TagKeyAction.Playback)]
    [InlineData((int)TagKeyLayer.Field, Key.D4, KeyModifiers.None, "4", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.D4, KeyModifiers.Shift, "$", true, false, false, (int)TagKeyAction.Rating)]
    [InlineData((int)TagKeyLayer.Field, Key.D0, KeyModifiers.Shift, ")", true, false, false, (int)TagKeyAction.Rating)]
    [InlineData((int)TagKeyLayer.Field, Key.D4, KeyModifiers.Shift, "$", false, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.D4, KeyModifiers.Shift, "$", true, true, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.D1, KeyModifiers.Shift, "1", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.D6, KeyModifiers.Shift, "^", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.Space, KeyModifiers.Shift, " ", true, false, false, (int)TagKeyAction.Playback)]
    [InlineData((int)TagKeyLayer.Field, Key.Space, KeyModifiers.Shift, " ", false, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.Enter, KeyModifiers.None, null, false, false, false, (int)TagKeyAction.Surface)]
    [InlineData((int)TagKeyLayer.Field, Key.Back, KeyModifiers.None, null, true, false, false, (int)TagKeyAction.Surface)]
    [InlineData((int)TagKeyLayer.Field, Key.PageDown, KeyModifiers.None, null, true, false, false, (int)TagKeyAction.QuickTag)]
    [InlineData((int)TagKeyLayer.Field, Key.PageUp, KeyModifiers.Shift, null, true, false, false, (int)TagKeyAction.QuickTag)]
    [InlineData((int)TagKeyLayer.Field, Key.PageDown, KeyModifiers.None, null, true, true, false, (int)TagKeyAction.Surface)]
    [InlineData((int)TagKeyLayer.Field, Key.F, KeyModifiers.None, "f", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.S, KeyModifiers.None, "s", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.T, KeyModifiers.None, "t", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.D2, KeyModifiers.Control | KeyModifiers.Alt, "²", true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.DeadCharProcessed, KeyModifiers.None, null, true, false, false, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Field, Key.PageDown, KeyModifiers.None, null, true, false, true, (int)TagKeyAction.Text)]
    [InlineData((int)TagKeyLayer.Chip, Key.D4, KeyModifiers.None, "4", true, false, false, (int)TagKeyAction.Surface)]
    [InlineData((int)TagKeyLayer.Strip, Key.T, KeyModifiers.None, "t", true, false, false, (int)TagKeyAction.Surface)]
    [InlineData((int)TagKeyLayer.Strip, Key.Right, KeyModifiers.None, null, true, false, false, (int)TagKeyAction.Surface)]
    [InlineData((int)TagKeyLayer.Strip, Key.Home, KeyModifiers.None, null, true, false, false, (int)TagKeyAction.Surface)]
    public void RoutesByLayer(int layer, Key key, KeyModifiers mods, string? symbol, bool empty,
        bool listOpen, bool composing, int expected)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.Windows);
        var decision = TagKeyScope.Classify(true, (TagKeyLayer)layer, empty, composing, listOpen,
            new KeyEventArgs { Key = key, KeyModifiers = mods, KeySymbol = symbol }, bindings, walkActive: true);
        Assert.Equal((TagKeyAction)expected, decision.Action);
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Alt, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Alt, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Control, KeyModifiers.Meta)]
    public void EffectiveChordsWorkAcrossLayers(ShortcutPlatform platform, KeyModifiers choose, KeyModifiers primary)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: platform);
        foreach (TagKeyLayer layer in System.Enum.GetValues<TagKeyLayer>())
        {
            TagKeyDecision Route(Key key, KeyModifiers mods, bool empty = true) => TagKeyScope.Classify(true, layer, empty, false, false,
                new KeyEventArgs { Key = key, KeyModifiers = mods }, bindings, walkActive: true);
            Assert.Equal(new QuickTagKeyRoute(QuickTagKeyAction.ToggleSuggestion, 3), Route(Key.D4, choose).Route);
            Assert.Equal(QuickTagCommands.CommitNext, Route(Key.Enter, primary).CommandId);
            Assert.Equal(QuickTagCommands.StampApply, Route(Key.Enter, primary | KeyModifiers.Shift).CommandId);
            Assert.Equal(QuickTagKeyAction.Undo, Route(Key.Z, primary).Route.Action);
            Assert.Equal(QuickTagKeyAction.ThreadSection, Route(Key.T, primary).Route.Action);
            if (layer == TagKeyLayer.Field)
                Assert.Equal(TagKeyAction.Surface, Route(Key.Z, primary, empty: false).Action);
        }
    }

    [Theory]
    [InlineData(Key.T, KeyModifiers.None, "gallery.show-in-thread")]
    [InlineData(Key.R, KeyModifiers.None, "media.rating.edit")]
    [InlineData(Key.I, KeyModifiers.None, "media.details")]
    [InlineData(Key.Q, KeyModifiers.None, "media.queue.add")]
    [InlineData(Key.S, KeyModifiers.Alt, "media.similar.find")]
    public void GalleryExitShortcutsAreBlockedOnThePicture(Key key, KeyModifiers modifiers, string id)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.Linux);
        var press = new KeyEventArgs { Key = key, KeyModifiers = modifiers };
        Assert.Equal(new TagKeyDecision(TagKeyAction.Blocked, id),
            TagKeyScope.Classify(true, TagKeyLayer.Picture, true, false, false, press, bindings));
        Assert.Equal(TagKeyAction.PassToGallery,
            TagKeyScope.Classify(false, TagKeyLayer.Picture, true, false, false, press, bindings).Action);
    }

    [Fact]
    public void EnterFocusesTheFieldFromThePictureAndStaysLocalInTheWritingLayer()
    {
        var bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.Windows);
        var press = new KeyEventArgs { Key = Key.Enter };
        Assert.Equal(TagKeyAction.FocusField,
            TagKeyScope.Classify(true, TagKeyLayer.Picture, true, false, false, press, bindings).Action);
        Assert.Equal(TagKeyAction.Surface,
            TagKeyScope.Classify(true, TagKeyLayer.Field, true, false, false, press, bindings).Action);
        Assert.Equal(TagKeyAction.FocusField, TagKeyScope.Classify(true, TagKeyLayer.Picture, true, false, false,
            new KeyEventArgs { Key = Key.Tab }, bindings).Action);
        Assert.Equal(QuickTagKeyAction.LeaveToPicture,
            QuickTagKeys.Route(new KeyEventArgs { Key = Key.Escape }, QuickTagFocus.Field, false, true, true, bindings, hasPictureLayer: true).Action);
        Assert.Equal(QuickTagKeyAction.Close,
            QuickTagKeys.Route(new KeyEventArgs { Key = Key.Escape }, QuickTagFocus.Field, false, true, false, bindings).Action);
    }

    [Fact]
    public void OptionNumberStaysTextInAMacField()
    {
        var bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS);
        var press = new KeyEventArgs { Key = Key.D4, KeyModifiers = KeyModifiers.Alt, KeySymbol = "¢" };
        Assert.Equal(TagKeyAction.Text, TagKeyScope.Classify(true, TagKeyLayer.Field, true, false, false, press, bindings).Action);
        Assert.Equal(TagKeyAction.PassToGallery, TagKeyScope.Classify(false, TagKeyLayer.Field, true, false, false, press, bindings).Action);
    }
}
