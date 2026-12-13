using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ThemePresetContrastTests
{
    [Theory]
    [InlineData("Dark", "Dark", "#1A1A1D")]
    [InlineData("Oled", "Dark", "#1A1A1D")]
    [InlineData("Sepia", "Light", "#EBD8AE")]
    [InlineData("ClassicDark", "Dark", "#000000")]
    [InlineData("ClassicLight", "Light", "#E3DFD8")]
    public void WorkspaceStatesUseReadableTextAndBoundaries(string preference, string baseTheme, string canvas)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(baseTheme);
        ThemeVariant variant = ThemePreference.Variant(preference);
        Assert.Equal(theme, ThemeRuntime.Base(variant));
        ThemePaletteBase basis = ThemePaletteTests.Base(theme);
        ThemePalette palette = ThemePreference.IsFixedPalette(preference)
            ? WorkspaceThemePresets.BuildFixed(basis, ThemePreference.Normalize(preference)) : ThemePalette.Build(basis);
        Assert.Empty(ThemeCustomization.CheckContrast(palette).Errors);
        IReadOnlyDictionary<string, string> colors = palette.ToContrastPalette().Values;
        Assert.Equal(canvas, colors["Workspace.Background"]);

        Check(colors, "MenuItemPointeroverForeground", "MenuItemPointeroverBackground", 4.5);
        Check(colors, "ListBoxItemPointeroverForeground", "ListBoxItemPointeroverBackground", 4.5);
        Check(colors, "ListBoxItemSelectedForeground", "ListBoxItemSelectedPointeroverBackground", 4.5);
        Check(colors, "Workspace.Text", "DataGridRowSelectedPointeroverBackground", 4.5);
        Check(colors, "Workspace.Text", "DataGridRowPointeroverBackground", 4.5);
        Check(colors, "ComboBoxItemSelectedForeground", "ComboBoxItemSelectedBackground", 4.5);
        Check(colors, "DataGridCellFocusBorderBrush", "DataGridRowSelectedBackground", 3);
        Check(colors, "TextBoxFocusBorderBrush", "ComboBoxSelectorFocusBackground", 3);
        Check(colors, "Workspace.CardEdge", "Workspace.Background", 3);

        // Notices put regular text inside a tinted frame and use the tone for its outline and inline status text.
        foreach (string tone in new[] { "Warning", "Error", "Success" })
        {
            Check(colors, "Workspace.Text", "Workspace." + tone + "Surface", 4.5);
            Check(colors, "Workspace." + tone, "Workspace." + tone + "Surface", 4.5);
            Check(colors, "Workspace." + tone, "Workspace.Hover", 4.5);
            Check(colors, "Workspace." + tone, "Workspace.AccentSurface", 4.5);
        }

        Check(colors, "Reader.OnLink", "Reader.Link", 4.5);
        foreach (string surface in new[] { "Reader.Canvas", "Reader.Card", "Reader.Selected", "Reader.Code", "Reader.Spoiler" })
        {
            Check(colors, "Reader.Link", surface, 4.5);
        }
    }

    [Fact]
    public void ClassicSchemesUseTheirOwnPostSurfacesForEveryTextState()
    {
        Assert.Equal(new[] { "Yotsuba", "Yotsuba B", "Futaba", "Tomorrow", "Photon" }, ReaderPalette.Presets.Select(preset => preset.Name));
        foreach (ReaderPalette preset in ReaderPalette.Presets)
        {
            IReadOnlyDictionary<string, string> colors = preset.Colors();
            Assert.NotEqual(colors["Reader.Selected"], colors["Reader.Card"]);
            Assert.NotEqual(colors["Reader.HoverCard"], colors["Reader.Card"]);
            Assert.Equal(ThemeTokens.ForTheme(ThemeTokenTheme.Dark).Mirrors.Keys.Where(key => key.StartsWith("Reader.", StringComparison.Ordinal)).Order(),
                colors.Keys.Order());

            foreach (string surface in new[] { "Canvas", "Card", "Selected", "Hover", "Code", "Spoiler" })
            {
                foreach (string foreground in new[] { "Text", "Muted", "Author", "Link", "Greentext", "Error" })
                    Check(colors, "Reader." + foreground, "Reader." + surface, 4.5, preset.Name);
                Check(colors, "Reader.Link", "Reader." + surface, 3, preset.Name);
                Check(colors, "Reader.Border", "Reader." + surface, 3, preset.Name);
                Check(colors, "Reader.Warning", "Reader." + surface, 3, preset.Name);
            }
            Check(colors, "Reader.Edge", "Reader.Canvas", 3, preset.Name);
            Check(colors, "Reader.OnLink", "Reader.Link", 4.5, preset.Name);
        }
    }

    [Fact]
    public void ReaderSpoilerOutlinesAndBothFavoriteStatesReadAcrossAppAndClassicSchemes()
    {
        foreach (ReaderPalette scheme in ReaderPalette.Presets) CheckMarks(scheme.Colors(), scheme.Name);
        foreach (ThemeTokenTheme theme in Enum.GetValues<ThemeTokenTheme>())
        {
            ThemePaletteBase basis = ThemePaletteTests.Base(theme);
            CheckMarks(ThemePalette.Build(basis).ToContrastPalette().Values, theme.ToString());
            if (theme == ThemeTokenTheme.Light)
                CheckMarks(WorkspaceThemePresets.BuildSepia(basis).ToContrastPalette().Values, "Sepia");
        }

        static void CheckMarks(IReadOnlyDictionary<string, string> colors, string name)
        {
            foreach (string backdrop in new[] { "Reader.Canvas", "Reader.Card", "Reader.Selected", "Reader.Hover", "Reader.HoverCard" })
            {
                Check(colors, "Reader.Border", backdrop, 3, name);
                Check(colors, "Reader.Text", backdrop, 3, name);
                Check(colors, "Reader.Favorite", backdrop, 3, name);
            }
            Check(colors, "Reader.Border", "Reader.Spoiler", 3, name);
        }
    }

    [Fact]
    public void TheLegacyOledPreferenceUsesEditableDarkAndSepiaKeepsItsOwnColors() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        var host = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);
        Color Lookup(string key, ThemeVariant variant)
        {
            Assert.True(resources.TryGetResource(key, variant, out object? value));
            return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        }

        ThemeVariant migrated = ThemePreference.Variant("OLED");
        Assert.Equal(ThemeVariant.Dark, migrated);
        Assert.Equal(ThemeVariant.Default, ThemePreference.Variant("System"));
        Assert.Equal(Color.Parse("#1A1A1D"), Lookup("Workspace.Background", migrated));
        Assert.Equal(Color.Parse("#82B3FF"), Lookup("Workspace.Accent", migrated));
        Color sepia = Lookup("Workspace.Accent", ThemePreference.SepiaVariant);
        Color custom = Color.Parse("#5EC793");
        ThemeColorOverrides colors = ThemeColorOverrides.Empty
            .WithRole(ThemeTokenTheme.Dark, ThemeUserColors.Accent, custom)
            .WithRole(ThemeTokenTheme.Dark, ThemeUserColors.Favorite, Color.Parse("#F283A8"));
        Assert.True(host.ApplyOverrides(colors).Accepted);
        Assert.Equal(custom, Lookup("Workspace.Accent", ThemeVariant.Dark));
        Assert.Equal(custom, Lookup("ButtonSolidPrimaryBackground", migrated));
        Assert.Equal(sepia, Lookup("ButtonSolidPrimaryBackground", ThemePreference.SepiaVariant));
        Assert.Equal(custom, Lookup("Reader.Link", migrated));
        Assert.Equal(Color.Parse("#F283A8"), Lookup("Reader.Favorite", migrated));
        Assert.Equal(sepia, Lookup("Reader.Link", ThemePreference.SepiaVariant));
        Assert.NotEqual(Lookup("Workspace.Card", ThemeVariant.Light), Lookup("Workspace.Card", ThemePreference.SepiaVariant));
    });

    [Theory]
    [InlineData(ThemePreference.Dark, "Dark")]
    [InlineData(ThemePreference.Light, "Light")]
    [InlineData(ThemePreference.ClassicDark, "Dark")]
    [InlineData(ThemePreference.ClassicLight, "Light")]
    [InlineData(ThemePreference.Sepia, "Light")]
    public void SavedAndSystemAccentUpdateThePublishedResources(string preference, string baseTheme) => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        var host = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(baseTheme);
        ThemeVariant variant = ThemePreference.Variant(preference);

        Color Lookup(string key)
        {
            Assert.True(resources.TryGetResource(key, variant, out object? value));
            return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        }

        host.ApplyOverrides(ThemeColorOverrides.Empty);
        Color surface = Lookup("Workspace.Background");
        Color original = Lookup("Workspace.Accent");
        Color own = Color.Parse(theme == ThemeTokenTheme.Dark ? "#5EC793" : "#6F2876");
        var overrides = ThemeColorOverrides.Empty.WithRole(theme, ThemeUserColors.Accent, own);
        Assert.True(host.ApplyOverrides(overrides).Accepted);
        Color saved = Lookup("Workspace.Accent");
        Assert.NotEqual(original, saved);
        AssertAccentContrast();

        host.ApplyOverrides(overrides, Color.Parse("#D93748"));
        Assert.NotEqual(saved, Lookup("Workspace.Accent"));
        AssertAccentContrast();
        if (ThemePreference.IsFixedPalette(preference)) Assert.Equal(surface, Lookup("Workspace.Background"));

        host.ApplyOverrides(overrides);
        Assert.Equal(saved, Lookup("Workspace.Accent"));

        void AssertAccentContrast() => Assert.True(ContrastRules.Contrast(
            ThemeColorMath.Format(Lookup("Workspace.OnAccent")), ThemeColorMath.Format(Lookup("Workspace.Accent"))) >= 4.5);
    });

    // Klassisch is the look from before the UIX-01 surface ladder, kept as two fixed themes: every colour of the former Dark and Light
    // dictionaries comes back, including the derived states, and only the one reviewed pinned scroll-thumb hover differs from its rule.
    [Theory]
    [InlineData(ThemePreference.ClassicDark, "Dark")]
    [InlineData(ThemePreference.ClassicLight, "Light")]
    public void KlassischKeepsTheFormerLookExactly(string preference, string baseTheme)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(baseTheme);
        ThemePalette classic = WorkspaceThemePresets.BuildClassic(ThemePaletteTests.Base(theme), preference);
        ThemePalette ladder = ThemePalette.Build(ThemePaletteTests.Base(theme));
        Assert.Equal(ladder.Colors.Keys.Order(StringComparer.Ordinal), classic.Colors.Keys.Order(StringComparer.Ordinal));
        string[] expected = theme == ThemeTokenTheme.Dark
            ? ["Workspace.Background=#000000", "Workspace.Panel=#101014", "Workspace.Raised=#161619", "Workspace.Card=#101013", "Workspace.Overlay=#17171B",
               "Workspace.Hover=#272730", "Workspace.Text=#F2F1F6", "Workspace.Muted=#AAA9B7", "Workspace.AccentSurface=#202B41", "Workspace.CardEdge=#666676",
               "Workspace.Scrim=#66000000", "Workspace.ProgressTrack=#474754", "Workspace.SegmentPressed=#2F2F38", "ButtonDefaultDisabledBorderBrush=#4B4B55",
               "Workspace.MediaBarScrim=#E6080608", "Workspace.ToolbarToggleSurface=#202B41"]
            : ["Workspace.Background=#E3DFD8", "Workspace.Panel=#EFECE6", "Workspace.Raised=#DBD5CB", "Workspace.Card=#FAF7F1", "Workspace.Overlay=#EFECE6",
               "Workspace.Hover=#D2CABE", "Workspace.Text=#1A1A1A", "Workspace.Muted=#575148", "Workspace.AccentSurface=#E7D4BE", "Workspace.CardEdge=#726858",
               "Workspace.Scrim=#66000000", "Workspace.SegmentPressed=#CAC2B6", "ScrollBarThumbPointeroverForeground=#575148",
               "Workspace.MediaBarScrim=#E6FAF7F1", "Workspace.ToolbarToggleSurface=#7D7367"];
        foreach (string pair in expected)
        {
            string[] parts = pair.Split('=');
            Assert.Equal(parts[1], ThemePalette.Hex(classic.Colors[parts[0]]));
        }
        Assert.Empty(ThemeCustomization.CheckContrast(classic).Errors);
        Assert.Empty(ContrastRules.Check(classic.ToContrastPalette()));
    }

    [Fact]
    public void TheClassicThemesKeepTheirOwnSurfacesAndShareTheSavedAccent() => BooruComponentDispatcher.Run(() =>
    {
        Assert.Equal(ThemeTokenTheme.Dark, ThemeRuntime.Base(ThemePreference.Variant(ThemePreference.ClassicDark)));
        Assert.Equal(ThemeTokenTheme.Light, ThemeRuntime.Base(ThemePreference.Variant(ThemePreference.ClassicLight)));
        Assert.True(ThemePreference.IsDark(ThemePreference.Variant("classicdark")));
        Assert.False(ThemePreference.IsDark(ThemePreference.Variant("CLASSICLIGHT")));
        Assert.All(new[] { ThemePreference.Sepia, ThemePreference.ClassicDark, ThemePreference.ClassicLight }, preference => Assert.True(ThemePreference.IsFixedPalette(preference)));
        Assert.All(new[] { ThemePreference.Light, ThemePreference.Dark, ThemePreference.System, "OLED" }, preference => Assert.False(ThemePreference.IsFixedPalette(preference)));

        var resources = new ResourceDictionary();
        var host = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);
        Color Lookup(string key, ThemeVariant variant)
        {
            Assert.True(resources.TryGetResource(key, variant, out object? value));
            return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        }
        Assert.Equal(Color.Parse("#1A1A1D"), Lookup("Workspace.Background", ThemeVariant.Dark));
        Assert.Equal(Color.Parse("#000000"), Lookup("Workspace.Background", ThemePreference.ClassicDarkVariant));
        Assert.Equal(Color.Parse("#E3DFD8"), Lookup("Workspace.Background", ThemePreference.ClassicLightVariant));
        Assert.Equal(Color.Parse("#F6F5F2"), Lookup("Workspace.Background", ThemeVariant.Light));
        // The saved accent applies to both Dark palettes and keeps their surfaces distinct.
        ThemeColorOverrides colors = ThemeColorOverrides.Empty.WithRole(ThemeTokenTheme.Dark, ThemeUserColors.Accent, Color.Parse("#5EC793"));
        Assert.True(host.ApplyOverrides(colors).Accepted);
        Assert.Equal(Color.Parse("#5EC793"), Lookup("Workspace.Accent", ThemeVariant.Dark));
        Assert.Equal(Color.Parse("#5EC793"), Lookup("Workspace.Accent", ThemePreference.ClassicDarkVariant));
        Assert.Equal(Color.Parse("#000000"), Lookup("Workspace.Background", ThemePreference.ClassicDarkVariant));
        Assert.Same(host.Current(ThemePreference.ClassicDarkVariant), host.Current(ThemePreference.ClassicDarkVariant));
        Assert.NotSame(host.Current(ThemeVariant.Dark), host.Current(ThemePreference.ClassicDarkVariant));
    });

    private static void Check(IReadOnlyDictionary<string, string> colors, string foreground, string background, double minimum, string? scheme = null)
    {
        double ratio = ContrastRules.Contrast(colors[foreground], colors[background]);
        Assert.True(ratio >= minimum, $"{scheme} {foreground} {colors[foreground]} on {background} {colors[background]}: {ratio:F2} < {minimum:F1}");
    }
}
