using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-24: the elevation profile (Flat / Subtle / Standard) moves every own-surface popup shadow key live, and the D6 guard pins where a
// shadow may exist at all. Parsed sources and plain resource dictionaries; no Avalonia application.
[Collection("Avalonia global state")]
public sealed partial class ElevationProfileTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static ThemeRuntimeHost NewHost(ResourceDictionary resources) =>
        new(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));

    private static BoxShadows Shadow(ResourceDictionary resources, string key, ThemeVariant variant)
    {
        var both = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        var dictionary = Assert.IsType<ResourceDictionary>(both.ThemeDictionaries[variant]);
        return Assert.IsType<BoxShadows>(dictionary[key]);
    }

    [Theory]
    [InlineData(ElevationProfile.Flat)]
    [InlineData(ElevationProfile.Subtle)]
    [InlineData(ElevationProfile.Standard)]
    public void EveryPopupShadowKeyFollowsTheProfileInBothVariants(ElevationProfile profile)
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty,
            new PersonalDesignOverrides(ElevationProfile: profile), SystemDesignSignals.None, out _));

        foreach (var (theme, variant) in new[] { (ThemeTokenTheme.Dark, ThemeVariant.Dark), (ThemeTokenTheme.Light, ThemeVariant.Light) })
        {
            ResolvedDesignTokens tokens = host.CurrentTokens(theme)!;
            Assert.Equal(profile, tokens.Elevation.Profile);
            BoxShadows expected = tokens.Elevation.E4ShadowSpec.Resolve(profile);
            Assert.Equal(expected, tokens.Elevation.E4Shadow);
            Assert.Equal(profile == ElevationProfile.Flat, expected.Count == 0);
            foreach (string key in ThemePalette.ShadowKeys)
                Assert.Equal(expected, Shadow(resources, key, variant));
            Assert.Equal(expected, Shadow(resources, DesignTokenKeys.ElevationE4Shadow, variant));
        }
    }

    [Fact]
    public void ProfilesDifferAndSubtleIsLighterThanStandard()
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);
        var seen = new Dictionary<ElevationProfile, BoxShadows>();
        foreach (ElevationProfile profile in Enum.GetValues<ElevationProfile>())
        {
            Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty,
                new PersonalDesignOverrides(ElevationProfile: profile), SystemDesignSignals.None, out _));
            seen[profile] = Shadow(resources, "Workspace.Shadow.Overlay", ThemeVariant.Dark);
        }
        Assert.Equal(0, seen[ElevationProfile.Flat].Count);
        Assert.Equal(1, seen[ElevationProfile.Subtle].Count);
        Assert.Equal(1, seen[ElevationProfile.Standard].Count);
        Assert.NotEqual(seen[ElevationProfile.Subtle], seen[ElevationProfile.Standard]);
        Assert.True(seen[ElevationProfile.Subtle][0].Blur < seen[ElevationProfile.Standard][0].Blur);
        Assert.Equal(BoxShadows.Parse("0 8 24 0 #66000000"), seen[ElevationProfile.Standard]);
    }

    [Fact]
    public void ChangingOnlyTheProfileRepublishesTheShadowsAndHighContrastForcesFlat()
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty, SystemDesignSignals.None, out _));
        var standard = Assert.Single(resources.MergedDictionaries);
        Assert.Equal(1, Shadow(resources, "MenuFlyoutBorderBoxShadow", ThemeVariant.Dark).Count);

        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty,
            new PersonalDesignOverrides(ElevationProfile: ElevationProfile.Flat), SystemDesignSignals.None, out _));
        Assert.NotSame(standard, Assert.Single(resources.MergedDictionaries));
        Assert.Equal(0, Shadow(resources, "MenuFlyoutBorderBoxShadow", ThemeVariant.Dark).Count);

        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
            new SystemDesignSignals(HighContrast: true), out _));
        foreach (string key in ThemePalette.ShadowKeys)
            Assert.Equal(0, Shadow(resources, key, ThemeVariant.Light).Count);
    }

    [Fact]
    public void ThePublishedPaletteKeepsItsBuiltInShadowValuesUntilTheTokensAreWritten()
    {
        // ToDictionary alone stays the palette's own base value; only the host that owns the profile rewrites the popup keys.
        ResourceDictionary plain = ThemeRuntimeHost.ToDictionary(ThemePalette.Build(ThemePaletteTests.Base(ThemeTokenTheme.Dark)));
        Assert.All(ThemePalette.ShadowKeys, key => Assert.Equal(BoxShadows.Parse("0 8 24 0 #66000000"), Assert.IsType<BoxShadows>(plain[key])));
    }

    // ---- D6 guard: shadows only on own surfaces (menus, popups, tooltips, toasts, dialogs), never on cards, rows, thumbnails or in-window overlays.

    private static readonly string[] PopupSurfaceFiles =
    {
        "Desktop/MenuItemTemplate.axaml",
        "Desktop/Theming/Controls/ComboBox.axaml",
    };

    private static IEnumerable<string> AxamlFiles() =>
        Directory.EnumerateFiles(Root("Desktop"), "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string Relative(string path) => Path.GetRelativePath(Root("."), path).Replace('\\', '/');

    [Fact]
    public void BoxShadowIsSetOnlyOnPopupSurfacesAndAlwaysFromTheE4Token()
    {
        var uses = new List<(string File, string Element, string Value)>();
        foreach (string path in AxamlFiles())
        {
            foreach (XElement element in XDocument.Load(path).Descendants())
            {
                if ((string?)element.Attribute("BoxShadow") is { } direct)
                    uses.Add((Relative(path), element.Name.LocalName, direct));
                if (element.Name.LocalName == "Setter" && (string?)element.Attribute("Property") is "BoxShadow" or "BoxShadows")
                    uses.Add((Relative(path), "Setter", (string?)element.Attribute("Value") ?? element.Value));
            }
        }
        Assert.NotEmpty(uses);
        foreach (var (file, element, value) in uses)
        {
            Assert.True(PopupSurfaceFiles.Contains(file), $"{file}: a <{element}> sets BoxShadow outside the popup surfaces (D6: no shadow on cards, rows, thumbnails or in-window overlays).");
            Assert.Equal("{DynamicResource Workspace.Elevation.E4.Shadow}", value);
        }
    }

    [Fact]
    public void ShadowResourcesExistOnlyAsThePopupKeysAndTheE4E5Tokens()
    {
        HashSet<string> allowed = ThemePalette.ShadowKeys.Concat(new[] { DesignTokenKeys.ElevationE4Shadow, DesignTokenKeys.ElevationE5Shadow })
            .ToHashSet(StringComparer.Ordinal);
        foreach (string path in AxamlFiles())
            foreach (XElement shadow in XDocument.Load(path).Descendants(A + "BoxShadows"))
            {
                string? key = (string?)shadow.Attribute(X + "Key");
                if (key == null) continue;
                Assert.True(allowed.Contains(key), $"{Relative(path)}: shadow resource \"{key}\" is not an own-surface popup shadow.");
                Assert.DoesNotContain("focus", key, StringComparison.OrdinalIgnoreCase);
            }
    }

    [Fact]
    public void NoStyleDrawsAShadowOrGlowOnCardRowThumbnailOrInWindowOverlay()
    {
        foreach (string path in AxamlFiles())
            foreach (XElement style in XDocument.Load(path).Descendants(A + "Style"))
            {
                string selector = (string?)style.Attribute("Selector") ?? "";
                bool shadowed = style.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") is "BoxShadow" or "BoxShadows" or "Effect");
                if (!shadowed) continue;
                Assert.False(Regex.IsMatch(selector, "workspace-card|workspace-overlay|tile|thumb|poster|ListBoxItem|DataGridRow|DataGridCell|:focus"),
                    $"{Relative(path)}: \"{selector}\" draws a shadow, glow or effect (D6: the focus ring is a state decoration, never a glow).");
            }
    }

    [Fact]
    public void CodeNeverAssignsAShadowToABuiltControl()
    {
        var assignment = AssignmentOfShadow();
        foreach (string path in Directory.EnumerateFiles(Root("Desktop"), "*.cs", SearchOption.AllDirectories)
                     .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
            Assert.False(assignment.IsMatch(File.ReadAllText(path)), $"{Relative(path)}: code assigns BoxShadow to a control (D6).");
    }

    [GeneratedRegex(@"\bBoxShadow\s*=[^=]|\bEffect\s*=\s*new\s+(Drop|Blur)")]
    private static partial Regex AssignmentOfShadow();

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
