using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

internal static partial class GalleryToolbarLayoutChecks
{
    private static async Task RequireLayoutMenuAsync(MainWindow window, GalleryViewer viewer, string tag, string output)
    {
        bool onBar = viewer.CurrentWorkView == MeowChan.Desktop.WorkViews.WorkView.Advanced
            && viewer.Bounds.Width >= GalleryChromePlan.CompactWidth;
        Button layout = viewer.LayoutButton;
        Require(layout.IsEffectivelyVisible == onBar, tag + ": View visibility disagrees with the toolbar plan.");
        Require(!onBar || layout.Focusable && layout.IsTabStop, tag + ": View is missing its tab stop.");
        Require(viewer.Focus(NavigationMethod.Tab), tag + ": the picture could not take keyboard focus.");
        KeyGesture gesture = CommandBindings.Gesture(GalleryLayoutMenu.OpenCommandId)
            ?? throw new InvalidOperationException("The Gallery View shortcut is unbound.");
        PressKey(viewer, gesture.Key, gesture.KeyModifiers);

        ViewFlyout view = viewer.GalleryView;
        Button anchor = onBar ? layout : viewer.OverflowButton;
        await UntilAsync(() => view.IsOpen && view.Surface.IsEffectivelyVisible && view.Surface.Bounds.Height > 0);
        Require(ReferenceEquals(view.Flyout.Target, anchor), tag + ": the View shortcut used the wrong anchor.");
        Require(view.Model.Groups.Select(group => group.TitleKey).SequenceEqual(["view.show", "view.arrange", "view.playback"]),
            tag + ": View has missing or out-of-order groups.");
        Require(GalleryLayoutMenu.RowIds.All(id => view.EditorOf(id) is { IsEffectivelyVisible: true }),
            tag + ": a gallery layout option is missing.");
        CaptureLayoutPopup(viewer, Path.Combine(output, $"smoke-gallery-layout-{tag}-flyout.png"));

        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        Border tools = Find<Border>(viewer, "GalleryOverlayControls");
        GalleryLayoutChoice before = viewer.LayoutChoice(GalleryChromeMode.View);
        Require(info.IsVisible && tools.IsVisible, tag + ": the info line or the tools were hidden at the start.");
        var showInfo = (ToggleSwitch)view.EditorOf(GalleryLayoutMenu.InfoId)!;
        showInfo.Focus(NavigationMethod.Tab);
        PressKey(showInfo, Key.Space);
        await LayoutAsync(window);
        Require(view.IsOpen && !info.IsVisible && tools.IsVisible && viewer.LayoutChoice(GalleryChromeMode.View) == before with { Info = false },
            tag + ": the info switch did not change just the info line and keep View open.");
        Require(showInfo.IsChecked == false && showInfo.IsKeyboardFocusWithin, tag + ": the info switch lost its state or focus.");
        PressKey(showInfo, Key.Space);
        await LayoutAsync(window);
        Require(info.IsVisible && viewer.LayoutChoice(GalleryChromeMode.View) == before, tag + ": the info line did not return.");
        PressKey(showInfo, Key.Escape);
        await UntilAsync(() => !view.IsOpen && window.FocusManager?.GetFocusedElement() == anchor);

        StackPanel dock = Find<StackPanel>(viewer, "GalleryDock");
        Require(!viewer.IsFreeDockArea(viewer.OverflowButton, dock) && !viewer.IsFreeDockArea(Find<Button>(viewer, "GalleryNext"), dock),
            tag + ": a button counts as free dock area.");
        Require(viewer.IsFreeDockArea(info, dock), tag + ": the info line is not free dock area.");
        if (!onBar)
        {
            viewer.SetOverflowOpen(true);
            await UntilAsync(() => viewer.OverflowViewButton.IsEffectivelyVisible);
            Click(viewer.OverflowViewButton);
            await UntilAsync(() => view.IsOpen && !viewer.IsOverflowOpen);
        }
        else
        {
            viewer.ModeViewButton.Focus();
            PressKey(viewer.ModeViewButton, Key.F10, KeyModifiers.Shift);
            await UntilAsync(() => view.IsOpen);
        }

        GalleryLayoutChoice? replaced = null;
        void Reset(GalleryChromeMode mode, GalleryLayoutChoice previous) => replaced = previous;
        viewer.LayoutResetPerformed += Reset;
        var showTools = (ToggleSwitch)view.EditorOf(GalleryLayoutMenu.ToolsId)!;
        showTools.Focus(NavigationMethod.Tab);
        PressKey(showTools, Key.Space);
        await LayoutAsync(window);
        Require(!Find<Control>(viewer, "GalleryZoomTools").IsVisible && viewer.LayoutChoice(GalleryChromeMode.View).Tools == false,
            tag + ": the tools switch did not hide the tools.");
        Click((Button)view.EditorOf(GalleryLayoutMenu.ResetId)!);
        await UntilAsync(() => !view.IsOpen);
        viewer.LayoutResetPerformed -= Reset;
        await LayoutAsync(window);
        Require(replaced == before with { Tools = false } && viewer.LayoutChoice(GalleryChromeMode.View) == GalleryLayoutChoice.Default
            && Find<Control>(viewer, "GalleryZoomTools").IsVisible && info.IsVisible,
            tag + ": Reset view did not restore the layout or report the previous choice for undo.");
        viewer.ChangeLayoutChoice(GalleryChromeMode.View, replaced!);
        await LayoutAsync(window);
        Require(!Find<Control>(viewer, "GalleryZoomTools").IsVisible, tag + ": undo did not restore the choice.");
        viewer.ResetLayout(GalleryChromeMode.View);
        await LayoutAsync(window);
    }

    private static void CaptureLayoutPopup(GalleryViewer viewer, string path)
    {
        if (viewer.LayoutFlyout.Popup.Child is not Control surface) return;
        double scale = TopLevel.GetTopLevel(surface)?.RenderScaling ?? 1;
        Size size = surface.Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return;
        using Avalonia.Media.Imaging.RenderTargetBitmap bitmap = new(new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)),
            new Vector(96 * scale, 96 * scale));
        bitmap.Render(surface);
        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        Console.WriteLine("SMOKE popup render " + path);
    }
}
