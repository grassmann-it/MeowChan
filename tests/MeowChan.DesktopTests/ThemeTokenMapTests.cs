using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// Static XML/data contracts only. No Avalonia app, brush construction, decoder or profile access.
public sealed class ThemeTokenMapTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void EveryExplicitResourceHasExactlyOneClassification(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        Dictionary<string, XElement> resources = Resources(theme);
        string[] classified = ThemeTokens.Seeds.Concat(map.Mirrors.Keys).Concat(map.Variations.Keys)
            .Append(ThemeTokens.ShadowSeed).Concat(ThemeTokens.ShadowMirrors.Keys)
            .Concat(ThemeTokens.ElevationShadowKeys).Concat(ThemeTokens.AccentGlowShadowKeys).ToArray();

        // Exact inventory in BOTH directions: unknown/new keys, deleted keys, stale mappings,
        // overlapping classes and Light-only keys accidentally applied to Dark all fail.
        Assert.Equal(classified.Length, classified.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(resources.Keys.Order(StringComparer.Ordinal), classified.Order(StringComparer.Ordinal));
        foreach (var (key, resource) in resources)
        {
            ThemeTokenClassification kind = map.Classify(key);
            Assert.NotEqual(ThemeTokenClassification.Unknown, kind);
            if (resource.Name == A + "StaticResourceExtension")
            {
                Assert.Equal(ThemeTokenClassification.Mirror, kind);
                Assert.Equal(map.Mirrors[key], (string?)resource.Attribute("ResourceKey"));
            }
            Assert.Equal(A + (kind == ThemeTokenClassification.Shadow ? "BoxShadows" : "SolidColorBrush"), Resolve(resources, key).Name);
            if (kind != ThemeTokenClassification.Shadow)
                Assert.Matches(@"^#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", Value(resources, key));
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void EveryMirrorHasItsSemanticSeedColourInItsOwnTheme(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        Dictionary<string, XElement> resources = Resources(theme);
        foreach (var (mirror, seed) in map.Mirrors)
        {
            Assert.Contains(seed, (IReadOnlySet<string>)ThemeTokens.Seeds);
            Assert.Equal(ThemeTokenClassification.Mirror, map.Classify(mirror));
            Assert.True(Value(resources, seed) == Value(resources, mirror),
                $"{theme}: {mirror} ({Value(resources, mirror)}) must mirror {seed} ({Value(resources, seed)}).");
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void WorkspaceColourRolesStayIndependentEvenWhenTheirValuesCoincide(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        Dictionary<string, XElement> resources = Resources(theme);
        var workspaceColours = resources.Where(pair => pair.Value.Name == A + "SolidColorBrush" &&
            pair.Key.StartsWith("Workspace.", StringComparison.Ordinal)).Select(pair => pair.Key);
        var expectedColours = ThemeTokens.Seeds.Concat(
        [
            "Workspace.AccentButtonBackground", "Workspace.AccentButtonBorder", "Workspace.AccentButtonForeground",
            "Workspace.AccentButtonHoverBackground", "Workspace.AccentButtonPressedBackground",
            "Workspace.CaptionCloseBackground", "Workspace.ChipFill", "Workspace.ChipForeground",
            "Workspace.ChipHoverFill", "Workspace.ChipMutedForeground", "Workspace.ChipSelectedFill",
            "Workspace.Divider", "Workspace.DividerStrong", "Workspace.Elevated",
            "Workspace.EmptyStateIcon", "Workspace.EmptyStateText", "Workspace.FocusRing",
            "Workspace.LoadingPlaceholder", "Workspace.LoadingShimmerHighlight", "Workspace.MediaBarScrim",
            "Workspace.MediaOverlayBorder", "Workspace.MediaOverlayScrim", "Workspace.MediaOverlayScrimHover",
            "Workspace.MediaOverlayScrimPressed", "Workspace.OnCaptionClose", "Workspace.OnMediaOverlayScrim",
            "Workspace.OverlayScrim", "Workspace.QuietChipFill", "Workspace.QuietChipHoverFill",
            "Workspace.SegmentPressed", "Workspace.SelectionBorder",
            "Workspace.SelectionForeground", "Workspace.SelectionSurface",
            "Workspace.Stats.Baseline", "Workspace.Stats.Error", "Workspace.Stats.Guide",
            "Workspace.Stats.Network", "Workspace.Stats.NetworkSurface", "Workspace.Stats.Success", "Workspace.Stats.Warning",
            "Workspace.Status.Error.Background", "Workspace.Status.Error.Border", "Workspace.Status.Error.Foreground",
            "Workspace.Status.Neutral.Background", "Workspace.Status.Neutral.Border", "Workspace.Status.Neutral.Foreground",
            "Workspace.Status.Paused.Background", "Workspace.Status.Paused.Border", "Workspace.Status.Paused.Foreground",
            "Workspace.Status.Success.Background", "Workspace.Status.Success.Border", "Workspace.Status.Success.Foreground",
            "Workspace.Status.Watching.Background", "Workspace.Status.Watching.Border", "Workspace.Status.Watching.Foreground",
            "Workspace.SubtleText",
            "Workspace.TagCategory.Artist.ChipBackground", "Workspace.TagCategory.Artist.ChipBorder", "Workspace.TagCategory.Artist.ChipForeground",
            "Workspace.TagCategory.Character.ChipBackground", "Workspace.TagCategory.Character.ChipBorder", "Workspace.TagCategory.Character.ChipForeground",
            "Workspace.TagCategory.Copyright.ChipBackground", "Workspace.TagCategory.Copyright.ChipBorder", "Workspace.TagCategory.Copyright.ChipForeground",
            "Workspace.TagCategory.General.ChipBackground", "Workspace.TagCategory.General.ChipBorder", "Workspace.TagCategory.General.ChipForeground",
            "Workspace.TagCategory.Meta.ChipBackground", "Workspace.TagCategory.Meta.ChipBorder", "Workspace.TagCategory.Meta.ChipForeground",
            "Workspace.TextSelectionBackground", "Workspace.TextSelectionForeground",
            "Workspace.ToolbarToggleForeground", "Workspace.ToolbarToggleSurface",
        ]);
        Assert.Equal(expectedColours.Order(StringComparer.Ordinal), workspaceColours.Order(StringComparer.Ordinal));
        Assert.Equal("Workspace.Raised", ThemeTokens.ForTheme(theme).Mirrors["Workspace.Elevated"]);
        Assert.Equal(ThemeTokenClassification.Variation, ThemeTokens.ForTheme(theme).Classify("Workspace.ToolbarToggleSurface"));
        foreach (string seed in ThemeTokens.Seeds)
            Assert.Equal(ThemeTokenClassification.Seed, ThemeTokens.ForTheme(theme).Classify(seed));

        // Equal-colour seeds are not interchangeable semantic identities.
        Assert.Contains("Workspace.Panel", (IReadOnlySet<string>)ThemeTokens.Seeds);
        Assert.Contains("Workspace.Overlay", (IReadOnlySet<string>)ThemeTokens.Seeds);
        Assert.Contains("Workspace.Accent", (IReadOnlySet<string>)ThemeTokens.Seeds);
        Assert.Contains("Workspace.Progress", (IReadOnlySet<string>)ThemeTokens.Seeds);
        Assert.Contains("Workspace.AccentHoverText", (IReadOnlySet<string>)ThemeTokens.Seeds);
        Assert.Contains("Workspace.AccentHover", (IReadOnlySet<string>)ThemeTokens.Seeds);
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void AmbiguousEqualColoursUseTheDocumentedRoleNotAnArbitrarySeed(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        var mirrors = ThemeTokens.ForTheme(theme).Mirrors;
        foreach (string key in new[] { "MenuFlyoutBackground", "ComboBoxPopupBackground", "AutoCompleteBoxPopupBackground",
                     "PopConfirmBackground", "NotificationCardBackground", "FlyoutBackground", "ToolTipBackground" })
            Assert.Equal("Workspace.Overlay", mirrors[key]);
        Assert.Equal(ThemeTokenVariation.ChipFill, ThemeTokens.ForTheme(theme).Variations["ClosableTagBackground"]);
        Assert.Equal("Workspace.ChipBorder", mirrors["ClosableTagBorder"]);
        Assert.Equal("Workspace.AccentSurface", mirrors["Workspace.SelectionSurface"]);
        Assert.Equal(mirrors["Workspace.SelectionSurface"], mirrors["DataGridRowSelectedBackground"]);
        Assert.Equal("Workspace.ControlBorder", mirrors["TextBoxDefaultBorderBrush"]);
        Assert.Equal("Workspace.OnAccent", mirrors["ButtonSolidForeground"]);
        // These Semi fills are Accent, not the separately styled Workspace progress colour.
        Assert.Equal("Workspace.Accent", mirrors["ProgressBarIndicatorBrush"]);
        Assert.Equal("Workspace.Accent", mirrors["ProgressBarPrimaryForeground"]);
        if (theme == ThemeTokenTheme.Light)
        {
            Assert.Equal("Workspace.AccentHoverText", mirrors["HyperlinkButtonPointeroverForeground"]);
            Assert.Equal("Workspace.ProgressTrack", mirrors["SliderTrackBackground"]);
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void NonMirrorStatesAreAnExactReviewedInventoryWithPinnedValues(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        var expected = new Dictionary<string, (ThemeTokenVariation Kind, string Dark, string Light)>(StringComparer.Ordinal);
        Add(ThemeTokenVariation.DisabledOutline, "#53535E", "#948A7D",
            "ButtonDefaultDisabledBorderBrush", "ButtonSolidDisabledBorderBrush",
            "CheckBoxCheckedDisabledBackground", "CheckBoxCheckedDisabledBorderBrush", "CheckBoxCardCheckedDisabledBorderBrush",
            "RadioButtonCheckIconDisabledBackground", "RadioButtonCheckIconDisabledBorderBrush", "SliderThumbDisabledBorderBrush",
            "ToggleSwitchContainerCheckedDisabledBackground");
        Add(ThemeTokenVariation.PrimaryPressedAccent, "#688FCC", "#662F05",
            "ButtonSolidPrimaryPressedBackground", "ButtonSolidPrimaryPressedBorderBrush", "Workspace.AccentButtonPressedBackground");
        Add(ThemeTokenVariation.SegmentPressed, "#3E3E46", "#DAD6D0", "Workspace.SegmentPressed");
        Add(ThemeTokenVariation.ChipFill, "#313135", "#E1E0DC",
            "Workspace.ChipFill", "ClosableTagBackground", "Workspace.TagCategory.General.ChipBackground",
            "Workspace.Status.Neutral.Background", "Workspace.LoadingPlaceholder");
        Add(ThemeTokenVariation.ChipHoverFill, "#3C3C40", "#D3D1CD", "Workspace.ChipHoverFill");
        Add(ThemeTokenVariation.QuietChipFill, "#535358", "#C0BEBB", "Workspace.QuietChipFill");
        Add(ThemeTokenVariation.QuietChipHoverFill, "#5F5F65", "#BCBAB7", "Workspace.QuietChipHoverFill");
        Add(ThemeTokenVariation.TagChipArtistBackground, "#3D3033", "#F5EAEA", "Workspace.TagCategory.Artist.ChipBackground");
        Add(ThemeTokenVariation.TagChipCopyrightBackground, "#383241", "#F0EBF6", "Workspace.TagCategory.Copyright.ChipBackground");
        Add(ThemeTokenVariation.TagChipCharacterBackground, "#303A36", "#E9EFEB", "Workspace.TagCategory.Character.ChipBackground");
        Add(ThemeTokenVariation.TagChipMetaBackground, "#3D3730", "#F2EEE6", "Workspace.TagCategory.Meta.ChipBackground");
        Add(ThemeTokenVariation.LoadingShimmerHighlight, "#3C3C40", "#FFFFFF", "Workspace.LoadingShimmerHighlight");
        Add(ThemeTokenVariation.MediaOverlayScrim, "#D616181D", "#DE181A1F", "Workspace.MediaOverlayScrim");
        Add(ThemeTokenVariation.MediaOverlayScrimHover, "#EB22252D", "#F0181A1F", "Workspace.MediaOverlayScrimHover");
        Add(ThemeTokenVariation.MediaOverlayScrimPressed, "#F22C303A", "#F5262A33", "Workspace.MediaOverlayScrimPressed");
        Add(ThemeTokenVariation.OnMediaOverlayScrim, "#FFFFFF", "#FFFFFF", "Workspace.OnMediaOverlayScrim");
        Add(ThemeTokenVariation.MediaOverlayBorder, "#A6ECECEE", "#A6FFFFFF", "Workspace.MediaOverlayBorder");
        Add(ThemeTokenVariation.PressedAccent, "#82B3FF", "#662F05",
            "CheckBoxCheckedPressedBackground", "CheckBoxCheckedPressedBorderBrush",
            "RadioButtonCheckIconPressedBackground", "RadioButtonCheckIconPressedBorderBrush", "SliderThumbPressedBorderBrush",
            "ToggleSwitchContainerCheckedPressedBackground");
        Add(ThemeTokenVariation.PressedAccentBorder, "#A2C7FF", "#662F05",
            "CheckBoxPressedBorderBrush", "CheckBoxCardCheckedPressedBorderBrush",
            "RadioButtonUncheckIconPressedBorderBrush", "RadioButtonCardCheckPressedBorderBrush");
        Add(ThemeTokenVariation.PressedAccentText, "#A2C7FF", "#662F05", "BreadcrumbItemPressedForeground");
        Add(ThemeTokenVariation.ToolbarToggleSurface, "#2D3549", "#7D7367", "Workspace.ToolbarToggleSurface");
        Add(ThemeTokenVariation.ToolbarToggleForeground, "#FFFFFF", "#FFFFFF", "Workspace.ToolbarToggleForeground");
        Add(ThemeTokenVariation.CaptionCloseBackground, "#C42B1C", "#C42B1C", "Workspace.CaptionCloseBackground");
        Add(ThemeTokenVariation.OnCaptionClose, "#FFFFFF", "#FFFFFF", "Workspace.OnCaptionClose");
        Add(ThemeTokenVariation.MediaBarScrim, "#E6222024", "#E6FFFFFF", "Workspace.MediaBarScrim");
        Add(ThemeTokenVariation.AccentPreview, "#6682B3FF", "#66803B06",
            "GridSplitterPreviewBackground", "DataGridDropLocationIndicatorBackground");
        if (theme == ThemeTokenTheme.Light)
        {
            Add(ThemeTokenVariation.PressedAccentText, "", "#662F05", "HyperlinkButtonPressedForeground");
            Add(ThemeTokenVariation.ScrollBarHover, "", "#575148", "ScrollBarThumbPointeroverForeground");
        }

        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        Dictionary<string, XElement> resources = Resources(theme);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), map.Variations.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, state) in expected)
        {
            Assert.Equal(ThemeTokenClassification.Variation, map.Classify(key));
            Assert.Equal(state.Kind, map.Variations[key]);
            Assert.Equal(theme == ThemeTokenTheme.Dark ? state.Dark : state.Light, Value(resources, key));
            Assert.False(map.Mirrors.ContainsKey(key), $"{theme}: {key} is not an exact semantic seed alias.");
        }

        void Add(ThemeTokenVariation kind, string dark, string light, params string[] keys)
        {
            foreach (string key in keys) expected.Add(key, (kind, dark, light));
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void HighContrastQuietChipLabelsStayReadableAtRestAndOnHover(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        ThemePalette palette = WorkspaceThemePresets.BuildHighContrast(ThemePaletteTests.Base(theme));
        XDocument styles = WorkspaceStyles();
        const string chip = "controls|ChipOutline.chip-source.chip-quiet";

        Check(chip, "Workspace.ChipFill");
        Check("Button.chip-source-button:pointerover " + chip, "Workspace.ChipHoverFill");

        void Check(string selector, string fill)
        {
            XElement style = Assert.Single(styles.Descendants(A + "Style"),
                element => (string?)element.Attribute("Selector") == ":is(TopLevel).high-contrast " + selector);
            XElement background = Assert.Single(style.Elements(A + "Setter"),
                setter => (string?)setter.Attribute("Property") == "Background");
            Assert.Equal("{DynamicResource " + fill + "}", (string?)background.Attribute("Value"));
            string text = ThemePalette.Hex(palette.Colors["Workspace.Text"]);
            string surface = ThemePalette.Hex(palette.Colors[fill]);
            double ratio = ContrastRules.Contrast(text, surface);
            Assert.True(ratio >= 7, $"High-contrast {theme} chip text {text} on {fill} ({surface}) has a contrast ratio of {ratio:F2}.");
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void DragPreviewsAreTranslucentAccentNotOpaqueMirrors(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        Dictionary<string, XElement> resources = Resources(theme);
        foreach (string key in new[] { "GridSplitterPreviewBackground", "DataGridDropLocationIndicatorBackground" })
        {
            Assert.Equal(ThemeTokenVariation.AccentPreview, ThemeTokens.ForTheme(theme).Variations[key]);
            Assert.Equal("#66" + Value(resources, "Workspace.Accent")[1..], Value(resources, key));
        }
    }

    [Fact]
    public void LightOnlyOverridesAreNotInventedForDark()
    {
        string[] lightOnly =
        {
            "TextBoxPlaceholderForeground",
            "ComboBoxSelectorPlaceHolderForeground", "CheckBoxDisabledForeground", "RadioButtonDisabledForeground",
            "ExpanderHeaderDisabledForeground", "TextBoxDisabledForeground", "ExpanderIconForeground",
            "ExpanderContentForeground", "ExpanderHeaderForeground", "ExpanderSeparatorBorderBrush",
            "MenuItemSeparatorBackground", "CommandBarSeparatorBackground", "DateTimePickerSeparatorBackground",
            "SliderTrackBackground", "SliderTickForeground", "HyperlinkButtonForeground",
            "HyperlinkButtonPointeroverForeground", "HyperlinkButtonPressedForeground"
        };
        Assert.Equal(lightOnly.Order(StringComparer.Ordinal),
            Resources(ThemeTokenTheme.Light).Keys.Except(Resources(ThemeTokenTheme.Dark).Keys).Order(StringComparer.Ordinal));
        foreach (string key in lightOnly)
        {
            Assert.Equal(ThemeTokenClassification.Unknown, ThemeTokens.ForTheme(ThemeTokenTheme.Dark).Classify(key));
            Assert.NotEqual(ThemeTokenClassification.Unknown, ThemeTokens.ForTheme(ThemeTokenTheme.Light).Classify(key));
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void ShadowsAreExplicitCompositeResourcesNotColourSeeds(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        Dictionary<string, XElement> resources = Resources(theme);
        Assert.Equal("Workspace.Shadow.Overlay", ThemeTokens.ShadowSeed);
        Assert.Equal(new[] { "AutoCompleteBoxPopupBoxShadow", "ComboBoxPopupBoxShadow", "FlyoutBorderBoxShadow",
                "MenuFlyoutBorderBoxShadow", "NotificationCardBoxShadows" },
            ThemeTokens.ShadowMirrors.Keys.Order(StringComparer.Ordinal));
        Assert.False(ThemeTokens.Seeds.Contains(ThemeTokens.ShadowSeed));
        Assert.Equal(theme == ThemeTokenTheme.Dark ? "0 8 24 0 #66000000" : "0 8 24 0 #26000000",
            Value(resources, ThemeTokens.ShadowSeed));
        foreach (var (mirror, seed) in ThemeTokens.ShadowMirrors)
        {
            Assert.Equal(ThemeTokens.ShadowSeed, seed);
            Assert.Equal(Value(resources, seed), Value(resources, mirror));
        }
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void ElevationAndFocusGlowShadowTokensAreClassifiedAndDefined(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        Dictionary<string, XElement> resources = Resources(theme);
        foreach (string key in ThemeTokens.ElevationShadowKeys.Concat(ThemeTokens.AccentGlowShadowKeys))
        {
            Assert.Equal(ThemeTokenClassification.Shadow, map.Classify(key));
            Assert.False(ThemeTokens.Seeds.Contains(key));
            Assert.True(resources.ContainsKey(key), $"{theme}: missing shadow token {key}");
        }
        Assert.Equal(Value(resources, ThemeTokens.ShadowSeed), Value(resources, "Workspace.Shadow.Popup"));
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void UnknownAndWrongCaseKeysCannotSilentlyBecomeSeedsOrMirrors(string themeName)
    {
        ThemeTokenTheme theme = Enum.Parse<ThemeTokenTheme>(themeName);
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        foreach (string key in new[] { "", "Workspace.NotASeed", "ButtonNotAState", "workspace.Accent", "Workspace.accent",
                     "buttonsolidforeground", "Workspace.Shadow.NotAShadow", "MenuFlyoutNotAShadow" })
        {
            Assert.Equal(ThemeTokenClassification.Unknown, map.Classify(key));
            Assert.False(map.Mirrors.ContainsKey(key));
            Assert.False(map.Variations.ContainsKey(key));
        }
    }

    [Fact]
    public void UnknownThemeIsNotSilentlyTreatedAsLight() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ThemeTokens.ForTheme((ThemeTokenTheme)42));

    internal static string Value(Dictionary<string, XElement> resources, string key) => Resolve(resources, key).Value.Trim();

    private static XElement Resolve(Dictionary<string, XElement> resources, string key)
    {
        XElement element = resources[key];
        return element.Name == A + "StaticResourceExtension"
            ? resources[(string)element.Attribute("ResourceKey")!]
            : element;
    }

    internal static Dictionary<string, XElement> Resources(ThemeTokenTheme theme, [CallerFilePath] string sourcePath = "")
    {
        XElement dictionary = Assert.Single(WorkspaceStyles(sourcePath).Descendants(A + "ResourceDictionary"),
            element => (string?)element.Attribute(X + "Key") == theme.ToString());
        return dictionary.Elements()
            .ToDictionary(element => (string)element.Attribute(X + "Key")!, StringComparer.Ordinal);
    }

    private static XDocument WorkspaceStyles([CallerFilePath] string sourcePath = "") =>
        XDocument.Load(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../../Desktop/WorkspaceStyles.axaml")));
}
