using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// Rule 2.7 (polish plan 04.12.2026, P2): one colour for one meaning. "Experimental" is a neutral property, "Needs attention" the error
// tone; a chip has exactly one tone at a time. The rendered brushes come from the real WorkspaceStyles in a headless window.
[Collection("Avalonia global state")]
public sealed class ChipToneTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Fact]
    public void SetToneLeavesExactlyOneToneAndExperimentalIsNeutralWithItsOwnMark()
    {
        Border chip = new() { Classes = { "chip", "chip-badge", "chip-warning", "chip-neutral" } };
        WorkspaceChips.SetTone(chip, ChipTone.Experimental);
        Assert.Equal(new[] { "chip", "chip-badge", "chip-neutral", "chip-experimental" }.Order(), chip.Classes.Order());
        Assert.Equal(ChipTone.Experimental, WorkspaceChips.ToneOf(chip));
        WorkspaceChips.SetTone(chip, ChipTone.Attention);
        Assert.Equal(new[] { "chip", "chip-badge", "chip-attention" }.Order(), chip.Classes.Order());
        Assert.Equal(ChipTone.Attention, WorkspaceChips.ToneOf(chip));
        foreach (ChipTone tone in Enum.GetValues<ChipTone>())
        {
            WorkspaceChips.SetTone(chip, tone);
            Assert.Equal(tone, WorkspaceChips.ToneOf(chip));
            Assert.Equal(WorkspaceChips.ToneClassesOf(tone).Count, chip.Classes.Count - 2);
        }
        Assert.Null(WorkspaceChips.ToneOf(new Border()));

        Border mixed = new() { Classes = { WorkspaceChips.ToneNeutral, WorkspaceChips.ToneExperimental,
            WorkspaceChips.ToneSuccess, WorkspaceChips.ToneWarning, WorkspaceChips.ToneAttention } };
        Assert.Equal(ChipTone.Attention, WorkspaceChips.ToneOf(mixed));
        mixed.Classes.Remove(WorkspaceChips.ToneAttention);
        Assert.Equal(ChipTone.Warning, WorkspaceChips.ToneOf(mixed));
        mixed.Classes.Remove(WorkspaceChips.ToneWarning);
        Assert.Equal(ChipTone.Success, WorkspaceChips.ToneOf(mixed));
        mixed.Classes.Remove(WorkspaceChips.ToneSuccess);
        Assert.Equal(ChipTone.Experimental, WorkspaceChips.ToneOf(mixed));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkspaceChips.ToneClassesOf((ChipTone)99));
    }

    [Theory, InlineData("Dark"), InlineData("Light")]
    public void ExperimentalRendersNeutralAndAttentionRendersTheErrorToneInBothThemes(string theme) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border experimental = Chip(ChipTone.Experimental), attention = Chip(ChipTone.Attention), warning = Chip(ChipTone.Warning);
            // An older caller that still adds chip-warning to an experimental chip does not get the warning colour back.
            Border legacy = Chip(ChipTone.Experimental);
            legacy.Classes.Add("chip-warning");
            StackPanel host = new() { Children = { experimental, attention, warning, legacy } };
            Window window = new() { Width = 400, Height = 300, Content = host, Classes = { MotionPolicy.OffClass },
                RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light };
            try
            {
                window.Show();
                window.UpdateLayout();
                Color Resource(string key) => Assert.IsAssignableFrom<ISolidColorBrush>(
                    window.FindResource(window.ActualThemeVariant, key)).Color;
                Color Fill(Border border) => Assert.IsAssignableFrom<ISolidColorBrush>(border.Background).Color;
                Color Edge(Border border) => Assert.IsAssignableFrom<ISolidColorBrush>(border.BorderBrush).Color;
                Color Label(Border border) => Assert.IsAssignableFrom<ISolidColorBrush>(((TextBlock)border.Child!).Foreground).Color;

                foreach (Border neutral in new[] { experimental, legacy })
                {
                    Assert.Equal(Resource("Workspace.ChipFill"), Fill(neutral));
                    Assert.Equal(Resource("Workspace.ChipBorder"), Edge(neutral));
                    Assert.Equal(Resource("Workspace.Text"), Label(neutral));
                }
                Assert.Equal(Resource("Workspace.ErrorSurface"), Fill(attention));
                Assert.Equal(Resource("Workspace.Error"), Edge(attention));
                Assert.Equal(Resource("Workspace.Error"), Label(attention));
                Assert.Equal(Resource("Workspace.Warning"), Edge(warning));
                Assert.NotEqual(Label(warning), Label(attention));
                Assert.NotEqual(Label(warning), Label(experimental));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TheExperimentalStyleComesAfterTheWarningStyleSoItWinsOnALegacyChip()
    {
        List<string?> selectors = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style")
            .Select(style => (string?)style.Attribute("Selector")).ToList();
        int warning = selectors.IndexOf("Border.chip-badge.chip-warning TextBlock.chip-label");
        int experimental = selectors.IndexOf("Border.chip-badge.chip-experimental TextBlock.chip-label");
        Assert.True(warning >= 0 && experimental > warning);
        Assert.True(selectors.IndexOf("Border.chip-badge.chip-experimental") > selectors.IndexOf("Border.chip-badge.chip-warning"));
    }

    private static Border Chip(ChipTone tone) =>
        WorkspaceChips.SetTone(new Border { Classes = { "chip", "chip-badge" }, Child = new TextBlock { Text = tone.ToString(), Classes = { "chip-label" } } }, tone);

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
