using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class CommandPaletteTests
{
    private const string Palette = "workspace.command-palette";

    [Theory]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    public void TheDefaultUsesPlatformPrimaryAndYieldsToSavedBindings(ShortcutPlatform platform, KeyModifiers primary)
    {
        KeyEventArgs key = new() { Key = Key.K, KeyModifiers = primary };
        ShortcutGesture gesture = ShortcutGesture.Parse("Primary+K");
        var defaults = EffectiveShortcutBindings.Build(platform: platform);
        Assert.True(defaults.Matches(key, Palette));
        Assert.False(defaults.Matches(new() { Key = Key.K, KeyModifiers = primary | KeyModifiers.Shift }, Palette));
        var configured = EffectiveShortcutBindings.Build(new ShortcutBindingsSection()
            .Set("navigation.settings", [gesture]), platform);
        Assert.True(configured.Matches(key, "navigation.settings"));
        Assert.False(configured.Matches(key, Palette));
    }

    [Fact]
    public void ModalKeyboardSelectionReturnsToTheOwnerAndRevalidatesTheAction() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var actionFocus = new Button();
        var origin = new Button();
        var owner = new Window { Content = new StackPanel { Children = { origin, actionFocus } } };
        using var router = new CommandRouter(owner);
        bool enabled = true;
        router.RegisterOwned(new("navigation.settings", actionFocus, () => true, () => enabled, () => actionFocus.Focus()));
        owner.Show();
        owner.PlatformImpl!.Activated?.Invoke();
        try
        {
            Assert.True(origin.Focus());
            CommandRegistration approved = Assert.Single(router.AvailableActions());
            Window dialog = CommandPaletteDialog.Create([approved.CommandId]);
            try
            {
                Task<string?> returned = dialog.ShowDialog<string?>(owner);
                owner.PlatformImpl!.Deactivated?.Invoke();
                dialog.PlatformImpl!.Activated?.Invoke();
                var search = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "CommandPaletteSearch");
                Assert.True(search.Focus());
                await BooruTestSupport.WaitAsync(() => dialog.GetVisualDescendants().OfType<ListBoxItem>()
                    .Any(item => AutomationProperties.GetName(item) == CommandCatalog.Label(approved.CommandId)),
                    "a realized palette result with the localized accessible name");
                ListBoxItem realized = Assert.Single(dialog.GetVisualDescendants().OfType<ListBoxItem>(),
                    item => AutomationProperties.GetName(item) == CommandCatalog.Label(approved.CommandId));
                string? rowIcon = realized.GetVisualDescendants().OfType<Control>()
                    .Select(MenuIcons.KeyOf).FirstOrDefault(key => key != null);
                Assert.Equal(CommandCatalog.Get(approved.CommandId).Icon, rowIcon);
                Assert.Empty(router.AvailableActions());
                dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                await BooruTestSupport.WaitAsync(() => returned.IsCompleted, "closing the palette on Enter");
                Assert.Equal(approved.CommandId, await returned);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
            }

            owner.PlatformImpl!.Activated?.Invoke();
            Assert.True(origin.Focus());
            enabled = false;
            Assert.False(router.TryExecuteAvailable(approved));
            Assert.True(origin.IsFocused);
            enabled = true;
            Assert.True(router.TryExecuteAvailable(approved));
            Assert.True(actionFocus.IsFocused);
        }
        finally
        {
            owner.Close();
        }
    });

    [Fact]
    public void SearchFindsLocalizedLabelsAndEffectiveShortcutText()
    {
        CommandPaletteDialog.Entry[] entries =
        [
            new("navigation.settings", "Einstellungen", "Strg+,"),
            new("media.sidebar.info", "Medienübersicht anzeigen", "Strg+Umschalt+M"),
            new("navigation.media", "Medien", null)
        ];
        CompareInfo german = CultureInfo.GetCultureInfo("de").CompareInfo;
        Assert.Equal("media.sidebar.info", Assert.Single(CommandPaletteDialog.Filter(entries, "MEDIENUBERSICHT strg", german)).Id);
        Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(entries, "strg+,", german)).Id);
        Assert.Empty(CommandPaletteDialog.Filter(entries, "Galerie", german));
        Assert.Equal(entries, CommandPaletteDialog.Filter(entries, "  ", german));
    }
}
