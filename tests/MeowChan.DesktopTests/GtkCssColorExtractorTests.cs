using System.Text;
using System.Text.Json;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class GtkCssColorExtractorTests
{
    [Fact]
    public async Task ExtractsGtkAndLibadwaitaColorsAcrossStreamBoundaries()
    {
        const string css = """
            /* @define-color theme_bg_color red; */
            @define-color ink #eee;
            @define-color theme_text_color @ink;
            @define-color theme_selected_bg_color red;
            @define-color insensitive_fg_color alpha(white, .5);
            button { --view-bg-color: orange; background: url("x;{}"); }
            @media (prefers-color-scheme: light) { :root { --view-bg-color: magenta; } }
            :root {
                --view-bg-color: #141414;
                --window-bg-color: #202020;
                --accent-bg-color: var(--custom-accent, rgb(20 100 200 / 100%));
                --card-bg-color: mix(black, white, 0.25);
                --border-color: /* gap */ shade(#404040, .5)
            }
            """;

        using var stream = new ChunkedStream(Encoding.UTF8.GetBytes("\uFEFF" + css));
        ThemeFileData file = await ThemeFile.ReadAsync(stream, "Palette.CSS");

        Assert.Equal(ThemeImportOrigin.Gtk, file.Origin);
        Assert.Equal(ThemeTokenTheme.Dark, file.BaseTheme);
        Assert.Equal("#141414", Seed(file, "Background"));
        Assert.Equal("#202020", Seed(file, "Panel"));
        Assert.Equal("#EEEEEE", Seed(file, "Text"));
        Assert.Equal("#909090", Seed(file, "Muted"));
        Assert.Equal("#1464C8", Seed(file, "Accent"));
        Assert.Equal("#404040", Seed(file, "Card"));
        Assert.Equal("#202020", Seed(file, "Border"));
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(file.ImportReport);
        Assert.Equal(ThemeImportOutcome.Derived, report.ForSeed("Workspace.Muted")?.Outcome);
        Assert.Equal(ThemeImportOutcome.Omitted, report.ForSource("@theme_selected_bg_color")?.Outcome);
    }

    [Theory]
    [InlineData("#1234", "#05090E")]
    [InlineData("#123456FF", "#123456")]
    [InlineData("rgb(100%, 0%, 0%)", "#FF0000")]
    [InlineData("hsl(120deg 100% 50% / 100%)", "#00FF00")]
    [InlineData("hsla(.66666667turn, 100%, 50%, .5)", "#000080")]
    [InlineData("rgba(0, 0, 255, .5)", "#000080")]
    [InlineData("DarkGrey", "#A9A9A9")]
    [InlineData("rebeccapurple", "#663399")]
    [InlineData("lighter(#808080)", "#A6A6A6")]
    [InlineData("darker(#808080)", "#5A5A5A")]
    public async Task SupportedExpressionsProduceOpaqueSeeds(string expression, string expected)
    {
        ThemeFileData file = await Read($"@define-color theme_base_color black; @define-color borders {expression};");
        Assert.Equal(expected, Seed(file, "Border"));
    }

    [Fact]
    public async Task CyclesAndExcessDepthAreOmittedWhileOtherRolesRemainUsable()
    {
        const string css = """
            @define-color theme_base_color black;
            @define-color theme_bg_color @cycle;
            @define-color cycle @theme_bg_color;
            @define-color theme_text_color alpha(alpha(alpha(alpha(white, 1), 1), 1), 1);
            @define-color borders alpha(alpha(alpha(alpha(alpha(white, 1), 1), 1), 1), 1);
            :root { --accent-bg-color: var(--loop, var(--backup)); --loop: var(--loop); --backup: #88ccff; }
            """;
        ThemeFileData file = await Read(css);

        Assert.Equal("#FFFFFF", Seed(file, "Text"));
        Assert.Equal("#88CCFF", Seed(file, "Accent"));
        Assert.Equal(ThemeImportOutcome.Omitted, file.ImportReport?.ForSource("@theme_bg_color")?.Outcome);
        Assert.Equal(ThemeImportOutcome.Omitted, file.ImportReport?.ForSource("@borders")?.Outcome);
    }

    [Theory]
    [InlineData("@import url(\"resource:///org/gtk/libgtk/theme/Adwaita/gtk-contained-dark.css\");")]
    [InlineData("/* Adwaita is now part of GTK+ 3, this file is no longer used */")]
    public async Task BuiltInResourceStylesheetsHaveAnInformationalResult(string css)
    {
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() => Read(css));
        Assert.Equal(ThemeFileError.GtkResources, error.Reason);
    }

    [Fact]
    public async Task ManualImportReportsItsIgnoredDirectivesWithoutTheirTargets()
    {
        ThemeFileData file = await Read("""
            @import url("/private/account/palette.css");
            @import "https://example.test/other.css";
            @define-color theme_bg_color black;
            """);
        ThemeImportReport report = Assert.IsType<ThemeImportReport>(file.ImportReport);
        Assert.Equal("@import", Assert.Single(report.ByOutcome(ThemeImportOutcome.Omitted)).SourceKey);
        Assert.DoesNotContain(report.Entries, entry => entry.SourceKey?.Contains('/') == true);
    }

    [Fact]
    public async Task CapsBytesAndColorDeclarationsAcrossNonSeekableReads()
    {
        const string definition = "@define-color theme_bg_color black;";
        const int minimum = GtkCssColorExtractor.MinimumKiB;
        string atLimit = definition.PadRight(minimum * 1024);
        Assert.Equal("#000000", Seed(await Read(atLimit, minimum), "Background"));
        var tooLong = await Assert.ThrowsAsync<ThemeFileException>(() => Read(atLimit + " ", minimum));
        Assert.Equal(ThemeFileError.TooLarge, tooLong.Reason);
        var overHardCeiling = await Assert.ThrowsAsync<ThemeFileException>(() => Read(
            definition.PadRight(GtkCssColorExtractor.MaximumKiB * 1024 + 1), int.MaxValue));
        Assert.Equal(ThemeFileError.TooLarge, overHardCeiling.Reason);

        string duplicates = string.Concat(Enumerable.Repeat(definition, GtkCssColorExtractor.MaximumColors));
        Assert.Equal("#000000", Seed(await Read(duplicates), "Background"));
        var tooMany = await Assert.ThrowsAsync<ThemeFileException>(() => Read(duplicates + definition));
        Assert.Equal(ThemeFileError.TooLarge, tooMany.Reason);
    }

    [Theory]
    // Breeze and Breeze Dark GTK 4 palette values from KDE's breeze-gtk.
    [InlineData("#ffffff", "#eff0f1", "#232629", "#3daee9", false)]
    [InlineData("#141618", "#202326", "#fcfcfc", "#3daee9", true)]
    // libadwaita's documented default window, view and blue accent colors.
    [InlineData("#ffffff", "#fafafb", "rgb(0 0 6 / 80%)", "#3584e4", false)]
    [InlineData("#1d1d20", "#222226", "white", "#3584e4", true)]
    public async Task ReferencePalettesPassTheExistingTextContrastGate(string background, string panel, string text,
        string accent, bool dark)
    {
        ThemeTokenTheme expected = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
        ThemeFileData imported = await Read($$"""
            :root {
                --view-bg-color: {{background}};
                --window-bg-color: {{panel}};
                --view-fg-color: {{text}};
                --accent-bg-color: {{accent}};
            }
            """);
        Assert.Equal(expected, imported.BaseTheme);
        ThemePaletteBase basis = ThemePaletteTests.Base(expected);
        ThemeFileData fitted = ExternalThemeContrast.Fit(imported, basis);
        var preview = new ThemeConfiguratorModel(fitted.Overrides, ThemePaletteTests.Base, expected).Preview(expected);
        Assert.Empty(preview.Contrast.Errors);
    }

    [Fact]
    public void ScanLimitDefaultsAndPersistsInConfig()
    {
        Assert.Equal(GtkCssColorExtractor.DefaultKiB, JsonSerializer.Deserialize<Config>("{}")!.GtkCssImportLimitKiB);
        var config = new Config { GtkCssImportLimitKiB = 128 };
        Assert.Equal(128, config.Clone().GtkCssImportLimitKiB);
        Assert.Equal(128, JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(config))!.GtkCssImportLimitKiB);
    }

    private static string Seed(ThemeFileData file, string seed) => file.Overrides.For(file.BaseTheme)["Workspace." + seed];

    private static async Task<ThemeFileData> Read(string css, int limitKiB = GtkCssColorExtractor.DefaultKiB)
    {
        using var stream = new ChunkedStream(Encoding.UTF8.GetBytes(css));
        return await ThemeFile.ReadAsync(stream, "gtk.css", gtkCssLimitKiB: limitKiB);
    }

    private sealed class ChunkedStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 7)], cancellationToken);
    }
}
