using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// Rule 2.2 (polish plan 04.12.2026, Tom's theme buttons tom-128): equal-ranking buttons that wrap keep one width, and their line is
// as wide as the single stretched button above them in the same column.
[Collection("Avalonia global state")]
public sealed class EqualWidthWrapPanelTests
{
    [Theory]
    [InlineData(4, 90, 280, 8, true, 2, 136)]
    [InlineData(4, 60, 280, 8, true, 4, 64)]
    [InlineData(2, 60, 280, 8, true, 2, 136)]
    [InlineData(3, 300, 280, 8, true, 1, 280)]
    [InlineData(4, 90, 280, 8, false, 2, 90)]
    [InlineData(3, 300, 280, 8, false, 1, 280)]
    [InlineData(3, 50, double.PositiveInfinity, 8, true, 3, 50)]
    [InlineData(0, 50, 280, 8, true, 0, 0)]
    public void TheGridFitsAsManyColumnsOfTheWidestItemAsTheRoomAllows(int count, double widest, double available, double spacing,
        bool fill, int columns, double width)
    {
        (int actualColumns, double actualWidth) = EqualWidthWrapPanel.Grid(count, widest, available, spacing, fill);
        Assert.Equal(columns, actualColumns);
        Assert.Equal(width, actualWidth, 3);
    }

    [Theory]
    [InlineData(new[] { "Create", "Import" }, 2)]
    [InlineData(new[] { "Create theme…", "Import theme…", "Export theme…", "Remove theme…" }, 2)]
    [InlineData(new[] { "Neues Theme erstellen …", "Theme importieren …", "Theme exportieren …" }, 1)]
    public void WrappedButtonsShareOneWidthAndTheirLineIsAsWideAsTheSingleButtonAbove(string[] labels, int expectedColumns) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button single = new() { Content = "Edit colours…", HorizontalAlignment = HorizontalAlignment.Stretch };
            EqualWidthWrapPanel group = new();
            Button[] buttons = labels.Select(label => new Button { Content = label }).ToArray();
            foreach (Button button in buttons) group.Children.Add(button);
            Button hidden = new() { Content = "Hidden", IsVisible = false };
            group.Children.Insert(1, hidden);
            StackPanel column = new() { Width = 280, Spacing = 8, Children = { single, group } };
            Window window = new() { Width = 600, Height = 400, Content = column, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Equal(expectedColumns, group.Columns);
                double width = buttons[0].Bounds.Width;
                foreach (Button button in buttons) Assert.Equal(width, button.Bounds.Width, 1);
                Assert.True(buttons.All(button => button.DesiredSize.Width <= width + 0.5), "no label is cut");
                // The first line spans exactly the single button's width.
                double left = buttons[0].TranslatePoint(default, column)!.Value.X;
                Button lastOfLine = buttons[Math.Min(expectedColumns, buttons.Length) - 1];
                double right = lastOfLine.TranslatePoint(default, column)!.Value.X + lastOfLine.Bounds.Width;
                Assert.Equal(single.TranslatePoint(default, column)!.Value.X, left, 1);
                Assert.Equal(single.Bounds.Width, right - left, 1);
                // Wrapped items stand in the same column grid.
                for (int index = expectedColumns; index < buttons.Length; index++)
                    Assert.Equal(buttons[index - expectedColumns].TranslatePoint(default, column)!.Value.X,
                        buttons[index].TranslatePoint(default, column)!.Value.X, 1);
                Assert.Equal(0, hidden.Bounds.Width);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ArrangeRecomputesTheGridWhenTheFinalWidthShrinks()
    {
        EqualWidthWrapPanel panel = new() { ItemSpacing = -8, LineSpacing = -4 };
        for (int index = 0; index < 4; index++) panel.Children.Add(new Button { Width = 60, Height = 32 });
        panel.Measure(new Size(280, 400));
        panel.Arrange(new Rect(0, 0, 100, 400));
        Assert.Equal(1, panel.Columns);
        Assert.All(panel.Children, child => Assert.True(child.Bounds.Right <= 100));
    }

    [Fact]
    public void BalancedRowsKeepTwoCompleteRowsAtIntermediateWidthsAndEqualHeightsAtEveryWidth()
    {
        EqualWidthWrapPanel panel = new() { MinColumns = 2, BalanceRows = true };
        panel.Children.Add(new Border { Child = new Border { Width = 160, Height = 48 } });
        for (int index = 0; index < 3; index++)
            panel.Children.Add(new Border { Child = new Border { Width = 96, Height = 32 } });

        foreach ((double width, int columns) in new[] { (280d, 2), (550d, 2), (700d, 4), (280d, 2) })
        {
            panel.Measure(new Size(width, 400));
            panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
            Assert.Equal(columns, panel.Columns);
            Assert.All(panel.Children, child =>
            {
                Assert.Equal(panel.Children[0].Bounds.Width, child.Bounds.Width, 1);
                Assert.Equal(48, child.Bounds.Height, 1);
            });
            Assert.Equal(width, panel.Children[columns - 1].Bounds.Right, 1);
            Assert.Equal(width, panel.Children[^1].Bounds.Right, 1);
            Assert.Equal(columns == 2 ? 56 : 0, panel.Children[^1].Bounds.Y, 1);
        }
    }
}
