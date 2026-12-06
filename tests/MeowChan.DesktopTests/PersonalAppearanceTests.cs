using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-11: personal shape, density, font and reader choices live in the profile, above the theme, and survive a theme switch.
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
}
