using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;
using SkiaSharp;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class ThemeFontCollectionTests(ITestOutputHelper output)
{
    [Fact(Skip = "1.2.2 r328 A-Schrift: the Skia backend renders both variable weight outlines at the default instance.")]
    public void VariableFontPreviewsReleaseTheNativeWeightInstancesAndKeepTheActiveFont() =>
        CheckVariablePreviews(checkInk: true);

    [Fact]
    public void VariableFontPreviewsKeepShapedAdvancesAndReleaseBothHandles() =>
        CheckVariablePreviews(checkInk: false);

    private void CheckVariablePreviews(bool checkInk) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            const string asset = "fonts/ThemeFixtureVariable.ttf";
            const string manifest = """
                {"format":"meowchan-theme","version":2,"tokens":1,"base":"Dark",
                 "meta":{"id":"fixture.variable","name":"Variable","version":"1.0.0","license":"CC0-1.0"},
                 "type":{"ui":{"source":"bundled","family":"Theme Fixture Variable",
                               "asset":"pack:fonts/ThemeFixtureVariable.ttf","license":"CC0-1.0"}}}
                """;
            ThemePack pack = await ThemeFontValidatorTests.ReadPack(ThemePackArchiveTests.Zip(manifest, zip =>
            {
                using Stream target = zip.CreateEntry(asset).Open();
                target.Write(VariableFixture());
            }));
            var active = Open(pack, preview: false);
            try
            {
                Typeface activeTypeface = Resolve(active, FontWeight.SemiBold, out GlyphTypeface activeStrong);
                SKTypeface activeNative = NativeFace(activeStrong);
                Assert.NotEqual(IntPtr.Zero, activeNative.Handle);
                using Process process = Process.GetCurrentProcess();
                using var canvas = new RenderTargetBitmap(new PixelSize(160, 40));
                for (int cycle = 0; cycle <= 20; cycle++)
                {
                    var preview = Open(pack, preview: true);
                    SKTypeface regularNative, strongNative;
                    Typeface strong;
                    try
                    {
                        Typeface regularTypeface = Resolve(preview, FontWeight.Normal, out GlyphTypeface regular);
                        strong = Resolve(preview, FontWeight.SemiBold, out GlyphTypeface strongFace);
                        Assert.True(regular.VariationAxes.Any(axis => axis.MinimumValue == 400 && axis.MaximumValue == 700));
                        Assert.NotSame(regular, strongFace);
                        regularNative = NativeFace(regular);
                        strongNative = NativeFace(strongFace);
                        Assert.NotEqual(IntPtr.Zero, regularNative.Handle);
                        Assert.NotEqual(IntPtr.Zero, strongNative.Handle);
                        using var normalText = new TextLayout("H", regularTypeface, 100, Brushes.Black);
                        using var strongText = new TextLayout("H", strong, 100, Brushes.Black);
                        ShapedTextRun normalRun = Assert.Single(normalText.TextLines.Single().TextRuns.OfType<ShapedTextRun>());
                        ShapedTextRun strongRun = Assert.Single(strongText.TextLines.Single().TextRuns.OfType<ShapedTextRun>());
                        Assert.Same(regular, normalRun.GlyphRun.GlyphTypeface);
                        Assert.Same(strongFace, strongRun.GlyphRun.GlyphTypeface);
                        // The fixture uses 500 and 580 design units at wght 400 and 600, respectively.
                        Assert.Equal(50d, normalRun.Size.Width, precision: 2);
                        Assert.Equal(58d, strongRun.Size.Width, precision: 2);
                        if (checkInk)
                        {
                            Rect normalInk = normalRun.GlyphRun.InkBounds;
                            Rect strongInk = strongRun.GlyphRun.InkBounds;
                            using var normalFont = new SKFont(regularNative, 100);
                            using var strongFont = new SKFont(strongNative, 100);
                            using var normalPath = normalFont.GetGlyphPath(normalFont.GetGlyph('H'));
                            using var strongPath = strongFont.GetGlyphPath(strongFont.GetGlyph('H'));
                            Assert.NotNull(normalPath);
                            Assert.NotNull(strongPath);
                            Assert.True(strongInk.Width > normalInk.Width && strongPath.Bounds.Width > normalPath.Bounds.Width,
                                $"Variable font preview {cycle}: Skia family {regularNative.FamilyName}/{strongNative.FamilyName}, " +
                                $"native weights {regularNative.FontWeight}/{strongNative.FontWeight}, " +
                                $"advances {normalRun.Size.Width}/{strongRun.Size.Width}, ink bounds {normalInk}/{strongInk}, " +
                                $"native outlines {normalPath.Bounds}/{strongPath.Bounds}.");
                        }
                        using var text = new TextLayout("Theme0123", strong, 15, Brushes.Black);
                        using DrawingContext drawing = canvas.CreateDrawingContext();
                        text.Draw(drawing, default);
                    }
                    finally { preview.Close(); }

                    Assert.False(FontManager.Current.TryGetGlyphTypeface(strong, out _));
                    Assert.Equal(IntPtr.Zero, regularNative.Handle);
                    Assert.Equal(IntPtr.Zero, strongNative.Handle);
                    Assert.True(FontManager.Current.TryGetGlyphTypeface(activeTypeface, out GlyphTypeface? stillActive));
                    Assert.Same(activeStrong, stillActive);
                    Assert.NotEqual(IntPtr.Zero, activeNative.Handle);
                    if (cycle % 5 == 0)
                    {
                        process.Refresh();
                        output.WriteLine($"variable-preview cycle={cycle} rssBytes={process.WorkingSet64} skiaFontCacheBytes={SKGraphics.GetFontCacheUsed()}");
                    }
                }
            }
            finally { active.Close(); }

            static Typeface Resolve(ThemeFontCollection collection, FontWeight weight, out GlyphTypeface face)
            {
                var typeface = new Typeface(new FontFamily(collection.Head(ThemeTokenTheme.Dark, FontSlot.Ui)!), weight: weight);
                Assert.True(FontManager.Current.TryGetGlyphTypeface(typeface, out GlyphTypeface? resolved));
                face = Assert.IsType<GlyphTypeface>(resolved);
                return typeface;
            }

            static SKTypeface NativeFace(GlyphTypeface face)
            {
                var typeface = face.PlatformTypeface;
                PropertyInfo property = typeface.GetType().GetProperty("SKTypeface",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                return Assert.IsType<SKTypeface>(property.GetValue(typeface));
            }
        });

    // Synthetic font containing only a space and a rectangular glyph, with a 400–700 weight axis.
    private static byte[] VariableFixture([CallerFilePath] string source = "") =>
        File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(source)!, "../Fixtures/theming/ThemeFixtureVariable.ttf"));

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
                Assert.Contains(active.Head(ThemeTokenTheme.Dark, FontSlot.Mono)!,
                    FontResource(host, ReaderFonts.MonoFamilyResource).Key!.Source.OriginalString);
            }
            finally { active.Close(); }
        });

    [Fact]
    public void CorruptInstalledFaceFallsBackByRoleAndRejectsAnIncomingPreview() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemePack original = await ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip());
            byte[] corruptFont = [1, 2, 3];
            ThemeFileException rejected = await Assert.ThrowsAsync<ThemeFileException>(
                () => ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip(regular: corruptFont)));
            Assert.Equal(ThemeTokenDiagnosticCode.FontFormat, rejected.Diagnostic!.Code);
            var damaged = new Dictionary<string, byte[]>(original.Files) { [ThemeFontValidatorTests.Regular] = corruptFont };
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

            ThemeFileException incomplete = await Assert.ThrowsAsync<ThemeFileException>(
                () => ThemeFontValidatorTests.ReadPack(ThemeFontValidatorTests.Zip(includeRegular: false)));
            Assert.Equal(ThemeFileError.Invalid, incomplete.Reason);

            var preview = ThemeFontCollection.Open(document, ThemePackageLimits.Default,
                (name, _) => name == ThemeFontValidatorTests.Regular ? null : original.Files.GetValueOrDefault(name), preview: true);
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
                    Assert.True(FontManager.Current.TryGetGlyphTypeface(previewHead, out GlyphTypeface? previewFace));
                    var renderedText = new TextLayout("Theme0123", new Typeface(card.Text.FontFamily), card.Text.FontSize, Brushes.Black);
                    TextLine line = Assert.Single(renderedText.TextLines);
                    Assert.Same(previewFace, Assert.Single(line.TextRuns.OfType<ShapedTextRun>()).GlyphRun.GlyphTypeface);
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
