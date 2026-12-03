using System.Text;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class ExternalThemeFileTests
{
    // Five RGB values from BreezeDark.colors v6.7.5. The fixture uses an independent display name.
    private const string Kde = """
        [Colors:Window]
        BackgroundNormal=32,35,38
        [Colors:View]
        BackgroundNormal=20,22,24
        ForegroundNormal=252,252,252
        ForegroundInactive=161,169,177
        [Colors:Selection]
        BackgroundNormal=61,174,233
        [General]
        Name=Example KDE Dark
        Name[de]=Beispiel
        [ColorEffects:Inactive]
        Color=1,2,3
        """;

    // Five mapped colors from the Ayu Dark palette. Other slots use fixture values.
    private const string Base16 = """
        system: "base16"
        name: "Example Base16 Dark"
        author: "Fixture #1"
        variant: "dark"
        palette:
          base00: "#0b0e14"
          base01: "#131721"
          base02: "#010102"
          base03: "#010103"
          base04: "#bfbdb6"
          base05: "#e6e1cf"
          base06: "#010106"
          base07: "#010107"
          base08: "#010108"
          base09: "#010109"
          base0A: "#01010A"
          base0B: "#01010B"
          base0C: "#01010C"
          base0D: "#59c2ff"
          base0E: "#01010E"
          base0F: "#01010F"
        """;

    [Fact]
    public async Task KdeMapsFiveRolesAndRunsTheExistingContrastPreview()
    {
        ThemeFileData imported = await ReadAsync("\uFEFF" + Kde, "test.COLORS");
        Assert.Equal("Example KDE Dark", imported.Name);
        Assert.Equal(ThemeImportOrigin.Kde, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Equal(["#3DAEE9", "#141618", "#A1A9B1", "#202326", "#FCFCFC"], MappedColors(imported));
        ThemePreview preview = Preview(imported);
        Assert.True(preview.Accepted);
        Assert.Contains(preview.Contrast.Warnings, warning => warning.Foreground == "Workspace.ProgressTrack");
    }

    [Fact]
    public async Task KdeInfersLightWhenTheTextIsDarkerAndUsesTheFileNameWhenNeeded()
    {
        string light = Kde.Replace("20,22,24", "230,231,232", StringComparison.Ordinal)
            .Replace("252,252,252", "10,11,12", StringComparison.Ordinal)
            .Replace("Name=Example KDE Dark", "# no name", StringComparison.Ordinal);
        ThemeFileData imported = await ReadAsync(light, "Example KDE Light.colors");
        Assert.Equal("Example KDE Light", imported.Name);
        Assert.Equal(ThemeTokenTheme.Light, imported.BaseTheme);
        Assert.Empty(imported.Overrides.Dark);
    }

    [Fact]
    public async Task Base16MapsFiveRolesAndRoundTripsThroughNativeJson()
    {
        ThemeFileData imported = await ReadAsync(Base16, "test.yml");
        Assert.Equal("Example Base16 Dark", imported.Name);
        Assert.Equal(ThemeImportOrigin.Base16, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Equal(["#59C2FF", "#0B0E14", "#BFBDB6", "#131721", "#E6E1CF"], MappedColors(imported));
        Assert.Empty(Preview(imported).Contrast.All);

        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd(imported.Name, imported.BaseTheme,
            imported.Overrides, out _, out UserTheme? theme));
        Assert.NotNull(theme);
        using var native = new MemoryStream(ThemeFile.Serialize(theme), writable: false);
        ThemeFileData roundTripped = await ThemeFile.ReadAsync(native, "example.theme.json");
        Assert.Null(roundTripped.Origin);
        Assert.Equal(imported.Overrides, roundTripped.Overrides);
        Assert.Equal(imported.BaseTheme, roundTripped.BaseTheme);
    }

    [Fact]
    public async Task Base16HonorsTheDeclaredVariantAndLegacyInfersIt()
    {
        ThemeFileData declared = await ReadAsync(Base16.Replace("\"dark\"", "\"light\"", StringComparison.Ordinal), "test.yaml");
        Assert.Equal(ThemeTokenTheme.Light, declared.BaseTheme);
        Assert.Empty(declared.Overrides.Dark);

        ThemeFileData inferred = await ReadAsync(Base16.Replace("variant: \"dark\"", "# inferred", StringComparison.Ordinal), "test.yaml");
        Assert.Equal(ThemeImportOrigin.Base16Inferred, inferred.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, inferred.BaseTheme);

        string flat = "scheme: 'Example''s legacy theme' # example\n"
            + string.Join('\n', Base16.Split('\n').Skip(5).Select(line => line.TrimStart()));
        ThemeFileData legacy = await ReadAsync(flat, "test.yaml");
        Assert.Equal("Example's legacy theme", legacy.Name);
        Assert.Equal(ThemeImportOrigin.Base16Inferred, legacy.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, legacy.BaseTheme);
        Assert.Equal(MappedColors(declared), MappedColors(legacy));
    }

    [Fact]
    public async Task Base16IgnoresAnIndentedDescriptionWithoutTreatingItsTextAsPaletteData()
    {
        const string description = "description: |\n  base00: \"not a color\"\n  !metadata";
        string described = Base16.Replace("palette:", description + "\npalette:", StringComparison.Ordinal);
        ThemeFileData imported = await ReadAsync(described, "test.yaml");
        Assert.Equal("#0B0E14", imported.Overrides.Dark["Workspace.Background"]);
        Assert.Equal(5, imported.Overrides.Dark.Count);
    }

    [Theory]
    [InlineData("61,174,233", "61,256,233")]
    [InlineData("61,174,233", "61,174,233,128")]
    [InlineData("ForegroundNormal=252,252,252", "ForegroundNormal=252,252,252\nForegroundNormal=100,100,100")]
    [InlineData("ForegroundInactive=161,169,177", "# required color is absent")]
    public async Task KdeRejectsMissingMalformedOrDuplicateRoleValues(string before, string after) =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(Kde.Replace(before, after, StringComparison.Ordinal), "test.colors"));

    [Theory]
    [InlineData("base0A", "base09")]
    [InlineData("  base0D: \"#59c2ff\"", "  # missing role")]
    [InlineData("\"#59c2ff\"", "*accent")]
    [InlineData("\"#59c2ff\"", "\"8059c2ff\"")]
    [InlineData("  base0D", "    base0D")]
    [InlineData("system: \"base16\"", "system: \"base24\"")]
    [InlineData("variant: \"dark\"", "variant: \"sepia\"")]
    [InlineData("system: \"base16\"", "system: \"base16\"\nsystem: \"base16\"")]
    public async Task Base16RejectsMalformedOrUnsupportedSchemes(string before, string after) =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(Base16.Replace(before, after, StringComparison.Ordinal), "test.yaml"));

    [Theory]
    [InlineData("41,128,185", "#2980B9")]
    [InlineData("0,87,174", "#0057AE")]
    public async Task LightKdeUsesItsLinkInkForMeowChansTextAccent(string link, string expected)
    {
        string light = $$"""
            [Colors:Window]
            BackgroundNormal=239,240,241
            [Colors:View]
            BackgroundNormal=255,255,255
            ForegroundNormal=35,38,41
            ForegroundInactive=112,125,138
            ForegroundLink={{link}}
            [Colors:Selection]
            BackgroundNormal=61,174,233
            [General]
            Name=Example KDE Light
            """;
        ThemeFileData imported = await ReadAsync(light, "test.colors");
        Assert.Equal(expected, imported.Overrides.Light["Workspace.Accent"]);
        Assert.True(imported.AdjustedForContrast);

        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        Assert.DoesNotContain(Preview(fitted).Contrast.Errors, issue => issue.Foreground is "Workspace.Accent" or "Workspace.Muted");
        Assert.Equal("#FFFFFF", fitted.Overrides.Light["Workspace.Background"]);
        Assert.Equal("#EFF0F1", fitted.Overrides.Light["Workspace.Panel"]);
        Assert.Equal("#232629", fitted.Overrides.Light["Workspace.Text"]);
    }

    [Fact]
    public async Task ATruncatedKdeGroupHeaderCannotOverwriteValuesInThePreviousGroup()
    {
        const string malformedGroup = "[Colors:Window\nBackgroundNormal=0,0,0\n[Colors:Selection]";
        ThemeFileData imported = await ReadAsync(Kde.Replace("[Colors:Selection]", malformedGroup, StringComparison.Ordinal), "test.colors");
        Assert.Equal("#202326", imported.Overrides.Dark["Workspace.Panel"]);
        Assert.Equal("#3DAEE9", imported.Overrides.Dark["Workspace.Accent"]);
    }

    [Theory]
    [InlineData("dark", "#1f2430", "#242936", "#707a8c", "#cccac2", "#73d0ff")]
    [InlineData("light", "#f8f9fa", "#edeff1", "#8A9199", "#5c6166", "#399ee6")]
    public async Task AyuMirageAndLightAdaptTheirBlockingImportedAndDerivedRoles(string variant,
        string background, string panel, string muted, string text, string accent)
    {
        // Mapped values from the Tinted Theming snapshots of ayu-mirage.yaml and ayu-light.yaml.
        string source = Base16.Replace("\"dark\"", "\"" + variant + "\"", StringComparison.Ordinal)
            .Replace("#0b0e14", background, StringComparison.Ordinal)
            .Replace("#131721", panel, StringComparison.Ordinal)
            .Replace("#bfbdb6", muted, StringComparison.Ordinal)
            .Replace("#e6e1cf", text, StringComparison.Ordinal)
            .Replace("#59c2ff", accent, StringComparison.Ordinal);
        ThemeFileData imported = await ReadAsync(source, "test.yaml");
        ThemePreview raw = Preview(imported);
        Assert.Contains(raw.Contrast.Errors, issue => issue.Foreground == "Workspace.Muted");

        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        ThemePreview preview = Preview(fitted);
        Assert.True(fitted.AdjustedForContrast);
        Assert.True(preview.Contrast.Errors.Count < raw.Contrast.Errors.Count);
        Assert.DoesNotContain(preview.Contrast.Errors, issue => issue.Foreground == "Workspace.Muted"
            || issue.Foreground == "Workspace.Accent"
            || (issue.Foreground == "Workspace.Text" && (issue.Background is "Workspace.Hover" or "Workspace.ReaderSpoiler")));
        Assert.Equal(background.ToUpperInvariant(), fitted.Overrides.For(fitted.BaseTheme)["Workspace.Background"]);
        Assert.Equal(panel.ToUpperInvariant(), fitted.Overrides.For(fitted.BaseTheme)["Workspace.Panel"]);
        Assert.Equal(text.ToUpperInvariant(), fitted.Overrides.For(fitted.BaseTheme)["Workspace.Text"]);
    }

    [Fact]
    public async Task ContrastFittingKeepsGoodForeignColorsAndLeavesNativeJsonUntouched()
    {
        ThemeFileData accepted = await ReadAsync(Base16, "test.yaml");
        Assert.Same(accepted, ExternalThemeContrast.Fit(accepted, ThemePaletteTests.Base(accepted.BaseTheme)));

        using var native = new MemoryStream("""
            {"format":"meowchan-theme","version":1,"name":"Native","base":"Light","seeds":{"Workspace.Accent":"#399EE6"}}
            """u8.ToArray());
        ThemeFileData data = await ThemeFile.ReadAsync(native);
        Assert.Same(data, ExternalThemeContrast.Fit(data, ThemePaletteTests.Base(data.BaseTheme)));
    }

    [Fact]
    public void LightProgressBelowItsReviewedTargetIsAWarningRatherThanATextError()
    {
        ThemePaletteBase basis = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ThemePreview preview = ThemeCustomization.Preview(basis,
            new Dictionary<string, Avalonia.Media.Color> { ["Workspace.Progress"] = ThemeCustomization.ParseHex("#ABCDEF") });
        Assert.Contains(preview.Contrast.Warnings, warning => warning.Foreground == "Workspace.Progress"
            && warning.Ratio < ContrastGate.TextMinimum && warning.Required == 8.4);
        Assert.DoesNotContain(preview.Contrast.Errors, error => error.Foreground == "Workspace.Progress");
    }

    [Fact]
    public async Task LowTextContrastStillBlocksApplyAfterImport()
    {
        ThemeFileData imported = await ReadAsync(Base16.Replace("#e6e1cf", "#0b0e14", StringComparison.Ordinal), "test.yaml");
        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        Assert.False(Preview(fitted).Accepted);
    }

    private static string[] MappedColors(ThemeFileData data) =>
        data.Overrides.For(data.BaseTheme).OrderBy(color => color.Key, StringComparer.Ordinal).Select(color => color.Value).ToArray();

    private static ThemePreview Preview(ThemeFileData data) =>
        new ThemeConfiguratorModel(data.Overrides, ThemePaletteTests.Base, data.BaseTheme).Preview(data.BaseTheme);

    private static async Task<ThemeFileData> ReadAsync(string text, string name)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text), writable: false);
        return await ThemeFile.ReadAsync(stream, name);
    }
}
