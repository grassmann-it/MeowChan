using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using Xunit;

namespace MeowChan.DesktopTests;

public sealed class QuickTagBadgesTests
{
    [Theory]
    [InlineData(ShortcutPlatform.Windows, "Alt", "Alt+1–2, 5")]
    [InlineData(ShortcutPlatform.Linux, "Alt", "Alt+1–2, 5")]
    [InlineData(ShortcutPlatform.MacOS, "Control", "⌃1–2, 5")]
    public void LegendShowsOnlyTheNumberedBindingsThatShareItsModifier(ShortcutPlatform platform, string modifier, string expected)
    {
        var custom = ShortcutGesture.Parse("Shift+F3");
        var (legend, chips) = QuickTagBadges.Legend(
            [ShortcutGesture.Parse(modifier + "+1"), ShortcutGesture.Parse(modifier + "+2"), custom, null,
                ShortcutGesture.Parse(modifier + "+5")], platform);

        Assert.Equal(expected, legend);
        Assert.Equal(new[] { "1", "2", custom.Display(platform), null, "5" }, chips);
    }

    [Fact]
    public void UnboundShortcutsHaveNeitherLegendNorBadges()
    {
        var (legend, chips) = QuickTagBadges.Legend([null, null], ShortcutPlatform.Linux);
        Assert.Null(legend);
        Assert.All(chips, chip => Assert.Null(chip));
    }

    [Fact]
    public void AUserAssignedPlainDigitIsShownWithoutAModifierLegend()
    {
        var (legend, chips) = QuickTagBadges.Legend([ShortcutGesture.Parse("1")], ShortcutPlatform.MacOS);
        Assert.Null(legend);
        Assert.Equal("1", Assert.Single(chips));
    }
}
