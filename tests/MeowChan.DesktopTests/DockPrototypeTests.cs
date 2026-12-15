using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DockPrototypeTests
{
    [Theory]
    [InlineData(340, nameof(DockMode.AutoHide), nameof(DockMode.AutoHide))]
    [InlineData(899, nameof(DockMode.Rail), nameof(DockMode.AutoHide))]
    [InlineData(900, nameof(DockMode.Rail), nameof(DockMode.Pinned))]
    [InlineData(1040, nameof(DockMode.Rail), nameof(DockMode.Pinned))]
    [InlineData(1279, nameof(DockMode.Rail), nameof(DockMode.Pinned))]
    [InlineData(1280, nameof(DockMode.Pinned), nameof(DockMode.Pinned))]
    [InlineData(1440, nameof(DockMode.Pinned), nameof(DockMode.Pinned))]
    public void WidthBandsReserveImageRoomWithRightPriority(double width, string left, string right)
    {
        DockPlan plan = DockPlan.Fit(new Size(width, 720), DockWish.Default(DockEdge.Top),
            new(DockMode.Pinned, 480), new(DockMode.Pinned, 480), DockWish.Default(DockEdge.Bottom));

        Assert.Equal(left, plan.Left.Mode.ToString());
        Assert.Equal(right, plan.Right.Mode.ToString());
        Assert.True(width - plan.Right.Reserved - plan.Left.Reserved >= DockPlan.MinImageWidth);
        if (right == nameof(DockMode.Pinned)) Assert.Equal(480, plan.Right.Extent);
    }

    [Fact]
    public void FourEdgesKeepTheirRolesAndInspectorDoesNotFollowFilmstripBounds() => Show((window, host) =>
    {
        Border image = Find<Border>(host, "DockImage");
        Border left = Find<Border>(host, "DockLeft");
        Border right = Find<Border>(host, "DockRight");
        Border top = Find<Border>(host, "DockTop");
        Border bottom = Find<Border>(host, "DockBottom");
        Rect inspector = right.Bounds;

        Assert.All(new[] { top, left, right, bottom }, edge => Assert.True(edge.IsEffectivelyVisible));
        Assert.Equal(host.Bounds.Height, inspector.Height);
        Assert.Equal(0, inspector.Top);
        Assert.Equal(inspector.Left, bottom.Bounds.Right);
        Assert.Equal(left.Bounds.Right, bottom.Bounds.Left);
        Assert.Equal(top.Bounds.Bottom, image.Bounds.Top);
        Assert.Equal(bottom.Bounds.Top, image.Bounds.Bottom);

        host.SetWish(DockEdge.Bottom, host.GetWish(DockEdge.Bottom) with { Mode = DockMode.Hidden });
        Settle(window);
        Assert.False(bottom.IsEffectivelyVisible);
        Assert.False(Find<Button>(host, "DockBottomTrigger").IsEffectivelyVisible);
        Assert.False(Find<GridSplitter>(host, "DockBottomGrip").IsEffectivelyVisible);
        Assert.Equal(host.Bounds.Height, image.Bounds.Bottom);
        Assert.Equal(inspector, right.Bounds);
    });

    [Fact]
    public void NarrowAndLowLayoutDoesNotWriteBackClampedWishes() => Show((window, host) =>
    {
        DockWish tallFilm = new(DockMode.Pinned, 200);
        DockWish wideInspector = new(DockMode.Pinned, 440);
        host.SetWish(DockEdge.Bottom, tallFilm);
        host.SetWish(DockEdge.Right, wideInspector);
        Settle(window);
        Border image = Find<Border>(host, "DockImage");

        Resize(window, 1040, 280);
        Assert.Equal(DockMode.Rail, host.Plan.Left.Mode);
        Assert.Equal(DockMode.Pinned, host.Plan.Right.Mode);
        Assert.Equal(DockMode.Pinned, host.Plan.Top.Mode);
        Assert.Equal(DockMode.Pinned, host.Plan.Bottom.Mode);
        Assert.Equal(280 - DockPlan.MinImageHeight - host.Plan.Top.Reserved, host.Plan.Bottom.Extent);
        Assert.Equal(DockPlan.MinImageHeight, image.Bounds.Height);
        Assert.Equal(tallFilm, host.GetWish(DockEdge.Bottom));
        GridSplitter filmGrip = Find<GridSplitter>(host, "DockBottomGrip");
        Assert.True(filmGrip.Focus(NavigationMethod.Tab));
        Press(window, Key.Up, PhysicalKey.ArrowUp); // At the responsive limit: no preference write.
        Assert.Equal(tallFilm, host.GetWish(DockEdge.Bottom));

        double lowHeight = DockPlan.MinImageHeight + DockPlan.Minimum(DockEdge.Top) - 1;
        Resize(window, 340, lowHeight);
        Assert.Equal(DockMode.AutoHide, host.Plan.Right.Mode);
        Assert.Equal(DockMode.Hidden, host.Plan.Bottom.Mode);
        Assert.Equal(DockMode.AutoHide, host.Plan.Top.Mode);
        Assert.Equal(new Rect(0, 0, 340, lowHeight), image.Bounds);
        Assert.Same(image, window.FocusManager!.GetFocusedElement());
        Button inspector = Find<Button>(host, "DockRightTrigger");
        Border right = Find<Border>(host, "DockRight");
        Assert.True(inspector.Focus(NavigationMethod.Tab));
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(right.IsEffectivelyVisible);
        Assert.Equal(image.Bounds, right.Bounds);
        Assert.Equal(wideInspector, host.GetWish(DockEdge.Right));

        Resize(window, 1440, 720);
        Assert.Equal(DockMode.Pinned, host.Plan.Left.Mode);
        Assert.Equal(440, right.Bounds.Width);
        Assert.Equal(200, Find<Border>(host, "DockBottom").Bounds.Height);
        Assert.Same(Find<GridSplitter>(host, "DockRightGrip"), window.FocusManager.GetFocusedElement());
    });

    [Fact]
    public void AutoHideOverlaysOnHoverButRailRequiresActivationAndEscapeRestoresFocus() => Show((window, host) =>
    {
        Resize(window, 1040, 720);
        host.SetWish(DockEdge.Right, new(DockMode.AutoHide, 360));
        Settle(window);
        Border image = Find<Border>(host, "DockImage");
        Border left = Find<Border>(host, "DockLeft");
        Border right = Find<Border>(host, "DockRight");
        Button rail = Find<Button>(host, "DockLeftTrigger");
        Button autoHide = Find<Button>(host, "DockRightTrigger");
        Button close = Find<Button>(host, "DockRightClose");
        Rect canvas = image.Bounds;

        window.MouseMove(PointInWindow(rail, window));
        Settle(window);
        Assert.False(left.IsEffectivelyVisible);
        Assert.True(rail.Focus(NavigationMethod.Tab));
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(left.IsEffectivelyVisible);
        Assert.Equal(canvas, image.Bounds);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(left.IsEffectivelyVisible);
        Assert.Same(rail, window.FocusManager!.GetFocusedElement());

        Point tab = PointInWindow(autoHide, window);
        Point outside = PointInWindow(image, window);
        window.MouseMove(tab);
        Settle(window);
        Assert.True(right.IsEffectivelyVisible);
        Assert.Same(rail, window.FocusManager.GetFocusedElement());
        Assert.Equal(canvas, image.Bounds);
        window.MouseMove(outside);
        Settle(window);
        Assert.False(right.IsEffectivelyVisible);

        window.MouseMove(tab);
        Settle(window);
        Assert.True(close.Focus(NavigationMethod.Tab));
        window.MouseMove(outside);
        Settle(window);
        Assert.True(right.IsEffectivelyVisible);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(right.IsEffectivelyVisible);
        Assert.Same(autoHide, window.FocusManager.GetFocusedElement());
    });

    [Fact]
    public void GripsDragResetAndUseOnlyTheirAxisWithoutTakingMacOsChords() => Show((window, host) =>
    {
        GridSplitter right = Find<GridSplitter>(host, "DockRightGrip");
        GridSplitter bottom = Find<GridSplitter>(host, "DockBottomGrip");
        double startWidth = host.GetWish(DockEdge.Right).Extent;
        List<(KeyModifiers Modifiers, bool Handled)> leftArrows = [];
        host.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Left) leftArrows.Add((e.KeyModifiers, e.Handled));
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Assert.True(right.Focus(NavigationMethod.Tab));
        Press(window, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Meta);
        Press(window, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Press(window, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal(startWidth, host.GetWish(DockEdge.Right).Extent);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(startWidth + WorkspaceMetrics.Space8, host.GetWish(DockEdge.Right).Extent);
        Assert.Equal(new[] { (KeyModifiers.Meta, false), (KeyModifiers.Alt, false),
            (KeyModifiers.Control, false), (KeyModifiers.None, true) }, leftArrows);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.NotSame(right, window.FocusManager!.GetFocusedElement());

        Assert.True(bottom.Focus(NavigationMethod.Tab));
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(DockWish.Default(DockEdge.Bottom).Extent + WorkspaceMetrics.Space8, host.Plan.Bottom.Extent);

        Point grip = PointInWindow(right, window);
        window.MouseDown(grip, MouseButton.Left);
        window.MouseMove(grip - new Vector(32, 0), RawInputModifiers.LeftMouseButton);
        Settle(window);
        window.MouseMove(grip - new Vector(48, 0), RawInputModifiers.LeftMouseButton);
        Settle(window);
        window.MouseUp(grip - new Vector(48, 0), MouseButton.Left);
        Assert.Equal(startWidth + WorkspaceMetrics.Space8 + 48, host.GetWish(DockEdge.Right).Extent);

        Point resizedGrip = PointInWindow(right, window);
        window.MouseDown(resizedGrip, MouseButton.Left);
        window.MouseUp(resizedGrip, MouseButton.Left);
        window.MouseDown(resizedGrip, MouseButton.Left);
        window.MouseUp(resizedGrip, MouseButton.Left);
        Settle(window);
        Assert.Equal(DockWish.Default(DockEdge.Right), host.GetWish(DockEdge.Right));
    }, macOS: true);

    [Fact]
    public void PlaceholderAndAccessibleTextsAreAvailableInAllBundledLanguagesAndSwitchLive() => Show((window, host) =>
    {
        Resize(window, 1040, 720);
        Button rail = Find<Button>(host, "DockLeftTrigger");
        string[] codes = ["en", "de", .. Texts.BundledPackCodes()];
        Assert.Equal(12, codes.Length);
        foreach (string code in codes)
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            foreach (string key in new[] { "media.filters", "archive.filter.source", "detail.post",
                         "gallery.layout.filmstrip", "import.kind.image", "gallery.layout.reset", "action.close" })
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{code}: {key}");
            Assert.Equal(Texts.Own("archive.filter.source"), AutomationProperties.GetName(rail));
            Assert.Equal(DockMode.Rail, host.Plan.Left.Mode);
        }
    });

    private static T Find<T>(DockHost host, string name) where T : Control =>
        Assert.Single(host.GetVisualDescendants().OfType<T>(), element => element.Name == name);

    private static Point PointInWindow(Control control, Window window) =>
        control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Settle(window);
    }

    private static void Resize(Window window, double width, double height)
    {
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Show(Action<Window, DockHost> exercise, bool macOS = false) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: macOS);
        DockHost host = new();
        Window window = new() { Content = host, Width = 1440, Height = 720 };
        try
        {
            window.Show();
            Settle(window);
            exercise(window, host);
        }
        finally { window.Close(); }
    });
}
