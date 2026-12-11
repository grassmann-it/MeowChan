using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// r87 · one stage for the whole app. Every stage bar is the same <see cref="MediaStageBar"/>: ‹ position › · ★ ♡ 💬 ⧉ · … ⤢ in this order,
/// 40 DIP high, 4 DIP inset, 32 × 32 controls and 12 DIP after the navigation group; a slot a stage does not offer is empty and nothing moves
/// into it. The Media page geometry checks Tom's R50 finding: the stage begins directly under the header, the bar is its own row under the
/// picture, nothing overlaps and the picture lies completely inside the stage.
/// </summary>
[Collection("Localization")]
public sealed class MediaStageContractTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "877");

    internal static void AssertBarContract(MediaStageBar bar, string where)
    {
        Assert.Equal(MediaStageBar.Height40, bar.Bounds.Height, 0);
        IReadOnlyList<Control> shown = bar.VisibleControls();
        Assert.Same(bar.Previous, shown[0]);
        Assert.Same(bar.Position, shown[1]);
        Assert.Same(bar.Next, shown[2]);
        Rect[] rects = shown.Select(control => control.Bounds).ToArray();
        Assert.Equal(MediaStageBar.Inset, rects[0].X, 0);
        for (int i = 0; i < shown.Count; i++)
        {
            Control control = shown[i];
            if (control is Button)
            {
                Assert.Equal(MediaStageBar.Control, control.Bounds.Width, 0);
                Assert.Equal(MediaStageBar.Control, control.Bounds.Height, 0);
            }
            Assert.True(control.Bounds.Center.Y is > 19 and < 21, $"{where}: {control.Name} is not centred in the bar");
            if (i > 0) Assert.True(rects[i].X >= rects[i - 1].Right - 0.5, $"{where}: {control.Name} overlaps or precedes {shown[i - 1].Name}");
        }
        Assert.True(bar.Position.Bounds.Width >= DockStageMetrics.PositionWidth - 0.5, $"{where}: the position is narrower than 52");
        Assert.True(bar.Position.Bounds.Width + 0.5 >= bar.Position.DesiredSize.Width, $"{where}: the position text is cut");
        Assert.True(bar.Position.TextTrimming == Avalonia.Media.TextTrimming.None, $"{where}: the position may not trim");
        Control? firstAction = shown.Skip(3).FirstOrDefault(control => control != bar.More && control != bar.Gallery);
        if (firstAction != null)
        {
            int slot = Array.FindIndex(MediaStageBar.Order, candidate => ReferenceEquals(bar[candidate], firstAction));
            Assert.Equal(bar.Next.Bounds.Right + bar.ActionGap(bar.Bounds.Width) + slot * MediaStageBar.Control, firstAction.Bounds.X, 0);
        }
        if (bar.Gallery is { IsVisible: true } enlarge)
            Assert.Equal(bar.Bounds.Width - MediaStageBar.Inset, enlarge.Bounds.Right, 0);
        if (bar.More is { IsVisible: true } more)
            Assert.Equal(bar.Bounds.Width - MediaStageBar.Inset - MediaStageBar.Control, more.Bounds.Right, 0);
        int[] order = shown.Skip(3).Select(control => Array.FindIndex(MediaStageBar.Order, slot => ReferenceEquals(bar[slot], control))).ToArray();
        Assert.Equal(order.OrderBy(value => value), order);
    }

    [Fact]
    public void TheBarKeepsOneOrderSizeAndCompletePositionAtEveryWidth() => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaStageBar bar = new("ContractBar");
        Button rate = MediaStageBar.Action("ContractRate", "star", null, () => { });
        ToggleButton favorite = new() { Name = "ContractFavorite" };
        ToggleButton post = new() { Name = "ContractPost" };
        Button occurrences = MediaStageBar.Action("ContractOccurrences", "copy", null, () => { });
        Button more = MediaStageBar.MoreButton("ContractMore", _ => null);
        Button enlarge = MediaStageBar.Action("ContractEnlarge", "maximize-2", null, () => { });
        // Attached out of order on purpose: the bar arranges by slot, not by insertion.
        bar.Attach(MediaStageSlot.Enlarge, enlarge);
        bar.Attach(MediaStageSlot.Occurrences, occurrences);
        bar.Attach(MediaStageSlot.Rate, rate);
        bar.Attach(MediaStageSlot.More, more);
        bar.Attach(MediaStageSlot.Post, post);
        bar.Attach(MediaStageSlot.Favorite, favorite);
        // The bar gets its width directly: a headless window keeps a minimum width above 300 DIP.
        bar.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        Window window = new() { Content = bar, Width = 600, Height = 120, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            foreach ((int index, int count) in new[] { (6, 29), (1234, 1234) })
            {
                bar.SetPosition(index, count, Texts.T("reader.sidebar.position", index, count));
                foreach (double width in new[] { 500d, 360, 320, 299 })
                {
                    bar.Width = width;
                    window.UpdateLayout();
                    Assert.Equal($"{index} / {count}", bar.Position.Text);
                    AssertBarContract(bar, $"{width} DIP, {index}/{count}");
                    // Under 300 DIP ⧉ steps back (the stage menu keeps it); at full width every slot is on the bar.
                    if (width < DockStageMetrics.OccurrenceOverflowWidth)
                    {
                        Assert.DoesNotContain(occurrences, bar.VisibleControls());
                        Assert.False(occurrences.IsTabStop);
                    }
                    else if (width >= 360 || index == 6) Assert.Equal(9, bar.VisibleControls().Count);
                }
            }
            bar.SetPosition(1, 3, null);
            Assert.False(bar.Previous.IsEnabled);
            Assert.True(bar.Next.IsEnabled);
            // A stage without ♡ (Booru) or 💬 (Downloads › Posts): the slot stays empty, the others keep their order.
            bar.Width = 500;
            window.UpdateLayout();
            Rect occurrencesBefore = occurrences.Bounds, moreBefore = more.Bounds;
            bar.Attach(MediaStageSlot.Favorite, null);
            post.IsVisible = false;
            enlarge.IsVisible = false;
            window.UpdateLayout();
            AssertBarContract(bar, "without ♡ and 💬");
            Assert.Equal(bar.Next.Bounds.Right + MediaStageBar.GroupGap, rate.Bounds.X, 0);
            Assert.Equal(occurrencesBefore, occurrences.Bounds);
            Assert.Equal(moreBefore, more.Bounds);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [Fact]
    public void MixedFormatsKeepTheSameActionAndSectionBoundsWithoutDetachingThePicture() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Texts.Initialize();
            MediaInfoSection post = new(MediaInfoSectionKind.Post, "media.sections.post");
            post.Present(() => new Border { Height = 410 });
            MediaStageBar bar = new("FormatStage");
            var picture = new Border();
            MediaStageLayout stage = new(picture, bar, new MediaInfoSections(post));
            Window window = new() { Content = stage, Width = 420, Height = 450 };
            int detached = 0;
            picture.DetachedFromVisualTree += (_, _) => detached++;
            using var wide = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(640, 360));
            using var tall = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(360, 640));
            try
            {
                window.Show();
                picture.Child = new Image { Source = wide };
                ContextGestures.Settle(window);
                Rect barFirst = Bounds(bar, window), postFirst = Bounds(post.Header, window);
                picture.Child = new Image { Source = tall };
                ContextGestures.Settle(window);
                Assert.Equal(barFirst, Bounds(bar, window));
                Assert.Equal(postFirst, Bounds(post.Header, window));
                picture.Child = new Border { Child = new Slider(), MinHeight = 32 };
                ContextGestures.Settle(window);
                Assert.Equal(barFirst, Bounds(bar, window));
                Assert.Equal(postFirst, Bounds(post.Header, window));
                Assert.Equal(0, detached);
                ScrollViewer scroll = (ScrollViewer)stage.Child!;
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                scroll.Offset = new Vector(0, 40);
                ContextGestures.Settle(window);
                post.Clear();
                ContextGestures.Settle(window);
                Assert.Equal(40, scroll.Offset.Y);

                stage.Horizontal = true;
                ReaderMediaSidebarLayoutTests.Layout(stage, new Size(1900, 382));
                Assert.Equal(382, picture.Bounds.Height);
                Assert.Equal(0, detached);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(320, 640, 360, "quer")]
    [InlineData(320, 360, 640, "hoch")]
    [InlineData(320, 640, 360, "video")]
    [InlineData(420, 640, 360, "quer")]
    [InlineData(500, 640, 360, "quer")]
    [InlineData(500, 360, 640, "hoch")]
    [InlineData(500, 640, 360, "video")]
    public void TheMediaPanelKeepsTheStageAndPostSeparateDuringRedocking(
        int panelSize, int pictureWidth, int pictureHeight, string media) => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, ThreadId);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new("media-1", "original", "neutral.png", "neutral.png", PngBytes(pictureWidth, pictureHeight)),
            new("media-2", "original", "second.png", "second.png", PngBytes(pictureHeight, pictureWidth)));
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using var archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease);
            await archive.CapturePreservingRevisionsAsync(new(ThreadId, "https://offline.invalid/877", "Synthetic thread",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
                [
                    new("877", 0, PostFieldPresence.All, Html: "Synthetic post with an attachment",
                        Attachments: [new(0, "media-1", Url: "https://offline.invalid/neutral.png", OriginalFileName: "neutral.png")]),
                    new("878", 1, PostFieldPresence.All, Html: "Synthetic reply",
                        Attachments: [new(0, "media-2", Url: "https://offline.invalid/second.png", OriginalFileName: "second.png")])
                ]));
        }
        PrivateTagStoreSnapshot tags;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path)) tags = new PrivateTagStore(profile.Path, lease).ReadSnapshot();

        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ReadUserData = () => new MediaLibraryUserData(tags, [], []),
            OpenGallery = (_, _) => Task.CompletedTask
        };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = panelSize, TagList = false }, save: false);
        Window window = new() { Content = page, Width = 1916, Height = 1035, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            int selected = Enumerable.Range(0, page.Tiles.Count).Single(index => page.Tiles[index].Entry.Name == "neutral.png");
            page.Grid.SelectedIndex = selected;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelTask.IsCompleted && panel.Picture.Source != null && panel.Picture.Bounds.Width > 0
                    && page.PostDock is { HasPost: true };
            }, "the Media panel picture");
            await page.PanelTask;
            MediaPictureHoverTests.AssertPictureSurvivesHover(window, panel.Picture);

            MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);
            MediaStageBar bar = dock.StageBar;
            Assert.True(dock.IsExpanded);
            // Exercise the video fitting decorator with a known poster and aspect. The native run exercises playback.
            bool video = media == "video";
            if (!video)
            {
                ContextGestures.Settle(window);
                Rect before = Bounds(bar, panel);
                string firstPost = Assert.IsType<MediaLibraryTileRow>(page.PanelRow).Entry.PostId!;
                foreach (int index in new[] { 1 - selected, selected })
                {
                    page.Grid.SelectedIndex = index;
                    await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == index && page.PanelTask.IsCompleted
                        && !panel.IsShowingStalePicture && dock.HasPost, "the next Media picture and its post");
                    ContextGestures.Settle(window);
                    Assert.True(dock.IsExpanded);
                    Assert.Equal(index == selected, page.PanelRow!.Entry.PostId == firstPost);
                    Assert.Equal(before, Bounds(bar, panel));
                }
            }

            foreach ((string edge, MediaPanelSide side, MediaSidebarPlacement placement) in new[]
            {
                ("rechts", MediaPanelSide.Right, MediaSidebarPlacement.Right),
                ("unten", MediaPanelSide.Right, MediaSidebarPlacement.Bottom),
                ("links", MediaPanelSide.Left, MediaSidebarPlacement.Left),
                ("oben", MediaPanelSide.Right, MediaSidebarPlacement.Top)
            })
            {
                page.ApplyLayout(page.PageLayout with { PanelSide = side }, save: false);
                page.RestorePanelDock(placement, panelSize);
                bool bottom = placement is MediaSidebarPlacement.Bottom or MediaSidebarPlacement.Top;
                await BooruTestSupport.WaitAsync(() => dock.HasPost && page.PanelTask.IsCompleted, $"the Media post at {edge}");
                foreach (bool? preference in new bool?[] { null, false, true })
                {
                    page.RestorePanelPost(preference);
                    ContextGestures.Settle(window);
                    Assert.Same(panel, page.Panel);
                    Assert.Same(dock, page.PostDock);
                    Assert.Equal(bottom, panel.IsBottomDock);
                    Assert.True(dock.HasPost);
                    bool expanded = preference ?? true;
                    Assert.Equal(expanded, dock.IsExpanded);
                    if (video)
                    {
                        panel.SetVideoFrameAspect((double)pictureWidth / pictureHeight);
                        window.UpdateLayout();
                    }
                    if (!bottom)
                    {
                        Assert.Equal(panelSize, panel.Bounds.Width, 0);
                        Assert.Equal(side == MediaPanelSide.Left ? 0 : 2, Grid.GetColumn(panel));
                    }
                    else Assert.Equal(panelSize, panel.Bounds.Height + panel.Margin.Top + panel.Margin.Bottom, 0);

                    string state = $"{edge}-{panelSize}-{media}-{(expanded ? "offen" : "zu")}";
                    AssertBarContract(bar, state);
                    Assert.Null(bar[MediaStageSlot.Post]);
                    Assert.DoesNotContain(bar.Occurrences, bar.VisibleControls());
                    Assert.Contains(bar.More, bar.VisibleControls());
                    Assert.Equal($"{selected + 1} / 2", bar.Position.Text);
                    Rect header = Bounds(panel.HeaderRow, panel);
                    Rect card = Bounds(panel.Card, panel);
                    Rect barRect = Bounds(bar, panel);
                    Rect picture = Bounds(video ? panel.Frame : panel.Picture, panel);
                    Rect post = Bounds((Control)dock.Disclosure.Parent!, panel);
                    Assert.InRange(card.Top - header.Bottom, -0.5, 0.5);
                    Assert.Equal(DockStageMetrics.SectionHeaderHeight, dock.Disclosure.Bounds.Height);
                    Assert.True(card.Height > 0);
                    if (bottom)
                    {
                        Assert.InRange(barRect.Left - card.Right, WorkspaceMetrics.Space8 - 1, WorkspaceMetrics.Space8 + 1);
                        Assert.InRange(barRect.Top - card.Top, -0.5, 0.5);
                        Assert.Equal(dock.Bounds.Height, card.Height, 0.5);
                    }
                    else
                    {
                        Assert.Equal(DockStageMetrics.StageSlotHeight(dock.Bounds.Width, dock.Bounds.Height), card.Height, 0.5);
                        Assert.InRange(card.Bottom - barRect.Top, -0.5, 0.5);
                    }
                    Assert.True(post.Top >= barRect.Bottom - 0.5);
                    Assert.True(picture.Width > 0 && picture.Height > 0 && card.Inflate(0.5).Contains(picture),
                        $"{state}: picture {picture} must be inside stage {card}");
                    double fitted = Math.Min(card.Width / pictureWidth, card.Height / pictureHeight);
                    Assert.InRange(picture.Width, pictureWidth * fitted - 2, pictureWidth * fitted + 2);
                    Assert.InRange(picture.Height, pictureHeight * fitted - 2, pictureHeight * fitted + 2);
                    Assert.InRange(picture.Center.X, card.Center.X - 1.5, card.Center.X + 1.5);
                    Assert.InRange(picture.Center.Y, card.Center.Y - 1.5, card.Center.Y + 1.5);
                    Assert.DoesNotContain(panel.Card.GetVisualDescendants().OfType<Border>(), border => border.IsEffectivelyVisible
                        && border.TemplatedParent == null && border.BorderThickness != default);
                    Assert.Equal(expanded, dock.Replies.IsEffectivelyVisible && dock.Replies.IsAttachedToVisualTree());
                    if (!video && preference.HasValue) Capture(window, $"media-{state}");
                }
            }
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    /// <summary>
    /// r93: the reader's sidebar (Posts and Saved media) and the Tagging page use the same stage: the shared bar is its own row under the picture,
    /// the picture is centred and complete, no frame, no compact head in the picture, no filmstrip and no row of text buttons.
    /// </summary>
    [Theory]
    [InlineData("reader", 320, 900, 600)]
    [InlineData("reader", 500, 600, 900)]
    [InlineData("tagging", 320, 600, 900)]
    [InlineData("tagging", 500, 900, 600)]
    public void ReaderAndTaggingStagesUseTheSharedBarUnderAFramelessPicture(string kind, int width, int sourceWidth, int sourceHeight) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using Avalonia.Media.Imaging.RenderTargetBitmap bitmap = new(new PixelSize(sourceWidth, sourceHeight));
            bool tagging = kind == "tagging";
            ReaderMediaSidebar stage = tagging
                ? new ReaderMediaSidebar(keyboardActions: true, bottomColorLabel: true, keepInlineEditor: true)
                : new ReaderMediaSidebar();
            MediaStageBar bar = stage.AttachStageBar(tagging ? "TaggingStageBar" : "ReaderMediaStageBar", _ => true, rate: !tagging, sections: !tagging);
            Assert.Same(bar, stage.StageBar);
            stage.Describe("No. 7", "image.png", "", canOpen: true, mediumKey: "image");
            stage.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, mediumKey: "image");
            bar.SetPosition(2, 3, "2 / 3");
            // No filmstrip under the stage: ‹ › step instead.
            Assert.False(stage.ShowStrip(3, 1, 10, index => index + ".png", samePost: false));
            Assert.False(stage.StripVisible);
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(width, 600));

            AssertBarContract(bar, $"{kind} {width}");
            Assert.Same(stage.Open, bar.Gallery);
            Assert.NotNull(bar.More);
            Assert.NotNull(bar.Favorite);
            if (tagging) Assert.Null(bar.RateAndTag);
            else Assert.NotNull(bar.RateAndTag);
            Assert.Null(bar[MediaStageSlot.Post]);
            Assert.Equal(default, stage.BorderThickness);
            Assert.Equal(default, stage.Padding);

            Rect card = Bounds(stage.Card, stage);
            Rect barRect = Bounds(bar, stage);
            Rect picture = Bounds(stage.Picture, stage);
            Rect header = Bounds(stage.HeaderRow, stage);
            Assert.True(card.Height > 0 && card.Bottom <= barRect.Top + 0.5, $"{kind}: stage {card} overlaps the bar {barRect}");
            Assert.True(barRect.Top - card.Bottom < 1, $"{kind}: a gap stays between stage and bar");
            Assert.True(header.Bottom <= card.Top + 0.5, $"{kind}: the header {header} floats over the stage {card}");
            Assert.True(card.Top <= DockStageMetrics.HeaderHeight + 1, $"{kind}: the stage starts at {card.Top}");
            Assert.True(card.Inflate(0.5).Contains(picture), $"{kind}: picture {picture} is cut by the stage {card}");
            Assert.True(Math.Abs(picture.Center.X - card.Center.X) < 1.5 && Math.Abs(picture.Center.Y - card.Center.Y) < 1.5,
                $"{kind}: the picture {picture} is not centred in {card}");
            Assert.False(stage.HeaderRow.IsVisualAncestorOf(stage.Picture));
            Assert.True(stage.InfoToggle.IsEffectivelyVisible && card.Inflate(0.5).Contains(Bounds(stage.InfoToggle, stage)),
                $"{kind}: ⓘ is not at the picture corner");
            AssertNoFrameAround(stage.Card, picture, stage, kind);
            Assert.DoesNotContain(stage.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible
                && control.Name is "ReaderMediaSidebarBottomActions" or "ReaderMediaSidebarStripRow");
        });

    [Theory]
    [InlineData(320)]
    [InlineData(500)]
    public void TheBooruSideDockUsesTheSharedStepperBelowItsPicture(int width) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using MeowChan.Desktop.Booru.BooruMediaSidebar sidebar = new() { IsVisible = true };
            MediaStageBar bar = sidebar.Navigation;
            bar.SetPosition(3, 40, "3 / 40");
            ReaderMediaSidebarLayoutTests.Layout(sidebar, new Size(width, 700));
            AssertBarContract(bar, $"Booru {width}");
            Assert.Null(bar.RateAndTag);
            Assert.Null(bar.Gallery);
            Assert.Null(bar.Favorite);
            Rect preview = Bounds(sidebar.PreviewFrameForTests, sidebar);
            Rect barRect = Bounds(bar, sidebar);
            Rect actions = Bounds(sidebar.Actions, sidebar);
            Assert.False(sidebar.HeaderRow.IsVisualAncestorOf(bar));
            Assert.True(preview.Height > 0 && preview.Bottom <= barRect.Top + 0.5, $"preview {preview} overlaps the bar {barRect}");
            Assert.Equal(barRect.Top, actions.Top, 0);
            Assert.True(actions.Bottom <= Bounds(sidebar.Info, sidebar).Top + 0.5);
        });

    /// <summary>r93: the dialog stages (favourites, file search, manual import) carry the same bar instead of their own footer.</summary>
    [Theory]
    [InlineData("FavoritesStage", true)]
    [InlineData("FilenameSearchStage", false)]
    public void DialogStagesUseTheSharedBar(string name, bool openPicture) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            InspectorMediaGrid results = new();
            using DialogMediaStage stage = new(name, results, new ThumbnailDecodeGate(1), new(), "archive", openPicture: openPicture);
            stage.IsVisible = true;
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(420, 360));
            MediaStageBar bar = Assert.Single(stage.Children.OfType<MediaStageBar>());
            AssertBarContract(bar, name);
            Assert.NotNull(bar.More);
            Assert.Equal(openPicture, bar.Gallery!.IsVisible);
            // The old footer (stepper + ✕) is gone: the stage holds the picture and the bar only, closing is in "…" (and Esc).
            Assert.Equal(2, stage.Children.Count);
            Assert.DoesNotContain(bar.Children, child => child is PanelCloseButton);
            var picture = Assert.IsType<ReaderMediaSidebar>(stage.Children[0]);
            Assert.True(Bounds(picture, stage).Bottom <= Bounds(bar, stage).Top + 0.5);
        });

    // "No frame": no visible bordered element that encloses the picture (small badges and pills inside it are no frame).
    internal static void AssertNoFrameAround(Visual card, Rect picture, Visual root, string where)
    {
        foreach (Border border in card.GetVisualDescendants().OfType<Border>())
        {
            if (!border.IsEffectivelyVisible || border.TemplatedParent != null || border.BorderThickness == default) continue;
            Rect rect = Bounds(border, root);
            Assert.False(rect.Width >= picture.Width * 0.9 && rect.Height >= picture.Height * 0.9,
                $"{where}: {border.Name ?? border.GetType().Name} {rect} frames the picture {picture}");
        }
    }

    internal static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("MEOW_R87_CAPTURE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        window.UpdateLayout();
        using Avalonia.Media.Imaging.WriteableBitmap frame = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(window.CaptureRenderedFrame());
        frame.Save(Path.Combine(directory, name + ".png"));
    }

    private static Rect Bounds(Visual visual, Visual root) =>
        visual.TranslatePoint(default, root) is { } origin ? new Rect(origin, visual.Bounds.Size) : default;

    private static byte[] PngBytes(int width, int height)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.SlateGray);
        using SKPaint paint = new() { Color = SKColors.LightGray };
        surface.Canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 4f, paint);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
