using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-11: personal shape, density, font and reader choices live in the profile, above the theme, and survive a theme switch.
[Collection("Avalonia global state")]
public sealed class PersonalAppearanceTests
{
    private const string Envelope = """
        {"format":"meowchan-theme","version":2,"tokens":1,"base":"Dark",
         "meta":{"id":"example.test","name":"Test","version":"1.0.0"},CONTENT}
        """;

    private static ThemeTokenDocument Theme(string content) =>
        ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(Envelope.Replace("CONTENT", content, StringComparison.Ordinal))).Document!;

    private static ResolvedDesignTokens Dark(ThemeTokenDocument theme, PersonalDesignOverrides personal) =>
        ThemeResolver.Resolve(theme, ThemePaletteTests.Base, personal).Dark!.Tokens;

    private static readonly string Square = "\"shape\":{\"scale\":0},\"density\":{\"preset\":\"compact\"}";
    private static readonly string Round = "\"shape\":{\"scale\":1.5},\"density\":{\"scale\":1.25}";

    [Fact]
    public void ASwitchFromThemeAToThemeBKeepsThePersonalChoiceAndOnlyTheRestFollowsTheTheme()
    {
        ThemeTokenDocument a = Theme(Square), b = Theme(Round);
        Assert.NotEqual(Dark(a, PersonalDesignOverrides.Empty).Shape.Scale, Dark(b, PersonalDesignOverrides.Empty).Shape.Scale);

        Config config = new() { PersonalAppearance = new PersonalAppearance { ShapePercent = 70, DensityPercent = 90 } };
        ResolvedDesignTokens onA = Dark(a, config.PersonalDesignTokens), onB = Dark(b, config.PersonalDesignTokens);
        Assert.Equal(0.7, onA.Shape.Scale);
        Assert.Equal(onA.Shape, onB.Shape);
        Assert.Equal(0.9, onA.Layout.DensityScale);
        Assert.Equal(onA.Layout.DensityScale, onB.Layout.DensityScale);
        Assert.Equal(new PersonalAppearance { ShapePercent = 70, DensityPercent = 90 }, config.PersonalAppearance); // untouched by resolving
    }

    [Fact]
    public void AnExplicitHundredPercentStillWinsOverAThemeButNoChoiceLetsTheThemeDecide()
    {
        ThemeTokenDocument square = Theme(Square);
        Assert.Equal(0, Dark(square, new Config().PersonalDesignTokens).Shape.Scale);
        Assert.Equal(1, Dark(square, new Config { PersonalAppearance = new PersonalAppearance { ShapePercent = 100 } }.PersonalDesignTokens).Shape.Scale);
        Assert.Equal(0, Dark(square, new Config { PersonalAppearance = new PersonalAppearance { ShapePercent = 0 } }.PersonalDesignTokens).Shape.Scale);
    }

    [Fact]
    public void TheOuterWindowStaysSquareWhateverTheShapeChoice()
    {
        Config config = new() { PersonalAppearance = new PersonalAppearance { ShapePercent = 150 } };
        Assert.Equal(1.5, Dark(Theme(Square), config.PersonalDesignTokens).Shape.Scale);
        Assert.Equal(0d, DesignTokenContract.OuterWindowCornerRadiusDip);
    }

    [Fact]
    public void ResetActsPerAreaAndLeavesTheOthers()
    {
        PersonalAppearance all = new()
        {
            ShapePercent = 50, DensityPercent = 110, UiFontFamily = "Inter", ReadingFontFamily = "Noto Serif", MonoFontFamily = "Cascadia Mono",
            ReaderFontDip = 20, ReaderLineHeightPercent = 160,
        };
        foreach (PersonalAppearanceArea area in Enum.GetValues<PersonalAppearanceArea>())
        {
            Assert.True(all.Has(area));
            PersonalAppearance reset = all.Reset(area);
            Assert.False(reset.Has(area));
            foreach (PersonalAppearanceArea other in Enum.GetValues<PersonalAppearanceArea>().Where(other => other != area))
                Assert.True(reset.Has(other), $"{area} reset must keep {other}");
        }
        Assert.True(all.Reset(PersonalAppearanceArea.Shape).Reset(PersonalAppearanceArea.Density).Reset(PersonalAppearanceArea.Font)
            .Reset(PersonalAppearanceArea.Reader).IsDefault);
    }

    [Fact]
    public void ResettingTheDensityAndReaderAreasAlsoTakesTheLegacySettingsAlong()
    {
        Config config = new()
        {
            CompactDensity = true, ReadingFontSize = "Large", ReaderColorScheme = "Photon",
            PersonalAppearance = new PersonalAppearance { DensityPercent = 120, ReaderFontDip = 22, ShapePercent = 40 },
        };
        config.ResetPersonalAppearance(PersonalAppearanceArea.Density);
        Assert.False(config.CompactDensity);
        Assert.Null(config.PersonalAppearance.DensityPercent);
        Assert.Equal("Large", config.ReadingFontSize); // the reader area is not touched by a density reset
        config.ResetPersonalAppearance(PersonalAppearanceArea.Reader);
        Assert.Equal("Normal", config.ReadingFontSize);
        Assert.Equal(ReaderPalette.AppTheme, config.ReaderColorScheme);
        Assert.Null(config.PersonalAppearance.ReaderFontDip);
        Assert.Equal(40, config.PersonalAppearance.ShapePercent);
    }

    [Theory]
    [InlineData("Small", null, 13)]
    [InlineData("Normal", null, 15)]
    [InlineData("Large", null, 18)]
    [InlineData("Normal", 11, 11)]
    [InlineData("Small", 24, 24)]
    public void TheLegacyReadingFontSizeMigratesToTheSameDipAndAPersonalSizeReplacesIt(string legacy, int? personal, double expected)
    {
        Config config = new() { ReadingFontSize = legacy, PersonalAppearance = new PersonalAppearance { ReaderFontDip = personal } };
        Assert.Equal(expected, config.EffectiveReaderFontDip);
        Assert.Equal(legacy, config.ReadingFontSize); // the legacy value is never rewritten: downgrade-safe
    }

    [Fact]
    public void TheLegacyCompactFlagKeepsMeaningAndAPersonalDensityScaleOutranksIt()
    {
        Assert.Equal(DensityPreset.Compact, new Config { CompactDensity = true }.PersonalDesignTokens.DensityPreset);
        Assert.Null(new Config().PersonalDesignTokens.DensityPreset);
        PersonalDesignOverrides both = new Config { CompactDensity = true, PersonalAppearance = new PersonalAppearance { DensityPercent = 110 } }.PersonalDesignTokens;
        Assert.Equal(DensityPreset.Compact, both.DensityPreset);
        Assert.Equal(1.1, both.DensityScale);
    }

    [Fact]
    public void ValuesAreClampedAndUnusableFontNamesDropped()
    {
        PersonalAppearance clamped = new PersonalAppearance
        {
            ShapePercent = 999, DensityPercent = 1, ReaderFontDip = 2, ReaderLineHeightPercent = 500,
            UiFontFamily = "  Inter  ", ReadingFontFamily = new string('x', PersonalAppearance.FontFamilyMaxLength + 1), MonoFontFamily = "a\nb",
        }.Normalize();
        Assert.Equal(PersonalAppearance.ShapePercentMaximum, clamped.ShapePercent);
        Assert.Equal(PersonalAppearance.DensityPercentMinimum, clamped.DensityPercent);
        Assert.Equal(PersonalAppearance.ReaderFontDipMinimum, clamped.ReaderFontDip);
        Assert.Equal(PersonalAppearance.ReaderLineHeightPercentMaximum, clamped.ReaderLineHeightPercent);
        Assert.Equal("Inter", clamped.UiFontFamily);
        Assert.Null(clamped.ReadingFontFamily);
        Assert.Null(clamped.MonoFontFamily);
        Assert.Same(PersonalAppearance.Default, new Config { PersonalAppearance = null! }.PersonalAppearance);
    }

    [Fact]
    public void ChoicesSurviveCloneCopySaveLoadAndTheSettingsExport()
    {
        PersonalAppearance choice = new() { ShapePercent = 0, DensityPercent = 85, UiFontFamily = "Inter", ReaderFontDip = 17, ReaderLineHeightPercent = 150 };
        Config source = new() { PersonalAppearance = choice };
        Assert.Equal(choice, source.Clone().PersonalAppearance);
        Config copied = new();
        copied.CopySettingsFieldsFrom(source);
        Assert.Equal(choice, copied.PersonalAppearance);
        Assert.Equal(choice, SettingsTransfer.CreatePortableSnapshot(source).PersonalAppearance);
        Assert.Equal(choice, JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(source, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!.PersonalAppearance);
        Config imported = JsonSerializer.Deserialize(SettingsTransfer.Export(source, "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal(choice, imported.PersonalAppearance);
    }

    [Fact]
    public void AnOldProfileWithoutTheFieldLoadsUnchangedAndAFreshOneWritesOnlyChosenValues()
    {
        Config old = JsonSerializer.Deserialize("""{"CompactDensity":true,"ReadingFontSize":"Large"}""", ConfigJsonContext.Default.Config)!;
        Assert.True(old.PersonalAppearance.IsDefault);
        Assert.True(old.CompactDensity);
        Assert.Equal("Large", old.ReadingFontSize);
        Assert.Equal(18, old.EffectiveReaderFontDip);
        JsonObject written = JsonSerializer.SerializeToNode(new Config { PersonalAppearance = new PersonalAppearance { ShapePercent = 0 } },
            ConfigJsonContext.Default.Config)!.AsObject();
        Assert.Equal("{\"ShapePercent\":0}", written[nameof(Config.PersonalAppearance)]!.ToJsonString());
        Assert.Equal("{}", JsonSerializer.SerializeToNode(new Config(), ConfigJsonContext.Default.Config)![nameof(Config.PersonalAppearance)]!.ToJsonString());
        Config damaged = JsonSerializer.Deserialize("""{"PersonalAppearance":{"ShapePercent":9999,"UiFontFamily":""}}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(PersonalAppearance.ShapePercentMaximum, damaged.PersonalAppearance.ShapePercent);
        Assert.Null(damaged.PersonalAppearance.UiFontFamily);
    }

    [Fact]
    public void TheConfiguratorDraftHoldsPersonalChoicesApartFromColoursAndResetsPerArea()
    {
        PersonalAppearance saved = new() { ShapePercent = 60, ReaderFontDip = 18 };
        ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base, appearance: saved);
        Assert.False(model.IsDirty);
        Assert.Equal(saved, model.Appearance);

        Assert.True(model.SetAppearance(saved with { DensityPercent = 95 }));
        Assert.False(model.SetAppearance(saved with { DensityPercent = 95 }));
        Assert.True(model.IsDirty);
        Assert.True(model.AppearanceIsDirty);
        Assert.Equal(0.95, model.PersonalOverrides().DensityScale);
        Assert.False(model.ResetAll()); // colours were already empty: resetting them leaves the personal choices alone
        Assert.Equal(95, model.Appearance.DensityPercent);

        Assert.True(model.ResetAppearance(PersonalAppearanceArea.Density));
        Assert.False(model.IsDirty);
        Assert.True(model.ResetAppearance(PersonalAppearanceArea.Shape));
        Assert.Null(model.PersonalOverrides().ShapeScale);
        Assert.Equal(saved.ReaderFontDip, model.Appearance.ReaderFontDip);
        model.MarkSaved(ThemeColorOverrides.Empty);
        Assert.False(model.IsDirty);
    }

    [Fact]
    public void WithAppearanceAndResolverPropagateAllThreeFontFamiliesAndReaderTypographyAcrossThemes()
    {
        ThemeTokenDocument themeA = Theme("""
            "shape":{"scale":0},"density":{"preset":"compact"},
            "type":{
              "ui":{"source":"family","family":"IBM Plex Sans"},
              "reading":{"source":"family","family":"Georgia"},
              "mono":{"source":"family","family":"Fira Code"}
            }
            """);
        ThemeTokenDocument themeB = Theme("""
            "shape":{"scale":1.5},"density":{"scale":1.25},
            "type":{
              "ui":{"source":"family","family":"Cantarell"},
              "reading":{"source":"family","family":"Merriweather"},
              "mono":{"source":"family","family":"JetBrains Mono"}
            }
            """);

        // Without personal overrides the theme's own families decide and switch between A and B.
        ResolvedDesignTokens themeAOnly = Dark(themeA, PersonalDesignOverrides.Empty);
        ResolvedDesignTokens themeBOnly = Dark(themeB, PersonalDesignOverrides.Empty);
        Assert.Equal(("IBM Plex Sans", "Georgia", "Fira Code"),
            (themeAOnly.Typography.UiFontFamily, themeAOnly.Typography.ReadingFontFamily, themeAOnly.Typography.MonoFontFamily));
        Assert.Equal(("Cantarell", "Merriweather", "JetBrains Mono"),
            (themeBOnly.Typography.UiFontFamily, themeBOnly.Typography.ReadingFontFamily, themeBOnly.Typography.MonoFontFamily));
        Assert.Equal(15d, themeAOnly.Typography.ReaderFontDip);
        Assert.Equal(PersonalAppearance.DefaultReaderLineHeightFactor, themeAOnly.Typography.ReaderLineHeightScale);

        Config config = new()
        {
            PersonalAppearance = new PersonalAppearance
            {
                ShapePercent = 70, DensityPercent = 90,
                UiFontFamily = "Fira Sans", ReadingFontFamily = "Noto Serif", MonoFontFamily = "Cascadia Mono",
                ReaderFontDip = 20, ReaderLineHeightPercent = 170,
            }
        };

        PersonalDesignOverrides overrides = config.PersonalDesignTokens;
        Assert.Equal((0.7, 0.9, "Fira Sans", "Noto Serif", "Cascadia Mono", 20d, 1.7),
            (overrides.ShapeScale, overrides.DensityScale, overrides.UiFontFamily, overrides.ReadingFontFamily,
             overrides.MonoFontFamily, overrides.ReaderFontDip, overrides.ReaderLineHeightScale));

        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        Assert.True(host.TryApplyConfiguration(themeA, ThemeColorOverrides.Empty, config.PersonalDesignTokens, SystemDesignSignals.None, out _));
        ResolvedDesignTokens onA = host.CurrentTokens(ThemeTokenTheme.Dark)!;
        Assert.True(host.TryApplyConfiguration(themeB, ThemeColorOverrides.Empty, config.PersonalDesignTokens, SystemDesignSignals.None, out _));
        ResolvedDesignTokens onB = host.CurrentTokens(ThemeTokenTheme.Dark)!;

        Assert.Equal(("Fira Sans", "Noto Serif", "Cascadia Mono", 20d, 1.7),
            (onA.Typography.UiFontFamily, onA.Typography.ReadingFontFamily, onA.Typography.MonoFontFamily,
             onA.Typography.ReaderFontDip, onA.Typography.ReaderLineHeightScale));
        Assert.Equal((onA.Typography.UiFontFamily, onA.Typography.ReadingFontFamily, onA.Typography.MonoFontFamily,
             onA.Typography.ReaderFontDip, onA.Typography.ReaderLineHeightScale),
            (onB.Typography.UiFontFamily, onB.Typography.ReadingFontFamily, onB.Typography.MonoFontFamily,
             onB.Typography.ReaderFontDip, onB.Typography.ReaderLineHeightScale));

        ResourceDictionary publishedDark = Assert.IsType<ResourceDictionary>(host.Generated!.ThemeDictionaries[ThemeVariant.Dark]);
        Assert.Equal("Fira Sans", Assert.IsType<FontFamily>(publishedDark[ReaderFonts.UiFamilyResource]).FamilyNames.PrimaryFamilyName);
        Assert.Equal("Noto Serif", Assert.IsType<FontFamily>(publishedDark[ReaderFonts.ReadingFamilyResource]).FamilyNames.PrimaryFamilyName);
        Assert.Equal("Cascadia Mono", Assert.IsType<FontFamily>(publishedDark[ReaderFonts.MonoFamilyResource]).FamilyNames.PrimaryFamilyName);

        // Resetting only the Font area restores Theme B's families while shape, density and reader stay personal.
        config.ResetPersonalAppearance(PersonalAppearanceArea.Font);
        Assert.True(host.TryApplyConfiguration(themeB, ThemeColorOverrides.Empty, config.PersonalDesignTokens, SystemDesignSignals.None, out _));
        ResolvedDesignTokens afterFontReset = host.CurrentTokens(ThemeTokenTheme.Dark)!;
        Assert.Equal(("Cantarell", "Merriweather", "JetBrains Mono"),
            (afterFontReset.Typography.UiFontFamily, afterFontReset.Typography.ReadingFontFamily, afterFontReset.Typography.MonoFontFamily));
        Assert.Equal((0.7, 0.9, 20d, 1.7),
            (afterFontReset.Shape.Scale, afterFontReset.Layout.DensityScale,
             afterFontReset.Typography.ReaderFontDip, afterFontReset.Typography.ReaderLineHeightScale));
    }

    [Fact]
    public void ReaderFontsPublishesAllThreePersonalFamiliesWithFallbackChainsAndRejectsInjectedSyntax()
    {
        PersonalAppearance injected = new PersonalAppearance
        {
            UiFontFamily = "Inter, Evil", ReadingFontFamily = "avares://fake#Font", MonoFontFamily = "path/font"
        }.Normalize();
        Assert.Null(injected.UiFontFamily);
        Assert.Null(injected.ReadingFontFamily);
        Assert.Null(injected.MonoFontFamily);

        ResourceDictionary resources = new();
        try
        {
            ReaderFonts.Apply(resources, "ja", "Fira Sans", "Noto Serif", "Cascadia Mono");
            FontFamily ui = Assert.IsType<FontFamily>(resources[ReaderFonts.UiFamilyResource]);
            FontFamily reading = Assert.IsType<FontFamily>(resources[ReaderFonts.ReadingFamilyResource]);
            FontFamily mono = Assert.IsType<FontFamily>(resources[ReaderFonts.MonoFamilyResource]);
            Assert.Equal(new[] { "Fira Sans", "Inter", ReaderFonts.FamilyName(CjkScript.Japanese) }, ui.FamilyNames.Take(3));
            Assert.Equal(new[] { "Noto Serif", "Noto Sans", "Inter", ReaderFonts.FamilyName(CjkScript.Japanese) }, reading.FamilyNames.Take(4));
            Assert.Equal(new[] { "Cascadia Mono", "monospace", ReaderFonts.FamilyName(CjkScript.Japanese) }, mono.FamilyNames.Take(3));

            // Updating only the reading font republishes Reading without disturbing unchanged UI/Mono instances.
            ReaderFonts.Apply(resources, "ja", "Fira Sans", "Source Serif 4", "Cascadia Mono");
            Assert.Same(ui, resources[ReaderFonts.UiFamilyResource]);
            Assert.Same(mono, resources[ReaderFonts.MonoFamilyResource]);
            Assert.Equal("Source Serif 4", Assert.IsType<FontFamily>(resources[ReaderFonts.ReadingFamilyResource]).FamilyNames.PrimaryFamilyName);
        }
        finally { ReaderFonts.SharedFallbacks.Reorder(null); }
    }

    [Fact]
    public void ReaderBodyLineHeightFollowsPersonalLineHeightFactorLiveAndClampsBounds()
    {
        Assert.Equal(PersonalAppearance.DefaultReaderLineHeightFactor, new Config().EffectiveReaderLineHeightFactor);
        Assert.Equal(1.7, new Config { PersonalAppearance = new PersonalAppearance { ReaderLineHeightPercent = 170 } }.EffectiveReaderLineHeightFactor);
        Assert.Equal(34d, ReaderBodyTextBlock.ReadingLineHeight(20, 1.7));
        Assert.Equal(22d, ReaderBodyTextBlock.ReadingLineHeight(15, 1.45));
        Assert.Equal(Math.Round(15 * 1.15), ReaderBodyTextBlock.ReadingLineHeight(15, 0.5));
        Assert.Equal(Math.Round(15 * 1.85), ReaderBodyTextBlock.ReadingLineHeight(15, 5.0));

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable scope = AvaloniaLocator.EnterScope();
            AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            TokenApplication.Bind();
            ReaderBodyTextBlock body = new() { FontSize = 20, Text = "line one\nline two" };
            Border host = new() { Child = body };
            Assert.Equal(29d, body.LineHeight); // default 1.45 * 20

            host.SetValue(ReaderBodyTextBlock.LineHeightFactorProperty, 1.7);
            Assert.Equal(34d, body.LineHeight);

            host.SetValue(ReaderBodyTextBlock.LineHeightFactorProperty, 1.2);
            Assert.Equal(24d, body.LineHeight);
        });
    }
}
