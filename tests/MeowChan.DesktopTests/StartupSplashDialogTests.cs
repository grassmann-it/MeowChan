using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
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
    public void StartupSplashShowsWordmarkLargeMascotVersionTaglineHintAndClickOnlySupportLink() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            List<string> opened = [];
            ProfileCopyWindow window = new("MeowChan", modal: false,
                openLink: url => { opened.Add(url); return Task.CompletedTask; },
                random: new Random(42), today: new DateOnly(2026, 12, 8), version: "1.2.0",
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
                Assert.Equal(Texts.T("shell.version", "1.2.0"), version.Text);

                TrimTipTextBlock tagline = SidePanelDesignTests.ById<TrimTipTextBlock>(window, "SplashTagline");
                TrimTipTextBlock hint = SidePanelDesignTests.ById<TrimTipTextBlock>(window, "SplashHint");
                Assert.True(tagline.IsVisible && !string.IsNullOrWhiteSpace(tagline.Text));
                Assert.True(hint.IsVisible && !string.IsNullOrWhiteSpace(hint.Text));
                Assert.Contains(StartupSplashPresentation.HintKeys, key => Texts.T(key) == hint.Text);

                Button cancel = SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel");
                Button support = SidePanelDesignTests.ById<Button>(window, "SplashSupportLink");
                await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Cancel to keep initial focus");
                Assert.False(support.IsFocused);
                Assert.Equal(Texts.T("startup.splash.support"), support.Content);
                Assert.Equal(AboutWindow.DonationUrl, support.Tag);
                Assert.Empty(opened);

                support.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => opened.Count == 1, "support link click to open donation URL");
                Assert.Equal([AboutWindow.DonationUrl], opened);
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
                random: new Random(7), today: new DateOnly(2026, 6, 15), version: "1.2.0",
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
    public void AllTwelveLanguagesTranslateStartupSplashTextsAndRefreshLive() =>
        BooruComponentDispatcher.Run(() =>
        {
            string[] codes = Texts.Languages.Select(language => language.Code).ToArray();
            Assert.Equal(12, codes.Length);

            string[] keys =
            [
                "profile.startup.loadingSettings",
                "profile.startup.preparingSession",
                "startup.splash.support",
                .. StartupSplashPresentation.HintKeys
            ];

            foreach (string code in codes)
            {
                Texts.SetLanguage(code);
                Assert.Empty(Texts.Warnings);
                foreach (string key in keys)
                {
                    string value = Texts.T(key);
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                    Assert.NotEqual(key, value);
                    Assert.DoesNotContain("{0}", value);
                    if (code != "en")
                        Assert.NotEqual(BuiltInCatalog.English[key], value);
                }
            }

            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ProfileCopyWindow window = new("MeowChan", modal: false, openLink: null,
                random: new Random(11), today: new DateOnly(2026, 6, 15), version: "1.2.0");
            try
            {
                window.Show();
                TextBlock status = SidePanelDesignTests.ById<TextBlock>(window, "ProfileCopyStatus");
                TextBlock version = SidePanelDesignTests.ById<TextBlock>(window, "SplashVersion");
                Button support = SidePanelDesignTests.ById<Button>(window, "SplashSupportLink");
                Button cancel = SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel");
                TrimTipTextBlock hint = SidePanelDesignTests.ById<TrimTipTextBlock>(window, "SplashHint");

                Texts.SetLanguage("de");
                Assert.Equal(Texts.T("profile.state.checking"), status.Text);
                Assert.Equal(Texts.T("shell.version", "1.2.0"), version.Text);
                Assert.Equal("Entwicklung unterstützen", support.Content);
                Assert.Equal(Texts.T("action.cancel"), cancel.Content);
                Assert.Contains(StartupSplashPresentation.HintKeys, key => Texts.T(key) == hint.Text);

                Texts.SetLanguage("ja");
                Assert.Equal(Texts.T("profile.state.checking"), status.Text);
                Assert.Equal(Texts.T("shell.version", "1.2.0"), version.Text);
                Assert.Equal(Texts.T("startup.splash.support"), support.Content);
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
    public void ModalCopyStaysCompactAndDonationUrlMatchesAboutWindow() =>
        BooruComponentDispatcher.Run(() =>
        {
            string aboutXaml = File.ReadAllText(Source("Desktop/Views/About/AboutWindow.axaml"));
            Assert.Contains($"Tag=\"{AboutWindow.DonationUrl}\"", aboutXaml);

            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ProfileCopyWindow modal = new("Restore profile", modal: true);
            try
            {
                modal.Show();
                modal.UpdateLayout();
                Assert.False(modal.ShowInTaskbar);
                Assert.Equal(SizeToContent.Height, modal.SizeToContent);
                Assert.NotNull(SidePanelDesignTests.ById<Button>(modal, "ProfileCopyCancel"));
                Assert.Empty(modal.GetVisualDescendants().OfType<Button>()
                    .Where(button => AutomationProperties.GetAutomationId(button) == "SplashSupportLink"));
            }
            finally { modal.Close(); }
        });

    private static IEnumerable<Image> VisibleSplashImages(ProfileCopyWindow window) =>
        window.GetVisualDescendants().OfType<Image>().Where(image => image.IsEffectivelyVisible && image.Source != null);

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
