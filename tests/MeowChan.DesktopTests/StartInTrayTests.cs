using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class StartInTrayTests : IDisposable
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public StartInTrayTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));

    // ---- 1. CLI parser (MinimizedStartupCommandLine) ----

    [Fact]
    public void MinimizedSwitchIsExtractedAndLeavesOtherArgumentsUnchanged()
    {
        string[] rest = MinimizedStartupCommandLine.Extract(["--minimized", "--profile", "/tmp/p"], out bool startMinimized);
        Assert.True(startMinimized);
        Assert.Equal(["--profile", "/tmp/p"], rest);

        string[] untouched = MinimizedStartupCommandLine.Extract(["--profile", "/tmp/p"], out bool withoutSwitch);
        Assert.False(withoutSwitch);
        Assert.Equal(["--profile", "/tmp/p"], untouched);

        Assert.Throws<ArgumentException>(() =>
            MinimizedStartupCommandLine.Extract(["--minimized", "--profile", "/tmp/p", "--minimized"], out _));
        Assert.Throws<ArgumentNullException>(() => MinimizedStartupCommandLine.Extract(null!, out _));
    }

    [Fact]
    public void MinimizedSwitchIsNeverReadAsStartupFolderPath()
    {
        using TempDirectory folder = new();

        string[] onlySwitch = MinimizedStartupCommandLine.Extract(["--minimized"], out bool startMinimized);
        Assert.True(startMinimized);
        Assert.Empty(onlySwitch);
        Assert.Null(StartupFolderSession.ReadPositionalPath(onlySwitch));

        string[] withFolder = MinimizedStartupCommandLine.Extract(["--minimized", folder.Path], out bool startWithFolder);
        Assert.True(startWithFolder);
        Assert.Equal(folder.Path, StartupFolderSession.ReadPositionalPath(withFolder));
    }

    // ---- 2. Policy (StartInTrayPolicy) ----

    [Theory]
    [InlineData(true, false, false, false, true, true)]
    [InlineData(false, true, false, false, true, true)]
    [InlineData(true, true, false, false, true, true)]
    [InlineData(false, false, false, false, true, false)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(true, true, false, true, true, false)]
    [InlineData(true, true, true, false, true, false)]
    public void PolicyDecidesStartInTrayFromConfigCliFolderDialogAndTrayAvailability(
        bool configStartInTray,
        bool commandLineMinimized,
        bool temporaryFolderSession,
        bool hasBlockingStartupDialog,
        bool trayIconAvailable,
        bool expected)
    {
        Assert.Equal(expected, StartInTrayPolicy.ShouldStartInTray(
            configStartInTray, commandLineMinimized, temporaryFolderSession, hasBlockingStartupDialog, trayIconAvailable));
    }

    // ---- 3. Config & SettingsTransfer ----

    [Fact]
    public void StartInTrayDefaultsToFalseAndSurvivesSaveLoadCloneCopyAndPortableExport()
    {
        Assert.False(new Config().StartInTray);

        using TempDirectory profile = new();
        Config original = new() { StartInTray = true, DownloadPath = Path.Combine(profile.Path, "downloads") };
        original.SaveConfig(profile.Path);

        Config loaded = Config.LoadConfig(profile.Path);
        Assert.True(loaded.StartInTray);

        Config cloned = loaded.Clone();
        Assert.True(cloned.StartInTray);

        Config copied = new();
        copied.CopyFrom(cloned);
        Assert.True(copied.StartInTray);

        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(cloned);
        Assert.True(settingsCopied.StartInTray);

        Config exported = JsonSerializer.Deserialize(
            SettingsTransfer.Export(copied, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        Assert.True(exported.StartInTray);

        // Existing profiles without the new field keep the default (false).
        Config legacy = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.False(legacy.StartInTray);
    }

    // ---- 4. MinimizeRestoreState startup priming ----

    [Fact]
    public void StartupRestoreTargetPreservesMaximizedAndNeverStoresMinimized()
    {
        var restore = new MainWindow.MinimizeRestoreState();
        restore.StateChanged(WindowState.Normal, WindowState.Minimized);
        restore.PrimeRestoreTarget(WindowState.Maximized);
        Assert.Equal(WindowState.Maximized, restore.RestoreTarget);

        restore.PrimeRestoreTarget(WindowState.Minimized);
        Assert.Equal(WindowState.Maximized, restore.RestoreTarget);

        restore.PrimeRestoreTarget(WindowState.Normal);
        Assert.Equal(WindowState.Normal, restore.RestoreTarget);
    }

    // ---- 5. SettingsEditor XAML, search aliases & localization ----

    [Fact]
    public void MinimizeToTrayIsOnlyOfferedWhenTheAppDrawsTheMinimizeButton() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using SettingsEditor editor = new(new Config());
        bool expected = WindowChrome.Mode == WindowChromeMode.Custom;
        Assert.Equal(expected, editor.FindControl<Border>("MinimizeToTrayRow")!.IsVisible);
        Assert.Equal(expected, editor.HasSetting(nameof(Config.MinimizeToTray)));
        Assert.True(editor.HasSetting(nameof(Config.StartInTray)));
        Assert.True(editor.HasSetting(nameof(Config.CloseToTray)));
    });

    [Fact]
    public void SettingsEditorHasAccessibleStartInTrayRowBetweenMinimizeToTrayAndStatistics()
    {
        XDocument markup = XDocument.Load(Path.Combine(RepositoryRoot(), "Desktop/Views/Settings/SettingsEditor.axaml"));
        XElement page = Assert.Single(markup.Descendants(), e => (string?)e.Attribute(X + "Name") == "SettingsBehaviorPage");
        XElement toggle = Assert.Single(page.Descendants(), e => (string?)e.Attribute(X + "Name") == "StartInTrayInput");
        XElement label = Assert.Single(page.Descendants(), e => (string?)e.Attribute(X + "Name") == "StartInTrayFieldLabel");
        XElement minimize = Assert.Single(page.Descendants(), e => (string?)e.Attribute(X + "Name") == "MinimizeToTrayInput");
        XElement statistics = Assert.Single(page.Descendants(), e => (string?)e.Attribute(X + "Name") == "SettingsStatisticsSection");

        Assert.Equal("ToggleSwitch", toggle.Name.LocalName);
        Assert.Equal("{Binding StartInTray, Mode=TwoWay}", (string?)toggle.Attribute("IsChecked"));
        Assert.Equal("{Binding ElementName=StartInTrayFieldLabel}", (string?)toggle.Attribute("AutomationProperties.LabeledBy"));
        Assert.Equal("{Binding StartInTrayLabel}", (string?)toggle.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding StartInTrayHint}", (string?)toggle.Attribute("AutomationProperties.HelpText"));
        Assert.Equal("{Binding StartInTrayLabel}", (string?)label.Attribute("Text"));

        XElement row = Assert.Single(toggle.Ancestors(), e =>
            ((string?)e.Attribute("Classes") ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Contains("settings-row", StringComparer.Ordinal));
        XElement labelCell = Assert.Single(row.Elements(), e =>
            ((string?)e.Attribute("Classes") ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Contains("settings-label", StringComparer.Ordinal));
        XElement hint = Assert.Single(labelCell.Descendants(), e => (string?)e.Attribute("Text") == "{Binding StartInTrayHint}");
        Assert.Contains("workspace-help", ((string?)hint.Attribute("Classes") ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        List<XElement> order = page.Descendants().ToList();
        Assert.True(order.IndexOf(minimize) < order.IndexOf(toggle));
        Assert.True(order.IndexOf(toggle) < order.IndexOf(statistics));

        string aliases = string.Join(" ", SettingsSearchAliases.For("StartInTray", "settings.behavior"));
        Assert.Contains("tray", aliases, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("minimized", aliases, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("infobereich", aliases, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StartInTrayTextsExistInEnglishGermanAndAllTenBundledLanguagePacks()
    {
        string[] keys = ["settings.startInTray", "settings.startInTrayHint"];
        string[] expectedPackCodes = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];

        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), key);
            Assert.NotEqual(en, de);
        }

        Assert.Contains("--minimized", BuiltInCatalog.English["settings.startInTrayHint"], StringComparison.Ordinal);
        Assert.Contains("--minimized", BuiltInCatalog.German["settings.startInTrayHint"], StringComparison.Ordinal);

        IReadOnlyList<string> bundled = Texts.BundledPackCodes();
        foreach (string code in expectedPackCodes)
            Assert.Contains(code, bundled);

        foreach (string code in expectedPackCodes)
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            foreach (string key in keys)
            {
                string value = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                Assert.NotEqual(key, value);
                Assert.NotEqual(BuiltInCatalog.English[key], value);
            }
            Assert.Contains("--minimized", Texts.T("settings.startInTrayHint"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ProgramExtractsMinimizedBeforePositionalFolderAndResetsStartupStateInFinally()
    {
        string program = File.ReadAllText(Path.Combine(RepositoryRoot(), "Program.cs")).ReplaceLineEndings("\n");
        int extractIndex = program.IndexOf("args = MinimizedStartupCommandLine.Extract(args, out bool startMinimized);", StringComparison.Ordinal);
        int operandsIndex = program.IndexOf("string[] folderOperands = args;", StringComparison.Ordinal);
        int profileIndex = program.IndexOf("args = ProfileCommandLine.Extract(args, out string? profile);", StringComparison.Ordinal);
        int positionalIndex = program.IndexOf("startupFolder = urlLaunch == null ? StartupFolderSession.ReadPositionalPath(folderOperands) : null;", StringComparison.Ordinal);
        int setIndex = program.IndexOf("ProfileStartup.StartMinimized = urlLaunch == null && startMinimized;", StringComparison.Ordinal);
        int lifetimeIndex = program.IndexOf(".StartWithClassicDesktopLifetime(args);", StringComparison.Ordinal);

        Assert.True(extractIndex > 0);
        Assert.True(operandsIndex > extractIndex);
        Assert.True(profileIndex > operandsIndex);
        Assert.True(positionalIndex > profileIndex);
        Assert.True(setIndex > positionalIndex);
        Assert.True(lifetimeIndex > setIndex);

        int finallyIndex = program.IndexOf("\n        finally\n        {", lifetimeIndex, StringComparison.Ordinal);
        Assert.True(finallyIndex > lifetimeIndex);
        int endIndex = program.IndexOf("\n        }", finallyIndex, StringComparison.Ordinal);
        Assert.True(endIndex > finallyIndex);
        Assert.Contains("\n            ProfileStartup.StartMinimized = false;\n", program[finallyIndex..endIndex], StringComparison.Ordinal);
    }
}
