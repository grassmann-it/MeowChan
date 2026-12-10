using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;
using MeowChan.DesktopTests.DesignLint;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>TS-20: shape.scale reaches every radius role, the Semi mirror and the open window; window chrome never rounds.</summary>
[Collection("Avalonia global state")]
public sealed class ShapeScaleLiveTests
{
    private static ResourceDictionary Published(int shapePercent)
    {
        var config = new Config { PersonalAppearance = new() { ShapePercent = shapePercent } };
        ResolvedDesignTokens tokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Light, config.PersonalDesignTokens).Tokens!;
        var resources = new ResourceDictionary();
        DesignTokenRuntime.WriteResources(resources, tokens);
        return resources;
    }

    private static IEnumerable<string> RoleKeys(ResourceDictionary resources) =>
        resources.Keys.OfType<string>().Where(k => resources[k] is CornerRadius
            && k is not (DesignTokenKeys.ShapeRadiusPill or DesignTokenKeys.ShapeRadiusPillStart or DesignTokenKeys.ShapeRadiusPillEnd));

    [Fact]
    public void ScaleZeroPublishesOnlySquareRoleAndSemiRadii() => BooruComponentDispatcher.Run(() =>
    {
        ResourceDictionary resources = Published(0);
        string[] keys = RoleKeys(resources).ToArray();
        Assert.Contains(DesignTokenKeys.ShapeRadiusCard, keys);
        Assert.Contains(DesignTokenKeys.ShapeRadiusControlTop, keys);
        Assert.Contains("TextBoxDefaultCornerRadius", keys);
        Assert.Contains("MenuFlyoutCornerRadius", keys);
        Assert.All(keys, key => Assert.Equal(default, (CornerRadius)resources[key]!));
        // Default keepPill=true keeps full-round pills even at shape.scale 0; disabling keepPill squares them too.
        Assert.Equal(new CornerRadius(9999), resources[DesignTokenKeys.ShapeRadiusPill]);
        Assert.Equal(new CornerRadius(9999, 0, 0, 9999), resources[DesignTokenKeys.ShapeRadiusPillStart]);
        Assert.Equal(new CornerRadius(0, 9999, 9999, 0), resources[DesignTokenKeys.ShapeRadiusPillEnd]);

        ThemeTokenDocument squarePills = ThemeTokenDocumentFile.Parse("""
            {"format":"meowchan-theme","version":2,"tokens":1,"base":"Light",
             "meta":{"id":"example.squarepill","name":"SquarePill","version":"1.0.0"},
             "shape":{"scale":0,"overrides":{"pill":"scale"}}}
            """u8.ToArray()).Document!;
        ResolvedDesignTokens squared = ThemeTokenResolver.Resolve(squarePills, ThemeTokenTheme.Light).Tokens!;
        var squaredResources = new ResourceDictionary();
        DesignTokenRuntime.WriteResources(squaredResources, squared);
        Assert.Equal(default, (CornerRadius)squaredResources[DesignTokenKeys.ShapeRadiusPill]!);
        Assert.Equal(default, (CornerRadius)squaredResources[DesignTokenKeys.ShapeRadiusPillStart]!);
        Assert.Equal(default, (CornerRadius)squaredResources[DesignTokenKeys.ShapeRadiusPillEnd]!);
    });

    [Fact]
    public void DefaultScalePublishesTheDesignDirectionRadii() => BooruComponentDispatcher.Run(() =>
    {
        ResourceDictionary resources = Published(100);
        Assert.Equal(new CornerRadius(6), resources[DesignTokenKeys.ShapeRadiusCard]);
        Assert.Equal(new CornerRadius(2), resources[DesignTokenKeys.ShapeRadiusMicro]);
        Assert.Equal(new CornerRadius(4), resources[DesignTokenKeys.ShapeRadiusControl]);
        Assert.Equal(new CornerRadius(8), resources[DesignTokenKeys.ShapeRadiusOverlay]);
        Assert.Equal(new CornerRadius(9999), resources[DesignTokenKeys.ShapeRadiusPill]);
        Assert.Equal(new CornerRadius(4, 4, 0, 0), resources[DesignTokenKeys.ShapeRadiusControlTop]);
        Assert.Equal(new CornerRadius(0, 0, 4, 4), resources[DesignTokenKeys.ShapeRadiusControlBottom]);
        Assert.Equal(new CornerRadius(4, 0, 0, 4), resources[DesignTokenKeys.ShapeRadiusControlStart]);
        Assert.Equal(new CornerRadius(0, 4, 4, 0), resources[DesignTokenKeys.ShapeRadiusControlEnd]);
        Assert.Equal(new CornerRadius(9999, 0, 0, 9999), resources[DesignTokenKeys.ShapeRadiusPillStart]);
        Assert.Equal(new CornerRadius(0, 9999, 9999, 0), resources[DesignTokenKeys.ShapeRadiusPillEnd]);
        Assert.DoesNotContain(resources.Keys.OfType<string>(), key => key.StartsWith("Workspace.Radius.", StringComparison.Ordinal));
        foreach (string key in DesignTokenRuntime.SemiControlRadiusKeys) Assert.Equal(new CornerRadius(4), resources[key]);
        foreach (string key in DesignTokenRuntime.SemiCardRadiusKeys) Assert.Equal(new CornerRadius(6), resources[key]);
        foreach (string key in DesignTokenRuntime.SemiOverlayRadiusKeys) Assert.Equal(new CornerRadius(8), resources[key]);
    });

    [Fact]
    public void MaximumScaleGrowsRolesAndKeepsSidesConsistent() => BooruComponentDispatcher.Run(() =>
    {
        ResourceDictionary resources = Published(150);
        Assert.Equal(new CornerRadius(6, 6, 0, 0), resources[DesignTokenKeys.ShapeRadiusControlTop]);
        Assert.Equal(new CornerRadius(9), resources[DesignTokenKeys.ShapeRadiusCard]);
        Assert.Equal(new CornerRadius(12), resources["MenuFlyoutCornerRadius"]);
    });

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(50, 2, 3, 4)]
    [InlineData(100, 4, 6, 8)]
    [InlineData(150, 6, 9, 12)]
    public void OuterWindowAndBandsStayZeroAtEveryScale(int percent, int control, int card, int overlay) => BooruComponentDispatcher.Run(() =>
    {
        var config = new Config { PersonalAppearance = new() { ShapePercent = percent } };
        ResolvedDesignTokens tokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!;
        Assert.Equal(default, tokens.Shape.Outer);
        Assert.Equal(default, tokens.Shape.Band);
        Assert.Equal(0, DesignTokenContract.OuterWindowCornerRadiusDip);
        ResourceDictionary resources = Published(percent);
        Assert.Equal(default, (CornerRadius)resources[DesignTokenKeys.ShapeRadiusOuter]!);
        Assert.Equal(default, (CornerRadius)resources[DesignTokenKeys.ShapeRadiusBand]!);
        Assert.Equal(new CornerRadius(control), resources[DesignTokenKeys.ShapeRadiusControl]);
        Assert.Equal(new CornerRadius(card), resources[DesignTokenKeys.ShapeRadiusCard]);
        Assert.Equal(new CornerRadius(overlay), resources[DesignTokenKeys.ShapeRadiusOverlay]);
    });

    [Fact]
    public void RolesFollowAChangeInAnOpenWindowWithoutRebuildingIt() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var card = new Border();
        card[!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(DesignTokenKeys.ShapeRadiusCard);
        var tab = new Border();
        tab[!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(DesignTokenKeys.ShapeRadiusControlTop);
        var window = new Window { Width = 200, Height = 120, Content = new StackPanel { Children = { card, tab } } };
        try
        {
            window.Show();
            Publish(window, 100);
            Assert.Equal(new CornerRadius(6), card.CornerRadius);
            Assert.Equal(new CornerRadius(4, 4, 0, 0), tab.CornerRadius);
            Publish(window, 0);
            Assert.Equal(default, card.CornerRadius);
            Assert.Equal(default, tab.CornerRadius);
            Publish(window, 150);
            Assert.Equal(new CornerRadius(9), card.CornerRadius);
        }
        finally { window.Close(); }

        static void Publish(Window w, int percent)
        {
            foreach ((object key, object? value) in Published(percent))
                w.Resources[key] = value;
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static string Root()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Desktop", "WorkspaceStyles.axaml"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void TheDisplayedTaggingThumbnailScalesBothFrameAndMaskWithMicroShape() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var pixels = new SKBitmap(32, 32);
        pixels.Erase(SKColors.Red);
        using SKData png = pixels.Encode(SKEncodedImageFormat.Png, 100);
        using Stream stream = png.AsStream();
        using var source = new Bitmap(stream);
        var thumbnail = new TaggingThumbnail(showText: false) { Width = 32, Height = 32 };
        var window = new Window { Width = 200, Height = 120, Content = thumbnail };
        try
        {
            window.Show();
            Assert.Single(thumbnail.GetVisualDescendants().OfType<Image>()).Source = source;
            Border mask = Assert.Single(Assert.IsType<Grid>(thumbnail.Child).Children.OfType<Border>(), border => border.ClipToBounds);
            SKColor[]? hundredPixels = null;
            foreach ((int percent, int microRadius) in new[] { (100, 2), (0, 0), (150, 3) })
            {
                foreach ((object key, object? value) in Published(percent)) window.Resources[key] = value;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(new CornerRadius(microRadius), thumbnail.CornerRadius);
                Assert.Equal(new CornerRadius(microRadius), mask.CornerRadius);
                using var render = new RenderTargetBitmap(new PixelSize(32, 32));
                render.Render(thumbnail);
                using var renderedPng = new MemoryStream();
                render.Save(renderedPng, PngBitmapEncoderOptions.Default);
                renderedPng.Position = 0;
                using SKBitmap actual = SKBitmap.Decode(renderedPng);
                if (microRadius == 0)
                    Assert.Equal(SKColors.Red, actual.GetPixel(0, 0));
                else
                    Assert.True(actual.GetPixel(0, 0).Alpha < 250, $"The image corner was not clipped at {percent}%.");
                Assert.Equal(SKColors.Red, actual.GetPixel(microRadius + 1, 0));
                Assert.Equal(SKColors.Red, actual.GetPixel(0, microRadius + 1));
                if (percent == 100) hundredPixels = actual.Pixels;
                else if (percent == 150) Assert.False(hundredPixels!.AsSpan().SequenceEqual(actual.Pixels));
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void WorkspaceStylesBindEveryRadiusToARoleExceptNamedCircles()
    {
        string styles = File.ReadAllText(Path.Combine(Root(), "Desktop", "WorkspaceStyles.axaml"));
        // Static bindings freeze the radius at startup; only the constant 0 roles (Outer, Band) may stay static.
        Assert.DoesNotMatch(@"Workspace\.Radius\.", styles);
        foreach (Match m in Regex.Matches(styles, @"\{StaticResource Workspace\.Shape\.Radius\.(?<k>\w+)\}"))
            Assert.Contains(m.Groups["k"].Value, new[] { "Outer", "Band" });
        // Numeric setters: only 0 (square); circular buttons use Workspace.Shape.Radius.Pill.
        string[] literals = Regex.Matches(styles, @"Property=""CornerRadius""\s+Value=""(?<v>[0-9][^""]*)""")
            .Select(m => m.Groups["v"].Value).Where(v => v != "0").ToArray();
        Assert.Empty(literals);
    }

    [Fact]
    public void CodeBuiltControlsHaveNoLiteralRadiusOutsideCircles()
    {
        var offenders = new List<string>();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(Root(), "Desktop"), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            string source = File.ReadAllText(path);
            foreach (Match m in Regex.Matches(source, @"new\s+CornerRadius\s*\(\s*(?:[0-9.]+[dDfF]?\s*,?\s*)+\)|\bCornerRadius\s*=\s*new\s*\(\s*(?:[0-9.]+[dDfF]?\s*,?\s*)+\)"))
                if (Regex.IsMatch(m.Value, @"[1-9]")) offenders.Add(Path.GetFileName(path) + ": " + m.Value);
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void LintRuleFlagsLiteralRadiiButNotZeroOrComputedGeometry()
    {
        IReadOnlyList<DesignViolation> found = DesignLintScanner.ScanFile("Desktop/Views/X.axaml.cs",
            "var a = new CornerRadius(4); var b = new CornerRadius(0); var c = new CornerRadius(size / 2); var d = new CornerRadius(4, 4, 0, 0); Border e = new() { CornerRadius = new(3) };");
        Assert.Equal(new[] { "CornerRadius(4)", "CornerRadius(4, 4, 0, 0)", "CornerRadius(3)" },
            found.Where(v => v.Rule == DesignRules.RadiusLiteral).Select(v => v.Snippet).ToArray());
        IReadOnlyList<DesignViolation> xaml = DesignLintScanner.ScanFile("Desktop/Views/X.axaml",
            """
            <StackPanel xmlns="https://github.com/avaloniaui">
                <Border CornerRadius="6" />
                <Border CornerRadius="0" />
                <Border CornerRadius="{DynamicResource Workspace.Shape.Radius.Card}" />
            </StackPanel>
            """);
        Assert.Equal("CornerRadius=\"6\"", Assert.Single(xaml, v => v.Rule == DesignRules.RadiusLiteral).Snippet);
    }
}
