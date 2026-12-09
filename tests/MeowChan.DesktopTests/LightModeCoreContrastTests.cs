using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>
/// r36-lightmode-core: WCAG AA/AAA contrast and general theming verification across Light, Dark,
/// fixed presets (Sepia, ClassicDark, ClassicLight), all six Theme Studio accent presets, and OS High Contrast.
/// Palette checks use plain ResourceDictionaries on an owned dispatcher where transitions are published.
/// </summary>
[Collection("Avalonia global state")]
public sealed class LightModeCoreContrastTests
{
    private static ThemeRuntimeHost NewHost(ResourceDictionary resources) =>
        new(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));

    private static ResourceDictionary ThemeDictionary(ResourceDictionary resources, ThemeVariant variant)
    {
        var merged = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        return Assert.IsType<ResourceDictionary>(merged.ThemeDictionaries[variant]);
    }

    private static IEnumerable<(string Name, ThemePalette Palette)> AllBundledPalettes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", ThemePalette.Build(dark));
        yield return ("Light", ThemePalette.Build(light));
        yield return (ThemePreference.ClassicDark, WorkspaceThemePresets.BuildClassic(dark, ThemePreference.ClassicDark));
        yield return (ThemePreference.ClassicLight, WorkspaceThemePresets.BuildClassic(light, ThemePreference.ClassicLight));
        yield return (ThemePreference.Sepia, WorkspaceThemePresets.BuildSepia(light));
        yield return (WorkspaceThemePresets.HighContrastDark, WorkspaceThemePresets.BuildHighContrast(dark));
        yield return (WorkspaceThemePresets.HighContrastLight, WorkspaceThemePresets.BuildHighContrast(light));

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            ThemeColorOverrides overrides = ThemeAccentPresets.Apply(ThemeColorOverrides.Empty, preset,
                theme => (theme == ThemeTokenTheme.Dark ? dark : light).Colors["Workspace.Accent"]);
            foreach (ThemePaletteBase basis in new[] { dark, light })
            {
                ThemePreview preview = ThemeCustomization.Preview(basis, overrides.ColorsFor(basis.Theme));
                Assert.True(preview.Accepted, $"{basis.Theme}/{preset.Id} must pass the base contrast gate.");
                yield return ($"{basis.Theme}/{preset.Id}", preview.Palette);
            }
        }
    }

    [Fact]
    public void SemanticBrushesPassWcagAaAcrossAllBundledPresetsAccentsAndHighContrast()
    {
        int count = 0;
        foreach (var (name, palette) in AllBundledPalettes())
        {
            count++;
            IReadOnlyList<ContrastFailure> failures = ContrastRules.CheckSemantic(palette.ToContrastPalette());
            Assert.True(failures.Count == 0,
                $"{name} failed semantic WCAG AA checks:\n" + string.Join("\n", failures.Select(f =>
                    $"  {f.Rule.Foreground} on {f.Rule.Background} = {f.Ratio:0.00}:1 (needs {f.Rule.Minimum:0.0}:1)")));
        }
        Assert.Equal(19, count);
    }

    [Fact]
    public void MediaOverlayScrimsKeepWhiteTextReadableOverPureBlackAndPureWhite()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ThemePalette[] palettes =
        [
            ThemePalette.Build(dark),
            ThemePalette.Build(light),
            WorkspaceThemePresets.BuildHighContrast(dark),
            WorkspaceThemePresets.BuildHighContrast(light),
        ];

        string[] scrimKeys =
        [
            WorkspaceTokens.MediaOverlayScrim,
            WorkspaceTokens.MediaOverlayScrimHover,
            WorkspaceTokens.MediaOverlayScrimPressed,
        ];

        foreach (ThemePalette palette in palettes)
        {
            string fg = ThemePalette.Hex(palette.Colors[WorkspaceTokens.OnMediaOverlayScrim]);
            foreach (string scrimKey in scrimKeys)
            {
                string scrim = ThemePalette.Hex(palette.Colors[scrimKey]);
                foreach (string under in new[] { "#000000", "#FFFFFF" })
                {
                    string composite = ContrastRules.CompositeOver(scrim, under);
                    double ratio = ContrastRules.Contrast(fg, composite);
                    Assert.True(ratio >= 4.5,
                        $"{palette.Theme}: {scrimKey} ({scrim}) over {under} -> {composite} vs {fg} = {ratio:0.00}:1 (< 4.5:1).");
                }
            }
        }
    }

    [Fact]
    public void LoadingPlaceholderRemainsVisibleAgainstCardInLightAndDark()
    {
        foreach (var (name, palette) in AllBundledPalettes())
        {
            Color placeholder = palette.Colors[WorkspaceTokens.LoadingPlaceholder];
            Color shimmer = palette.Colors[WorkspaceTokens.LoadingShimmerHighlight];
            Color card = palette.Colors["Workspace.Card"];
            double cardContrast = ContrastRules.Contrast(ThemePalette.Hex(placeholder), ThemePalette.Hex(card));
            double minimum = palette.Theme == ThemeTokenTheme.Light ? 1.20 : 1.10;
            Assert.True(cardContrast >= minimum,
                $"{name}: LoadingPlaceholder ({ThemePalette.Hex(placeholder)}) on Card ({ThemePalette.Hex(card)}) = {cardContrast:0.00}:1 (< {minimum:0.00}:1).");
            Assert.NotEqual(placeholder, shimmer);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DesignTokensTertiaryTextMeetsWcagAaOnEveryElevationSurface(bool light)
    {
        ThemeTokenTheme theme = light ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
        ElevationTokens elevation = DesignTokenCatalog.BuiltIn(theme).Elevation;
        string tertiary = ThemePalette.Hex(elevation.TextTertiary);
        foreach (ElevationLevel level in Enum.GetValues<ElevationLevel>())
        {
            string surface = ThemePalette.Hex(elevation.FillOf(level));
            double ratio = ContrastRules.Contrast(tertiary, surface);
            Assert.True(ratio >= 4.5, $"{theme}: TextTertiary ({tertiary}) on {level} ({surface}) = {ratio:0.00}:1 (< 4.5:1).");
        }
    }

    [Fact]
    public void HighContrastModePublishesWcagAaaPalettesFlattensShadowsAndForcesOpaqueMaterial() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);

        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
            new SystemDesignSignals(HighContrast: true), out _));
        Assert.True(host.IsHighContrast);

        ThemeVariant[] allVariants =
        [
            ThemeVariant.Dark, ThemeVariant.Light,
            ThemePreference.SepiaVariant, ThemePreference.ClassicDarkVariant, ThemePreference.ClassicLightVariant,
        ];
        string[] surfaces = ["Workspace.Background", "Workspace.Panel", "Workspace.Card", "Workspace.Overlay"];

        foreach (ThemeVariant variant in allVariants)
        {
            ResourceDictionary dict = ThemeDictionary(resources, variant);
            Color ColorOf(string key) => Assert.IsType<SolidColorBrush>(dict[key]).Color;

            foreach (string surface in surfaces)
            {
                string bg = ThemePalette.Hex(ColorOf(surface));
                foreach (string textKey in new[] { "Workspace.Text", "Workspace.Muted", WorkspaceTokens.SubtleText })
                {
                    double ratio = ContrastRules.Contrast(ThemePalette.Hex(ColorOf(textKey)), bg);
                    Assert.True(ratio >= 7.0, $"HighContrast {variant}: {textKey} on {surface} = {ratio:0.00}:1 (< 7.0:1 AAA).");
                }
                foreach (string markKey in new[] { "Workspace.Accent", WorkspaceTokens.FocusRing, "Workspace.ControlBorder", "Workspace.Error", "Workspace.Success", "Workspace.Warning" })
                {
                    double ratio = ContrastRules.Contrast(ThemePalette.Hex(ColorOf(markKey)), bg);
                    Assert.True(ratio >= 4.5, $"HighContrast {variant}: {markKey} on {surface} = {ratio:0.00}:1 (< 4.5:1).");
                }
            }

            // Crisp opaque contours & hairlines; zero shadows.
            Assert.Equal(ColorOf("Workspace.ControlBorder"), ColorOf(DesignTokenKeys.ElevationE4Contour));
            Assert.Equal(ColorOf("Workspace.ControlBorder"), ColorOf(DesignTokenKeys.LineStrong));
            Assert.Equal(ColorOf("Workspace.Border"), ColorOf(DesignTokenKeys.LineSubtle));
            foreach (string shadowKey in ThemePalette.ShadowKeys)
                Assert.Equal(0, Assert.IsType<BoxShadows>(dict[shadowKey]).Count);
        }

        foreach (ThemeTokenTheme theme in new[] { ThemeTokenTheme.Dark, ThemeTokenTheme.Light })
        {
            ElevationTokens elevation = host.CurrentTokens(theme)!.Elevation;
            Assert.Equal(ElevationProfile.Flat, elevation.Profile);
            Assert.Equal(1.0, elevation.SurfaceTintHint);
        }

        // Leaving High Contrast restores standard shadows and non-HC surfaces cleanly.
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
            SystemDesignSignals.None, out _));
        Assert.False(host.IsHighContrast);
        Assert.Equal(ElevationProfile.Standard, host.CurrentTokens(ThemeTokenTheme.Light)!.Elevation.Profile);
        Assert.True(Assert.IsType<BoxShadows>(ThemeDictionary(resources, ThemeVariant.Dark)[WorkspaceTokens.ShadowPopup]).Count > 0);
    });

    [Fact]
    public void CustomAccentAndPresetPalettesSyncSemanticBrushesElevationTokensAndGlows() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);
        Color darkGreen = Color.Parse("#4CC38A");
        Color lightGreen = Color.Parse("#1C5C36");
        ThemeColorOverrides overrides = ThemeColorOverrides.Empty
            .WithSeed(ThemeTokenTheme.Dark, "Workspace.Accent", darkGreen)
            .WithSeed(ThemeTokenTheme.Light, "Workspace.Accent", lightGreen);

        Assert.True(host.TryApplyConfiguration(null, overrides,
            new PersonalDesignOverrides(ElevationProfile: ElevationProfile.Standard), SystemDesignSignals.None, out _));

        foreach (var (variant, accent) in new[] { (ThemeVariant.Dark, darkGreen), (ThemeVariant.Light, lightGreen) })
        {
            ResourceDictionary dict = ThemeDictionary(resources, variant);
            Assert.Equal(accent, Assert.IsType<SolidColorBrush>(dict[WorkspaceTokens.AccentButtonBackground]).Color);
            Assert.Equal(accent, Assert.IsType<SolidColorBrush>(dict[WorkspaceTokens.FocusRing]).Color);
            Assert.Equal(accent, Assert.IsType<SolidColorBrush>(dict[WorkspaceTokens.SelectionBorder]).Color);
            Assert.Equal(accent, Assert.IsType<SolidColorBrush>(dict[WorkspaceTokens.StatusWatchingBorder]).Color);
            Assert.Equal(accent, Assert.IsType<SolidColorBrush>(dict[WorkspaceTokens.StatsNetwork]).Color);

            // Standard profile preserves accent-re-tinted FX-11 glows rather than clobbering them with black E4 shadows.
            BoxShadows focusGlow = Assert.IsType<BoxShadows>(dict[WorkspaceTokens.ShadowFocusGlow]);
            BoxShadows hoverGlow = Assert.IsType<BoxShadows>(dict[WorkspaceTokens.ShadowHoverGlow]);
            Assert.Equal((accent.R, accent.G, accent.B), (focusGlow[0].Color.R, focusGlow[0].Color.G, focusGlow[0].Color.B));
            Assert.Equal((accent.R, accent.G, accent.B), (hoverGlow[0].Color.R, hoverGlow[0].Color.G, hoverGlow[0].Color.B));
        }

        // Fixed presets (Sepia, ClassicDark, ClassicLight) synchronize Elevation E1..E4 and TextRole tokens.
        foreach (ThemeVariant presetVariant in new[] { ThemePreference.SepiaVariant, ThemePreference.ClassicDarkVariant, ThemePreference.ClassicLightVariant })
        {
            ResourceDictionary dict = ThemeDictionary(resources, presetVariant);
            Color bg = Assert.IsType<SolidColorBrush>(dict["Workspace.Background"]).Color;
            Color panel = Assert.IsType<SolidColorBrush>(dict["Workspace.Panel"]).Color;
            Color card = Assert.IsType<SolidColorBrush>(dict["Workspace.Card"]).Color;
            Color text = Assert.IsType<SolidColorBrush>(dict["Workspace.Text"]).Color;
            Color muted = Assert.IsType<SolidColorBrush>(dict["Workspace.Muted"]).Color;
            Color tertiary = Assert.IsType<SolidColorBrush>(dict[DesignTokenKeys.TextTertiary]).Color;

            Assert.Equal(bg, Assert.IsType<SolidColorBrush>(dict[DesignTokenKeys.ElevationE1]).Color);
            Assert.Equal(panel, Assert.IsType<SolidColorBrush>(dict[DesignTokenKeys.ElevationE2]).Color);
            Assert.Equal(card, Assert.IsType<SolidColorBrush>(dict[DesignTokenKeys.ElevationE3]).Color);
            Assert.Equal(text, Assert.IsType<SolidColorBrush>(dict[DesignTokenKeys.TextPrimary]).Color);
            Assert.Equal(muted, Assert.IsType<SolidColorBrush>(dict[DesignTokenKeys.TextSecondary]).Color);
            Assert.True(ContrastRules.Contrast(ThemePalette.Hex(tertiary), ThemePalette.Hex(panel)) >= 4.5,
                $"{presetVariant}: synchronized TextRole.Tertiary must stay >= 4.5:1 on Panel.");
        }
    });

    [Fact]
    public void HeaderTitleTypographyScalesWithPersonalTextScale() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty,
            new PersonalDesignOverrides(TypePersonalScale: 1.3), SystemDesignSignals.None, out _));

        ResourceDictionary light = ThemeDictionary(resources, ThemeVariant.Light);
        double titleSize = Assert.IsType<double>(light["Workspace.Text.Title"]);
        double headerTitleSize = Assert.IsType<double>(light["Workspace.Text.HeaderTitle"]);
        double titleLineHeight = Assert.IsType<double>(light["Workspace.LineHeight.Title"]);
        double headerLineHeight = Assert.IsType<double>(light["Workspace.LineHeight.HeaderTitle"]);

        Assert.Equal(titleSize, headerTitleSize);
        Assert.Equal(titleLineHeight, headerLineHeight);
        Assert.True(headerTitleSize > 18.0, $"Scaled HeaderTitle should exceed 18 DIP, got {headerTitleSize}.");
    });

    [Fact]
    public void ClassicDarkVariantIsRecognizedAsDarkForWindowMaterial()
    {
        Assert.True(ThemePreference.IsDark(ThemeVariant.Dark));
        Assert.True(ThemePreference.IsDark(ThemePreference.ClassicDarkVariant));
        Assert.False(ThemePreference.IsDark(ThemeVariant.Light));
        Assert.False(ThemePreference.IsDark(ThemePreference.ClassicLightVariant));
        Assert.False(ThemePreference.IsDark(ThemePreference.SepiaVariant));
    }
}
