using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

// Root dispatch only: MEOWCHAN_GALLERY_TOOLBAR_ONLY. A real main-window gallery with a decoded picture and a post is
// captured at the GL5 threshold matrix (760, 1099, 1100 and 1440 DIP) in both themes, with the post panel closed and open.
internal static partial class GalleryToolbarLayoutChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static readonly ResourceId Resource = new("toolbar-fixture", "g", "77");

    internal static async Task RunAsync(MainWindow window)
    {
        string root = Path.Combine(window.SessionHost.ProfileDirectory, "gallery-toolbar-fixture");
        string language = Texts.Language;
        ThemeVariant theme = Application.Current!.RequestedThemeVariant ?? ThemeVariant.Default;
        Size originalSize = window.ClientSize;
        ShortcutBindingsSection originalBindings = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(originalBindings.Set(GalleryLayoutMenu.OpenCommandId, [ShortcutGesture.Parse("Primary+Shift+J")]));
            Texts.SetLanguage("en");
            GalleryEntry first = await EntryAsync(Path.Combine(root, "one"), "first.png", "1", "81", 0);
            GalleryEntry second = await EntryAsync(Path.Combine(root, "two"), "second.png", "2", "82", 1);
            await window.OpenMediaGalleryLaidOutAsync([first, second], first.EntryKey);
            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await UntilAsync(() => host.Content is GalleryViewer);
            GalleryViewer viewer = (GalleryViewer)host.Content!;
            await UntilAsync(() => Find<Image>(viewer, "GalleryImage").Source is Bitmap);
            string output = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_TOOLBAR_OUTPUT") ?? AppContext.BaseDirectory;
            GalleryViewerState start = viewer.CaptureState();
            // GL6: a saved rating is confirmed in the status segment of the info line: a polite live region that fades out after the dwell time.
            viewer.StatusDwellMs = Config.GalleryStatusDwellMsMinimum;
            viewer.ConfirmRatingSaved();
            TextBlock ratingSaved = Find<TextBlock>(viewer, "GalleryRatingSaved");
            Require(ratingSaved.IsEffectivelyVisible && ratingSaved.Text == Texts.T("gallery.rating.saved")
                && Avalonia.Automation.AutomationProperties.GetLiveSetting(ratingSaved) == Avalonia.Automation.AutomationLiveSetting.Polite,
                "The rating confirmation is not shown as a polite live region.");
            await UntilAsync(() => !ratingSaved.IsVisible);
            viewer.StatusDwellMs = Config.GalleryStatusDwellMsDefault;
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach ((int width, int height) in new[] { (760, 500), (800, 600), (1099, 500), (1100, 920), (1280, 920), (1440, 920), (1920, 1080) })
            foreach (string lang in new[] { "en", "de" })
            {
                Application.Current.RequestedThemeVariant = variant;
                Texts.SetLanguage(lang);
                window.WindowState = WindowState.Normal; window.Width = width; window.Height = height;
                await UntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
                await LayoutAsync(window);
                string tag = $"{width}x{height}-{variant}-{lang}".ToLowerInvariant();
                if (Find<Border>(viewer, "GalleryContext").IsVisible) Click(Find<Button>(viewer, "GalleryToggleContext"));
                viewer.SetOverflowOpen(false);
                // Tab reveals the auto-hidden overlay, including when resizing did not create pointer activity.
                Require(viewer.Focus(), $"{tag}: the gallery could not take focus to reveal its controls.");
                PressKey(viewer, Key.Tab);
                await LayoutAsync(window);
                RequireToolbar(viewer, tag);
                if (tag == "760x500-dark-en") await RequireToolbarMoreActivationAsync(window, viewer);
                Report(viewer, window, tag + "-closed");
                Program.CaptureWindow(window, $"smoke-gallery-toolbar-{tag}-closed.png", output);

                // The post panel never replaces the picture; below 900 dip it lies over it and leaves a strip.
                Click(Find<Button>(viewer, "GalleryToggleContext"));
                await UntilAsync(() => Find<Border>(viewer, "GalleryContext").IsVisible);
                await LayoutAsync(window);
                Grid viewport = Find<Grid>(viewer, "GalleryViewport");
                Border post = Find<Border>(viewer, "GalleryContext");
                Require(viewport.IsVisible && viewport.Bounds.Width >= 300 && viewport.Bounds.Height >= 200,
                    $"{tag}: the post panel left the picture too little room: {viewport.Bounds.Size}.");
                bool narrow = viewer.Bounds.Width < GalleryViewer.CompactPostWidth;
                Require(viewer.IsContextOverPicture == narrow, $"{tag}: post panel placement does not follow the width.");
                double strip = narrow ? viewport.Bounds.Width - post.Bounds.Width - 24 : viewport.Bounds.Width;
                Require(strip >= 280, $"{tag}: only {strip} dip of the picture stay free beside the post panel.");
                Report(viewer, window, tag + "-post");
                RequirePostPanelChrome(viewer, tag, width);
                Program.CaptureWindow(window, $"smoke-gallery-toolbar-{tag}-post.png", output);
                Click(Find<Button>(viewer, "GalleryToggleContext"));
                await LayoutAsync(window);
                Require(!viewer.IsFooterSurfaceOpaque, $"{tag}: the footer stays opaque after the post panel closed.");

                await OpenOverflowFromPictureAsync(window, viewer);
                RequireOverflow(viewer);
                CapturePopup(viewer, Path.Combine(output, $"smoke-gallery-toolbar-{tag}-menu.png"));
                Program.CaptureWindow(window, $"smoke-gallery-toolbar-{tag}-menu-window.png", output);
                // Down moves through the rows (even over the playback choice), Escape returns focus to the picture.
                IInputElement? firstRow = TopLevel.GetTopLevel(viewer.OverflowMenuContent)!.FocusManager!.GetFocusedElement();
                PressKey((Control)firstRow!, Key.Down);
                Require(!ReferenceEquals(firstRow, TopLevel.GetTopLevel(viewer.OverflowMenuContent)!.FocusManager!.GetFocusedElement()),
                    "Down did not move through the menu rows.");
                for (int step = 0; step < 12; step++)
                {
                    Control current = (Control)TopLevel.GetTopLevel(viewer.OverflowMenuContent)!.FocusManager!.GetFocusedElement()!;
                    PressKey(current, Key.Down);
                }
                Require(FindIn<CascadingMenu>(viewer.OverflowMenuContent, "GalleryPlaybackModeSelector").SelectedChoice == 0,
                    "Down changed the playback mode instead of moving on.");
                PressKey((Control)TopLevel.GetTopLevel(viewer.OverflowMenuContent)!.FocusManager!.GetFocusedElement()!, Key.Escape);
                await UntilAsync(() => !viewer.IsOverflowOpen);
                await UntilAsync(() => window.FocusManager?.GetFocusedElement() == viewer);
                await OpenOverflowFromPictureAsync(window, viewer);
                if (tag.StartsWith("760x500-dark-en"))
                {
                    // A zoom step keeps the menu open.
                    Click(FindIn<Button>(viewer.OverflowMenuContent, "GalleryActualMenu"));
                    double actualZoom = viewer.CaptureState().PhysicalZoom;
                    Click(FindIn<Button>(viewer.OverflowMenuContent, "GalleryPlus"));
                    Require(viewer.IsOverflowOpen && viewer.CaptureState().PhysicalZoom > actualZoom,
                        "Zoom in from the menu did not zoom or closed the menu.");
                    Click(FindIn<Button>(viewer.OverflowMenuContent, "GalleryMinus"));
                    Click(viewer.OverflowItems.Single(button => AutomationProperties.GetAutomationId(button) == "gallery.fit"));
                    viewer.SetOverflowOpen(false);
                    // Opening a command row (full screen is not safe here; the overlay choice is) closes the menu.
                    await OpenOverflowFromPictureAsync(window, viewer);
                    ToggleButton overlayChoice = FindIn<ToggleButton>(viewer.OverflowMenuContent, "GalleryOverlayToggle");
                    bool before = overlayChoice.IsChecked == true;
                    Click(overlayChoice);
                    await UntilAsync(() => !viewer.IsOverflowOpen);
                    Require((overlayChoice.IsChecked == true) != before, "The overlay choice in the menu did not change.");
                    Click(overlayChoice);
                    await LayoutAsync(window);
                    // Choosing a slideshow moves its control onto the toolbar; manual returns it to the menu.
                    Panel settings = viewer.SlideshowSettingsPanel;
                    CascadingMenu mode = FindIn<CascadingMenu>(settings, "GalleryPlaybackModeSelector");
                    Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
                    Button slideshow = FindIn<Button>(viewer.OverflowMenuContent, "GallerySlideshowToggle");
                    Require(!chrome.IsVisualAncestorOf(slideshow), "The slideshow control sits on the toolbar in manual mode.");
                    SmokeActionClick.Execute((MenuItem)mode.Row.Items[(int)GalleryPlaybackMode.Slideshow]!);
                    await LayoutAsync(window);
                    Require(chrome.IsVisualAncestorOf(slideshow) && slideshow.IsEffectivelyVisible,
                        "The slideshow control did not move onto the toolbar for a chosen slideshow.");
                    // G2: the control is one split button: the toggle and a Workspace.Size.Control square menu button, as high as the toggle, in one group; the menu button opens the settings
                    // (the panel of "⋯" is lent to the flyout), Escape closes it, the panel is back under "⋯" and the focus on the menu button.
                    Button splitMenu = FindIn<Button>(Find<GalleryToolbarPanel>(viewer, "GalleryToolbar"), "GallerySlideshowMenu", visible: true);
                    Require(splitMenu.IsEffectivelyVisible && ReferenceEquals(splitMenu.Parent, slideshow.Parent)
                        && Math.Abs(splitMenu.Bounds.Width - 32) < 0.5 && Math.Abs(splitMenu.Bounds.Height - slideshow.Bounds.Height) < 0.5,
                        "The slideshow menu button is not a 32 dip square as high as the toggle in the slideshow control.");
                    Require(((Panel)viewer.OverflowMenuContent).Children.Contains(settings), "The slideshow settings are not under the menu before the flyout opens.");
                    splitMenu.Focus();
                    Require(viewer.SetSlideshowMenuOpen(true), "The slideshow flyout could not be opened from the bar.");
                    await UntilAsync(() => viewer.IsSlideshowMenuOpen);
                    Require(!((Panel)viewer.OverflowMenuContent).Children.Contains(settings) && mode.IsEffectivelyVisible,
                        "The slideshow flyout did not take the settings from the menu.");
                    PressKey((Control)TopLevel.GetTopLevel(viewer)!.FocusManager!.GetFocusedElement()!, Key.Escape);
                    await UntilAsync(() => !viewer.IsSlideshowMenuOpen);
                    await UntilAsync(() => window.FocusManager?.GetFocusedElement() == splitMenu);
                    Require(((Panel)viewer.OverflowMenuContent).Children.Contains(settings), "The slideshow settings did not return to the menu after the flyout closed.");
                    SmokeActionClick.Execute((MenuItem)mode.Row.Items[0]!);
                    await LayoutAsync(window);
                    Require(!chrome.IsVisualAncestorOf(slideshow), "The slideshow control did not return to the menu.");
                    // GL3: the Layout button beside "More": flyout rows, one block per row, right click on free area, reset with undo.
                    await RequireLayoutMenuAsync(window, viewer, tag, output);
                    // A shortcut of a menu command works with the menu closed: F1 opens the one shortcuts window on the gallery group.
                    viewer.Focus();
                    PressKey(viewer, Key.F1);
                    await UntilAsync(() => MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window) is { IsVisible: true });
                    Require(MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window)!.Editor.Context.Area == MeowChan.Desktop.Commands.ShortcutGroups.Gallery,
                        "F1 in the gallery did not open the shortcuts window on the Gallery group.");
                    PressKey(viewer, Key.F1);
                    await UntilAsync(() => MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window) == null);
                }
                viewer.SetOverflowOpen(false);
                await LayoutAsync(window);
            }
            Require(viewer.CaptureState().Key == start.Key, "The gallery selection changed during the layout checks.");
            Console.WriteLine("SMOKE gallery toolbar: 760/800/1099/1100/1280/1440/1920 DIP, Light and Dark, EN and DE; real bounds and focus geometry recorded.");
        }
        finally
        {
            ShortcutService.Publish(originalBindings);
            Texts.SetLanguage(language);
            Application.Current!.RequestedThemeVariant = theme;
            window.Width = originalSize.Width; window.Height = originalSize.Height;
        }
    }

    private static readonly string[] Primary =
    {
        "GalleryPrevious", "GalleryCompactPosition", "GalleryNext", "GalleryToggleContext", "GalleryFavorite", "GalleryMore"
    };
    private static readonly string[] Rare =
    {
        "GalleryPlus", "GalleryMinus", "GalleryRotate", "GalleryExportOriginal",
        "GalleryOverlayToggle", "GalleryPostOverlayToggle", "GalleryFullscreen", "GalleryVideoRepeatToggle", "GallerySaveFrame"
    };

    private static (string Name, bool OnBar)[] MovableTools(GalleryViewer viewer) =>
    [
        ("GalleryTags", viewer.ChromePlan.Tags),
        ("GallerySlideshowToggle", viewer.ChromePlan.Slideshow),
        ("GalleryHelp", viewer.ChromePlan.Help)
    ];

    // Measure the mounted toolbar, including whichever tools the chrome plan puts there at this width.
    private static void RequireToolbar(GalleryViewer viewer, string tag)
    {
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        var toolbar = Find<GalleryToolbarPanel>(viewer, "GalleryToolbar");
        Control middle = FindIn<Control>(toolbar, "GalleryToolbarMiddle", visible: true);
        Point middleOrigin = middle.TranslatePoint(default, toolbar) ?? throw new InvalidOperationException($"{tag}: toolbar centre has no geometry.");
        Require(Math.Abs(middleOrigin.X + middle.Bounds.Width / 2 - toolbar.Bounds.Width / 2) <= 0.75,
            $"{tag}: pagination is not geometrically centred (toolbar {toolbar.Bounds}, middle {middleOrigin}/{middle.Bounds.Size}).");
        List<string> direct = [.. Primary];
        foreach (var (name, expected) in new[]
        {
            ("GalleryFit", viewer.ChromePlan.Zoom), ("GalleryActual", viewer.ChromePlan.ActualSize),
            ("GalleryToolsToggle", viewer.ChromePlan.ToolsToggle)
        }.Concat(MovableTools(viewer)))
        {
            int visible = toolbar.GetVisualDescendants().OfType<Button>().Count(button => button.Name == name && button.IsEffectivelyVisible);
            Require(visible == (expected ? 1 : 0), $"{tag}: wrong placement for {name} ({visible} visible toolbar controls).");
            if (expected) direct.Add(name);
        }
        foreach (string name in direct)
        {
            Control control = FindIn<Control>(toolbar, name, visible: true);
            Point? point = control.TranslatePoint(default, viewer);
            Require(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0
                && point.HasValue && point.Value.X >= 0 && point.Value.Y >= 0
                && point.Value.X + control.Bounds.Width <= viewer.Bounds.Width + 1
                && point.Value.Y + control.Bounds.Height <= viewer.Bounds.Height + 1,
                $"{tag}: primary control is missing or clipped: {name}, visible={control.IsEffectivelyVisible}, at={point}, size={control.Bounds.Size}.");
            Require(chrome.IsVisualAncestorOf(control), $"{tag}: primary control left the toolbar: {name}");
        }
        foreach (string name in Rare)
            Require(!toolbar.GetVisualDescendants().OfType<Button>().Any(button => button.Name == name),
                $"{tag}: rare control still on the toolbar: {name}");
        Require(!toolbar.GetVisualDescendants().OfType<CascadingMenu>().Any(menu => menu.Name == "GalleryPlaybackModeSelector"),
            $"{tag}: playback mode still on the toolbar.");
        // The way back is not a toolbar button: it floats at the top LEFT edge of the picture, first of all (Tom's rule of 14.11.), labelled with its target.
        Button back = Find<Button>(viewer, "GalleryClose");
        Point? backPoint = back.TranslatePoint(default, viewer);
        Require(back.IsEffectivelyVisible && !chrome.IsVisualAncestorOf(back) && backPoint is { } origin
            && origin.X >= 0 && origin.X <= 24 && origin.Y <= 24 && origin.Y >= 0,
            $"{tag}: the way back is not at the top left of the picture.");
        Require(chrome.Bounds.Height <= 64, $"{tag}: the toolbar needs more than one row ({chrome.Bounds.Height} dip).");
        Button more = FindIn<Button>(toolbar, "GalleryMore", visible: true);
        Require(!string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(more))
            && ToolTip.GetTip(more) is string tip && tip.Length > 0, $"{tag}: the menu button has no name or tooltip.");
        // Labels follow the width: labelled at 1440, icon only below 1100.
        Require(viewer.IsCompactToolbar == (viewer.Bounds.Width < GalleryViewer.CompactToolbarWidth), $"{tag}: toolbar density does not follow the width.");
    }

    // Every rare command is a labelled row of the menu: same instance, name, label text and (where bound) shortcut.
    private static void RequireOverflow(GalleryViewer viewer)
    {
        string[] shortcuts = { "GalleryPlus", "GalleryMinus", "GalleryRotate", "GalleryTags", "GalleryExportOriginal", "GalleryFullscreen", "GalleryHelp" };
        Control menu = viewer.OverflowMenuContent;
        foreach (string name in Rare.Concat(MovableTools(viewer).Where(tool => !tool.OnBar).Select(tool => tool.Name)))
        {
            Button row = FindIn<Button>(menu, name);
            Require(viewer.OverflowItems.Contains(row), "Not a row of the menu: " + name);
            Require(!string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(row)), "Menu row without a name: " + name);
            Grid content = row.Content as Grid ?? throw new InvalidOperationException("Menu row lost its content: " + name);
            Require(content.Children.OfType<TextBlock>().Any(text => !string.IsNullOrWhiteSpace(text.Text)), "Menu row without a visible label: " + name);
            if (shortcuts.Contains(name))
                Require(ToolTip.GetTip(row) is string { Length: > 0 }, "A menu row lost its tooltip: " + name);
        }
    }

    private static async Task RequireToolbarMoreActivationAsync(MainWindow window, GalleryViewer viewer)
    {
        var toolbar = Find<GalleryToolbarPanel>(viewer, "GalleryToolbar");
        Button more = FindIn<Button>(toolbar, "GalleryMore", visible: true);
        Require(ReferenceEquals(more, viewer.OverflowButton) && more.IsEffectivelyEnabled && more.Focusable && more.IsTabStop,
            "The visible toolbar More button is not the reachable overflow anchor.");
        await GalleryPointerFocusChecks.ClickAsync(window, more);
        await UntilAsync(() => viewer.IsOverflowOpen && viewer.OverflowMenuContent.IsEffectivelyVisible);
        viewer.SetOverflowOpen(false);
        await LayoutAsync(window);
        Require(more.Focus(NavigationMethod.Tab), "The visible More button could not take keyboard focus.");
        await GalleryPointerFocusChecks.SpaceAsync(window);
        await UntilAsync(() => viewer.IsOverflowOpen && viewer.OverflowMenuContent.IsEffectivelyVisible);
        viewer.SetOverflowOpen(false);
        await LayoutAsync(window);
    }

    private static async Task OpenOverflowFromPictureAsync(MainWindow window, GalleryViewer viewer)
    {
        Require(viewer.OverflowButton.Focusable && viewer.OverflowButton.IsTabStop, "The gallery More button is missing its tab stop.");
        Require(viewer.Focus(NavigationMethod.Tab), "The picture could not take keyboard focus.");
        PressKey(viewer, Key.F10, KeyModifiers.Shift);
        await UntilAsync(() => viewer.MediaMenu?.IsOpen == true);
        ContextMenu media = viewer.MediaMenu!;
        MenuItem more = media.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "gallery.overflow.label");
        Require(more.Focus(NavigationMethod.Directional), "The More item could not take menu focus.");
        PressKey(more, Key.Enter);
        await UntilAsync(() => !media.IsOpen);
        await UntilAsync(() => viewer.IsOverflowOpen && viewer.OverflowMenuContent.IsEffectivelyVisible && viewer.OverflowMenuContent.Bounds.Height > 0);
        await LayoutAsync(window);
        Control content = viewer.OverflowMenuContent;
        TopLevel? popup = TopLevel.GetTopLevel(content);
        Require(popup != null && !ReferenceEquals(popup, window), "The menu did not open in its own popup surface.");
        // The keyboard continues inside the menu, on the first usable row.
        await UntilAsync(() => popup!.FocusManager?.GetFocusedElement() is Visual focused && content.IsVisualAncestorOf(focused));
        PixelPoint origin = popup!.PointToScreen(default);
        PixelRect host = new(window.PointToScreen(default), new PixelSize((int)Math.Ceiling(window.Bounds.Width * window.RenderScaling),
            (int)Math.Ceiling(window.Bounds.Height * window.RenderScaling)));
        Require(host.Contains(origin) && origin.Y >= host.Y, $"The menu opened away from the window: {origin} outside {host}.");
        // A row the viewer hides on purpose stays hidden (the slideshow-only "Pause when MeowChan loses focus" outside a chosen slideshow).
        foreach (Control row in viewer.OverflowItems.Where(row => row.IsVisible))
            Require(row.IsEffectivelyVisible && row.Bounds.Height >= 28 && row.Bounds.Width >= 200, "Menu row not shown: " + row.Name);
        FindIn<CascadingMenu>(content, "GalleryPlaybackModeSelector", visible: true);
    }

    private static void CapturePopup(GalleryViewer viewer, string path)
    {
        if (TopLevel.GetTopLevel(viewer.OverflowMenuContent) is not { } popup) return;
        double scale = popup.RenderScaling;
        Size size = popup.ClientSize;
        if (size.Width < 1 || size.Height < 1) return;
        using RenderTargetBitmap bitmap = new(new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)),
            new Vector(96 * scale, 96 * scale));
        bitmap.Render(popup);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
        Console.WriteLine("SMOKE popup render: " + path);
    }

    private static void PressKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers });
    }

    // ui-ne4 (Opus screen review r14, findings 6, 7, 11): with the post panel open (light and dark) the rating shows once (the panel's row, not the
    // badge too), the footer is one even surface under and beside the panel, and the pager stays on the toolbar's centre as in the closed state.
    private static void RequirePostPanelChrome(GalleryViewer viewer, string tag, int width)
    {
        Require(viewer.RatingIndicator is not { IsVisible: true } && viewer.NativeRatingIndicator is not { IsVisible: true },
            $"{tag}: the rating badge stays on the picture while the panel shows the rating.");
        Require(viewer.FavoriteIndicator is not { IsVisible: true } && viewer.NativeFavoriteIndicator is not { IsVisible: true },
            $"{tag}: a second heart stays on the picture while the panel's row carries the favourite.");
        Require(viewer.DecisionRowVisible, $"{tag}: the panel shows no favourite and rating row to operate.");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Require(!viewer.IsFooterSurfaceOpaque || !viewer.IsContextOverPicture, $"{tag}: the footer is opaque under a panel that lies over the picture.");
        if (viewer.IsFooterSurfaceOpaque)
            Require(chrome.Background is Avalonia.Media.ISolidColorBrush { Color.A: 255 }, $"{tag}: the footer beside the docked panel is translucent: a seam.");
        // At every width (no 1100 DIP exemption): the pager stands on the toolbar's centre, on its own row when the edges cannot leave it there.
        Control toolbar = Find<Control>(viewer, "GalleryToolbar"), middle = Find<Control>(viewer, "GalleryToolbarMiddle");
        double delta = (middle.TranslatePoint(default, toolbar) ?? default).X + middle.Bounds.Width / 2 - toolbar.Bounds.Width / 2;
        Require(Math.Abs(delta) <= 1.5, $"{tag} ({width} dip): the pager is {delta:0.#} dip off the toolbar's centre with the panel open.");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static void Report(GalleryViewer viewer, MainWindow window, string tag)
    {
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Control toolbar = Find<Control>(viewer, "GalleryToolbar");
        Control middle = Find<Control>(viewer, "GalleryToolbarMiddle");
        Point middleOrigin = middle.TranslatePoint(default, toolbar) ?? default;
        Console.WriteLine("SMOKE gallery toolbar metrics: " + JsonSerializer.Serialize(new
        {
            tag, requestedWindow = new { width = window.Width, height = window.Height },
            window = window.Bounds.Size.ToString(), viewer = viewer.Bounds.Size.ToString(),
            viewport = viewport.IsVisible ? viewport.Bounds.Size.ToString() : "hidden",
            toolbar = chrome.Bounds.Size.ToString(),
            toolbarBounds = chrome.Bounds.ToString(),
            paginationCenterDelta = middleOrigin.X + middle.Bounds.Width / 2 - toolbar.Bounds.Width / 2,
            focus = window.FocusManager?.GetFocusedElement() is Control focused ? focused.Name ?? focused.GetType().Name : "none",
            visibleButtons = viewer.GetGalleryVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible && chrome.IsVisualAncestorOf(b))
        }));
    }

    internal static async Task<GalleryEntry> EntryAsync(string directory, string file, string mediaId, string postId, int hue)
    {
        Directory.CreateDirectory(directory);
        using SKBitmap bitmap = new(1600, 1000);
        using (SKCanvas canvas = new(bitmap))
        {
            using SKPaint paint = new() { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(1600, 1000),
                hue == 0 ? new[] { new SKColor(0x2E, 0x6F, 0xD6), new SKColor(0xF2, 0xA1, 0x3B) }
                         : new[] { new SKColor(0x2F, 0x9E, 0x6B), new SKColor(0xD6, 0x4F, 0x7A) }, SKShaderTileMode.Clamp) };
            canvas.DrawRect(0, 0, 1600, 1000, paint);
            using SKPaint edge = new() { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
            canvas.DrawRect(3, 3, 1594, 994, edge);
            canvas.DrawCircle(800, 500, 280, edge);
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        byte[] png = image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        await File.WriteAllBytesAsync(Path.Combine(directory, file), png);
        object entry = new { MediaIdentifier = mediaId, Variant = "original", SourceUrl = "https://offline.invalid/" + file,
            FileName = file, OriginalFileName = file, Length = png.Length,
            Md5 = Convert.ToBase64String(MD5.HashData(png)), Sha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant() };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [file] = entry } }));
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = snapshot.GetPage().Single();
        return new(new(Resource, directory, asset.AssetId), snapshot, asset,
            new CapturedPost(postId, 0, PostFieldPresence.All, Author: "Anonymous", Subject: "Toolbar fixture",
                Html: "<p>A short post that belongs to the picture, long enough to wrap in the narrow panel and show how much room the panel takes from the image.</p>"),
            null, false, false);
    }

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static T FindIn<T>(Control host, string name, bool visible = false) where T : Control =>
        host.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && (!visible || control.IsEffectivelyVisible));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task LayoutAsync(Window window)
    {
        for (int pass = 0; pass < 3; pass++)
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }
    private static async Task UntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Gallery toolbar smoke deadline.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }
}
