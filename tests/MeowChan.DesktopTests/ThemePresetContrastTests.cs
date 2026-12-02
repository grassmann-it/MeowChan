using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class ThemePresetContrastTests
{
    [Theory]
    [InlineData("Dark", "Dark", "#000000")]
    [InlineData("Oled", "Dark", "#000000")]
    [InlineData("Sepia", "Light", "#EBD8AE")]
    public void WorkspaceStatesUseReadableTextAndBoundaries(string preference, string baseTheme, string canvas)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(baseTheme);
        ThemeVariant variant = ThemePreference.Variant(preference);
        Assert.Equal(theme, ThemeRuntime.Base(variant));
        ThemePaletteBase basis = ThemePaletteTests.Base(theme);
        ThemePalette palette = variant == ThemePreference.SepiaVariant ? WorkspaceThemePresets.BuildSepia(basis) : ThemePalette.Build(basis);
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
    public void TheLegacyOledPreferenceUsesEditableDarkAndSepiaKeepsItsOwnColors()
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
        Assert.Equal(Color.Parse("#000000"), Lookup("Workspace.Background", migrated));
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
    }

    private static void Check(IReadOnlyDictionary<string, string> colors, string foreground, string background, double minimum, string? scheme = null)
    {
        double ratio = ContrastRules.Contrast(colors[foreground], colors[background]);
        Assert.True(ratio >= minimum, $"{scheme} {foreground} {colors[foreground]} on {background} {colors[background]}: {ratio:F2} < {minimum:F1}");
    }
}
