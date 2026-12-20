using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;
using MeowChan.DesktopTests.Hygiene;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class CommandPaletteTests : IDisposable
{
    private const string Palette = "workspace.command-palette";
    private readonly string _previousLanguage = Texts.Language;

    public CommandPaletteTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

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
        Assert.Same(origin, window.FocusManager!.GetFocusedElement());

        Window palette = await OpenFromShellAsync();
        Press(palette, PhysicalKey.Escape);
        await BooruTestSupport.WaitAsync(() => !palette.IsVisible, "Escape to close the palette");
        await BooruTestSupport.WaitAsync(() => ReferenceEquals(origin, window.FocusManager!.GetFocusedElement()),
            "Escape to restore the Downloads tab without an explicit Focus call");

        MenuItem menu = window.FindControl<MenuItem>("WorkspaceMenuItem")!;
        MenuItem trash = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "WorkspaceTrashMenuItem");
        Assert.Equal(CommandCatalog.OpenTrash, CommandBindings.ActionId(trash));
        Assert.Equal("trash-2", MenuIcons.KeyOf(trash));
        Assert.True(trash.Command!.CanExecute(null));
        trash.Command.Execute(null);
        await CloseTrashAsync();

        palette = await OpenFromShellAsync();
        TextBox trashSearch = Assert.Single(palette.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "CommandPaletteSearch");
        trashSearch.Text = "Trash";
        ListBox trashResults = Assert.Single(palette.GetVisualDescendants().OfType<ListBox>(), control => control.Name == "CommandPaletteResults");
        await BooruTestSupport.WaitAsync(() => trashResults.SelectedItem is CommandPaletteDialog.Entry { Id: CommandCatalog.OpenTrash },
            "Trash as the first shell result");
        Press(palette, PhysicalKey.Enter);
        await CloseTrashAsync();

        palette = await OpenFromShellAsync();
        TextBox search = Assert.Single(palette.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "CommandPaletteSearch");
        Assert.Same(search, palette.FocusManager!.GetFocusedElement());
        ListBox results = Assert.Single(palette.GetVisualDescendants().OfType<ListBox>(), control => control.Name == "CommandPaletteResults");
        Assert.NotEmpty(results.Items);
        Assert.DoesNotContain(results.Items.OfType<CommandPaletteDialog.Entry>(), entry => entry.Id == "archive.check-local-files");
        const string settings = "navigation.settings";
        search.Text = settings;
        bool IsSettings(ListBoxItem item) => item.Content is CommandPaletteDialog.Entry { Id: settings };
        // The unfiltered virtualized list can already contain the Settings row.
        // Wait for TextChanged to replace that list before capturing the tab stop.
        await BooruTestSupport.WaitAsync(() => results.SelectedItem is CommandPaletteDialog.Entry { Id: settings }
            && results.ContainerFromIndex(results.SelectedIndex) is ListBoxItem item && IsSettings(item),
            "the filtered and selected navigation.settings result");
        ContextGestures.Settle(palette);
        ListBoxItem result = Assert.Single(palette.GetVisualDescendants().OfType<ListBoxItem>(),
            IsSettings);
        Assert.Equal(CommandPaletteDialog.AccessibleName(Assert.IsType<CommandPaletteDialog.Entry>(result.Content)),
            AutomationProperties.GetName(result));
        Press(palette, PhysicalKey.Tab);
        await BooruTestSupport.WaitAsync(() => ReferenceEquals(result, palette.FocusManager!.GetFocusedElement()),
            "Tab to transfer focus from search to the navigation.settings row");
        string? rowIcon = result.GetVisualDescendants().OfType<Control>()
            .Select(MenuIcons.KeyOf).FirstOrDefault(key => key != null);
        Assert.Equal(CommandCatalog.Get("navigation.settings").Icon, rowIcon);
        Press(palette, PhysicalKey.Enter);
        await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Settings && !palette.IsVisible,
            "Enter on the palette result to run the shell command");

        async Task CloseTrashAsync()
        {
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.OfType<LegacyTrashWindow>().Any(dialog => dialog.IsVisible),
                "the existing Trash dialog to open");
            var opened = window.OwnedWindows.OfType<LegacyTrashWindow>().Single(dialog => dialog.IsVisible);
            window.PlatformImpl!.Deactivated?.Invoke();
            opened.PlatformImpl!.Activated?.Invoke();
            await BooruTestSupport.WaitAsync(() => opened.GetVisualDescendants().OfType<Button>()
                .Any(button => button.Name == "LegacyTrashClose" && button.IsEffectivelyEnabled), "Trash to finish loading");
            opened.Close();
            await BooruTestSupport.WaitAsync(() => !opened.IsVisible, "Trash to close");
            await Dispatcher.UIThread.InvokeAsync(() => window.PlatformImpl!.Activated?.Invoke(),
                DispatcherPriority.ApplicationIdle);
            await BooruTestSupport.WaitAsync(() => window.IsActive && window.CanExecuteShellPowerCommand(window, Key.None),
                "the active shell to resume command routing after closing Trash");
        }

        async Task<Window> OpenFromShellAsync()
        {
            Press(window, PhysicalKey.K, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "CommandPalette"), "the shell to open the palette");
            Window opened = window.OwnedWindows.Single(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "CommandPalette");
            // Headless does not send the native owner's activation when a child closes.
            opened.Closed += (_, _) => window.PlatformImpl!.Activated?.Invoke();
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

    [Theory]
    [InlineData(480, 7)]
    [InlineData(640, 11)]
    public void ResultViewportFitsWholeRowsAtEachWindowHeight(double windowHeight, int minimumRows) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window palette = CommandPaletteDialog.Create(CommandCatalog.All.Select(command => command.Id).Take(100));
            palette.Height = windowHeight;
            palette.Show();
            try
            {
                palette.UpdateLayout();
                ListBox results = palette.GetVisualDescendants().OfType<ListBox>().Single();
                ScrollViewer scroll = results.GetVisualDescendants().OfType<ScrollViewer>().Single();
                ListBoxItem first = results.GetVisualDescendants().OfType<ListBoxItem>().First();
                double rows = scroll.Viewport.Height / first.Bounds.Height;
                Assert.True(rows >= minimumRows);
                Assert.InRange(Math.Abs(rows - Math.Round(rows)), 0, 0.02);
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            }
            finally
            {
                palette.Close();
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

    [Theory]
    [InlineData("de")]
    [InlineData("ja")]
    public void FilterFindsByCommandIdAcrossLanguages(string language)
    {
        Texts.SetLanguage(language);
        CommandPaletteDialog.Entry[] entries = CommandPaletteDialog.BuildEntries(
            ["session.pause", "navigation.settings", "navigation.downloads", "appearance.theme"]);
        CompareInfo compare = Texts.Culture.CompareInfo;

        Assert.Equal("session.pause", Assert.Single(CommandPaletteDialog.Filter(entries, "session.pause", compare)).Id);
        Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(entries, "navigation.settings", compare)).Id);
        Assert.Empty(CommandPaletteDialog.Filter(entries, "gallery.close", compare));
        Assert.Empty(CommandPaletteDialog.Filter(entries, "unknown.command", compare));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("ja")]
    public void FilterSupportsEnglishFallbackAndTypoTolerance(string language)
    {
        Texts.SetLanguage(language);
        CompareInfo compare = Texts.Culture.CompareInfo;
        CommandPaletteDialog.Entry[] entries = CommandPaletteDialog.BuildEntries(
            ["navigation.settings", "navigation.downloads", "session.pause", "window.fullscreen", "navigation.about"]);

        Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(entries, "settings", compare)).Id);
        Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(entries, "setings", compare)).Id);
        Assert.Equal("session.pause", Assert.Single(CommandPaletteDialog.Filter(entries, "pause", compare)).Id);
        Assert.Equal("window.fullscreen", Assert.Single(CommandPaletteDialog.Filter(entries, "fullscreen", compare)).Id);
        if (language == "de")
            Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(entries, "einstelungen", compare)).Id);

        CommandPaletteDialog.Entry[] navEntries = CommandPaletteDialog.BuildEntries(
            ["navigation.downloads", "navigation.archive", "navigation.settings"]);
        Assert.Equal("navigation.downloads", Assert.Single(CommandPaletteDialog.Filter(navEntries, "dwnlds", compare)).Id);

        CommandPaletteDialog.Entry[] shortcutEntries =
        [
            new("navigation.settings", "Einstellungen", "Strg+,"),
            new("media.sidebar.info", "Medienübersicht anzeigen", "Strg+Umschalt+M"),
            new("navigation.media", "Medien", null)
        ];
        CompareInfo german = CultureInfo.GetCultureInfo("de").CompareInfo;
        Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(shortcutEntries, "strg+,", german)).Id);

        CommandPaletteDialog.Entry[] macEntries =
        [
            new("navigation.settings", "Settings", "⌘,"),
            new("media.sidebar.info", "Show sidebar facts", "⇧⌘M"),
            new("workspace.command-palette", "Command palette", "⌘K")
        ];
        CompareInfo english = CultureInfo.GetCultureInfo("en").CompareInfo;
        Assert.Equal("navigation.settings", Assert.Single(CommandPaletteDialog.Filter(macEntries, "⌘,", english)).Id);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void DuplicateLabelsShowDistinctAreas(string language) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage(language);
        string[] ids =
        [
            "reader.sidebar.toggle",
            "media.panel.toggle",
            "media.tile-size.larger",
            "archive.media-tile-size.larger",
            "navigation.settings"
        ];
        Window palette = CommandPaletteDialog.Create(ids);
        try
        {
            palette.Show();
            palette.UpdateLayout();
            await BooruTestSupport.WaitAsync(() => palette.GetVisualDescendants().OfType<ListBoxItem>().Count() == ids.Length
                && palette.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Name == "CommandPaletteArea") == 4,
                "all duplicate and unique command palette rows to realize");

            string readerArea = ShortcutGroups.Label(ShortcutGroups.Reader);
            string mediaArea = CommandCatalog.Label("navigation.media");
            string archiveArea = CommandCatalog.Label("navigation.archive");
            Assert.NotEqual(readerArea, mediaArea);
            Assert.NotEqual(mediaArea, archiveArea);

            ListBoxItem[] items = palette.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
            ListBoxItem readerSidebar = Assert.Single(items, item => item.Content is CommandPaletteDialog.Entry { Id: "reader.sidebar.toggle" });
            ListBoxItem mediaSidebar = Assert.Single(items, item => item.Content is CommandPaletteDialog.Entry { Id: "media.panel.toggle" });
            ListBoxItem mediaTiles = Assert.Single(items, item => item.Content is CommandPaletteDialog.Entry { Id: "media.tile-size.larger" });
            ListBoxItem archiveTiles = Assert.Single(items, item => item.Content is CommandPaletteDialog.Entry { Id: "archive.media-tile-size.larger" });
            ListBoxItem settings = Assert.Single(items, item => item.Content is CommandPaletteDialog.Entry { Id: "navigation.settings" });

            Assert.Equal($"{CommandCatalog.Label("reader.sidebar.toggle")} · {readerArea}", AutomationProperties.GetName(readerSidebar));
            Assert.Equal(readerArea, Assert.Single(readerSidebar.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "CommandPaletteArea").Text);

            Assert.Equal($"{CommandCatalog.Label("media.panel.toggle")} · {mediaArea}", AutomationProperties.GetName(mediaSidebar));
            Assert.Equal(mediaArea, Assert.Single(mediaSidebar.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "CommandPaletteArea").Text);

            Assert.Equal($"{CommandCatalog.Label("media.tile-size.larger")} · {mediaArea}", AutomationProperties.GetName(mediaTiles));
            Assert.Equal(mediaArea, Assert.Single(mediaTiles.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "CommandPaletteArea").Text);

            Assert.Equal($"{CommandCatalog.Label("archive.media-tile-size.larger")} · {archiveArea}", AutomationProperties.GetName(archiveTiles));
            Assert.Equal(archiveArea, Assert.Single(archiveTiles.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "CommandPaletteArea").Text);

            Assert.Equal(CommandCatalog.Label("navigation.settings"), AutomationProperties.GetName(settings));
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "CommandPaletteArea");

            CommandPaletteDialog.Entry[] entries = CommandPaletteDialog.BuildEntries(ids);
            Assert.Equal("reader.sidebar.toggle", Assert.Single(CommandPaletteDialog.Filter(
                entries, $"{CommandCatalog.Label("reader.sidebar.toggle")} {readerArea}", Texts.Culture.CompareInfo)).Id);
            Assert.Equal("archive.media-tile-size.larger", Assert.Single(CommandPaletteDialog.Filter(
                entries, $"{CommandCatalog.Label("archive.media-tile-size.larger")} {archiveArea}", Texts.Culture.CompareInfo)).Id);
        }
        finally
        {
            palette.Close();
        }
    });

    [Fact]
    public void GlobalPauseCommandRunsFromAnyPageInShell() => BooruComponentDispatcher.Run(async () =>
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

        Button settingsButton = window.FindControl<Button>("SettingsNavigationButton")!;
        Button pauseButton = window.FindControl<Button>("PauseButton")!;
        settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Settings,
            "the shell to open Settings");
        Assert.False(session.Projection.IsPaused);
        Assert.True(settingsButton.Focus(NavigationMethod.Tab));

        Window palette = await OpenFromShellAsync();
        ListBox results = Assert.Single(palette.GetVisualDescendants().OfType<ListBox>(),
            control => control.Name == "CommandPaletteResults");
        string[] availableIds = results.ItemsSource!.Cast<CommandPaletteDialog.Entry>()
            .Select(entry => entry.Id).ToArray();
        foreach (string expected in new[] { "session.pause", "appearance.theme", "updates.check", "window.fullscreen", "import.open", "navigation.about" })
            Assert.Contains(expected, availableIds);

        TextBox search = Assert.Single(palette.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "CommandPaletteSearch");
        search.Text = "pause";
        await BooruTestSupport.WaitAsync(() => results.SelectedItem is CommandPaletteDialog.Entry { Id: "session.pause" },
            "the pause command to be selected in the palette");
        Press(palette, PhysicalKey.Enter);
        await BooruTestSupport.WaitAsync(() => !palette.IsVisible, "Enter to close the palette after pause");
        window.PlatformImpl!.Activated?.Invoke();
        await BooruTestSupport.WaitAsync(() => session.Projection.IsPaused
            && !session.Projection.IsPauseTransitioning
            && pauseButton.IsEnabled && settingsButton.IsEnabled,
            "Enter on session.pause to pause the session from Settings");

        Assert.True(settingsButton.Focus(NavigationMethod.Tab));
        palette = await OpenFromShellAsync();
        results = Assert.Single(palette.GetVisualDescendants().OfType<ListBox>(),
            control => control.Name == "CommandPaletteResults");
        search = Assert.Single(palette.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "CommandPaletteSearch");
        search.Text = "session.pause";
        await BooruTestSupport.WaitAsync(() => results.SelectedItem is CommandPaletteDialog.Entry { Id: "session.pause" },
            "the pause command to match by command id");
        Press(palette, PhysicalKey.Enter);
        await BooruTestSupport.WaitAsync(() => !palette.IsVisible, "Enter to close the palette after resume");
        window.PlatformImpl!.Activated?.Invoke();
        await BooruTestSupport.WaitAsync(() => !session.Projection.IsPaused
            && !session.Projection.IsPauseTransitioning
            && pauseButton.IsEnabled && settingsButton.IsEnabled,
            "second Enter on session.pause to resume the session from Settings");

        string initialTheme = session.Config.Theme;
        Assert.True(settingsButton.Focus(NavigationMethod.Tab));
        palette = await OpenFromShellAsync();
        results = Assert.Single(palette.GetVisualDescendants().OfType<ListBox>(),
            control => control.Name == "CommandPaletteResults");
        search = Assert.Single(palette.GetVisualDescendants().OfType<TextBox>(),
            control => control.Name == "CommandPaletteSearch");
        search.Text = "appearance.theme";
        await BooruTestSupport.WaitAsync(() => results.SelectedItem is CommandPaletteDialog.Entry { Id: "appearance.theme" },
            "the theme command to match by command id");
        Press(palette, PhysicalKey.Enter);
        await BooruTestSupport.WaitAsync(() => !palette.IsVisible, "Enter to close the palette after theme toggle");
        window.PlatformImpl!.Activated?.Invoke();
        await BooruTestSupport.WaitAsync(() => !string.Equals(session.Config.Theme, initialTheme, StringComparison.Ordinal)
            && session.PreferenceWriteCounts.Active == 0 && session.PreferenceWriteCounts.Pending == 0,
            "Enter on appearance.theme to toggle the theme from Settings");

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
            (target.IsVisible ? target : returnTarget).KeyReleaseQwerty(key, modifiers);
        }
    });

    [Fact]
    public void CommandPaletteShellSourceIntroducesNoFireAndForgetDebt()
    {
        string source = Source("Desktop/Shell/MainWindow.CommandPalette.cs");
        Assert.Empty(HygieneScanner.ScanFile("Desktop/Shell/MainWindow.CommandPalette.cs", source));
    }

    private static string Source(string relative, [CallerFilePath] string file = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../..", relative)));
}
