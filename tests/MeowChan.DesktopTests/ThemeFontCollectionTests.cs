using MeowChan.Desktop;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class ThemeFontCollectionTests
{
    [Fact]
    public void TwentyDetachedPreviewsReleaseEveryRoleAndKeepTheActiveFaces() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemePack pack = await ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip());
            var active = Open(pack, preview: false);
            try
            {
                ThemeTokenDocument document = pack.Theme.Document!;
                var resources = new ResourceDictionary();
                var host = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark),
                    ThemePaletteTests.Base(ThemeTokenTheme.Light));
                Assert.True(host.TryApplyConfiguration(document, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
                    SystemDesignSignals.None, out _, active));
                FontFamily composite = FontResource(host, ReaderFonts.UiFamilyResource);
                Assert.Contains(active.Head(ThemeTokenTheme.Dark, FontSlot.Ui)!, composite.Key!.Source.OriginalString);
                Assert.Contains("Inter", composite.FamilyNames);
                Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(composite), out GlyphTypeface? installed));
                Assert.Equal(FontWeight.Normal, installed!.Weight);
                Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(composite, weight: FontWeight.SemiBold),
                    out GlyphTypeface? strong));
                Assert.Equal(FontWeight.Bold, strong!.Weight);

                ResourceDictionary? published = host.Generated;
                for (int i = 0; i < 20; i++)
                {
                    var preview = Open(pack, preview: true);
                    Typeface[] trialFaces = Enum.GetValues<FontSlot>().Select(slot =>
                        new Typeface(new FontFamily(preview.Head(ThemeTokenTheme.Dark, slot)!.Split(',')[0]))).ToArray();
                    try
                    {
                        Assert.All(trialFaces, face => Assert.True(FontManager.Current.TryGetGlyphTypeface(face, out _)));
                        Assert.Contains(preview.Diagnostics("ja"), issue => issue.Code == ThemeTokenDiagnosticCode.FontCoverage);
                        Assert.DoesNotContain(preview.Diagnostics("en"), issue => issue.Code == ThemeTokenDiagnosticCode.FontCoverage);
                    }
                    finally { preview.Close(); }
                    Assert.All(trialFaces, face => Assert.False(FontManager.Current.TryGetGlyphTypeface(face, out _)));
                    Assert.Same(published, host.Generated);
                    Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(composite), out GlyphTypeface? stillInstalled));
                    Assert.Same(installed, stillInstalled);
                }

                var personal = new PersonalDesignOverrides(UiFontFamily: "Personal Sans");
                Assert.True(host.TryApplyConfiguration(document, ThemeColorOverrides.Empty, personal, SystemDesignSignals.None, out _, active));
                Assert.Equal("Personal Sans", FontResource(host, ReaderFonts.UiFamilyResource).Name);
                Assert.Contains(active.Head(ThemeTokenTheme.Dark, FontSlot.Reading)!,
                    FontResource(host, ReaderFonts.ReadingFamilyResource).Key!.Source.OriginalString);
            }
            finally { active.Close(); }
        });

    [Fact]
    public void CorruptInstalledFaceFallsBackByRoleAndRejectsAnIncomingPreview() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemePack original = await ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip());
            var damaged = new Dictionary<string, byte[]>(original.Files) { [ThemeFontValidatorTests.Regular] = [1, 2, 3] };
            ThemeTokenDocument document = original.Theme.Document!;
            Assert.Equal(ThemeTokenDiagnosticCode.FontFormat, Assert.Throws<ThemeFileException>(() =>
                ThemeFontCollection.Open(document, ThemePackageLimits.Default, (name, _) => damaged.GetValueOrDefault(name), preview: true))
                .Diagnostic!.Code);

            var installed = ThemeFontCollection.Open(document, ThemePackageLimits.Default,
                (name, _) => damaged.GetValueOrDefault(name), preview: false);
            try
            {
                TypographyTokens resolved = ThemeTokenResolver.Resolve(document, ThemeTokenTheme.Dark, fonts: installed).Tokens!.Typography;
                Assert.NotNull(resolved.UiFamilyHead); // The UI's other licensed face remains available.
                Assert.Null(resolved.ReadingFamilyHead);
                Assert.Null(resolved.MonoFamilyHead);
                Assert.Contains(installed.Diagnostics("en"), issue => issue.TokenPath == "type.ui" && issue.Code == ThemeTokenDiagnosticCode.FontFormat);
            }
            finally { installed.Close(); }

            ThemePack missing = await ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip(includeRegular: false));
            var preview = Open(missing, preview: true);
            try
            {
                Assert.Null(preview.Head(ThemeTokenTheme.Dark, FontSlot.Reading));
                Assert.Contains(preview.Diagnostics("en"), issue => issue.TokenPath == "type.reading" && issue.Code == ThemeTokenDiagnosticCode.FontMissing);
            }
            finally { preview.Close(); }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PackageReviewScopesFontsToTheCardUntilApplyAndRetiresThemOnSwitch(bool apply) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            Application app = Application.Current!;
            var host = typeof(ThemeRuntime).GetField("s_host", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? previousHost = host.GetValue(null);
            var requestedVariant = app.RequestedThemeVariant;
            host.SetValue(null, null);
            try
            {
                ThemeRuntime.Install(app);
                Config config = new() { Theme = ThemePreference.Light, DownloadPath = Path.Combine(profile.Path, "media") };
                config.SaveConfig(profile.Path);
                using SettingsEditor editor = new(config);
                Window owner = new() { Content = editor, Width = 1200, Height = 820 };
                owner.Show();
                try
                {
                    ThemePack pack = await ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip());
                    Task review = editor.ReviewImportedThemeAsync(owner, pack.Theme with { Pack = pack });
                    ThemeColorsDialog dialog = Assert.IsType<ThemeColorsDialog>(editor.ThemeColorsWindow);
                    dialog.UpdateLayout();
                    ThemeColorPreviewCard card = Assert.Single(dialog.GetVisualDescendants().OfType<ThemeColorPreviewCard>());
                    string compositeSource = card.Text.FontFamily.Key!.Source.OriginalString;
                    string compositeScheme = FontManager.CompositeFontScheme + ":";
                    Assert.StartsWith(compositeScheme + "fonts:theme-trial-", compositeSource);
                    var previewHead = new Typeface(new FontFamily(compositeSource[compositeScheme.Length..].Split(',')[0]));
                    Assert.True(FontManager.Current.TryGetGlyphTypeface(previewHead, out _));
                    Assert.Equal(requestedVariant, app.RequestedThemeVariant);
                    Assert.False(Directory.Exists(Path.Combine(profile.Path, "distribution")));
                    if (apply) await dialog.ApplyNowAsync();
                    else dialog.Close();
                    await review.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.False(FontManager.Current.TryGetGlyphTypeface(previewHead, out _));

                    if (apply)
                    {
                        string installed = ThemeRuntime.CurrentTokens(ThemeTokenTheme.Dark)!.Typography.UiFamilyHead!;
                        var activeHead = new Typeface(new FontFamily(installed.Split(',')[0]));
                        Assert.StartsWith("fonts:theme-", installed);
                        Assert.NotEqual(previewHead, activeHead);
                        Assert.True(FontManager.Current.TryGetGlyphTypeface(activeHead, out _));
                        Assert.NotNull(Config.LoadConfig(profile.Path).ActiveUserTheme);
                        config.Theme = ThemePreference.Light;
                        Assert.True(ThemeRuntime.TryApplyConfiguration(config, out _));
                        Assert.False(FontManager.Current.TryGetGlyphTypeface(activeHead, out _));
                    }
                    else
                    {
                        Assert.Null(config.ActiveUserTheme);
                        Assert.False(Directory.Exists(Path.Combine(profile.Path, "distribution")));
                    }
                }
                finally
                {
                    editor.ThemeColorsWindow?.CloseWithOwner();
                    owner.Close();
                }
            }
            finally
            {
                (host.GetValue(null) as ThemeRuntimeHost)?.InstalledFonts?.Close();
                host.SetValue(null, previousHost);
                app.RequestedThemeVariant = requestedVariant;
            }
        });

    private static ThemeFontCollection Open(ThemePack pack, bool preview) =>
        ThemeFontCollection.Open(pack.Theme.Document!, ThemePackageLimits.Default, (name, _) => pack.Files.GetValueOrDefault(name), preview);

    private static FontFamily FontResource(ThemeRuntimeHost host, string key)
    {
        Assert.True(host.Generated!.TryGetResource(key, ThemeVariant.Dark, out object? value));
        return Assert.IsType<FontFamily>(value);
    }
}
