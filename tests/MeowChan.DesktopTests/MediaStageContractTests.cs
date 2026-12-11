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
        if (firstAction != null) Assert.Equal(bar.Next.Bounds.Right + MediaStageBar.GroupGap, firstAction.Bounds.X, 0);
        if (bar.Gallery is { IsVisible: true } enlarge)
            Assert.Equal(bar.Bounds.Width - MediaStageBar.Inset, enlarge.Bounds.Right, 0);
        if (bar.More is { IsVisible: true } more && bar.Gallery is { IsVisible: true } gallery)
            Assert.Equal(gallery.Bounds.X, more.Bounds.Right, 0);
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
                    if (width < DockStageMetrics.OccurrenceOverflowWidth) Assert.DoesNotContain(occurrences, bar.VisibleControls());
                    else if (width >= 500) Assert.Equal(9, bar.VisibleControls().Count);
                }
            }
            bar.SetPosition(1, 3, null);
            Assert.False(bar.Previous.IsEnabled);
            Assert.True(bar.Next.IsEnabled);
            // A stage without ♡ (Booru) or 💬 (Downloads › Posts): the slot stays empty, the others keep their order.
            bar.Attach(MediaStageSlot.Favorite, null);
            bar.Attach(MediaStageSlot.Post, null);
            bar.Width = 500;
            window.UpdateLayout();
            AssertBarContract(bar, "without ♡ and 💬");
            Assert.Equal(bar.Next.Bounds.Right + MediaStageBar.GroupGap, rate.Bounds.X, 0);
            Assert.Equal(rate.Bounds.Right, occurrences.Bounds.X, 0);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [Theory]
    [InlineData(500, 640, 360)]
    [InlineData(500, 360, 640)]
    [InlineData(320, 640, 360)]
    [InlineData(320, 360, 640)]
    public void TheMediaPanelStageStartsUnderTheHeaderAndKeepsTheBarBelowThePicture(int panelWidth, int pictureWidth, int pictureHeight) =>
        BooruComponentDispatcher.Run(async () =>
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
        await ArchiveCleanupFixtures.RegisterAsync(profile.Path, downloads, ThreadId);
        PrivateTagStoreSnapshot tags;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path)) tags = new PrivateTagStore(profile.Path, lease).ReadSnapshot();

        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ReadUserData = () => new MediaLibraryUserData(tags, [], []),
            OpenGallery = (_, _) => Task.CompletedTask
        };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = panelWidth, TagList = false }, save: false);
        Window window = new() { Content = page, Width = 1600, Height = 850, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            page.Grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelTask.IsCompleted && panel.Picture.Source != null && panel.Picture.Bounds.Width > 0;
            }, "the Media panel picture");
            await page.PanelTask;
            window.UpdateLayout();

            MediaPostDock dock = Assert.IsType<MediaPostDock>(page.PostDock);
            MediaStageBar bar = dock.StageBar;
            AssertBarContract(bar, $"Media panel {panelWidth}");
            Assert.Same(bar[MediaStageSlot.Post], dock.Toggle);
            Assert.NotNull(bar.More);
            Assert.Equal("1 / 2", bar.Position.Text);

            Rect card = Bounds(panel.Card, panel);
            Rect barRect = Bounds(bar, panel);
            Rect picture = Bounds(panel.Picture, panel);
            Assert.True(card.Height > 0 && card.Bottom <= barRect.Top + 0.5, $"stage {card} overlaps the bar {barRect}");
            Assert.True(barRect.Top - card.Bottom < 1, $"a gap {barRect.Top - card.Bottom} stays between stage and bar");
            Assert.True(card.Top <= DockStageMetrics.HeaderHeight + 1, $"the stage starts at {card.Top}, not under the 48 DIP header");
            Assert.True(card.Inflate(0.5).Contains(picture), $"picture {picture} is cut by the stage {card}");
            double fitted = Math.Min(card.Width / pictureWidth, card.Height / pictureHeight);
            Assert.True(Math.Abs(picture.Width - pictureWidth * fitted) < 2 || Math.Abs(picture.Height - pictureHeight * fitted) < 2,
                $"the picture {picture} does not fill one axis of {card}");
            Assert.True(Math.Abs(picture.Center.X - card.Center.X) < 1.5 && Math.Abs(picture.Center.Y - card.Center.Y) < 1.5,
                $"the picture {picture} is not centred in {card}");
            Capture(window, $"media-{panelWidth}-{(pictureWidth > pictureHeight ? "quer" : "hoch")}");
            // No coloured frame around the picture (R50 finding 7): no visible own border inside the stage card.
            Assert.DoesNotContain(panel.Card.GetVisualDescendants().OfType<Border>(), border => border.IsEffectivelyVisible
                && border.TemplatedParent == null && border.BorderThickness != default);
        }
        finally { window.Close(); }
    });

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
