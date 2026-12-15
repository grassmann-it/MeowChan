using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class DesktopThemeDiscoveryTests
{
    private const string DarkColors = """
        @define-color theme_bg_color #202326;
        @define-color theme_base_color #141618;
        @define-color theme_text_color #fcfcfc;
        """;

    [Fact]
    public async Task ActiveKdeUsesAppliedColorsAndListsInstalledSchemes()
    {
        if (!DesktopThemeDiscovery.IsAvailable) return;
        using var sandbox = new ThemeSandbox();
        const string colors = """
            [Colors:Window]
            BackgroundNormal=32,35,38
            [Colors:View]
            BackgroundNormal=20,22,24
            ForegroundNormal=252,252,252
            ForegroundInactive=161,169,177
            [Colors:Selection]
            BackgroundNormal=61,174,233

            """;
        sandbox.Write("config/kdeglobals", colors + "[General]\nColorScheme=BreezeDark\nAccentColor=143,206,251\n");
        sandbox.Write("color-schemes/BreezeDark.colors", colors);
        sandbox.Write("color-schemes/Other.colors", colors + "[General]\nName=Other Scheme\n");

        var entries = sandbox.Discover(desktop: "KDE");
        var active = entries[0];
        Assert.True(active.Active);
        Assert.Equal(DesktopThemeDiscovery.Kind.Kde, active.Format);
        Assert.Equal("BreezeDark", active.Name);
        Assert.Single(entries, item => item.Name == "BreezeDark");
        Assert.Contains(entries, item => item.Name == "Other" && !item.Active);
        var theme = await sandbox.Read(active);
        Assert.Equal(ThemeImportOrigin.Kde, theme.Origin);
        Assert.Equal("#8FCEFB", Seed(theme, "Accent"));
    }

    [Fact]
    public async Task ActiveGtkHonorsSettingsEnvironmentAndUserOverride()
    {
        if (!DesktopThemeDiscovery.IsAvailable) return;
        using var sandbox = new ThemeSandbox();
        sandbox.Write("config/gtk-4.0/settings.ini", "[Settings]\ngtk-theme-name=Breeze\n");
        sandbox.Write("config/gtk-4.0/colors.css", ":root { --accent-bg-color: #9ADBCA; }");
        sandbox.Write("themes/Breeze/gtk-4.0/gtk.css", "@define-color theme_base_color white;");
        sandbox.Write("themes/Breeze/gtk-4.0/gtk-dark.css", """@import url("../../Breeze-Dark/gtk-4.0/gtk.css");""");
        sandbox.Write("themes/Breeze-Dark/gtk-4.0/gtk.css", DarkColors);

        var active = sandbox.Discover(gtkTheme: "Breeze:dark")[0];
        Assert.True(active.Active);
        Assert.True(active.PreferDark);
        Assert.Equal("Breeze", active.Name);
        var dark = await sandbox.Read(active);
        Assert.Equal("#141618", Seed(dark, "Background"));
        Assert.Equal("#9ADBCA", Seed(dark, "Accent"));
        Assert.Null(dark.ImportReport?.ForSource("@import"));

        var light = await sandbox.Read(sandbox.Discover()[0]);
        Assert.Equal("#FFFFFF", Seed(light, "Background"));
    }

    [Fact]
    public async Task LightDesktopFallsBackToTheOnlyAvailableGtkStylesheetAndReachesPreview()
    {
        if (!DesktopThemeDiscovery.IsAvailable) return;
        using var sandbox = new ThemeSandbox();
        sandbox.Write("themes/DarkOnly/gtk-4.0/gtk-dark.css", DarkColors);

        var entry = Assert.Single(sandbox.Discover(gtkTheme: "DarkOnly"), item => item.Name == "DarkOnly");
        Assert.True(entry.Active);
        Assert.False(entry.PreferDark);
        ThemeFileData theme = await sandbox.Read(entry);
        Assert.Equal("#141618", Seed(theme, "Background"));
        Assert.Equal(ThemeTokenTheme.Dark, theme.BaseTheme);

        ThemePaletteBase basis = ThemePaletteTests.Base(theme.BaseTheme);
        ThemeFileData fitted = ExternalThemeContrast.Fit(theme, basis);
        var preview = new ThemeConfiguratorModel(fitted.Overrides, ThemePaletteTests.Base, theme.BaseTheme).Preview(theme.BaseTheme);
        Assert.Empty(preview.Contrast.Errors);
    }

    [Fact]
    public async Task InstalledThemeCannotReadTraversalExternalUrlsOrSymlinks()
    {
        if (!DesktopThemeDiscovery.IsAvailable) return;
        using var sandbox = new ThemeSandbox();
        sandbox.Write("outside/secret.css", "@define-color theme_selected_bg_color red;");
        sandbox.Write("themes/etc/passwd", "@define-color theme_selected_bg_color red;");
        sandbox.Write("themes/Safe/gtk-4.0/gtk.css", DarkColors + """

            @import "../../etc/passwd";
            @import "../../../outside/secret.css";
            @import "file:///outside/secret.css";
            @import url("https://example.test/secret.css");
            @import "%2e%2e/secret.css";
            @import "linked.css";
            @import "../../LinkedDir/secret.css";
            """);

        File.CreateSymbolicLink(sandbox.PathOf("themes/Safe/gtk-4.0/linked.css"), sandbox.PathOf("outside/secret.css"));
        Directory.CreateSymbolicLink(sandbox.PathOf("themes/LinkedDir"), sandbox.PathOf("outside"));

        var active = sandbox.Discover(gtkTheme: "Safe")[0];
        var theme = await sandbox.Read(active);
        Assert.Equal("#141618", Seed(theme, "Background"));
        Assert.False(theme.Overrides.For(theme.BaseTheme).ContainsKey("Workspace.Accent"));
        Assert.NotNull(theme.ImportReport?.ForSource("@import"));
        Assert.All(theme.ImportReport!.Entries, item => Assert.DoesNotContain("secret", item.SourceKey ?? ""));

        using var stream = File.OpenRead(sandbox.PathOf("themes/Safe/gtk-4.0/gtk.css"));
        var manual = await ThemeFile.ReadAsync(stream, "gtk.css");
        Assert.False(manual.Overrides.For(manual.BaseTheme).ContainsKey("Workspace.Accent"));
    }

    [Fact]
    public async Task ExplicitFileImportDoesNotReadEvenAnAvailableSiblingStylesheet()
    {
        using var sandbox = new ThemeSandbox();
        sandbox.Write("themes/Test/gtk-3.0/gtk.css", """@import "colors.css";""");
        sandbox.Write("themes/Test/gtk-3.0/colors.css", DarkColors);
        using var stream = File.OpenRead(sandbox.PathOf("themes/Test/gtk-3.0/gtk.css"));
        var error = await Assert.ThrowsAsync<ThemeFileException>(() => ThemeFile.ReadAsync(stream, "gtk.css"));
        Assert.Equal(ThemeFileError.Invalid, error.Reason);
    }

    [Fact]
    public async Task IncludeDepthCycleAndAggregateLimitsAreEnforced()
    {
        if (!DesktopThemeDiscovery.IsAvailable) return;
        using var sandbox = new ThemeSandbox();
        const string root = "themes/Test/gtk-4.0/";
        sandbox.Write(root + "gtk.css", DarkColors + "\n@import \"a.css\";");
        sandbox.Write(root + "a.css", """@import "gtk.css"; @import "b.css";""");
        sandbox.Write(root + "b.css", """@import "c.css";""");
        sandbox.Write(root + "c.css", """@import "d.css"; @define-color borders #555555;""");
        sandbox.Write(root + "d.css", "@define-color theme_selected_bg_color red;");
        var active = sandbox.Discover(gtkTheme: "Test")[0];
        var theme = await sandbox.Read(active);
        Assert.Equal("#555555", Seed(theme, "Border"));
        Assert.False(theme.Overrides.For(theme.BaseTheme).ContainsKey("Workspace.Accent"));

        sandbox.Write(root + "gtk.css", (DarkColors + "\n@import \"a.css\";").PadRight(9000));
        sandbox.Write(root + "a.css", "/* padding */".PadRight(9000));
        var error = await Assert.ThrowsAsync<ThemeFileException>(() => sandbox.Read(active, GtkCssColorExtractor.MinimumKiB));
        Assert.Equal(ThemeFileError.TooLarge, error.Reason);

        sandbox.Write(root + "gtk.css", (DarkColors + "\n@import \"a.css\";") + string.Concat(Enumerable.Repeat(
            "@define-color sample black;", GtkCssColorExtractor.MaximumColors / 2)));
        sandbox.Write(root + "a.css", string.Concat(Enumerable.Repeat(
            "@define-color sample black;", GtkCssColorExtractor.MaximumColors / 2)));
        error = await Assert.ThrowsAsync<ThemeFileException>(() => sandbox.Read(active));
        Assert.Equal(ThemeFileError.TooLarge, error.Reason);
    }

    [Fact]
    public async Task AdwaitaWithoutDiskPaletteReturnsHintAndAllowsUserOverrides()
    {
        if (!DesktopThemeDiscovery.IsAvailable) return;
        using var sandbox = new ThemeSandbox();
        var active = sandbox.Discover(desktop: "GNOME")[0];
        Assert.Equal("Adwaita", active.Name);
        var error = await Assert.ThrowsAsync<ThemeFileException>(() => sandbox.Read(active));
        Assert.Equal(ThemeFileError.GtkResources, error.Reason);
        sandbox.Write("config/gtk-4.0/gtk.css", ":root { --accent-bg-color: #9ADBCA; }");
        Assert.Equal("#9ADBCA", Seed(await sandbox.Read(active), "Accent"));
    }

    private static string Seed(ThemeFileData data, string role) => data.Overrides.For(data.BaseTheme)["Workspace." + role];

    private sealed class ThemeSandbox : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("meowchan-desktop-theme-").FullName;

        internal string PathOf(string relative) => Path.Combine(_root, relative);

        internal void Write(string relative, string content)
        {
            string path = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        internal IReadOnlyList<DesktopThemeDiscovery.Entry> Discover(string? gtkTheme = null, string? desktop = "GNOME") =>
            DesktopThemeDiscovery.Discover(new DesktopThemeDiscovery.Locations(PathOf("config"), [PathOf("themes")],
                [PathOf("color-schemes")], gtkTheme, desktop, PreferDark: false), CancellationToken.None);

        internal Task<ThemeFileData> Read(DesktopThemeDiscovery.Entry entry, int limit = GtkCssColorExtractor.DefaultKiB) =>
            DesktopThemeDiscovery.ReadAsync(entry, limit, CancellationToken.None);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
