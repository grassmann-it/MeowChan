using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace MeowChan.DesktopTests;

// UIX-02 (frame diet): icon-only buttons are borderless, containers are told apart by their surface step instead of an outline, and the
// three button tiers stay primary (accent fill), normal (Raised fill, ControlBorder), borderless (icon-only, ghost, link). Parsed sources
// only; contrast is computed from the token values (WCAG 2.x relative luminance).
public sealed class FrameDietStyleTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void AnIconOnlyButtonIsBorderlessAtRestAndFillsOnHoverPressedAndChecked()
    {
        Assert.Equal("Transparent", Setting("Button.icon-only, ToggleButton.icon-only", "Background"));
        Assert.Equal("Transparent", Setting("Button.icon-only, ToggleButton.icon-only", "BorderBrush"));
        const string part = " /template/ ContentPresenter#PART_ContentPresenter";
        Assert.Equal("{DynamicResource Workspace.Hover}", Setting("Button.icon-only:pointerover" + part + ", ToggleButton.icon-only:pointerover" + part, "Background"));
        Assert.Equal("{DynamicResource Workspace.AccentSurface}", Setting(
            "Button.icon-only:pressed" + part + ", ToggleButton.icon-only:pressed" + part + ", ToggleButton.icon-only:checked" + part + ", ToggleButton.icon-only:checked:pointerover" + part, "Background"));
    }

    [Fact]
    public void SectionsAndMediaBarsDropTheOutlineButSemanticBoxesKeepTheirs()
    {
        Assert.Equal("0", Setting("Border.workspace-section, Border.workspace-section-flush, Border.workspace-media-tools, Border.workspace-media-caption, Border.workspace-media-transport", "BorderThickness"));
        Assert.Equal("0", Setting("Border.shell-bar", "BorderThickness"));
        Assert.Equal("{DynamicResource Workspace.Error}", Setting("Border.workspace-error", "BorderBrush"));
    }

    [Fact]
    public void TheNormalButtonKeepsItsInteractiveOutline()
    {
        XElement theme = XDocument.Load(Root("Desktop/Theming/Controls/Button.axaml")).Root!.Elements(A + "ControlTheme").Single();
        string? Value(string property) => (string?)theme.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == property).Attribute("Value");
        Assert.Equal("{DynamicResource Workspace.ControlBorder}", Value("BorderBrush"));
        Assert.Equal("{DynamicResource Workspace.Raised}", Value("Background"));
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void TheIconColourReadsOnEveryFillAnIconButtonCanShow(string theme)
    {
        foreach (string fill in new[] { "Workspace.Background", "Workspace.Panel", "Workspace.Hover", "Workspace.AccentSurface" })
            Assert.True(Contrast(Color(theme, "Workspace.Muted"), Color(theme, fill)) >= 4.5, theme + ": icon on " + fill);
    }

    private static IEnumerable<XElement> StyleElements() => XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style");

    private static string? Setting(string selector, string property) =>
        (string?)Assert.Single(Assert.Single(StyleElements(), style => (string?)style.Attribute("Selector") == selector).Elements(A + "Setter")
            .Where(setter => (string?)setter.Attribute("Property") == property)).Attribute("Value");

    private static string Color(string theme, string key) =>
        Assert.Single(Assert.Single(XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Descendants(A + "ResourceDictionary"),
            element => (string?)element.Attribute(X + "Key") == theme).Elements(), element => (string?)element.Attribute(X + "Key") == key).Value.Trim();

    private static double Contrast(string first, string second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double[] c = Enumerable.Range(0, 3).Select(index =>
        {
            double value = int.Parse(hex.AsSpan(1 + index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }).ToArray();
        return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
    }

    private static string Root(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
