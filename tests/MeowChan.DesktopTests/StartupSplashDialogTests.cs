using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class StartupSplashDialogTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public StartupSplashDialogTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        MascotStore.Unbind();
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void StartupSplashShowsTaglineBesideMascotChangelogHighlightsAndClickOnlyLinks() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            List<string> opened = [];
            ProfileCopyWindow window = new("MeowChan", modal: false,
                openLink: url => { opened.Add(url); return Task.CompletedTask; },
                random: new Random(42), today: new DateOnly(2026, 12, 8), version: "1.2.2",
                mascotMode: Config.MascotModeBuiltin);
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.Equal(ProfileCopyWindow.SplashWidth, window.Width);
                Assert.Equal(ProfileCopyWindow.SplashHeight, window.Height);
                Assert.False(window.CanResize);
                Assert.False(window.CanMaximize);
                Assert.True(window.ShowInTaskbar);
                Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
                Assert.Single(window.GetVisualDescendants().OfType<WindowChromeBar>());

                Image mascot = Assert.Single(VisibleSplashImages(window));
                Assert.Equal("SplashMascot", AutomationProperties.GetAutomationId(mascot));
                Assert.True(mascot.Width >= 72 && mascot.Height >= 72);
                Assert.IsType<Bitmap>(mascot.Source);

                TextBlock wordmark = SidePanelDesignTests.ById<TextBlock>(window, "SplashAppName");
                Assert.True(wordmark.IsEffectivelyVisible);
                Assert.Equal("MeowChan", string.Concat(wordmark.Inlines!.OfType<Run>().Select(run => run.Text)));
                Assert.Equal("MeowChan", AutomationProperties.GetName(wordmark));
                Assert.Equal(1, AutomationProperties.GetHeadingLevel(wordmark));

                TextBlock version = SidePanelDesignTests.ById<TextBlock>(window, "SplashVersion");
                Assert.Equal(Texts.T("shell.version", "1.2.2"), version.Text);

                TextBlock tagline = SidePanelDesignTests.ById<TextBlock>(window, "SplashTagline");
                Assert.True(tagline.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(tagline.Text));
                Rect mascotBounds = BoundsIn(mascot, window);
                Rect wordmarkBounds = BoundsIn(wordmark, window);
                Rect versionBounds = BoundsIn(version, window);
                Rect taglineBounds = BoundsIn(tagline, window);
                Assert.True(taglineBounds.Left >= mascotBounds.Right);
                Assert.True(taglineBounds.Top < mascotBounds.Bottom);
                Assert.Equal(wordmarkBounds.Left, taglineBounds.Left);
                Assert.True(versionBounds.Left >= wordmarkBounds.Right);
                Assert.True(taglineBounds.Top >= Math.Max(wordmarkBounds.Bottom, versionBounds.Bottom));

                StackPanel highlights = SidePanelDesignTests.ById<StackPanel>(window, "SplashReleaseHighlights");
                await BooruTestSupport.WaitAsync(() => highlights.IsEffectivelyVisible, "bundled release highlights to appear");
                TextBlock[] highlightTexts = highlights.Children.Cast<TextBlock>().ToArray();
                Assert.Equal(5, highlightTexts.Length);
                Assert.Equal("New in 1.2.2", highlightTexts[0].Text);
                string?[] changelogTitles = AboutReleaseNotes.ReadBundled("1.2.2")!
                    .SelectMany(section => section.Entries).Select(entry => entry.Title).ToArray();
                string[] titles = highlightTexts.Skip(1).Select(text =>
                {
                    Assert.StartsWith("• ", text.Text);
                    return text.Text![2..];
                }).ToArray();
                Assert.Equal(
                    ["F for fullscreen, M and U for favorites", "X and C change the video speed", "Sidebars open on wide pages", "Fixes for gallery, favorites and settings"],
                    titles);
                Assert.Equal(titles, changelogTitles.Where(title => title != null && titles.Contains(title)));

                Button cancel = SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel");
                Button support = SidePanelDesignTests.ById<Button>(window, "SplashSupportLink");
                Button reportBug = SidePanelDesignTests.ById<Button>(window, "SplashReportBugLink");
                await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Cancel to keep initial focus");
                Assert.False(support.IsFocused);
                Assert.False(reportBug.IsFocused);
                Assert.True(support.IsEffectivelyVisible && reportBug.IsEffectivelyVisible);
                window.UpdateLayout();
                Assert.True(BoundsIn(support, window).Right <= BoundsIn(reportBug, window).Left);
                Assert.InRange(Math.Abs(BoundsIn(support, window).Center.Y - BoundsIn(reportBug, window).Center.Y), 0, 1);
                Assert.Equal("Support development", support.Content);
                Assert.Equal("Report a bug", reportBug.Content);
                Assert.Equal(AboutWindow.DonationUrl, support.Tag);
                Assert.Equal(AboutWindow.ReportIssueUrl, reportBug.Tag);
                Assert.Empty(opened);

                support.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => opened.Count == 1, "support link click to open the PayPal URL");
                Assert.Equal([AboutWindow.DonationUrl], opened);
                reportBug.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => opened.Count == 2, "bug report link click to open the About issue URL");
                Assert.Equal([AboutWindow.DonationUrl, AboutWindow.ReportIssueUrl], opened);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("SplashSupportLink", AboutWindow.DonationUrl)]
    [InlineData("SplashReportBugLink", AboutWindow.ReportIssueUrl)]
    public void SplashLinkReceivesPointerClicksThroughStartupAndShellHandoff(string linkId, string target) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            List<string> opened = [];
            ProfileCopyWindow window = new("MeowChan", modal: false,
                openLink: url => { opened.Add(url); return Task.CompletedTask; },
                random: new Random(42), today: new DateOnly(2026, 12, 8), mascotMode: Config.MascotModeBuiltin);
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Button link = SidePanelDesignTests.ById<Button>(window, linkId);
                StackPanel highlights = SidePanelDesignTests.ById<StackPanel>(window, "SplashReleaseHighlights");

                AssertLinkClick();
                await BooruTestSupport.WaitAsync(() => highlights.IsEffectivelyVisible, "bundled release highlights to appear");
                window.SetCopyTitle("MeowChan", Texts.T("profile.backup.startupStatus"));
                AssertLinkClick();
                window.SetStartupPhase("profile.startup.loadingSettings");
                AssertLinkClick();
                window.SetStartupPhase("profile.startup.preparingSession", 0.5);
                AssertLinkClick();
                window.BeginShellHandoff();
                Assert.False(SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel").IsEnabled);
                AssertLinkClick();
                window.SetStartupPhase("profile.startup.rendering");
                AssertLinkClick();

                void AssertLinkClick()
                {
                    int previousAttempts = opened.Count;
                    ClickSplashLink(window, link);
                    Assert.Equal(previousAttempts + 1, opened.Count);
                    Assert.Equal(target, opened[^1]);
                }
            }
            finally { window.FinishStartup(); }
        });

    [Theory]
    [InlineData("SplashSupportLink", AboutWindow.DonationUrl)]
    [InlineData("SplashReportBugLink", AboutWindow.ReportIssueUrl)]
    public void SplashLinkFailureShowsALocalizedLiveErrorAndAllowsRetry(string linkId, string target) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            List<string> attempts = [];
            ProfileCopyWindow window = new("MeowChan", modal: false, openLink: url =>
            {
                attempts.Add(url);
                return attempts.Count == 1
                    ? Task.FromException(new InvalidOperationException("Launcher failed in the system shell."))
                    : Task.CompletedTask;
            });
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Button link = SidePanelDesignTests.ById<Button>(window, linkId);
                TextBlock error = SidePanelDesignTests.ById<TextBlock>(window, "SplashLinkError");
                Assert.False(error.IsEffectivelyVisible);
                Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(error));

                Texts.SetLanguage("de");
                ClickSplashLink(window, link);
                await BooruTestSupport.WaitAsync(() => error.IsEffectivelyVisible, "the failed browser launch message");
                Assert.Equal(Texts.T("reader.link.failed"), error.Text);
                Assert.Equal([target], attempts);

                Texts.SetLanguage("en");
                Assert.Equal(Texts.T("reader.link.failed"), error.Text);
                ClickSplashLink(window, link);
                Assert.Equal([target, target], attempts);
                Assert.False(error.IsEffectivelyVisible);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplashShowsOnlySimbaInLightAndOnlyMilaInDarkAndKeepsWordmarkWhenMascotIsHidden(bool initiallyDark) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Application app = Application.Current!;
            app.RequestedThemeVariant = initiallyDark ? ThemeVariant.Dark : ThemeVariant.Light;
            Bitmap simba = ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light);
            Bitmap mila = ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark);
            Assert.NotSame(simba, mila);
            ProfileCopyWindow window = new("MeowChan", modal: false, openLink: null,
                random: new Random(7), today: new DateOnly(2026, 6, 15), version: "1.2.2",
                mascotMode: Config.MascotModeBuiltin);
            try
            {
                window.Show();
                window.UpdateLayout();
                TextBlock wordmark = SidePanelDesignTests.ById<TextBlock>(window, "SplashAppName");
                Image mascot = SidePanelDesignTests.ById<Image>(window, "SplashMascot");
                Assert.True(wordmark.IsEffectivelyVisible);
                Assert.Same(mascot, Assert.Single(VisibleSplashImages(window)));
                Assert.Same(initiallyDark ? mila : simba, mascot.Source);

                app.RequestedThemeVariant = initiallyDark ? ThemeVariant.Light : ThemeVariant.Dark;
                Assert.Same(initiallyDark ? simba : mila, Assert.Single(VisibleSplashImages(window)).Source);

                window.SetMascotMode(Config.MascotModeHidden);
                Assert.Empty(VisibleSplashImages(window));
                app.RequestedThemeVariant = initiallyDark ? ThemeVariant.Dark : ThemeVariant.Light;
                Assert.True(wordmark.IsEffectivelyVisible);
                Assert.False(mascot.IsEffectivelyVisible);
                Assert.Null(mascot.Source);
                Assert.Empty(VisibleSplashImages(window));

                window.SetMascotMode(Config.MascotModeBuiltin);
                Assert.True(wordmark.IsEffectivelyVisible);
                Assert.Same(initiallyDark ? mila : simba, Assert.Single(VisibleSplashImages(window)).Source);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SplashUsesExactlyOneMascotWithOrWithoutACustomPackage() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            MascotStore.Bind(profile.Path, Config.MascotModeCustom);
            ProfileCopyWindow window = new("MeowChan", modal: false, openLink: null, mascotMode: Config.MascotModeCustom)
            {
                RequestedThemeVariant = ThemeVariant.Light
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                Bitmap simba = ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light);
                Image mascot = Assert.Single(VisibleSplashImages(window));
                Assert.Same(simba, mascot.Source);

                byte[] png = MascotStoreTests.Png(32, 32, new SkiaSharp.SKColor(40, 90, 160, 255));
                await MascotStore.ImportAsync(MascotSlot.Light, _ => Task.FromResult<Stream>(new MemoryStream(png)),
                    png.Length, Config.MascotFileLimitKiBDefault, Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None);
                Bitmap custom = Assert.IsType<Bitmap>(MascotStore.TryBitmap(MascotSlot.Light));
                await BooruTestSupport.WaitAsync(() => ReferenceEquals(custom, mascot.Source), "custom mascot to reach the splash");
                Assert.Same(custom, Assert.Single(VisibleSplashImages(window)).Source);

                window.SetMascotMode(Config.MascotModeBuiltin);
                Assert.Same(simba, Assert.Single(VisibleSplashImages(window)).Source);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void StartupProgressReportsRealPhasesDeterminateAndIndeterminateWithPoliteLiveRegion() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            DesktopStartup startup = new();
            ProfileCopyWindow window = new("MeowChan");
            try
            {
                window.Show();
                TextBlock status = SidePanelDesignTests.ById<TextBlock>(window, "ProfileCopyStatus");
                ProgressBar bar = Assert.Single(window.GetVisualDescendants().OfType<ProgressBar>());

                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
                Assert.Same(status, AutomationProperties.GetLabeledBy(bar));
                Assert.True(bar.IsIndeterminate);

                using (window.ObserveStartup(startup))
                {
                    startup.ReportPhase("profile.startup.loadingSettings", 0.4);
                    await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("profile.startup.loadingSettings"),
                        "loadingSettings phase to propagate");
                    Assert.False(bar.IsIndeterminate);
                    Assert.Equal(0d, bar.Minimum);
                    Assert.Equal(1d, bar.Maximum);
                    Assert.Equal(0.4, bar.Value, precision: 4);

                    startup.ReportPhase("profile.startup.preparingSession");
                    await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("profile.startup.preparingSession"),
                        "preparingSession phase to propagate");
                    Assert.True(bar.IsIndeterminate);
                }

                window.BeginShellHandoff();
                Assert.Equal(Texts.T("profile.startup.building"), status.Text);
                Assert.True(bar.IsIndeterminate);
                Assert.False(SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel").IsEnabled);

                window.SetStartupPhase("profile.startup.rendering");
                Assert.Equal(Texts.T("profile.startup.rendering"), status.Text);
                Assert.True(bar.IsIndeterminate);

                window.FinishStartup();
                Assert.False(window.IsVisible);
            }
            finally { if (window.IsVisible) window.Close(); }
        });

    [Fact]
    public void ReadStartupAppearanceReadsThemeAccentLanguageAndMascotWithoutModifyingFiles()
    {
        using TempDirectory profile = new();
        string settingsPath = Path.Combine(profile.Path, "settings.json");
        string content = """
            {
              "Language": "de",
              "Theme": "Light",
              "FollowSystemAccent": true,
              "MascotMode": "Hidden",
              "ThemeOverrides": {
                "Light": { "Workspace.Accent": "#803B06" },
                "Dark": { "Workspace.Accent": "#FF69B4" }
              }
            }
            """;
        File.WriteAllText(settingsPath, content);
        byte[] before = File.ReadAllBytes(settingsPath);

        StartupAppearance appearance = Config.ReadStartupAppearance(profile.Path);
        Assert.Equal("de", appearance.Language);
        Assert.Equal(ThemePreference.Light, appearance.Theme);
        Assert.True(appearance.FollowSystemAccent);
        Assert.Equal(Config.MascotModeHidden, appearance.MascotMode);
        Assert.Equal("#803B06", appearance.ThemeOverrides.Light["Workspace.Accent"]);
        Assert.Equal("#FF69B4", appearance.ThemeOverrides.Dark["Workspace.Accent"]);
        Assert.Equal(before, File.ReadAllBytes(settingsPath));

        File.WriteAllText(settingsPath, "{");
        Assert.Equal(StartupAppearance.Empty, Config.ReadStartupAppearance(profile.Path));

        File.WriteAllText(settingsPath, "{\"Theme\":\"User:11111111111111111111111111111111\",\"Language\":\"fr\"}");
        StartupAppearance userTheme = Config.ReadStartupAppearance(profile.Path);
        Assert.Equal("fr", userTheme.Language);
        Assert.Null(userTheme.Theme);
    }

    [Fact]
    public void AllTwelveLanguagesTranslateStartupSplashTextsAndWrapTaglinesInPlace() =>
        BooruComponentDispatcher.Run(async () =>
        {
            string[] codes = Texts.Languages.Select(language => language.Code).ToArray();
            Assert.Equal(12, codes.Length);

            string[] keys =
            [
                "profile.startup.loadingSettings",
                "profile.startup.preparingSession",
                "reader.link.failed",
                "about.donate",
                .. StartupSplashCatalog.Entries.Select(entry => entry.Key)
            ];

            using IDisposable platform = BooruReviewTestPlatform.Enter();
            DateOnly today = new(2026, 6, 15);
            const int randomSeed = 11;
            string taglineId = StartupSplashPresentation.PickTagline(TaglineCatalog.Available(), today, new Random(randomSeed))!.Id;
            ProfileCopyWindow window = new("MeowChan", modal: false, openLink: null,
                random: new Random(randomSeed), today: today, version: "1.2.2", mascotMode: Config.MascotModeBuiltin);
            try
            {
                window.Show();
                TextBlock status = SidePanelDesignTests.ById<TextBlock>(window, "ProfileCopyStatus");
                TextBlock version = SidePanelDesignTests.ById<TextBlock>(window, "SplashVersion");
                TextBlock tagline = SidePanelDesignTests.ById<TextBlock>(window, "SplashTagline");
                Image mascot = SidePanelDesignTests.ById<Image>(window, "SplashMascot");
                Button support = SidePanelDesignTests.ById<Button>(window, "SplashSupportLink");
                Button reportBug = SidePanelDesignTests.ById<Button>(window, "SplashReportBugLink");
                Button cancel = SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel");
                StackPanel highlights = SidePanelDesignTests.ById<StackPanel>(window, "SplashReleaseHighlights");
                await BooruTestSupport.WaitAsync(() => highlights.IsEffectivelyVisible, "bundled release highlights to appear");

                foreach (string code in codes)
                {
                    Texts.SetLanguage(code);
                    window.UpdateLayout();
                    Assert.Empty(Texts.Warnings);
                    foreach (string key in keys)
                    {
                        string value = Assert.IsType<string>(Texts.Own(key));
                        Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                        Assert.NotEqual(key, value);
                        if (key == "startup.splash.whatsNew")
                            Assert.Contains("1.2.2", Texts.T(key, "1.2.2"));
                        else
                            Assert.DoesNotContain("{0}", value);
                        if (code != "en")
                            Assert.NotEqual(BuiltInCatalog.English[key], value);
                    }

                    Assert.Equal(Texts.T("profile.state.checking"), status.Text);
                    Assert.Equal(Texts.T("shell.version", "1.2.2"), version.Text);
                    Assert.Equal(Texts.T("startup.splash.support"), support.Content);
                    Assert.Equal(Texts.T("about.donate"), support.Content);
                    Assert.Equal(Texts.T("startup.splash.reportBug"), reportBug.Content);
                    Assert.Equal(Texts.T("action.cancel"), cancel.Content);
                    Assert.Equal(TaglineCatalog.Available().Single(entry => entry.Id == taglineId).Text, tagline.Text);
                    Assert.True(BoundsIn(tagline, window).Left >= BoundsIn(mascot, window).Right);
                    Assert.True(tagline.TextLayout.Width <= tagline.Bounds.Width + 1);
                    Assert.True(tagline.TextLayout.Height <= tagline.Bounds.Height + 1);
                    Assert.DoesNotContain(tagline.TextLayout.TextLines, line => line.HasCollapsed);
                    Assert.Equal(
                        [Texts.T("startup.splash.whatsNew", "1.2.2"), .. StartupSplashCatalog.Highlights.Select(entry => "• " + Texts.T(entry.Key))],
                        highlights.Children.Cast<TextBlock>().Select(text => text.Text));
                }

                tagline.Text = string.Join(" ", Enumerable.Repeat("WWWWWWWWW", 12));
                window.UpdateLayout();
                Assert.Equal(TextWrapping.Wrap, tagline.TextWrapping);
                Assert.Equal(TextTrimming.None, tagline.TextTrimming);
                Assert.True(tagline.TextLayout.TextLines.Count > 1);
                Assert.DoesNotContain(tagline.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(tagline.TextLayout.Width <= tagline.Bounds.Width + 1);
                Assert.True(tagline.TextLayout.Height <= tagline.Bounds.Height + 1);
                Assert.True(BoundsIn(tagline, window).Left >= BoundsIn(mascot, window).Right);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TaglineSelectionRespectsSeasonsAndPreservesIdAcrossLanguageChanges()
    {
        TaglineEntry regular = new("cats", new Version(1, 0, 0), TaglineTone.Playful, "now with 100% more cats");
        TaglineEntry winter = new("snowed", new Version(1, 1, 2), TaglineTone.Playful, "snowed in",
            TaglineCategory.Seasonal, new TaglineSeason((12, 1), (1, 6)));

        TaglineEntry? summerPick = StartupSplashPresentation.PickTagline([regular, winter], new DateOnly(2026, 7, 1), new Random(0));
        Assert.Equal("cats", summerPick?.Id);

        TaglineEntry? preserved = StartupSplashPresentation.PickTagline([regular, winter], new DateOnly(2026, 7, 1), new Random(0), preferredId: "cats");
        Assert.Equal("cats", preserved?.Id);

        Assert.Null(StartupSplashPresentation.NormalizeProgress(null));
        Assert.Null(StartupSplashPresentation.NormalizeProgress(double.NaN));
        Assert.Null(StartupSplashPresentation.NormalizeProgress(double.PositiveInfinity));
        Assert.Equal(0d, StartupSplashPresentation.NormalizeProgress(-0.5));
        Assert.Equal(1d, StartupSplashPresentation.NormalizeProgress(1.5));
        Assert.Equal(0.5, StartupSplashPresentation.NormalizeProgress(0.5));
    }

    [Fact]
    public void ModalCopyStaysCompactAndSplashLinksMatchAboutWindow() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            AboutWindow about = new();
            try
            {
                about.Show();
                Button support = about.FindControl<Button>("DonationLink")!;
                Assert.Equal("Support development", support.Content);
                Assert.Equal(AboutWindow.DonationUrl, support.Tag);
                Assert.Equal(AboutWindow.ReportIssueUrl, about.FindControl<Button>("ReportIssueLink")!.Tag);
            }
            finally { about.Close(); }

            ProfileCopyWindow modal = new("Restore profile", modal: true);
            try
            {
                modal.Show();
                modal.UpdateLayout();
                Assert.False(modal.ShowInTaskbar);
                Assert.Equal(SizeToContent.Height, modal.SizeToContent);
                Assert.NotNull(SidePanelDesignTests.ById<Button>(modal, "ProfileCopyCancel"));
                Assert.Empty(modal.GetVisualDescendants().OfType<Button>()
                    .Where(button => AutomationProperties.GetAutomationId(button) is "SplashSupportLink" or "SplashReportBugLink"));
            }
            finally { modal.Close(); }
        });

    private static void ClickSplashLink(ProfileCopyWindow window, Button link)
    {
        ContextGestures.Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        BooruComponentDispatcher.DrainJobs();
        Point point = BoundsIn(link, window).Center;
        Assert.True(new Rect(window.ClientSize).Contains(point));
        Assert.Contains(link, Assert.IsAssignableFrom<Visual>(window.InputHitTest(point)).GetSelfAndVisualAncestors());
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static IEnumerable<Image> VisibleSplashImages(ProfileCopyWindow window) =>
        window.GetVisualDescendants().OfType<Image>().Where(image => image.IsEffectivelyVisible && image.Source != null);

    private static Rect BoundsIn(Control control, Window window) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
}
