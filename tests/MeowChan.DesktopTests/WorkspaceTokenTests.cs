using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Media;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

// Parsed source contracts for the D0 design tokens in WorkspaceStyles.axaml: no Avalonia application,
// no rendering. They pin the token set, its values in both themes and the code mirror of the title bar.
public sealed class WorkspaceTokenTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] SurfaceKeys =
    {
        "Workspace.Card", "Workspace.CardEdge", "Workspace.Overlay", "Workspace.Shadow.Overlay", "Workspace.Scrim"
    };

    [Theory]
    // UIX-01 surface ladder: E3 card, E4 overlay, the modal scrim at 45 % and the E4 shadow 0/8/24.
    [InlineData("Dark", "Workspace.Card", "#2A2A2F")]
    [InlineData("Dark", "Workspace.CardEdge", "#707080")]
    [InlineData("Dark", "Workspace.Overlay", "#323238")]
    [InlineData("Dark", "Workspace.Scrim", "#73000000")]
    [InlineData("Dark", "Workspace.Shadow.Overlay", "0 8 24 0 #66000000")]
    [InlineData("Light", "Workspace.Card", "#FFFFFF")]
    [InlineData("Light", "Workspace.CardEdge", "#726858")]
    [InlineData("Light", "Workspace.Overlay", "#FFFFFF")]
    [InlineData("Light", "Workspace.Scrim", "#73000000")]
    [InlineData("Light", "Workspace.Shadow.Overlay", "0 8 24 0 #26000000")]
    public void SurfaceTokensExistInBothThemesWithTheDesignValues(string theme, string key, string value) =>
        Assert.Equal(value, Entry(Theme(theme), key).Value.Trim());

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void SurfaceRolesExistAndTheLightCardEdgeEqualsTheControlBorder(string theme)
    {
        XElement dictionary = Theme(theme);
        if (theme == "Light")
            Assert.Equal(Entry(dictionary, "Workspace.ControlBorder").Value, Entry(dictionary, "Workspace.CardEdge").Value);
        foreach (string key in SurfaceKeys) Assert.NotNull(Entry(dictionary, key));
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void CardEdgeIsVisibleOnTheCardAndOnTheWindowBackground(string theme)
    {
        XElement dictionary = Theme(theme);
        double edge = Luminance(Entry(dictionary, "Workspace.CardEdge").Value.Trim());
        Assert.True(Contrast(edge, Luminance(Entry(dictionary, "Workspace.Card").Value.Trim())) >= 1.9);
        Assert.True(Contrast(edge, Luminance(Entry(dictionary, "Workspace.Background").Value.Trim())) >= 2.3);
        Assert.NotEqual(Entry(dictionary, "Workspace.Card").Value, Entry(dictionary, "Workspace.Panel").Value);
    }

    [Theory]
    [InlineData("Workspace.Space.2", "2")]
    [InlineData("Workspace.Space.32", "32")]
    [InlineData("Workspace.Text.Caption", "11")]
    [InlineData("Workspace.Text.Meta", "12")]
    [InlineData("Workspace.Text.Body", "13")]
    [InlineData("Workspace.Text.Section", "14")]
    [InlineData("Workspace.Text.Subtitle", "15")]
    [InlineData("Workspace.Text.Title", "18")]
    [InlineData("Workspace.Size.Control", "32")]
    [InlineData("Workspace.Size.HeaderIcon", "30")]
    [InlineData("Workspace.Size.Input", "32")]
    [InlineData("Workspace.Size.Nav", "36")]
    [InlineData("Workspace.Size.Chip", "24")]
    [InlineData("Workspace.Size.ChipCompact", "18")]
    [InlineData("Workspace.Size.TitleBar", "40")]
    [InlineData("Workspace.Size.Caption", "44")]
    [InlineData("Workspace.Size.Icon", "16")]
    [InlineData("Workspace.Size.IconCaption", "10")]
    [InlineData("Workspace.Size.ControlCompact", "24")]
    [InlineData("Workspace.Shape.Radius.ControlTop", "4,4,0,0")]
    [InlineData("Workspace.Shape.Radius.ControlBottom", "0,0,4,4")]
    [InlineData("Workspace.Shape.Radius.ControlStart", "4,0,0,4")]
    [InlineData("Workspace.Shape.Radius.ControlEnd", "0,4,4,0")]
    [InlineData("Workspace.Shape.Radius.PillStart", "9999,0,0,9999")]
    [InlineData("Workspace.Shape.Radius.PillEnd", "0,9999,9999,0")]
    [InlineData("Workspace.Inset.ChipCompact", "6,1")]
    [InlineData("Workspace.Size.TagPill", "28")]
    [InlineData("Workspace.Size.TagKey", "16")]
    [InlineData("Workspace.Inset.TagPill", "12,0")]
    [InlineData("Workspace.Inset.TagPillKeyed", "8,0,12,0")]
    [InlineData("Workspace.Inset.Card", "12,10,12,12")]
    [InlineData("Workspace.Inset.Overlay", "12")]
    public void ThemeNeutralTokensKeepTheirDesignValues(string key, string value) =>
        Assert.Equal(value, Entry(Root(), key).Value.Trim());

    [Theory]
    [InlineData("Workspace.Shape.Radius.Outer", "0")]
    [InlineData("Workspace.Shape.Radius.Band", "0")]
    [InlineData("Workspace.Shape.Radius.Micro", "2")]
    [InlineData("Workspace.Shape.Radius.Control", "4")]
    [InlineData("Workspace.Shape.Radius.Card", "6")]
    [InlineData("Workspace.Shape.Radius.Overlay", "8")]
    [InlineData("Workspace.Shape.Radius.Pill", "9999")]
    public void SingleRadiusFamilyCatalogTokensKeepTheirDesignValues(string key, string value) =>
        Assert.Equal(value, Entry(XDocument.Load(Source("Desktop/Theming/DesignTokens.axaml")).Root!, key).Value.Trim());

    [Fact]
    public void TitleBarTokenMatchesTheCodeMirror() =>
        Assert.Equal(WorkspaceMetrics.TitleBarHeight,
            double.Parse(Entry(Root(), "Workspace.Size.TitleBar").Value, CultureInfo.InvariantCulture));

    [Fact]
    public void SectionInsetTokenMatchesTheCodeMirror() =>
        Assert.Equal(WorkspaceMetrics.SectionInset,
            double.Parse(Entry(Root(), "Workspace.Inset.Section").Value, CultureInfo.InvariantCulture));

    [Fact]
    public void MenuFlyoutMinWidthTokenMatchesTheCodeMirror() =>
        Assert.Equal(WorkspaceMetrics.MenuFlyoutMinWidth,
            double.Parse(Entry(Root(), "MenuFlyoutMinWidth").Value, CultureInfo.InvariantCulture));

    [Fact]
    public void MenuFlyoutMaxWidthTokenMatchesTheCodeMirror() =>
        Assert.Equal(WorkspaceMetrics.MenuFlyoutMaxWidth,
            double.Parse(Entry(Root(), "MenuFlyoutMaxWidth").Value, CultureInfo.InvariantCulture));

    [Fact]
    public void MenuFlyoutMaxHeightFollowsTheSeventyPercentWindowBudget()
    {
        Assert.Equal(0.70, WorkspaceMetrics.MenuFlyoutMaxWindowHeightRatio);
        Assert.Equal(560, WorkspaceMetrics.MenuFlyoutMaxHeight(800));
        Assert.Equal(644, WorkspaceMetrics.MenuFlyoutMaxHeight(920));
        Assert.True(double.IsPositiveInfinity(WorkspaceMetrics.MenuFlyoutMaxHeight(0)));
        Assert.True(double.IsPositiveInfinity(WorkspaceMetrics.MenuFlyoutMaxHeight(-1)));
        Assert.True(double.IsPositiveInfinity(WorkspaceMetrics.MenuFlyoutMaxHeight(double.NaN)));
        Assert.True(double.IsPositiveInfinity(WorkspaceMetrics.MenuFlyoutMaxHeight(double.PositiveInfinity)));
    }

    [Fact]
    public void ExistingKeysThatOtherCodeReadsAreStillDefined()
    {
        string[] legacy =
        {
            "Workspace.Background", "Workspace.Panel", "Workspace.Raised", "Workspace.Border", "Workspace.ControlBorder",
            "Workspace.Text", "Workspace.Muted", "Workspace.Accent", "Workspace.AccentSurface",
            "Workspace.Card", "Workspace.CardEdge", "Workspace.Hover", "Workspace.OnAccent", "Workspace.AccentHover",
            "Workspace.Error", "Workspace.ErrorSurface", "Workspace.Warning", "Workspace.WarningSurface",
            "Workspace.Success", "Workspace.SuccessSurface", "Workspace.Progress", "Workspace.ProgressTrack"
        };
        foreach (string theme in new[] { "Dark", "Light" })
            foreach (string key in legacy) Assert.NotNull(Entry(Theme(theme), key));
        foreach (string key in new[] { "Workspace.Space.4", "Workspace.Space.8", "Workspace.Space.12", "Workspace.Space.16",
                     "Workspace.Space.24", "Workspace.Inset.Section", "Workspace.Inset.Message", "Workspace.Inset.Footer",
                     "Workspace.Inset.Chip", "Workspace.Inset.VolumePopup" })
            Assert.NotNull(Entry(Root(), key));
    }

    private static XElement Root() => XDocument.Load(Source("Desktop/WorkspaceStyles.axaml")).Root!;

    private static XElement Theme(string theme) => Root().Descendants()
        .Single(element => element.Name.LocalName == "ResourceDictionary" && (string?)element.Attribute(X + "Key") == theme);

    private static XElement Entry(XElement scope, string key) => scope.Descendants()
        .Single(element => (string?)element.Attribute(X + "Key") == key);

    private static double Luminance(string hex)
    {
        Color color = Color.Parse(hex);
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static double Contrast(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
