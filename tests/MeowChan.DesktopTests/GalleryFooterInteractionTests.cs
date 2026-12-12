using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GalleryFooterInteractionTests
{
    [Fact]
    public void EnteringWorkRevealsAnIdleFooterAndItStaysThroughFreeTaggingWithACollapsedPanel() =>
        WithGallery((viewer, host, footer) =>
        {
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            ShowPortrait(viewer, owner.Entries);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences());
            host.MouseMove(new Point(230, 160));
            Tick(viewer, age: true);
            Assert.False(footer.IsVisible);

            viewer.StartFreeTagMode(owner);
            host.UpdateLayout();
            Assert.True(footer.IsVisible);
            Assert.True(viewer.IsFilmstripVisible);
            GalleryEntry? selected = viewer.CurrentEntry;
            Rect photo = InViewer(Find<Image>(viewer, "GalleryImage"), viewer);
            host.MouseMove(Center(Find<Button>(viewer, "GalleryNext"), host));
            host.MouseMove(Center(Find<Border>(viewer, "GalleryContext"), host));
            Tick(viewer, age: true);
            Tick(viewer, age: true);
            host.UpdateLayout();
            Assert.True(footer.IsVisible && viewer.IsFilmstripVisible);
            Assert.Same(selected, viewer.CurrentEntry);
            AssertRect(photo, InViewer(Find<Image>(viewer, "GalleryImage"), viewer));

            // The rightmost switch closes the Tags segment. The free Tag mode still holds the footer.
            BooruResultActionsTests.Click(Find<Button>(viewer, "GalleryToggleContext"));
            Assert.False(viewer.CaptureState().ContextOpen);
            Assert.True(viewer.IsTagMode);
            Assert.True(viewer.TagInputButton.IsEffectivelyVisible);
            host.MouseMove(new Point(230, 160));
            Tick(viewer, age: true);
            Assert.True(footer.IsVisible);

            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false));
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences());
            Assert.True(footer.IsVisible);
            viewer.EndFreeTagMode();
            viewer.FocusGallerySurface();
            Tick(viewer);
            Assert.True(footer.IsVisible);
            Tick(viewer, age: true);
            Assert.False(footer.IsVisible);

            viewer.Configure(contextOpen: true, showShortcutHelp: true, videoAutoplay: false, videoStartMuted: false, videoVolume: 50);
            Assert.True(footer.IsVisible);
            Tick(viewer, age: true);
            Assert.True(footer.IsVisible);
        });

    [Theory]
    [InlineData(800, false)]
    [InlineData(1920, false)]
    [InlineData(800, true)]
    [InlineData(1920, true)]
    public void RealIdleTransitionsKeepTheViewportImageAndFilmstripAnchor(double width, bool top) =>
        WithGallery((viewer, host, footer) =>
        {
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            GalleryEntry entry = owner.Entries[0];
            GalleryEntry[] entries = [entry, .. Enumerable.Range(1, 48)
                .Select(index => entry with { Key = entry.Key with { AssetId = $"idle-{index}" } })];
            BooruReviewTestPlatform.Resize(host, width);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences());
            viewer.SetLayoutChoice(GalleryChromeMode.View, new GalleryLayoutChoice(Filmstrip: true,
                FilmstripDock: top ? GalleryFilmstripDock.Top : GalleryFilmstripDock.Bottom));
            ShowPortrait(viewer, entries);
            viewer.FocusGallerySurface();
            host.MouseMove(new Point(230, 180));
            host.UpdateLayout();
            Assert.True(viewer.IsFilmstripVisible);
            viewer.Filmstrip.ScrollTo(160);
            host.UpdateLayout();
            Assert.True(viewer.Filmstrip.ScrollOffset > 0);

            Control viewport = Find<Grid>(viewer, "GalleryViewport");
            Image image = Find<Image>(viewer, "GalleryImage");
            for (int pass = 0; pass < 3; pass++)
            {
                if (pass == 1)
                {
                    GalleryViewerState state = viewer.CaptureState();
                    viewer.RestoreState(state with
                    {
                        ManualZoom = true, PhysicalZoom = Math.Max(2, 2 * state.PhysicalZoom), PanX = 21, PanY = 37
                    });
                    host.UpdateLayout();
                }
                Rect beforeViewport = InViewer(viewport, viewer);
                Rect beforeImage = InViewer(image, viewer);
                Assert.True(beforeImage.Width > 0 && beforeImage.Height > 0);
                GalleryViewerState before = viewer.CaptureState();
                double stripOffset = viewer.Filmstrip.ScrollOffset;

                Tick(viewer, age: true);
                host.UpdateLayout();
                Assert.True(viewer.ControlsHiddenNow);
                Assert.False(footer.IsVisible || footer.IsHitTestVisible || viewer.IsFilmstripVisible);
                AssertStable();

                host.MouseMove(new Point(245 + pass * 15, 195));
                host.UpdateLayout();
                Assert.False(viewer.ControlsHiddenNow);
                Assert.True(footer.IsVisible && footer.IsHitTestVisible && viewer.IsFilmstripVisible);
                AssertStable();

                void AssertStable()
                {
                    AssertRect(beforeViewport, InViewer(viewport, viewer));
                    AssertRect(beforeImage, InViewer(image, viewer));
                    Assert.Equal(before, viewer.CaptureState());
                    Assert.Equal(stripOffset, viewer.Filmstrip.ScrollOffset);
                }
            }
        });

    [Theory]
    [InlineData(800, "ru")]
    [InlineData(1280, "de")]
    [InlineData(1920, "en")]
    public void ToolbarKeepsThePagerCentredAndTheCollectionReachableAtEachWidth(double width, string language) =>
        WithGallery((viewer, host, _) =>
        {
            string oldLanguage = Texts.Language;
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            try
            {
                Texts.SetLanguage(language);
                viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow,
                    ImageSeconds: 60, OverlayControls: false, OverlayPostContext: true));
                ShowPortrait(viewer, owner.Entries);
                viewer.SetPosition(Texts.T("reader.sidebar.position", 99999, 999999), previous: true, next: true);
                GalleryEntry? albumEntry = null;
                var collectionEntries = new List<GalleryEntry>();
                // A chooser cancelled by the user returns with the gallery and its selection still present.
                viewer.AddGalleryEntryToAlbum = entry => { albumEntry = entry; return Task.CompletedTask; };
                viewer.CheckGalleryEntryInCollection = entry => { collectionEntries.Add(entry); return Task.CompletedTask; };
                host.UpdateLayout();

                var toolbar = Find<GalleryToolbarPanel>(viewer, "GalleryToolbar");
                var album = Find<Button>(viewer, "GalleryAlbumDrag");
                var collection = Find<Button>(viewer, "GalleryCollectionDrag");
                Assert.Equal("plus", IconButtons.KeyOf(album));
                Assert.Equal("search", IconButtons.KeyOf(collection));
                Assert.True(collection.IsEffectivelyVisible);
                double collectionWidth = collection.Bounds.Width;
                Assert.True(collectionWidth > 0);
                BooruReviewTestPlatform.Resize(host, width);
                var panel = Find<ToggleButton>(viewer, "GalleryToggleContext");
                var panelPeer = Assert.IsAssignableFrom<AutomationPeer>(ControlAutomationPeer.CreatePeerForElement(panel));
                var panelState = Assert.IsAssignableFrom<IToggleProvider>(panelPeer);
                Assert.Single(toolbar.GetVisualDescendants().OfType<Button>(), button => button.Name == "GalleryMore" && button.IsEffectivelyVisible);
                bool collectionFits = CollectionFitsBesidePager();
                Assert.Equal(collectionFits, collection.IsEffectivelyVisible);
                AssertPagerCentred();
                Assert.Equal(width >= 1280, viewer.LayoutButton.IsEffectivelyVisible);
                Assert.Equal(Texts.T("gallery.toolbar.album"), album.Content);
                Assert.Equal(Texts.T("media.albums.addToAlbum"), AutomationProperties.GetName(album));
                Assert.Equal(Texts.T("drop.collection.check"), AutomationProperties.GetName(collection));
                AssertBefore(album, viewer.OverflowButton);
                AssertBefore(viewer.OverflowButton, panel);
                Assert.InRange(Math.Abs(Bounds(panel).Right - toolbar.Bounds.Width), 0, 1);
                Assert.True(panel.Focusable && panel.IsTabStop);
                if (collectionFits)
                {
                    AssertBefore(album, collection);
                    AssertBefore(collection, viewer.OverflowButton);
                }
                if (width >= 1280)
                {
                    AssertBefore(album, viewer.LayoutButton);
                    if (collectionFits) AssertBefore(collection, viewer.LayoutButton);
                    AssertBefore(viewer.LayoutButton, viewer.OverflowButton);
                }

                Assert.True(album.Focus(NavigationMethod.Tab));
                if (collectionFits) TabTo(collection);
                // Zoom, view and layout tools can sit between Collection and More.
                Button[] trailing = toolbar.Children[2].GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop
                        && Bounds(button).Left > Bounds(collectionFits ? collection : album).Left)
                    .OrderBy(button => Bounds(button).Left).ToArray();
                Assert.Same(viewer.OverflowButton, trailing[^2]);
                Assert.Same(panel, trailing[^1]);
                foreach (Button button in trailing) TabTo(button);
                CheckCollection();
                BooruResultActionsTests.Click(album);
                Assert.Same(owner.Entries[0], albumEntry);
                AssertPanelAction("viewer.context.show", "window.fullscreen.off", ToggleState.Off);
                BooruResultActionsTests.Click(panel);
                Assert.True(viewer.CaptureState().ContextOpen);
                AssertPanelAction("gallery.toolbar.panelClose", "window.fullscreen.on", ToggleState.On);
                AssertPagerCentred();
                BooruResultActionsTests.Click(panel);
                Assert.False(viewer.CaptureState().ContextOpen);
                AssertPanelAction("viewer.context.show", "window.fullscreen.off", ToggleState.Off);

                BooruComponentDispatcher.Wait(viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle"));
                host.UpdateLayout();
                Assert.True(Assert.IsAssignableFrom<ToggleButton>(viewer.SlideshowSplit.Children[0]).IsChecked == true);
                Assert.True(viewer.SlideshowSplit.IsEffectivelyVisible);
                Assert.Equal(CollectionFitsBesidePager(), collection.IsEffectivelyVisible);
                AssertPagerCentred();

                CheckCollection();
                if (width == 800)
                {
                    BooruReviewTestPlatform.Resize(host, 600);
                    Assert.False(CollectionFitsBesidePager());
                    Assert.False(collection.IsEffectivelyVisible);
                    AssertPagerCentred();
                    CheckCollectionInOverflow();
                }
                Assert.All(collectionEntries, item => Assert.Same(owner.Entries[0], item));
                Assert.Same(owner.Entries[0], viewer.CurrentEntry);
                Assert.True(viewer.IsEffectivelyVisible);

                void TabTo(Button expected)
                {
                    host.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                    host.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                    Assert.Same(expected, host.FocusManager!.GetFocusedElement());
                }

                void CheckCollectionOnBar()
                {
                    int previousCalls = collectionEntries.Count;
                    ContextGestures.Click(collection);
                    Assert.Equal(previousCalls + 1, collectionEntries.Count);
                }

                void CheckCollection()
                {
                    if (collection.IsEffectivelyVisible) CheckCollectionOnBar();
                    else CheckCollectionInOverflow();
                }

                void CheckCollectionInOverflow()
                {
                    int previousCalls = collectionEntries.Count;
                    ContextGestures.KeyStroke(viewer.OverflowButton, Key.Space, PhysicalKey.Space);
                    Assert.True(viewer.IsOverflowOpen);
                    Button row = Assert.Single(viewer.OverflowItems, button => button.Name == "GalleryCollectionMenu");
                    Assert.True(row.IsEffectivelyVisible && row.Focusable && row.IsTabStop);
                    ContextGestures.KeyStroke(row, Key.Space, PhysicalKey.Space);

                    ContextGestures.KeyStroke(viewer.OverflowButton, Key.Space, PhysicalKey.Space);
                    Assert.True(viewer.IsOverflowOpen);
                    TopLevel popup = TopLevel.GetTopLevel(row)!;
                    row.BringIntoView();
                    ContextGestures.Settle(popup);
                    Assert.Same(host, MenuLayout.HostTopLevel(row));
                    // A drag is only offered in the active owner, including a native popup.
                    host.PlatformImpl!.Activated?.Invoke();
                    Point start = Center(row, popup);
                    popup.MouseMove(start);
                    Assert.True(host.IsActive);
                    Assert.Contains(row, Assert.IsAssignableFrom<Visual>(popup.InputHitTest(start)).GetSelfAndVisualAncestors());
                    popup.MouseDown(start, MouseButton.Left);
                    Assert.True(row.IsPressed);
                    popup.MouseMove(start + new Vector(WorkspaceMetrics.DragStartDistance + 2, 0), RawInputModifiers.LeftMouseButton);
                    popup.UpdateLayout();
                    Button drop = Assert.Single(viewer.OverflowMenuContent.GetVisualDescendants().OfType<Button>(),
                        button => button.Name == "GalleryCollectionMenuDrop");
                    Assert.True(drop.IsEffectivelyVisible);
                    Point target = Center(drop, popup);
                    popup.MouseMove(target, RawInputModifiers.LeftMouseButton);
                    Assert.Contains("workspace-drop-target", drop.Classes);
                    popup.MouseUp(target, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(previousCalls + 2, collectionEntries.Count);
                }

                void AssertPanelAction(string action, string state, ToggleState expected)
                {
                    Assert.Equal($"{Texts.T(action)}: {Texts.T(state)}", panelPeer.GetName());
                    Assert.Equal(expected, panelState.ToggleState);
                }

                Rect Bounds(Control control) => new(control.TranslatePoint(default, toolbar)!.Value, control.Bounds.Size);
                bool CollectionFitsBesidePager()
                {
                    var right = toolbar.Children[2];
                    double room = toolbar.Bounds.Width - Bounds(toolbar.Children[1]).Right - WorkspaceMetrics.Space8;
                    double widthWithCollection = right.Bounds.Width;
                    if (!collection.IsEffectivelyVisible) widthWithCollection += collectionWidth + WorkspaceMetrics.Space8;
                    foreach (Button button in right.GetVisualDescendants().OfType<Button>())
                    {
                        if (!button.IsEffectivelyVisible || button.Content is not GalleryToolbarActionContent { ShowLabel: true } label)
                            continue;
                        double chrome = button.Bounds.Width - label.Bounds.Width;
                        double iconWidth = Math.Max(button.MinWidth, label.WidthForLabel(false) + chrome);
                        widthWithCollection -= Math.Max(0, button.Bounds.Width - iconWidth);
                    }
                    return widthWithCollection <= room;
                }
                void AssertBefore(Control first, Control second) => Assert.True(
                    Bounds(second).Left - Bounds(first).Right >= WorkspaceMetrics.Space8 - 1);
                void AssertPagerCentred()
                {
                    Rect pager = Bounds(toolbar.Children[1]);
                    Assert.InRange(Math.Abs(pager.Center.X - toolbar.Bounds.Width / 2), 0, 1);
                    foreach (Control side in new[] { toolbar.Children[0], toolbar.Children[2] })
                        Assert.False(pager.Intersects(Bounds(side)));
                }
            }
            finally { Texts.SetLanguage(oldLanguage); }
        });

    [Fact]
    public void TooltipIsPassiveAndHoverSurvivesLayoutAndIdlePolling() => WithGallery((viewer, host, footer) =>
    {
        Button button = viewer.OverflowButton;
        ToolTip.SetShowDelay(button, 0);
        int openings = 0;
        ToolTip.AddToolTipOpeningHandler(button, (_, _) => openings++);
        Assert.True(viewer.Focus(NavigationMethod.Tab));
        Point center = Center(button, host);
        host.MouseMove(center);
        Assert.True(button.IsPointerOver);
        Assert.True(ToolTip.GetIsOpen(button));
        Popup popup = Assert.Single(host.OpenedPopups, p => p.Child is ToolTip);
        Assert.True(popup.IsUsingOverlayLayer);
        Assert.False(popup.IsHitTestVisible);
        ContextGestures.Settle(host);
        OverlayPopupHost tipHost = Assert.IsType<OverlayPopupHost>(popup.Child!.FindAncestorOfType<OverlayPopupHost>());
        Assert.False(tipHost.IsHitTestVisible);
        Rect popupBounds = WorkspaceToolTipTests.Bounds(tipHost, host);
        Assert.True(popupBounds.Height > 0);
        Assert.True(popupBounds.Bottom <= WorkspaceToolTipTests.Bounds(button, host).Top - 6);
        Assert.Same(viewer, host.FocusManager!.GetFocusedElement());

        Button slideshow = Assert.IsAssignableFrom<Button>(viewer.SlideshowSplit.Children[0]);
        object? slideshowContent = slideshow.Content;
        viewer.SetPosition("1 of 33", false, true);
        Invoke(viewer, "RefreshPlaybackControls");
        host.UpdateLayout();
        Assert.Same(slideshowContent, slideshow.Content);
        Assert.Equal(center, Center(button, host));
        Tick(viewer, age: true);
        Assert.True(footer.IsVisible);
        Assert.True(button.IsPointerOver);
        Assert.True(ToolTip.GetIsOpen(button));
        Assert.Equal(1, openings);

        // A relayout can invalidate the last sampled gallery coordinates without closing an open tip.
        Field("_lastPointerScreen").SetValue(viewer, null);
        Tick(viewer, age: true);
        Assert.True(footer.IsVisible);

        // Paint an invalidated scene with the pointer still on the anchor. It cannot start another tip.
        ToolTip.SetIsOpen(button, false);
        button.InvalidateVisual();
        host.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        Assert.False(ToolTip.GetIsOpen(button));
        Assert.Equal(1, openings);

        host.MouseMove(new Point(200, 160));
        Assert.False(ToolTip.GetIsOpen(button));
        Tick(viewer);
        Assert.True(footer.IsVisible);
        Tick(viewer, age: true);
        Assert.False(footer.IsVisible);
        Assert.False(footer.IsHitTestVisible);
    });

    [Fact]
    public void KeyboardFocusAndOpenSplitMenuKeepTheFooterUntilLeavingAndWaiting() => WithGallery((viewer, host, footer) =>
    {
        Button menu = viewer.SlideshowMenuButton;
        Assert.True(menu.Focus(NavigationMethod.Tab));
        host.MouseMove(new Point(200, 160));
        Tick(viewer, age: true);
        Assert.True(footer.IsVisible);
        Assert.Same(menu, host.FocusManager!.GetFocusedElement());

        Assert.True(viewer.SetSlideshowMenuOpen(true));
        Dispatcher.UIThread.RunJobs();
        Tick(viewer, age: true);
        Assert.True(footer.IsVisible);
        Assert.True(viewer.IsSlideshowMenuOpen);
        PopupContentAssertions.Rendered(viewer.SlideshowFlyout.Popup, "Slideshow settings");

        Assert.True(viewer.SetSlideshowMenuOpen(false));
        Assert.True(viewer.Focus(NavigationMethod.Tab));
        Tick(viewer);
        Assert.True(footer.IsVisible);
        Tick(viewer, age: true);
        Assert.False(footer.IsVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapturedPressHoldsUntilCaptureIsLostEvenWhenReleaseIsOutsideTheGallery(bool cancelCapture) => WithGallery((viewer, host, footer) =>
    {
        Button button = viewer.OverflowButton;
        Point center = Center(button, host);
        host.MouseMove(center);
        host.MouseDown(center, MouseButton.Left);
        IPointer pointer = (IPointer)Field("_lastPointer").GetValue(viewer)!;
        Assert.NotNull(pointer.Captured);
        Point outsideGallery = new(200, 16);
        host.MouseMove(outsideGallery, RawInputModifiers.LeftMouseButton);
        Tick(viewer, age: true);
        Assert.True(footer.IsVisible);

        if (cancelCapture) pointer.Capture(null);
        else host.MouseUp(outsideGallery, MouseButton.Left);
        Assert.Empty((HashSet<IPointer>)Field("_pressedPointers").GetValue(viewer)!);
        Assert.True(viewer.Focus(NavigationMethod.Tab));
        Tick(viewer);
        Assert.True(footer.IsVisible);
        Tick(viewer, age: true);
        Assert.False(footer.IsVisible);
    });

    [Theory]
    [InlineData("en", "Info", "Edit", "Help")]
    [InlineData("de", "Info", "Bearbeiten", "Hilfe")]
    [InlineData("ja", "情報", "編集", "ヘルプ")]
    public void WideLabelsFitBesideCentredNavigationAndShrinkWithoutReplacingButtons(
        string language, string info, string edit, string help) => WithGallery((viewer, host, _) =>
    {
        Texts.SetLanguage(language);
        host.UpdateLayout();
        Button context = Find<Button>(viewer, "GalleryToggleContext");
        Button tags = Find<Button>(viewer, "GalleryTags");
        Button shortcuts = Find<Button>(viewer, "GalleryHelp");
        GalleryToolbarPanel toolbar = Find<GalleryToolbarPanel>(viewer, "GalleryToolbar");
        var content = Assert.IsType<GalleryToolbarActionContent>(context.Content);
        Assert.Equal(info, Label(context));
        Assert.Equal(edit, Label(tags));
        Assert.Equal(help, Label(shortcuts));
        string? name = AutomationProperties.GetName(context);
        object? tip = ToolTip.GetTip(context);
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.NotNull(tip);

        BooruReviewTestPlatform.Resize(host, 760);
        Assert.Same(content, context.Content);
        Assert.False(content.ShowLabel);
        Assert.Equal(name, AutomationProperties.GetName(context));
        Assert.Equal(tip, ToolTip.GetTip(context));

        BooruReviewTestPlatform.Resize(host, 2000);
        Assert.Same(content, context.Content);
        if (Label(context) is { } interimLabel) Assert.Equal(info, interimLabel);
        else
        {
            // Recovering the label must fit beside the centred pager and leave the return reserve.
            double sideRoom = toolbar.Bounds.Width - toolbar.Children[1].Bounds.Right - WorkspaceMetrics.Space8;
            double unused = sideRoom - toolbar.Children[2].Bounds.Width;
            Assert.True(unused < content.LabelWidth + ToolbarLabelTiers.LabelReturnRoom);
        }

        BooruReviewTestPlatform.Resize(host, 2304);
        Assert.Same(content, context.Content);
        Assert.Equal(info, Label(context));
        Control navigation = toolbar.Children[1];
        Assert.InRange(Math.Abs(navigation.Bounds.Center.X - toolbar.Bounds.Width / 2), 0, 1);
        Assert.True(toolbar.Children[2].Bounds.Left >= navigation.Bounds.Right + 8);
    });

    private static string? Label(Button button) => Assert.IsType<GalleryToolbarActionContent>(button.Content) is { ShowLabel: true } content
        ? Assert.IsType<TextBlock>(content.Children[1]).Text : null;

    private static void ShowPortrait(GalleryViewer viewer, IReadOnlyList<GalleryEntry> entries)
    {
        viewer.DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
            (new RenderTargetBitmap(new PixelSize(480, 960)), new(480, 960, "PNG", false)));
        BooruComponentDispatcher.Wait(viewer.ShowAsync(entries[0], entries, 1, CancellationToken.None));
        viewer.SetPosition($"1 of {entries.Count}", previous: false, next: true);
    }

    private static Rect InViewer(Control control, GalleryViewer viewer) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(viewer)!.Value);

    private static void AssertRect(Rect expected, Rect actual)
    {
        Assert.InRange(Math.Abs(expected.Left - actual.Left), 0, 1);
        Assert.InRange(Math.Abs(expected.Right - actual.Right), 0, 1);
        Assert.InRange(Math.Abs(expected.Top - actual.Top), 0, 1);
        Assert.InRange(Math.Abs(expected.Bottom - actual.Bottom), 0, 1);
    }

    private static void WithGallery(Action<GalleryViewer, Window, Control> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            await using var viewer = new GalleryViewer();
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow, OverlayControls: true, AutoHideControls: true));
            viewer.SetPosition("10 of 333", true, true);
            Grid content = new() { RowDefinitions = new RowDefinitions("32,*") };
            content.Children.Add(new Border { Background = Brushes.Transparent });
            content.Children.Add(viewer);
            Grid.SetRow(viewer, 1);
            Window host = new() { Width = 2304, Height = 680, Content = content, Classes = { MotionPolicy.OffClass } };
            try
            {
                host.Show();
                host.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();
                Control footer = Find<Control>(viewer, "GalleryOverlayFooter");
                Assert.True(footer.IsVisible);
                test(viewer, host, footer);
            }
            finally
            {
                try { await viewer.DisposeAsync(); }
                finally { host.Close(); }
            }
            return true;
        }
    });

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        Assert.Single(viewer.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static Point Center(Control control, TopLevel window) =>
        control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;

    private static void Tick(GalleryViewer viewer, bool age = false)
    {
        if (age) Field("_lastOverlayActivity").SetValue(viewer, Stopwatch.GetTimestamp() - 60 * Stopwatch.Frequency);
        Invoke(viewer, "OnViewerInteractionTick");
    }

    private static FieldInfo Field(string name) => typeof(GalleryViewer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static void Invoke(GalleryViewer viewer, string name) =>
        typeof(GalleryViewer).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, null);
}
