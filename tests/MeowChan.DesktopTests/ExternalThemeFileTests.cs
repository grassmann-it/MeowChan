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

    // Ayu Dark palette (Tinted Theming ayu-dark). Since TS-01 every slot except base06/base07 maps to a MeowChan role.
    private const string Base16 = """
        system: "base16"
        name: "Example Base16 Dark"
        author: "Fixture #1"
        variant: "dark"
        palette:
          base00: "#0b0e14"
          base01: "#131721"
          base02: "#232834"
          base03: "#3e4b59"
          base04: "#bfbdb6"
          base05: "#e6e1cf"
          base06: "#e6e1cf"
          base07: "#f3f4f5"
          base08: "#f07178"
          base09: "#ff8f40"
          base0A: "#ffb454"
          base0B: "#aad94c"
          base0C: "#95e6cb"
          base0D: "#59c2ff"
          base0E: "#d2a6ff"
          base0F: "#e6b673"
        """;

    // Base24 adds base10..base17 (darker backgrounds and the bright accents). Fixture values.
    private const string Base24 = """
        system: "base24"
        name: "Example Base24 Dark"
        author: "Fixture #2"
        variant: "dark"
        palette:
          base00: "#0b0e14"
          base01: "#131721"
          base02: "#232834"
          base03: "#3e4b59"
          base04: "#bfbdb6"
          base05: "#e6e1cf"
          base06: "#e6e1cf"
          base07: "#f3f4f5"
          base08: "#f07178"
          base09: "#ff8f40"
          base0A: "#ffb454"
          base0B: "#aad94c"
          base0C: "#95e6cb"
          base0D: "#59c2ff"
          base0E: "#d2a6ff"
          base0F: "#e6b673"
          base10: "#10141c"
          base11: "#080a0f"
          base12: "#ff6a6f"
          base13: "#ffcc66"
          base14: "#bae67e"
          base15: "#95e6cb"
          base16: "#73d0ff"
          base17: "#dfbfff"
        """;

    // Breeze Dark with the optional semantic roles (values from BreezeDark.colors v6.7.5).
    private const string KdeFull = """
        [Colors:Button]
        BackgroundNormal=49,54,59
        [Colors:Window]
        BackgroundNormal=32,35,38
        [Colors:View]
        BackgroundNormal=20,22,24
        BackgroundAlternate=27,30,32
        ForegroundNormal=252,252,252
        ForegroundInactive=161,169,177
        ForegroundActive=61,174,233
        ForegroundLink=29,153,243
        ForegroundVisited=155,89,182
        ForegroundNegative=218,68,83
        ForegroundNeutral=246,116,0
        ForegroundPositive=39,174,96
        DecorationFocus=61,174,233
        [Colors:Selection]
        BackgroundNormal=61,174,233
        ForegroundNormal=252,252,252
        [Colors:Tooltip]
        BackgroundNormal=49,54,59
        [General]
        Name=Example Breeze Dark
        [WM]
        activeBackground=71,80,87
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
    public async Task Base16MapsEveryRoleSlotAndRoundTripsThroughNativeJson()
    {
        ThemeFileData imported = await ReadAsync(Base16, "test.yml");
        Assert.Equal("Example Base16 Dark", imported.Name);
        Assert.Equal(ThemeImportOrigin.Base16, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        IReadOnlyDictionary<string, string> dark = imported.Overrides.Dark;
        Assert.Equal(["#0B0E14", "#131721", "#BFBDB6", "#E6E1CF", "#59C2FF"],
            new[] { "Workspace.Background", "Workspace.Panel", "Workspace.Muted", "Workspace.Text", "Workspace.Accent" }.Select(seed => dark[seed]));
        Assert.Equal(20, dark.Count);
        Assert.Equal("#232834", dark["Workspace.Raised"], ignoreCase: true);
        Assert.Equal("#F07178", dark["Workspace.Error"], ignoreCase: true);
        Assert.Equal("#AAD94C", dark["Workspace.Success"], ignoreCase: true);
        Assert.True(Preview(imported).Accepted);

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
        Assert.Equal(20, imported.Overrides.Dark.Count);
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

    [Fact]
    public async Task Base16ReportListsEverySlotAsMappedOrNotUsedAndKeepsDerivedRoles()
    {
        ThemeFileData imported = await ReadAsync(Base16, "test.yaml");
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        Assert.Equal(ThemeImportOrigin.Base16, report.Origin);
        Assert.Equal(20, report.DirectCount);
        Assert.Equal(["base06", "base07"], report.ByOutcome(ThemeImportOutcome.Omitted).Select(entry => entry.SourceKey));
        Assert.Equal(0, report.AdjustedCount);

        ThemeImportEntry raised = Assert.IsType<ThemeImportEntry>(report.ForSeed("Workspace.Raised"));
        Assert.Equal(ThemeImportOutcome.Direct, raised.Outcome);
        Assert.Equal("base02", raised.SourceKey);
        // Never imported, built from the base or from an imported role.
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.OnAccent")?.Outcome);
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.ChipSurface")?.Outcome);
        // Every seed appears in at most one entry, so the four categories never double count a role.
        Assert.Equal(report.Entries.Where(entry => entry.TargetSeed != null).Count(),
            report.Entries.Where(entry => entry.TargetSeed != null).Select(entry => entry.TargetSeed).Distinct().Count());
    }

    [Fact]
    public async Task Base24MapsTheTwentyFourSlotsAndReportsTheUnusedOnes()
    {
        ThemeFileData imported = await ReadAsync(Base24, "test.yml");
        Assert.Equal(ThemeImportOrigin.Base24, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Equal(24, imported.Overrides.Dark.Count);
        Assert.Equal("#10141C", imported.Overrides.Dark["Workspace.Card"], ignoreCase: true);
        Assert.Equal("#080A0F", imported.Overrides.Dark["Workspace.Overlay"], ignoreCase: true);
        Assert.Equal("#73D0FF", imported.Overrides.Dark["Workspace.AccentHover"], ignoreCase: true);
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        Assert.Equal(["base06", "base07", "base0C"], report.ByOutcome(ThemeImportOutcome.Omitted).Select(entry => entry.SourceKey));

        ThemeFileData inferred = await ReadAsync(Base24.Replace("variant: \"dark\"", "# inferred", StringComparison.Ordinal), "test.yaml");
        Assert.Equal(ThemeImportOrigin.Base24Inferred, inferred.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, inferred.BaseTheme);

        ThemeFileData light = await ReadAsync(Base24.Replace("\"dark\"", "\"light\"", StringComparison.Ordinal), "test.yaml");
        Assert.Equal(ThemeTokenTheme.Light, light.BaseTheme);
        Assert.Empty(light.Overrides.Dark);
        Assert.Equal(["base06", "base07", "base15", "base16"],
            light.ImportReport!.ByOutcome(ThemeImportOutcome.Omitted).Select(entry => entry.SourceKey));
    }

    [Theory]
    [InlineData("  base17: \"#dfbfff\"", "  # missing slot")]
    [InlineData("base17", "base18")]
    [InlineData("base10: \"#10141c\"", "base10: \"#10141c\"\n  base10: \"#10141c\"")]
    public async Task Base24RejectsMissingUnknownOrDuplicateSlots(string before, string after) =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(Base24.Replace(before, after, StringComparison.Ordinal), "test.yaml"));

    [Fact]
    public async Task Base16RejectsASlotThatOnlyBase24Defines() =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(
            Base16.Replace("  base0F: \"#e6b673\"", "  base0F: \"#e6b673\"\n  base10: \"#10141c\"", StringComparison.Ordinal), "test.yaml"));

    [Fact]
    public async Task KdeMapsFourteenRolesAndTheReportNamesWhatItLeftOut()
    {
        ThemeFileData imported = await ReadAsync(KdeFull, "test.colors");
        IReadOnlyDictionary<string, string> dark = imported.Overrides.Dark;
        Assert.Equal("#31363B", dark["Workspace.Raised"], ignoreCase: true);
        Assert.Equal("#1B1E20", dark["Workspace.Card"], ignoreCase: true);
        Assert.Equal("#31363B", dark["Workspace.Overlay"], ignoreCase: true);
        Assert.Equal("#DA4453", dark["Workspace.Error"], ignoreCase: true);
        Assert.Equal("#F67400", dark["Workspace.Warning"], ignoreCase: true);
        Assert.Equal("#27AE60", dark["Workspace.Success"], ignoreCase: true);
        Assert.Equal("#27AE60", dark["Workspace.ReaderGreentext"], ignoreCase: true);
        Assert.Equal("#9B59B6", dark["Workspace.TagCategory.Copyright"], ignoreCase: true);

        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        Assert.Equal(ThemeImportOutcome.Direct, report.ForSeed("Workspace.Error")?.Outcome);
        Assert.Equal("Colors:View/ForegroundNegative", report.ForSeed("Workspace.Error")?.SourceKey);
        // Window decoration colors are never imported; link and focus colors that did not become the accent are listed, not hidden.
        Assert.Contains(report.ByOutcome(ThemeImportOutcome.Omitted), entry => entry.SourceKey == "WM");
        Assert.Contains(report.ByOutcome(ThemeImportOutcome.Omitted), entry => entry.SourceKey == "Colors:View/ForegroundLink");
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.ChipSurface")?.Outcome);
    }

    [Fact]
    public async Task KdeRejectsAMalformedOptionalRoleInsteadOfDroppingItSilently() =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(
            KdeFull.Replace("ForegroundNegative=218,68,83", "ForegroundNegative=218,68", StringComparison.Ordinal), "test.colors"));

    [Fact]
    public async Task FittingBreezeDarkWithItsLightOnAccentLeavesATextSafeThemeAndReportsTheChange()
    {
        ThemeFileData imported = await ReadAsync(KdeFull, "test.colors");
        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        Assert.Empty(Preview(fitted).Contrast.Errors);
        AssertReportMatchesFit(imported, fitted);
    }

    // Reference palettes of widely used schemes (Tinted Theming Base16 / the schemes' own repositories).
    public static TheoryData<string, string, string> ReferenceBase16() => new()
    {
        { "Solarized Dark", "dark", "002b36 073642 586e75 657b83 839496 93a1a1 eee8d5 fdf6e3 dc322f cb4b16 b58900 859900 2aa198 268bd2 6c71c4 d33682" },
        { "Solarized Light", "light", "fdf6e3 eee8d5 93a1a1 839496 657b83 586e75 073642 002b36 dc322f cb4b16 b58900 859900 2aa198 268bd2 6c71c4 d33682" },
        { "Gruvbox Dark Hard", "dark", "1d2021 3c3836 504945 665c54 bdae93 d5c4a1 ebdbb2 fbf1c7 fb4934 fe8019 fabd2f b8bb26 8ec07c 83a598 d3869b d65d0e" },
        { "Gruvbox Light Hard", "light", "f9f5d7 ebdbb2 d5c4a1 bdae93 665c54 504945 3c3836 282828 9d0006 af3a03 b57614 79740e 427b58 076678 8f3f71 d65d0e" },
        { "Nord", "dark", "2e3440 3b4252 434c5e 4c566a d8dee9 e5e9f0 eceff4 8fbcbb bf616a d08770 ebcb8b a3be8c 88c0d0 81a1c1 b48ead 5e81ac" },
        { "Catppuccin Mocha", "dark", "1e1e2e 181825 313244 45475a 585b70 cdd6f4 f5e0dc b4befe f38ba8 fab387 f9e2af a6e3a1 94e2d5 89b4fa cba6f7 f2cdcd" },
        { "Catppuccin Latte", "light", "eff1f5 e6e9ef ccd0da bcc0cc acb0be 4c4f69 dc8a78 7287fd d20f39 fe640b df8e1d 40a02b 179299 1e66f5 8839ef dd7878" },
        { "Ayu Dark", "dark", "0b0e14 131721 232834 3e4b59 bfbdb6 e6e1cf e6e1cf f3f4f5 f07178 ff8f40 ffb454 aad94c 95e6cb 59c2ff d2a6ff e6b673" },
        { "Tokyo Night", "dark", "1a1b26 16161e 2f3549 444b6a 787c99 a9b1d6 cbccd1 d5d6db c0caf5 a9b1d6 0db9d7 9ece6a b4f9f8 2ac3de bb9af7 f7768e" },
        { "One Dark", "dark", "282c34 353b45 3e4451 545862 565c64 abb2bf b6bdca c8ccd4 e06c75 d19a66 e5c07b 98c379 56b6c2 61afef c678dd be5046" },
        { "Monokai", "dark", "272822 383830 49483e 75715e a59f85 f8f8f2 f5f4f1 f9f8f5 f92672 fd971f f4bf75 a6e22e a1efe4 66d9ef ae81ff cc6633" },
        { "Tomorrow Night", "dark", "1d1f21 282a2e 373b41 969896 b4b7b4 c5c8c6 e0e0e0 ffffff cc6666 de935f f0c674 b5bd68 8abeb7 81a2be b294bb a3685a" },
    };

    [Theory]
    [MemberData(nameof(ReferenceBase16))]
    public async Task ReferenceBase16SchemesHaveNoTextContrastErrorAfterFitAndKeepTheirBackgroundAndText(string name, string variant, string slots)
    {
        string[] hex = slots.Split(' ');
        Assert.Equal(16, hex.Length);
        string yaml = $"system: \"base16\"\nname: \"{name}\"\nvariant: \"{variant}\"\npalette:\n"
            + string.Join('\n', hex.Select((value, index) => $"  base{index:X2}: \"#{value}\""));
        ThemeFileData imported = await ReadAsync(yaml, "reference.yaml");
        Assert.Equal(20, imported.ImportReport!.DirectCount);

        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        ThemePreview preview = Preview(fitted);
        Assert.Empty(preview.Contrast.Errors);
        IReadOnlyDictionary<string, string> before = imported.Overrides.For(imported.BaseTheme);
        IReadOnlyDictionary<string, string> after = fitted.Overrides.For(fitted.BaseTheme);
        Assert.Equal(before["Workspace.Background"], after["Workspace.Background"]);
        Assert.Equal(before["Workspace.Text"], after["Workspace.Text"]);
        AssertReportMatchesFit(imported, fitted);
    }

    private static void AssertReportMatchesFit(ThemeFileData imported, ThemeFileData fitted)
    {
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(fitted.ImportReport);
        Assert.Equal(imported.ImportReport!.Origin, report.Origin);
        IReadOnlyDictionary<string, string> overrides = fitted.Overrides.For(fitted.BaseTheme);
        foreach (ThemeImportEntry entry in report.ByOutcome(ThemeImportOutcome.AdjustedForContrast))
        {
            Assert.NotNull(entry.TargetSeed);
            Assert.NotEqual(entry.OriginalHex, entry.FinalHex);
            Assert.Equal(overrides[entry.TargetSeed!], entry.FinalHex, ignoreCase: true);
        }
        if (report.HasContrastAdjustments) Assert.True(fitted.AdjustedForContrast);
        // Fitting never changes how many roles the foreign file defined.
        Assert.Equal(imported.ImportReport.ByOutcome(ThemeImportOutcome.Omitted).Count, report.OmittedCount);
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
