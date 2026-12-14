using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderDockInteractionRegressionTests
{
    [Theory]
    [InlineData(ThreadPreviewPlacement.Right)]
    [InlineData(ThreadPreviewPlacement.Bottom)]
    public void InfoReflowsTheCurrentThreadWhileThePreviousReadIsStillPending(ThreadPreviewPlacement placement) => Run(async fixture =>
    {
        fixture.Window.SessionHost.Config.ThreadPreviewPlacement = placement;
        string media = Path.Combine(fixture.Window.SessionHost.ProfileDirectory, "fixture-media");
        string previous = Path.Combine(media, "1");
        string current = Path.Combine(media, "2");
        ConcurrentDictionary<CancellationToken, string> manifestReads = new();
        TaskCompletionSource releasePrevious = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseCurrent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable manifest = VirtualMediaManifests.Register(media, async (path, _, token) =>
        {
            manifestReads.TryAdd(token, path);
            await (path == previous ? releasePrevious.Task : releaseCurrent.Task);
            MediaAssetReference oldAsset = new("old", "old", "original", "old.png", Path.Combine(path, "old.png"),
                2048, new string('a', 64), "https://downloads.invalid/old.png", "old.png", true);
            return new MediaAssetSnapshot(path, MediaManifestStatus.Available, 1, null, path == previous ? [oldAsset] : []);
        });
        var first = Thread(1, directory: previous);
        fixture.ShowThreads([first with { Snapshot = first.Snapshot with
        {
            LastCheckAtUtc = DateTimeOffset.UtcNow, KnownMedia = 35
        } }, Thread(2, directory: current)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        Control info = fixture.Find<Control>("InspectorInfoBody");
        TextBlock lastCheck = fixture.Find<TextBlock>("InspectorInfoLastCheck");
        TextBlock mediaCount = fixture.Find<TextBlock>("InspectorInfoMedia");
        TextBlock storage = fixture.Find<TextBlock>("InspectorInfoStorage");
        try
        {
            if (placement == ThreadPreviewPlacement.Right)
            {
                Resize(1000);
                AssertRightInspector(overlay: true);
                Resize(1440);
                AssertRightInspector(overlay: false);
            }
            fixture.SelectInspectorTab("InspectorInfoTab");
            Task previousRead = fixture.Window.InspectorThreadInfoReadTask;
            CancellationToken oldToken = CurrentToken();
            await WaitForManifest(oldToken, previous);
            Assert.True(lastCheck.IsEffectivelyVisible);
            Assert.True(mediaCount.IsEffectivelyVisible);
            Assert.Equal(Texts.Count("media.count.media", 35), AutomationProperties.GetName(mediaCount));

            fixture.Select(2);
            Task currentRead = fixture.Window.InspectorThreadInfoReadTask;
            CancellationToken newToken = CurrentToken();
            Assert.NotEqual(oldToken, newToken);
            await WaitForManifest(newToken, current);
            Assert.True(oldToken.IsCancellationRequested);
            Assert.False(previousRead.IsCompleted);
            foreach (int width in new[] { 1000, 1440, 1000 })
            {
                Resize(width);
                if (placement == ThreadPreviewPlacement.Right) AssertRightInspector(overlay: width == 1000);
                Assert.True(info.IsEffectivelyVisible && info.Bounds.Width > 0);
                Assert.False(newToken.IsCancellationRequested);
                Assert.False(lastCheck.IsEffectivelyVisible);
                Assert.False(storage.IsEffectivelyVisible);
                Assert.Null(AutomationProperties.GetName(mediaCount));
                Assert.False(mediaCount.IsEffectivelyVisible);
            }
            releaseCurrent.SetResult();
            await currentRead.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Layout();
            AssertCurrentStorage();
            releasePrevious.SetResult();
            await previousRead.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Layout();
            AssertCurrentStorage();
            Assert.False(lastCheck.IsEffectivelyVisible);
            Assert.Null(AutomationProperties.GetName(mediaCount));

            if (placement == ThreadPreviewPlacement.Right)
            {
                TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
                Button settings = fixture.Find<Button>("InspectorMediaSettings");
                TabItem[] items = tabs.Items.OfType<TabItem>().Where(tab => tab.IsEffectivelyVisible).ToArray();
                Assert.Equal(3, items.Length);
                double pixel = 1 / fixture.Window.RenderScaling;
                Rect[] slots = items.Select(tab => new Rect(tab.TranslatePoint(default, fixture.Window)!.Value, tab.Bounds.Size)).ToArray();
                Assert.All(slots, slot => Assert.True(slot.Width > 0));
                Assert.InRange(slots.Max(slot => slot.Width) - slots.Min(slot => slot.Width), 0, pixel + 0.01);
                for (int i = 1; i < slots.Length; i++) Assert.InRange(Math.Abs(slots[i].Left - slots[i - 1].Right), 0, pixel + 0.01);
                Assert.True(slots[^1].Right <= settings.TranslatePoint(default, fixture.Window)!.Value.X + pixel);
            }

            void AssertCurrentStorage()
            {
                Assert.Equal("0 KiB", storage.Text);
                Assert.Equal(Texts.T("detail.infoUsedBytes", "0 KiB"), AutomationProperties.GetName(storage));
                Assert.True(storage.IsEffectivelyVisible && storage.Bounds.Width > 0 && storage.Bounds.Height > 0);
            }
        }
        finally
        {
            releasePrevious.TrySetResult();
            releaseCurrent.TrySetResult();
        }

        CancellationToken CurrentToken() => fixture.WindowField<CancellationTokenSource>("_inspectorThreadInfoRead").Token;

        Task WaitForManifest(CancellationToken token, string path) =>
            BooruTestSupport.WaitAsync(() => manifestReads.TryGetValue(token, out string? read) && read == path,
                "the Info read of " + path);

        void AssertRightInspector(bool overlay)
        {
            Control inspector = fixture.Find<Control>("WorkspaceInspector");
            Assert.True(inspector.IsEffectivelyVisible);
            Assert.Equal(overlay ? 0 : 2, Grid.GetColumn(inspector));
            Assert.Equal(overlay ? 3 : 1, Grid.GetColumnSpan(inspector));
            Assert.Equal(!overlay, fixture.Find<Control>("WorkspaceInspectorSplitter").IsEffectivelyVisible);
        }

        void Resize(int width)
        {
            BooruReviewTestPlatform.Resize(fixture.Window, width);
            fixture.Layout();
        }
    }, preparePlatform: () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    [Theory]
    [InlineData("de", 1280)]
    [InlineData("ru", 800)]
    public void CollectionCanBeDraggedFromTheToolbarAndTheOpenOverflow(string language, int width) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
        await using GalleryViewer viewer = new()
        {
            DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
                (new RenderTargetBitmap(new PixelSize(64, 96)), new(64, 96, "PNG", false)))
        };
        string oldLanguage = Texts.Language;
        Texts.SetLanguage(language);
        Window window = new() { Width = 1920, Height = 880, Content = viewer, Classes = { MotionPolicy.OffClass } };
        try
        {
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow,
                ImageSeconds: 60, OverlayControls: false, OverlayPostContext: false));
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            GalleryEntry entry = owner.Entries[0];
            await viewer.ShowAsync(entry, owner.Entries, 1, CancellationToken.None);
            List<GalleryEntry> opened = new();
            viewer.AddGalleryEntryToAlbum = _ => Task.CompletedTask;
            viewer.CheckGalleryEntryInCollection = current => { opened.Add(current); return Task.CompletedTask; };
            viewer.SetPosition(Texts.T("reader.sidebar.position", 99999, 999999), previous: true, next: true);
            ContextGestures.Settle(window);
            Button toolbar = Find(viewer, "GalleryCollectionDrag");
            Drag(toolbar, Find(viewer, "GalleryCollectionDrop"));
            Assert.Same(entry, Assert.Single(opened));

            viewer.PanelWidth = Config.GalleryPanelWidthMaximum;
            viewer.Configure(contextOpen: true, showShortcutHelp: false, videoAutoplay: false, videoStartMuted: true, videoVolume: 0);
            await viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle");
            BooruReviewTestPlatform.Resize(window, width);
            Assert.Equal(width, window.ClientSize.Width, 0);
            Assert.False(toolbar.IsEffectivelyVisible);
            ContextGestures.KeyStroke(viewer.OverflowButton, Key.Space, PhysicalKey.Space);
            Assert.True(viewer.IsOverflowOpen);
            ContextGestures.Settle(window);
            Button row = Assert.Single(viewer.OverflowItems, button => button.Name == "GalleryCollectionMenu");
            Button target = Find(viewer.OverflowMenuContent, "GalleryCollectionMenuDrop");
            Drag(row, target);
            Assert.False(viewer.IsOverflowOpen);
            Assert.Collection(opened, targetEntry => Assert.Same(entry, targetEntry), targetEntry => Assert.Same(entry, targetEntry));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(oldLanguage);
        }

        static Button Find(Control host, string name) => Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => button.Name == name);

        static void Drag(Button source, Button target)
        {
            Assert.True(source.IsEffectivelyVisible);
            TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(source));
            source.BringIntoView();
            ContextGestures.Settle(root);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            ContextGestures.Settle(root);
            Rect visible = PopupContentAssertions.VisibleBounds(source, root);
            Assert.True(visible.Width > 0 && visible.Height > 0, $"No hit area for {source.Name}.");
            Point from = visible.Center;
            Visual hit = Assert.IsAssignableFrom<Visual>(root.InputHitTest(from));
            Assert.Contains(source, hit.GetSelfAndVisualAncestors());
            Point local = Assert.IsType<Point>(root.TranslatePoint(from, source));
            ContextGestures.Press(source, MouseButton.Left, point: local);
            root.MouseMove(from + new Vector(8, 0), RawInputModifiers.LeftMouseButton);
            ContextGestures.Settle(root);
            Assert.True(target.IsEffectivelyVisible);
            Assert.Same(root, TopLevel.GetTopLevel(target));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            ContextGestures.Settle(root);
            Rect targetArea = PopupContentAssertions.VisibleBounds(target, root);
            Assert.True(targetArea.Width > 0 && targetArea.Height > 0, $"No hit area for {target.Name}.");
            Point to = targetArea.Center;
            Assert.True(new Rect(root.ClientSize).Contains(to));
            root.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.Contains("workspace-drop-target", target.Classes);
            root.MouseUp(to, MouseButton.Left);
            ContextGestures.Settle(root);
        }
    });
}
