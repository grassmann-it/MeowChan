using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SeparatorHairlineQuickWinTests
{
    [Fact]
    public void BothSeparatorsDrawOnePhysicalPixelCenteredInTheirSlots() => WithSeparators(borderOnly: false, (window, panel, header) =>
    {
        (double Scale, double Width)[] cases = [(1, 1), (1.25, 0.8), (1.5, 1d / 1.5), (2, 0.5)];
        foreach (var (scale, width) in cases)
        {
            window.SetRenderScaling(scale);
            Layout(window);
            Assert.Equal(scale, window.RenderScaling);
            Assert.Equal(width, DesignTokenContract.PhysicalHairlineDip(scale));

            Control mark = GroupMark(panel);
            Rect slot = Assert.Single(panel.GroupSeparators);
            Assert.Equal(ActionToolBarPanel.GroupSeparatorThickness, slot.Width);
            Rect toolbarLine = DrawnLine(mark).Geometry!.Bounds;
            AssertLine(toolbarLine, slot.X + (slot.Width - width) / 2, slot.Y, width, slot.Height, scale);

            Rect headerLine = DrawnLine(header).Geometry!.Bounds;
            double headerX = header.SeparatorX!.Value + (HeaderBar.SeparatorThickness - width) / 2;
            AssertLine(headerLine, headerX, 0, width, header.SeparatorHeight, scale);
        }
    });

    [Theory]
    [InlineData(false, "#24ECECEE", "#241D1C1A")]
    [InlineData(true, "#303037", "#948A7D")]
    public void BothSeparatorsFollowTheLiveThemeWithOrWithoutTheLineToken(bool borderOnly, string dark, string light) =>
        WithSeparators(borderOnly, (window, panel, header) =>
        {
            Control mark = GroupMark(panel);
            foreach (var (theme, color) in new[] { (ThemeVariant.Dark, dark), (ThemeVariant.Light, light), (ThemeVariant.Dark, dark) })
            {
                window.RequestedThemeVariant = theme;
                Assert.Equal(theme, panel.ActualThemeVariant);
                Assert.Equal(theme, header.ActualThemeVariant);
                Assert.Equal(Color.Parse(color), LineColor(mark));
                Assert.Equal(Color.Parse(color), LineColor(header));
            }
        });

    private static void WithSeparators(bool borderOnly, Action<Window, ActionToolBarPanel, HeaderBar> exercise) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ActionToolBar toolbar = new();
            Button first = new() { Width = 48, Height = 32 };
            Button second = new() { Width = 48, Height = 32 };
            ActionToolBar.SetGroup(second, 1);
            toolbar.Items.Add(first);
            toolbar.Items.Add(second);
            HeaderBar header = HeaderBar.Create(new Border { Width = 48, Height = 32 }, new Border { Height = 32 });
            Window window = new()
            {
                Width = 480,
                Height = 200,
                RequestedThemeVariant = ThemeVariant.Dark,
                Content = new StackPanel { Orientation = Orientation.Vertical, Children = { toolbar, header } },
            };
            try
            {
                if (borderOnly)
                {
                    var styles = Application.Current!.Styles;
                    var workspace = styles.OfType<StyleInclude>().Single(style =>
                        style.Source == new Uri("avares://MeowChan/Desktop/WorkspaceStyles.axaml"));
                    styles.Remove(workspace);
                    window.Resources.ThemeDictionaries[ThemeVariant.Dark] = new ResourceDictionary
                        { ["Workspace.Border"] = new SolidColorBrush(Color.Parse("#303037")) };
                    window.Resources.ThemeDictionaries[ThemeVariant.Light] = new ResourceDictionary
                        { ["Workspace.Border"] = new SolidColorBrush(Color.Parse("#948A7D")) };
                }

                window.Show();
                Layout(window);
                exercise(window, Assert.IsType<ActionToolBarPanel>(toolbar.DirectHost), header);
            }
            finally { window.Close(); }
        });

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Control GroupMark(ActionToolBarPanel panel) =>
        Assert.Single(panel.GetVisualChildren().OfType<Control>(), child => !panel.Children.Contains(child));

    private static GeometryDrawing DrawnLine(Control control)
    {
        DrawingGroup drawing = new();
        using (DrawingContext context = drawing.Open()) control.Render(context);
        DrawingGroup aliased = Assert.IsType<DrawingGroup>(Assert.Single(drawing.Children));
        return Assert.IsType<GeometryDrawing>(Assert.Single(aliased.Children));
    }

    private static Color LineColor(Control control) => Assert.IsAssignableFrom<ISolidColorBrush>(DrawnLine(control).Brush).Color;

    private static void AssertLine(Rect line, double x, double y, double width, double height, double scale)
    {
        Assert.Equal(x, line.X, 5);
        Assert.Equal(y, line.Y, 5);
        Assert.Equal(width, line.Width, 5);
        Assert.Equal(height, line.Height, 5);
        Assert.Equal(1, line.Width * scale, 5);
    }
}
