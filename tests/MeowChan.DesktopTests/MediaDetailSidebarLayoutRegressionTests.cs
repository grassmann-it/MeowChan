using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Logging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaDetailSidebarLayoutRegressionTests
{
    [Fact]
    public void SplitterSweepAndSelectionDuringLayoutConvergeWithoutCycles() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using var image = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
        using Stream clip = typeof(MediaDetailSidebarLayoutRegressionTests).Assembly
            .GetManifestResourceStream("MeowChan.DesktopTests.Fixtures.YtDlp.clip.mp4")!;
        using MemoryStream bytes = new();
        await clip.CopyToAsync(bytes);
        using var video = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false,
            image: bytes.ToArray(), fileName: "clip.mp4", resource: image.Binding!.Reference.Resource with { Thread = "44" });
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(image));
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(video));

        string[] names = Enumerable.Range(1, 24).Select(index => "sidebar_fixture_tag_" + index).ToArray();
        Assert.True(PrivateMediaTagTarget.TryCreate(image.Binding!.Reference, image.Attachment.MediaId,
            image.Attachment.Variant, TransferMediaRole.Original, image.Asset.Sha256, out var target, out _));
        PrivateTagStoreSnapshot snapshot;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            PrivateTagStore tags = new(profile.Path, lease);
            foreach (string name in names) tags.SetMedia(tags.Define(name).Tag, target, true);
            snapshot = tags.ReadSnapshot();
        }

        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ReadUserData = () => new MediaLibraryUserData(snapshot, [], []),
            PosterCacheDirectory = Path.Combine(profile.Path, "posters")
        };
        page.ConfigurePanelInfo(ReaderMediaPreferences.Default with { MediaSidebarPinned = true });
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 480, TagList = false }, save: false);
        page.RestorePanelDock(MediaSidebarPlacement.Right, AdaptiveMediaDockRules.BottomHeightDefault);
        Window window = new() { Content = page, Width = 1600, Height = 820, Classes = { MotionPolicy.OffClass } };
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        var panelLoads = new HashSet<Task>();
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        Logger.Sink = log;
        try
        {
            window.Show();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            var rows = Assert.IsType<MediaLibraryTileRow[]>(page.Grid.ItemsSource);
            Assert.Equal(2, rows.Length);
            int imageIndex = Assert.Single(rows, row => row.Entry.Kind == SavedMediaKind.Image).Index;
            int videoIndex = Assert.Single(rows, row => row.Entry.Kind == SavedMediaKind.Video).Index;
            var panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            Assert.True(panel.IsEffectivelyVisible && page.PanelHandle.IsEffectivelyVisible);
            page.Grid.SelectedIndex = imageIndex;
            await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == imageIndex, "the initial image to reach the sidebar");
            await page.PanelTask;
            ContextGestures.Settle(window);
            Assert.False(panel.Details.IsEffectivelyVisible);
            Assert.False(panel.FactsFlyout.IsOpen);
            Point start = page.PanelHandle.TranslatePoint(new Rect(page.PanelHandle.Bounds.Size).Center, window)!.Value;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.Contains(page.PanelHandle, Assert.IsAssignableFrom<Visual>(window.InputHitTest(start)).GetSelfAndVisualAncestors());
            bool dragStarted = false;
            page.PanelHandle.DragStarted += (_, _) => dragStarted = true;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            double narrowest = double.PositiveInfinity, widest = 0;
            double shortest = double.PositiveInfinity, tallest = 0;
            double[] deltas = [-16, -142, -215, -80, 45, 154, 227, 181, 111, 42, -50, 0];
            for (int step = 0; step < deltas.Length; step++)
            {
                bool showImage = step % 2 == 1;
                int index = showImage ? imageIndex : videoIndex;
                bool selectedDuringLayout = false;
                EventHandler<SizeChangedEventArgs>? select = null;
                select = (_, _) =>
                {
                    panel.SizeChanged -= select;
                    selectedDuringLayout = true;
                    page.Grid.SelectedIndex = index;
                };
                panel.SizeChanged += select;
                window.MouseMove(new Point(start.X + deltas[step], start.Y), RawInputModifiers.LeftMouseButton);
                window.UpdateLayout();
                narrowest = Math.Min(narrowest, panel.Bounds.Width);
                widest = Math.Max(widest, panel.Bounds.Width);
                window.PlatformImpl!.Resize(new Size(1600, step % 3 == 0 ? 980 : step % 3 == 1 ? 570 : 740), WindowResizeReason.User);
                window.UpdateLayout();
                await BooruTestSupport.WaitAsync(() => selectedDuringLayout && page.PanelRow?.Index == index
                    && panel.MetadataTask.IsCompleted, "the resized sidebar to present the selection made during layout");
                await panel.MetadataTask;
                // A new selection can replace PanelTask while the previous poster read still owns its file.
                panelLoads.Add(page.PanelTask);
                ContextGestures.Settle(window);
                Assert.Contains(rows[index].Name, panel.HeaderLine);
                Assert.Equal(!showImage, page.PanelVideo!.IsOffered);
                Assert.False(panel.Details.IsEffectivelyVisible);
                Assert.Equal(0, panel.Details.DesiredSize.Height);
                var facts = Assert.Single(((StackPanel)panel.FactsFlyout.Body.Content!).Children.OfType<StackPanel>())
                    .Children.OfType<MediaFactGrid>().Single();
                Assert.Contains(facts.Children.OfType<SelectableTextBlock>(), field => Avalonia.Automation.AutomationProperties.GetName(field) == rows[index].Name);
                AssertValidCells(facts);
                shortest = Math.Min(shortest, panel.Bounds.Height);
                tallest = Math.Max(tallest, panel.Bounds.Height);
            }
            window.MouseUp(start, MouseButton.Left);
            await page.PanelTask;
            ContextGestures.Settle(window);
            Assert.True(dragStarted, "The pointer press must start a drag on the Media divider.");
            Assert.True(widest - narrowest >= 250, $"Splitter sweep only covered {narrowest}–{widest} DIP.");
            Assert.True(tallest - shortest >= 250, $"Height sweep only covered {shortest}–{tallest} DIP.");
            Assert.Empty(log.Cycles);
        }
        finally
        {
            try
            {
                panelLoads.Add(page.PanelTask);
                panelLoads.Add(page.Panel?.MetadataTask ?? Task.CompletedTask);
                panelLoads.Add(page.ReleasePanelVideosForShutdown());
                await Task.WhenAll(panelLoads);
            }
            finally
            {
                try { window.Close(); }
                finally
                {
                    try
                    {
                        page.EndLifetime();
                        await BooruComponentDispatcher.WaitUntilAsync(
                            () => MediaLibraryTileView.PendingThumbnailLoads <= pendingBefore,
                            "the grid to release its thumbnail reads before deleting the media fixtures");
                    }
                    finally { Logger.Sink = previousSink; }
                }
            }
        }
    }, timeout: TimeSpan.FromSeconds(45));

    private static void AssertValidCells(Grid grid)
    {
        Assert.All(grid.Children, child =>
        {
            Assert.InRange(Grid.GetRow(child), 0, grid.RowDefinitions.Count - Grid.GetRowSpan(child));
            Assert.InRange(Grid.GetColumn(child), 0, grid.ColumnDefinitions.Count - Grid.GetColumnSpan(child));
        });
    }

    private sealed class LayoutCycleLog(ILogSink? previous) : ILogSink
    {
        internal ConcurrentQueue<string> Cycles { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            area == "Layout" && level >= LogEventLevel.Warning || previous?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (area == "Layout" && level >= LogEventLevel.Warning
                && (messageTemplate.Contains("cycle", StringComparison.OrdinalIgnoreCase)
                    || messageTemplate.Contains("loop", StringComparison.OrdinalIgnoreCase)))
                Cycles.Enqueue(messageTemplate + " " + string.Join(", ", propertyValues));
            if (previous?.IsEnabled(level, area) == true)
                previous.Log(level, area, source, messageTemplate, propertyValues);
        }
    }
}
