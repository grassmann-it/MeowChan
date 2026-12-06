using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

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
