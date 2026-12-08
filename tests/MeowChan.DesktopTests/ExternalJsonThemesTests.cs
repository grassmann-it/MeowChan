using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-02: VS Code (JSON with comments) and Windows Terminal color themes, the content dispatcher, RGBA compositing,
// the choice among several schemes and the foreign-file size setting. The fixtures use the published palettes' colors
// under their own display names; they are not copies of the extension files. The VS Code Light+ reference file is
// checked in verbatim under Fixtures/ReferenceThemes with its actual inheritance and provenance.
[Collection("Theme runtime")]
public sealed class ExternalJsonThemesTests
{
    private const string DraculaVsCode = """
        {
          // Dracula-like workbench colors
          "name": "Example Dracula",
          "type": "dark",
          "include": "./does-not-exist.json",
          "colors": {
            "editor.background": "#282A36",
            "editor.foreground": "#F8F8F2",
            "sideBar.background": "#21222C",
            "button.background": "#44475A",
            "button.foreground": "#F8F8F2",
            "focusBorder": "#6272A4",
            "textLink.foreground": "#8BE9FD",
            "descriptionForeground": "#C4C8D8",
            "list.hoverBackground": "#44475A75",
            "panel.border": "#BD93F980",
            "errorForeground": "#FF5555",
            "terminal.ansiGreen": "#50FA7B",
            "terminal.ansiYellow": "#F1FA8C",
            "terminal.ansiMagenta": "#FF79C6",
            "terminal.ansiCyan": "#8BE9FD",
            "terminal.ansiRed": "#FF5555",
          },
          "tokenColors": [ { "scope": "comment", "settings": { "foreground": "#6272A4" } } ],
        }
        """;

    private const string LightPlus = """
        {
          "name": "Example Light+",
          "type": "light",
          "colors": {
            "editor.background": "#FFFFFF",
            "editor.foreground": "#000000",
            "sideBar.background": "#F3F3F3",
            "button.background": "#007ACC",
            "button.foreground": "#FFFFFF",
            "focusBorder": "#0090F1",
            "textLink.foreground": "#006AB1",
            "descriptionForeground": "#5A5A5A",
            "list.hoverBackground": "#E8E8E8",
            "errorForeground": "#A1260D",
            "editorWarning.foreground": "#7A5C00",
            "terminal.ansiRed": "#B52020",
            "terminal.ansiGreen": "#007A00",
            "terminal.ansiYellow": "#6F5E00",
            "terminal.ansiMagenta": "#A100A1",
            "terminal.ansiCyan": "#04758F"
          }
        }
        """;

    private const string WindowsTerminalDracula = """
        {
          "name": "Example Dracula Terminal",
          "background": "#282A36", "foreground": "#F8F8F2", "cursorColor": "#F8F8F2", "selectionBackground": "#44475A",
          "black": "#21222C", "red": "#FF5555", "green": "#50FA7B", "yellow": "#F1FA8C",
          "blue": "#BD93F9", "purple": "#FF79C6", "cyan": "#8BE9FD", "white": "#F8F8F2",
          "brightBlack": "#6272A4", "brightRed": "#FF6E6E", "brightGreen": "#69FF94", "brightYellow": "#FFFFA5",
          "brightBlue": "#D6ACFF", "brightPurple": "#FF92DF", "brightCyan": "#A4FFFF", "brightWhite": "#FFFFFF"
        }
        """;

    private const string CatppuccinMocha = """
        {
          "name": "Example Mocha",
          "background": "#1E1E2E", "foreground": "#CDD6F4", "cursorColor": "#F5E0DC", "selectionBackground": "#585B70",
          "black": "#45475A", "red": "#F38BA8", "green": "#A6E3A1", "yellow": "#F9E2AF",
          "blue": "#89B4FA", "purple": "#F5C2E7", "cyan": "#94E2D5", "white": "#BAC2DE",
          "brightBlack": "#9399B2", "brightRed": "#F38BA8", "brightGreen": "#A6E3A1", "brightYellow": "#F9E2AF",
          "brightBlue": "#89B4FA", "brightPurple": "#F5C2E7", "brightCyan": "#94E2D5", "brightWhite": "#A6ADC8"
        }
        """;

    private const string Nord = """
        {
          "name": "Example Nord",
          "background": "#2E3440", "foreground": "#D8DEE9", "cursorColor": "#D8DEE9", "selectionBackground": "#434C5E",
          "black": "#3B4252", "red": "#BF616A", "green": "#A3BE8C", "yellow": "#EBCB8B",
          "blue": "#81A1C1", "purple": "#B48EAD", "cyan": "#88C0D0", "white": "#E5E9F0",
          "brightBlack": "#8A93A6", "brightRed": "#BF616A", "brightGreen": "#A3BE8C", "brightYellow": "#EBCB8B",
          "brightBlue": "#81A1C1", "brightPurple": "#B48EAD", "brightCyan": "#8FBCBB", "brightWhite": "#ECEFF4"
        }
        """;

    [Fact]
    public async Task VsCodeJsonWithCommentsAndTrailingCommasMapsRolesAndNeverFollowsInclude()
    {
        ThemeFileData imported = await ReadAsync("﻿" + DraculaVsCode, "dracula.jsonc");
        Assert.Equal("Example Dracula", imported.Name);
        Assert.Equal(ThemeImportOrigin.VsCode, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Empty(imported.Overrides.Light);
        IReadOnlyDictionary<string, string> dark = imported.Overrides.Dark;
        Assert.Equal("#282A36", dark["Workspace.Background"]);
        Assert.Equal("#F8F8F2", dark["Workspace.Text"]);
        Assert.Equal("#21222C", dark["Workspace.Panel"]);
        Assert.Equal("#C4C8D8", dark["Workspace.Muted"]);
        Assert.Equal("#50FA7B", dark["Workspace.Success"]);

        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        // "include" and the code token colors are named as not used, never read.
        Assert.Contains(report.ByOutcome(ThemeImportOutcome.Omitted), entry => entry.SourceKey == "include");
        Assert.Contains(report.ByOutcome(ThemeImportOutcome.Omitted), entry => entry.SourceKey == "tokenColors");
    }

    [Fact]
    public async Task SemiTransparentColorsAreCompositedOverTheBackgroundAndReportedAsDerived()
    {
        ThemeFileData imported = await ReadAsync(DraculaVsCode, "dracula.json");
        // #44475A at alpha 0x75 over #282A36: (top * 117 + below * 138 + 127) / 255 per channel = 53, 55, 71.
        const string expected = "#353747";
        Assert.Equal(expected, imported.Overrides.Dark["Workspace.Hover"]);
        ThemeImportEntry hover = Assert.IsType<ThemeImportEntry>(imported.ImportReport!.ForSeed("Workspace.Hover"));
        Assert.Equal(ThemeImportOutcome.Derived, hover.Outcome);
        Assert.Equal("list.hoverBackground", hover.SourceKey);
        Assert.Equal("#44475A75", hover.OriginalHex);
        Assert.Equal(expected, hover.FinalHex);
        Assert.NotEqual("#44475A", imported.Overrides.Dark["Workspace.Hover"]);
    }

    [Theory]
    [InlineData("#FFFFFF80", "#000000", "#808080")]
    [InlineData("#FF000080", "#0000FF", "#80007F")]
    [InlineData("#F00", "#123456", "#FF0000")]
    [InlineData("#F008", "#0000FF", "#880077")]
    [InlineData("#00000000", "#ABCDEF", "#ABCDEF")]
    [InlineData("#112233FF", "#FFFFFF", "#112233")]
    public void RgbaCompositingIsSourceOverOnAnOpaqueBackdrop(string color, string backdrop, string expected)
    {
        Assert.True(ExternalJsonThemes.Rgba.TryParse(color, out ExternalJsonThemes.Rgba parsed));
        Assert.Equal(expected, parsed.CompositeOver(ExternalJsonThemes.Rgba.FromHex(backdrop)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#")]
    [InlineData("123456")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#GG0000")]
    [InlineData("rgb(1,2,3)")]
    [InlineData("red")]
    public void MalformedColorTextIsNotAColor(string text) =>
        Assert.False(ExternalJsonThemes.Rgba.TryParse(text, out _));

    [Fact]
    public async Task AccentWithTooLittleContrastYieldsToTheBestCandidateAndIsReported()
    {
        ThemeFileData imported = await ReadAsync(DraculaVsCode, "dracula.json");
        // button.background (#44475A) is nearly invisible on #282A36; the link color is readable and wins.
        Assert.Equal("#8BE9FD", imported.Overrides.Dark["Workspace.Accent"]);
        ThemeImportEntry accent = Assert.IsType<ThemeImportEntry>(imported.ImportReport!.ForSeed("Workspace.Accent"));
        Assert.Equal(ThemeImportOutcome.AdjustedForContrast, accent.Outcome);
        Assert.Equal("textLink.foreground", accent.SourceKey);
        Assert.Equal("#44475A", accent.OriginalHex);
        // The text on a button color is not carried over to a different accent.
        Assert.False(imported.Overrides.Dark.ContainsKey("Workspace.OnAccent"));
        Assert.Equal(ThemeImportOutcome.Derived, imported.ImportReport.ForSeed("Workspace.OnAccent")!.Outcome);
    }

    [Fact]
    public async Task ReadableButtonColorKeepsItsForegroundAsOnAccent()
    {
        string json = """{"type":"dark","colors":{"editor.background":"#101014","editor.foreground":"#EEEEEE","button.background":"#6FD3B0","button.foreground":"#101014"}}""";
        ThemeFileData imported = await ReadAsync(json, "mint.color-theme.json");
        Assert.Equal("mint.color-theme", imported.Name);
        Assert.Equal("#6FD3B0", imported.Overrides.Dark["Workspace.Accent"]);
        Assert.Equal("#101014", imported.Overrides.Dark["Workspace.OnAccent"]);
        Assert.Equal(ThemeImportOutcome.Direct, imported.ImportReport!.ForSeed("Workspace.Accent")!.Outcome);
    }

    [Fact]
    public async Task VsCodeWithoutATypeInfersTheBaseAndLightUsesTheLightVariant()
    {
        ThemeFileData light = await ReadAsync(LightPlus, "light.json");
        Assert.Equal(ThemeImportOrigin.VsCode, light.Origin);
        Assert.Equal(ThemeTokenTheme.Light, light.BaseTheme);
        Assert.Empty(light.Overrides.Dark);

        ThemeFileData inferredLight = await ReadAsync(LightPlus.Replace("\"type\": \"light\",", "", StringComparison.Ordinal), "light.json");
        Assert.Equal(ThemeImportOrigin.VsCodeInferred, inferredLight.Origin);
        Assert.Equal(ThemeTokenTheme.Light, inferredLight.BaseTheme);

        ThemeFileData inferredDark = await ReadAsync(DraculaVsCode.Replace("\"type\": \"dark\",", "", StringComparison.Ordinal), "dracula.json");
        Assert.Equal(ThemeImportOrigin.VsCodeInferred, inferredDark.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, inferredDark.BaseTheme);
    }

    [Theory]
    [InlineData("\"editor.background\": \"#282A36\",", "")]
    [InlineData("\"editor.background\": \"#282A36\",", "\"editor.background\": \"not a color\",")]
    [InlineData("\"editor.foreground\": \"#F8F8F2\",", "")]
    public async Task VsCodeNeedsBackgroundAndTextColors(string before, string after)
    {
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ReadAsync(DraculaVsCode.Replace(before, after, StringComparison.Ordinal), "x.json"));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
    }

    [Fact]
    public async Task AMalformedOptionalColorIsSkippedAndNamedInTheReport()
    {
        ThemeFileData imported = await ReadAsync(
            DraculaVsCode.Replace("\"sideBar.background\": \"#21222C\"", "\"sideBar.background\": \"oops\", \"activityBar.background\": \"#343746\"", StringComparison.Ordinal),
            "dracula.json");
        // The next candidate takes over, the broken key is listed as not used.
        Assert.Equal("#343746", imported.Overrides.Dark["Workspace.Panel"]);
        Assert.Contains(imported.ImportReport!.ByOutcome(ThemeImportOutcome.Omitted), entry => entry.SourceKey == "sideBar.background");
    }

    [Fact]
    public async Task ANullForADuplicateColorKeyRevokesTheEarlierValue()
    {
        // The last duplicate wins, like the JSON parsers VS Code and Windows Terminal use: a null value unsets
        // the color and removes any earlier value, and a value after the null sets it again.
        string json = """
            {
              "type": "dark",
              "colors": {
                "editor.background": "#282A36",
                "editor.foreground": "#F8F8F2",
                "sideBar.background": "#21222C",
                "sideBar.background": null,
                "activityBar.background": "#343746",
                "descriptionForeground": "#C4C8D8",
                "descriptionForeground": null,
                "descriptionForeground": "#D4D8E8"
              }
            }
            """;
        ThemeFileData imported = await ReadAsync(json, "revoked.json");
        Assert.Equal("#343746", imported.Overrides.Dark["Workspace.Panel"]);
        Assert.Equal("#D4D8E8", imported.Overrides.Dark["Workspace.Muted"]);

        // A Windows Terminal scheme with a revoked background is unusable instead of keeping the earlier color.
        string scheme = "{\"name\": \"Revoked\", \"background\": \"#282A36\", \"background\": null, \"foreground\": \"#F8F8F2\"}";
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(scheme, "revoked.json"));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"colors\":[]}")]
    [InlineData("{\"colors\":{}}")]
    [InlineData("{\"schemes\":[]}")]
    [InlineData("{\"schemes\":[{\"name\":\"No colors\"}]}")]
    [InlineData("not json")]
    [InlineData("{\"colors\":{\"editor.background\":\"#000000\",")]
    public async Task UnrelatedOrBrokenJsonIsInvalid(string json)
    {
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(json, "x.json"));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
    }

    [Fact]
    public async Task JsonNestedDeeperThanTheLimitIsInvalid()
    {
        string deep = "{\"colors\":{\"editor.background\":\"#000000\"},\"tokenColors\":" + new string('[', 40) + new string(']', 40) + "}";
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(deep, "deep.json"));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
    }

    [Fact]
    public async Task NativeFilesAreNeverReadAsForeignJsonAndForeignFilesNeverAsNative()
    {
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("Ocean", ThemeTokenTheme.Dark,
            ThemeColorOverrides.Create(null, new Dictionary<string, string?> { ["Workspace.Accent"] = "#5AAEFF" }),
            out _, out UserTheme? theme));
        byte[] native = ThemeFile.Serialize(theme!);
        using var stream = new MemoryStream(native, writable: false);
        ThemeFileData roundTripped = await ThemeFile.ReadAsync(stream, "ocean.json");
        Assert.Null(roundTripped.Origin);
        Assert.Null(roundTripped.ImportReport);
        Assert.Equal("#5AAEFF", roundTripped.Overrides.Dark["Workspace.Accent"]);

        // A native document stays strict: comments are refused, not tolerated like in a VS Code file.
        string withComment = "// shared by a friend\n" + Encoding.UTF8.GetString(native);
        Assert.Equal(ThemeFileError.Invalid, (await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(withComment, "ocean.json"))).Reason);

        // A document that names its own format is never mined for foreign colors, even if it also carries a "colors" object.
        string hybrid = Encoding.UTF8.GetString(native).Replace("\"seeds\"", "\"colors\": {\"editor.background\": \"#000000\", \"editor.foreground\": \"#FFFFFF\"},\n  \"seeds\"", StringComparison.Ordinal);
        Assert.Equal(ThemeFileError.Invalid, (await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(hybrid, "hybrid.json"))).Reason);

        // A foreign file never reaches the strict native reader, so it is not rejected for its extra members.
        ThemeFileData foreign = await ReadAsync(LightPlus, "ocean.theme.json");
        Assert.Equal(ThemeImportOrigin.VsCode, foreign.Origin);

        // A later native version still gets its own failure reason.
        JsonObject later = JsonNode.Parse(native)!.AsObject();
        later["version"] = DesignTokenContract.FormatVersionV2 + 1;
        Assert.Equal(ThemeFileError.UnsupportedVersion, (await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(later.ToJsonString(), "later.json"))).Reason);
    }

    [Fact]
    public async Task WindowsTerminalSchemeMapsTheAnsiPaletteAndNamesUnusedColors()
    {
        ThemeFileData imported = await ReadAsync(WindowsTerminalDracula, "dracula.json");
        Assert.Equal("Example Dracula Terminal", imported.Name);
        Assert.Equal(ThemeImportOrigin.WindowsTerminal, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, imported.BaseTheme);
        IReadOnlyDictionary<string, string> dark = imported.Overrides.Dark;
        Assert.Equal("#282A36", dark["Workspace.Background"]);
        Assert.Equal("#F8F8F2", dark["Workspace.Text"]);
        Assert.Equal("#BD93F9", dark["Workspace.Accent"]);
        Assert.Equal("#FF5555", dark["Workspace.Error"]);
        Assert.Equal("#50FA7B", dark["Workspace.Success"]);
        Assert.Equal("#6272A4", dark["Workspace.Muted"]);

        ThemeImportReport report = imported.ImportReport!;
        string[] omitted = report.ByOutcome(ThemeImportOutcome.Omitted).Select(entry => entry.SourceKey!).ToArray();
        Assert.Contains("black", omitted);
        Assert.Contains("selectionBackground", omitted);
        Assert.DoesNotContain("red", omitted);
        // Panel has no counterpart in a terminal scheme and is derived from the base.
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.Panel")!.Outcome);
    }

    [Fact]
    public async Task SeveralSchemesAskForAChoiceAndAnswerWithTheChosenOne()
    {
        string settings = "{\n  // Windows Terminal settings\n  \"profiles\": { \"list\": [] },\n  \"schemes\": [" + WindowsTerminalDracula + ", " + CatppuccinMocha + ", " + Nord + ",\n"
            + "{\"name\": \"broken\", \"background\": \"#000000\"}, {\"name\": \"\", \"background\": \"#000000\", \"foreground\": \"#FFFFFF\"}],\n}";

        IReadOnlyList<string>? offered = null;
        ThemeFileData chosen = await ReadAsync(settings, "settings.json", selectScheme: (names, _) =>
        {
            offered = names;
            return Task.FromResult<int?>(2);
        });
        // Only well-formed schemes with a usable name are offered, in file order.
        Assert.Equal(["Example Dracula Terminal", "Example Mocha", "Example Nord"], offered!.ToArray());
        Assert.Equal("Example Nord", chosen.Name);
        Assert.Equal("#2E3440", chosen.Overrides.Dark["Workspace.Background"]);

        ThemeFileException missing = await Assert.ThrowsAsync<ThemeFileException>(() => ReadAsync(settings, "settings.json"));
        Assert.Equal(ThemeFileError.SchemeChoiceRequired, missing.Reason);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ReadAsync(settings, "settings.json", selectScheme: (_, _) => Task.FromResult<int?>(null)));
        ThemeFileException outOfRange = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ReadAsync(settings, "settings.json", selectScheme: (_, _) => Task.FromResult<int?>(3)));
        Assert.Equal(ThemeFileError.Invalid, outOfRange.Reason);
    }

    [Fact]
    public async Task ASingleSchemeInASettingsFileIsImportedWithoutAsking()
    {
        string settings = "{\"schemes\": [" + Nord + "]}";
        ThemeFileData imported = await ReadAsync(settings, "settings.json",
            selectScheme: (_, _) => throw new InvalidOperationException("must not ask"));
        Assert.Equal("Example Nord", imported.Name);
    }

    [Fact]
    public async Task EverySchemeIsOfferedWithinTheByteBudgetIncludingLaterOnes()
    {
        var schemes = new StringBuilder();
        for (int i = 1; i <= 300; i++)
        {
            if (i > 1) schemes.Append(", ");
            schemes.Append("{\"name\": \"Scheme ").Append(i.ToString("D3", CultureInfo.InvariantCulture))
                .Append("\", \"background\": \"#101014\", \"foreground\": \"#EEEEEE\"}");
        }
        string settings = "{\"schemes\": [" + schemes + "]}";
        Assert.True(Encoding.UTF8.GetByteCount(settings) < Config.ForeignThemeFileKiBDefault * 1024);

        IReadOnlyList<string>? offered = null;
        ThemeFileData chosen = await ReadAsync(settings, "settings.json", selectScheme: (names, _) =>
        {
            offered = names;
            return Task.FromResult<int?>(299);
        });
        // Every valid scheme in the byte budget is offered in file order; no count may hide a later scheme.
        Assert.Equal(300, offered!.Count);
        Assert.Equal("Scheme 001", offered[0]);
        Assert.Equal("Scheme 300", offered[299]);
        Assert.Equal("Scheme 300", chosen.Name);
        Assert.Equal("#101014", chosen.Overrides.Dark["Workspace.Background"]);
    }

    [Fact]
    public async Task ReferenceLightPlusWithItsActualInheritanceImportsTheActualColors()
    {
        // The checked-in reference file with its actual inheritance: Light+ carries no colors of its own,
        // every color is inherited from light_vs.json over its "include".
        ThemeFileData imported = await ReadAsync(ResolveInheritance("light_plus.json"), "light_plus.json");
        Assert.Equal("Light+", imported.Name);
        Assert.Equal(ThemeImportOrigin.VsCodeInferred, imported.Origin);
        Assert.Equal(ThemeTokenTheme.Light, imported.BaseTheme);
        Assert.Empty(imported.Overrides.Dark);
        IReadOnlyDictionary<string, string> light = imported.Overrides.Light;
        Assert.Equal("#FFFFFF", light["Workspace.Background"]);
        Assert.Equal("#000000", light["Workspace.Text"]);
        Assert.Equal("#E8E8E8", light["Workspace.Hover"]);
        Assert.Equal("#007ACC", light["Workspace.Accent"]);
        Assert.False(light.ContainsKey("Workspace.OnAccent"));

        ThemeImportReport report = Assert.IsType<ThemeImportReport>(imported.ImportReport);
        // The inheritance and the code colors are reported as not used and never read.
        foreach (string section in new[] { "include", "tokenColors", "semanticTokenColors" })
            Assert.Contains(report.ByOutcome(ThemeImportOutcome.Omitted), entry => entry.SourceKey == section);
        Assert.Equal("editor.background", report.ForSeed("Workspace.Background")!.SourceKey);
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.Panel")!.Outcome);

        // The reference theme keeps its actual background and text after fitting and has no text contrast error.
        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        ThemePreview preview = new ThemeConfiguratorModel(fitted.Overrides, ThemePaletteTests.Base, fitted.BaseTheme).Preview(fitted.BaseTheme);
        Assert.Empty(preview.Contrast.Errors);
        Assert.Equal(imported.Overrides.For(imported.BaseTheme)["Workspace.Background"], fitted.Overrides.For(fitted.BaseTheme)["Workspace.Background"]);
        Assert.Equal(imported.Overrides.For(imported.BaseTheme)["Workspace.Text"], fitted.Overrides.For(fitted.BaseTheme)["Workspace.Text"]);
    }

    [Fact]
    public async Task ReferenceLightPlusWithItsActualInheritanceNeverReadsTheIncludedBase()
    {
        // The raw reference file declares "include": "./light_vs.json" and the checked-in base file carries the
        // actual colors. MeowChan never opens the include, so the raw file is refused instead of silently
        // resolving its inheritance.
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ReadAsync(ReferenceFile("light_plus.json"), "light_plus.json"));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
    }

    [Theory]
    [InlineData("dracula", DraculaVsCode)]
    [InlineData("light", LightPlus)]
    [InlineData("wt-dracula", WindowsTerminalDracula)]
    [InlineData("wt-mocha", CatppuccinMocha)]
    [InlineData("wt-nord", Nord)]
    public async Task ReferenceThemesHaveNoTextContrastErrorAfterFitAndKeepTheirBackgroundAndText(string name, string json)
    {
        ThemeFileData imported = await ReadAsync(json, name + ".json");
        Assert.NotNull(imported.ImportReport);
        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, ThemePaletteTests.Base(imported.BaseTheme));
        ThemePreview preview = new ThemeConfiguratorModel(fitted.Overrides, ThemePaletteTests.Base, fitted.BaseTheme).Preview(fitted.BaseTheme);
        Assert.Empty(preview.Contrast.Errors);
        Assert.Equal(imported.Overrides.For(imported.BaseTheme)["Workspace.Background"], fitted.Overrides.For(fitted.BaseTheme)["Workspace.Background"]);
        Assert.Equal(imported.Overrides.For(imported.BaseTheme)["Workspace.Text"], fitted.Overrides.For(fitted.BaseTheme)["Workspace.Text"]);
        foreach (ThemeImportEntry entry in fitted.ImportReport!.ByOutcome(ThemeImportOutcome.AdjustedForContrast))
            Assert.Equal(fitted.Overrides.For(fitted.BaseTheme)[entry.TargetSeed!], entry.FinalHex, ignoreCase: true);
    }

    [Fact]
    public async Task ImportedThemeCanBeSavedAndSharedAsNativeJson()
    {
        ThemeFileData imported = await ReadAsync(Nord, "nord.json");
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd(imported.Name, imported.BaseTheme, imported.Overrides,
            out _, out UserTheme? theme));
        using var stream = new MemoryStream(ThemeFile.Serialize(theme!), writable: false);
        ThemeFileData again = await ThemeFile.ReadAsync(stream, "nord.theme.json");
        Assert.Null(again.Origin);
        Assert.Equal(imported.Overrides, again.Overrides);
    }

    [Fact]
    public async Task ForeignFileLimitIsTheSettingAndNativeFilesKeepTheirFixedBound()
    {
        // Pad a valid VS Code document with spaces to exactly the default limit: accepted; one byte more: refused.
        int limit = Config.ForeignThemeFileKiBDefault * 1024;
        byte[] atLimit = Encoding.UTF8.GetBytes(LightPlus.PadRight(limit));
        Assert.Equal("Example Light+", (await ThemeFile.ReadAsync(new MemoryStream(atLimit, writable: false), "light.json")).Name);

        byte[] over = Encoding.UTF8.GetBytes(LightPlus.PadRight(limit + 1));
        using var chunked = new ChunkedStream(over);
        ThemeFileException tooLarge = await Assert.ThrowsAsync<ThemeFileException>(() => ThemeFile.ReadAsync(chunked, "light.json"));
        Assert.Equal(ThemeFileError.TooLarge, tooLarge.Reason);
        // Nothing beyond the limit plus one byte is read from a non-seekable stream.
        Assert.Equal(limit + 1, chunked.BytesRead);

        // The minimum setting is just above the fixed native bound, the maximum accepts a 2 MiB document.
        byte[] small = Encoding.UTF8.GetBytes(LightPlus.PadRight(Config.ForeignThemeFileKiBMinimum * 1024 + 1));
        Assert.Equal(ThemeFileError.TooLarge, (await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFile.ReadAsync(new MemoryStream(small, writable: false), "light.json", default, Config.ForeignThemeFileKiBMinimum))).Reason);
        byte[] big = Encoding.UTF8.GetBytes(LightPlus.PadRight(Config.ForeignThemeFileKiBMaximum * 1024));
        Assert.Equal("Example Light+", (await ThemeFile.ReadAsync(new MemoryStream(big, writable: false), "light.json", default,
            Config.ForeignThemeFileKiBMaximum)).Name);
        // A setting outside its range is clamped, never trusted.
        Assert.Equal(ThemeFileError.TooLarge, (await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFile.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(LightPlus.PadRight(Config.ForeignThemeFileKiBMaximum * 1024 + 1)), writable: false),
                "light.json", default, int.MaxValue))).Reason);

        // Native files and KDE/Base16 files keep 32 KiB whatever the setting says.
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("Ocean", ThemeTokenTheme.Dark, ThemeColorOverrides.Empty, out _, out UserTheme? theme));
        string nativeText = Encoding.UTF8.GetString(ThemeFile.Serialize(theme!)).PadRight(ThemeFile.MaximumBytes + 100);
        using var nativeStream = new ChunkedStream(Encoding.UTF8.GetBytes(nativeText));
        Assert.Equal(ThemeFileError.TooLarge, (await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFile.ReadAsync(nativeStream, "ocean.theme.json", default, Config.ForeignThemeFileKiBMaximum))).Reason);
        Assert.Equal(ThemeFile.MaximumBytes + 1, nativeStream.BytesRead);

        byte[] largeYaml = Encoding.UTF8.GetBytes("system: \"base16\"\n".PadRight(ThemeFile.MaximumBytes + 100, '#'));
        Assert.Equal(ThemeFileError.TooLarge, (await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFile.ReadAsync(new MemoryStream(largeYaml, writable: false), "x.yaml", default, Config.ForeignThemeFileKiBMaximum))).Reason);
    }

    [Fact]
    public void ForeignFileSettingHasDefaultMinimumAndMaximumAndSurvivesCopyCloneAndTransfer()
    {
        Assert.Equal((256, 32, 2048), (Config.ForeignThemeFileKiBDefault, Config.ForeignThemeFileKiBMinimum, Config.ForeignThemeFileKiBMaximum));
        Assert.Equal(Config.ForeignThemeFileKiBDefault, new Config().ForeignThemeFileKiB);
        Assert.Equal(Config.ForeignThemeFileKiBDefault, JsonSerializer.Deserialize<Config>("{}")!.ForeignThemeFileKiB);

        foreach (int value in new[] { Config.ForeignThemeFileKiBMinimum, Config.ForeignThemeFileKiBMaximum, 300 })
        {
            Config original = new() { ForeignThemeFileKiB = value };
            original.Validate();
            Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize<Config>()!;
            Config applied = new();
            applied.CopySettingsFieldsFrom(imported);
            Config copied = new();
            copied.CopyFrom(applied);
            foreach (Config copy in new[] { imported, applied, copied, copied.Clone() })
                Assert.Equal(value, copy.ForeignThemeFileKiB);
        }

        foreach ((int invalid, int clamped) in new[]
                 {
                     (Config.ForeignThemeFileKiBMinimum - 1, Config.ForeignThemeFileKiBMinimum),
                     (Config.ForeignThemeFileKiBMaximum + 1, Config.ForeignThemeFileKiBMaximum),
                     (int.MinValue, Config.ForeignThemeFileKiBMinimum)
                 })
        {
            Config draft = new() { ForeignThemeFileKiB = invalid };
            Assert.Equal(nameof(Config.ForeignThemeFileKiB), Assert.Throws<ArgumentOutOfRangeException>(draft.Validate).ParamName);
            Config loaded = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(draft))!;
            Assert.Equal(clamped, loaded.ForeignThemeFileKiB);
            loaded.Validate();
        }
    }

    [Theory]
    [InlineData((int)ThemeImportOrigin.VsCode, "settings.userThemes.importVsCodeNotice")]
    [InlineData((int)ThemeImportOrigin.VsCodeInferred, "settings.userThemes.importVsCodeInferredNotice")]
    [InlineData((int)ThemeImportOrigin.WindowsTerminal, "settings.userThemes.importWindowsTerminalNotice")]
    public void EachForeignJsonOriginHasItsOwnNoticeInEveryLanguage(int originValue, string key)
    {
        ThemeImportOrigin origin = (ThemeImportOrigin)originValue;
        Assert.Equal(key, ThemeColorsText.ImportOriginNoticeKey(origin));
        Assert.True(BuiltInCatalog.English.ContainsKey(key));
        Assert.True(BuiltInCatalog.German.ContainsKey(key));
        Assert.NotEqual(BuiltInCatalog.English[key], BuiltInCatalog.German[key]);
        foreach (string newKey in new[]
                 {
                     key, "budgets.foreignThemeFileKiB", "budgets.foreignThemeFileKiBHint", "settings.userThemes.schemeTitle",
                     "settings.userThemes.schemeIntro", "settings.userThemes.schemeAccept"
                 })
            Assert.True(BuiltInCatalog.English.ContainsKey(newKey), newKey);
    }

    private static async Task<ThemeFileData> ReadAsync(string text, string name, ThemeSchemeSelector? selectScheme = null)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text), writable: false);
        return await ThemeFile.ReadAsync(stream, name, default, Config.ForeignThemeFileKiBDefault, selectScheme);
    }

    private const string ReferenceThemePrefix = "MeowChan.DesktopTests.Fixtures.ReferenceThemes.";

    private static string ReferenceFile(string fileName)
    {
        using Stream? stream = typeof(ExternalJsonThemesTests).Assembly.GetManifestResourceStream(ReferenceThemePrefix + fileName);
        Assert.True(stream is not null, "Missing reference theme file " + fileName);
        using var reader = new StreamReader(stream!, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // VS Code resolves a theme's include under the file's own members (colors merge per key, token colors
    // concatenate). MeowChan never opens the include, so the tests resolve the reference file's actual
    // inheritance from the checked-in files and import the resolved material.
    private static string ResolveInheritance(string fileName)
    {
        JsonObject own = JsonNode.Parse(ReferenceFile(fileName))!.AsObject();
        if (!own.TryGetPropertyValue("include", out JsonNode? include)
            || include is not JsonValue value || !value.TryGetValue<string>(out string? target) || target is null)
            return own.ToJsonString();

        JsonObject merged = JsonNode.Parse(ResolveInheritance(Path.GetFileName(target)!))!.AsObject();
        foreach (KeyValuePair<string, JsonNode?> member in own)
        {
            if (member.Key is "colors" or "semanticTokenColors" && member.Value is JsonObject ownMap
                && merged[member.Key] is JsonObject baseMap)
            {
                foreach (KeyValuePair<string, JsonNode?> entry in ownMap) baseMap[entry.Key] = entry.Value?.DeepClone();
            }
            else if (member.Key == "tokenColors" && member.Value is JsonArray ownTokens && merged["tokenColors"] is JsonArray baseTokens)
            {
                foreach (JsonNode? token in ownTokens) baseTokens.Add(token?.DeepClone());
            }
            else
            {
                merged[member.Key] = member.Value?.DeepClone();
            }
        }
        return merged.ToJsonString();
    }

    private sealed class ChunkedStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal int BytesRead { get; private set; }
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer[..Math.Min(buffer.Length, 4099)], cancellationToken);
            BytesRead += read;
            return read;
        }
    }
}
