using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SplitMemoryTests
{
    private static readonly string[] RequiredTextKeys =
    [
        "diagnostics.split.resizeWidth",
        "diagnostics.split.resizeHeight",
        "plugins.split.resize",
        "sources.split.resize",
        "split.resizeHorizontalHint",
        "split.resizeVerticalHint",
    ];

    [Fact]
    public void SplitMemoryClampsPersistsOnCommitOnlyAndNeverWritesWhenBlocked()
    {
        var store = new Dictionary<string, double>(StringComparer.Ordinal);
        int writes = 0;
        var spec = new SplitSpec("test.split.right", Default: 360, Minimum: 240, Maximum: 720);
        var memory = new SplitMemory(spec);
        memory.Attach(
            key => store.TryGetValue(key, out double value) ? value : null,
            (key, value) =>
            {
                writes++;
                if (value is double stored) store[key] = stored;
                else store.Remove(key);
                return Task.CompletedTask;
            });

        Assert.Equal(360, memory.Desired);
        Assert.Equal(360, memory.Effective(600));

        // Live drag updates effective size without writing until release.
        memory.BeginDrag(360);
        Assert.Equal(440, memory.UpdateDrag(delta: -80, invertDelta: true, availableMaximum: 600));
        Assert.Equal(440, memory.Effective(600));
        Assert.Equal(360, memory.Desired);
        Assert.Equal(0, writes);

        // Commit on release persists the clamped value.
        Assert.True(memory.CommitDrag(canPersist: true, availableMaximum: 600));
        Assert.Equal(440, memory.Desired);
        Assert.Equal(440, store[spec.Key]);
        Assert.Equal(1, writes);

        // Temporarily narrowing the window clamps Effective without overwriting Desired or disk.
        Assert.Equal(300, memory.Effective(availableMaximum: 300));
        Assert.Equal(440, memory.Desired);
        Assert.Equal(440, store[spec.Key]);
        Assert.Equal(1, writes);

        // An interrupted drag in a narrow window never writes.
        memory.BeginDrag(300);
        memory.UpdateDrag(delta: 40, invertDelta: true, availableMaximum: 300);
        Assert.False(memory.CommitDrag(canPersist: false, availableMaximum: 300));
        Assert.Equal(440, memory.Desired);
        Assert.Equal(440, store[spec.Key]);
        Assert.Equal(1, writes);

        // Keyboard arrows step by 16 DIP, Home=max, End=min, Enter=reset.
        Assert.True(memory.TryHandleKey(Key.Left, Orientation.Vertical, invertDelta: true, canPersist: true, availableMaximum: 600));
        Assert.Equal(456, memory.Desired);
        Assert.Equal(456, store[spec.Key]);

        Assert.True(memory.TryHandleKey(Key.Home, Orientation.Vertical, invertDelta: true, canPersist: true, availableMaximum: 600));
        Assert.Equal(600, memory.Desired);
        Assert.Equal(600, store[spec.Key]);

        Assert.True(memory.TryHandleKey(Key.End, Orientation.Vertical, invertDelta: true, canPersist: true, availableMaximum: 600));
        Assert.Equal(240, memory.Desired);
        Assert.Equal(240, store[spec.Key]);

        Assert.True(memory.TryHandleKey(Key.Enter, Orientation.Vertical, invertDelta: true, canPersist: true, availableMaximum: 600));
        Assert.Equal(360, memory.Desired);
        Assert.False(store.ContainsKey(spec.Key));

        // Keyboard input when narrow (canPersist: false) never writes.
        int writesBeforeNarrowKey = writes;
        Assert.False(memory.TryHandleKey(Key.Left, Orientation.Vertical, invertDelta: true, canPersist: false, availableMaximum: 240));
        Assert.Equal(writesBeforeNarrowKey, writes);
    }

    [Fact]
    public void DiagnosticsSideBySideThresholdUsesThirtyTwoDipHysteresis()
    {
        Assert.True(DiagnosticsPage.ResolveSideBySide(1000, null));
        Assert.False(DiagnosticsPage.ResolveSideBySide(999, null));

        // Staying side-by-side holds down to 968 DIP, flips below.
        Assert.True(DiagnosticsPage.ResolveSideBySide(968, true));
        Assert.False(DiagnosticsPage.ResolveSideBySide(967, true));

        // Staying stacked holds up to 1031 DIP, flips at 1032.
        Assert.False(DiagnosticsPage.ResolveSideBySide(1031, false));
        Assert.True(DiagnosticsPage.ResolveSideBySide(1032, false));
    }

    [Fact]
    public void SplitPreferenceKeysValidateAndRoundTripWithoutChangingProfileFormat()
    {
        Config config = new();
        config.ColumnWidths[DiagnosticsPage.RightSplitSpec.Key] = 440;
        config.ColumnWidths[DiagnosticsPage.BottomSplitSpec.Key] = 300;
        config.ColumnWidths[PluginsPage.ListSplitSpec.Key] = 416;
        config.ColumnWidths[SourcesPage.ListSplitSpec.Key] = 480;
        config.Validate();

        string json = JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config);
        Config restored = Assert.IsType<Config>(JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config));
        restored.Validate();
        Assert.Equal(440, restored.ColumnWidths[DiagnosticsPage.RightSplitSpec.Key]);
        Assert.Equal(300, restored.ColumnWidths[DiagnosticsPage.BottomSplitSpec.Key]);
        Assert.Equal(416, restored.ColumnWidths[PluginsPage.ListSplitSpec.Key]);
        Assert.Equal(480, restored.ColumnWidths[SourcesPage.ListSplitSpec.Key]);
    }

    [Fact]
    public void DiagnosticsPageRemembersRightAndBottomSplitsAcrossRestartAndNarrowNeverWrites() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        var store = new Dictionary<string, double>(StringComparer.Ordinal);
        int writes = 0;
        double? Read(string key) => store.TryGetValue(key, out double value) ? value : null;
        Task Write(string key, double? value)
        {
            writes++;
            if (value is double stored) store[key] = stored;
            else store.Remove(key);
            return Task.CompletedTask;
        }

        Window? firstWindow = null;
        Window? secondWindow = null;
        try
        {
            Texts.SetLanguage("en");
            using DiagnosticsPage first = CreateDiagnosticsPage(Read, Write);
            firstWindow = new Window { Width = 1400, Height = 820, Content = first };
            firstWindow.Show();
            Layout(firstWindow);

            PanelResizeGrip grip = first.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
            Grid split = first.FindControl<Grid>("DiagnosticSplit")!;
            Border detail = first.FindControl<Border>("DiagnosticDetailPane")!;
            Assert.False(detail.IsVisible);
            Assert.False(grip.IsVisible);
            Assert.Equal(0, split.ColumnDefinitions[1].Width.Value, 1);
            SelectFirstDiagnostic(first);
            Layout(firstWindow);
            Assert.True(detail.IsVisible);
            Assert.True(grip.IsVisible);
            Assert.Equal(Orientation.Vertical, grip.Orientation);
            Assert.Equal(360, split.ColumnDefinitions[1].Width.Value, 1);

            // Keyboard resize in wide mode persists right width.
            Assert.True(grip.Focus());
            Press(grip, Key.Left);
            Press(grip, Key.Left);
            Layout(firstWindow);
            Assert.Equal(392, split.ColumnDefinitions[1].Width.Value, 1);
            Assert.Equal(392, store[DiagnosticsPage.RightSplitSpec.Key]);

            // Narrowing into stacked mode must not overwrite the saved right width.
            int writesBeforeNarrow = writes;
            ResizeWindow(firstWindow, 800, 820);
            Assert.Equal(writesBeforeNarrow, writes);
            Assert.Equal(392, store[DiagnosticsPage.RightSplitSpec.Key]);
            Assert.Equal(Orientation.Horizontal, grip.Orientation);
            Assert.Equal(DiagnosticsPage.BottomSplitSpec.Default, split.RowDefinitions[1].Height.Value, 1);

            // Keyboard resize in stacked mode persists bottom height independently.
            Assert.True(grip.Focus());
            Press(grip, Key.Up);
            Layout(firstWindow);
            Assert.Equal(DiagnosticsPage.BottomSplitSpec.Default + 16, split.RowDefinitions[1].Height.Value, 1);
            Assert.Equal(DiagnosticsPage.BottomSplitSpec.Default + 16, store[DiagnosticsPage.BottomSplitSpec.Key]);
            Assert.Equal(392, store[DiagnosticsPage.RightSplitSpec.Key]);

            // Tight short window must not write either key.
            int writesBeforeTight = writes;
            ResizeWindow(firstWindow, 640, 420);
            Assert.Equal(writesBeforeTight, writes);
            Assert.Equal(DiagnosticsPage.BottomSplitSpec.Default + 16, store[DiagnosticsPage.BottomSplitSpec.Key]);

            // Returning to wide restores the remembered right width without writing.
            ResizeWindow(firstWindow, 1400, 820);
            Assert.Equal(writesBeforeTight, writes);
            Assert.Equal(392, split.ColumnDefinitions[1].Width.Value, 1);

            // Light/Dark theme switch keeps the grip valid and visible.
            firstWindow.RequestedThemeVariant = ThemeVariant.Light;
            Layout(firstWindow);
            Assert.True(grip.IsVisible);
            firstWindow.RequestedThemeVariant = ThemeVariant.Dark;
            Layout(firstWindow);
            Assert.True(grip.IsVisible);

            // Simulated restart: a fresh DiagnosticsPage restores both right width and bottom height.
            firstWindow.Close();
            firstWindow = null;

            using DiagnosticsPage second = CreateDiagnosticsPage(Read, Write);
            secondWindow = new Window { Width = 1400, Height = 820, Content = second };
            secondWindow.Show();
            Layout(secondWindow);

            Grid restoredSplit = second.FindControl<Grid>("DiagnosticSplit")!;
            PanelResizeGrip restoredGrip = second.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
            Assert.False(restoredGrip.IsVisible);
            Assert.Equal(0, restoredSplit.ColumnDefinitions[1].Width.Value, 1);
            SelectFirstDiagnostic(second);
            Layout(secondWindow);
            Assert.True(restoredGrip.IsVisible);
            Assert.Equal(392, restoredSplit.ColumnDefinitions[1].Width.Value, 1);

            // Reset via Enter restores default width and clears the stored override.
            Assert.True(restoredGrip.Focus());
            Press(restoredGrip, Key.Enter);
            Layout(secondWindow);
            Assert.Equal(360, restoredSplit.ColumnDefinitions[1].Width.Value, 1);
            Assert.False(store.ContainsKey(DiagnosticsPage.RightSplitSpec.Key));

            // Stacked height still survived restart.
            ResizeWindow(secondWindow, 800, 820);
            Assert.Equal(DiagnosticsPage.BottomSplitSpec.Default + 16, restoredSplit.RowDefinitions[1].Height.Value, 1);

            // Reset via ResetRequested (double-click path) restores default height.
            restoredGrip.ResetRequested!.Invoke();
            Layout(secondWindow);
            Assert.Equal(DiagnosticsPage.BottomSplitSpec.Default, restoredSplit.RowDefinitions[1].Height.Value, 1);
            Assert.False(store.ContainsKey(DiagnosticsPage.BottomSplitSpec.Key));
        }
        finally
        {
            firstWindow?.Close();
            secondWindow?.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void SplitGripLocalizationCoversEnglishGermanAndAllBundledLanguagePacks()
    {
        string previousLanguage = Texts.Language;
        try
        {
            Texts.Initialize();
            foreach (string key in RequiredTextKeys)
            {
                Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), "Missing EN: " + key);
                Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), "Missing DE: " + key);
                Assert.NotEqual(en, de);
            }

            string[] packs = Directory.GetFiles(ThemePaletteTests.Root("Desktop/Localization/Packs"), "*.json");
            Assert.NotEmpty(packs);
            foreach (string packPath in packs)
            {
                using JsonDocument pack = JsonDocument.Parse(File.ReadAllText(packPath));
                JsonElement strings = pack.RootElement.GetProperty("strings");
                foreach (string key in RequiredTextKeys)
                {
                    Assert.True(strings.TryGetProperty(key, out JsonElement value), $"Missing {key} in {Path.GetFileName(packPath)}");
                    string? text = value.GetString();
                    Assert.False(string.IsNullOrWhiteSpace(text), $"Blank {key} in {Path.GetFileName(packPath)}");
                    Assert.NotEqual(BuiltInCatalog.English[key], text);
                }
            }

            foreach (string language in new[] { "en", "de", "ru", "ko" })
            {
                Texts.SetLanguage(language);
                foreach (string key in RequiredTextKeys)
                {
                    string localized = Texts.T(key);
                    Assert.NotEqual(key, localized);
                    if (language != "en") Assert.NotEqual(BuiltInCatalog.English[key], localized);
                }
            }
        }
        finally
        {
            Texts.SetLanguage(previousLanguage);
        }
    }

    [Theory]
    [InlineData("de")]
    [InlineData("ru")]
    [InlineData("ko")]
    public void DiagnosticsGripUpdatesAccessibleNameAndHintForLanguageAndOrientation(string language) => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Window? window = null;
        try
        {
            Texts.SetLanguage(language);
            using DiagnosticsPage page = CreateDiagnosticsPage(null, null);
            window = new Window { Width = 1400, Height = 820, Content = page };
            window.Show();
            Layout(window);
            SelectFirstDiagnostic(page);
            Layout(window);

            PanelResizeGrip grip = page.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
            Assert.Equal(Texts.T("diagnostics.split.resizeWidth"), AutomationProperties.GetName(grip));
            Assert.Equal(Texts.T("split.resizeHorizontalHint"), AutomationProperties.GetHelpText(grip));

            ResizeWindow(window, 800, 820);
            Assert.Equal(Texts.T("diagnostics.split.resizeHeight"), AutomationProperties.GetName(grip));
            Assert.Equal(Texts.T("split.resizeVerticalHint"), AutomationProperties.GetHelpText(grip));
        }
        finally
        {
            window?.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void PluginsAndSourcesPagesRememberSeparateSplitWidthsAndNarrowDrillDownNeverWrites() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        var store = new Dictionary<string, double>(StringComparer.Ordinal);
        int writes = 0;
        double? Read(string key) => store.TryGetValue(key, out double value) ? value : null;
        Task Write(string key, double? value)
        {
            writes++;
            if (value is double stored) store[key] = stored;
            else store.Remove(key);
            return Task.CompletedTask;
        }

        Window? firstWindow = null;
        Window? secondWindow = null;
        SourcesPage? firstSources = null;
        SourcesPage? secondSources = null;
        try
        {
            Texts.SetLanguage("en");
            firstSources = CreateSourcesPage(Read, Write);
            firstWindow = new Window { Width = 1280, Height = 800, Content = firstSources };
            firstWindow.Show();
            Layout(firstWindow);

            Grid sourcesSplit = firstSources.FindControl<Grid>("SourcesSplit")!;
            PanelResizeGrip sourcesGrip = firstSources.FindControl<PanelResizeGrip>("SourcesSplitGrip")!;
            PluginsPage plugins = firstSources.PluginManagement;
            Grid pluginsSplit = plugins.FindControl<Grid>("PluginSplit")!;
            PanelResizeGrip pluginsGrip = plugins.FindControl<PanelResizeGrip>("PluginSplitGrip")!;

            Assert.Equal(2, sourcesSplit.ColumnDefinitions.Count);
            Assert.True(sourcesGrip.IsVisible);
            Assert.False(pluginsGrip.IsVisible);
            Assert.Equal(PluginsPage.ListPaneWidth, sourcesSplit.ColumnDefinitions[0].Width.Value, 1);

            // Resize Sources list via keyboard: persists only sources.split.left.
            Assert.True(sourcesGrip.Focus());
            Press(sourcesGrip, Key.Right);
            Press(sourcesGrip, Key.Right);
            Layout(firstWindow);
            Assert.Equal(392, sourcesSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.Equal(392, store[SourcesPage.ListSplitSpec.Key]);
            Assert.False(store.ContainsKey(PluginsPage.ListSplitSpec.Key));

            // Narrow drill-down (<= 900) hides grip, collapses col 0, and never writes.
            int writesBeforeNarrow = writes;
            ResizeWindow(firstWindow, 800, 800);
            Assert.Equal(writesBeforeNarrow, writes);
            Assert.False(sourcesGrip.IsVisible);
            Assert.Equal(0, sourcesSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.Equal(0, sourcesSplit.ColumnSpacing, 1);
            Assert.Equal(392, store[SourcesPage.ListSplitSpec.Key]);

            // Widening restores Sources width without writing.
            ResizeWindow(firstWindow, 1280, 800);
            Assert.Equal(writesBeforeNarrow, writes);
            Assert.True(sourcesGrip.IsVisible);
            Assert.Equal(392, sourcesSplit.ColumnDefinitions[0].Width.Value, 1);

            // Switch to All Plugins: Plugins grip appears with default 360 and saves independently.
            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            Layout(firstWindow);
            Assert.True(pluginsGrip.IsVisible);
            Assert.Equal(PluginsPage.ListPaneWidth, pluginsSplit.ColumnDefinitions[0].Width.Value, 1);

            Assert.True(pluginsGrip.Focus());
            Press(pluginsGrip, Key.Right);
            Layout(firstWindow);
            Assert.Equal(376, pluginsSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.Equal(376, store[PluginsPage.ListSplitSpec.Key]);
            Assert.Equal(392, store[SourcesPage.ListSplitSpec.Key]);

            // Narrow drill-down on Plugins hides grip and never writes.
            int writesBeforeNarrowPlugins = writes;
            ResizeWindow(firstWindow, 800, 800);
            Assert.Equal(writesBeforeNarrowPlugins, writes);
            Assert.False(pluginsGrip.IsVisible);
            Assert.Equal(0, pluginsSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.Equal(376, store[PluginsPage.ListSplitSpec.Key]);

            // Light/Dark theme switch in wide mode keeps grips visible.
            ResizeWindow(firstWindow, 1280, 800);
            firstWindow.RequestedThemeVariant = ThemeVariant.Light;
            Layout(firstWindow);
            Assert.True(pluginsGrip.IsVisible);
            firstWindow.RequestedThemeVariant = ThemeVariant.Dark;
            Layout(firstWindow);
            Assert.True(pluginsGrip.IsVisible);

            // Simulated restart: fresh SourcesPage restores both independent widths.
            firstWindow.Close();
            firstWindow = null;
            firstSources.EndLifetime();
            firstSources = null;

            secondSources = CreateSourcesPage(Read, Write);
            secondWindow = new Window { Width = 1280, Height = 800, Content = secondSources };
            secondWindow.Show();
            Layout(secondWindow);

            Grid restoredSourcesSplit = secondSources.FindControl<Grid>("SourcesSplit")!;
            PanelResizeGrip restoredSourcesGrip = secondSources.FindControl<PanelResizeGrip>("SourcesSplitGrip")!;
            PluginsPage restoredPlugins = secondSources.PluginManagement;
            Grid restoredPluginsSplit = restoredPlugins.FindControl<Grid>("PluginSplit")!;
            PanelResizeGrip restoredPluginsGrip = restoredPlugins.FindControl<PanelResizeGrip>("PluginSplitGrip")!;

            Assert.Equal(392, restoredSourcesSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.True(restoredSourcesGrip.Focus());
            Press(restoredSourcesGrip, Key.Enter);
            Layout(secondWindow);
            Assert.Equal(PluginsPage.ListPaneWidth, restoredSourcesSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.False(store.ContainsKey(SourcesPage.ListSplitSpec.Key));

            restoredPlugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            Layout(secondWindow);
            Assert.Equal(376, restoredPluginsSplit.ColumnDefinitions[0].Width.Value, 1);
            restoredPluginsGrip.ResetRequested!.Invoke();
            Layout(secondWindow);
            Assert.Equal(PluginsPage.ListPaneWidth, restoredPluginsSplit.ColumnDefinitions[0].Width.Value, 1);
            Assert.False(store.ContainsKey(PluginsPage.ListSplitSpec.Key));
        }
        finally
        {
            firstWindow?.Close();
            secondWindow?.Close();
            firstSources?.EndLifetime();
            secondSources?.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Theory]
    [InlineData("de")]
    [InlineData("ru")]
    [InlineData("ko")]
    public void PluginsAndSourcesGripsExposeLocalizedAccessibleNamesAndHints(string language) => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Window? window = null;
        SourcesPage? sources = null;
        try
        {
            Texts.SetLanguage(language);
            sources = CreateSourcesPage(null, null);
            window = new Window { Width = 1280, Height = 800, Content = sources };
            window.Show();
            Layout(window);

            PanelResizeGrip sourcesGrip = sources.FindControl<PanelResizeGrip>("SourcesSplitGrip")!;
            PanelResizeGrip pluginsGrip = sources.PluginManagement.FindControl<PanelResizeGrip>("PluginSplitGrip")!;
            Assert.Equal(Texts.T("sources.split.resize"), AutomationProperties.GetName(sourcesGrip));
            Assert.Equal(Texts.T("split.resizeHorizontalHint"), AutomationProperties.GetHelpText(sourcesGrip));
            Assert.Equal(Texts.T("plugins.split.resize"), AutomationProperties.GetName(pluginsGrip));
            Assert.Equal(Texts.T("split.resizeHorizontalHint"), AutomationProperties.GetHelpText(pluginsGrip));
        }
        finally
        {
            window?.Close();
            sources?.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }
    });

    private static SourcesPage CreateSourcesPage(Func<string, double?>? read, Func<string, double?, Task>? write)
    {
        SourcesPage page = new();
        page.AttachSplitStore(read, write);
        page.PluginManagement.AttachSplitStore(read, write);
        ProviderDescriptor[] providers =
        [
            new("4chan", "4chan", new Uri("https://boards.4chan.org"),
                ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog, Array.Empty<string>(), null, false),
            new("8kun", "8kun", new Uri("https://8kun.top"),
                ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog, Array.Empty<string>(), null, false)
        ];
        page.Refresh(providers, new DesktopSessionView([], [], [], DesktopSessionState.Ready, null), available: true);
        return page;
    }

    private static DiagnosticsPage CreateDiagnosticsPage(Func<string, double?>? read, Func<string, double?, Task>? write)
    {
        DiagnosticsPage page = new();
        page.AttachSplitStore(read, write);
        DiagnosticEntry problem = new("check:42", "Check", "/g/42", "Rate limited", "HTTP 429 details", null)
        {
            Kind = DiagnosticKind.Check
        };
        page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null), available: true,
            snapshot: new DiagnosticsSnapshot(0, 0, 0, 1, [problem]));
        return page;
    }

    private static void SelectFirstDiagnostic(DiagnosticsPage page)
    {
        DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
        grid.SelectedItem = grid.ItemsSource!.Cast<DiagnosticEntry>().First();
    }

    private static void ResizeWindow(Window window, double width, double height)
    {
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        Layout(window);
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
}
