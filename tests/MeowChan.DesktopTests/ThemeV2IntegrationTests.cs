using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Json.Schema;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ThemeV2IntegrationTests
{
    // Both theme suites evaluate the same schema ID. Reuse its registration.
    private static readonly Lazy<JsonSchema> Schema = new(() =>
        JsonSchema.FromFile(ThemePaletteTests.Root("docs/theming/theme-v2.schema.json")));

    private const string Single = """
        {"format":"meowchan-theme","version":2,"tokens":1,
         "meta":{"id":"example.compact","name":"Compact","version":"1"},"base":"Dark"}
        """;

    private const string Dual = """
        {
          "format":"meowchan-theme","version":2,"tokens":1,
          "meta":{"id":"example.square","name":"Square","version":"2.3.4","license":"CC0-1.0"},
          "variants":{
            "Dark":{
              "palette":{"accent":"#4CC38A","border":"#89919C"},
              "colors":{"Workspace.Accent":"{palette.accent}"},
              "reader":{"mode":"AppTheme","colors":{"Reader.Border":"{palette.border}"}},
              "type":{"ui":{"source":"family","family":"IBM Plex Sans","fallback":["Inter"],"scale":1.1}},
              "shape":{"scale":0,"overrides":{"pill":"keep"}},
              "density":{"preset":"compact"},"motion":{"scale":0.8}
            },
            "Light":{"surface":{"tintHint":0.72},"elevation":{"profile":"subtle"}}
          },
          "assets":{"icons":"builtin:feather","mascot":"pack:mascots/square-cat"}
        }
        """;

    [Theory]
    [InlineData("Dark", "#4CC38A")]
    [InlineData("Light", "#803B06")]
    public void V1MappingReproducesEveryColor(string variant, string color)
    {
        byte[] file = Encoding.UTF8.GetBytes($$$"""
            {"format":"meowchan-theme","version":1,"name":"Historic","base":"{{{variant}}}","seeds":{"Workspace.Accent":"{{{color}}}"}}
            """);
        ThemeFileData legacy = ThemeFile.ParseV1(file);
        ThemeFileData imported = ThemeFile.Parse(file);
        Assert.Equal(legacy.Overrides, imported.Overrides);
        Assert.Null(imported.Document);
        ThemeTokenDocument mapped = ThemeTokenDocumentFile.Parse(file).Document!;
        ThemeResolution result = ThemeResolver.Resolve(mapped, ThemePaletteTests.Base);
        Assert.True(result.Accepted);
        ThemePalette actual = (variant == "Dark" ? result.Dark : result.Light)!.Palette;
        ThemePalette expected = ThemeCustomization.Preview(ThemePaletteTests.Base(legacy.BaseTheme),
            legacy.Overrides.ColorsFor(legacy.BaseTheme)).Palette;
        Assert.Equal(expected.Colors.OrderBy(pair => pair.Key), actual.Colors.OrderBy(pair => pair.Key));
    }

    [Fact]
    public void DualVariantSurvivesLibrarySerializationAndExport() => BooruComponentDispatcher.Run(() =>
    {
        ThemeFileData imported = ThemeFile.Parse(Encoding.UTF8.GetBytes(Dual));
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("Local square", imported.BaseTheme, imported.Overrides,
            out UserThemeLibrary library, out UserTheme? selected, imported.Document));
        Config config = new() { UserThemes = library, Theme = selected!.Preference, UiTextPercent = 120 };
        byte[] settings = JsonSerializer.SerializeToUtf8Bytes(config, ConfigJsonContext.Default.Config);
        Config restored = JsonSerializer.Deserialize(settings, ConfigJsonContext.Default.Config)!;
        UserTheme theme = restored.ActiveUserTheme!;
        Assert.Equal(selected.Id, theme.Id);
        Assert.Equal(ThemeVariant.Default, ThemePreference.Variant(restored));
        Assert.Equal(120, restored.UiTextPercent);

        byte[] exported = ThemeFile.Serialize(theme);
        ThemeFileData reparsed = ThemeFile.Parse(exported);
        Assert.Equal("Local square", reparsed.Name);
        Assert.Equal("example.square", reparsed.Document!.Meta.Id);
        Assert.Equal("2.3.4", reparsed.Document.Meta.Version);
        Assert.Equal("CC0-1.0", reparsed.Document.Meta.License);
        Assert.Equal(new[] { "Inter" }, reparsed.Document.Variants[ThemeTokenTheme.Dark].Typography!.Ui!.Fallback);
        Assert.Equal(exported, ThemeTokenDocumentFile.SerializeV2(reparsed.Document));

        var resources = new ResourceDictionary();
        var host = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        Assert.True(host.TryApplyConfiguration(reparsed.Document, restored.EffectiveThemeOverrides,
            restored.PersonalDesignTokens, SystemDesignSignals.None, out _));
        var both = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        var dark = Assert.IsType<ResourceDictionary>(both.ThemeDictionaries[ThemeVariant.Dark]);
        var light = Assert.IsType<ResourceDictionary>(both.ThemeDictionaries[ThemeVariant.Light]);
        Assert.Equal(Color.Parse("#4CC38A"), Assert.IsType<SolidColorBrush>(dark["Workspace.Accent"]).Color);
        Assert.Equal(Color.Parse("#89919C"), Assert.IsType<SolidColorBrush>(dark["Reader.Border"]).Color);
        Assert.Equal(1.32, host.CurrentTokens(ThemeTokenTheme.Dark)!.Typography.EffectiveScale, 8);
        Assert.Equal(0.85, host.CurrentTokens(ThemeTokenTheme.Dark)!.Layout.DensityScale);
        Assert.Equal(0d, host.CurrentTokens(ThemeTokenTheme.Dark)!.Shape.OuterDip);
        Assert.Equal(0.72, host.CurrentTokens(ThemeTokenTheme.Light)!.Elevation.SurfaceTintHint!.Value);
        Assert.Equal(ElevationProfile.Subtle, host.CurrentTokens(ThemeTokenTheme.Light)!.Elevation.Profile);
        Assert.Equal(40d, Assert.IsType<double>(light[DesignTokenKeys.LayoutBandTitleBar]));
        Assert.Equal(WindowChromeMode.NativeCaptionButtons, WindowChrome.Resolve(null, macOS: true));
        Assert.Equal(Win32Properties.WindowCornerPreference.DoNotRound, WindowChrome.CornerPreference(windows: true));

        Assert.True(host.TryApplyConfiguration(reparsed.Document, restored.EffectiveThemeOverrides, restored.PersonalDesignTokens,
            new SystemDesignSignals(ReducedMotion: true, ReducedTransparency: true, HighContrast: true), out _));
        Assert.Equal(0, host.CurrentTokens(ThemeTokenTheme.Dark)!.Motion.NormalMs);
        Assert.Equal(ElevationProfile.Flat, host.CurrentTokens(ThemeTokenTheme.Light)!.Elevation.Profile);
        Assert.Equal(1d, host.CurrentTokens(ThemeTokenTheme.Light)!.Elevation.SurfaceTintHint!.Value);
        Assert.NotSame(both, Assert.Single(resources.MergedDictionaries));
    });

    [Fact]
    public void PersonalCompactDensityIsIdenticalWithAnOmittedOrEmptyDensitySection()
    {
        ThemeFileData omitted = ThemeFile.Parse(Encoding.UTF8.GetBytes(Single));
        ThemeFileData empty = ThemeFile.Parse(Encoding.UTF8.GetBytes(Single.Replace(
            "\"base\":\"Dark\"", """ "base":"Dark","density":{} """, StringComparison.Ordinal)));
        Config profile = new() { CompactDensity = true };

        ThemeTokenResolutionResult withoutSection = ThemeTokenResolver.Resolve(omitted.Document, ThemeTokenTheme.Dark, profile.PersonalDesignTokens);
        ThemeTokenResolutionResult withSection = ThemeTokenResolver.Resolve(empty.Document, ThemeTokenTheme.Dark, profile.PersonalDesignTokens);

        Assert.True(withoutSection.Accepted);
        Assert.True(withSection.Accepted);
        LayoutTokens layout = withoutSection.Tokens!.Layout;
        Assert.Equal(withSection.Tokens!.Layout, layout);
        Assert.Equal(DensityPreset.Compact, layout.Preset);
        Assert.Equal(0.85, layout.DensityScale);
    }

    [Fact]
    public void AnAbsentTintHintStatesNoPreferenceWhileAnExplicitMaximumAsksForAnOpaqueSurface()
    {
        // The Dark variant of the sample theme has no surface section at all.
        ThemeTokenDocument withoutHint = ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(Dual)).Document!;
        Assert.Null(withoutHint.VariantOrNull(ThemeTokenTheme.Dark)!.Surface);
        ResolvedDesignTokens? none = ThemeTokenResolver.Resolve(withoutHint, ThemeTokenTheme.Dark).Tokens;
        Assert.NotNull(none);
        Assert.Null(none!.Elevation.SurfaceTintHint);

        // The built-in catalog states no preference either.
        ResolvedDesignTokens builtIn = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark).Tokens!;
        Assert.Null(builtIn.Elevation.SurfaceTintHint);

        // An explicit 1.0 asks for a fully opaque surface, 0.72 for a floor above the user's slider.
        foreach ((string hint, double? expected) in new[] { ("1.0", 1d), ("0.72", 0.72d) })
        {
            ThemeTokenDocument document = ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(
                $$$"""
                {
                  "format":"meowchan-theme","version":2,"tokens":1,
                  "meta":{"id":"example.tint","name":"Tint","version":"1.0.0"},
                  "variants":{
                    "Dark":{"surface":{"tintHint":{{{hint}}} } },
                    "Light":{"surface":{"tintHint":{{{hint}}} } }
                  }
                }
                """)).Document!;
            ResolvedDesignTokens resolved = ThemeTokenResolver.Resolve(document, ThemeTokenTheme.Dark).Tokens!;
            Assert.Equal(expected, resolved.Elevation.SurfaceTintHint);
        }
    }

    [Fact]
    public void InvalidFilesAndRejectedVariantKeepThePublishedPaletteAndTokens() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        var host = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        ThemeFileData imported = ThemeFile.Parse(Encoding.UTF8.GetBytes(Dual));
        Assert.True(host.TryApplyConfiguration(imported.Document, imported.Overrides, PersonalDesignOverrides.Empty, SystemDesignSignals.None, out _));
        var before = Assert.Single(resources.MergedDictionaries);
        ResolvedDesignTokens? beforeTokens = host.CurrentTokens(ThemeTokenTheme.Dark);

        foreach (var (old, replacement, code) in new[]
        {
            ("\"version\":2", "\"version\":3", ThemeTokenDiagnosticCode.UnsupportedFormatVersion),
            ("\"#4CC38A\"", "\"{palette.accent}\"", ThemeTokenDiagnosticCode.AliasCycle),
            ("\"scale\":0.8", "\"scale\":\"80ms\"", ThemeTokenDiagnosticCode.InvalidType),
            ("\"scale\":1.1", "\"scale\":1.4", ThemeTokenDiagnosticCode.OutOfRange),
            ("\"scale\":0.8", "\"scale\":0.8,\"future\":{\"x\":0,\"x\":1}", ThemeTokenDiagnosticCode.DuplicateKey),
        })
        {
            var failure = Assert.Throws<ThemeFileException>(() => ThemeFile.Parse(Encoding.UTF8.GetBytes(Dual.Replace(old, replacement, StringComparison.Ordinal))));
            Assert.Equal(code, failure.Diagnostic!.Code);
            Assert.Same(before, Assert.Single(resources.MergedDictionaries));
        }

        string lowContrast = Dual.Replace("\"profile\":\"subtle\"", "\"profile\":\"subtle\",\"e0\":\"#101010\"", StringComparison.Ordinal);
        ThemeFileData rejected = ThemeFile.Parse(Encoding.UTF8.GetBytes(lowContrast));
        Assert.False(host.TryApplyConfiguration(rejected.Document, rejected.Overrides, PersonalDesignOverrides.Empty, SystemDesignSignals.None, out _));
        Assert.Same(before, Assert.Single(resources.MergedDictionaries));
        Assert.Same(beforeTokens, host.CurrentTokens(ThemeTokenTheme.Dark));

        byte[] unknown = Encoding.UTF8.GetBytes(Dual.Replace("\"scale\":0.8", "\"scale\":0.8,\"future\":true", StringComparison.Ordinal));
        Assert.Contains(ThemeFile.Parse(unknown).Diagnostics, issue => issue is
            { Code: ThemeTokenDiagnosticCode.UnknownField, TokenPath: "variants.Dark.motion.future" });
    });

    [Fact]
    public async Task ConfiguredLimitsSurviveSavingAndAreUsedAtTheReadBoundary()
    {
        Config config = new() { ThemeManifestKiB = 16, ThemeTokenEntries = 64, ThemePackMiB = 2,
            ThemeFontsMiB = 1, ThemeFontFileKiB = 512, ThemeFontFiles = 2 };
        Config copy = new();
        copy.CopySettingsFieldsFrom(config.Clone());
        byte[] settings = JsonSerializer.SerializeToUtf8Bytes(copy, ConfigJsonContext.Default.Config);
        Config restored = JsonSerializer.Deserialize(settings, ConfigJsonContext.Default.Config)!;
        Assert.Equal(config.ThemeLimits, restored.ThemeLimits);

        using var atLimit = new MemoryStream(Encoding.UTF8.GetBytes(Dual.PadRight(16 * 1024)));
        Assert.NotNull((await ThemeFile.ReadAsync(atLimit, "theme.meowtheme.json", manifestLimitKiB: restored.ThemeManifestKiB)).Document);
        using var oneExtra = new MemoryStream(Encoding.UTF8.GetBytes(Dual.PadRight(16 * 1024 + 1)));
        ThemeFileException tooLarge = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFile.ReadAsync(oneExtra, "theme.meowtheme.json", manifestLimitKiB: restored.ThemeManifestKiB));
        Assert.Equal(ThemeFileError.TooLarge, tooLarge.Reason);
        string entries = string.Join(',', Enumerable.Range(0, restored.ThemeTokenEntries + 1).Select(index => $"\"c{index}\":\"#131315\""));
        using var tooMany = new MemoryStream(Encoding.UTF8.GetBytes(Dual.Replace("\"accent\":\"#4CC38A\"", entries + ",\"accent\":\"#4CC38A\"")));
        ThemeFileException tooManyEntries = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFile.ReadAsync(tooMany, "theme.meowtheme.json", tokenLimit: restored.ThemeTokenEntries));
        Assert.Equal(ThemeTokenDiagnosticCode.TooManyEntries, tooManyEntries.Diagnostic!.Code);

        var budget = new ThemePackageLimits.Budget(restored.ThemeLimits);
        Assert.False(budget.TryAdd(512 * 1024 + 1, font: true));
        Assert.True(budget.TryAdd(512 * 1024, font: true));
        Assert.True(budget.TryAdd(512 * 1024, font: true));
        Assert.False(budget.TryAdd(1, font: true));
        Assert.True(budget.TryAdd(1024 * 1024, font: false));
        Assert.False(budget.TryAdd(1, font: false));

        Config outOfRange = new() { ThemeManifestKiB = 0, ThemePackMiB = 100, ThemeFontsMiB = 100,
            ThemeFontFileKiB = 0, ThemeFontFiles = 100, ThemeTokenEntries = 0 };
        Assert.Equal(new ThemePackageLimits(16, 64, 32, 32, 128, 12), outOfRange.ThemeLimits);
    }

    [Fact]
    public void PublishedSchemaPinsTheCanonicalEnvelopeVariantsAndUserFacingBounds()
    {
        using JsonDocument schema = JsonDocument.Parse(File.ReadAllBytes(ThemePaletteTests.Root("docs/theming/theme-v2.schema.json")),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        JsonElement props = schema.RootElement.GetProperty("properties");
        JsonElement defs = schema.RootElement.GetProperty("$defs");
        Assert.Equal(DesignTokenContract.FormatVersionV2, props.GetProperty("version").GetProperty("const").GetInt32());
        Assert.Equal(DesignTokenContract.TokenCatalogVersion, props.GetProperty("tokens").GetProperty("const").GetInt32());
        Assert.Equal(new[] { "Dark", "Light" }, defs.GetProperty("variants").GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        AssertBounds("uiFont", "scale", DesignTokenBounds.TypeThemeScaleMin, DesignTokenBounds.TypeThemeScaleMax);
        AssertBounds("density", "scale", DesignTokenBounds.DensityScaleMin, DesignTokenBounds.DensityScaleMax);
        AssertBounds("surface", "tintHint", DesignTokenBounds.SurfaceTintHintMin, DesignTokenBounds.SurfaceTintHintMax);

        void AssertBounds(string section, string field, double min, double max)
        {
            JsonElement value = defs.GetProperty(section).GetProperty("properties").GetProperty(field);
            Assert.Equal(min, value.GetProperty("minimum").GetDouble());
            Assert.Equal(max, value.GetProperty("maximum").GetDouble());
        }
    }

    [Fact]
    public void PublishedSchemaAndParserAcceptTheSameFixturesAndCanonicalExports()
    {
        JsonSchema schema = ThemeSchema;
        string legacyTypography = Single.Replace("\"base\":\"Dark\"",
            """ "base":"Dark","typography":{"uiFamily":"Inter","scale":1.3},"shape":{"keepPill":true} """,
            StringComparison.Ordinal);
        foreach (string manifest in new[] { Single, legacyTypography, Dual, File.ReadAllText(ThemePaletteTests.Root("docs/theming/theme-v2.example.json")) })
        {
            using JsonDocument input = JsonDocument.Parse(manifest);
            Assert.True(schema.Evaluate(input.RootElement).IsValid, manifest);
            ThemeTokenDocument imported = Assert.IsType<ThemeTokenDocument>(ThemeFile.Parse(Encoding.UTF8.GetBytes(manifest)).Document);
            byte[] canonical = ThemeTokenDocumentFile.SerializeV2(imported);
            using JsonDocument output = JsonDocument.Parse(canonical);
            Assert.True(schema.Evaluate(output.RootElement).IsValid, Encoding.UTF8.GetString(canonical));
            Assert.NotNull(ThemeFile.Parse(canonical).Document);
        }
    }

    [Theory]
    [InlineData("\"name\":\"Compact\"", "\"name\":\"   \"", ThemeTokenDiagnosticCode.InvalidValue, "meta.name")]
    [InlineData("\"name\":\"Compact\"", "\"name\":\"\\u00A0\\u3000\"", ThemeTokenDiagnosticCode.InvalidValue, "meta.name")]
    [InlineData("\"name\":\"Compact\"", "\"name\":\"Line\\nBreak\"", ThemeTokenDiagnosticCode.InvalidValue, "meta.name")]
    [InlineData("\"version\":\"1\"", "\"version\":\" \"", ThemeTokenDiagnosticCode.InvalidValue, "meta.version")]
    [InlineData("\"id\":\"example.compact\"", "\"id\":\"example..compact\"", ThemeTokenDiagnosticCode.InvalidValue, "meta.id")]
    [InlineData("\"tokens\":1", "\"tokens\":2", ThemeTokenDiagnosticCode.UnsupportedTokenCatalogVersion, "tokens")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"variants\":{\"Dark\":{},\"Light\":{}}", ThemeTokenDiagnosticCode.InvalidValue, "$")]
    [InlineData("\"base\":\"Dark\"", "\"variants\":{\"Dark\":{}}", ThemeTokenDiagnosticCode.InvalidValue, "variants")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"type\":{},\"typography\":{}", ThemeTokenDiagnosticCode.InvalidValue, "type")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"type\":{\"ui\":{\"source\":\"family\",\"family\":\"   \"}}", ThemeTokenDiagnosticCode.InvalidValue, "type.ui.family")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"type\":{\"ui\":{\"source\":\"family\"}}", ThemeTokenDiagnosticCode.InvalidValue, "type.ui.family")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"typography\":{\"uiFamily\":\"path/Inter\"}", ThemeTokenDiagnosticCode.InvalidValue, "typography.uiFamily")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"density\":{\"scale\":1.26}", ThemeTokenDiagnosticCode.OutOfRange, "density.scale")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"Dark\",\"motion\":{\"scale\":\"80ms\"}", ThemeTokenDiagnosticCode.InvalidType, "motion.scale")]
    public void PublishedSchemaAndParserRejectInvalidContractValues(string original, string replacement,
        ThemeTokenDiagnosticCode error, string path)
    {
        string manifest = Single.Replace(original, replacement, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(manifest);
        Assert.False(ThemeSchema.Evaluate(document.RootElement).IsValid, manifest);
        ThemeFileException rejected = Assert.Throws<ThemeFileException>(() => ThemeFile.Parse(Encoding.UTF8.GetBytes(manifest)));
        Assert.Equal(error, rejected.Diagnostic!.Code);
        Assert.Equal(path, rejected.Diagnostic.TokenPath);
    }

    internal static JsonSchema ThemeSchema => Schema.Value;
}
