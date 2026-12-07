using MeowChan.Desktop;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using SkiaSharp;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class IconRuntimeTests
{
    private const string Theme = """
        {"format":"meowchan-theme","version":2,"tokens":1,
         "meta":{"id":"example.paper","name":"Paper","version":"1.0.0","license":"CC0-1.0"},
         "base":"Dark","assets":{"icons":"pack:icons"}}
        """;
    private const string Vector = """{"path":"M2,2 L14,2 L8,14 Z","viewBox":16}""";
    private const string Png = """{"file":"masks/search.png"}""";

    [Theory]
    [InlineData(true, 240)]
    [InlineData(false, 30)]
    public void NativeIconsUseTheInkForTheRequestedVariant(bool dark, int ink) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var encoded = new MemoryStream();
        IconRuntime.Native("search", dark).Save(encoded);
        encoded.Position = 0;
        using SKBitmap bitmap = SKBitmap.Decode(encoded);
        SKColor pixel = bitmap.Pixels.MaxBy(color => color.Alpha);

        Assert.True(pixel.Alpha > 128);
        Assert.InRange((int)pixel.Red, ink - 2, ink + 2);
        Assert.Equal(pixel.Red, pixel.Green);
        Assert.Equal(pixel.Red, pixel.Blue);
    });

    [Fact]
    public void OneCatalogCoversFeather_Commands_WorkspaceGlyphs_AndInlineViews() => BooruComponentDispatcher.Run(() =>
    {
        string[] fromPackage = AssetLoader.GetAssets(new Uri("avares://MeowChan/Assets/icons/feather/masks/"), null)
            .Select(uri => uri.AbsolutePath).Where(path => path.EndsWith(".png", StringComparison.Ordinal))
            .Select(path => Path.GetFileNameWithoutExtension(path)!).Order().ToArray();
        Assert.Equal(fromPackage, IconCatalog.Roles.Where(IconCatalog.HasFeatherMask).Order());
        foreach (var command in CommandCatalog.All) Assert.True(IconCatalog.Contains(command.Icon), command.Id);
        foreach (string key in WorkspaceIcons.Keys) Assert.True(IconCatalog.Contains(IconCatalog.Role(key)), key);
        foreach (string file in new[] { "Desktop/Shell/MainWindow.axaml", "Desktop/Views/Archive/ArchivePage.axaml", "Desktop/MenuItemTemplate.axaml" })
        {
            string root = FindRoot();
            XElement[] elements = XDocument.Load(Path.Combine(root, file)).Descendants().ToArray();
            XAttribute[] iconAttributes = elements.SelectMany(element => element.Attributes().Where(attribute =>
                attribute.Name.LocalName is "IconRole.Name" or "IconRole.Glyph"
                || (attribute.Name.LocalName == "Role" && element.Name.LocalName == "IconGlyph"))).ToArray();
            Assert.NotEmpty(iconAttributes);
            foreach (XAttribute attribute in iconAttributes)
            {
                string role = attribute.Name.LocalName == "IconRole.Glyph" ? IconCatalog.InlineGlyph(attribute.Value).Role : attribute.Value;
                Assert.True(IconCatalog.Contains(role), role);
            }
        }
        Assert.Equal("x", IconCatalog.Role(WorkspaceIcons.Close));
        Assert.Equal("refresh-cw", IconCatalog.Role(WorkspaceIcons.Refresh));
    });

    [Fact]
    public void ExistingControlsNativeMenusAndTrayFollowAnInstalledPartialPack() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new() { Theme = ThemePreference.Dark };
        config.SaveConfig(profile.Path);
        IconRuntime.Apply(config);
        Border search = Assert.IsType<Border>(CommandBindings.NamedIcon("search"));
        Border unchanged = Assert.IsType<Border>(CommandBindings.NamedIcon("archive"));
        IconGlyph closeIcon = WorkspaceIcons.Create(WorkspaceIcons.Close);
        IconGlyph chevron = WorkspaceIcons.CreateChevron();
        ShapePath close = Assert.IsType<ShapePath>(closeIcon.Child);
        ShapePath chevronPath = Assert.IsType<ShapePath>(chevron.Child);
        NativeMenuItem nativeMenu = CommandBindings.CreateNativeMenuItem("navigation.booru", () => { });
        NativeMenuItem tray = new();
        string trayRole = TrayMenuModel.PauseIcon(paused: false);
        IconRuntime.FollowNative(tray, trayRole, () => true);
        var field = new SearchBox { Text = "cat", PlaceholderText = "Search" };
        var filter = new FilterTermPicker();
        var menuItem = new MenuItem { Header = "Search", Icon = search };
        var menuRoot = new MenuItem { Header = "Tools", ItemsSource = new[] { menuItem } };
        var menu = new Menu { ItemsSource = new[] { menuRoot } };
        Window window = new()
        {
            Width = 480, Height = 240,
            Content = new StackPanel { Children = { menu, field, filter, unchanged, closeIcon, chevron } }
        };
        window.Show();
        try
        {
            menuRoot.IsSubMenuOpen = true;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Assert.True(menuRoot.IsSubMenuOpen);
            Assert.True(search.IsAttachedToVisualTree());
            var loupe = Assert.IsType<ShapePath>(field.InnerLeftContent);
            var cross = Assert.IsType<ShapePath>(field.ClearButton.Content);
            var plus = Assert.Single(filter.GetVisualDescendants().OfType<ShapePath>(),
                path => IconRole.GetGlyph(path) == "filter-add");
            ShapePath[] vectors = [loupe, cross, plus];
            Geometry?[] originalVectors = vectors.Select(path => path.Data).ToArray();
            Assert.All(originalVectors, geometry => Assert.NotNull(geometry));
            var originalSearch = Assert.IsType<ImageBrush>(search.OpacityMask).Source;
            var originalArchive = Assert.IsType<ImageBrush>(unchanged.OpacityMask).Source;
            var originalClose = Assert.IsAssignableFrom<Geometry>(close.Data);
            var originalChevron = Assert.IsAssignableFrom<Geometry>(chevronPath.Data);
            Bitmap originalMenu = Assert.IsAssignableFrom<Bitmap>(nativeMenu.Icon);
            Bitmap originalTray = Assert.IsAssignableFrom<Bitmap>(tray.Icon);
            Guid id = Guid.NewGuid();
            ThemePack pack = await Read($"\"search\":{Png},\"x\":{Vector},\"plus\":{Vector},\"chevron-down\":{Vector},\"{trayRole}\":{Vector}", MakePng(48));
            Assert.Null(IconRuntime.ActivePack);
            Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd("Paper", ThemeTokenTheme.Dark, pack.Theme.Overrides,
                out UserThemeLibrary library, out UserTheme? theme, pack.Theme.Document, id));
            Assert.NotNull(theme);
            ThemePackStore.Install(profile.Path, new PendingThemePack(id, pack), theme, config.ThemeLimits);
            config.UserThemes = library;
            config.Theme = theme.Preference;
            Assert.True(IconRuntime.NeedsApply(config));
            IconRuntime.Apply(config);

            Assert.Equal("Paper symbols", IconRuntime.ActivePack?.Name);
            Assert.NotSame(originalSearch, Assert.IsType<ImageBrush>(search.OpacityMask).Source);
            Assert.Same(originalArchive, Assert.IsType<ImageBrush>(unchanged.OpacityMask).Source);
            Assert.IsType<ImageBrush>(close.OpacityMask);
            Assert.IsType<ImageBrush>(chevronPath.OpacityMask);
            Assert.NotSame(originalMenu, nativeMenu.Icon);
            Assert.NotSame(originalTray, tray.Icon);
            Assert.All(vectors, path => Assert.IsType<ImageBrush>(path.OpacityMask));
            Assert.True(menuRoot.IsSubMenuOpen);

            config.IconPreference = id.ToString("N");
            config.Theme = ThemePreference.Light;
            Assert.False(IconRuntime.NeedsApply(config));
            Assert.Equal("Paper symbols", IconRuntime.ActivePack?.Name);
            config.IconPreference = IconRuntime.Feather;
            IconRuntime.Apply(config);
            Assert.Null(IconRuntime.ActivePack);
            Assert.Null(close.OpacityMask);
            Assert.Null(chevronPath.OpacityMask);
            Assert.Same(originalClose, close.Data);
            Assert.Same(originalChevron, chevronPath.Data);
            Assert.Equal(originalVectors, vectors.Select(path => path.Data).ToArray());
            Assert.All(vectors, path => Assert.Null(path.OpacityMask));
            Assert.Same(originalArchive, Assert.IsType<ImageBrush>(unchanged.OpacityMask).Source);
            Assert.Same(IconRuntime.Native(trayRole, true), tray.Icon);
        }
        finally
        {
            config.IconPreference = IconRuntime.Feather;
            IconRuntime.Apply(config);
            window.Close();
        }
    });

    [Theory]
    [InlineData(""" "unknown":{"path":"M2,2 L14,2 L8,14 Z","viewBox":16} """)]
    [InlineData(""" "x":{"path":"M2,2 L14,2 L8,14 Z","viewBox":16},"close":{"path":"M2,2 L14,2 L8,14 Z","viewBox":16} """)]
    [InlineData(""" "search":{"file":"../outside.png"} """)]
    [InlineData(""" "search":{"file":"masks/search.svg"} """)]
    [InlineData(""" "search":{"path":"<svg/>","viewBox":16} """)]
    [InlineData(""" "search":{"path":"M2,2 L1e9,2","viewBox":16,"strokeWidth":1} """)]
    [InlineData(""" "search":{"path":"M2,2 L14,2 L8,14 Z","viewBox":16,"renderMode":"color"} """)]
    public async Task RejectsInvalidRolesAndAssets(string icons)
    {
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() => Read(icons));
        Assert.Equal(ThemeFileError.Invalid, error.Reason);
    }

    [Fact]
    public async Task LimitsPngDimensionsBeforeDecodingAndCapsPathLength()
    {
        byte[] png = MakePng(48);
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() =>
            Read($"\"search\":{Png}", png, ThemePackageLimits.Default with { IconMaskMaxDimensionPx = 32 }));
        Assert.Equal(ThemeFileError.TooLarge, error.Reason);
        Assert.Throws<ThemeFileException>(() => IconPack.RasterizePath("M2,2" + new string(' ', IconPack.PathLimit), 16, 1));
    }

    [Fact]
    public void RejectsAStarMaskAssignedToFavorites() => BooruComponentDispatcher.Run(async () =>
    {
        using var source = AssetLoader.Open(new Uri(IconCatalog.FeatherUri("star")));
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() => Read($"\"heart\":{Png}", bytes.ToArray()));
        Assert.Equal(ThemeFileError.Invalid, error.Reason);
        Assert.NotNull(await Read($"\"star\":{Png}", bytes.ToArray()));
    });

    [Fact]
    public void TheFullCatalogFitsEvenTheMinimumCacheBudgetAndLimitsClamp()
    {
        Assert.InRange(IconRuntime.CacheReservationBytes(IconCatalog.Roles.Count(), MediaBadgeIcons.Masks.Length),
            1, ThemePackageLimits.IconCacheMinimum * 1024L * 1024);
        Config config = new() { IconCacheBudgetMiB = -1, IconMaskMaxDimensionPx = int.MaxValue };
        Assert.Equal(ThemePackageLimits.IconCacheMinimum, config.ThemeLimits.IconCacheBudgetMiB);
        Assert.Equal(ThemePackageLimits.IconMaskMaximum, config.ThemeLimits.IconMaskMaxDimensionPx);
        Assert.Equal(config.ThemeLimits, config.Clone().ThemeLimits);
    }

    private static async Task<ThemePack> Read(string icons, byte[]? png = null, ThemePackageLimits? limits = null)
    {
        string manifest = $$"""
            {"format":"meowchan-icon-pack","version":1,"meta":{"id":"paper","name":"Paper symbols","author":"Example","license":"CC0-1.0"},
             "icons":{ {{icons}} }
            }
            """;
        byte[] zip = ThemePackArchiveTests.Zip(Theme, archive =>
        {
            Add(archive, "icons/icons.json", Encoding.UTF8.GetBytes(manifest));
            if (png != null) Add(archive, "icons/masks/search.png", png);
        });
        using var stream = new MemoryStream(zip);
        return await ThemePackArchive.ReadAsync(stream, "paper.meowpack", limits ?? ThemePackageLimits.Default);
    }

    private static void Add(ZipArchive archive, string name, byte[] bytes)
    {
        using var stream = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
        stream.Write(bytes);
    }

    private static byte[] MakePng(int size)
    {
        using var bitmap = new SKBitmap(size, size);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = SKColors.Black };
        canvas.Clear(SKColors.Transparent);
        canvas.DrawRect(size / 4f, size / 4f, size / 2f, size / 2f, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "MeowChan.csproj"))) return directory.FullName;
        throw new DirectoryNotFoundException("The product checkout is unavailable.");
    }
}
