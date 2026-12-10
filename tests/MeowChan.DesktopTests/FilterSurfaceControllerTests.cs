using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// The behaviour the archive and the media filter surfaces share. Controls without an Avalonia application or a window:
// the keyboard focus return needs a real TopLevel and stays with the native filter-surface smokes.
public sealed class FilterSurfaceControllerTests
{
    private static (FilterSurfaceController Controller, FilterToggleButton Toggle, Border Surface) Make(bool drivesVisibility, Func<bool>? ended = null, bool overlay = true)
    {
        FilterToggleButton toggle = new();
        Border surface = new() { IsVisible = false };
        return (new FilterSurfaceController(new Border(), toggle, surface, ended ?? (() => false), drivesVisibility, overlay), toggle, surface);
    }

    private static KeyEventArgs Key(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };

    [Fact]
    public void AnOverlayFollowsTheOverlayRevealAndAnInlineSectionDoesNot()
    {
        (_, _, Border overlay) = Make(drivesVisibility: true);
        Assert.Contains(OverlayReveal.StyleClass, overlay.Classes);
        (_, _, Border inline) = Make(drivesVisibility: true, overlay: false);
        Assert.DoesNotContain(OverlayReveal.StyleClass, inline.Classes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenItDrivesVisibilityTheToggleShowsAndHidesTheSurface(bool overlay)
    {
        (FilterSurfaceController controller, FilterToggleButton toggle, Border surface) = Make(drivesVisibility: true, overlay: overlay);
        Assert.False(controller.IsOpen);
        toggle.IsChecked = true;
        Assert.True(controller.IsOpen);
        Assert.True(surface.IsVisible);
        toggle.IsChecked = false;
        Assert.False(controller.IsOpen);
        Assert.False(surface.IsVisible);
    }

    [Fact]
    public void TheToggleIsTheControllersOwnButtonAndStartsClosed()
    {
        (FilterSurfaceController controller, FilterToggleButton toggle, _) = Make(drivesVisibility: true);
        Assert.Same(toggle, controller.Toggle);
        Assert.False(controller.IsOpen);
        Assert.NotEqual(true, toggle.IsChecked);
    }

    [Fact]
    public void WhenThePageBindsVisibilityTheControllerLeavesItAlone()
    {
        (_, FilterToggleButton toggle, Border surface) = Make(drivesVisibility: false);
        toggle.IsChecked = true;
        Assert.False(surface.IsVisible);
        surface.IsVisible = true;
        toggle.IsChecked = false;
        Assert.True(surface.IsVisible);
    }

    [Fact]
    public void AnEndedPageIgnoresTheToggle()
    {
        bool ended = false;
        (_, FilterToggleButton toggle, Border surface) = Make(drivesVisibility: true, () => ended);
        ended = true;
        toggle.IsChecked = true;
        Assert.False(surface.IsVisible);
    }

    [Fact]
    public void EscapeClosesTheSurfaceAndMarksTheKeyHandled()
    {
        (_, FilterToggleButton toggle, Border surface) = Make(drivesVisibility: true);
        toggle.IsChecked = true;
        KeyEventArgs escape = Key(Avalonia.Input.Key.Escape);
        surface.RaiseEvent(escape);
        Assert.True(escape.Handled);
        Assert.NotEqual(true, toggle.IsChecked);
        Assert.False(surface.IsVisible);
    }

    [Theory]
    [InlineData(Avalonia.Input.Key.Enter, KeyModifiers.None, false)]
    [InlineData(Avalonia.Input.Key.Escape, KeyModifiers.Shift, false)]
    [InlineData(Avalonia.Input.Key.Escape, KeyModifiers.Control, false)]
    [InlineData(Avalonia.Input.Key.Escape, KeyModifiers.None, true)]
    public void OnlyAPlainUnhandledEscapeCloses(Key key, KeyModifiers modifiers, bool alreadyHandled)
    {
        (_, FilterToggleButton toggle, Border surface) = Make(drivesVisibility: true);
        toggle.IsChecked = true;
        KeyEventArgs args = Key(key, modifiers);
        args.Handled = alreadyHandled;
        surface.RaiseEvent(args);
        Assert.True(toggle.IsChecked);
        Assert.True(surface.IsVisible);
        Assert.Equal(alreadyHandled, args.Handled);
    }

    [Fact]
    public void CloseUnchecksTheToggleWithOrWithoutFocusRestore()
    {
        (FilterSurfaceController controller, FilterToggleButton toggle, _) = Make(drivesVisibility: true);
        toggle.IsChecked = true;
        controller.Close(restoreFocus: true);
        Assert.NotEqual(true, toggle.IsChecked);
        toggle.IsChecked = true;
        controller.Close(restoreFocus: false);
        Assert.NotEqual(true, toggle.IsChecked);
    }

    [Fact]
    public void FocusWithinIsFalseWithoutAWindow()
    {
        (FilterSurfaceController controller, _, Border surface) = Make(drivesVisibility: true);
        Assert.False(controller.FocusWithin(surface));
        Assert.False(FilterSurfaceController.FocusWithin(surface, surface));
    }

    [Fact]
    public void TheOpenArchiveFilterSwitchesToAnOverlayWhenThreeRowsWouldNoLongerFit()
    {
        const double threeRowsAndPager = 340;
        Border filter = new() { MinHeight = 240, VerticalAlignment = VerticalAlignment.Top, ZIndex = 10, IsVisible = false };
        Border results = new();
        ArchiveFilterListLayout layout = new() { ReserveResultsHeight = _ => threeRowsAndPager };
        layout.Children.Add(filter);
        layout.Children.Add(results);
        layout.Children.Add(new Border { IsVisible = false });

        LayoutAt(660);
        Rect closed = results.Bounds;
        filter.IsVisible = true;
        LayoutAt(660);
        Assert.True(filter.Bounds.Bottom < results.Bounds.Top);
        Assert.True(results.Bounds.Height >= threeRowsAndPager);
        Assert.Equal(closed.Bottom, results.Bounds.Bottom);

        LayoutAt(460);
        Assert.Equal(new Rect(0, 0, 330, 460), results.Bounds);
        Assert.True(filter.Bounds.Intersects(results.Bounds));
        Assert.True(filter.ZIndex > results.ZIndex);

        LayoutAt(660);
        Assert.True(filter.Bounds.Bottom < results.Bounds.Top);
        filter.IsVisible = false;
        LayoutAt(660);
        Assert.Equal(closed, results.Bounds);

        void LayoutAt(double height)
        {
            Size size = new(330, height);
            layout.Measure(size);
            layout.Arrange(new Rect(size));
        }
    }

    [Fact]
    public void TheOpenArchiveFilterRecalculatesItsBudgetWhenResultRowsChangeAtTheSameSize() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = new() { ArchiveThreadPreviewSizePreference = Config.ArchiveThreadPreviewSizeMaximum };
            try
            {
                ArchiveFilterListLayout layout = page.FindControl<ArchiveFilterListLayout>("ArchiveFilterLayout")!;
                Border filter = page.FindControl<Border>("ArchiveFilterSurface")!;
                Border results = page.FindControl<Border>("ArchiveResultsSurface")!;
                // Fix the available size so a change of window or pane size cannot trigger a new measure.
                const double width = 800;
                Size available = new(width, layout.ReserveResultsHeight(width) + 160);
                page.ArchiveThreadPreviewSizePreference = Config.ArchiveThreadPreviewSizeMinimum;
                page.FindControl<FilterToggleButton>("ArchiveFilters")!.IsChecked = true;
                Assert.True(filter.IsVisible);
                Reflow();
                Reflow();
                Assert.True(layout.IsMeasureValid);
                Assert.True(filter.Bounds.Bottom < results.Bounds.Top);

                page.ArchiveThreadPreviewSizePreference = Config.ArchiveThreadPreviewSizeMaximum;
                Assert.False(layout.IsMeasureValid);
                Reflow();
                Assert.Equal(0, results.Bounds.Top);
                Assert.True(filter.Bounds.Intersects(results.Bounds));

                page.ArchiveLayoutPreference = "Table";
                Reflow();
                Assert.True(filter.Bounds.Bottom < results.Bounds.Top);

                page.ArchiveLayoutPreference = "List";
                Reflow();
                Assert.True(filter.Bounds.Intersects(results.Bounds));

                page.ArchiveThreadPreviewSizePreference = Config.ArchiveThreadPreviewSizeMinimum;
                Reflow();
                Assert.True(filter.Bounds.Bottom < results.Bounds.Top);

                void Reflow()
                {
                    layout.Measure(available);
                    layout.Arrange(new Rect(available));
                }
            }
            finally { page.EndLifetime(); }
        });
}
