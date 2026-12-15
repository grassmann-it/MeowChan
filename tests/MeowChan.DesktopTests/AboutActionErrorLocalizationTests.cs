using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AboutActionErrorLocalizationTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public AboutActionErrorLocalizationTests() => Texts.Initialize();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_language); }

    [Fact]
    public void LicensesLoadOnDemandAndAnEmptySearchIsExplained() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AboutWindow window = new();
        window.Show();
        try
        {
            ListBox licenses = window.FindControl<ListBox>("LicenseList")!;
            Assert.Empty(licenses.Items);
            window.FindControl<TabControl>("AboutTabs")!.SelectedIndex = 2;
            await BooruTestSupport.WaitAsync(() => licenses.Items.OfType<OfflineLegalCatalog.Entry>().Any(entry => entry.Name == "Feather Icons"),
                "the local license catalog");
            BooruReviewTestPlatform.Resize(window, 550);
            Assert.Equal(1, Grid.GetRow(window.FindControl<Grid>("LicenseDetail")!));
            window.FindControl<TextBox>("LicenseSearchBox")!.Text = "synth-no-matching-license-921c";
            TextBlock hint = window.FindControl<TextBlock>("LicenseHintText")!;
            await BooruTestSupport.WaitAsync(() => hint.Text == Texts.T("about.licenseEmpty"), "the empty licenses message");
            Assert.Empty(licenses.Items);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TruncatedRuntimeNoticeOffersRetryAndRecoversInPlaceWithoutDuplicateLoads() => BooruComponentDispatcher.Run(async () =>
    {
        Texts.SetLanguage("en");
        string root = FindRepository();
        string validNotices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES.md"));
        string normalized = validNotices.ReplaceLineEndings("\n");
        string runtimeRow = Assert.Single(normalized.Split('\n'), line => line.StartsWith("| .NET runtime (", StringComparison.Ordinal));
        string truncatedNotices = normalized.Replace(runtimeRow, "| .NET runtime (self-contained Linux verification) | 10.0.11 |");
        string fixture = Path.Combine(Path.GetTempPath(), "meowchan-about-legal-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);

        int loadStarts = 0;
        TaskCompletionSource retryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource allowRetry = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<OfflineLegalCatalog> LoadFixtureAsync()
        {
            int attempt = Interlocked.Increment(ref loadStarts);
            if (attempt == 2)
            {
                retryStarted.TrySetResult();
                await allowRetry.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            }
            return await Task.Run(() => OfflineLegalCatalog.Load(fixture));
        }

        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AboutWindow? window = null;
        try
        {
            File.Copy(Path.Combine(root, "LICENSE"), Path.Combine(fixture, "LICENSE"));
            File.WriteAllText(Path.Combine(fixture, "THIRD-PARTY-NOTICES.md"), truncatedNotices);

            window = new AboutWindow(null, loadLegal: LoadFixtureAsync);
            window.Show();

            TabControl tabs = window.FindControl<TabControl>("AboutTabs")!;
            TextBox search = window.FindControl<TextBox>("LicenseSearchBox")!;
            TextBlock hint = window.FindControl<TextBlock>("LicenseHintText")!;
            Button retry = window.FindControl<Button>("LicenseRetryButton")!;
            ListBox licenses = window.FindControl<ListBox>("LicenseList")!;

            Assert.False(retry.IsVisible);
            Assert.Equal(0, Volatile.Read(ref loadStarts));

            tabs.SelectedIndex = 2;
            await BooruTestSupport.WaitAsync(() => retry.IsVisible && hint.Classes.Contains("workspace-error"),
                "the license read error and retry button");
            window.UpdateLayout();
            Assert.True(retry.Bounds.Width > 0);
            Assert.InRange(Math.Abs(search.Bounds.Width - retry.Bounds.Width), 0, 1);
            Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center, retry.HorizontalContentAlignment);
            Assert.Equal(1, Volatile.Read(ref loadStarts));
            Assert.Equal(Texts.T("action.retry"), retry.Content);
            Assert.Equal(Texts.T("action.retry"), AutomationProperties.GetName(retry));
            Assert.True(retry.IsEnabled);
            Assert.Empty(licenses.Items);
            Assert.Equal(Texts.T("about.licenseReadFailed", "Incomplete .NET runtime row in THIRD-PARTY-NOTICES.md."), hint.Text);

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Equals(retry.Content, "Wiederholen"),
                "the German retry button text");
            Assert.Equal("Wiederholen", AutomationProperties.GetName(retry));
            Assert.True(retry.IsVisible);
            Assert.Equal(Texts.T("about.licenseReadFailed", "Die Zeile zur .NET-Laufzeit in THIRD-PARTY-NOTICES.md ist unvollständig."), hint.Text);
            Assert.Equal(1, Volatile.Read(ref loadStarts));

            search.Text = "Cole Bemis";
            Dispatcher.UIThread.RunJobs();
            Assert.True(retry.IsVisible);
            Assert.True(hint.Classes.Contains("workspace-error"));

            File.WriteAllText(Path.Combine(fixture, "THIRD-PARTY-NOTICES.md"), validNotices);

            // A double-click and a click while loading is in flight must start only one reload.
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await retryStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, Volatile.Read(ref loadStarts));
            Assert.False(retry.IsVisible);
            Assert.False(retry.IsEnabled);
            Assert.Equal(Texts.T("about.licenseLoading"), hint.Text);
            Assert.False(hint.Classes.Contains("workspace-error"));

            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, Volatile.Read(ref loadStarts));

            allowRetry.TrySetResult();
            await BooruTestSupport.WaitAsync(() => licenses.Items.OfType<OfflineLegalCatalog.Entry>()
                .Any(entry => entry.Name == "Feather Icons"), "the reloaded license list");

            OfflineLegalCatalog.Entry[] filtered = licenses.Items.OfType<OfflineLegalCatalog.Entry>().ToArray();
            Assert.Equal("Cole Bemis", search.Text);
            Assert.Contains(filtered, entry => entry.Name == "Feather Icons");
            Assert.DoesNotContain(filtered, entry => entry.Name == "MeowChan");
            Assert.False(retry.IsVisible);
            Assert.False(retry.IsEnabled);
            Assert.Null(hint.Text);
            Assert.False(window.FindControl<StackPanel>("LicenseFeedback")!.IsVisible);
            Assert.Equal(Texts.T("about.licenseHint"), ToolTip.GetTip(licenses));
            Assert.Equal(Texts.T("about.licenseHint"), AutomationProperties.GetHelpText(licenses));
            Assert.False(hint.Classes.Contains("workspace-error"));
            Assert.True(hint.Classes.Contains("workspace-help"));
            Assert.Equal(2, Volatile.Read(ref loadStarts));

            search.Text = string.Empty;
            await BooruTestSupport.WaitAsync(() => licenses.Items.OfType<OfflineLegalCatalog.Entry>()
                .Any(entry => entry.Name.StartsWith(".NET runtime (", StringComparison.Ordinal)),
                "the repaired runtime entry");
            Assert.False(retry.IsVisible);
        }
        finally
        {
            allowRetry.TrySetResult();
            window?.Close();
            if (Directory.Exists(fixture)) Directory.Delete(fixture, recursive: true);
        }
    });

    [Fact]
    public void IncompleteRuntimeNoticeDetailIsTranslatedInEveryBundledLanguage()
    {
        const string key = "about.licenseIncompleteRuntimeRow";
        Texts.SetLanguage("en");
        string? english = Texts.Own(key);
        Assert.False(string.IsNullOrWhiteSpace(english));
        foreach (string language in Texts.BundledPackCodes().Append("de"))
        {
            Texts.SetLanguage(language);
            string? detail = Texts.Own(key);
            Assert.False(string.IsNullOrWhiteSpace(detail), $"Missing {key} in {language}.");
            Assert.NotEqual(english, detail);
            Assert.Contains("THIRD-PARTY-NOTICES.md", detail);
        }
    }

    [Fact]
    public void IncompleteBundledLinuxInventoryOffersRetryAndRecoversInPlace()
    {
        if (!OperatingSystem.IsLinux()) return;
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.SetLanguage("en");
            string root = FindRepository();
            string fixture = Path.Combine(Path.GetTempPath(), "meowchan-about-legal-linux-retry-" + Guid.NewGuid().ToString("N"));
            string inventoryPath = Path.Combine(fixture, "linux-video-runtime-inventory.json");
            Directory.CreateDirectory(fixture);

            int loadStarts = 0;
            TaskCompletionSource retryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource allowRetry = new(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<OfflineLegalCatalog> LoadFixtureAsync()
            {
                int attempt = Interlocked.Increment(ref loadStarts);
                if (attempt == 2)
                {
                    retryStarted.TrySetResult();
                    await allowRetry.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                }
                return await Task.Run(() => OfflineLegalCatalog.Load(fixture));
            }

            using IDisposable platform = BooruReviewTestPlatform.Enter();
            AboutWindow? window = null;
            try
            {
                File.Copy(Path.Combine(root, "THIRD-PARTY-NOTICES.md"), Path.Combine(fixture, "THIRD-PARTY-NOTICES.md"));
                File.Copy(Path.Combine(root, "LICENSE"), Path.Combine(fixture, "LICENSE"));
                File.WriteAllText(Path.Combine(fixture, "linux-video-runtime.json"), "{\"Mode\":\"bundled\"}");
                File.WriteAllText(inventoryPath,
                    "{\"vlc_version\":\"3.0.20\",\"packages\":[{\"package\":\"libvlc5:amd64\",\"version\":\"3.0.20-1\",\"source\":\"vlc\"}]}");
                Directory.CreateDirectory(Path.Combine(fixture, "linux-video-licenses"));
                File.WriteAllText(Path.Combine(fixture, "linux-video-licenses", "libvlc5_amd64.copyright"),
                    "Copyright: VideoLAN\nLicense: LGPL-2.1+\nFull local component notice");

                window = new AboutWindow(null, loadLegal: LoadFixtureAsync);
                window.Show();

                TabControl tabs = window.FindControl<TabControl>("AboutTabs")!;
                TextBox search = window.FindControl<TextBox>("LicenseSearchBox")!;
                TextBlock hint = window.FindControl<TextBlock>("LicenseHintText")!;
                Button retry = window.FindControl<Button>("LicenseRetryButton")!;
                ListBox licenses = window.FindControl<ListBox>("LicenseList")!;

                Assert.False(retry.IsVisible);
                Assert.Equal(0, Volatile.Read(ref loadStarts));

                tabs.SelectedIndex = 2;
                await BooruTestSupport.WaitAsync(() => retry.IsVisible && hint.Classes.Contains("workspace-error"),
                    "the bundled Linux inventory error and retry button");
                Assert.Equal(1, Volatile.Read(ref loadStarts));
                Assert.Equal(Texts.T("action.retry"), retry.Content);
                Assert.Equal(Texts.T("action.retry"), AutomationProperties.GetName(retry));
                Assert.True(retry.IsEnabled);
                Assert.Empty(licenses.Items);
                Assert.Equal(Texts.T("about.licenseReadFailed", "Incomplete Linux package inventory in linux-video-runtime-inventory.json."), hint.Text);

                Texts.SetLanguage("de");
                await BooruTestSupport.WaitAsync(() => Equals(retry.Content, "Wiederholen"),
                    "the German retry button text");
                Assert.Equal("Wiederholen", AutomationProperties.GetName(retry));
                Assert.True(retry.IsVisible);
                Assert.Equal(Texts.T("about.licenseReadFailed", "Das Linux-Paketinventar in linux-video-runtime-inventory.json ist unvollständig."), hint.Text);
                Assert.Equal(1, Volatile.Read(ref loadStarts));

                search.Text = "Full local component notice";
                Dispatcher.UIThread.RunJobs();
                Assert.True(retry.IsVisible);
                Assert.True(hint.Classes.Contains("workspace-error"));

                File.WriteAllText(inventoryPath,
                    "{\"vlc_version\":\"3.0.20\",\"packages\":[{\"package\":\"libvlc5:amd64\",\"version\":\"3.0.20-1\",\"source\":\"vlc\",\"source_version\":\"3.0.20-1\"}]}");

                retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await retryStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, Volatile.Read(ref loadStarts));
                Assert.False(retry.IsVisible);
                Assert.False(retry.IsEnabled);
                Assert.Equal(Texts.T("about.licenseLoading"), hint.Text);
                Assert.False(hint.Classes.Contains("workspace-error"));

                retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, Volatile.Read(ref loadStarts));

                allowRetry.TrySetResult();
                await BooruTestSupport.WaitAsync(() => licenses.Items.OfType<OfflineLegalCatalog.Entry>()
                    .Any(entry => entry.Name == "libvlc5:amd64 (bundled Linux)"), "the reloaded bundled Linux license entry");

                OfflineLegalCatalog.Entry reloaded = Assert.Single(licenses.Items.OfType<OfflineLegalCatalog.Entry>());
                Assert.Equal("libvlc5:amd64 (bundled Linux)", reloaded.Name);
                Assert.Equal("3.0.20-1", reloaded.Version);
                Assert.Contains("vlc 3.0.20-1", reloaded.Source);
                Assert.Equal("Full local component notice", search.Text);
                Assert.False(retry.IsVisible);
                Assert.False(retry.IsEnabled);
                Assert.Null(hint.Text);
                Assert.False(window.FindControl<StackPanel>("LicenseFeedback")!.IsVisible);
                Assert.Equal(Texts.T("about.licenseHint"), ToolTip.GetTip(licenses));
                Assert.Equal(Texts.T("about.licenseHint"), AutomationProperties.GetHelpText(licenses));
                Assert.False(hint.Classes.Contains("workspace-error"));
                Assert.True(hint.Classes.Contains("workspace-help"));
                Assert.Equal(2, Volatile.Read(ref loadStarts));

                search.Text = string.Empty;
                await BooruTestSupport.WaitAsync(() => licenses.Items.OfType<OfflineLegalCatalog.Entry>()
                    .Any(entry => entry.Name == "Linux LibVLC (bundled)"), "the full reloaded license list");
                Assert.False(retry.IsVisible);
            }
            finally
            {
                allowRetry.TrySetResult();
                window?.Close();
                if (Directory.Exists(fixture)) Directory.Delete(fixture, recursive: true);
            }
        });
    }

    [Fact]
    public void IncompleteLinuxInventoryDetailIsTranslatedInEveryBundledLanguage()
    {
        const string key = "about.licenseIncompleteLinuxInventory";
        Texts.SetLanguage("en");
        string? english = Texts.Own(key);
        Assert.False(string.IsNullOrWhiteSpace(english));
        foreach (string language in Texts.BundledPackCodes().Append("de"))
        {
            Texts.SetLanguage(language);
            string? detail = Texts.Own(key);
            Assert.False(string.IsNullOrWhiteSpace(detail), $"Missing {key} in {language}.");
            Assert.NotEqual(english, detail);
            Assert.Contains("linux-video-runtime-inventory.json", detail);
        }
    }

    private static string FindRepository([CallerFilePath] string sourcePath = "")
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", ".."));
        if (!File.Exists(Path.Combine(root, "THIRD-PARTY-NOTICES.md")) || !File.Exists(Path.Combine(root, "LICENSE")))
            throw new DirectoryNotFoundException("Repository notices not found at " + root);
        return root;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://synthetic.invalid/project")]
    public void ErrorWrapperRerendersWithoutTranslatingPlatformDetails(string? link)
    {
        const string details = "unchanged synthetic platform detail ü";
        AboutActionError error = new(link, details);
        foreach (string language in new[] { "en", "de", "es", "fr", "ru", "en" })
        {
            Texts.SetLanguage(language);
            Assert.Equal(link is null ? Texts.T("about.copyFailed", details)
                : Texts.T("about.linkFailed", link, details), error.Render());
            Assert.Contains(details, error.Render());
            Assert.Equal(link, error.Link);
            Assert.Equal(details, error.Details);
        }
    }

    [Fact]
    public void ReplacingLinkErrorWithCopyErrorCannotResurrectThePreviousLink()
    {
        AboutActionError? current = new("https://synthetic.invalid/old", "old link detail");
        current = new(null, "latest copy detail");
        Texts.SetLanguage("fr");
        Assert.Equal(Texts.T("about.copyFailed", "latest copy detail"), current.Render());
        Assert.DoesNotContain("old link detail", current.Render());
        current = null;
        Assert.Equal(string.Empty, current?.Render() ?? string.Empty);
    }

    [Fact]
    public void CopyVersionShowsTimedConfirmationAndUpdatesAcrossLanguageChanges() => BooruComponentDispatcher.Run(async () =>
    {
        RecordingClipboard clipboard = new();
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(clipboard);
        Texts.SetLanguage("en");
        AboutWindow? window = null;
        try
        {
            window = new AboutWindow(null, informationalVersion: "1.2.0");
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Button copy = window.FindControl<Button>("CopyVersionButton")!;
            string expectedVersion = InstallChannelDetector.Current.FormatVersion("1.2.0", showUnspecifiedChannel: false);
            Assert.Same(clipboard, window.Clipboard);
            Assert.Equal("copy", IconButtons.KeyOf(copy));
            Assert.Equal(Texts.T("about.copyVersion"), copy.Content);

            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => clipboard.Writes.Count == 1 && IconButtons.KeyOf(copy) == "check",
                "copy version confirmation");
            Assert.Equal(expectedVersion, Assert.Single(clipboard.Writes));
            Assert.Equal(Texts.T("archive.columns.workDone"), copy.Content);

            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            DispatcherTimer timer = Assert.IsType<DispatcherTimer>(typeof(AboutWindow)
                .GetField("_copyFeedbackTimer", privateInstance)!.GetValue(window));
            Assert.True(timer.IsEnabled);
            Assert.Equal(TimeSpan.FromSeconds(2), timer.Interval);

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Equals(copy.Content, "Fertig"),
                "localized copy version confirmation");
            Assert.Equal("check", IconButtons.KeyOf(copy));

            typeof(AboutWindow).GetMethod("OnCopyFeedbackTimerTick", privateInstance)!
                .Invoke(window, new object?[] { timer, EventArgs.Empty });
            Assert.False(timer.IsEnabled);
            Assert.Equal("copy", IconButtons.KeyOf(copy));
            Assert.Equal(Texts.T("about.copyVersion"), copy.Content);

            // Re-trigger and ensure closing stops the active feedback timer.
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => clipboard.Writes.Count == 2 && timer.IsEnabled,
                "second copy version confirmation");
            window.Close();
            window = null;
            Assert.False(timer.IsEnabled);
        }
        finally { window?.Close(); }
    });

    [Fact]
    public void ExternalLinksUpdateControlsAndLicensesTabExposeTooltipsAndConsistentMargins() => BooruComponentDispatcher.Run(async () =>
    {
        string profile = Path.Combine(Path.GetTempPath(), "meowchan-about-tooltips-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        string rid = UpdateServiceOptions.CurrentRuntimeIdentifier();
        (string channel, string suffix) = rid.StartsWith("win-", StringComparison.Ordinal)
            ? (InstallChannel.WindowsPortableZip, ".zip")
            : rid.StartsWith("osx-", StringComparison.Ordinal)
                ? (InstallChannel.MacOsApp, ".dmg")
                : (InstallChannel.LinuxSystemVlc, "-system-vlc.tar.gz");
        string assetName = $"MeowChan-9.8.7-{rid}{suffix}";
        const string releaseUrl = "https://github.com/grassmann-it/MeowChan/releases/tag/v9.8.7";
        string downloadUrl = $"https://github.com/grassmann-it/MeowChan/releases/download/v9.8.7/{assetName}";
        string? disabled = null;

        try
        {
            using StaticUpdateHandler handler = new(releaseUrl, assetName, downloadUrl);
            using HttpClient client = new(handler);
            Config config = new() { AutomaticUpdateChecks = false };
            await using UpdateSession updates = new(profile, config, client, disableEnvironment: () => disabled,
                currentVersion: SemanticVersion.Parse("1.0.0"), channel: channel);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage("en");
            List<string> opened = [];
            AboutWindow? window = null;
            try
            {
                window = new AboutWindow(updates, openBrowser: uri => { opened.Add(uri); return Task.CompletedTask; });
                window.Show();
                Dispatcher.UIThread.RunJobs();

                Assert.True(Avalonia.Application.Current!.TryGetResource("Workspace.Inset.DialogBody", window.ActualThemeVariant, out object? bodyInset));
                Border bodyFrame = window.FindControl<Border>("DialogFrameBodyFrame")!;
                Assert.Equal(Assert.IsType<Thickness>(bodyInset), bodyFrame.Padding);
                ScrollViewer licenseScroll = Assert.IsType<ScrollViewer>(window.FindControl<TabItem>("LicensesTab")!.Content);
                DockPanel licenseBody = Assert.IsType<DockPanel>(licenseScroll.Content);
                Assert.Equal(default, licenseBody.Margin);
                Grid licensesGrid = Assert.Single(licenseBody.Children.OfType<Grid>(), child => child.Name == "LicenseLayout");
                Assert.Equal(default, licensesGrid.Margin);

                string[] linkNames =
                [
                    "ProjectLink", "UserGuideLink", "AuthorLink", "DonationLink",
                    "ContributeLink", "ReportIssueLink", "TranslationLink",
                    "YChanLink", "GChanLink", "PhotoCreditLink", "PhotoCreditFlickrLink"
                ];
                foreach (string name in linkNames)
                {
                    Button link = window.FindControl<Button>(name)!;
                    string expectedUri = Assert.IsType<string>(link.Tag);
                    Assert.False(string.IsNullOrWhiteSpace(expectedUri));
                    string? shortcut = name is "ProjectLink" or "AuthorLink" or "DonationLink"
                        ? CommandCatalog.ShortcutTooltipDisplay("about.open-link") : null;
                    string expectedTip = shortcut == null ? expectedUri : expectedUri + " · " + shortcut;
                    Assert.Equal(expectedTip, ToolTip.GetTip(link));
                    Assert.Equal(expectedTip, AutomationProperties.GetHelpText(link));
                }
                Button guide = window.FindControl<Button>("UserGuideLink")!;
                string englishGuide = HelpGuide.Address;
                guide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(englishGuide, Assert.Single(opened));

                await updates.CheckAsync();
                Button releaseButton = window.FindControl<Button>("UpdateReleaseButton")!;
                Button downloadButton = window.FindControl<Button>("UpdateDownloadButton")!;
                Button checkButton = window.FindControl<Button>("CheckUpdatesButton")!;
                await BooruTestSupport.WaitAsync(() => Equals(ToolTip.GetTip(releaseButton), releaseUrl),
                    "release link tooltip");
                Assert.Equal(downloadUrl, updates.View.Update!.DownloadUri.AbsoluteUri);
                string downloadTip = Texts.T("updates.browserOnly") + Environment.NewLine + downloadUrl;
                Assert.Equal(downloadTip, ToolTip.GetTip(downloadButton));
                Assert.Equal(downloadTip, AutomationProperties.GetHelpText(downloadButton));
                Assert.True(ToolTip.GetShowOnDisabled(checkButton));
                Assert.True(checkButton.IsEnabled);

                disabled = "1";
                await updates.ConfigureAsync(config);
                await BooruTestSupport.WaitAsync(() => !checkButton.IsEnabled, "environment-disabled update button");
                Assert.True(ToolTip.GetShowOnDisabled(checkButton));
                string disabledTip = UpdatePresentation.Status(updates.View) + Environment.NewLine + Texts.T("updates.privacy");
                Assert.Equal(disabledTip, ToolTip.GetTip(checkButton));
                TextBlock statusText = window.FindControl<TextBlock>("UpdateStatusText")!;
                Assert.DoesNotContain(UpdatePresentation.EnvironmentDisableAssignment, statusText.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.Equal(UpdatePresentation.EnvironmentDisableAssignment, ToolTip.GetTip(statusText));
                Assert.Equal(UpdatePresentation.EnvironmentDisableAssignment, AutomationProperties.GetHelpText(statusText));

                Texts.SetLanguage("de");
                string localizedDisabledTip = Texts.T("updates.disabled") + Environment.NewLine + Texts.T("updates.privacy");
                string germanGuide = englishGuide + "#erste-schritte-mit-120";
                await BooruTestSupport.WaitAsync(() => Equals(guide.Content, Texts.T("help.userGuide"))
                    && Equals(guide.Tag, germanGuide), "localized About links");
                Assert.Equal(localizedDisabledTip, ToolTip.GetTip(checkButton));
                Assert.Equal(localizedDisabledTip, AutomationProperties.GetHelpText(checkButton));
                Assert.DoesNotContain(UpdatePresentation.EnvironmentDisableAssignment, statusText.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.Equal(UpdatePresentation.EnvironmentDisableAssignment, ToolTip.GetTip(statusText));
                Assert.Equal(Texts.T("help.userGuide"), AutomationProperties.GetName(guide));
                Assert.Equal(germanGuide, ToolTip.GetTip(guide));
                Assert.Equal(germanGuide, AutomationProperties.GetHelpText(guide));
                guide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal([englishGuide, germanGuide], opened);
            }
            finally { window?.Close(); }
        }
        finally
        {
            if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
        }
    });

    private sealed class RecordingClipboard : IClipboard
    {
        internal List<string> Writes { get; } = [];

        public async Task SetDataAsync(IAsyncDataTransfer? dataTransfer)
        {
            using IAsyncDataTransfer transfer = dataTransfer!;
            string value = (await transfer.TryGetValueAsync(DataFormat.Text))!;
            Writes.Add(value);
        }

        public Task<IAsyncDataTransfer?> TryGetDataAsync() => throw new InvalidOperationException("Unexpected read.");
        public Task<IAsyncDataTransfer?> TryGetInProcessDataAsync() => throw new InvalidOperationException("Unexpected read.");
        public Task ClearAsync() => throw new InvalidOperationException("Unexpected clear.");
        public Task FlushAsync() => throw new InvalidOperationException("Unexpected flush.");
    }

    private sealed class StaticUpdateHandler(string releaseUrl, string assetName, string downloadUrl) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = JsonSerializer.Serialize(new
            {
                tag_name = "v9.8.7",
                html_url = releaseUrl,
                draft = false,
                prerelease = false,
                assets = new[] { new { name = assetName, browser_download_url = downloadUrl } }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
