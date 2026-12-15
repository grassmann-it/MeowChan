using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class CascadingMenuTests
{
    [Fact]
    public void ToolbarChoiceCascadesWithKeyboardAndCommitsToTheInlineSelector() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = new Fixture();
        MenuItem row = fixture.Menu.Row;
        MenuItem latest = Assert.IsType<MenuItem>(row.Items[0]);
        MenuItem all = Assert.IsType<MenuItem>(row.Items[1]);
        Assert.Equal("layers", MenuIcons.KeyOf(row));
        Assert.False(row.IsSubMenuOpen);
        Assert.True(all.IsChecked);
        Assert.Equal("All saved versions", row.GetValue(CascadingMenu.CurrentValueProperty));

        ContextGestures.KeyStroke(row, Key.Right, PhysicalKey.ArrowRight);
        Assert.True(row.IsSubMenuOpen);
        Assert.True(fixture.More.IsChecked == true);
        AssertSidePlacement(row, latest);
        ContextGestures.KeyStroke(latest, Key.Left, PhysicalKey.ArrowLeft);
        Assert.False(row.IsSubMenuOpen);
        Assert.True(row.IsFocused);

        ContextGestures.KeyStroke(row, Key.Right, PhysicalKey.ArrowRight);
        ContextGestures.KeyStroke(latest, Key.Enter, PhysicalKey.Enter);
        Assert.False(row.IsSubMenuOpen);
        Assert.True(fixture.More.IsChecked == true);
        Assert.Equal(0, fixture.Selector.SelectedIndex);
        Assert.True(latest.IsChecked);
        Assert.False(all.IsChecked);
        Assert.Equal("Last saved version", row.GetValue(CascadingMenu.CurrentValueProperty));

        fixture.Bar.Width = 800;
        ContextGestures.Settle(fixture.Window);
        Assert.True(fixture.More.IsChecked == true);
        Assert.Same(fixture.Menu, Assert.Single(fixture.Bar.OverflowHost!.Children));
        ContextGestures.KeyStroke(row, Key.Escape, PhysicalKey.Escape);
        ContextGestures.Settle(fixture.Window);
        Assert.Contains(fixture.Selector, fixture.Bar.DirectHost!.Children);
        Assert.False(fixture.More.IsChecked == true);
        Assert.Equal(0, fixture.Selector.SelectedIndex);
        Assert.Same(fixture.Selector, fixture.Window.FocusManager!.GetFocusedElement());
        ContextGestures.KeyStroke(fixture.Selector, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(1, fixture.Selector.SelectedIndex);
    });

    [Fact]
    public void HoverOpensWithDelayAndTheOpaqueSubmenuStaysOpenUnderThePointer() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = new Fixture();
        MenuItem row = fixture.Menu.Row;
        MovePointer(row);
        Assert.False(row.IsSubMenuOpen);
        await BooruTestSupport.WaitAsync(() => row.IsSubMenuOpen, "hover opens the submenu");

        MenuItem latest = Assert.IsType<MenuItem>(row.Items[0]);
        AssertSidePlacement(row, latest);
        Popup popup = Assert.Single(row.GetVisualDescendants().OfType<Popup>());
        Border surface = Assert.IsType<Border>(popup.Child);
        Assert.Equal(byte.MaxValue, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color.A);
        TopLevel parentRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(row));
        Point parentCenter = Assert.IsType<Point>(row.TranslatePoint(new Rect(row.Bounds.Size).Center, parentRoot));
        Visual hit = Assert.IsAssignableFrom<Visual>(parentRoot.InputHitTest(parentCenter));
        Assert.True(ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit));
        if (!ReferenceEquals(parentRoot, TopLevel.GetTopLevel(latest)))
            parentRoot.MouseMove(new Point(parentRoot.ClientSize.Width + 1, 16));
        MovePointer(latest);
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.True(row.IsSubMenuOpen);
        Assert.True(fixture.More.IsChecked == true);
        ContextGestures.Click(latest);
        Assert.Equal(0, fixture.Selector.SelectedIndex);
    });

    private static void AssertSidePlacement(MenuItem parent, MenuItem child)
    {
        TopLevel childRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(child));
        ContextGestures.Settle(childRoot);
        Popup popup = Assert.Single(parent.GetVisualDescendants().OfType<Popup>());
        Border surface = Assert.IsType<Border>(popup.Child);
        PixelPoint edge = parent.PointToScreen(new Point(parent.Bounds.Width, 0));
        PixelPoint surfaceStart = surface.PointToScreen(default);
        PixelPoint topLeft = child.PointToScreen(default);
        // The transparent margin accommodates the shadow. The opaque surface meets the parent row.
        Assert.InRange(surfaceStart.X - edge.X, -1, 1);
        Assert.InRange(topLeft.X - surfaceStart.X, 0,
            (int)Math.Ceiling((surface.Padding.Left + surface.BorderThickness.Left) * childRoot.RenderScaling) + 1);
        Assert.True(topLeft.X >= edge.X, $"Submenu x={topLeft.X} lies before the parent edge x={edge.X}.");
        Assert.InRange(Math.Abs(topLeft.Y - edge.Y), 0, 20);
    }

    private static void MovePointer(Control target)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(target));
        ContextGestures.Settle(root);
        var center = new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
        root.MouseMove(Assert.IsType<Point>(target.TranslatePoint(center, root)));
        ContextGestures.Settle(root);
    }

    private sealed class Fixture : IDisposable
    {
        internal ComboBox Selector { get; } = new()
        {
            ItemsSource = new[] { "Last saved version", "All saved versions" },
            SelectedIndex = 1,
            MinWidth = 250,
            Name = "Versions"
        };
        internal ActionToolBar Bar { get; } = new()
        {
            Width = 260,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };
        internal Window Window { get; }
        internal ToggleButton More => Bar.More!;
        internal CascadingMenu Menu => Assert.IsType<CascadingMenu>(Bar.OverflowPresentation(Selector));

        internal Fixture()
        {
            var pinned = new Button { Content = "Pinned", Width = 150 };
            ToolBar.SetOverflowMode(pinned, OverflowMode.Never);
            ToolBar.SetOverflowMode(Selector, OverflowMode.AsNeeded);
            Bar.Items.Add(pinned);
            Bar.Items.Add(Selector);
            Bar.UseOverflowChoices(Selector, () => "Versions", "layers");
            Window = new Window { Width = 1000, Height = 500, Content = Bar };
            Window.Show();
            ContextGestures.Settle(Window);
            ContextGestures.Click(More);
            var host = Assert.IsAssignableFrom<Panel>(Bar.OverflowHost);
            Assert.Same(Menu, Assert.Single(host.Children));
            Assert.DoesNotContain(host.GetVisualDescendants(), child => child is ComboBox or DropDownButton);
        }

        public void Dispose() => Window.Close();
    }
}
