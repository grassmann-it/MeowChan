using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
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
            foreach (string key in ThemePalette.PopupShadowKeys)
                Assert.Equal(expected, Shadow(resources, key, variant));
            Assert.Equal(expected, Shadow(resources, DesignTokenKeys.ElevationE4Shadow, variant));
            Assert.Equal(tokens.Elevation.E5Shadow, Shadow(resources, WorkspaceTokens.ShadowDialog, variant));
            if (profile == ElevationProfile.Flat)
            {
                foreach (string key in ThemePalette.ShadowKeys)
                    Assert.Equal(0, Shadow(resources, key, variant).Count);
            }
            else
            {
                BoxShadows dock = Shadow(resources, WorkspaceTokens.ShadowDock, variant);
                BoxShadows dialog = Shadow(resources, WorkspaceTokens.ShadowDialog, variant);
                BoxShadows focusGlow = Shadow(resources, WorkspaceTokens.ShadowFocusGlow, variant);
                BoxShadows hoverGlow = Shadow(resources, WorkspaceTokens.ShadowHoverGlow, variant);
                Assert.True(dock.Count > 0 && dialog.Count > 0 && focusGlow.Count > 0 && hoverGlow.Count > 0);
                Assert.True(dock[0].Blur < expected[0].Blur && expected[0].Blur < dialog[0].Blur);
            }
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
        Assert.All(ThemePalette.PopupShadowKeys, key => Assert.Equal(BoxShadows.Parse("0 8 24 0 #66000000"), Assert.IsType<BoxShadows>(plain[key])));
        Assert.Equal(BoxShadows.Parse("0 2 8 0 #4D000000"), Assert.IsType<BoxShadows>(plain[WorkspaceTokens.ShadowDock]));
        Assert.Equal(BoxShadows.Parse("0 16 48 0 #73000000"), Assert.IsType<BoxShadows>(plain[WorkspaceTokens.ShadowDialog]));
        Assert.Equal(BoxShadows.Parse("0 0 6 2 #4D82B3FF"), Assert.IsType<BoxShadows>(plain[WorkspaceTokens.ShadowFocusGlow]));
        Assert.Equal(BoxShadows.Parse("0 0 4 1 #3382B3FF"), Assert.IsType<BoxShadows>(plain[WorkspaceTokens.ShadowHoverGlow]));
    }

    // ---- D6 guard: shadows only on own surfaces (menus, popups, tooltips, toasts, dialogs), never on cards, rows, thumbnails or in-window overlays.

    private const string PopupShadow = "{DynamicResource Workspace.Elevation.E4.Shadow}";
    private const string ChoicePopupFrame = "Workspace.ChoicePopupFrame";

    private static IEnumerable<string> AxamlFiles() =>
        Directory.EnumerateFiles(Root("Desktop"), "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string Relative(string path) => Path.GetRelativePath(Root("."), path).Replace('\\', '/');

    [Fact]
    public void BoxShadowIsSetOnlyOnPopupSurfacesAndAlwaysFromTheE4Token()
    {
        int count = 0;
        foreach (string path in AxamlFiles())
        {
            XDocument document = XDocument.Load(path);
            var uses = ShadowAssignments(document).ToArray();
            count += uses.Length;
            Assert.All(uses, use => Assert.True(IsPopupShadow(use),
                $"{Relative(path)}: <{use.Target.Name.LocalName}> draws a shadow outside the popup surface or without the live E4 token."));
            Assert.All(document.Descendants().Where(element => (string?)element.Attribute("Theme") is
                "{StaticResource Workspace.ChoicePopupFrame}" or "{DynamicResource Workspace.ChoicePopupFrame}"), frame =>
                Assert.True(IsPopupBorder(frame), $"{Relative(path)}: the choice frame is only for popups."));
        }
        Assert.True(count > 0);
    }

    private static IEnumerable<(XElement Target, string Value)> ShadowAssignments(XDocument document)
    {
        foreach (XElement element in document.Descendants())
        {
            foreach (XAttribute attribute in element.Attributes().Where(a => ShadowProperty(a.Name.LocalName)))
                yield return (element, attribute.Value);
            if (element.Name.LocalName == "Setter" && ShadowProperty((string?)element.Attribute("Property") ?? ""))
                yield return (element, (string?)element.Attribute("Value") ?? element.Value);
            if (element.Name.LocalName.Contains('.') && ShadowProperty(element.Name.LocalName))
                yield return (element.Parent!, element.Value);
        }
    }

    private static bool ShadowProperty(string name) =>
        name[(name.LastIndexOf('.') + 1)..] is "BoxShadow" or "BoxShadows";

    private static bool IsPopupShadow((XElement Target, string Value) use) =>
        use.Value.Trim() == PopupShadow
        && (IsPopupBorder(use.Target) || (use.Target.Name == A + "Setter"
            && use.Target.Parent?.Name == A + "ControlTheme"
            && (string?)use.Target.Parent.Attribute(X + "Key") == ChoicePopupFrame
            && (string?)use.Target.Parent.Attribute("TargetType") == "Border"));

    private static bool IsPopupBorder(XElement border) =>
        border.Name == A + "Border"
        && (border.Parent?.Name == A + "Popup"
            || (border.Parent?.Name == A + "Popup.Child" && border.Parent.Parent?.Name == A + "Popup")
            || (border.Parent?.Name == A + "ControlTemplate" && (string?)border.Parent.Attribute("TargetType") == "FlyoutPresenter"));

    [Fact]
    public void TheClosedComboBoxFrameCannotBorrowThePopupShadow()
    {
        XDocument template = XDocument.Load(Root("Desktop/Theming/Controls/ComboBox.axaml"));
        XElement closedFrame = Assert.Single(template.Descendants(A + "Border"), border => (string?)border.Attribute("Name") == "Background");
        closedFrame.SetAttributeValue("BoxShadow", PopupShadow);
        Assert.Same(closedFrame, Assert.Single(ShadowAssignments(template), use => !IsPopupShadow(use)).Target);
    }

    [Theory]
    [InlineData("<Border Name='ReaderNavigationOverlay' BoxShadow='{DynamicResource Workspace.Elevation.E4.Shadow}' />")]
    [InlineData("<Border Name='ReaderNavigationOverlay'><Border.BoxShadow>0 8 24 0 #66000000</Border.BoxShadow></Border>")]
    [InlineData("<Style Selector='Border.reader-cross'><Setter Property='BoxShadow' Value='{DynamicResource Workspace.Elevation.E4.Shadow}' /></Style>")]
    public void InWindowOverlaysCannotDrawShadowsEvenInsideThePopupTemplateFile(string markup)
    {
        XDocument template = XDocument.Load(Root("Desktop/Theming/Controls/ComboBox.axaml"));
        XElement injected = XElement.Parse(markup);
        template.Root!.Add(injected);
        Assert.Single(ShadowAssignments(template), use => !IsPopupShadow(use));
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
