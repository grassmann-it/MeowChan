using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;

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
            Assert.Equal(Texts.T("about.licenseHint"), hint.Text);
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
                Assert.Equal(Texts.T("about.licenseHint"), hint.Text);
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
}
