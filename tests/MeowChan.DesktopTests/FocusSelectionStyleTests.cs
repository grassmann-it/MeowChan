using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

// Shared keyboard focus and selection styles. Parsed WorkspaceStyles.axaml and SettingsEditor.axaml
// plus the static check-mark helpers; no Avalonia application. Contrast comes from the token values (WCAG 2.x), not from pixels.
[Collection("Localization")]
public sealed class FocusSelectionStyleTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory, InlineData("Workspace.FocusAdorner", "-1", "False"), InlineData("Workspace.InsetViewportFocusAdorner", null, "True")]
    public void FocusAdornersUseTheTwoDipFocusTokenWithTheCorrectViewportClip(string key, string? margin, string clip)
    {
        XElement ring = FocusRing(key);
        Assert.Equal("WorkspaceFocusRing", ring.Name.LocalName);
        const string rings = "Border.workspace-focus-ring, Border.workspace-inset-focus-ring";
        Assert.Equal("{DynamicResource Workspace.FocusRing}", Setting(rings, "BorderBrush"));
        Assert.Equal("{DynamicResource Workspace.FocusRing.InsetThickness}", Setting(rings, "BorderThickness"));
        Assert.Equal(margin, (string?)ring.Attribute("Margin"));
        Assert.Equal("{DynamicResource Workspace.Shape.Radius.Control}", (string?)ring.Attribute("CornerRadius"));
        Assert.Equal("False", (string?)ring.Attribute("IsHitTestVisible"));
        Assert.Equal(clip, (string?)ring.Attribute("AdornerLayer.IsClipEnabled"));
        Assert.Empty(ring.Elements());
        Assert.Null(ring.Attribute("Background"));
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void TheRenderedFocusStrokeReadsOnWorkspaceSurfaces(string theme)
    {
        foreach (string surface in new[] { "Workspace.Background", "Workspace.Panel", "Workspace.Raised", "Workspace.Card", "Workspace.Overlay", "Workspace.AccentSurface" })
        {
            string background = Color(theme, surface);
            double a = Luminance(Color(theme, "Workspace.FocusRing")), b = Luminance(background);
            double contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Assert.True(contrast >= 3, $"{theme}: focus stroke on {surface} is {contrast:0.00}:1");
        }
    }

    private static XElement FocusRing(string key) =>
        Assert.Single(Styles().Descendants(A + "Template").Single(element => (string?)element.Attribute(X + "Key") == key).Elements());

    [Fact]
    public void TheFocusAdornerReachesButtonsInputsListItemsAndSelectableText()
    {
        XElement style = Assert.Single(Styles().Elements(A + "Style").Where(element =>
            element.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") == "FocusAdorner")
            && ((string?)element.Attribute("Selector"))!.Contains("SelectableTextBlock", StringComparison.Ordinal)));
        string[] selectors = ((string)style.Attribute("Selector")!).Split(", ");
        // ToggleSwitch and TabItem (AX-05) are separate entries: a type selector does not match derived types, so "ToggleButton" never reached the switch.
        foreach (string expected in new[] { "Button", "ToggleButton", "ToggleSwitch", "TabItem", "TextBox", "ComboBox", "NumericUpDown", "CheckBox", "RadioButton", "Slider", "ListBoxItem", "SelectableTextBlock" })
            Assert.Contains(expected, selectors);
        Assert.Equal("{StaticResource Workspace.FocusAdorner}", (string?)style.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "FocusAdorner").Attribute("Value"));
    }

    [Fact]
    public void ChipSelectedIsATintPlusATwoPixelOutlineOnEveryChipForm()
    {
        Assert.Equal("{DynamicResource Workspace.ChipSelectedFill}", Setting("Button.chip.chip-selected", "Background"));
        Assert.Equal("{DynamicResource Workspace.ChipSelectedBorder}", Setting("Button.chip.chip-selected", "BorderBrush"));
        Assert.Equal("2", Setting("Button.chip.chip-selected", "BorderThickness"));
        // The border grows by one dip per side; the padding gives it back (8,4 -> 7,3 and 6,1 -> 5,0), so the chip keeps its size.
        Assert.Equal("7,3", Setting("Button.chip.chip-selected", "Padding"));
        Assert.Equal("5,0", Setting("Button.chip.chip-compact.chip-selected", "Padding"));
        const string presenter = " /template/ ContentPresenter#PART_ContentPresenter";
        foreach (string state in new[] { "", ":pointerover", ":pressed" })
        {
            string selector = "Button.chip.chip-selected" + state + presenter;
            Assert.Equal("{DynamicResource Workspace.ChipSelectedBorder}", Setting(selector, "BorderBrush"));
            Assert.Equal(state == ":pointerover" ? "{DynamicResource Workspace.ChipFill}" : "{DynamicResource Workspace.ChipSelectedFill}",
                Setting(selector, "Background"));
        }
        Assert.Equal("2", Setting("ursa|ClosableTag.chip.chip-selected", "BorderThickness"));
        Assert.Equal("{DynamicResource Workspace.ChipSelectedBorder}", Setting("ursa|ClosableTag.chip.chip-selected", "BorderBrush"));
        Assert.Equal("2", Setting("controls|ChipOutline.chip-source.chip-selected", "StrokeThickness"));
        Assert.Equal("False", Setting("controls|ChipOutline.chip-source.chip-selected", "IsDashed"));
        Assert.Equal("{DynamicResource Workspace.ChipSelectedBorder}", Setting("controls|ChipOutline.chip-source.chip-selected", "Stroke"));
        Assert.Equal("chip-selected", WorkspaceChips.Selected);
        // No selection state may animate (virtualised lists recycle the chips).
        Assert.DoesNotContain(Styles().Elements(A + "Style").Where(style => ((string?)style.Attribute("Selector"))!.Contains("chip-selected", StringComparison.Ordinal)),
            style => style.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") == "Transitions"));
    }

    [Fact]
    public void SettingsSidebarMarksTheChosenCategoryWithABarAndKeepsItsWidthReserved()
    {
        XElement[] styles = XDocument.Load(Root("Desktop/Views/Settings/SettingsEditor.axaml")).Descendants(A + "Style").ToArray();
        XElement idle = Assert.Single(styles.Where(style => (string?)style.Attribute("Selector") == "ToggleButton.settings-category"));
        Assert.Equal("{DynamicResource Workspace.Accent.SelectionBar.LeftThickness}", (string?)idle.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "BorderThickness").Attribute("Value"));
        Assert.Equal("Transparent", (string?)idle.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "BorderBrush").Attribute("Value"));
        XElement chosen = Assert.Single(styles.Where(style => (string?)style.Attribute("Selector") == "ToggleButton.settings-category:checked /template/ ContentPresenter#PART_ContentPresenter"));
        Assert.Equal("{DynamicResource Workspace.Accent}", (string?)chosen.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "BorderBrush").Attribute("Value"));
        Assert.Equal("{DynamicResource Workspace.AccentSurface}", (string?)chosen.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "Background").Attribute("Value"));
    }

    [Fact]
    public void TileSelectionCheckIsAShapeOnTheAccentWithOnAccentStrokeAndNoMotion()
    {
        Assert.Equal("{DynamicResource Workspace.Accent}", Setting("Border.tile-selection-check", "Background"));
        Assert.Equal("{DynamicResource Workspace.OnAccent}", Setting("Path.tile-selection-glyph", "Stroke"));
        Assert.Equal("{DynamicResource Workspace.Muted}", Setting("Border.tile-selection-ring", "BorderBrush"));
        Assert.Equal("{DynamicResource Workspace.Elevation.E0}", Setting("Border.tile-selection-ring > Border.tile-selection-gap", "BorderBrush"));
        Assert.Equal("{DynamicResource Workspace.Shape.Radius.Band}", Setting("Border.tile-selection-ring", "CornerRadius"));
        foreach (string theme in new[] { "Dark", "Light" })
            Assert.True(Contrast(theme, "Workspace.OnAccent", "Workspace.Accent") >= 4.5, theme + ": the check on the accent");
        foreach (string selector in new[] { "Border.tile-selection-check", "Path.tile-selection-glyph", "Border.tile-selection-ring" })
            Assert.DoesNotContain(Styles().Elements(A + "Style").Single(style => (string?)style.Attribute("Selector") == selector).Elements(A + "Setter"),
                setter => (string?)setter.Attribute("Property") == "Transitions");
    }

    [Fact]
    public void WorkspaceTableRowsUseSelectionTokensWithoutHorizontalRules()
    {
        Assert.Equal("None", Setting("DataGrid", "GridLinesVisibility"));
        Assert.Equal("{DynamicResource Workspace.Accent.SelectionBar.LeftThickness}",
            Setting("DataGridRow /template/ Border#BackgroundBorder", "BorderThickness"));
        Assert.Equal("{DynamicResource Workspace.Hover}",
            Setting("DataGridRow:pointerover:not(:selected) /template/ Border#BackgroundBorder", "Background"));
        const string selected = "DataGridRow:selected /template/ Border#BackgroundBorder, DataGridRow:selected:pointerover /template/ Border#BackgroundBorder";
        Assert.Equal("{DynamicResource Workspace.SelectionSurface}", Setting(selected, "Background"));
        Assert.Equal("{DynamicResource Workspace.Accent}", Setting(selected, "BorderBrush"));
        Assert.Equal("{DynamicResource Workspace.SelectionForeground}", Setting("DataGridRow:selected", "Foreground"));
    }

    [Fact]
    public void TheMediaTileGridIsExemptFromTheGenericRowStates()
    {
        // Astra review UIX-13 (1.2.0 blocker for the grid): the four generic row states are declared after the grid's own style and won at
        // equal priority, so every realized media tile got their 11/7 padding and 1-dip edge, and once selected the 3-dip bar with another
        // padding: a wider visible gap and content that moved. Each generic list selector now excludes the grid (the measured proof is
        // MediaLibraryBadgeTests.AdjacentRealizedTilesKeepTheConfiguredGapBeforeAndAfterSelection).
        const string Generic = "ListBox:not(.workspace-selection-bar):not(.reader-fit-width):not(.reader-column-width):not(.tagging-table):not(.media-tile-grid)";
        XElement[] generic = Styles().Elements(A + "Style")
            .Where(style => ((string?)style.Attribute("Selector"))!.Contains("ListBox:not(.workspace-selection-bar)", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, generic.Length); // rest, pointer-over, pressed, selected
        Assert.All(generic, style => Assert.Contains(Generic, (string)style.Attribute("Selector")!));

        const string Grid = "ListBox.media-tile-grid:not(.workspace-selection-bar):not(.reader-fit-width):not(.reader-column-width):not(.tagging-table) > ListBoxItem:not(.chip-item)";
        Assert.Equal("0", Setting(Grid, "Padding"));
        Assert.Equal("0", Setting(Grid, "BorderThickness"));
        Assert.Equal("0", Setting(Grid, "Margin"));
        XElement selected = Assert.Single(Styles().Elements(A + "Style").Where(style =>
            ((string?)style.Attribute("Selector"))!.Contains("ListBox.media-tile-grid > ListBoxItem:selected /template/ ContentPresenter", StringComparison.Ordinal)));
        Assert.Equal("Transparent", (string?)Assert.Single(selected.Elements(A + "Setter")).Attribute("Value"));
    }

    [Fact]
    public void SelectionCheckIsHiddenUntilSelectedAndNamedByATooltipNotByAutomation() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchiveMediaTileView tile = new();
        ListBoxItem item = new() { Content = tile };
        Window window = new() { Width = 500, Height = 500, Content = item };
        try
        {
            window.Show();
            window.UpdateLayout();
            Border check = Assert.Single(tile.GetVisualDescendants().OfType<Border>(), border => border.Name == "ArchiveMediaSelected");
            Assert.False(check.IsVisible);
            Assert.Null(check.Child);
            Assert.Null(ToolTip.GetTip(check));
            Assert.Contains("tile-selection-check", check.Classes);

            item.IsSelected = true;
            window.UpdateLayout();
            Assert.True(check.IsEffectivelyVisible);
            Assert.NotNull(Assert.IsType<Avalonia.Controls.Shapes.Path>(check.Child).Data);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(check));
            Assert.Equal(MeowChan.Desktop.Localization.Texts.T("media.tile.selected"), ToolTip.GetTip(check));

            item.IsSelected = false;
            Assert.False(check.IsVisible);
            Assert.False(check.IsEffectivelyVisible);
            Assert.Null(ToolTip.GetTip(check));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true, "ArchiveMediaSelected")]
    [InlineData(false, "MediaTileSelected")]
    public void TheTileCheckFollowsTheCurrentContainerAfterReattachment(bool archive, string checkName) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Control tile = archive ? new ArchiveMediaTileView() : new MediaLibraryTileView();
        ListBoxItem first = new() { Content = tile, IsSelected = true };
        ListBoxItem second = new();
        Window window = new() { Width = 500, Height = 500, Content = new StackPanel { Children = { first, second } } };
        try
        {
            window.Show();
            window.UpdateLayout();
            MediaTileView frame = Assert.Single(tile.GetVisualDescendants().OfType<MediaTileView>());
            Border check = Assert.Single(frame.GetVisualDescendants().OfType<Border>(), border => border.Name == checkName);
            Assert.True(check.IsVisible);
            first.IsSelected = false;
            Assert.False(check.IsVisible);
            first.IsSelected = true;
            Assert.True(check.IsVisible);

            first.Content = null;
            window.UpdateLayout();
            Assert.False(check.IsVisible);
            second.Content = tile;
            window.UpdateLayout();
            Assert.Same(frame, Assert.Single(tile.GetVisualDescendants().OfType<MediaTileView>()));
            first.IsSelected = false;
            first.IsSelected = true;
            Assert.False(check.IsVisible);
            second.IsSelected = true;
            Assert.True(check.IsVisible);
        }
        finally { window.Close(); }
    });

    private static double Contrast(string theme, string foreground, string background)
    {
        double a = Luminance(Color(theme, foreground)), b = Luminance(Color(theme, background));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(string hex, string? backdrop = null, double opacity = 1)
    {
        double Channel(int offset)
        {
            double Read(string color) => int.Parse(color.AsSpan(1 + offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
            double value = Read(hex);
            if (backdrop != null) value = value * opacity + Read(backdrop) * (1 - opacity);
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static string Color(string theme, string key) =>
        Assert.Single(Assert.Single(Styles().Descendants(A + "ResourceDictionary").Where(element => (string?)element.Attribute(X + "Key") == theme))
            .Elements().Where(element => (string?)element.Attribute(X + "Key") == key)).Value.Trim();

    private static string? Setting(string selector, string property) =>
        (string?)Assert.Single(Styles().Elements(A + "Style").Where(style => (string?)style.Attribute("Selector") == selector)
            .SelectMany(style => style.Elements(A + "Setter")).Where(setter => (string?)setter.Attribute("Property") == property)).Attribute("Value");

    private static XElement Styles() => XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
