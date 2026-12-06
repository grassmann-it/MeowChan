using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class ExternalThemeFileTests
{
    private const string ThemeFixturesPrefix = "MeowChan.DesktopTests.Fixtures.Themes.";
    private const string ThemeManifestResource = ThemeFixturesPrefix + "manifest.json";

    private static readonly string[] AllBase16Slots =
        Enumerable.Range(0, 16).Select(index => $"base{index:X2}").ToArray();

    private static readonly string[] AllBase24Slots =
        Enumerable.Range(0, 24).Select(index => $"base{index:X2}").ToArray();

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

    // Palette values from pinned tinted-theming/schemes base16/ayu-dark.yaml (commit 6f92e2d4).
    private const string Base16 = """
        system: "base16"
        name: "Example Base16 Dark"
        author: "Fixture #1"
        variant: "dark"
        palette:
          base00: "#0b0e14"
          base01: "#131721"
          base02: "#202229"
          base03: "#3e4b59"
          base04: "#bfbdb6"
          base05: "#e6e1cf"
          base06: "#ece8db"
          base07: "#f2f0e7"
          base08: "#f07178"
          base09: "#ff8f40"
          base0A: "#ffb454"
          base0B: "#aad94c"
          base0C: "#95e6cb"
          base0D: "#59c2ff"
          base0E: "#d2a6ff"
          base0F: "#e6b450"
        """;

    // Palette values from pinned tinted-theming/schemes base24/ayu-dark.yaml (commit 6f92e2d4).
    private const string Base24 = """
        system: "base24"
        name: "Example Base24 Dark"
        author: "Fixture #2"
        variant: "dark"
        palette:
          base00: "#0b0e14"
          base01: "#131721"
          base02: "#202229"
          base03: "#3e4b59"
          base04: "#bfbdb6"
          base05: "#e6e1cf"
          base06: "#ece8db"
          base07: "#f2f0e7"
          base08: "#f07178"
          base09: "#ff8f40"
          base0A: "#ffb454"
          base0B: "#aad94c"
          base0C: "#95e6cb"
          base0D: "#59c2ff"
          base0E: "#d2a6ff"
          base0F: "#e6b450"
          base10: "#0a0d13"
          base11: "#06070A"
          base12: "#f26d78"
          base13: "#e6b673"
          base14: "#7fd962"
          base15: "#39bae6"
          base16: "#73b8ff"
          base17: "#ddbcff"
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
        Assert.Empty(preview.Contrast.Errors);
        Assert.Equal(
            ["Workspace.ProgressTrack on Workspace.Hover", "Workspace.ProgressTrack on Workspace.Panel"],
            WarningPairs(preview));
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
        Assert.Equal(22, dark.Count);
        Assert.Equal("#202229", dark["Workspace.Raised"], ignoreCase: true);
        Assert.Equal("#ECE8DB", dark["Workspace.TagCategory.General"], ignoreCase: true);
        Assert.Equal("#F2F0E7", dark["Workspace.AccentHoverText"], ignoreCase: true);
        Assert.Equal("#F07178", dark["Workspace.Error"], ignoreCase: true);
        Assert.Equal("#AAD94C", dark["Workspace.Success"], ignoreCase: true);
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
        Assert.Equal(22, imported.Overrides.Dark.Count);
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
    [InlineData("base16/ayu-mirage.yaml", "Dark", "#1F2430", "#242936", "#CCCAC2")]
    [InlineData("base16/ayu-light.yaml", "Light", "#F8F9FA", "#EDEFF1", "#5C6166")]
    public async Task AyuMirageAndLightAdaptTheirBlockingImportedAndDerivedRoles(string referencePath,
        string expectedVariant, string background, string panel, string text)
    {
        ThemeFileData imported = await ReadReferenceAsync(referencePath);
        Assert.Equal(Enum.Parse<ThemeTokenTheme>(expectedVariant), imported.BaseTheme);
        ThemePreview raw = Preview(imported);
        Assert.Contains(raw.Contrast.Errors, issue => issue.Foreground == "Workspace.Muted");

        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        ThemePreview preview = Preview(fitted);
        Assert.True(fitted.AdjustedForContrast);
        Assert.Empty(preview.Contrast.Errors);
        Assert.Equal(background, fitted.Overrides.For(fitted.BaseTheme)["Workspace.Background"]);
        Assert.Equal(panel, fitted.Overrides.For(fitted.BaseTheme)["Workspace.Panel"]);
        Assert.Equal(text, fitted.Overrides.For(fitted.BaseTheme)["Workspace.Text"]);
        AssertReportMatchesFit(imported, fitted);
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
    public async Task Base16ReportMapsAllSixteenSlotsWithoutOmissionsAndKeepsDerivedRoles()
    {
        ThemeFileData imported = await ReadAsync(Base16, "test.yaml");
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        Assert.Equal(ThemeImportOrigin.Base16, report.Origin);
        Assert.Equal(22, report.DirectCount);
        Assert.Empty(report.ByOutcome(ThemeImportOutcome.Omitted));
        Assert.Equal(0, report.AdjustedCount);
        Assert.Equal(AllBase16Slots,
            report.ByOutcome(ThemeImportOutcome.Direct)
                .Select(entry => entry.SourceKey!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));

        ThemeImportEntry raised = Assert.IsType<ThemeImportEntry>(report.ForSeed("Workspace.Raised"));
        Assert.Equal(ThemeImportOutcome.Direct, raised.Outcome);
        Assert.Equal("base02", raised.SourceKey);
        ThemeImportEntry generalTag = Assert.IsType<ThemeImportEntry>(report.ForSeed("Workspace.TagCategory.General"));
        Assert.Equal(ThemeImportOutcome.Direct, generalTag.Outcome);
        Assert.Equal("base06", generalTag.SourceKey);
        ThemeImportEntry hoverText = Assert.IsType<ThemeImportEntry>(report.ForSeed("Workspace.AccentHoverText"));
        Assert.Equal(ThemeImportOutcome.Direct, hoverText.Outcome);
        Assert.Equal("base07", hoverText.SourceKey);
        // Never imported, built from the base or from an imported role.
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.OnAccent")?.Outcome);
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.ChipSurface")?.Outcome);
        // Every seed appears in at most one entry, so the four categories never double count a role.
        Assert.Equal(report.Entries.Where(entry => entry.TargetSeed != null).Count(),
            report.Entries.Where(entry => entry.TargetSeed != null).Select(entry => entry.TargetSeed).Distinct().Count());
    }

    [Fact]
    public async Task Base24MapsAllTwentyFourSlotsInDarkAndLightWithoutOmissions()
    {
        ThemeFileData imported = await ReadAsync(Base24, "test.yml");
        Assert.Equal(ThemeImportOrigin.Base24, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Equal(26, imported.Overrides.Dark.Count);
        Assert.Equal("#ECE8DB", imported.Overrides.Dark["Workspace.TagCategory.General"], ignoreCase: true);
        Assert.Equal("#F2F0E7", imported.Overrides.Dark["Workspace.AccentHoverText"], ignoreCase: true);
        Assert.Equal("#95E6CB", imported.Overrides.Dark["Workspace.Stats.Disk"], ignoreCase: true);
        Assert.Equal("#0A0D13", imported.Overrides.Dark["Workspace.Card"], ignoreCase: true);
        Assert.Equal("#06070A", imported.Overrides.Dark["Workspace.Overlay"], ignoreCase: true);
        Assert.Equal("#39BAE6", imported.Overrides.Dark["Workspace.ChipSelectedBorder"], ignoreCase: true);
        Assert.Equal("#73B8FF", imported.Overrides.Dark["Workspace.AccentHover"], ignoreCase: true);
        Assert.Empty(Preview(imported).Contrast.All);

        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        Assert.Equal(26, report.DirectCount);
        Assert.Empty(report.ByOutcome(ThemeImportOutcome.Omitted));
        Assert.Equal(AllBase24Slots,
            report.ByOutcome(ThemeImportOutcome.Direct)
                .Select(entry => entry.SourceKey!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));

        ThemeFileData inferred = await ReadAsync(Base24.Replace("variant: \"dark\"", "# inferred", StringComparison.Ordinal), "test.yaml");
        Assert.Equal(ThemeImportOrigin.Base24Inferred, inferred.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, inferred.BaseTheme);

        ThemeFileData light = await ReadAsync(Base24.Replace("\"dark\"", "\"light\"", StringComparison.Ordinal), "test.yaml");
        Assert.Equal(ThemeTokenTheme.Light, light.BaseTheme);
        Assert.Empty(light.Overrides.Dark);
        Assert.Equal(26, light.Overrides.Light.Count);
        ThemeImportReport lightReport = Assert.IsType<ThemeImportReport>(light.ImportReport);
        Assert.Empty(lightReport.ByOutcome(ThemeImportOutcome.Omitted));
        Assert.Equal(AllBase24Slots,
            lightReport.ByOutcome(ThemeImportOutcome.Direct)
                .Select(entry => entry.SourceKey!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Base24ContrastFittingAdjustsAnUnreadableAccentHoverSlot()
    {
        ThemeFileData imported = await ReadAsync(
            Base24.Replace("base16: \"#73b8ff\"", "base16: \"#1e3a8a\"", StringComparison.Ordinal), "test.yaml");
        ThemePreview raw = Preview(imported);
        Assert.NotEmpty(raw.Contrast.Errors);
        Assert.All(raw.Contrast.Errors, issue =>
            Assert.Contains("Workspace.AccentHover", ThemeCustomization.SeedsOf(imported.BaseTheme, issue.Background)));

        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        Assert.True(fitted.AdjustedForContrast);
        Assert.Empty(Preview(fitted).Contrast.Errors);
        ThemeImportEntry entry = Assert.IsType<ThemeImportEntry>(fitted.ImportReport!.ForSeed("Workspace.AccentHover"));
        Assert.Equal(ThemeImportOutcome.AdjustedForContrast, entry.Outcome);
        Assert.Equal("base16", entry.SourceKey);
        Assert.Equal("#1E3A8A", entry.OriginalHex, ignoreCase: true);
        Assert.NotEqual(entry.OriginalHex, entry.FinalHex);
        AssertReportMatchesFit(imported, fitted);
    }

    [Theory]
    [InlineData("  base17: \"#ddbcff\"", "  # missing slot")]
    [InlineData("base17", "base18")]
    [InlineData("base10: \"#0a0d13\"", "base10: \"#0a0d13\"\n  base10: \"#0a0d13\"")]
    public async Task Base24RejectsMissingUnknownOrDuplicateSlots(string before, string after) =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(Base24.Replace(before, after, StringComparison.Ordinal), "test.yaml"));

    [Fact]
    public async Task Base16RejectsASlotThatOnlyBase24Defines() =>
        await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(
            Base16.Replace("  base0F: \"#e6b450\"", "  base0F: \"#e6b450\"\n  base10: \"#0a0d13\"", StringComparison.Ordinal), "test.yaml"));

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
        ThemePreview preview = Preview(fitted);
        Assert.Empty(preview.Contrast.Errors);
        Assert.Equal(
            [
                "Workspace.ProgressTrack on Workspace.Hover",
                "Workspace.ProgressTrack on Workspace.Panel",
                "Workspace.ProgressTrack on Workspace.Raised"
            ],
            WarningPairs(preview));
        ThemeImportEntry onAccent = Assert.IsType<ThemeImportEntry>(fitted.ImportReport!.ForSeed("Workspace.OnAccent"));
        Assert.Equal(ThemeImportOutcome.AdjustedForContrast, onAccent.Outcome);
        Assert.Equal("#FCFCFC", onAccent.OriginalHex, ignoreCase: true);
        Assert.Equal("#000000", onAccent.FinalHex, ignoreCase: true);
        AssertReportMatchesFit(imported, fitted);
    }

    [Fact]
    public void VersionedReferenceThemeManifestMatchesEmbeddedFilesAndHashes()
    {
        ReferenceManifest manifest = LoadReferenceManifest();
        Assert.Equal("https://github.com/tinted-theming/schemes", manifest.Repository);
        Assert.Equal("spec-0.11", manifest.Branch);
        Assert.Matches("^[0-9a-f]{40}$", manifest.Commit);
        Assert.Equal("MIT", manifest.License);

        byte[] licenseBytes = ReadEmbeddedBytes(ThemeFixturesPrefix + manifest.LicenseFile);
        Assert.Equal(manifest.LicenseSha256, Sha256Hex(licenseBytes));

        Assert.True(manifest.Schemes.Count(scheme => scheme.System == "base16") >= 12);
        Assert.Contains(manifest.Schemes, scheme => scheme.System == "base24" && scheme.Variant == "dark");
        Assert.Contains(manifest.Schemes, scheme => scheme.System == "base24" && scheme.Variant == "light");

        foreach (ReferenceScheme scheme in manifest.Schemes)
        {
            byte[] bytes = ReadEmbeddedBytes(scheme.Resource);
            Assert.Equal(scheme.Sha256, Sha256Hex(bytes));
        }

        string[] embeddedSchemes = typeof(ExternalThemeFileTests).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ThemeFixturesPrefix + "base16.", StringComparison.Ordinal)
                || name.StartsWith(ThemeFixturesPrefix + "base24.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            manifest.Schemes.Select(scheme => scheme.Resource).Order(StringComparer.Ordinal),
            embeddedSchemes);
    }

    public static TheoryData<string, string, string, string> VersionedReferenceSchemes()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (ReferenceScheme scheme in LoadReferenceManifest().Schemes)
            data.Add(scheme.Path, scheme.System, scheme.Variant, scheme.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(VersionedReferenceSchemes))]
    public async Task VersionedReferenceSchemesMapEverySlotAndFitWithoutTextContrastErrors(
        string path, string system, string variant, string expectedName)
    {
        ThemeFileData imported = await ReadReferenceAsync(path);
        bool isBase24 = system == "base24";
        Assert.Equal(expectedName, imported.Name);
        Assert.Equal(variant == "light" ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Equal(isBase24 ? ThemeImportOrigin.Base24 : ThemeImportOrigin.Base16, imported.Origin);

        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        Assert.Equal(isBase24 ? 26 : 22, report.DirectCount);
        Assert.Empty(report.ByOutcome(ThemeImportOutcome.Omitted));
        Assert.Equal(isBase24 ? AllBase24Slots : AllBase16Slots,
            report.ByOutcome(ThemeImportOutcome.Direct)
                .Select(entry => entry.SourceKey!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));

        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        ThemePreview preview = Preview(fitted);
        Assert.Empty(preview.Contrast.Errors);
        IReadOnlyDictionary<string, string> before = imported.Overrides.For(imported.BaseTheme);
        IReadOnlyDictionary<string, string> after = fitted.Overrides.For(fitted.BaseTheme);
        Assert.Equal(before["Workspace.Background"], after["Workspace.Background"]);
        Assert.Equal(before["Workspace.Text"], after["Workspace.Text"]);
        AssertReportMatchesFit(imported, fitted);
    }

    [Theory]
    [InlineData("base16/ayu-dark.yaml", false, new string[0])]
    [InlineData("base24/ayu-dark.yaml", false, new string[0])]
    [InlineData("base16/catppuccin-mocha.yaml", true, new string[]
    {
        "Workspace.Panel on Workspace.Scrim",
        "Workspace.ProgressTrack on Workspace.Raised"
    })]
    [InlineData("base16/ayu-mirage.yaml", true, new string[]
    {
        "Workspace.ProgressTrack on Workspace.Hover",
        "Workspace.ProgressTrack on Workspace.Panel",
        "Workspace.ProgressTrack on Workspace.Raised"
    })]
    public async Task SampledReferenceSchemesReportOnlyTheirExpectedContrastWarnings(
        string path, bool shouldFit, string[] expectedWarnings)
    {
        ThemeFileData imported = await ReadReferenceAsync(path);
        ThemeFileData checkedTheme = shouldFit
            ? ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme))
            : imported;
        ThemePreview preview = Preview(checkedTheme);
        Assert.Empty(preview.Contrast.Errors);
        Assert.Equal(expectedWarnings, WarningPairs(preview));
    }

    private sealed record ReferenceScheme(string Path, string Resource, string System, string Variant, string Name, string Sha256);

    private sealed record ReferenceManifest(
        string Repository,
        string Branch,
        string Commit,
        string License,
        string LicenseFile,
        string LicenseSha256,
        IReadOnlyList<ReferenceScheme> Schemes);

    private static ReferenceManifest LoadReferenceManifest()
    {
        byte[] bytes = ReadEmbeddedBytes(ThemeManifestResource);
        using JsonDocument doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        JsonElement root = doc.RootElement;
        var schemes = new List<ReferenceScheme>();
        foreach (JsonElement item in root.GetProperty("schemes").EnumerateArray())
        {
            schemes.Add(new ReferenceScheme(
                item.GetProperty("path").GetString()!,
                item.GetProperty("resource").GetString()!,
                item.GetProperty("system").GetString()!,
                item.GetProperty("variant").GetString()!,
                item.GetProperty("name").GetString()!,
                item.GetProperty("sha256").GetString()!));
        }
        return new ReferenceManifest(
            root.GetProperty("repository").GetString()!,
            root.GetProperty("branch").GetString()!,
            root.GetProperty("commit").GetString()!,
            root.GetProperty("license").GetString()!,
            root.GetProperty("licenseFile").GetString()!,
            root.GetProperty("licenseSha256").GetString()!,
            schemes);
    }

    private static byte[] ReadEmbeddedBytes(string resourceName)
    {
        using Stream? stream = typeof(ExternalThemeFileTests).Assembly.GetManifestResourceStream(resourceName);
        Assert.True(stream is not null, $"Missing embedded theme fixture resource: {resourceName}");
        using var copy = new MemoryStream();
        stream!.CopyTo(copy);
        return copy.ToArray();
    }

    private static async Task<ThemeFileData> ReadReferenceAsync(string relativePath)
    {
        string resourceName = ThemeFixturesPrefix + relativePath.Replace('/', '.');
        byte[] bytes = ReadEmbeddedBytes(resourceName);
        using var stream = new MemoryStream(bytes, writable: false);
        return await ThemeFile.ReadAsync(stream, Path.GetFileName(relativePath));
    }

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string[] WarningPairs(ThemePreview preview) =>
        preview.Contrast.Warnings
            .Select(warning => $"{warning.Foreground} on {warning.Background}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static void AssertReportMatchesFit(ThemeFileData imported, ThemeFileData fitted)
    {
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(fitted.ImportReport);
        Assert.Equal(imported.ImportReport!.Origin, report.Origin);
        IReadOnlyDictionary<string, string> overrides = fitted.Overrides.For(fitted.BaseTheme);
        ThemePreview fittedPreview = Preview(fitted);
        foreach (ThemeImportEntry entry in report.ByOutcome(ThemeImportOutcome.AdjustedForContrast))
        {
            Assert.NotNull(entry.TargetSeed);
            Assert.NotEqual(entry.OriginalHex, entry.FinalHex);
            string resolvedHex = ThemeColorMath.Format(fittedPreview.Palette.Colors[entry.TargetSeed!]);
            Assert.Equal(resolvedHex, entry.FinalHex, ignoreCase: true);
            if (overrides.TryGetValue(entry.TargetSeed!, out string? overrideHex))
                Assert.Equal(overrideHex, entry.FinalHex, ignoreCase: true);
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
