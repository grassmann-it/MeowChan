using System.IO.Compression;
using System.Text.Json;
using Json.Schema;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PublishedThemeExamplesTests
{
    [Theory]
    [InlineData("examples/v1-dark.meowtheme.json", "Dark", "#4CC38A")]
    [InlineData("examples/v1-light.meowtheme.json", "Light", "#3B3564")]
    public async Task LegacyExampleKeepsItsFormatAndColors(string file, string variantName, string accent)
    {
        ThemeTokenTheme variant = Enum.Parse<ThemeTokenTheme>(variantName);
        await using FileStream source = File.OpenRead(ThemePath(file));
        ThemeFileData imported = await ThemeFile.ReadAsync(source, file);
        Assert.Null(imported.Document);
        Assert.Equal(variant, imported.BaseTheme);
        Assert.Equal(accent, imported.Overrides.For(variant)["Workspace.Accent"]);
        Assert.Empty(imported.Overrides.For(variant == ThemeTokenTheme.Dark ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark));

        byte[] exported = ThemeFile.Serialize(AddToLibrary(imported));
        ThemeFileData legacy = ThemeFile.ParseV1(exported);
        Assert.Equal(imported.Name, legacy.Name);
        Assert.Equal(variant, legacy.BaseTheme);
        Assert.Equal(imported.Overrides, legacy.Overrides);
        ThemePreview preview = ThemeCustomization.Preview(ThemePaletteTests.Base(variant), legacy.Overrides.ColorsFor(variant));
        Assert.True(preview.Accepted, string.Join(Environment.NewLine, preview.Contrast.Errors));
    }

    [Theory]
    [InlineData("examples/v2-light.meowtheme.json", false)]
    [InlineData("theme-v2.example.json", true)]
    public async Task StandaloneExampleMatchesSchemaAndSurvivesExport(string file, bool followsSystem)
    {
        byte[] source = File.ReadAllBytes(ThemePath(file));
        CheckSchema(source);
        using var stream = new MemoryStream(source);
        ThemeFileData imported = await ThemeFile.ReadAsync(stream, file);
        Assert.Empty(imported.Diagnostics);
        UserTheme theme = AddToLibrary(imported);
        Assert.Equal(followsSystem, theme.FollowsSystem);

        byte[] exported = ThemeFile.Serialize(theme);
        CheckSchema(exported);
        ThemeFileData restored = ThemeFile.Parse(exported);
        Assert.Equal(imported.Overrides, restored.Overrides);
        Assert.Equal(exported, ThemeFile.Serialize(AddToLibrary(restored)));
        CheckAppearanceRoundTrip(imported, restored);
    }

    [Fact]
    public async Task ReferencePackMatchesPublishedSourcesAndItsThemeSurvivesExport()
    {
        string folder = ThemePath("examples/square-compact");
        using ZipArchive pack = ZipFile.OpenRead(ThemePath("examples/square-compact.meowpack"));
        string[] sources = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(sources, pack.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        foreach (ZipArchiveEntry entry in pack.Entries)
        {
            Assert.True(entry.Length <= 20 * entry.CompressedLength, entry.FullName);
            using Stream content = entry.Open();
            using var bytes = new MemoryStream();
            content.CopyTo(bytes);
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, entry.FullName)), bytes.ToArray());
        }

        using (JsonDocument container = ReadJsonEntry("manifest.json"))
        {
            Assert.Equal("meowchan-theme-pack", container.RootElement.GetProperty("format").GetString());
            Assert.Equal(1, container.RootElement.GetProperty("version").GetInt32());
        }

        CheckSchema(File.ReadAllBytes(Path.Combine(folder, "theme.json")));
        using Stream manifest = pack.GetEntry("theme.json")!.Open();
        ThemeFileData imported = await ThemeFile.ReadAsync(manifest, "theme.json");
        ThemeTokenDocument document = Assert.IsType<ThemeTokenDocument>(imported.Document);
        Assert.Equal("CC0-1.0", document.Meta.License);
        Assert.Equal("MeowChan", document.Meta.Author);
        Assert.Equal("builtin:feather", document.Assets?.Icons);
        Assert.Equal("pack:mascots/square-cat", document.Assets?.Mascot);

        const string mascotFolder = "mascots/square-cat/";
        using (JsonDocument mascot = ReadJsonEntry(mascotFolder + "mascot.json"))
        {
            JsonElement root = mascot.RootElement;
            Assert.Equal("meowchan-mascot", root.GetProperty("format").GetString());
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            JsonElement meta = root.GetProperty("meta");
            Assert.Equal("CC0-1.0", meta.GetProperty("license").GetString());
            Assert.Equal("MeowChan", meta.GetProperty("author").GetString());
            Assert.False(string.IsNullOrWhiteSpace(meta.GetProperty("credit").GetString()));
            JsonElement slots = root.GetProperty("slots");
            foreach (string role in new[] { "light", "dark", "trayLight", "trayDark" })
            {
                string picture = role.StartsWith("tray", StringComparison.Ordinal) ? "square-cat-tray.png" : "square-cat.png";
                Assert.Equal(picture, slots.GetProperty(role).GetString());
                Assert.NotNull(pack.GetEntry(mascotFolder + picture));
            }
        }
        Assert.NotNull(pack.GetEntry("LICENSE.txt"));

        UserTheme theme = AddToLibrary(imported);
        Assert.True(theme.FollowsSystem);
        byte[] exported = ThemeFile.Serialize(theme);
        CheckSchema(exported);
        ThemeFileData restored = ThemeFile.Parse(exported);
        ThemeTokenDocument restoredDocument = Assert.IsType<ThemeTokenDocument>(restored.Document);
        Assert.Equal(document.Meta, restoredDocument.Meta);
        Assert.Equal(document.Assets, restoredDocument.Assets);
        Assert.Equal(imported.Overrides, restored.Overrides);
        Assert.Equal(exported, ThemeFile.Serialize(AddToLibrary(restored)));
        ThemeResolution result = CheckAppearanceRoundTrip(imported, restored);

        foreach (ResolvedThemeVariant variant in new[] { result.Dark!, result.Light! })
        {
            ResolvedDesignTokens tokens = variant.Tokens;
            ThemeFontReference font = Assert.IsType<ThemeFontReference>(restoredDocument.Variants[tokens.Theme].Typography?.Ui);
            Assert.Equal("family", font.Source);
            Assert.Equal("IBM Plex Sans", font.Family);
            Assert.Null(font.Asset);

            string accent = tokens.Theme == ThemeTokenTheme.Dark ? "#4CC38A" : "#254C3D";
            Assert.Equal(accent, ThemePalette.Hex(variant.Palette.Colors["Workspace.Accent"]));
            Assert.Equal(0d, tokens.Shape.ControlDip);
            Assert.Equal(0d, tokens.Shape.CardDip);
            Assert.Equal(0d, tokens.Shape.OverlayDip);
            Assert.Equal(0d, tokens.Shape.OuterDip);
            Assert.True(tokens.Shape.PillDip > 0);
            Assert.Equal(DensityPreset.Compact, tokens.Layout.Preset);
            Assert.Equal(0.85, tokens.Layout.DensityScale);
            Assert.Equal(28d, tokens.Layout.ActiveRowHeight);
            Assert.Equal(40d, tokens.Layout.BandTitleBar);
        }

        JsonDocument ReadJsonEntry(string path)
        {
            using Stream entry = pack.GetEntry(path)!.Open();
            return JsonDocument.Parse(entry);
        }
    }

    private static ThemeResolution CheckAppearanceRoundTrip(ThemeFileData imported, ThemeFileData restored)
    {
        ThemeResolution original = ThemeResolver.Resolve(Assert.IsType<ThemeTokenDocument>(imported.Document), ThemePaletteTests.Base);
        ThemeResolution roundTrip = ThemeResolver.Resolve(Assert.IsType<ThemeTokenDocument>(restored.Document), ThemePaletteTests.Base);
        Assert.True(original.Accepted, string.Join(Environment.NewLine, original.Diagnostics));
        Assert.True(roundTrip.Accepted, string.Join(Environment.NewLine, roundTrip.Diagnostics));
        CheckVariant(original.Dark!, roundTrip.Dark!);
        CheckVariant(original.Light!, roundTrip.Light!);
        return roundTrip;

        static void CheckVariant(ResolvedThemeVariant before, ResolvedThemeVariant after)
        {
            Assert.Equal(before.Tokens, after.Tokens);
            Assert.Equal(before.Palette.Colors.OrderBy(pair => pair.Key), after.Palette.Colors.OrderBy(pair => pair.Key));
        }
    }

    private static UserTheme AddToLibrary(ThemeFileData file)
    {
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd(file.Name, file.BaseTheme, file.Overrides,
            out _, out UserTheme? theme, file.Document));
        return Assert.IsType<UserTheme>(theme);
    }

    private static void CheckSchema(byte[] manifest)
    {
        JsonSchema schema = JsonSchema.FromFile(ThemePath("theme-v2.schema.json"));
        using JsonDocument document = JsonDocument.Parse(manifest);
        Assert.True(schema.Evaluate(document.RootElement).IsValid, document.RootElement.GetRawText());
    }

    private static string ThemePath(string relative) => ThemePaletteTests.Root("docs/theming/" + relative);
}
