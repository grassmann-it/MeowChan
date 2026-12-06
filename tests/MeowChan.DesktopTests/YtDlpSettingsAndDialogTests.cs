using MeowChan.Downloader;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Import;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class YtDlpSettingsAndDialogTests : IDisposable
{
    private const string SourceUrl = "https://www.youtube.com/watch?v=YE7VzlLtp-4";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private readonly string _language = Texts.Language;

    public YtDlpSettingsAndDialogTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void CreateStartInfoAppliesConfiguredSocketTimeoutAndKeepsDefaultWhenOmitted()
    {
        ProcessStartInfo defaultStart = YtDlpDownload.CreateStartInfo("yt-dlp", "work", new Uri(SourceUrl), 123456);
        Assert.Equal("20", ArgumentAfter(defaultStart.ArgumentList, "--socket-timeout"));

        ProcessStartInfo customStart = YtDlpDownload.CreateStartInfo("yt-dlp", "work", new Uri(SourceUrl), 123456, socketTimeoutSeconds: 45);
        Assert.Equal("45", ArgumentAfter(customStart.ArgumentList, "--socket-timeout"));

        ProcessStartInfo clampedLow = YtDlpDownload.CreateStartInfo("yt-dlp", "work", new Uri(SourceUrl), 123456, socketTimeoutSeconds: 1);
        Assert.Equal("5", ArgumentAfter(clampedLow.ArgumentList, "--socket-timeout"));

        ProcessStartInfo clampedHigh = YtDlpDownload.CreateStartInfo("yt-dlp", "work", new Uri(SourceUrl), 123456, socketTimeoutSeconds: 999);
        Assert.Equal("300", ArgumentAfter(clampedHigh.ArgumentList, "--socket-timeout"));
    }

    [Fact]
    public void ConfigDefaultsBoundsValidationAndRoundTripsPreserveYtDlpSettings()
    {
        Config defaults = new();
        Assert.Null(defaults.YtDlpExecutablePath);
        Assert.Equal(Config.YtDlpSocketTimeoutSecondsDefault, defaults.YtDlpSocketTimeoutSeconds);
        Assert.Equal(20, defaults.YtDlpSocketTimeoutSeconds);
        defaults.Validate();

        string rooted = Path.Combine(Path.GetTempPath(), "custom-yt-dlp");
        Config source = new()
        {
            DownloadPath = Path.GetTempPath(),
            YtDlpExecutablePath = rooted,
            YtDlpSocketTimeoutSeconds = 45,
        };
        source.Validate();

        Config cloned = source.Clone();
        Config copied = new();
        copied.CopyFrom(source);
        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(source);
        Config transferred = JsonSerializer.Deserialize(
            SettingsTransfer.Export(source, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        transferred.Validate();

        foreach (Config copy in new[] { cloned, copied, settingsCopied, transferred })
        {
            Assert.Equal(rooted, copy.YtDlpExecutablePath);
            Assert.Equal(45, copy.YtDlpSocketTimeoutSeconds);
        }

        Config tooLow = new() { YtDlpSocketTimeoutSeconds = Config.YtDlpSocketTimeoutSecondsMinimum - 1 };
        Assert.Equal(nameof(Config.YtDlpSocketTimeoutSeconds),
            Assert.Throws<ArgumentOutOfRangeException>(tooLow.Validate).ParamName);

        Config tooHigh = new() { YtDlpSocketTimeoutSeconds = Config.YtDlpSocketTimeoutSecondsMaximum + 1 };
        Assert.Equal(nameof(Config.YtDlpSocketTimeoutSeconds),
            Assert.Throws<ArgumentOutOfRangeException>(tooHigh.Validate).ParamName);

        Config relativePath = new() { YtDlpExecutablePath = "relative/yt-dlp" };
        Assert.Equal(nameof(Config.YtDlpExecutablePath),
            Assert.Throws<ArgumentException>(relativePath.Validate).ParamName);

        Config controlCharPath = new() { YtDlpExecutablePath = rooted + "\n" };
        Assert.Equal(nameof(Config.YtDlpExecutablePath),
            Assert.Throws<ArgumentException>(controlCharPath.Validate).ParamName);

        Config normalizedFromJson = JsonSerializer.Deserialize(
            """{"YtDlpExecutablePath":"   ","YtDlpSocketTimeoutSeconds":999}""",
            ConfigJsonContext.Default.Config)!;
        Assert.Null(normalizedFromJson.YtDlpExecutablePath);
        Assert.Equal(Config.YtDlpSocketTimeoutSecondsMaximum, normalizedFromJson.YtDlpSocketTimeoutSeconds);
    }

    [Fact]
    public void FindExecutableUsesConfiguredExecutableWithoutFallingBackToPath()
    {
        using TempDirectory folder = new();
        string executable = Path.Combine(folder.Path, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        File.WriteAllText(executable, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.True(YtDlpDownload.IsUsableExecutable(executable));
        Assert.Equal(Path.GetFullPath(executable), YtDlpDownload.FindExecutable(executable));

        string missing = Path.Combine(folder.Path, "does-not-exist-yt-dlp");
        Assert.False(YtDlpDownload.IsUsableExecutable(missing));
        Assert.Null(YtDlpDownload.FindExecutable(missing));
        Assert.Null(YtDlpDownload.FindExecutable("relative/yt-dlp"));
        Assert.Null(YtDlpDownload.FindExecutable(folder.Path));

        if (!OperatingSystem.IsWindows())
        {
            string nonExecutable = Path.Combine(folder.Path, "not-executable");
            File.WriteAllText(nonExecutable, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(nonExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.False(YtDlpDownload.IsUsableExecutable(nonExecutable));
            Assert.Null(YtDlpDownload.FindExecutable(nonExecutable));
        }
    }

    [Fact]
    public async Task SessionHostImportsUsingConfiguredYtDlpPathAndSocketTimeoutWithoutTestOverride()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "success");
        string profile = Path.Combine(folder.Path, "profile");
        string destination = Directory.CreateDirectory(Path.Combine(folder.Path, "downloads")).FullName;
        using CancellationTokenSource lifetime = new(Deadline);

        Config config = new()
        {
            DownloadPath = destination,
            DownloadsPaused = true,
            MinimumFreeSpaceGiB = 0,
            YtDlpExecutablePath = stub,
            YtDlpSocketTimeoutSeconds = 45,
            StoredDownloadRoot = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(destination)),
        };
        config.SaveConfig(profile);

        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, cfg) => new UpdateSession(path, cfg, disableEnvironment: () => "1"));
        Assert.Null(host.YtDlpExecutableForTests);
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);
        Assert.Equal(Path.GetFullPath(stub), host.ResolveYtDlpExecutable());

        ManualImportBatch batch = await host.ImportVideoLinkAsync(
            SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token);
        Assert.Equal(ManualImportBatchState.Completed, batch.State);
        Assert.Equal(ManualImportItemState.Committed, Assert.Single(batch.Items).State);

        string[] arguments = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(stub)!, "arguments"));
        Assert.Equal("45", ArgumentAfter(arguments, "--socket-timeout"));
    }

    [Fact]
    public void DialogShowsMissingBannerImmediatelyRejectsInvalidPickAndClearsAfterValidSelection() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        Delegate[] before = BooruComponentDispatcher.LanguageSubscribers();

        string validTool = Path.Combine(folder.Path, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        File.WriteAllText(validTool, "#!/bin/sh\nexit 0\n");
        string invalidTool;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(validTool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            invalidTool = Path.Combine(folder.Path, "not-executable");
            File.WriteAllText(invalidTool, "plain text");
            File.SetUnixFileMode(invalidTool, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        else
        {
            invalidTool = Path.Combine(folder.Path, "missing-yt-dlp.exe");
        }

        List<string> saved = [];
        string? nextPick = null;
        YtDlpImportDialog dialog = new("/tmp/import",
            (_, _, _) => throw new InvalidOperationException("Import should not run in this test."),
            resolveExecutable: () => null,
            saveExecutablePath: path => { saved.Add(path); return Task.CompletedTask; },
            pickExecutable: () => Task.FromResult(nextPick));

        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Border missingBanner = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(),
                b => b.Name == YtDlpImportDialog.MissingToolName);
            Button chooseTool = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                b => b.Name == YtDlpImportDialog.ChooseToolName);
            Button primary = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                b => b.Name == "VideoImportConfirm");
            TextBox url = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>());
            Border errorStrip = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(),
                b => b.Name == DialogFrame.ErrorStripName);
            TextBlock errorText = Assert.Single(errorStrip.GetLogicalDescendants().OfType<TextBlock>());

            await BooruTestSupport.WaitAsync(() => missingBanner.IsVisible, "missing yt-dlp warning banner");
            Assert.True(chooseTool.IsVisible);
            Assert.True(chooseTool.IsEnabled);
            Assert.Equal("folder", IconButtons.KeyOf(chooseTool));
            Assert.Equal(Texts.T("ytdlp.chooseTool"), chooseTool.Content);
            Assert.False(primary.IsEnabled);
            Assert.Equal(Texts.T("ytdlp.missingBanner"), ToolTip.GetTip(primary));

            url.Text = SourceUrl;
            Dispatcher.UIThread.RunJobs();
            Assert.False(primary.IsEnabled);
            Assert.Equal(Texts.T("ytdlp.missingBanner"), ToolTip.GetTip(primary));

            // Invalid pick keeps the banner visible, reports localized error and does not save.
            nextPick = invalidTool;
            chooseTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => errorStrip.IsVisible && errorText.Text == Texts.T("ytdlp.error.invalidPath"),
                "invalid yt-dlp path error");
            Assert.True(missingBanner.IsVisible);
            Assert.Empty(saved);
            Assert.False(primary.IsEnabled);

            // Live language switch refreshes banner, action button and error message.
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("ytdlp.chooseTool"), chooseTool.Content);
            Assert.Equal(Texts.T("ytdlp.missingBanner"), ToolTip.GetTip(primary));
            Assert.Equal(Texts.T("ytdlp.error.invalidPath"), errorText.Text);
            Texts.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();

            // Valid executable saves the path, hides the banner, clears the error and enables import.
            nextPick = validTool;
            chooseTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => !missingBanner.IsVisible && saved.Count == 1,
                "valid yt-dlp selection to save and dismiss banner");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Path.GetFullPath(validTool), Assert.Single(saved));
            Assert.False(errorStrip.IsVisible);
            Assert.True(url.IsFocused);
            Assert.True(primary.IsEnabled);
            Assert.Null(ToolTip.GetTip(primary));

            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, BooruComponentDispatcher.LanguageSubscribers());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void SettingsEditorValidatesSavesAndResetsYtDlpPathAndSocketTimeout() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();

        using TempDirectory profile = new();
        string validPath = Path.Combine(profile.Path, "yt-dlp");
        new Config { DownloadPath = profile.Path }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);

        using SettingsEditor editor = new(config) { IsAvailable = true };
        TextBox pathInput = editor.FindControl<TextBox>("YtDlpExecutablePathInput")!;
        TextBlock pathError = editor.FindControl<TextBlock>("YtDlpExecutablePathInputError")!;
        NumericUpDown timeoutInput = editor.FindControl<NumericUpDown>("YtDlpSocketTimeoutSecondsInput")!;
        Button save = editor.FindControl<Button>("SaveSettingsButton")!;

        Assert.Equal(string.Empty, pathInput.Text);
        Assert.Equal((5m, (decimal?)20m, 300m), (timeoutInput.Minimum, timeoutInput.Value, timeoutInput.Maximum));
        Assert.Contains("yt-dlp", string.Join(" ", SettingsSearchAliases.For("YtDlpExecutablePath", "settings.worker-budgets")));
        Assert.Contains("timeout", string.Join(" ", SettingsSearchAliases.For("YtDlpSocketTimeoutSeconds", "settings.worker-budgets")));

        // Relative path blocks save with inline error.
        editor.YtDlpExecutablePath = "relative/yt-dlp";
        Save();
        Assert.True(editor.HasError);
        Assert.True(pathError.IsVisible);
        Assert.Equal(Texts.T("ytdlp.settings.path.invalid"), pathError.Text);
        Assert.Null(Config.LoadConfig(profile.Path).YtDlpExecutablePath);

        // Valid full path and custom timeout save cleanly.
        editor.YtDlpExecutablePath = validPath;
        timeoutInput.Value = 45;
        Assert.Equal(45m, editor.YtDlpSocketTimeoutSeconds);
        Save();
        Assert.False(editor.HasError, editor.ErrorMessage);
        Assert.False(pathError.IsVisible);
        Config stored = Config.LoadConfig(profile.Path);
        Assert.Equal(validPath, stored.YtDlpExecutablePath);
        Assert.Equal(45, stored.YtDlpSocketTimeoutSeconds);

        // Group reset restores both defaults in the draft.
        editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsImport);
        Assert.Equal(string.Empty, editor.YtDlpExecutablePath);
        Assert.Equal(20m, timeoutInput.Value);

        void Save()
        {
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
        }
    });

    private static async Task<bool> WaitForSaveAsync(SettingsEditor editor)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (editor.IsBusy) await Task.Delay(1, timeout.Token);
        return true;
    }

    private static string ArgumentAfter(IReadOnlyList<string> arguments, string flag)
    {
        for (int i = 0; i < arguments.Count - 1; i++)
            if (arguments[i] == flag) return arguments[i + 1];
        throw new Xunit.Sdk.XunitException("Flag not found: " + flag);
    }

    private static string InstallStub(string folder, string mode)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string fixture = Directory.CreateDirectory(Path.Combine(folder, "yt-dlp fixture")).FullName;
        foreach (string name in new[] { "yt-dlp-stub.sh", "clip.mp4" })
        {
            using Stream content = typeof(YtDlpImportTests).Assembly
                .GetManifestResourceStream("MeowChan.DesktopTests.Fixtures.YtDlp." + name)!;
            using FileStream file = File.Create(Path.Combine(fixture, name));
            content.CopyTo(file);
        }
        File.WriteAllText(Path.Combine(fixture, "mode"), mode);
        string executable = Path.Combine(fixture, "yt-dlp-stub.sh");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return executable;
    }
}
