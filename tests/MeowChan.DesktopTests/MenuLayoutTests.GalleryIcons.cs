using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

public sealed partial class MenuIconLayoutTests
{
    [Fact]
    public void CompactGalleryOverflowShowsActionMasksAndUpdatesTheMarksOnKeyPress() => OnUi(() =>
        BooruComponentDispatcher.Wait(ExerciseCompactGalleryIconsAsync()));

    [Fact]
    public void GalleryViewUsesTheSharedTriggerAndFilmstripIcons() => OnUi(() =>
        BooruComponentDispatcher.Wait(ExerciseLayoutIconsAsync()));

    [Theory]
    [InlineData("en", "Overlay / dock post panel")]
    [InlineData("de", "Post-Panel überlagern / andocken")]
    public void PostPanelPlacementAgreesAcrossHelpMenuAndTheBoundKey(string language, string placement) => OnUi(() =>
    {
        const string shared = "gallery.post-overlay-toggle";
        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            Texts.SetLanguage(language);
            ShortcutService.Publish(new ShortcutBindingsSection());
            BooruComponentDispatcher.Wait(CheckAsync());
        }
        finally { ShortcutService.Publish(original); }

        async Task CheckAsync()
        {
            await using var viewer = new GalleryViewer();
            viewer.Configure(contextOpen: true, showShortcutHelp: true, videoAutoplay: false, videoStartMuted: true, videoVolume: 0);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
            List<GalleryPlaybackPreferences> saved = [];
            viewer.PlaybackPreferencesChanged += saved.Add;
            WithWindow(viewer, _ =>
            {
                var toggle = Assert.IsType<ToggleButton>(Assert.Single(viewer.OverflowItems,
                    button => AutomationProperties.GetAutomationId(button) == "gallery.post-overlay-toggle"));
                GalleryViewer.OverflowItem item = Assert.IsType<GalleryViewer.OverflowItem>(toggle.Tag);
                Check(Key.A, KeyModifiers.Shift);
                Assert.True(toggle.IsChecked);
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(toggle.IsChecked);

                ShortcutService.Publish(new ShortcutBindingsSection().Set(shared, [ShortcutGesture.Parse("J")]));
                Settle(viewer);
                Check(Key.J, KeyModifiers.None);
                Assert.True(toggle.IsChecked);
                bool[] expectedPlacement = [true, false, true];
                Assert.Equal(expectedPlacement, saved.Select(preference => preference.OverlayPostContext));
                Assert.All(saved, preference => Assert.False(preference.AutoHideControls));

                void Check(Key key, KeyModifiers modifiers)
                {
                    var help = viewer.ShortcutHelp();
                    Assert.Contains(shared, help.Preferred);
                    var gallery = ShortcutTableModel.Build(ShortcutService.CurrentSection, ShortcutService.Current, help.Area, help.Preferred);
                    var reader = ShortcutTableModel.Build(ShortcutService.CurrentSection, ShortcutService.Current, ShortcutGroups.Reader);
                    ShortcutTableRow row = Assert.Single(gallery.Rows, command => command.CommandId == shared);
                    Assert.Equal(placement, row.Label);
                    Assert.DoesNotContain(reader.Query(new ShortcutTableQuery(Area: ShortcutGroups.Reader)).SelectMany(group => group.Rows),
                        command => command.CommandId == shared);
                    Assert.Equal(placement, item.Label.Text);
                    Assert.Equal(Assert.Single(row.GestureTexts), item.Gesture.Text);
                    KeyEventArgs press = new() { Key = key, KeyModifiers = modifiers, Source = viewer };
                    viewer.RouteKeyForTests(press);
                    Assert.True(press.Handled);
                }
            });
        }
    });

    [Fact]
    public void PlaybackViewKeepsLocalizedChoicesAndFocusAt150Percent() => OnUi(() =>
        BooruComponentDispatcher.Wait(ExerciseSettingsRowsAsync()));

    private static async Task ExerciseSettingsRowsAsync()
    {
        await using var viewer = new GalleryViewer();
        viewer.ApplyWorkView(WorkView.Advanced);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow, OverlayControls: false));
        viewer.SetPosition("1 of 8", true, true);
        WithWindow(viewer, window =>
        {
            window.SetRenderScaling(1.5);
            BooruReviewTestPlatform.Resize(window, 760);
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            ViewFlyout view = viewer.GalleryView;
            Settle(view.Surface);
            Assert.Equal(1.5, TopLevel.GetTopLevel(view.Surface)!.RenderScaling);
            var order = Assert.IsType<ToggleButton>(view.EditorOf("gallery.view.order.View"));
            var reverse = Assert.IsType<ToggleButton>(view.EditorOf("gallery.view.order.Reverse"));
            Assert.True(order.Focus(NavigationMethod.Directional));
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Settle(view.Surface);
                Assert.Equal(Texts.T("view.inOrder"), AutomationProperties.GetName(order));
                Assert.Equal(Texts.T("viewer.playback.order.reverse"), AutomationProperties.GetName(reverse));
                Assert.Same(order, Focused(view.Surface));
                Assert.InRange(RelativeBounds(reverse, view.Surface).Right, 0, view.Surface.Bounds.Width + 1);
            }
            Press(order, Key.Right);
            Assert.True(reverse.IsChecked);
            Assert.Same(reverse, Focused(view.Surface));
            Assert.True(view.Model.Find("gallery.view.order.Reverse")!.Checked);
            Assert.DoesNotContain(view.Surface.GetVisualDescendants(), child => child is NumericUpDown);
            Press(reverse, Key.Escape);
            Assert.False(view.IsOpen);
            Assert.Same(viewer.SlideshowMenuButton, Focused(viewer));
        });
    }

    private static async Task ExerciseCompactGalleryIconsAsync()
    {
        await using var viewer = new GalleryViewer();
        await using var player = new GalleryVideoPlayer();
        viewer.ApplyWorkView(WorkView.Advanced);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow, OverlayControls: false));
        viewer.SetPosition("1 of 8", true, true);
        GalleryPlaybackPreferences? preferences = null;
        viewer.PlaybackPreferencesChanged += next => preferences = next;

        Texts.SetLanguage("de");
        WithGalleryWindow(viewer, window =>
        {
            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.SetRenderScaling(1.5);
            BooruReviewTestPlatform.Resize(window, 760);
            Assert.True(viewer.IsCompactToolbar);
            Assert.True(viewer.OverflowButton.Focusable && viewer.OverflowButton.IsTabStop);
            Assert.True(viewer.Focus(NavigationMethod.Tab));
            viewer.SetOverflowOpen(true);
            Assert.True(viewer.IsOverflowOpen);
            Assert.True(viewer.LayoutSection.IsEffectivelyVisible);
            TopLevel popup = TopLevel.GetTopLevel(viewer.OverflowMenuContent)!;
            popup.SetRenderScaling(1.5);
            Settle(viewer.OverflowMenuContent);
            Assert.Equal(1.5, popup.RenderScaling);
            var viewport = Assert.IsType<ScrollContentPresenter>(viewer.OverflowMenuContent.FindAncestorOfType<ScrollContentPresenter>());

            MenuIconAudit.Verify("gallery-more", viewer.OverflowItems);
            foreach (Button row in viewer.OverflowItems.Where(row => row.IsEffectivelyVisible))
            {
                var entry = Assert.IsType<GalleryViewer.OverflowItem>(row.Tag);
                string expected = entry.Id switch
                {
                    "gallery.slideshow-pause-on-focus-loss" => "pause-circle",
                    "gallery.slideshow-picture-only" => "image",
                    "media.sidecar.import" => "download-cloud",
                    "gallery.fit-limit" => "zoom-in",
                    "gallery.wheel-browse" => "mouse-pointer",
                    "gallery.filmstrip-toggle" => "film",
                    "gallery.post-overlay-toggle" => "layers",
                    _ => CommandCatalog.Get(entry.Id).Icon
                };
                Assert.Equal(expected, entry.IconKey);
                var icon = Assert.IsType<Border>(entry.Icon.Content);
                var iconPart = Part<Viewbox>(entry.Icon, "PART_ChoiceIcon");
                bool showsActionIcon = entry.Icon.ToggleType == MenuItemToggleType.None;
                Assert.Equal(showsActionIcon, iconPart.IsEffectivelyVisible);
                Assert.Equal(!showsActionIcon && entry.Icon.IsChecked, Part<Border>(entry.Icon, "PART_CheckBar").IsEffectivelyVisible);
                if (showsActionIcon)
                {
                    Assert.True(iconPart.IsVisualAncestorOf(icon));
                    AssertMask(row, icon, expected);
                    AssertBefore(icon, entry.Label, row, 8);
                }
                Assert.Equal(new PixelSize(48, 48), CommandBindings.IconMask(expected).PixelSize);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(row)), entry.Id);
                Assert.InRange(RelativeBounds(entry.Label, viewport).Right, 0, viewport.Bounds.Width + 1);
                if (!string.IsNullOrEmpty(entry.Gesture.Text))
                {
                    AssertShortcut(row, entry.Label, entry.Gesture);
                    Assert.InRange(RelativeBounds(entry.Gesture, viewport).Right, 0, viewport.Bounds.Width + 1);
                }
            }

            ToggleButton Toggle(string id) => ById<ToggleButton>(viewer.OverflowMenuContent, id);

            void Flip(string id, string key, bool wasChecked)
            {
                ToggleButton row = Toggle(id);
                Border icon = AssertFlyout(row, key, wasChecked);
                Assert.True(row.Focus(NavigationMethod.Directional));
                Press(row, Key.Space);
                Assert.Same(icon, AssertFlyout(row, key, !wasChecked));
            }

            Flip("gallery.wheel-browse", "mouse-pointer", false);
            Assert.Equal(Config.GalleryWheelModeBrowse, viewer.WheelMode);
            Assert.True(viewer.FilmstripToggleButton.IsEffectivelyVisible);
            Settle(viewer.OverflowMenuContent);
            CaptureGalleryMenu(popup, "gallery-overflow-actions.png");

            BooruResultActionsTests.Click(viewer.OverflowViewButton);
            Settle(window);
            ViewFlyout view = viewer.GalleryView;
            Assert.True(view.IsOpen);
            Assert.False(viewer.IsOverflowOpen);
            Assert.Same(viewer.OverflowButton, view.Flyout.Target);
            ToggleSwitch filmstrip = Assert.IsType<ToggleSwitch>(view.EditorOf(GalleryLayoutMenu.FilmstripId));
            var filmstripPeer = Assert.IsAssignableFrom<ToggleButtonAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(filmstrip));
            var filmstripState = Assert.IsAssignableFrom<IToggleProvider>(filmstripPeer);
            Assert.Equal(Texts.T("gallery.layout.filmstrip"), filmstripPeer.GetName());
            Assert.Equal(ToggleState.On, filmstripState.ToggleState);
            Assert.True(filmstrip.Focus(NavigationMethod.Directional));
            Press(filmstrip, Key.Space);
            Assert.False(viewer.LayoutChoice(GalleryChromeMode.View).Filmstrip);
            Assert.True(view.IsOpen && filmstrip.IsFocused);
            Assert.Equal(ToggleState.Off, filmstripState.ToggleState);

            foreach (string id in new[] { "gallery.view.pause-on-focus-loss", "gallery.view.repeat" })
            {
                ToggleSwitch setting = Assert.IsType<ToggleSwitch>(view.EditorOf(id));
                Assert.False(setting.IsChecked);
                Assert.True(setting.Focus(NavigationMethod.Directional));
                Press(setting, Key.Space);
                Assert.True(setting.IsChecked == true && setting.IsFocused);
            }
            Assert.True(preferences?.PauseOnFocusLoss);
            Assert.True(preferences?.VideoRepeat);
            MenuItem playerRepeat = Assert.Single(player.PlayerMenu.Items.OfType<MenuItem>(), row => row.ToggleType == MenuItemToggleType.CheckBox);
            Assert.Equal("repeat", MenuIcons.KeyOf(playerRepeat));
            Assert.Same(CommandBindings.IconMask("repeat"), Assert.IsType<ImageBrush>(Assert.IsType<Border>(playerRepeat.Icon).OpacityMask).Source);
            view.Hide();
            viewer.SetOverflowOpen(true);
            Settle(viewer.OverflowMenuContent);

            foreach ((string id, string key) in new[] { ("gallery.post-overlay-toggle", "layers"), ("gallery.overlay-toggle", "sliders") })
            {
                ToggleButton row = Toggle(id);
                AssertFlyout(row, key, false);
                Assert.True(row.Focus(NavigationMethod.Directional));
                Press(row, Key.Space);
                Settle(window);
                Assert.False(viewer.IsOverflowOpen, id);
                Assert.True(viewer.IsFocused, $"{id}: expected picture focus, got {Focused(viewer)}.");
                viewer.SetOverflowOpen(true);
                Assert.True(viewer.IsOverflowOpen, id);
                AssertFlyout(row, key, true);
            }
            Assert.True(preferences?.OverlayPostContext);
            Assert.True(preferences?.OverlayControls);
            Assert.True(preferences?.AutoHideControls);
            viewer.SetOverflowOpen(false);
        });
    }

    private static async Task ExerciseLayoutIconsAsync()
    {
        await using var viewer = new GalleryViewer();
        viewer.ApplyWorkView(WorkView.Advanced);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false));
        WithWindow(viewer, window =>
        {
            Button layout = viewer.LayoutButton;
            var anchorIcon = Assert.IsType<Border>(Assert.IsType<GalleryToolbarActionContent>(layout.Content).Icon);
            AssertMask(layout, anchorIcon, CommandCatalog.Get(GalleryLayoutMenu.OpenCommandId).Icon);
            Assert.True(layout.Focusable && layout.IsTabStop);
            Button sidePanel = Assert.Single(viewer.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "GalleryToggleContext" && button.IsEffectivelyVisible);
            Assert.True(sidePanel.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.Same(viewer.OverflowButton, Focused(viewer));
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.Same(layout, Focused(viewer));
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Same(viewer.OverflowButton, Focused(viewer));
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Same(sidePanel, Focused(viewer));
            ContextGestures.KeyStroke(layout, Key.Enter, PhysicalKey.Enter);
            Assert.True(viewer.IsLayoutMenuOpen);

            ViewFlyout view = viewer.GalleryView;
            Settle(view.Surface);
            foreach (LayoutMenuRow model in viewer.LayoutMenuNow().Interactive.Where(row => row.Kind != LayoutMenuRowKind.Action))
            {
                Control row = Assert.IsAssignableFrom<Control>(view.EditorOf(model.Id));
                Assert.Equal(model.Label, AutomationProperties.GetName(row));
                if (model.Kind == LayoutMenuRowKind.Choice)
                {
                    var choice = Assert.IsType<ToggleButton>(row);
                    var icon = Assert.IsType<Border>(choice.Content);
                    AssertMask(choice, icon, model.Id == GalleryLayoutMenu.FilmstripTopId ? "panel-top" : "panel-bottom");
                }
                else Assert.Equal(model.Checked, Assert.IsType<ToggleSwitch>(row).IsChecked);
            }

            var info = Assert.IsType<ToggleSwitch>(view.EditorOf(GalleryLayoutMenu.InfoId));
            Assert.True(info.Focus(NavigationMethod.Directional));
            Press(info, Key.Space);
            Assert.False(viewer.LayoutChoice(GalleryChromeMode.View).Info);
            Assert.False(info.IsChecked);
            ContextGestures.KeyStroke(info, Key.Escape, PhysicalKey.Escape);
            Assert.False(viewer.IsLayoutMenuOpen);
            Assert.Same(layout, Focused(viewer));

            Assert.True(viewer.ModeViewButton.IsTabStop && viewer.ModeViewButton.Focus(NavigationMethod.Tab));
            ContextGestures.KeyStroke(viewer.ModeViewButton, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            Assert.True(view.IsOpen);
            Assert.Same(layout, view.Flyout.Target);
            var reset = Assert.IsType<Button>(view.EditorOf(GalleryLayoutMenu.ResetId));
            Assert.True(reset.Focus(NavigationMethod.Directional));
            Press(reset, Key.Enter);
            Assert.Equal(GalleryLayoutChoice.Default, viewer.LayoutChoice(GalleryChromeMode.View));
            Assert.False(view.IsOpen);
        });
    }

    private static void CaptureGalleryMenu(TopLevel popup, string name)
    {
        if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_ICON_CAPTURES") is not { Length: > 0 } output) return;
        double scale = popup.RenderScaling;
        var pixels = PixelSize.FromSizeWithDpi(popup.ClientSize, 96 * scale);
        using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
        bitmap.Render(popup);
        bitmap.Save(Path.Combine(output, name), PngBitmapEncoderOptions.Default);
    }
}
