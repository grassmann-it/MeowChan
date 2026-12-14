using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

// TS-24 and FX-11: profile resources change live, and the source guards check which surfaces can consume each role.
[Collection("Avalonia global state")]
public sealed class ElevationProfileTests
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
    public void EveryPopupShadowKeyFollowsTheProfileInBothVariants(ElevationProfile profile) => BooruComponentDispatcher.Run(() =>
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
    });

    [Fact]
    public void ProfilesDifferAndSubtleIsLighterThanStandard() => BooruComponentDispatcher.Run(() =>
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
    });

    [Fact]
    public void ChangingOnlyTheProfileRepublishesTheShadowsAndHighContrastForcesFlat() => BooruComponentDispatcher.Run(() =>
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
    });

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

    private const string StylesFile = "Desktop/WorkspaceStyles.axaml";
    private const string PreviewFile = "Desktop/Controls/ThemeColorPreviewCard.Studio.cs";
    private const string PopupShadow = "{DynamicResource Workspace.Elevation.E4.Shadow}";
    private const string ChoicePopupFrame = "Workspace.ChoicePopupFrame";
    private const string ToastShadowKey = "NotificationCardBoxShadows";
    private const string EffectsScope = ":is(TopLevel)." + DesignEffectsPolicy.ActiveClass + " ";
    private const string ButtonTemplatePart = " /template/ ContentPresenter#PART_ContentPresenter";

    internal static readonly string[] PopupStyleSelectors =
    [
        "Border.panel-drag-symbol",
        "FlyoutPresenter.dock-layout-menu /template/ Border",
        "FlyoutPresenter.gallery-overflow /template/ Border",
        "FlyoutPresenter.admission-results /template/ Border",
        "FlyoutPresenter.reading-history /template/ Border",
        "FlyoutPresenter.quick-tag-popover /template/ Border",
        "FlyoutPresenter.quick-settings /template/ Border",
        "FlyoutPresenter.reader-thread-info /template/ Border",
        "FlyoutPresenter.theme-color-picker /template/ Border",
        "FlyoutPresenter.help-popover /template/ Border",
        "FlyoutPresenter.workspace-popover /template/ Border",
        "FlyoutPresenter.confirm-popover /template/ Border",
        "MenuFlyoutPresenter.dock-layout-menu /template/ Border",
        "Border.dock-media-flyout-frame",
        "ContextMenu.thread-status-menu /template/ Border",
    ];

    private static readonly Dictionary<string, string> EffectRoles = new(StringComparer.Ordinal)
    {
        ["Border.shell-bar"] = WorkspaceTokens.ShadowDock,
        ["Border.workspace-media-tools"] = WorkspaceTokens.ShadowDock,
        ["Border.workspace-elevation-dock"] = WorkspaceTokens.ShadowDock,
        ["Border.workspace-elevation-popup"] = WorkspaceTokens.ShadowPopup,
        ["Border.workspace-elevation-dialog"] = WorkspaceTokens.ShadowDialog,
        ["Border.workspace-focus-ring"] = WorkspaceTokens.ShadowFocusGlow,
        ["Button:not(.window-caption):not(.link):not(.video-activator):not(.tile-favorite):not(.gallery-overflow-item):not(.filmstrip-chevron):pointerover:not(:disabled)" + ButtonTemplatePart] = WorkspaceTokens.ShadowHoverGlow,
        ["ToggleButton:not(.tile-favorite):not(.gallery-overflow-item):pointerover:not(:disabled)" + ButtonTemplatePart] = WorkspaceTokens.ShadowHoverGlow,
    };

    private static readonly string[] ClearedTargets =
    [
        "ListBoxItem Button", "ListBoxItem ToggleButton", "DataGridRow Button", "DataGridRow ToggleButton",
        "Border.booru-tile Button", "Border.booru-tile ToggleButton", "controls|GalleryFilmstrip Button",
    ];

    private static IEnumerable<string> DesktopFiles(string pattern) =>
        Directory.EnumerateFiles(Root("Desktop"), pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string Relative(string path) => Path.GetRelativePath(Root("."), path).Replace('\\', '/');

    [Fact]
    public void AxamlShadowsUseTheLiveRoleForTheirOwnSurface()
    {
        int count = 0;
        foreach (string path in DesktopFiles("*.axaml"))
        {
            string file = Relative(path);
            XDocument document = XDocument.Load(path, LoadOptions.SetLineInfo);
            var uses = ShadowAssignments(document).ToArray();
            count += uses.Length;
            Assert.All(uses, use => Assert.True(IsAllowedShadow(file, use),
                $"{file}:{((System.Xml.IXmlLineInfo)use.Target).LineNumber}: <{use.Target.Name.LocalName}> uses {use.Property}='{use.Value}' outside its surface contract."));
            Assert.All(document.Descendants().Where(element => (string?)element.Attribute("Theme") is
                "{StaticResource Workspace.ChoicePopupFrame}" or "{DynamicResource Workspace.ChoicePopupFrame}"), frame =>
                Assert.True(IsPopupBorder(frame), $"{file}: the choice frame is only for popups."));
        }
        Assert.True(count > 0);
    }

    private sealed record ShadowUse(XElement Target, string Property, string Value);

    private static IEnumerable<ShadowUse> ShadowAssignments(XDocument document)
    {
        foreach (XElement element in document.Descendants())
        {
            foreach (XAttribute attribute in element.Attributes().Where(a => IsEffectProperty(a.Name.LocalName)))
                yield return new(element, PropertyName(attribute.Name.LocalName), attribute.Value.Trim());
            if (element.Name == A + "Setter" && (string?)element.Attribute("Property") is { } property && IsEffectProperty(property))
                yield return new(element, PropertyName(property), ((string?)element.Attribute("Value") ?? element.Value).Trim());
            if (element.Name.LocalName.Contains('.') && IsEffectProperty(element.Name.LocalName))
                yield return new(element.Parent!, PropertyName(element.Name.LocalName), element.Value.Trim());
        }
    }

    private static string PropertyName(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static bool IsEffectProperty(string name) => PropertyName(name) is "BoxShadow" or "BoxShadows" or "Effect";

    private static string DynamicShadow(string key) => "{DynamicResource " + key + "}";

    private static bool IsAllowedShadow(string file, ShadowUse use)
    {
        if (use.Property == "Effect") return false;
        if (IsShadowClear(use)) return true;
        if (use.Value == PopupShadow && (IsPopupBorder(use.Target) || IsChoicePopupFrame(use.Target))) return true;
        if (file != StylesFile) return false;

        if (use.Value == DynamicShadow(ToastShadowKey) && IsToastBorder(use.Target))
            return true;
        if (use.Value == DynamicShadow(WorkspaceTokens.ShadowPopup) && IsWorkspaceViewFrame(use.Target))
            return true;
        if (use.Target.Name != A + "Setter" || use.Target.Parent is not { } style
            || style.Name != A + "Style" || style.Parent != style.Document?.Root)
            return false;

        string selector = (string?)style.Attribute("Selector") ?? "";
        if (selector == "Border.workspace-modal-card")
            return use.Value == DynamicShadow(ThemeTokens.ShadowSeed);
        string[] targets = selector.Split(',', StringSplitOptions.TrimEntries);
        if (use.Value == DynamicShadow(WorkspaceTokens.ShadowPopup) && targets.All(PopupStyleSelectors.Contains))
            return true;

        // Inspect every branch of a comma-separated selector. A role needs the opt-in scope on each branch.
        return targets.All(target =>
            target.StartsWith(EffectsScope, StringComparison.Ordinal)
            && EffectRoles.TryGetValue(target[EffectsScope.Length..], out string? key)
            && use.Value == DynamicShadow(key));
    }

    private static bool IsShadowClear(ShadowUse use) =>
        use.Value.Equals("none", StringComparison.OrdinalIgnoreCase)
        || (use.Value.Length == 0 && use.Target.Name == A + "Setter"
            && use.Target.Element(A + "BoxShadows") is { HasElements: false });

    private static bool IsChoicePopupFrame(XElement setter) =>
        setter.Name == A + "Setter" && setter.Parent?.Name == A + "ControlTheme"
        && (string?)setter.Parent.Attribute(X + "Key") == ChoicePopupFrame
        && (string?)setter.Parent.Attribute("TargetType") == "Border";

    private static bool IsToastBorder(XElement border) =>
        border.Name == A + "Border" && border.Parent is { } template && template.Name == A + "ControlTemplate"
        && (string?)template.Attribute("TargetType") == "notifications:NotificationCard"
        && template.Parent is { } setter && setter.Name == A + "Setter" && (string?)setter.Attribute("Property") == "Template"
        && setter.Parent is { } theme && theme.Name == A + "ControlTheme"
        && (string?)theme.Attribute(X + "Key") == "Workspace.ToastCard" && (string?)theme.Attribute("TargetType") == "notifications:NotificationCard";

    private static bool IsPopupBorder(XElement border) =>
        border.Name == A + "Border"
        && (border.Parent?.Name == A + "Popup"
            || (border.Parent?.Name == A + "Popup.Child" && border.Parent.Parent?.Name == A + "Popup")
            || (border.Parent?.Name == A + "ControlTemplate" && (string?)border.Parent.Attribute("TargetType") == "FlyoutPresenter"));

    private static bool IsWorkspaceViewFrame(XElement border) =>
        border.Name == A + "Border" && border.Parent is { } template && template.Name == A + "ControlTemplate"
        && template.Parent is { } setter && setter.Name == A + "Setter" && (string?)setter.Attribute("Property") == "Template"
        && setter.Parent is { } style && style.Name == A + "Style" && style.Parent == style.Document?.Root
        && (string?)style.Attribute("Selector") == "FlyoutPresenter.workspace-view-flyout";

    [Fact]
    public void TheClosedComboBoxFrameCannotBorrowThePopupShadow()
    {
        const string file = "Desktop/Theming/Controls/ComboBox.axaml";
        XDocument template = XDocument.Load(Root(file));
        XElement closedFrame = Assert.Single(template.Descendants(A + "Border"), border => (string?)border.Attribute("Name") == "Background");
        closedFrame.SetAttributeValue("BoxShadow", PopupShadow);
        Assert.Same(closedFrame, Assert.Single(ShadowAssignments(template), use => !IsAllowedShadow(file, use)).Target);
    }

    [Theory]
    [InlineData("<Border Name='ReaderNavigationOverlay' BoxShadow='{DynamicResource Workspace.Elevation.E4.Shadow}' />")]
    [InlineData("<Border Name='ReaderNavigationOverlay'><Border.BoxShadow>0 8 24 0 #66000000</Border.BoxShadow></Border>")]
    [InlineData("<Style Selector='Border.reader-cross'><Setter Property='BoxShadow' Value='{DynamicResource Workspace.Elevation.E4.Shadow}' /></Style>")]
    public void InWindowOverlaysCannotDrawShadowsEvenInsideThePopupTemplateFile(string markup)
    {
        const string file = "Desktop/Theming/Controls/ComboBox.axaml";
        XDocument template = XDocument.Load(Root(file));
        XElement injected = XElement.Parse(markup);
        foreach (XElement element in injected.DescendantsAndSelf()) element.Name = A + element.Name.LocalName;
        template.Root!.Add(injected);
        Assert.Single(ShadowAssignments(template), use => !IsAllowedShadow(file, use));
    }

    [Theory]
    [InlineData(EffectsScope + "Border.workspace-focus-ring", WorkspaceTokens.ShadowFocusGlow, true)]
    [InlineData("Border.workspace-focus-ring", WorkspaceTokens.ShadowFocusGlow, false)]
    [InlineData(EffectsScope + "Border.workspace-focus-ring, Border.workspace-focus-ring", WorkspaceTokens.ShadowFocusGlow, false)]
    [InlineData(EffectsScope + "Border.workspace-focus-ring", WorkspaceTokens.ShadowHoverGlow, false)]
    [InlineData(EffectsScope + "Border.workspace-elevation-dialog", WorkspaceTokens.ShadowDock, false)]
    [InlineData(EffectsScope + "Border.workspace-card", WorkspaceTokens.ShadowDock, false)]
    [InlineData(EffectsScope + "ListBoxItem Button" + ButtonTemplatePart, WorkspaceTokens.ShadowHoverGlow, false)]
    [InlineData(EffectsScope + "DataGridRow Button" + ButtonTemplatePart, WorkspaceTokens.ShadowHoverGlow, false)]
    [InlineData(EffectsScope + "Border.booru-tile Button" + ButtonTemplatePart, WorkspaceTokens.ShadowHoverGlow, false)]
    [InlineData(EffectsScope + "controls|GalleryFilmstrip Button" + ButtonTemplatePart, WorkspaceTokens.ShadowHoverGlow, false)]
    public void GlowAndElevationRequireTheMatchingSurfaceAndOptInScope(string selector, string role, bool allowed)
    {
        XDocument styles = new(new XElement(A + "Styles",
            new XElement(A + "Style", new XAttribute("Selector", selector),
                new XElement(A + "Setter", new XAttribute("Property", "BoxShadow"), new XAttribute("Value", DynamicShadow(role))))));
        ShadowUse use = Assert.Single(ShadowAssignments(styles));
        Assert.Equal(allowed, IsAllowedShadow(StylesFile, use));
    }

    [Theory]
    [InlineData(ElevationProfile.Flat, true, false)]
    [InlineData(ElevationProfile.Subtle, false, false)]
    [InlineData(ElevationProfile.Subtle, true, false)]
    [InlineData(ElevationProfile.Standard, false, false)]
    [InlineData(ElevationProfile.Standard, true, false)]
    [InlineData(ElevationProfile.Standard, true, true)]
    public void EachSurfaceFollowsItsElevationProfileGlowSettingAndHighContrast(
        ElevationProfile profile, bool glowEnabled, bool highContrast) => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = NewHost(resources);
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty,
            new PersonalDesignOverrides(ElevationProfile: profile), new SystemDesignSignals(HighContrast: highContrast), out _));
        bool active = DesignEffectsPolicy.Resolve(glowEnabled, disableOnBatteryOrRdp: true, isOnBattery: false,
            isRdpSession: false, isHighContrast: highContrast, isFullScreen: false, environmentOverride: null);
        Assert.Equal(glowEnabled && !highContrast, active);

        XDocument styles = XDocument.Load(Root(StylesFile));
        ShadowUse[] assignments = ShadowAssignments(styles).ToArray();
        foreach (var (target, key) in EffectRoles)
        {
            string gatedTarget = EffectsScope + target;
            ShadowUse use = Assert.Single(assignments, shadow => StyleTargets(shadow).Contains(gatedTarget, StringComparer.Ordinal));
            Assert.Equal(DynamicShadow(key), use.Value);
            bool enabled = active && StyleTargets(use).All(selector => selector.StartsWith(EffectsScope, StringComparison.Ordinal));
            foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                bool hasProfileShadow = Shadow(resources, key, variant).Count > 0;
                Assert.Equal(profile != ElevationProfile.Flat && !highContrast, hasProfileShadow);
                Assert.Equal(glowEnabled && profile != ElevationProfile.Flat && !highContrast, enabled && hasProfileShadow);
            }
        }

        foreach (string target in ClearedTargets)
        {
            ShadowUse use = Assert.Single(assignments, shadow =>
                StyleTargets(shadow).Contains(EffectsScope + target + ButtonTemplatePart, StringComparer.Ordinal));
            Assert.True(IsShadowClear(use), target);
        }

        foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            foreach (string key in ThemePalette.PopupShadowKeys.Append(DesignTokenKeys.ElevationE4Shadow))
                Assert.Equal(profile != ElevationProfile.Flat && !highContrast, Shadow(resources, key, variant).Count > 0);
    });

    private static string[] StyleTargets(ShadowUse use) =>
        use.Target.Parent is { } style && style.Name == A + "Style"
            ? ((string?)style.Attribute("Selector") ?? "").Split(',', StringSplitOptions.TrimEntries)
            : [];

    [Fact]
    public void OnlyTheNamedShadowRolesAreDeclaredAndBothVariantsProvideThem()
    {
        string[] paletteRoles =
        [
            ThemeTokens.ShadowSeed, "MenuFlyoutBorderBoxShadow", "FlyoutBorderBoxShadow", "ComboBoxPopupBoxShadow",
            "AutoCompleteBoxPopupBoxShadow", ToastShadowKey, WorkspaceTokens.ShadowDock, WorkspaceTokens.ShadowPopup,
            WorkspaceTokens.ShadowDialog, WorkspaceTokens.ShadowFocusGlow, WorkspaceTokens.ShadowHoverGlow,
        ];
        Assert.Equal(paletteRoles.Order(StringComparer.Ordinal), ThemePalette.ShadowKeys.Order(StringComparer.Ordinal));
        var allowed = new HashSet<string>(paletteRoles, StringComparer.Ordinal)
        {
            DesignTokenKeys.ElevationE4Shadow, DesignTokenKeys.ElevationE5Shadow,
        };
        foreach (string path in DesktopFiles("*.axaml"))
            foreach (XElement shadow in XDocument.Load(path).Descendants(A + "BoxShadows"))
            {
                if ((string?)shadow.Attribute(X + "Key") is not { } key) continue;
                Assert.True(allowed.Contains(key), $"{Relative(path)}: unknown shadow resource '{key}'.");
            }

        XDocument styles = XDocument.Load(Root(StylesFile));
        foreach (string variant in new[] { "Dark", "Light" })
        {
            XElement dictionary = Assert.Single(styles.Descendants(A + "ResourceDictionary"), element => (string?)element.Attribute(X + "Key") == variant);
            Assert.Equal(paletteRoles.Order(StringComparer.Ordinal),
                dictionary.Elements(A + "BoxShadows").Select(element => (string)element.Attribute(X + "Key")!).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void CodeOnlyAssignsShadowsToTheDraftDialogAndToast()
    {
        foreach (string path in DesktopFiles("*.cs"))
        {
            string file = Relative(path);
            Assert.Empty(UnexpectedCodeEffects(file, File.ReadAllText(path)));
        }
    }

    [Fact]
    public void DraftShadowAssignmentsDoNotPermitShadowsOnAnotherControl()
    {
        string preview = File.ReadAllText(Root(PreviewFile));
        Assert.Empty(UnexpectedCodeEffects(PreviewFile, preview));
        string wrongTarget = preview.Replace("_toast.BoxShadow = shadow;", "_overlayScrim.BoxShadow = shadow;", StringComparison.Ordinal);
        Assert.Contains("_overlayScrim.BoxShadow = shadow", Assert.Single(UnexpectedCodeEffects(PreviewFile, wrongTarget)), StringComparison.Ordinal);
        string duplicate = preview.Replace("_toast.BoxShadow = shadow;", "_toast.BoxShadow = shadow; _toast.BoxShadow = shadow;", StringComparison.Ordinal);
        Assert.Single(UnexpectedCodeEffects(PreviewFile, duplicate));
        Assert.Collection(UnexpectedCodeEffects("Desktop/Other.cs", preview),
            dialog => Assert.Contains("_dialog.BoxShadow = shadow", dialog, StringComparison.Ordinal),
            toast => Assert.Contains("_toast.BoxShadow = shadow", toast, StringComparison.Ordinal));
        string wrongSource = preview.Replace("_toast.BoxShadow = shadow;", """_toast.BoxShadow = BoxShadows.Parse("0 8 24 0 #66000000");""", StringComparison.Ordinal);
        Assert.Single(UnexpectedCodeEffects(PreviewFile, wrongSource));
    }

    private static string[] UnexpectedCodeEffects(string file, string source)
    {
        if (!source.Contains("BoxShadow", StringComparison.Ordinal) && !source.Contains("Effect", StringComparison.Ordinal))
            return [];
        var previewTargets = new HashSet<string>(StringComparer.Ordinal) { "_dialog.BoxShadow", "_toast.BoxShadow" };
        var unexpected = new List<string>();
        foreach (AssignmentExpressionSyntax assignment in CSharpSyntaxTree.ParseText(source).GetRoot()
                     .DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            string property = assignment.Left.GetLastToken().ValueText;
            bool dropOrBlur = property == "Effect" && assignment.Right is ObjectCreationExpressionSyntax effect
                && (effect.Type.GetLastToken().ValueText.StartsWith("Drop", StringComparison.Ordinal)
                    || effect.Type.GetLastToken().ValueText.StartsWith("Blur", StringComparison.Ordinal));
            if (property is not ("BoxShadow" or "BoxShadows") && !dropOrBlur) continue;
            if (file == PreviewFile && assignment.Right is IdentifierNameSyntax { Identifier.ValueText: "shadow" }
                && assignment.Parent is ExpressionStatementSyntax { Parent: BlockSyntax body }
                && body.Parent is MethodDeclarationSyntax
                {
                    Identifier.ValueText: "ApplyStudioShadows",
                    Parent: ClassDeclarationSyntax { Identifier.ValueText: "ThemeColorPreviewCard" },
                }
                && body.Statements.OfType<LocalDeclarationStatementSyntax>().Any(declaration =>
                    declaration.ToString() == "BoxShadows shadow = DesignTokenCatalog.BuiltIn(theme).Elevation.E4ShadowSpec.Resolve(profile);")
                && previewTargets.Remove(assignment.Left.ToString()))
                continue;
            unexpected.Add($"{file}: {assignment}");
        }
        return unexpected.ToArray();
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
