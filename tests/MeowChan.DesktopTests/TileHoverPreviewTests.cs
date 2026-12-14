using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class TileHoverPreviewTests
{
    [Fact]
    public void TileAndReaderHoverDefaultOnMigrateOlderProfilesAndPreserveExplicitOptOut()
    {
        Config fresh = new();
        Assert.True(fresh.TileHoverPreview);
        Assert.True(fresh.ReaderHoverEnlarge);
        Assert.Equal(Config.CurrentPreferenceDefaultsRevision, fresh.PreferenceDefaultsRevision);

        string[] legacyProfiles =
        [
            "{}",
            """{"PreferenceDefaultsRevision":2}""",
            """{"PreferenceDefaultsRevision":2,"TileHoverPreview":false,"ReaderHoverEnlarge":false}""",
            """{"PreferenceDefaultsRevision":10,"TileHoverPreview":false,"ReaderHoverEnlarge":false}""",
            """{"PreferenceDefaultsRevision":11,"TileHoverPreview":false,"ReaderHoverEnlarge":false}""",
            """{"TileHoverPreview":false,"ReaderHoverEnlarge":false,"PreferenceDefaultsRevision":10}"""
        ];
        foreach (string json in legacyProfiles)
        {
            Config migrated = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
            Assert.True(migrated.TileHoverPreview, json);
            Assert.True(migrated.ReaderHoverEnlarge, json);
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, migrated.PreferenceDefaultsRevision);
        }

        // Explicit opt-out on the current revision survives serialization, property order, copy, save/load and transfer.
        Config optedOut = new() { TileHoverPreview = false, ReaderHoverEnlarge = false };
        Config clone = optedOut.Clone();
        Assert.False(clone.TileHoverPreview);
        Assert.False(clone.ReaderHoverEnlarge);
        Config settings = new();
        settings.CopySettingsFieldsFrom(clone);
        Assert.False(settings.TileHoverPreview);
        Assert.False(settings.ReaderHoverEnlarge);
        Config profile = new();
        profile.CopyFrom(settings);
        Assert.False(profile.TileHoverPreview);
        Assert.False(profile.ReaderHoverEnlarge);

        using (TempDirectory directory = new())
        {
            profile.SaveConfig(directory.Path);
            Config reloaded = Config.LoadConfig(directory.Path);
            Assert.False(reloaded.TileHoverPreview);
            Assert.False(reloaded.ReaderHoverEnlarge);
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, reloaded.PreferenceDefaultsRevision);
        }

        string exported = SettingsTransfer.Export(profile, "1.2.0").ToJsonString();
        SettingsImportResult imported = SettingsTransfer.TryImport(exported);
        Assert.True(imported.IsSuccess);
        Assert.False(imported.Settings!.TileHoverPreview);
        Assert.False(imported.Settings.ReaderHoverEnlarge);

        string currentRevisionFirst = $$"""{"PreferenceDefaultsRevision":{{Config.CurrentPreferenceDefaultsRevision}},"TileHoverPreview":false,"ReaderHoverEnlarge":false}""";
        string currentRevisionLast = $$"""{"TileHoverPreview":false,"ReaderHoverEnlarge":false,"PreferenceDefaultsRevision":{{Config.CurrentPreferenceDefaultsRevision}}}""";
        foreach (string json in new[] { currentRevisionFirst, currentRevisionLast })
        {
            Config kept = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
            Assert.False(kept.TileHoverPreview, json);
            Assert.False(kept.ReaderHoverEnlarge, json);
        }

        Config damaged = JsonSerializer.Deserialize(
            $$"""{"PreferenceDefaultsRevision":{{Config.CurrentPreferenceDefaultsRevision}},"TileHoverPreview":null}""",
            ConfigJsonContext.Default.Config)!;
        Assert.True(damaged.TileHoverPreview);
    }

    [Fact]
    public void SettingsEditorShowsHoverTogglesOnByDefaultAndResetsOptOutToOn() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            Config config = new();
            using SettingsEditor editor = new(config) { IsAvailable = true };
            Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                editor.SelectCategory("settings.reading-media");
                ContextGestures.Settle(window);

                ToggleSwitch tileSwitch = editor.FindControl<ToggleSwitch>("TileHoverPreviewInput")!;
                ToggleSwitch readerSwitch = editor.FindControl<ToggleSwitch>("ReaderHoverEnlargeInput")!;
                Assert.True(editor.TileHoverPreview);
                Assert.True(editor.ReaderHoverEnlarge);
                Assert.True(tileSwitch.IsChecked);
                Assert.True(readerSwitch.IsChecked);
                Assert.Equal(0, editor.ModifiedSettingsCount);

                editor.TileHoverPreview = false;
                editor.ReaderHoverEnlarge = false;
                ContextGestures.Settle(window);
                Assert.False(tileSwitch.IsChecked);
                Assert.False(readerSwitch.IsChecked);
                Assert.Equal(2, editor.ModifiedSettingsCount);

                editor.ResetDraft(SettingsEditor.SettingsResetScope.ReadingMedia);
                ContextGestures.Settle(window);
                Assert.True(editor.TileHoverPreview);
                Assert.True(editor.ReaderHoverEnlarge);
                Assert.True(tileSwitch.IsChecked);
                Assert.True(readerSwitch.IsChecked);
                Assert.Equal(0, editor.ModifiedSettingsCount);
            }
            finally { window.Close(); }

            Assert.Contains("On by default", Texts.T("settings.tileHoverPreviewHint"), StringComparison.Ordinal);
            Assert.Contains("On by default", Texts.T("settings.reader.hoverEnlarge.hint"), StringComparison.Ordinal);
            Texts.SetLanguage("de");
            Assert.Contains("Standardmäßig an", Texts.T("settings.tileHoverPreviewHint"), StringComparison.Ordinal);
            Assert.Contains("Standardmäßig an", Texts.T("settings.reader.hoverEnlarge.hint"), StringComparison.Ordinal);
            foreach (string code in Texts.BundledPackCodes())
            {
                Texts.SetLanguage(code);
                Assert.Empty(Texts.Warnings);
                Assert.DoesNotContain("Off by default", Texts.T("settings.tileHoverPreviewHint"), StringComparison.Ordinal);
                Assert.DoesNotContain("Off by default", Texts.T("settings.reader.hoverEnlarge.hint"), StringComparison.Ordinal);
            }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void APreviewFitsOnEitherSideAndInANarrowWindowWithoutDistortingThePicture()
    {
        Size window = new(1100, 620), picture = new(300, 225);
        Rect left = new(50, 200, 190, 190), right = new(880, 200, 190, 190);
        Rect after = TileHoverPreview.Placement(left, window, picture)!.Value;
        Rect before = TileHoverPreview.Placement(right, window, picture)!.Value;
        Assert.True(after.Left > left.Right);
        Assert.True(before.Right < right.Left);
        Assert.True(after.Width > left.Width);
        Assert.Equal(4d / 3d, (after.Width - 10) / (after.Height - 10), 6);

        Size narrow = new(230, 160);
        Rect inside = TileHoverPreview.Placement(new Rect(25, 30, 180, 110), narrow, new Size(1, 200))!.Value;
        Assert.True(new Rect(narrow).Contains(inside));
        Assert.Null(TileHoverPreview.Placement(left, new Size(10, 10), picture));
    }

    [Fact]
    public void OverlayUsesTheCurrentPictureAndReleasesItOnInputOrInvalidation() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using WriteableBitmap one = new(new PixelSize(32, 24), new Vector(96, 96));
        using WriteableBitmap two = new(new PixelSize(24, 32), new Vector(96, 96));
        TileHoverPreview hover = new();
        Button first = Tile(20, one), second = Tile(200, two);
        Canvas content = new() { Background = Brushes.Transparent, Children = { first, second } };
        Window window = new() { Width = 700, Height = 400, Content = content };
        int moves = 0;
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            OverlayLayer layer = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(first));
            Assert.True(first.Focus(NavigationMethod.Tab));

            Move(first);
            PassDelay();
            Assert.False(hover.IsShowing);

            hover.Configure(true);
            Move(first);
            Assert.False(hover.IsShowing);
            Move(second);
            BooruComponentDispatcher.WaitUntil(() => hover.IsShowing, "the current tile preview");
            Canvas overlay = Assert.Single(layer.Children.OfType<Canvas>(), child => child.Name == "TileHoverPreviewOverlay");
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Border frame = Assert.IsType<Border>(Assert.Single(overlay.Children));
            Assert.True(frame.IsHitTestVisible);
            Assert.Contains(first, Assert.IsAssignableFrom<Visual>(
                window.InputHitTest(PointInWindow(first))).GetSelfAndVisualAncestors());
            Image image = Assert.Single(overlay.GetVisualDescendants().OfType<Image>());
            Assert.Same(two, image.Source);
            Assert.True(first.IsFocused);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(hover.IsShowing);
            Assert.Null(image.Source);

            Move(first);
            hover.Clear(first); // a thumbnail is about to be retired
            PassDelay();
            Assert.False(hover.IsShowing);
            Assert.Null(image.Source);

            Move(second);
            BooruComponentDispatcher.WaitUntil(() => hover.IsShowing, "another deliberate hover");
            window.MouseWheel(PointInWindow(second), new Vector(0, -1), RawInputModifiers.None);
            Assert.False(hover.IsShowing);
            Assert.Null(image.Source);

            Move(first);
            BooruComponentDispatcher.WaitUntil(() => hover.IsShowing, "the first tile preview");
            window.PlatformImpl!.Deactivated?.Invoke();
            Assert.False(hover.IsShowing);
            Assert.Null(image.Source);
        }
        finally
        {
            hover.Configure(false);
            window.Close();
        }

        Button Tile(double x, Bitmap bitmap)
        {
            Button button = new() { Width = 120, Height = 100 };
            Canvas.SetLeft(button, x);
            Canvas.SetTop(button, 30);
            button.PointerMoved += (_, pointer) => hover.Track(button, pointer, () => bitmap);
            return button;
        }

        Point PointInWindow(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

        void Move(Control control) => window.MouseMove(PointInWindow(control) + new Vector(++moves % 8, 0));

        static void PassDelay() => BooruComponentDispatcher.Wait(Task.Delay(TileHoverPreview.DelayMilliseconds + 100));
    });

    [Fact]
    public void KeyboardPreviewBorrowsTheBitmapAndClearsWhenAuthorizationOrScrollChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using WriteableBitmap bitmap = new(new PixelSize(96, 72), new Vector(96, 96));
        Button tile = new() { Width = 72, Height = 72 };
        Border content = new() { Height = 100 };
        ScrollViewer sibling = new() { Height = 40, Content = content };
        StackPanel children = new() { Children = { tile, sibling } };
        VisualLayerManager surface = new() { EnableOverlayLayer = true, Child = children };
        Window window = new() { Width = 640, Height = 480, Content = surface };
        TileHoverPreview preview = new();
        bool admitted = false;
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.UpdateLayout();
            Assert.True(tile.Focus(NavigationMethod.Tab));
            Assert.True(TransientHover.WindowUsable(tile));
            Assert.False(preview.ShowKeyboard(tile, () => bitmap, () => admitted && tile.IsFocused));
            Assert.Empty(surface.GetVisualDescendants().OfType<OverlayLayer>());

            // The Downloads post can refold immediately before P and change a
            // sibling scroll extent without scrolling the focused image.
            bool extentChanged = false;
            sibling.ScrollChanged += (_, e) => extentChanged |= e.ExtentDelta.Y != 0 && e.OffsetDelta == default;
            content.Height = 200;
            admitted = true;
            Assert.True(preview.ShowKeyboard(tile, () => bitmap, () => admitted && tile.IsFocused));
            Assert.True(extentChanged);
            Assert.False(preview.Enabled); // Explicit keyboard preview is available with automatic hover turned off.
            Assert.True(preview.IsKeyboardPreview);
            OverlayLayer layer = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(tile));
            Assert.Equal(surface.Bounds.Size, layer.Bounds.Size);
            Canvas overlay = Assert.Single(layer.Children.OfType<Canvas>(), child => child.Name == "TileHoverPreviewOverlay");
            Image image = Assert.Single(overlay.GetVisualDescendants().OfType<Image>());
            Assert.Same(bitmap, image.Source);

            admitted = false;
            BooruComponentDispatcher.WaitUntil(() => !preview.IsShowing, "revoked local preview authorization");
            Assert.Null(image.Source);

            admitted = true;
            Assert.True(preview.ShowKeyboard(tile, () => bitmap, () => admitted && tile.IsFocused));
            Point center = tile.TranslatePoint(new Point(36, 36), window)!.Value;
            window.MouseWheel(center, new Vector(0, -1), RawInputModifiers.None);
            Assert.False(preview.IsShowing);
            Assert.Null(image.Source);
            Assert.True(tile.IsFocused);

            layer.InvalidateArrange();
            EventHandler revokeDuringLayout = (_, _) => admitted = false;
            layer.LayoutUpdated += revokeDuringLayout;
            try
            {
                Assert.False(preview.ShowKeyboard(tile, () => bitmap, () => admitted && tile.IsFocused));
                Assert.False(admitted);
                Assert.Null(image.Source);
                Assert.False(preview.IsShowing);
            }
            finally { layer.LayoutUpdated -= revokeDuringLayout; }
        }
        finally
        {
            preview.Clear();
            window.Close();
        }
    });

    [Fact]
    public void BooruGridDismissesTheOpenOverlayWhenPrivacyChangesAndNeverRequestsMoreMedia() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            BooruPostView post = BooruUiFixtures.Post("101", rating: BooruRating.Sensitive, sample: true);
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(
                BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, post)));
            BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
            BooruWorkspaceContent privacy = new(new(BooruContentProfileState.Ready, rules, new(1, rules)));
            BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers,
                harness.Previews, harness.Clock, harness.Links.Actions) { Content = privacy };
            using BooruWorkbenchModel model = new(services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
            view.ConfigureTileHoverPreview(true);
            Window window = new() { Content = view, Width = 1040, Height = 750 };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            try
            {
                await BooruTestSupport.SearchAsync(model.Search, "cat");
                await BooruTestSupport.WaitAsync(() => view.GetVisualDescendants().OfType<Image>()
                    .Any(image => image.Source is Bitmap && Avalonia.Automation.AutomationProperties.GetAutomationId(image) == "BooruPreview:101"),
                    "the ready Booru thumbnail");
                Border frame = Assert.Single(view.GetVisualDescendants().OfType<Border>(), control =>
                    control.Name == "BooruPreviewFrame:101");
                Border tile = Assert.IsAssignableFrom<Border>(Assert.Single(view.TilePanel!.Children));
                Border caption = Assert.Single(tile.GetVisualDescendants().OfType<Border>(), border => border.Name == "BooruTileCaption:101");
                Assert.True(caption.IsEffectivelyVisible);
                BooruPreviewPresentation presentation = Assert.IsType<BooruPreviewPresentation>(frame.Child);
                Border protectedPicture = Assert.IsType<Border>(presentation.Children[0]);
                Image picture = Assert.IsType<Image>(protectedPicture.Child);
                OverlayLayer layer = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(frame));
                Assert.Equal(BooruPreviewTreatment.Show, presentation.Treatment);
                int requests = harness.Previews.Requests;

                MoveOnPicture(0);
                await BooruTestSupport.WaitAsync(() => Overlay() != null, "the admitted Booru hover");
                Image borrowed = Assert.Single(Overlay()!.GetVisualDescendants().OfType<Image>());
                Assert.Same(picture.Source, borrowed.Source);

                privacy.SetPreviewPrivacy(true);
                Assert.Equal(BooruPreviewTreatment.Blur, presentation.Treatment);
                Assert.IsType<BlurEffect>(protectedPicture.Effect);
                Assert.False(caption.IsEffectivelyVisible);
                Assert.Null(ToolTip.GetTip(tile));
                Assert.Null(Overlay());
                Assert.Null(borrowed.Source);

                Assert.True(presentation.Focus());
                KeyGesture reveal = Assert.IsType<KeyGesture>(CommandBindings.Gesture(CommandCatalog.BooruRevealPreview));
                window.KeyPress(reveal.Key, (RawInputModifiers)reveal.KeyModifiers, PhysicalKey.None, null);
                Assert.Null(protectedPicture.Effect); // A held reveal changes the tile, not its hover permission.
                Assert.False(caption.IsEffectivelyVisible);
                MoveOnPicture(2);
                await Task.Delay(TileHoverPreview.DelayMilliseconds + 100, BooruComponentDispatcher.Cancellation);
                Assert.Null(Overlay());
                window.KeyRelease(reveal.Key, (RawInputModifiers)reveal.KeyModifiers, PhysicalKey.None, null);

                privacy.SetPreviewPrivacy(false);
                Assert.True(caption.IsEffectivelyVisible);
                MoveOnPicture(4);
                rules = rules with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
                privacy.Publish(new(BooruContentProfileState.Ready, rules, new(2, rules)));
                await Task.Delay(TileHoverPreview.DelayMilliseconds + 100, BooruComponentDispatcher.Cancellation);
                Assert.Null(Overlay());
                Assert.False(caption.IsEffectivelyVisible);
                Assert.Null(ToolTip.GetTip(tile));
                Assert.Equal(requests, harness.Previews.Requests);
                Assert.Empty(harness.Previews.SampleRequests);
                Assert.Empty(harness.Queue.Loads);

                Canvas? Overlay() => layer.Children.OfType<Canvas>()
                    .SingleOrDefault(child => child.Name == "TileHoverPreviewOverlay");

                void MoveOnPicture(int offset)
                {
                    window.UpdateLayout();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Point position = frame.TranslatePoint(new Point(frame.Bounds.Width / 2 + offset, frame.Bounds.Height / 2), window)!.Value;
                    Assert.Contains(frame, Assert.IsAssignableFrom<Visual>(window.InputHitTest(position)).GetSelfAndVisualAncestors());
                    window.MouseMove(position);
                }
            }
            finally { window.Close(); }
        });
}
