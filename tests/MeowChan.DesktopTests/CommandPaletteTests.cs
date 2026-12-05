using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;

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
    public void ShellOpensResultsByTabAndEscapeRestoresTheOrigin() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            FirstRunSetupVersion = 1,
            DownloadPath = Path.Combine(profile.Path, "downloads"),
            AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session);
        window.Show();
        await window.StartupTimingRestoreTask;
        window.PlatformImpl!.Activated?.Invoke();
        Button origin = window.FindControl<Button>("DownloadsNavigationButton")!;
        Assert.True(origin.Focus(NavigationMethod.Tab));

        Window palette = await OpenFromShellAsync();
        Press(palette, PhysicalKey.Escape);
        await BooruTestSupport.WaitAsync(() => !palette.IsVisible, "Escape to close the palette");
        window.PlatformImpl!.Activated?.Invoke();
        await BooruTestSupport.WaitAsync(() => origin.IsFocused, "Escape to restore the shell origin without an explicit Focus call");

        palette = await OpenFromShellAsync();
        TextBox search = Assert.Single(palette.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "CommandPaletteSearch");
        search.Text = CommandCatalog.Label("navigation.settings");
        await BooruTestSupport.WaitAsync(() => palette.GetVisualDescendants().OfType<ListBoxItem>()
            .Any(item => AutomationProperties.GetName(item) == CommandCatalog.Label("navigation.settings")), "the realized settings result");
        Press(palette, PhysicalKey.Tab);
        ListBoxItem result = Assert.Single(palette.GetVisualDescendants().OfType<ListBoxItem>(),
            item => AutomationProperties.GetName(item) == CommandCatalog.Label("navigation.settings"));
        Assert.True(result.IsFocused);
        string? rowIcon = result.GetVisualDescendants().OfType<Control>()
            .Select(MenuIcons.KeyOf).FirstOrDefault(key => key != null);
        Assert.Equal(CommandCatalog.Get("navigation.settings").Icon, rowIcon);
        Press(palette, PhysicalKey.Enter);
        await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Settings && !palette.IsVisible,
            "Enter on the palette result to run the shell command");

        async Task<Window> OpenFromShellAsync()
        {
            Press(window, PhysicalKey.K, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "CommandPalette"), "the shell to open the palette");
            Window opened = window.OwnedWindows.Single(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "CommandPalette");
            window.PlatformImpl!.Deactivated?.Invoke();
            opened.PlatformImpl!.Activated?.Invoke();
            await BooruTestSupport.WaitAsync(() => opened.GetVisualDescendants().OfType<TextBox>()
                .Any(control => control.Name == "CommandPaletteSearch" && control.IsFocused), "automatic search focus");
            return opened;
        }

        static void Press(Window target, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window returnTarget = target.Owner as Window ?? target;
            target.KeyPressQwerty(key, modifiers);
            // Escape and Enter may close the dialog during key-down, returning keyboard input to its owner.
            (target.IsVisible ? target : returnTarget).KeyReleaseQwerty(key, modifiers);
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
