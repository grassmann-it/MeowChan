using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using SkiaSharp;

namespace MeowChan.DesktopTests;

// Theme mapping, embedded assets and live changes on an isolated headless platform.
[CollectionDefinition("Theme logo", DisableParallelization = true)]
public sealed class ThemeLogoCollection;

[Collection("Theme logo")]
public sealed class ThemeLogoTests : IDisposable
{
    private const string Orange = "avares://MeowChan/Assets/meowchan.png";
    private const string Grey = "avares://MeowChan/Assets/meowchan-dark.png";

    // The mascot store is process-wide; every test here leaves it unbound so the next one starts with the built-in cats.
    public void Dispose() => MascotStore.Unbind();

    [Fact]
    public void LightShowsTheOrangeCatAndDarkTheGreyCat()
    {
        Assert.Equal(Orange, ThemeLogo.LightAsset);
        Assert.Equal(Grey, ThemeLogo.DarkAsset);
        Assert.Equal(Orange, ThemeLogo.AssetFor(ThemeVariant.Light));
        Assert.Equal(Grey, ThemeLogo.AssetFor(ThemeVariant.Dark));
    }

    [Fact]
    public void UnresolvedVariantsFallBackToTheOrangeCat()
    {
        Assert.Equal(Orange, ThemeLogo.AssetFor(null));
        Assert.Equal(Orange, ThemeLogo.AssetFor(ThemeVariant.Default));
    }

    [Fact]
    public void CustomVariantsFollowTheVariantTheyInherit()
    {
        Assert.Equal(Grey, ThemeLogo.AssetFor(new ThemeVariant("Night", ThemeVariant.Dark)));
        Assert.Equal(Orange, ThemeLogo.AssetFor(new ThemeVariant("Paper", ThemeVariant.Light)));
        Assert.Equal(Orange, ThemeLogo.AssetFor(new ThemeVariant("Unrelated", null)));
    }

    [Fact]
    public void BothCatsAreEmbeddedAsTheRepositoryFilesAndAreDifferentImages()
    {
        byte[] orange = Resource(Orange), grey = Resource(Grey);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Repository(), "Assets/meowchan.png")), orange);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Repository(), "Assets/meowchan-dark.png")), grey);
        Assert.NotEqual(SHA256.HashData(orange), SHA256.HashData(grey));
        // Pixels, not only bytes: the orange cat is far warmer than the grey tabby (about 63 against 29).
        Assert.True(RedOverBlue(orange) > 46, "The light-theme logo is not the orange cat.");
        Assert.True(RedOverBlue(grey) < 46, "The dark-theme logo is not the grey cat.");
    }

    [Theory]
    [InlineData("meowchan-source.png")]
    [InlineData("meowchan-dark-source.png")]
    public void BrandingMastersArePresentOnlyInTheSourceTree(string filename)
    {
        string path = "Assets/branding/" + filename;
        Assert.True(File.Exists(Path.Combine(Repository(), path)));
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<IAssetLoader>().ToConstant(new StandardAssetLoader());
        Assert.False(AssetLoader.Exists(new Uri("avares://MeowChan/" + path)));
    }

    [Fact]
    public void AnAlreadyCreatedConsumerSwitchesLiveAndFollowsOnlyOnce() => OnOwnedDispatcher(() =>
    {
        var scope = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Light };
        var consumer = new Border();
        scope.Child = consumer;
        List<string> shown = [];
        ThemeLogo.Follow(consumer, variant => shown.Add(ThemeLogo.AssetFor(variant)));
        ThemeLogo.Follow(consumer, variant => shown.Add("second subscription"));
        Assert.Equal([Orange], shown);
        scope.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal([Orange, Grey], shown);
        scope.RequestedThemeVariant = ThemeVariant.Light;
        Assert.Equal([Orange, Grey, Orange], shown);
    });

    // Windows, images and the tray read the logo only through ThemeLogo; no consumer picks a cat itself.
    [Fact]
    public void OnlyThemeLogoNamesTheLogoAssets()
    {
        string repository = Repository();
        IEnumerable<string> sources = Directory.EnumerateFiles(Path.Combine(repository, "Desktop"), "*.*", SearchOption.AllDirectories)
            .Append(Path.Combine(repository, "App.axaml")).Append(Path.Combine(repository, "App.axaml.cs"))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal));
        string[] naming = sources.Where(file => File.ReadAllText(file).Contains("Assets/meowchan", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(repository, file).Replace('\\', '/')).ToArray();
        Assert.Equal(["Desktop/ThemeLogo.cs"], naming);
    }

    // Window, tray, dialog and header logos follow the theme; About keeps the documentation pair.
    [Fact]
    public void HeaderShowsOneThemeCatWhileAboutKeepsTheDocumentationPair()
    {
        string repository = Repository();
        string Read(string path) => File.ReadAllText(Path.Combine(repository, path));

        string mainAxaml = Read("Desktop/Shell/MainWindow.axaml"), mainCode = Read("Desktop/Shell/MainWindow.axaml.cs");
        Assert.Matches(@"<Image x:Name=""WorkspaceLogo"" Width=""(\d+)"" Height=""\1""", mainAxaml);
        Assert.DoesNotContain("WorkspaceLogoDark", mainAxaml);
        Assert.DoesNotContain("WorkspaceLogoPair", mainAxaml);
        Assert.Contains("ThemeLogo.FollowHeader(WorkspaceLogo, this);", mainCode);
        Assert.DoesNotContain("ThemeLogo.ShowPair(WorkspaceLogo", mainCode);

        string aboutAxaml = Read("Desktop/Views/About/AboutWindow.axaml"), aboutCode = Read("Desktop/Views/About/AboutWindow.axaml.cs");
        Assert.Matches(@"<Image x:Name=""CatLogo"" Width=""(\d+)"" Height=""\1""", aboutAxaml);
        Assert.Matches(@"<Image x:Name=""CatLogoDark"" Width=""(\d+)"" Height=""\1""", aboutAxaml);
        Assert.Contains("CatLogoPair", aboutAxaml);
        Assert.Contains("ThemeLogo.ShowPair(CatLogo, CatLogoDark);", aboutCode);
        Assert.DoesNotContain("ThemeLogo.Follow(CatLogo)", aboutCode);
        Assert.DoesNotContain("ThemeLogo.Follow(CatLogoDark)", aboutCode);
        Assert.Contains("AutomationProperties.SetName(CatLogoPair, Texts.T(\"about.logoDescription\"));", aboutCode);
        Assert.Equal(2, Regex.Matches(aboutAxaml, @"<Image x:Name=""CatLogo(Dark)?""[^>]*AccessibilityView=""Raw""").Count);

        // Other windows and the tray keep their theme-based single icon.
        Assert.Contains("_trayLogo = ThemeLogo.Follow(trayIcon);", Read("Desktop/Shell/MainWindow.axaml.cs"));
        Assert.Contains("ThemeLogo.Follow(this);", Read("Desktop/Views/Settings/SettingsWindow.axaml.cs"));
        Assert.Contains("ThemeLogo.Follow(this);", Read("Desktop/Views/Settings/FirstRunSetupWindow.axaml.cs"));
        Assert.Contains("ThemeLogo.Follow(this);", Read("Desktop/StartupErrorWindow.cs"));
    }

    // The notices, README and About window all name the photographer and carry both links.
    [Fact]
    public void PhotoCreditCarriesBothLinksInNoticesReadmeAndAbout()
    {
        string repository = Repository();
        string notices = File.ReadAllText(Path.Combine(repository, "THIRD-PARTY-NOTICES.md"));
        string readme = File.ReadAllText(Path.Combine(repository, "README.md"));
        string about = File.ReadAllText(Path.Combine(repository, "Desktop/Views/About/AboutWindow.axaml"));
        const string name = "Alexander Huxel · Webentwicklung Huxel";
        string[] links = ["https://webentwicklung-huxel.de/", "https://flickr.com/people/204852984@N05/"];
        Assert.Equal(name, AboutWindow.PhotoCreditName);
        Assert.Contains(name, notices);
        foreach (string link in links) Assert.Contains(link, notices);
        string readmeCredit = Assert.Single(readme.Split('\n'), line => line.Contains("Alexander Huxel", StringComparison.Ordinal));
        Assert.Contains($"[Webentwicklung Huxel]({links[0]})", readmeCredit);
        Assert.Contains($"[Flickr]({links[1]})", readmeCredit);
        foreach (string link in links) Assert.Matches($@"Tag=""{Regex.Escape(link)}""\s+Click=""OnLinkClick""", about);
        Assert.Contains("6c9024b7220b6e015eeeb36aec9763fa5d804224b2b9e260caa7c4947c8436b1", notices);
        Assert.Contains("Used with the permission of Alexander Huxel for the projects of Tom Graßmann, on condition of attribution by name, as stated by the project owner on 12 November 2026.",
            Regex.Replace(notices, @"\s+", " "));
        Assert.DoesNotContain("Creative Commons", notices.Split("Cat photographs for both sets")[1].Split("## Resolved")[0]);
        Assert.DoesNotContain("provenance as not assessed", notices);
        // Both cats are credited and named; the grey tabby keeps its recorded ImageGen provenance.
        string grey = notices[notices.IndexOf("Grey tabby", StringComparison.Ordinal)..notices.IndexOf("Orange (Simba)", StringComparison.Ordinal)];
        Assert.Contains("OpenAI ImageGen", grey);
        Assert.Contains("Mila", grey);
        Assert.Contains("Simba (orange) and Mila (grey)", notices);
        Assert.Contains("12 November 2026", notices);
        Assert.Contains("Mila (grey)", readmeCredit);
        Assert.Contains("Simba (orange)", readmeCredit);
        Assert.DoesNotContain("unknown", grey, StringComparison.OrdinalIgnoreCase);
        // Localized label text exists in the catalog and the machine-translated packs, with the name as a placeholder.
        foreach (string key in new[] { "about.photoCredit", "about.photoCreditFlickr", "about.logoSimba", "about.logoMila" })
        {
            Assert.Contains(R08dAboutCatalog.Entries, entry => entry.Key == key && !entry.English.Contains("Huxel") && (key.StartsWith("about.logo", StringComparison.Ordinal) || (entry.English.Contains("{0}") && entry.German.Contains("{0}"))));
            foreach (string code in new[] { "es", "fr", "ru" })
                Assert.Contains($"\"{key}\": \"", File.ReadAllText(Path.Combine(repository, $"Desktop/Localization/Packs/{code}.json")));
        }
    }

    // TS-30: an own mascot replaces the header, the windows and the tray; the asset mapping and the About pair stay as they are.
    [Fact]
    public void AnOwnMascotReplacesTheSurfacesButNotTheAboutPairOrTheAssetMapping() => OnOwnedDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        StoreMascot(directory.Path, (MascotSlot.Light, "light.png"), (MascotSlot.Dark, "dark.png"));
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);

        Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), ThemeLogo.BitmapFor(ThemeVariant.Light));
        Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark), ThemeLogo.BitmapFor(ThemeVariant.Dark));
        Assert.NotSame(ThemeLogo.BuiltInIconFor(ThemeVariant.Light), ThemeLogo.IconFor(ThemeVariant.Light));
        Assert.Equal(Orange, ThemeLogo.AssetFor(ThemeVariant.Light));
        Assert.Equal(Grey, ThemeLogo.AssetFor(ThemeVariant.Dark));

        var orange = new Image();
        var grey = new Image();
        ThemeLogo.ShowPair(orange, grey);
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), orange.Source);
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark), grey.Source);
    });

    // A single picture serves both variants, and the tray follows the window picture of its variant when it has no slot of its own.
    [Fact]
    public void ASinglePictureServesBothVariantsAndTheTray()
    {
        using IDisposable assets = AssetScope();
        using TempDirectory directory = new();
        StoreMascot(directory.Path, (MascotSlot.Light, "light.png"));
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);

        Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), ThemeLogo.BitmapFor(ThemeVariant.Light));
        Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark), ThemeLogo.BitmapFor(ThemeVariant.Dark));
        Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), ThemeLogo.BitmapFor(ThemeVariant.Light, tray: true));
        Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark), ThemeLogo.BitmapFor(ThemeVariant.Dark, tray: true));
        Assert.Same(MascotStore.TryBitmap(MascotSlot.Light), ThemeLogo.BitmapFor(ThemeVariant.Dark));
    }

    // A package without a filled slot and the built-in mode both keep the cats, so an incomplete package never hides them.
    [Fact]
    public void APackageWithoutAFilledSlotAndTheBuiltInModeKeepTheCats()
    {
        using IDisposable assets = AssetScope();
        using TempDirectory directory = new();
        StoreMascot(directory.Path);
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);
        Assert.False(MascotStore.HasOwnMascot);
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), ThemeLogo.BitmapFor(ThemeVariant.Light));
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark), ThemeLogo.BitmapFor(ThemeVariant.Dark));

        StoreMascot(directory.Path, (MascotSlot.Light, "light.png"));
        MascotStore.Bind(directory.Path, Config.MascotModeBuiltin);
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), ThemeLogo.BitmapFor(ThemeVariant.Light));
    }

    // The sepia slot answers in the sepia theme only; the light and dark slots stay what they are.
    [Fact]
    public void TheSepiaSlotAnswersInTheSepiaThemeOnly()
    {
        using IDisposable assets = AssetScope();
        using TempDirectory directory = new();
        StoreMascot(directory.Path, (MascotSlot.Light, "light.png"), (MascotSlot.Sepia, "sepia.png"));
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);

        Assert.Same(MascotStore.TryBitmap(MascotSlot.Sepia), ThemeLogo.BitmapFor(ThemePreference.SepiaVariant));
        Assert.Same(MascotStore.TryBitmap(MascotSlot.Light), ThemeLogo.BitmapFor(ThemeVariant.Light));
        Assert.Same(MascotStore.TryBitmap(MascotSlot.Light), ThemeLogo.BitmapFor(ThemeVariant.Dark));
    }

    [Fact]
    public void TheHeaderShowsTheBuiltInCatsWhenTheMascotIsHidden() => OnOwnedDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var header = new Image();
        var scope = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Light, Child = header };
        ThemeLogo.FollowHeader(header);
        Assert.True(header.IsVisible);

        MascotStore.SetMode(Config.MascotModeHidden);
        Assert.True(header.IsVisible);
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), header.Source);
        Assert.Same(ThemeLogo.BuiltInIconFor(ThemeVariant.Light), ThemeLogo.IconFor(ThemeVariant.Light));

        scope.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.True(header.IsVisible);
        Assert.Same(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Dark), header.Source);

        MascotStore.SetMode(Config.MascotModeBuiltin);
        Assert.True(header.IsVisible);
    });

    [Fact]
    public void ReattachingTheHeaderRestoresTheSameMascot() => OnOwnedDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var header = new Image();
        var window = new Window { Content = header };
        try
        {
            ThemeLogo.FollowHeader(header, window);
            window.Show();
            window.UpdateLayout();
            var picture = Assert.IsType<Bitmap>(header.Source);

            window.Content = null;
            window.UpdateLayout();
            header.Source = null;
            header.IsVisible = false;
            window.Content = header;
            window.UpdateLayout();

            Assert.Same(picture, header.Source);
            Assert.True(header.IsEffectivelyVisible);
            Assert.Equal(1d, header.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void OpenWindowAndTrayFollowThemeAndMascotChangesTogether() => OnOwnedDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        StoreMascot(directory.Path, (MascotSlot.Light, "light.png"), (MascotSlot.Dark, "dark.png"),
            (MascotSlot.TrayDark, "tray-dark.png"));
        MascotStore.Bind(directory.Path, Config.MascotModeBuiltin);
        Application app = Application.Current!;
        app.RequestedThemeVariant = ThemeVariant.Light;
        var window = new Window();
        using var tray = new TrayIcon();
        using IDisposable subscription = ThemeLogo.Follow(tray);
        try
        {
            ThemeLogo.Follow(window);
            window.Show();
            WindowIcon simba = ThemeLogo.BuiltInIconFor(ThemeVariant.Light);
            WindowIcon mila = ThemeLogo.BuiltInIconFor(ThemeVariant.Dark);
            Assert.NotSame(simba, mila);
            Assert.Same(simba, window.Icon);
            Assert.Same(simba, tray.Icon);

            app.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Same(mila, window.Icon);
            Assert.Same(mila, tray.Icon);

            MascotStore.SetMode(Config.MascotModeCustom);
            Assert.Equal("dark.png", Path.GetFileName(ThemeLogo.CustomFileFor(app.ActualThemeVariant)));
            Assert.NotNull(window.Icon);
            Assert.Same(MascotStore.TryIcon(MascotSlot.Dark), window.Icon);
            Assert.NotNull(tray.Icon);
            Assert.Same(MascotStore.TryIcon(MascotSlot.TrayDark), tray.Icon);
            Assert.NotSame(window.Icon, tray.Icon);

            app.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Equal("light.png", Path.GetFileName(ThemeLogo.CustomFileFor(app.ActualThemeVariant)));
            Assert.NotNull(window.Icon);
            Assert.Same(MascotStore.TryIcon(MascotSlot.Light), window.Icon);
            Assert.Same(window.Icon, tray.Icon);

            MascotStore.SetMode(Config.MascotModeBuiltin);
            Assert.Same(simba, window.Icon);
            Assert.Same(simba, tray.Icon);
            subscription.Dispose();
            app.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Same(mila, window.Icon);
            Assert.Same(simba, tray.Icon);
        }
        finally { window.Close(); }
    });

    // Header, every open window and the tray follow a mascot change at once, without a restart.
    [Fact]
    public void EveryFollowerReappliesWhenTheMascotChanges() => OnOwnedDispatcher(() =>
    {
        using IDisposable assets = AssetScope();
        using TempDirectory directory = new();
        StoreMascot(directory.Path, (MascotSlot.Light, "light.png"));
        MascotStore.Bind(directory.Path, Config.MascotModeBuiltin);

        var scope = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Light };
        var consumer = new Border();
        scope.Child = consumer;
        List<bool> own = [];
        ThemeLogo.Follow(consumer, variant => own.Add(!ReferenceEquals(ThemeLogo.BitmapFor(variant), ThemeLogo.BuiltInBitmapFor(variant))));
        Assert.Equal([false], own);

        MascotStore.SetMode(Config.MascotModeCustom);
        Assert.Equal([false, true], own);

        MascotStore.SetMode(Config.MascotModeBuiltin);
        Assert.Equal([false, true, false], own);
    });

    [Fact]
    public void ClosedWindowAndItsHeaderStopFollowingWhileAnOpenWindowStillUpdates() => OnOwnedDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var header = new Image();
        var closed = new Window { Content = header };
        var open = new Window();
        try
        {
            int closedUpdates = 0;
            int openUpdates = 0;
            ThemeLogo.Follow(closed, _ => closed.Tag = ++closedUpdates);
            ThemeLogo.Follow(open, _ => open.Tag = ++openUpdates);
            ThemeLogo.FollowHeader(header, owner: closed);
            Assert.Equal(1, closedUpdates);
            Assert.Equal(1, openUpdates);

            closed.Show();
            open.Show();
            closed.Close();
            header.Source = null;
            int updatesAtClose = closedUpdates;
            int openUpdatesBeforeSwitch = openUpdates;
            MascotStore.SetMode(Config.MascotModeHidden);

            Assert.Equal(updatesAtClose, closedUpdates);
            Assert.True(header.IsVisible);
            Assert.Null(header.Source);
            Assert.Equal(openUpdatesBeforeSwitch + 1, openUpdates);
        }
        finally
        {
            if (closed.IsVisible) closed.Close();
            open.Close();
        }
    });

    [Fact]
    public void ACallbackThatCapturesItsElementDoesNotRootIt() => OnOwnedDispatcher(() =>
    {
        WeakReference consumer = FollowDiscardedConsumer();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(consumer.IsAlive);
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference FollowDiscardedConsumer()
    {
        var consumer = new Border();
        ThemeLogo.Follow(consumer, variant => consumer.Tag = variant);
        return new WeakReference(consumer);
    }

    private static IDisposable AssetScope()
    {
        IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<IAssetLoader>().ToConstant(new StandardAssetLoader());
        SkiaPlatform.Initialize();
        return scope;
    }

    private static void StoreMascot(string profile, params (MascotSlot Slot, string File)[] slots)
    {
        string root = Path.Combine(profile, MascotStore.DirectoryName);
        Directory.CreateDirectory(root);
        var builder = System.Collections.Immutable.ImmutableDictionary.CreateBuilder<MascotSlot, string>();
        foreach ((MascotSlot slot, string file) in slots)
        {
            byte[] source = MascotStoreTests.Png(320, 320, new SkiaSharp.SKColor(40, 90, 160, 255));
            byte[] normalized = MascotStore.Normalize(new MemoryStream(source), source.Length,
                fileCeilingBytes: 8 * 1024 * 1024, sourceEdgePx: 4096, edge: MascotStore.EdgeFor(slot), token: CancellationToken.None);
            File.WriteAllBytes(Path.Combine(root, file), normalized);
            builder.Add(slot, file);
        }
        byte[] manifest = MascotStore.SerializeManifest(new MascotManifest("test", "Test", "1.0.0", "Tester", "CC0-1.0", string.Empty, builder.ToImmutable()));
        File.WriteAllBytes(Path.Combine(root, MascotStore.ManifestFileName), manifest);
    }

    // Without a platform there is no registered loader; the standard one reads the same compiled resources.
    private static byte[] Resource(string uri)
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<IAssetLoader>().ToConstant(new StandardAssetLoader());
        Assert.True(AssetLoader.Exists(new Uri(uri)), uri + " is not an Avalonia resource.");
        using Stream stream = AssetLoader.Open(new Uri(uri));
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static double RedOverBlue(byte[] png)
    {
        using SKBitmap bitmap = SKBitmap.Decode(png);
        double weight = 0, sum = 0;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                SKColor pixel = bitmap.GetPixel(x, y);
                if (pixel.Alpha < 128) continue;
                weight += pixel.Alpha;
                sum += (pixel.Red - pixel.Blue) * (double)pixel.Alpha;
            }
        return sum / weight;
    }

    // Same pinned Avalonia 12.1.4 seam as ThreadPriorityContextMenuTests: this nonparallel collection
    // owns the UI dispatcher for the body and restores the process-primary slot afterwards.
    private static void OnOwnedDispatcher(Action test)
    {
        FieldInfo primary = typeof(Dispatcher).GetField("s_uiThread", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Avalonia primary dispatcher slot is missing.");
        object? previous = primary.GetValue(null);
        Dispatcher owner = Dispatcher.CurrentDispatcher;
        try
        {
            primary.SetValue(null, owner);
            owner.Invoke(test, DispatcherPriority.Send);
        }
        finally { primary.SetValue(null, previous); }
    }

    private static string Repository([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
}
