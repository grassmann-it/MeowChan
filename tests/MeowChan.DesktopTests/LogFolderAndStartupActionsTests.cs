using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class LogFolderAndStartupActionsTests
{
    private static readonly string[] Keys =
    [
        "diagnostics.openLogFolder", "diagnostics.openLogFolder.unavailable",
        "startup.openProfileFolder", "startup.openFolderFailed"
    ];

    [Fact]
    public void DiagnosticsOpenLogFolderRendersIconLocalizesTracksProviderAndSanitizesErrors() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        string previous = Texts.Language;
        List<string> opened = [];
        Window? window = null;
        DiagnosticsPage? page = null;
        try
        {
            Texts.InitializeWithoutBundlesForTests();
            Texts.SetLanguage("en");
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            DiagnosticsSnapshot snapshot = new(0, 0, 0, 0, []);
            page = new DiagnosticsPage
            {
                LogDirectoryProvider = () => "/logs",
                OpenFolderAsync = path => { opened.Add(path); return Task.CompletedTask; }
            };
            page.Refresh(view, available: true, snapshot: snapshot);
            window = new Window { Width = 1100, Height = 800, Content = page };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var button = page.FindControl<Button>("OpenLogFolderButton")!;
            Assert.True(button.IsEnabled);
            var content = Assert.IsType<StackPanel>(button.Content);
            Assert.Equal("folder", content.Tag);
            Assert.Contains(button.GetVisualDescendants(), visual =>
                visual.IsEffectivelyVisible && visual is Border { OpacityMask: ImageBrush } or Avalonia.Controls.Shapes.Path { Data: not null });
            Assert.Equal("Open log folder", AutomationProperties.GetName(button));
            Assert.Equal("Open log folder", Assert.IsType<TextBlock>(content.Children[1]).Text);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["/logs"], opened);

            Texts.SetLanguage("de");
            page.Refresh(view, available: true, snapshot: snapshot);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Protokollordner öffnen", AutomationProperties.GetName(button));
            Assert.Equal("Protokollordner öffnen", Assert.IsType<TextBlock>(content.Children[1]).Text);

            page.LogDirectoryProvider = () => null;
            Assert.False(button.IsEnabled);
            Assert.Equal(Texts.T("diagnostics.openLogFolder.unavailable"), ToolTip.GetTip(button));

            page.LogDirectoryProvider = () => "/logs";
            Assert.True(button.IsEnabled);
            Assert.Null(ToolTip.GetTip(button));

            TaskCompletionSource pendingOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int openCalls = 0;
            page.OpenFolderAsync = _ => { openCalls++; return pendingOpen.Task; };
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, openCalls);
            pendingOpen.SetResult();
            Dispatcher.UIThread.RunJobs();

            page.OpenFolderAsync = _ => Task.FromException(new IOException("raw secret"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var error = page.FindControl<TextBlock>("DiagnosticsActionError")!;
            Assert.Equal(Texts.T("location.openFailed"), error.Text);
            Assert.DoesNotContain("raw secret", error.Text, StringComparison.Ordinal);

            page.OpenFolderAsync = path => { opened.Add(path); return Task.CompletedTask; };
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, error.Text);
            Assert.Equal(["/logs", "/logs"], opened);
        }
        finally
        {
            if (window?.IsVisible == true) window.Close();
            page?.EndLifetime();
            Texts.Initialize();
            Texts.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void AboutWindowOffersLocalizedLogFolderActionDisablesWhenUnavailableAndSanitizesErrors() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        List<string> opened = [];
        AboutWindow? window = null;
        try
        {
            Texts.InitializeWithoutBundlesForTests();
            Texts.SetLanguage("en");
            window = new AboutWindow(null, getLogDirectory: () => "/logs",
                openFolder: path => { opened.Add(path); return Task.CompletedTask; });
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var button = Named<Button>(window, "OpenLogFolderButton");
            Assert.True(button.IsEnabled);
            Assert.Equal("Open log folder", button.Content);
            Assert.Equal("Open log folder", AutomationProperties.GetName(button));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["/logs"], opened);

            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Protokollordner öffnen", button.Content);
            Assert.Equal("Protokollordner öffnen", AutomationProperties.GetName(button));
            window.Close();

            Texts.SetLanguage("en");
            window = new AboutWindow(null, getLogDirectory: () => null);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var unavailableButton = Named<Button>(window, "OpenLogFolderButton");
            Assert.False(unavailableButton.IsEnabled);
            Assert.Equal(Texts.T("diagnostics.openLogFolder.unavailable"), ToolTip.GetTip(unavailableButton));
            window.Close();

            window = new AboutWindow(null, getLogDirectory: () => "/logs",
                openFolder: _ => Task.FromException(new IOException("secret")));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var failingButton = Named<Button>(window, "OpenLogFolderButton");
            failingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var error = Named<SelectableTextBlock>(window, "LinkErrorText");
            Assert.False(string.IsNullOrWhiteSpace(error.Text));
            Assert.Equal(Texts.T("about.linkFailed", "/logs", Texts.T("error.cause.io")), error.Text);
            Assert.DoesNotContain("secret", error.Text, StringComparison.Ordinal);
            Assert.True(window.IsVisible);
            Assert.True(failingButton.IsEnabled);
            Assert.True(Named<Button>(window, "CopyVersionButton").IsEnabled);
        }
        finally
        {
            if (window?.IsVisible == true) window.Close();
            Texts.Initialize();
            Texts.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void StartupErrorOffersBothFolderActionsAndPassesTheMatchingPaths() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        List<string> opened = [];
        StartupErrorWindow? window = null;
        try
        {
            Texts.InitializeWithoutBundlesForTests();
            Texts.SetLanguage("en");
            window = new StartupErrorWindow("Boom", null, "/profile", "/logs", path => { opened.Add(path); return Task.CompletedTask; });
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var profile = Named<Button>(window, "StartupErrorOpenProfile");
            var logs = Named<Button>(window, "StartupErrorOpenLogs");
            Assert.True(profile.IsVisible);
            Assert.True(logs.IsVisible);
            Assert.Equal("Open profile folder", profile.Content);
            Assert.Equal("Open log folder", logs.Content);
            profile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            logs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["/profile", "/logs"], opened);

            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Profilordner öffnen", profile.Content);
            Assert.Equal("Protokollordner öffnen", logs.Content);
        }
        finally
        {
            if (window?.IsVisible == true) window.Close();
            Texts.Initialize();
            Texts.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void StartupErrorShowsALocalErrorWhenOpeningFailsAndStaysUsable() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        StartupErrorWindow? window = null;
        try
        {
            Texts.InitializeWithoutBundlesForTests();
            Texts.SetLanguage("en");
            window = new StartupErrorWindow("Boom", null, null, "/logs", _ => Task.FromException(new IOException("x")));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Named<Button>(window, "StartupErrorOpenProfile").IsVisible);
            Named<Button>(window, "StartupErrorOpenLogs").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var status = Named<TextBlock>(window, "StartupErrorCopyStatus");
            Assert.True(status.IsVisible);
            Assert.Equal("Could not open the folder.", status.Text);
            Assert.True(Named<Button>(window, "StartupErrorExit").IsEnabled);
        }
        finally
        {
            if (window?.IsVisible == true) window.Close();
            Texts.Initialize();
            Texts.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void StartupErrorWithoutPathsHidesBothFolderActions() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        StartupErrorWindow? window = null;
        try
        {
            window = new StartupErrorWindow("Boom");
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Named<Button>(window, "StartupErrorOpenProfile").IsVisible);
            Assert.False(Named<Button>(window, "StartupErrorOpenLogs").IsVisible);
        }
        finally
        {
            if (window?.IsVisible == true) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void InitializationFailurePassesProfileAndLogDirectories()
    {
        string app = ReadRepoFile("App.axaml.cs");
        Assert.Contains("error is SettingsRecoveryRequiredException recovery ? recovery.ProfileDirectory : null", app);
        Assert.Contains("profileDirectory, DesktopLog.Directory", app);
    }

    [Fact]
    public void HelpNamesTheActionThePlatformPathsAndTheRetention()
    {
        string help = ReadRepoFile("docs/Help.md");
        foreach (string expected in new[]
        {
            "Open log folder", "Protokollordner öffnen", @"%LOCALAPPDATA%\MeowChan\Logs", "~/Library/Logs/MeowChan",
            ".local/state/MeowChan/logs", "8 MiB", "**10**", "**14**"
        })
            Assert.Contains(expected, help);
    }

    [Fact]
    public void EveryPackTranslatesTheNewKeys()
    {
        foreach (string key in Keys)
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), key);
            Assert.True(BuiltInCatalog.German.ContainsKey(key), key);
            Assert.NotEqual(BuiltInCatalog.English[key], BuiltInCatalog.German[key]);
        }
        foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            using JsonDocument pack = JsonDocument.Parse(ReadRepoFile($"Desktop/Localization/Packs/{code}.json"));
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in Keys)
            {
                string value = strings.GetProperty(key).GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}:{key}");
                Assert.NotEqual(BuiltInCatalog.English[key], value);
            }
        }
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        Assert.Single(window.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static string ReadRepoFile(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", relative))).ReplaceLineEndings("\n");
}
