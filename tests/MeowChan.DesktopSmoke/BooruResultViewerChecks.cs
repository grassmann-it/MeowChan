using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

// Part of booru-workbench: in-memory PNG fixtures and ports only, no live network or local originals.
internal static partial class BooruResultViewerChecks
{
    internal static async Task RunAsync(Window owner)
    {
        await BooruPreviewDecodeChecks.RunAsync(owner);
        BooruUiHarness h = new();
        h.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("701"), BooruUiFixtures.Post("702"),
                BooruUiFixtures.Post("703", BooruOriginalAccess.Restricted, tags: [], preview: false))));
        using BooruWorkbenchModel model = new(h.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        Window host = new() { Content = view, Width = 1000, Height = 760 };
        BooruResultViewerWindow? viewer = null;
        try
        {
            host.Show(owner);
            await view.ActivateAsync();
            view.ShowQuery("cat");
            await model.Search.SubmitAsync();
            await Program.WaitUntilAsync(() => model.Search.View.Rows.Count(row => row.Preview == BooruPreviewState.Ready) == 2);
            await SmokeDispatcher.SettleAsync();
            // "Open in gallery" is the inline view now; the window is its "Open in new window" button (here called directly).
            Require(view.OpenResultViewer("701"), "The preview window did not open.");
            viewer = host.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            await Program.WaitUntilAsync(() => Find<Image>(viewer, "GalleryImage").Source is Bitmap);
            Image image = Find<Image>(viewer, "GalleryImage");
            await Program.WaitUntilAsync(() => image.Bounds.Width > 112 && image.Bounds.Height > 112,
                () => "The viewer did not enlarge the card preview: image=" + image.Bounds + ", window=" + viewer.Bounds);
            string[] localTools = viewer.GetVisualDescendants().OfType<Control>().Where(control => control.Name is
                "GalleryDock" or "GalleryOverlayFooter" or "GalleryOverlayControls" or "GalleryFilmstrip" or "GalleryClose")
                .Select(control => control.Name!).ToArray();
            Require(localTools.Length == 0, "Local-original gallery tools leaked into the Booru preview: " + string.Join(", ", localTools));
            Require(h.Queue.Loads.Count == 0 && h.Search.Requests == 1 && h.Previews.Requests == 2,
                "Opening the preview fetched an original or repeated a provider request.");
            Require(Find<TextBlock>(viewer, "BooruViewerItemStepperValue").Text == "1/3"
                && Find<Button>(viewer, "BooruViewerOpenPost").IsVisible
                && Find<Button>(viewer, "BooruViewerFullscreen").IsVisible
                && Find<BooruGalleryTags>(viewer, "BooruGalleryTags").GetVisualDescendants()
                    .OfType<SelectableTextBlock>().Any(tags => tags.Text!.Contains("cat")
                        && AutomationProperties.GetName(tags)!.Contains(Texts.T("booru.ui.tagCategory.General"))),
                "The popout is missing the shared position, actions or read-only source tags.");
            ToggleButton tagToggle = Find<ToggleButton>(viewer, "BooruViewerTagsToggle");
            BooruGalleryTags dock = Find<BooruGalleryTags>(viewer, "BooruGalleryTags");
            Control stage = Find<Control>(viewer, "GalleryViewport");
            Require(tagToggle.IsChecked == true && dock.IsEffectivelyVisible && dock.Bounds.Width == 224,
                "The tagged preview did not open with its source-tag dock.");
            double dockedWidth = stage.Bounds.Width;
            Require(dock.Focus(), "The source tags are not keyboard reachable.");
            Send(dock, Key.Down);
            Require(viewer.CurrentPostId == "701", "Scrolling source tags advanced the image.");
            Click(tagToggle);
            await SmokeDispatcher.SettleAsync();
            Require(tagToggle.IsChecked == false && !dock.IsEffectivelyVisible && stage.Bounds.Width > dockedWidth
                && TopLevel.GetTopLevel(stage)?.FocusManager?.GetFocusedElement() is GalleryViewer,
                "Closing the tag dock did not free the image area and return focus.");
            Click(tagToggle);
            await SmokeDispatcher.SettleAsync();
            Require(dock.IsEffectivelyVisible, "The source tags did not reopen.");
            Send(image, Key.F);
            Require(viewer.WindowState == WindowState.Normal, "Plain F must retain its gallery meaning.");
            Send(image, Key.F11);
            await Program.WaitUntilAsync(() => viewer.WindowState == WindowState.FullScreen,
                () => $"F11 did not enter fullscreen. Viewer state: {viewer.WindowState}.");
            Send(image, Key.F11);
            await Program.WaitUntilAsync(() => viewer.WindowState == WindowState.Normal,
                () => $"F11 did not leave fullscreen. Viewer state: {viewer.WindowState}.");
            await SmokeDispatcher.SettleAsync();
            var screen = viewer.Screens.ScreenFromWindow(viewer) ?? throw new InvalidOperationException("The open viewer has no screen.");
            viewer.Width = Math.Max(viewer.MinWidth, viewer.Width - 64);
            viewer.Height = Math.Max(viewer.MinHeight, viewer.Height - 48);
            viewer.Position = new PixelPoint(screen.WorkingArea.X, viewer.Position.Y);
            await SmokeDispatcher.SettleAsync();

            Send(image, Key.Space);
            Require(Find<CheckBox>(viewer, "BooruViewerSelect").IsChecked == true, "Space did not select the image.");
            Send(image, Key.Right);
            Require(viewer.CurrentPostId == "702" && Find<CheckBox>(viewer, "BooruViewerSelect").IsChecked == false,
                "Right did not advance independently of selection.");
            Send(image, Key.Enter);
            Send(image, Key.Left);
            Require(viewer.CurrentPostId == "701" && Find<CheckBox>(viewer, "BooruViewerSelect").IsChecked == true,
                "Selection was not retained when returning to the first image.");
            Send(image, Key.Left);
            Require(viewer.CurrentPostId == "701", "Previous wrapped past the first result.");
            Send(image, Key.Home);
            Send(image, Key.Down);
            Send(image, Key.E, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            await Program.WaitUntilAsync(() => h.Queue.Loads.Count == 1);
            Require(h.Queue.Loads.Single().PostId == "702", "The download key targeted a different image or the whole selection.");
            await Program.WaitUntilAsync(() => !Find<Button>(viewer, "BooruViewerDownload").IsEnabled);
            Send(image, Key.E, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            Require(h.Queue.Loads.Count == 1, "Queued original was admitted twice.");
            Send(image, Key.End);
            Require(viewer.CurrentPostId == "703" && !Find<Button>(viewer, "BooruViewerDownload").IsEnabled,
                "Restricted original was downloadable.");
            Require(!tagToggle.IsEffectivelyVisible && !dock.IsEffectivelyVisible,
                "A result without source tags retained the tag dock or its toggle.");
            Send(image, Key.Right);
            Require(viewer.CurrentPostId == "703", "Next wrapped past the last result.");
            await SmokeDispatcher.SettleAsync();
            Require(Find<Image>(viewer, "GalleryImage").Source == null, "Missing preview retained the previous image.");
            Size? frame = viewer.FrameSize;
            Size minimum = new(viewer.MinWidth, viewer.MinHeight);
            Send(viewer, Key.Escape);
            await viewer.Cleanup;
            await SmokeDispatcher.SettleAsync();
            Require(!viewer.IsVisible && Find<CheckBox>(view, "BooruSelect:701").IsChecked == true
                && Find<CheckBox>(view, "BooruSelect:702").IsChecked == true,
                "Escape did not close or selection was lost from the result cards.");
            Require(host.FocusManager?.GetFocusedElement() is Control { Name: "BooruResult:703" },
                "Closing did not restore focus to the browsed result.");
            var remembered = viewer.NormalBounds ?? throw new InvalidOperationException("Closing lost the viewer's normal bounds.");
            // A moved window can touch the work-area edge. Reopening reserves the same screen margin as other dialogs.
            var restoreScreen = host.Screens.ScreenFromPoint(remembered.Position) ?? screen;
            var expected = DialogFit.Compute(remembered.Size, frame, minimum, restoreScreen.WorkingArea, restoreScreen.Scaling, remembered.Position);
            Send(Find<Border>(view, "BooruResult:701"), Key.Enter);
            Require(view.ResultView == BooruResultView.Gallery && view.Gallery.CurrentPostId == "701", "Card Enter did not open the inline gallery.");
            Button more = Find<Button>(view, "BooruGalleryActions");
            Click(more);
            ContextMenu menu = more.ContextMenu ?? throw new InvalidOperationException("The post actions did not open.");
            MenuItem openWindow = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "BooruGalleryOpenWindow");
            openWindow.Command!.Execute(null);
            menu.Close();
            viewer = host.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            await SmokeDispatcher.SettleAsync();
            await Program.WaitUntilAsync(() => viewer.NormalBounds == (expected.Client, expected.Position),
                () => $"Reopening lost the popout's normal bounds. Saved {remembered}, expected {expected}, restored {viewer.NormalBounds}.");
            Require(Find<CheckBox>(viewer, "BooruViewerSelect").IsChecked == true, "Card Enter did not reopen with per-image selection.");
            Click(Find<Button>(viewer, "BooruViewerDownload"));
            await Program.WaitUntilAsync(() => h.Queue.Loads.Count == 2);
            Require(h.Queue.Loads.Last().PostId == "701", "Download button did not target the displayed result.");
            host.Content = null;
            await viewer.Cleanup;
            Require(!viewer.IsVisible, "Detaching the Booru page left a viewer alive.");
            Console.WriteLine("SMOKE BOORU VIEWER PASS: enlarged preview, navigation, selection, exact downloads, restrictions, Escape/focus and detach cleanup; fixtures only.");
        }
        finally
        {
            viewer?.Close();
            if (viewer != null) await viewer.Cleanup;
            host.Content = null;
            host.Close();
        }
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Send(Control source, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = source, Key = key, KeyModifiers = modifiers });
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
