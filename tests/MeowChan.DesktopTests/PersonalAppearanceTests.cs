using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Interfaces;
using MeowChan.Persistence;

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
    public void WithAppearanceAndResolverPropagateAllThreeFontFamiliesAndReaderTypographyAcrossThemes() => BooruComponentDispatcher.Run(() =>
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
    });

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
            TypographyTokens fonts = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark).Tokens!.Typography with
            {
                UiFamilyHead = "Fira Sans", ReadingFamilyHead = "Noto Serif", MonoFamilyHead = "Cascadia Mono"
            };
            ReaderFonts.WriteThemeFamilies(resources, fonts, "ja");
            FontFamily ui = Assert.IsType<FontFamily>(resources[ReaderFonts.UiFamilyResource]);
            FontFamily reading = Assert.IsType<FontFamily>(resources[ReaderFonts.ReadingFamilyResource]);
            FontFamily mono = Assert.IsType<FontFamily>(resources[ReaderFonts.MonoFamilyResource]);
            Assert.Equal(new[] { "Fira Sans", "Inter", ReaderFonts.FamilyName(CjkScript.Japanese) }, ui.FamilyNames.Take(3));
            Assert.Equal(new[] { "Noto Serif", "Noto Sans", "Inter", ReaderFonts.FamilyName(CjkScript.Japanese) }, reading.FamilyNames.Take(4));
            Assert.Equal(new[] { "Cascadia Mono", "monospace", ReaderFonts.FamilyName(CjkScript.Japanese) }, mono.FamilyNames.Take(3));

            // Updating only the reading font republishes Reading without disturbing unchanged UI/Mono instances.
            ReaderFonts.WriteThemeFamilies(resources, fonts with { ReadingFamilyHead = "Source Serif 4" }, "ja");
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

    [Fact]
    public void ReaderQuickSettingsAndZoomStepsOverrideAnImportedPersonalReaderFontDip()
    {
        Config imported = new()
        {
            ReadingFontSize = "Normal",
            CompactDensity = false,
            PersonalAppearance = new PersonalAppearance
            {
                ShapePercent = 40, DensityPercent = 85, UiFontFamily = "Fira Sans",
                ReaderFontDip = 20, ReaderLineHeightPercent = 170,
            }
        };

        // Effective choice and zoom stepping follow EffectiveReaderFontDip, not the shadowed legacy string.
        Assert.Null(imported.EffectiveReadingFontSizeChoice);
        Assert.Equal("Large", ReaderFontSizeSteps.Step(imported, -1));
        Assert.Null(ReaderFontSizeSteps.Step(imported, 1));
        Assert.Equal("Small", ReaderFontSizeSteps.Step(new Config { PersonalAppearance = new PersonalAppearance { ReaderFontDip = 12 } }, 1));
        Assert.Null(ReaderFontSizeSteps.Step(new Config { PersonalAppearance = new PersonalAppearance { ReaderFontDip = 12 } }, -1));
        Assert.Equal("Large", ReaderFontSizeSteps.Step(new Config { PersonalAppearance = new PersonalAppearance { ReaderFontDip = 16 } }, 1));
        Assert.Equal("Normal", ReaderFontSizeSteps.Step(new Config { PersonalAppearance = new PersonalAppearance { ReaderFontDip = 16 } }, -1));

        Config matchingLarge = new() { ReadingFontSize = "Small", PersonalAppearance = new PersonalAppearance { ReaderFontDip = 18 } };
        Assert.Equal("Large", matchingLarge.EffectiveReadingFontSizeChoice);
        Assert.Equal("Normal", ReaderFontSizeSteps.Step(matchingLarge, -1));
        Assert.Null(ReaderFontSizeSteps.Step(matchingLarge, 1));

        // ReaderQuickSettings reads "" for a custom DIP so choosing "Normal" is treated as a real edit and clears ReaderFontDip.
        QuickSettingField sizeField = ReaderQuickSettings.Fields.Single(field => field.Id == SettingsFieldId.ReadingFontSize);
        Assert.Equal(string.Empty, sizeField.Read(imported));
        Assert.Equal("Large", sizeField.Read(matchingLarge));
        Assert.True(sizeField.TryCreateChange("Normal", out Action<Config>? applyNormal));
        applyNormal!(imported);
        Assert.Equal("Normal", imported.ReadingFontSize);
        Assert.Null(imported.PersonalAppearance.ReaderFontDip);
        Assert.Equal(15d, imported.EffectiveReaderFontDip);
        Assert.Equal(170, imported.PersonalAppearance.ReaderLineHeightPercent);
        Assert.Equal(40, imported.PersonalAppearance.ShapePercent);

        // Choosing CompactDensity overrides an imported DensityPercent while keeping unrelated areas.
        imported.ChooseCompactDensity(true);
        Assert.True(imported.CompactDensity);
        Assert.Null(imported.PersonalAppearance.DensityPercent);
        Assert.Equal(40, imported.PersonalAppearance.ShapePercent);
        Assert.Equal("Fira Sans", imported.PersonalAppearance.UiFontFamily);

        // CopySettingsFieldsFrom merges PersonalAppearance against SettingsBaselinePersonalAppearance per field:
        // resetting Shape in Settings keeps a concurrent reader zoom change on the live Config.
        PersonalAppearance baseline = new() { ShapePercent = 40, ReaderFontDip = 20, ReaderLineHeightPercent = 170 };
        Config live = new() { ReadingFontSize = "Large", PersonalAppearance = baseline with { ReaderFontDip = null } };
        Config fromSettings = new()
        {
            ReadingFontSize = "Normal",
            SettingsBaselineReadingFontSize = "Normal",
            PersonalAppearance = baseline with { ShapePercent = null },
            SettingsBaselinePersonalAppearance = baseline,
        };
        live.CopySettingsFieldsFrom(fromSettings);
        Assert.Null(live.PersonalAppearance.ShapePercent);
        Assert.Null(live.PersonalAppearance.ReaderFontDip);
        Assert.Equal(170, live.PersonalAppearance.ReaderLineHeightPercent);
        Assert.Equal("Large", live.ReadingFontSize);
    }

    [Fact]
    public void CloningADraftKeepsTheOriginalBaselineForConcurrentAppearanceChanges()
    {
        Config live = new() { PersonalAppearance = new PersonalAppearance { ShapePercent = 75, ReaderFontDip = 20 } };
        Config draft = live.Clone();
        draft.PersonalAppearance = draft.PersonalAppearance with { ShapePercent = null };
        live.PersonalAppearance = live.PersonalAppearance with { ReaderFontDip = 22 };

        live.CopySettingsFieldsFrom(draft.Clone());

        Assert.Null(live.PersonalAppearance.ShapePercent);
        Assert.Equal(22, live.PersonalAppearance.ReaderFontDip);
    }
}

[Collection("Localization")]
public sealed class PersonalAppearanceRuntimeTests : IDisposable
{
    private const string Envelope = """
        {"format":"meowchan-theme","version":2,"tokens":1,"base":"Dark",
         "meta":{"id":"example.runtime","name":"Runtime","version":"1.0.0"},CONTENT}
        """;

    public PersonalAppearanceRuntimeTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static ThemeTokenDocument Theme(string content) =>
        ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(Envelope.Replace("CONTENT", content, StringComparison.Ordinal))).Document!;

    private static ReaderBodyTextBlock FirstReaderBody(ArchivePage page, Window window)
    {
        ReaderBodyTextBlock? body = null;
        BooruComponentDispatcher.WaitUntil(() =>
        {
            window.UpdateLayout();
            ReaderPostList? posts = page.FindControl<ReaderPostList>("ArchivePosts");
            body = (posts?.ContainerFromIndex(0) as Control)?.GetVisualDescendants().OfType<ReaderBodyTextBlock>().FirstOrDefault();
            return body != null;
        }, "the realized reader post body");
        return body!;
    }

    private static void Save(SettingsEditor editor)
    {
        int saved = 0;
        void OnSaved(object? sender, EventArgs e) => saved++;
        editor.Saved += OnSaved;
        try
        {
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => saved == 1 && !editor.IsBusy, "settings save");
            Assert.False(editor.HasError, editor.ErrorMessage);
        }
        finally { editor.Saved -= OnSaved; }
    }

    [Theory]
    [InlineData(13, false)]
    [InlineData(18, false)]
    [InlineData(20, false)]
    [InlineData(20, true)]
    public void ImportedAppearanceKeepsBaseValuesAndAllowsLaterEdits(int readerDip, bool editAfterImport) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        Config saved = new() { DownloadPath = downloads.Path };
        PersonalAppearance expected = new()
        {
            ShapePercent = 75, DensityPercent = 85, UiFontFamily = "Fira Sans",
            ReadingFontFamily = "Noto Serif", MonoFontFamily = "Fira Code", ReaderFontDip = readerDip, ReaderLineHeightPercent = 170
        };
        Config source = new()
        {
            DownloadPath = downloads.Path, CompactDensity = true, ReadingFontSize = "Large", PersonalAppearance = expected
        };
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(SettingsTransfer.Export(source).ToJsonString()).Settings);
        using SettingsEditor editor = new(saved, _ => Task.CompletedTask) { IsAvailable = true };
        editor.LoadPortableSettingsIntoDraft(imported);

        Assert.Equal(PersonalAppearance.Default, saved.PersonalAppearance);
        Assert.False(saved.CompactDensity);
        Assert.Equal("Normal", saved.ReadingFontSize);
        Assert.True(editor.CompactDensity);
        Assert.Equal(imported.EffectiveReadingFontSizeChoice, editor.SelectedReadingFontSize?.Value);
        Assert.Equal((decimal)readerDip, editor.ReaderFontDip);
        Assert.Equal(170m, editor.ReaderLineHeightPercent);
        Assert.True(editor.CanResetPersonalShape && editor.CanResetPersonalDensity && editor.CanResetPersonalFont && editor.CanResetPersonalReader);

        if (editAfterImport)
        {
            editor.CompactDensity = false;
            editor.SelectedReadingFontSize = editor.ReadingFontSizeChoices.Single(choice => choice.Value == "Small");
            expected = expected with { DensityPercent = null, ReaderFontDip = null };
        }

        Save(editor);
        Assert.Equal(expected, saved.PersonalAppearance);
        Assert.Equal(!editAfterImport, saved.CompactDensity);
        Assert.Equal(editAfterImport ? "Small" : "Large", saved.ReadingFontSize);
    });

    [Fact]
    public async Task OpenReaderKeepsPersonalChoicesAcrossThemeSwitchAndRespondsToAreaResetAndNextSizeChange()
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

        using TempDirectory downloads = new();
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await fixture.CaptureAsync(new ResourceId("4chan", "g", "100"), "Personal reader",
            [new CapturedPost("100", 0, PostFieldPresence.All, Html: "Reader line one<br>Reader line two")]);

        Config config = new()
        {
            DownloadPath = downloads.Path,
            CompactDensity = true,
            ReadingFontSize = "Small",
            ReaderColorScheme = "Sepia",
            PersonalAppearance = new PersonalAppearance
            {
                ShapePercent = 60, DensityPercent = 90,
                UiFontFamily = "Fira Sans", ReadingFontFamily = "Noto Serif", MonoFontFamily = "Cascadia Mono",
                ReaderFontDip = 20, ReaderLineHeightPercent = 170,
            }
        };

        fixture.Run(page =>
        {
            ResourceDictionary themeResources = new();
            ThemeRuntimeHost host = new(themeResources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
            ThemeTokenDocument activeTheme = themeA;

            void ApplyRuntime()
            {
                Assert.True(host.TryApplyConfiguration(activeTheme, ThemeColorOverrides.Empty, config.PersonalDesignTokens, SystemDesignSignals.None, out _));
                ReaderSettingsPreferences.Apply(page, config);
            }

            using SettingsEditor editor = new(config, applySettings: candidate =>
            {
                config.CopySettingsFieldsFrom(candidate);
                ApplyRuntime();
                return Task.CompletedTask;
            }, forgetReadingPosition: null, closeOnDiscard: false, applySettingsPublishesConfig: true)
            {
                IsAvailable = true
            };

            page.QuickSettingsHost = new QuickSettingsHost
            {
                CurrentConfig = () => config,
                SaveAsync = change =>
                {
                    change(config);
                    ApplyRuntime();
                    return Task.CompletedTask;
                },
                Applied = ids => editor.RefreshConfirmedSettings(ids),
                Debounce = TimeSpan.Zero,
            };

            Window window = new() { Content = page, Width = 1320, Height = 760 };
            try
            {
                page.IsAvailable = true;
                ApplyRuntime();
                window.Show();
                ReaderArchiveTestFixture.Load(page, view);
                ReaderBodyTextBlock body = FirstReaderBody(page, window);
                Assert.Equal(20d, body.FontSize);
                Assert.Equal(34d, body.LineHeight);

                // Theme A -> Theme B keeps personal shape, density, all three fonts and the open reader's font size and line height.
                activeTheme = themeB;
                ApplyRuntime();
                window.UpdateLayout();
                ResolvedDesignTokens onB = host.CurrentTokens(ThemeTokenTheme.Dark)!;
                Assert.Equal((0.6, 0.9, "Fira Sans", "Noto Serif", "Cascadia Mono", 20d, 1.7),
                    (onB.Shape.Scale, onB.Layout.DensityScale, onB.Typography.UiFontFamily, onB.Typography.ReadingFontFamily,
                     onB.Typography.MonoFontFamily, onB.Typography.ReaderFontDip, onB.Typography.ReaderLineHeightScale));
                Assert.Equal(20d, body.FontSize);
                Assert.Equal(34d, body.LineHeight);

                // Resetting only the Reader area in Settings calls Config.ResetPersonalAppearance(Reader), leaves Shape/Density/Font,
                // and updates the open reader live.
                Assert.True(editor.CanResetPersonalShape);
                Assert.True(editor.CanResetPersonalDensity);
                Assert.True(editor.CanResetPersonalFont);
                Assert.True(editor.CanResetPersonalReader);
                Assert.Null(editor.SelectedReadingFontSize);

                editor.FindControl<Button>("PersonalReaderResetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(editor.CanResetPersonalReader);
                Assert.True(editor.CanResetPersonalShape);
                Assert.True(editor.CanResetPersonalDensity);
                Assert.True(editor.CanResetPersonalFont);
                Assert.True(editor.HasUnsavedChanges);
                Assert.Equal("Normal", editor.SelectedReadingFontSize?.Value);

                Save(editor);
                window.UpdateLayout();
                Assert.Null(config.PersonalAppearance.ReaderFontDip);
                Assert.Null(config.PersonalAppearance.ReaderLineHeightPercent);
                Assert.Equal("Normal", config.ReadingFontSize);
                Assert.Equal(ReaderPalette.AppTheme, config.ReaderColorScheme);
                Assert.Equal((60, 90, "Fira Sans", "Noto Serif", "Cascadia Mono"),
                    (config.PersonalAppearance.ShapePercent, config.PersonalAppearance.DensityPercent,
                     config.PersonalAppearance.UiFontFamily, config.PersonalAppearance.ReadingFontFamily, config.PersonalAppearance.MonoFontFamily));
                Assert.Equal(15d, body.FontSize);
                Assert.Equal(22d, body.LineHeight);

                // Next size changes on the open reader work immediately and stay in sync with Settings.
                Assert.True(page.StepReaderFontSize(1));
                BooruComponentDispatcher.Wait(page.FlushQuickSettingsAsync());
                window.UpdateLayout();
                Assert.Equal("Large", config.ReadingFontSize);
                Assert.Null(config.PersonalAppearance.ReaderFontDip);
                Assert.Equal(18d, body.FontSize);
                Assert.Equal(26d, body.LineHeight);
                Assert.Equal("Large", editor.SelectedReadingFontSize?.Value);

                Assert.True(page.ResetReaderFontSize());
                BooruComponentDispatcher.Wait(page.FlushQuickSettingsAsync());
                window.UpdateLayout();
                Assert.Equal("Normal", config.ReadingFontSize);
                Assert.Equal(15d, body.FontSize);
                Assert.Equal(22d, body.LineHeight);
                Assert.Equal("Normal", editor.SelectedReadingFontSize?.Value);
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    [Fact]
    public async Task ImportedPersonalReaderSizeRespondsToOpenReaderZoomResetQuickSettingsAndSettingsPage()
    {
        using TempDirectory downloads = new();
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await fixture.CaptureAsync(new ResourceId("4chan", "g", "101"), "Imported reader size",
            [new CapturedPost("101", 0, PostFieldPresence.All, Html: "Imported body line one<br>Imported body line two")]);

        PersonalAppearance importedAppearance = new()
        {
            ShapePercent = 40, ReaderFontDip = 20, ReaderLineHeightPercent = 170
        };
        Config config = new()
        {
            DownloadPath = downloads.Path,
            ReadingFontSize = "Normal",
            PersonalAppearance = importedAppearance
        };

        fixture.Run(page =>
        {
            using SettingsEditor editor = new(config, applySettings: candidate =>
            {
                config.CopySettingsFieldsFrom(candidate);
                ReaderSettingsPreferences.Apply(page, config);
                return Task.CompletedTask;
            }, forgetReadingPosition: null, closeOnDiscard: false, applySettingsPublishesConfig: true)
            {
                IsAvailable = true
            };

            page.QuickSettingsHost = new QuickSettingsHost
            {
                CurrentConfig = () => config,
                SaveAsync = change =>
                {
                    change(config);
                    ReaderSettingsPreferences.Apply(page, config);
                    return Task.CompletedTask;
                },
                Applied = ids => editor.RefreshConfirmedSettings(ids),
                Debounce = TimeSpan.Zero,
            };

            Window window = new() { Content = page, Width = 1320, Height = 760 };
            try
            {
                page.IsAvailable = true;
                ReaderSettingsPreferences.Apply(page, config);
                window.Show();
                ReaderArchiveTestFixture.Load(page, view);
                ReaderBodyTextBlock body = FirstReaderBody(page, window);
                Assert.Equal(20d, body.FontSize);
                Assert.Equal(34d, body.LineHeight);

                // 1. Ctrl+Minus on an open reader lowers the imported size by one DIP and preserves its other settings.
                Assert.True(page.StepReaderFontSize(-1));
                BooruComponentDispatcher.Wait(page.FlushQuickSettingsAsync());
                window.UpdateLayout();
                Assert.Equal("Normal", config.ReadingFontSize);
                Assert.Equal(19, config.PersonalAppearance.ReaderFontDip);
                Assert.Equal(170, config.PersonalAppearance.ReaderLineHeightPercent);
                Assert.Equal(40, config.PersonalAppearance.ShapePercent);
                Assert.Equal(19d, body.FontSize);
                Assert.Equal(32d, body.LineHeight);

                // 2. Ctrl+0 (ResetReaderFontSize) clears an imported 20 DIP even when legacy ReadingFontSize is already "Normal".
                config.ReadingFontSize = "Normal";
                config.PersonalAppearance = importedAppearance;
                ReaderSettingsPreferences.Apply(page, config);
                window.UpdateLayout();
                Assert.Equal(20d, body.FontSize);
                Assert.True(page.ResetReaderFontSize());
                BooruComponentDispatcher.Wait(page.FlushQuickSettingsAsync());
                window.UpdateLayout();
                Assert.Equal("Normal", config.ReadingFontSize);
                Assert.Null(config.PersonalAppearance.ReaderFontDip);
                Assert.Equal(15d, body.FontSize);
                Assert.Equal(26d, body.LineHeight);

                // 3. The View font segment shows no S/N/L match for custom 20 DIP and selecting "Small" takes over immediately.
                config.ReadingFontSize = "Normal";
                config.PersonalAppearance = importedAppearance;
                ReaderSettingsPreferences.Apply(page, config);
                window.UpdateLayout();
                page.OpenReaderQuickSettings();
                ViewFlyout flyout = Assert.IsType<ViewFlyout>(page.ReaderQuickSettings);
                ToggleButton small = Assert.IsType<ToggleButton>(flyout.EditorOf(SettingsFieldId.ReadingFontSize + ":Small"));
                Assert.All(new[] { "Small", "Normal", "Large" }, size =>
                    Assert.False(Assert.IsType<ToggleButton>(flyout.EditorOf(SettingsFieldId.ReadingFontSize + ":" + size)).IsChecked == true));
                small.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.Wait(page.FlushQuickSettingsAsync());
                window.UpdateLayout();
                Assert.Equal("Small", config.ReadingFontSize);
                Assert.Null(config.PersonalAppearance.ReaderFontDip);
                Assert.Equal(170, config.PersonalAppearance.ReaderLineHeightPercent);
                Assert.Equal(13d, body.FontSize);
                Assert.Equal(22d, body.LineHeight);

                // 4. In Settings, saving an unrelated field preserves imported ReaderFontDip, while explicitly choosing "Normal" clears it.
                config.ReadingFontSize = "Normal";
                config.PersonalAppearance = importedAppearance;
                ReaderSettingsPreferences.Apply(page, config);
                editor.CancelChanges();
                NumericUpDown exactSize = editor.FindControl<NumericUpDown>("ReaderFontDipInput")!;
                ComboBox preset = editor.FindControl<ComboBox>("ReadingFontSizeInput")!;
                Assert.Equal(20m, exactSize.Value);
                Assert.Equal(20m, editor.ReaderFontDip);

                bool toggledShortcutHelp = !config.ShowShortcutHelp;
                editor.ShowShortcutHelp = toggledShortcutHelp;
                Save(editor);
                window.UpdateLayout();
                Assert.Equal(toggledShortcutHelp, config.ShowShortcutHelp);
                Assert.Equal(20, config.PersonalAppearance.ReaderFontDip);
                Assert.Equal(20d, body.FontSize);
                Assert.Null(editor.SelectedReadingFontSize);
                Assert.Equal(-1, preset.SelectedIndex);

                preset.SetCurrentValue(ComboBox.SelectedItemProperty,
                    editor.ReadingFontSizeChoices.Single(choice => choice.Value == "Normal"));
                Assert.Equal(15m, exactSize.Value);
                Assert.True(editor.HasUnsavedChanges);
                Save(editor);
                window.UpdateLayout();
                Assert.Equal("Normal", config.ReadingFontSize);
                Assert.Null(config.PersonalAppearance.ReaderFontDip);
                Assert.Equal(15d, body.FontSize);
                Assert.Equal(26d, body.LineHeight);
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    [Fact]
    public void AreaResetDiscardsTheVisibleNumberAndSavesTheOtherEditedArea() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        Config config = new() { DownloadPath = downloads.Path };
        using (SettingsEditor editor = new(config, _ => Task.CompletedTask) { IsAvailable = true })
        {
            NumericUpDown shape = editor.FindControl<NumericUpDown>("ShapePercentInput")!;
            NumericUpDown density = editor.FindControl<NumericUpDown>("DensityPercentInput")!;
            Assert.False(editor.CanResetPersonalShape);
            Assert.False(editor.CanResetPersonalDensity);
            shape.SetCurrentValue(NumericUpDown.TextProperty, "65");
            density.SetCurrentValue(NumericUpDown.TextProperty, "115");
            Assert.True(editor.CanResetPersonalShape && editor.CanResetPersonalDensity);

            editor.FindControl<Button>("PersonalShapeResetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(100m, shape.Value);
            Assert.Equal("100", shape.Text);
            Assert.False(editor.CanResetPersonalShape);
            Assert.Equal("115", density.Text);
            Save(editor);
        }

        using SettingsEditor reopened = new(config, _ => Task.CompletedTask) { IsAvailable = true };
        Assert.Null(config.PersonalAppearance.ShapePercent);
        Assert.Equal(115, config.PersonalAppearance.DensityPercent);
        Assert.Equal(115m, reopened.DensityPercent);
        Assert.True(reopened.ResetPersonalAppearanceDraft(PersonalAppearanceArea.Density));
        Assert.Equal("100", reopened.FindControl<NumericUpDown>("DensityPercentInput")!.Text);
        Save(reopened);
        Assert.Null(config.PersonalAppearance.DensityPercent);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FontResetClearsLoadedAndLocallyEditedChoices(bool changePicker) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        PersonalAppearance expected = new() { ShapePercent = 100, DensityPercent = 85, UiFontFamily = "Fira Sans", MonoFontFamily = "Fira Code" };
        Config source = new() { DownloadPath = downloads.Path, CompactDensity = true, PersonalAppearance = expected };
        Config config = new() { DownloadPath = downloads.Path };
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(SettingsTransfer.Export(source).ToJsonString()).Settings);
        using (SettingsEditor editor = new(config, _ => Task.CompletedTask) { IsAvailable = true })
        {
            editor.LoadPortableSettingsIntoDraft(imported);
            Assert.Equal("Fira Sans", editor.SelectedUiFont?.Value);
            if (changePicker) editor.SelectedUiFont = editor.UiFontChoices.Single(choice => choice.Value == SystemFontCatalog.SystemChoice);
            Assert.True(editor.CanResetPersonalFont);
            Assert.True(editor.ResetPersonalAppearanceDraft(PersonalAppearanceArea.Font));
            Assert.Equal(string.Empty, editor.SelectedUiFont?.Value);
            Assert.Equal(string.Empty, editor.SelectedMonoFont?.Value);
            Assert.False(editor.CanResetPersonalFont);
            Save(editor);
        }

        using SettingsEditor reopened = new(config, _ => Task.CompletedTask) { IsAvailable = true };
        Assert.Equal(expected.Reset(PersonalAppearanceArea.Font), config.PersonalAppearance);
        Assert.True(config.CompactDensity);
        Assert.False(reopened.CanResetPersonalFont);
        reopened.SelectedUiFont = reopened.UiFontChoices.Single(choice => choice.Value == SystemFontCatalog.SystemChoice);
        Assert.True(reopened.CanResetPersonalFont);
        Save(reopened);
        Assert.Equal(SystemFontCatalog.SystemChoice, config.PersonalAppearance.UiFontFamily);
    });

    [Fact]
    public void ExplicitDensityEnteredAfterChangingTheLegacyPresetIsSaved() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        Config config = JsonSerializer.Deserialize("""{"CompactDensity":true}""", ConfigJsonContext.Default.Config)!;
        config.DownloadPath = downloads.Path;
        using SettingsEditor editor = new(config, _ => Task.CompletedTask) { IsAvailable = true };
        Assert.True(editor.CanResetPersonalDensity);
        editor.CompactDensity = false;
        NumericUpDown input = editor.FindControl<NumericUpDown>("DensityPercentInput")!;
        input.SetCurrentValue(NumericUpDown.TextProperty, "120");
        Save(editor);
        Assert.False(config.CompactDensity);
        Assert.Equal(120, config.PersonalAppearance.DensityPercent);
    });

    [Fact]
    public void SettingsEditorResetsPersonalAreasByButtonSectionAndRowMenuAndDiscardsCleanly() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        PersonalAppearance savedAppearance = new()
        {
            ShapePercent = 50, DensityPercent = 85, UiFontFamily = "Fira Sans",
            ReaderFontDip = 20, ReaderLineHeightPercent = 170
        };
        Config config = new()
        {
            DownloadPath = downloads.Path,
            CompactDensity = false,
            ReadingFontSize = "Normal",
            ReaderColorScheme = "Sepia",
            PersonalAppearance = savedAppearance,
        };
        using SettingsEditor editor = new(config, applySettings: candidate =>
        {
            config.CopySettingsFieldsFrom(candidate);
            return Task.CompletedTask;
        }, forgetReadingPosition: null, closeOnDiscard: false, applySettingsPublishesConfig: true)
        {
            IsAvailable = true
        };

        // Per-area reset buttons target only their own area and CancelChanges restores the saved draft.
        Assert.True(editor.CanResetPersonalShape && editor.CanResetPersonalDensity && editor.CanResetPersonalFont && editor.CanResetPersonalReader);
        editor.FindControl<Button>("PersonalShapeResetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(editor.CanResetPersonalShape);
        Assert.True(editor.CanResetPersonalDensity && editor.CanResetPersonalFont && editor.CanResetPersonalReader);
        Assert.True(editor.HasUnsavedChanges);
        editor.CancelChanges();
        Assert.True(editor.CanResetPersonalShape);
        Assert.False(editor.HasUnsavedChanges);

        // Interface section reset clears Shape, Density and Font while preserving Reader.
        editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
        Assert.False(editor.CanResetPersonalShape);
        Assert.False(editor.CanResetPersonalDensity);
        Assert.False(editor.CanResetPersonalFont);
        Assert.True(editor.CanResetPersonalReader);
        Save(editor);
        Assert.Null(config.PersonalAppearance.ShapePercent);
        Assert.Null(config.PersonalAppearance.DensityPercent);
        Assert.Null(config.PersonalAppearance.UiFontFamily);
        Assert.Equal(20, config.PersonalAppearance.ReaderFontDip);
        Assert.Equal(170, config.PersonalAppearance.ReaderLineHeightPercent);

        // Reading & media section reset clears Reader while keeping a restored Shape choice.
        config.PersonalAppearance = savedAppearance;
        editor.CancelChanges();
        editor.ResetDraft(SettingsEditor.SettingsResetScope.ReadingMedia);
        Assert.True(editor.CanResetPersonalShape && editor.CanResetPersonalDensity && editor.CanResetPersonalFont);
        Assert.False(editor.CanResetPersonalReader);
        Save(editor);
        Assert.Equal(50, config.PersonalAppearance.ShapePercent);
        Assert.Equal(85, config.PersonalAppearance.DensityPercent);
        Assert.Equal("Fira Sans", config.PersonalAppearance.UiFontFamily);
        Assert.Null(config.PersonalAppearance.ReaderFontDip);
        Assert.Null(config.PersonalAppearance.ReaderLineHeightPercent);
        Assert.Equal(ReaderPalette.AppTheme, config.ReaderColorScheme);

        // Row menus on CompactDensityInput and ReadingFontSizeInput detect imported personal overrides and reset them cleanly.
        config.PersonalAppearance = savedAppearance;
        config.CompactDensity = false;
        config.ReadingFontSize = "Normal";
        editor.CancelChanges();
        NumericUpDown readerDip = editor.FindControl<NumericUpDown>("ReaderFontDipInput")!;
        Assert.Equal(20m, readerDip.Value);
        Assert.Equal(20m, editor.ReaderFontDip);

        ContextMenuEntry densityReset = Assert.Single(editor.ComposeRowMenu(editor.FindControl<Control>("CompactDensityInput")!)!.ToModel().Entries,
            entry => entry.CommandId == SettingsRowMenu.Reset);
        Assert.True(densityReset.Available);
        densityReset.Invoke!();
        Assert.False(editor.CanResetPersonalDensity);

        ContextMenuEntry readerSizeReset = Assert.Single(editor.ComposeRowMenu(editor.FindControl<Control>("ReadingFontSizeInput")!)!.ToModel().Entries,
            entry => entry.CommandId == SettingsRowMenu.Reset);
        Assert.True(readerSizeReset.Available);
        readerSizeReset.Invoke!();
        Assert.Equal("Normal", editor.SelectedReadingFontSize?.Value);
        Assert.Equal(15m, readerDip.Value);
        Assert.Equal(15m, editor.ReaderFontDip);
        Assert.Equal(20, config.PersonalAppearance.ReaderFontDip);
        Save(editor);
        Assert.Null(config.PersonalAppearance.DensityPercent);
        Assert.Null(config.PersonalAppearance.ReaderFontDip);
        Assert.Equal(170, config.PersonalAppearance.ReaderLineHeightPercent); // row reset of font size keeps line height

        // Every bundled language provides all six personal appearance reset texts.
        string[] keys =
        [
            "settings.personalAppearance.label",
            "settings.personalAppearance.hint",
            "settings.personalAppearance.resetShape",
            "settings.personalAppearance.resetDensity",
            "settings.personalAppearance.resetFont",
            "settings.personalAppearance.resetReader",
        ];
        foreach (string language in new[] { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            Texts.SetLanguage(language);
            foreach (string key in keys)
            {
                string value = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{language}/{key}");
                Assert.NotEqual(key, value);
            }
        }
    });
}
