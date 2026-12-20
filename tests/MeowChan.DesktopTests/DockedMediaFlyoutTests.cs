using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DockedMediaFlyoutTests
{
    [Theory]
    [InlineData(true, false, 1920, MediaSidebarPlacement.Right)]
    [InlineData(false, false, 1920, MediaSidebarPlacement.Right)]
    [InlineData(false, true, 1440, MediaSidebarPlacement.Bottom)]
    [InlineData(false, true, 650, MediaSidebarPlacement.Auto)]
    public void MediaAndArchiveSaveThroughTheSamePopupOnAllDocks(bool left, bool bottom, int width, MediaSidebarPlacement placement) =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            // Exercise the flyout fallback even on a wide side dock. The compact
            // drawer may use 45% of the stage height for inline editing.
            session.Config.TagDock = session.Config.TagDock with { InlineHeight = MediaTagDockPreferences.InlineHeightMaximum };
            window.PlatformImpl!.Resize(new Size(width, bottom ? 900 : 560), WindowResizeReason.User);
            ContextGestures.Settle(window);
            page.ConfigurePanelInfo(ReaderMediaPreferences.Default with
            {
                MediaSidebarInfo = "Always", MediaSidebarFacts = true, MediaSidebarPinned = true
            });
            page.ApplyLayout(page.PageLayout with
            {
                Panel = true, TagList = false, PanelSide = left ? MediaPanelSide.Left : MediaPanelSide.Right
            }, save: false);
            page.RestorePanelDock(placement, AdaptiveMediaDockRules.BottomHeightDefault);
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.IsPanelShown && page.Panel is ReaderMediaSidebar { CanUseMediaActions: true } panel
                    && panel.IsBottomDock == bottom && panel.Load.ShownKey == panel.DescribedMediumKey;
            }, $"the verified {placement} Media dock at {width} DIP with the picture arranged");

            ReaderMediaSidebar mediaPanel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            Assert.Equal(bottom, mediaPanel.IsBottomDock);
            if (!bottom)
                Assert.Equal(left, InWindow(mediaPanel) < InWindow(page.Grid));
            MediaLibraryEntry entry = page.PanelRow!.Entry;
            var subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
            FavoriteAssetKey key = new(entry.Thread, entry.MediaId!, entry.Variant!, entry.Sha256!);
            await CheckFactsAsync(mediaPanel);
            await CheckWritesAsync(session, subject, key, Star(mediaPanel), mediaPanel.Frame, "media");

            window.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ArchivePage archive = window.ArchivePage;
            archive.ApplyReaderMediaPreferences(archive.ReaderMedia with
            {
                Sidebar = true, SidebarAlways = true, SidebarRight = !left, SidebarPlacement = placement,
                MediaSidebarInfo = "Always", MediaSidebarFacts = true, MediaSidebarPinned = true
            });
            await archive.LoadThreadAsync(entry.Thread);
            await archive.MediaLoadTask;
            ListBox posts = archive.FindControl<ListBox>("ArchivePosts")!;
            posts.SelectedItem = Assert.Single(posts.Items.OfType<ArchivePostRow>(), post => post.Id == entry.PostId);
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return archive.IsMediaSidebarShown && archive.MediaSidebar is { CanUseMediaActions: true } panel
                    && panel.IsBottomDock == bottom && panel.Load.ShownKey == panel.DescribedMediumKey;
            }, $"the verified {placement} Archive dock at {width} DIP with the picture arranged");

            await archive.MediaSidebarTask;
            ContextGestures.Settle(window);
            ReaderMediaSidebar archivePanel = archive.MediaSidebar!;
            Assert.Equal(bottom, archivePanel.IsBottomDock);
            if (!bottom)
                Assert.Equal(left, InWindow(archivePanel) < InWindow(posts));
            await CheckFactsAsync(archivePanel);
            await CheckWritesAsync(session, subject, key, Star(archivePanel), archivePanel.Frame, "archive");

            double InWindow(Control control) => control.TranslatePoint(default, window)!.Value.X;
        }, duplicateBytes: false, width: width);

    [Fact]
    public void WhereElseAnchorsInsideMediaAndKeepsTheChosenOccurrence() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, _) =>
        {
            page.ApplyLayout(page.PageLayout with { Panel = true, TagList = false, PanelWidth = 420, PanelSide = MediaPanelSide.Right }, save: false);
            page.RestorePanelDock(MediaSidebarPlacement.Right, AdaptiveMediaDockRules.BottomHeightDefault);
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.IsPanelShown && page.PanelRow?.Tile.IsGroup == true && page.PostDock is { HasPost: true };
            }, "the Media dock with two occurrences");

            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            MediaStageBar bar = page.PostDock!.StageBar;
            Button anchor = Assert.IsType<Button>(bar.More);
            Assert.True(bar.IsOverflowed(MediaStageSlot.Occurrences));
            Assert.False(bar.Occurrences!.IsHitTestVisible);
            Assert.True(anchor.IsHitTestVisible && anchor.Opacity > 0);
            var menu = Open();
            LayoutMenuRow other = Assert.Single(menu.Model!.Interactive, row => row.Kind == LayoutMenuRowKind.Choice && !row.Checked);
            ContextGestures.Click(menu.ButtonOf(other.Id)!);
            Assert.Null(page.OccurrencesWindow);
            menu = Open();
            Assert.True(menu.Model!.Find(other.Id)!.Checked);
            RateAndTagWindowFixture.Escape(window);
            ContextGestures.Settle(window);
            Assert.False(menu.IsAttachedToVisualTree());

            LayoutMenuPanel Open()
            {
                ContextGestures.Click(anchor);
                ContextMenu context = Assert.IsType<ContextMenu>(anchor.ContextMenu);
                MenuItem locations = Assert.Single(context.Items.OfType<MenuItem>(),
                    item => Equals(item.Tag, "media.stage.overflow.Occurrences"));
                ContextGestures.ClickMenuItem(locations, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(locations)));
                FlyoutPresenter presenter = Assert.IsAssignableFrom<FlyoutPresenter>(PopupContentAssertions.Opened<FlyoutPresenter>(window, anchor));
                Border frame = Assert.IsType<Border>(presenter.Content);
                AssertDockPopup(frame, anchor, sidebar, sidebar.PopupHeader, 340);
                return Assert.IsType<LayoutMenuPanel>(Assert.IsType<ScrollViewer>(frame.Child).Content);
            }
        }, duplicateBytes: true);

    private static Button Star(ReaderMediaSidebar sidebar) => Assert.Single(sidebar.GetVisualDescendants().OfType<Button>(),
        button => AutomationProperties.GetAutomationId(button) == "ReaderMediaSidebarRateAndTag" && button.IsEffectivelyVisible);

    internal static async Task CheckFactsAsync(ReaderMediaSidebar sidebar)
    {
        Assert.False(sidebar.FactsFlyout.IsOpen);
        Assert.False(sidebar.InfoToggle.IsChecked);
        AssertNoEditor(sidebar);
        sidebar.RevealBars();
        await BooruTestSupport.WaitAsync(() => sidebar.InfoToggle.IsAttachedToVisualTree()
            && sidebar.InfoToggle.IsEffectivelyVisible && sidebar.InfoToggle.Bounds.Width > 0, "the mounted details button");
        await sidebar.MetadataTask;
        ContextGestures.Settle(TopLevel.GetTopLevel(sidebar)!);
        var frame = sidebar.Frame.Bounds;
        Assert.True(frame.Height > 0);
        ContextGestures.Click(sidebar.InfoToggle);
        await BooruTestSupport.WaitAsync(() => sidebar.FactsFlyout.IsOpen && sidebar.FactsFlyout.Body.Bounds.Height > 0,
            "the detached file details");
        AssertDockPopup(Assert.IsType<Border>(sidebar.FactsFlyout.Content), sidebar.InfoToggle,
            sidebar.FactsPopupArea ?? sidebar, sidebar.FactsPopupArea == null ? sidebar.PopupHeader : null, 280);
        Assert.DoesNotContain(sidebar.FactsFlyout.Body, sidebar.GetVisualDescendants());
        Assert.Contains(sidebar.FactsFlyout.Body.GetVisualDescendants().OfType<SelectableTextBlock>(),
            field => AutomationProperties.GetAutomationId(field) == "ReaderMediaSidebarFactFile");
        Assert.Equal(frame, sidebar.Frame.Bounds);
        AssertNoEditor(sidebar);
        ContextGestures.Click(sidebar.InfoToggle);
        Assert.False(sidebar.FactsFlyout.IsOpen);
        Assert.Equal(frame, sidebar.Frame.Bounds);
    }

    [Theory]
    [InlineData(120, false, 156)]
    [InlineData(450, true, 342)]
    public void DockPopupFitsThePreferredSideWithAnEightDipGap(int anchorY, bool above, double expectedY)
    {
        Rect dock = new(900, 100, 320, 480);
        Rect anchor = new(1150, anchorY, 28, 28);
        DockFlyoutPlacement.Plan plan = Assert.IsType<DockFlyoutPlacement.Plan>(DockFlyoutPlacement.Fit(dock, anchor, 800));
        Assert.Equal(above, plan.Above);
        Assert.Equal(new Point(900, expectedY), plan.Origin(new Size(280, 100)));
        Assert.Equal(new Point(1008, expectedY), plan.Origin(new Size(170, 100)));
    }

    internal static void AssertDockPopup(Control frame, Control anchor, Control region, Control? header, double preferredWidth,
        bool extendOutsideDock = false)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(anchor));
        ContextGestures.Settle(root);
        DockFlyoutPlacement.Plan plan = Assert.IsType<DockFlyoutPlacement.Plan>(DockFlyoutPlacement.For(anchor, region, header,
            extendOutsideDock ? preferredWidth : 0));
        Rect bounds = PopupContentAssertions.VisibleBounds(frame, root);
        Point origin = plan.Origin(bounds.Size);
        Assert.True(bounds.Height > 0);
        Assert.InRange(Math.Abs(bounds.Width - Math.Min(preferredWidth, plan.Area.Width)), 0, 1);
        Assert.InRange(Math.Abs(bounds.X - origin.X), 0, 1);
        Assert.InRange(Math.Abs(bounds.Y - origin.Y), 0, 1);
        Assert.True(plan.Area.Inflate(1).Contains(bounds));
    }

    private static void AssertNoEditor(ReaderMediaSidebar sidebar)
    {
        Assert.False(sidebar.Details.IsEffectivelyVisible);
        Assert.Equal(0, sidebar.Details.DesiredSize.Height);
        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), child => child.IsEffectivelyVisible &&
            (child is GalleryDecisionRow && sidebar.StageBar?.IsVisualAncestorOf(child) != true
                || child is QuickTagSurface || child.Name is "ReaderMediaSidebarInfoBar" or "ReaderMediaSidebarExtraFacts"
                || child is MediaColorLabelEditor && !ReferenceEquals(child, sidebar.StageBar?.DirectColorEditor)));
    }

    internal static async Task CheckWritesAsync(DesktopSessionHost session, MediaTagSubject subject, FavoriteAssetKey key,
        Button star, Control focus, string prefix)
    {
        string mouseTag = prefix + "-mouse";
        string keyboardTag = prefix + "-keyboard";
        TagId tag = (await session.DefinePrivateTagAsync(mouseTag)).Tag;
        await session.SetMediaRatingAsync(key, null);

        var bar = star.GetVisualAncestors().OfType<MediaStageBar>().Single();
        ToggleButton mouseStar = bar[MediaStageSlot.Rating]!.GetVisualDescendants().OfType<ToggleButton>().ElementAt(2);
        Assert.True(mouseStar.IsEffectivelyVisible && mouseStar.IsEffectivelyEnabled);
        TopLevel mouseRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(mouseStar));
        ContextGestures.Settle(mouseRoot);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Point mousePoint = Assert.IsType<Point>(mouseStar.TranslatePoint(new Rect(mouseStar.Bounds.Size).Center, mouseRoot));
        Assert.Contains(mouseStar, Assert.IsAssignableFrom<Visual>(mouseRoot.InputHitTest(mousePoint)).GetSelfAndVisualAncestors());
        BooruComponentDispatcher.RecordPhase($"clicking rating for {prefix} asset {key} and tag subject {subject}");
        ContextGestures.Click(mouseStar);
        BooruComponentDispatcher.RecordPhase($"waiting for the mouse rating of {prefix} asset {key}");
        await BooruTestSupport.WaitAsync(() => session.GetMediaRating(key) == 3, $"the mouse rating to be stored for {key}");
        ContextGestures.Click(star);
        QuickTagPopover popup = await ReadyAsync();
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popup.Surface);
        Assert.False(string.IsNullOrWhiteSpace(surface.TargetLabel));
        Assert.Contains(surface.TargetLabel.Trim(), surface.Title.Text);
        Assert.Equal(surface.Title.Text, ToolTip.GetTip(surface.Title));
        if (star.GetVisualAncestors().OfType<ReaderMediaSidebar>().FirstOrDefault() is { } sidebar)
        {
            AssertDockPopup(popup.Frame, star, sidebar, sidebar.PopupHeader, session.Config.TagDock.FlyoutWidth, extendOutsideDock: true);
            // r92: nothing to undo and an empty stamp take no room in the flyout (no grey boxes).
            Assert.False(surface.UndoButton.IsVisible || surface.StampButton.IsVisible);
        }
        surface.Suggestions = new DelegateQuickTagSuggestions(request =>
            [new(request.Snapshot.Find(tag)!.Name, tag, 9, QuickTagReason.Recent, 4)]);
        await BooruTestSupport.WaitAsync(() => surface.SuggestionButtons is [{ } button]
            && button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.Bounds.Width > 0,
            "the mounted mouse tag suggestion");
        Button suggestion = Assert.Single(surface.SuggestionButtons);
        AssertSuggestionMounted();
        TopLevel suggestionRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(suggestion));
        ContextGestures.Settle(suggestionRoot);
        suggestion.BringIntoView();
        ContextGestures.Settle(suggestionRoot);
        ContextGestures.CommitRender(suggestionRoot);
        AssertSuggestionMounted();
        Assert.Same(suggestion, Assert.Single(surface.SuggestionButtons));
        Point suggestionPoint = Assert.IsType<Point>(suggestion.TranslatePoint(new Rect(suggestion.Bounds.Size).Center, suggestionRoot));
        Assert.Contains(suggestion, Assert.IsAssignableFrom<Visual>(suggestionRoot.InputHitTest(suggestionPoint)).GetSelfAndVisualAncestors());
        ContextGestures.Click(suggestion);
        await BooruTestSupport.WaitAsync(() => HasTag(mouseTag), "the mouse tag to be stored");
        popup.Close();
        // Closing completes Result before the host refreshes the dock and restores focus.
        await popup.Result;
        await Dispatcher.UIThread.InvokeAsync(() => ContextGestures.Settle(mouseRoot), DispatcherPriority.ApplicationIdle);
        await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current == null && focus.Focus(), "focus in the media dock");

        TopLevel top = TopLevel.GetTopLevel(focus)!;
        RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        top.KeyPress(Key.T, primary | RawInputModifiers.Shift, PhysicalKey.T, "T");
        top.KeyRelease(Key.T, primary | RawInputModifiers.Shift, PhysicalKey.T, "T");
        QuickTagPopover keyboard = await ReadyAsync();
        var field = Assert.IsType<QuickTagSurface>(keyboard.Surface);
        field.FocusField();
        TopLevel root = TopLevel.GetTopLevel(field)!;
        Assert.True(field.Input.IsKeyboardFocusWithin);
        BooruComponentDispatcher.RecordPhase($"pressing Shift+5 for {prefix} asset {key} and tag subject {subject}");
        root.KeyPress(Key.D5, RawInputModifiers.Shift, PhysicalKey.Digit5, "%");
        root.KeyRelease(Key.D5, RawInputModifiers.Shift, PhysicalKey.Digit5, "%");
        BooruComponentDispatcher.RecordPhase($"waiting for the keyboard rating of {prefix} asset {key}");
        await BooruTestSupport.WaitAsync(() => session.GetMediaRating(key) == 5, $"the keyboard rating to be stored for {key}");
        await keyboard.DecisionWrite;
        Assert.True(keyboard.IsOpen && ReferenceEquals(keyboard, QuickTagPopover.Current),
            $"{prefix} lost its editor after rating, reason={keyboard.Reason}, attached={keyboard.Anchor.IsAttachedToVisualTree()}");
        QuickTagSurface input = Assert.IsType<QuickTagSurface>(keyboard.Surface);
        input.FocusField();
        Assert.True(input.Input.IsKeyboardFocusWithin);
        TopLevel inputRoot = TopLevel.GetTopLevel(input)!;
        inputRoot.KeyTextInput(keyboardTag);
        Assert.Equal(keyboardTag, input.Input.DraftText);
        input.Input.Dismiss();
        input.FocusField();
        Assert.True(input.Input.IsKeyboardFocusWithin);
        inputRoot.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        inputRoot.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await BooruTestSupport.WaitAsync(() => HasTag(keyboardTag), "the keyboard tag to be stored");
        Assert.True(HasTag(mouseTag));
        keyboard.Close();

        bool HasTag(string name) => session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject).Any(tag => tag.Name.Display == name) == true;

        void AssertSuggestionMounted() =>
            Assert.True(popup.IsOpen && ReferenceEquals(popup, QuickTagPopover.Current) && suggestion.IsAttachedToVisualTree(),
                $"{prefix} before suggestion click, open={popup.IsOpen}, reason={popup.Reason}, anchor attached={star.IsAttachedToVisualTree()}, " +
                $"anchor visible={star.IsEffectivelyVisible}, suggestion attached={suggestion.IsAttachedToVisualTree()}");

        static async Task<QuickTagPopover> ReadyAsync()
        {
            await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current is { IsOpen: true, DecisionRow.View.Available: true,
                Surface: { AwaitingFirstTarget: false, Input.IsEffectivelyEnabled: true } } popup && popup.Frame.GetVisualDescendants().OfType<MediaColorLabelEditor>().Any(),
                "the rating, label and tag popup");
            var open = QuickTagPopover.Current!;
            await open.MetadataTask;
            Assert.True(open.IsOpen);
            ContextGestures.Settle(TopLevel.GetTopLevel(open.Frame)!);
            var picker = Assert.Single(open.Frame.GetVisualDescendants().OfType<MediaColorLabelEditor>());
            var dot = Assert.IsType<Avalonia.Controls.Shapes.Ellipse>(picker.Content);
            Assert.Equal(new Size(11, 11), new Size(dot.Width, dot.Height));
            MenuFlyout palette = Assert.IsType<MenuFlyout>(picker.Flyout);
            Assert.False(palette.IsOpen);
            MenuItem[] choices = palette.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(MediaLabelColors.All.Count + 1, choices.Length);
            foreach (string color in MediaLabelColors.All)
            {
                MenuItem choice = Assert.Single(choices, item => AutomationProperties.GetName(item) == MediaLabelText.Name(color));
                StackPanel header = Assert.IsType<StackPanel>(choice.Header);
                var swatch = Assert.Single(header.Children.OfType<Avalonia.Controls.Shapes.Ellipse>());
                Assert.Equal(255, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(swatch.Fill).Color.A);
            }
            Assert.Equal(picker.Name + "Clear", Assert.Single(choices, item => item.ToggleType == MenuItemToggleType.None).Name);
            return open;
        }
    }
}
