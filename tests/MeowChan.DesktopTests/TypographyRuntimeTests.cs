using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class TypographyRuntimeTests
{
    [Fact]
    public void OpenWindowFollowsTheResolvedRolesAndFontFamilyAcrossVariantChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeTokenDocument document = ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes("""
            {"format":"meowchan-theme","version":2,"tokens":1,"meta":{"id":"example.type","name":"Typography","version":"1.0.0"},
             "variants":{"Dark":{"type":{"ui":{"source":"family","family":"DejaVu Sans","scale":1.3}}},"Light":{"type":{"ui":{"scale":0.9}}}}}
            """)).Document!;
        Assert.NotNull(document);
        var label = new TextBlock
        {
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Body"),
            [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.LineHeight.Body"),
            [!TextBlock.FontFamilyProperty] = new DynamicResourceExtension(ReaderFonts.UiFamilyResource)
        };
        var window = new Window { Width = 260, Height = 140, Content = label, RequestedThemeVariant = ThemeVariant.Light };
        var host = new ThemeRuntimeHost(window.Resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        try
        {
            window.Show();
            Apply(document, new Config());
            Check(11.7, 16.2, "Inter");
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Apply(document, new Config { UiTextPercent = 150 });
            Check(19.5, 27, "DejaVu Sans");
            Apply(document, new Config { UiTextPercent = 150, PersonalAppearance = new() { UiFontFamily = "Liberation Sans" } });
            Check(19.5, 27, "Liberation Sans");
            Apply(null, new Config());
            Check(13, 18, "Inter");
        }
        finally { window.Close(); }

        void Apply(ThemeTokenDocument? theme, Config config)
        {
            Assert.True(host.TryApplyConfiguration(theme, ThemeColorOverrides.Empty, config.PersonalDesignTokens, SystemDesignSignals.None, out _));
            Assert.Single(window.Resources.MergedDictionaries);
            Dispatcher.UIThread.RunJobs();
        }

        void Check(double size, double line, string family)
        {
            var tokens = host.CurrentTokens(ThemeRuntime.Base(window.ActualThemeVariant))!;
            Assert.Equal(size, tokens.Typography.Body.SizeDip);
            Assert.Equal(size, label.FontSize);
            Assert.Equal(line, label.LineHeight);
            Assert.Equal(family, label.FontFamily.Name);
            Assert.Contains("Inter", label.FontFamily.FamilyNames);
            Assert.Contains(ReaderFonts.FamilyName(ReaderFonts.PreferredScript(null)), label.FontFamily.FamilyNames);
            Assert.Equal(40d, tokens.Layout.BandTitleBar);
            Assert.Equal(0d, tokens.Shape.OuterDip);
        }
    });

    [Fact]
    public void ReaderLineHeightFollowsTheInheritedPreferenceWithoutChangingDocumentOrUiFontSize() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var body = new ReaderBodyTextBlock { FontSize = 15, Text = "Reading text" };
        var parent = new Border { Child = body };
        var window = new Window { Width = 260, Height = 140, Content = parent };
        try
        {
            window.Show();
            Assert.Equal(22, body.LineHeight);
            parent.SetValue(ReaderBodyTextBlock.LineHeightPercentProperty, 185);
            Assert.Equal(28, body.LineHeight);
            body.FontSize = 24;
            Assert.Equal(44, body.LineHeight);
            parent.SetValue(ReaderBodyTextBlock.LineHeightPercentProperty, 10);
            Assert.Equal(28, body.LineHeight);
            Assert.Equal("Reading text", body.PlainText);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ReaderPresetAndDipPreferenceSurviveRoundTripAndAnUnrelatedSettingsMerge()
    {
        Config config = JsonSerializer.Deserialize("""{"ReadingFontSize":"Large"}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(18, config.EffectiveReaderFontDip);
        Assert.True(ReaderFontSizeSteps.DipField.TryCreateChange("24", out Action<Config> custom));
        custom(config);
        config.PersonalAppearance = config.PersonalAppearance with { ReaderLineHeightPercent = 185 };
        Config draft = config.Clone();
        Config saved = JsonSerializer.Deserialize(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Assert.Equal(24, saved.EffectiveReaderFontDip);
        Assert.Equal(185, saved.EffectiveReaderLineHeightPercent);
        Assert.True(ReaderFontSizeSteps.Field.TryCreateChange("Normal", out Action<Config> preset));
        preset(saved);
        saved.CopySettingsFieldsFrom(draft);
        Assert.Null(saved.PersonalAppearance.ReaderFontDip);
        Assert.Equal(15, saved.EffectiveReaderFontDip);
        Assert.Equal(185, saved.EffectiveReaderLineHeightPercent);
    }

    [Fact]
    public void EveryDesktopTypographyBindingFollowsLiveResources()
    {
        var frozen = new Regex(@"\{StaticResource Workspace\.(Text\.|LineHeight\.|Type\.)|(?:\bLineHeight=|Property=""LineHeight""\s+Value=)""\d");
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Root(), "Desktop"), "*.axaml", SearchOption.AllDirectories))
            Assert.False(frozen.IsMatch(File.ReadAllText(file)), file);
    }

    private static string Root([CallerFilePath] string source = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));
}
