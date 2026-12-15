using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class GallerySpreadPlanTests
{
    [Theory]
    [InlineData(false, new[] { 1, 0, 3, 2, -1 })]
    [InlineData(true, new[] { -1, 2, 1, 4, 3 })]
    public void CoverChoiceKeepsEveryImageInExactlyOneSpread(bool singleCover, int[] partners)
    {
        GalleryEntry[] entries = Entries("1.png", "2.png", "3.png", "4.png", "5.png");
        Assert.Equal(partners, Enumerable.Range(0, entries.Length)
            .Select(index => GallerySpreadPlan.PartnerIndex(entries, index, singleCover) ?? -1));
    }

    [Fact]
    public void VideoSplitsRunsAndCoverChoiceAppliesOnlyAtTheStart()
    {
        GalleryEntry[] entries = Entries("1.png", "2.png", "3.mp4", "4.png", "5.png", "6.png");
        Assert.Equal(new[] { -1, -1, -1, 4, 3, -1 }, Enumerable.Range(0, entries.Length)
            .Select(index => GallerySpreadPlan.PartnerIndex(entries, index, singleCover: true) ?? -1));
        Assert.Equal(1, GallerySpreadPlan.TurnDelta(entries, 1, singleCover: true, direction: 1));
        Assert.Equal(1, GallerySpreadPlan.TurnDelta(entries, 2, singleCover: true, direction: 1));
        Assert.Equal(-2, GallerySpreadPlan.TurnDelta(entries, 4, singleCover: true, direction: -1));
    }

    [Theory]
    [InlineData(0, -1, 0)]
    [InlineData(1, -1, 0)]
    [InlineData(0, 1, 2)]
    [InlineData(1, 1, 1)]
    [InlineData(2, -1, -2)]
    [InlineData(3, -1, -3)]
    [InlineData(2, 1, 2)]
    [InlineData(3, 1, 1)]
    public void TurnUsesTheSameDestinationFromEitherPage(int index, int direction, int expected)
    {
        GalleryEntry[] entries = Entries("1.png", "2.png", "3.png", "4.png");
        Assert.Equal(expected, GallerySpreadPlan.TurnDelta(entries, index, singleCover: false, direction));
    }

    [Fact]
    public void MissingCaptureDoesNotShiftTheRestOfTheSpreads()
    {
        GalleryEntry[] entries = Entries("1.png", "2.png", "4.png", "5.png", "6.png");
        int[] positions = [1, 2, 4, 5, 6];
        Assert.Null(GallerySpreadPlan.PartnerIndex(entries, 1, true, index => positions[index]));
        Assert.Equal(3, GallerySpreadPlan.PartnerIndex(entries, 2, true, index => positions[index]));
        Assert.Equal(1, GallerySpreadPlan.TurnDelta(entries, 1, true, 1, index => positions[index]));
        Assert.Null(GallerySpreadPlan.PartnerIndex(entries, 4, true, index => positions[index]));
        GalleryEntry[] withoutCover = Entries("2.png", "3.png");
        Assert.Equal(1, GallerySpreadPlan.PartnerIndex(withoutCover, 0, true, index => index + 2));
    }

    [Fact]
    public void EmptyAndSinglePageListsHaveNoPartner()
    {
        Assert.Null(GallerySpreadPlan.PartnerIndex([], 0, singleCover: false));
        Assert.Equal(0, GallerySpreadPlan.TurnDelta([], 0, singleCover: false, direction: 1));

        GalleryEntry[] entries = Entries("1.png");
        Assert.Null(GallerySpreadPlan.PartnerIndex(entries, 0, singleCover: true));
        Assert.Equal(0, GallerySpreadPlan.TurnDelta(entries, 0, singleCover: true, direction: -1));
        Assert.Equal(1, GallerySpreadPlan.TurnDelta(entries, 0, singleCover: true, direction: 1));
    }

    [Fact]
    public void DetachedViewersKeepIndependentPageLayoutSelections() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            await using GalleryViewer first = new();
            RadioButton firstSingle = SinglePageChoice(first);
            Assert.True(firstSingle.IsChecked);

            await using GalleryViewer second = new();
            Assert.True(SinglePageChoice(second).IsChecked);
            Assert.True(firstSingle.IsChecked);

            static RadioButton SinglePageChoice(GalleryViewer viewer) =>
                Assert.Single(viewer.OverflowItems.OfType<RadioButton>(),
                    option => AutomationProperties.GetAutomationId(option) == "gallery.spread.single");
        });

    [Fact]
    public void SpreadMenuRowsStyleAsToggleButtonsWhileKeepingSelectionTypes() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            await using GalleryViewer viewer = new();

            RadioButton single = Row<RadioButton>("gallery.spread.single");
            RadioButton ltr = Row<RadioButton>("gallery.spread.ltr");
            RadioButton rtl = Row<RadioButton>("gallery.spread.rtl");
            CheckBox cover = Row<CheckBox>("gallery.spread.cover");

            foreach (ToggleButton row in new ToggleButton[] { single, ltr, rtl, cover })
            {
                Assert.Equal(typeof(ToggleButton), row.StyleKey);
                Assert.Contains("gallery-overflow-item", row.Classes);
            }

            Assert.True(single.IsChecked);
            Assert.False(ltr.IsChecked);
            Assert.False(rtl.IsChecked);
            Assert.True(cover.IsChecked);

            ltr.RaiseEvent(new() { RoutedEvent = Button.ClickEvent, Source = ltr });
            Assert.False(single.IsChecked);
            Assert.True(ltr.IsChecked);
            Assert.False(rtl.IsChecked);

            rtl.RaiseEvent(new() { RoutedEvent = Button.ClickEvent, Source = rtl });
            Assert.False(single.IsChecked);
            Assert.False(ltr.IsChecked);
            Assert.True(rtl.IsChecked);

            cover.IsChecked = false;
            cover.RaiseEvent(new() { RoutedEvent = Button.ClickEvent, Source = cover });
            Assert.False(cover.IsChecked);

            Grid spread = Assert.Single(viewer.GetLogicalDescendants().OfType<Grid>(), grid => grid.Name == "GallerySpread");
            Assert.Equal(WorkspaceMetrics.Space4, spread.ColumnSpacing);
            TextBlock missingText = Assert.Single(spread.GetLogicalDescendants().OfType<TextBlock>(), text => text.Name == "GallerySpreadMissing");
            Border missingCard = Assert.IsType<Border>(missingText.GetLogicalAncestors().OfType<Border>().First());
            Assert.Contains("workspace-overlay", missingCard.Classes);
            Assert.False(missingCard.IsHitTestVisible);
            Assert.Equal(320, missingCard.MaxWidth);
            WorkspaceEmptyState missingState = Assert.IsType<WorkspaceEmptyState>(missingCard.Child);
            Assert.True(missingState.IsError);
            Assert.Same(missingText, missingState.Sentence);
            Assert.Null(missingState.Action);
            Assert.Equal(2, missingState.Children.Count(control => control.IsVisible));

            T Row<T>(string id) where T : ToggleButton =>
                Assert.Single(viewer.OverflowItems.OfType<T>(),
                    option => AutomationProperties.GetAutomationId(option) == id);
        });

    [Theory]
    [InlineData(true, Key.Left, Key.Right, 1)]
    [InlineData(false, Key.Right, Key.Left, 0)]
    public void NormalMenuRendersSpreadsAndStageKeysTurnInReadingDirection(bool rtl, Key forward, Key back, int firstColumn) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            GalleryEntry[] entries = Entries("1.png", "2.png", "3.png", "4.png", "5.png");
            using var pixels = new SKBitmap(32, 64);
            pixels.Erase(SKColors.Red);
            using SKData encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
            byte[] png = encoded.ToArray();
            GalleryViewer viewer = new()
            {
                DecodeImageAsync = (_, _, _) =>
                {
                    using var stream = new MemoryStream(png);
                    return Task.FromResult((new Bitmap(stream), new GalleryImageInfo(32, 64, "PNG", false)));
                }
            };
            Window window = new() { Width = 1000, Height = 720, Content = viewer };
            int index = 0;
            viewer.MoveRequested += delta => index += delta;
            try
            {
                window.Show();
                // The headless backend does not guarantee activation when a window is shown.
                window.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();
                Assert.True(window.IsActive);
                Show();
                Choose(rtl ? "gallery.spread.rtl" : "gallery.spread.ltr");
                Grid stage = Find<Grid>("GallerySpread");
                Assert.False(stage.IsVisible); // The cover retains its full width.

                Press(forward);
                Assert.Equal(1, index);
                Show();
                Assert.True(stage.IsVisible);
                Assert.Equal(firstColumn, Grid.GetColumn(Find<Image>("GallerySpreadCurrent")));

                Press(forward);
                Assert.Equal(3, index);
                Show();
                Assert.True(stage.IsVisible);
                Press(back);
                Assert.Equal(1, index);

                index = 2; // The owner admitted a direct selection of the second page.
                Show();
                Assert.Equal(1 - firstColumn, Grid.GetColumn(Find<Image>("GallerySpreadCurrent")));
                Choose("gallery.spread.single");
                Assert.False(stage.IsVisible);
                Assert.Equal(2, viewer.Filmstrip.CurrentIndex);
                Choose(rtl ? "gallery.spread.rtl" : "gallery.spread.ltr");
                Assert.True(stage.IsVisible);
                Assert.Equal(2, viewer.Filmstrip.CurrentIndex);
                viewer.RotateView();
                Assert.False(stage.IsVisible);
                Assert.Equal(2, viewer.Filmstrip.CurrentIndex);
                viewer.RotateView(-1);
                Assert.True(stage.IsVisible);
            }
            finally
            {
                BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
                window.Close();
            }

            void Show()
            {
                viewer.SetPosition(string.Empty, index > 0, index < entries.Length - 1);
                BooruComponentDispatcher.Wait(viewer.ShowAsync(entries[index], entries, 1, CancellationToken.None));
                window.UpdateLayout();
            }

            void Choose(string id)
            {
                viewer.SetOverflowOpen(true);
                RadioButton row = Assert.Single(viewer.OverflowItems.OfType<RadioButton>(),
                    button => AutomationProperties.GetAutomationId(button) == id);
                Assert.True(row.IsEffectivelyVisible);
                row.RaiseEvent(new() { RoutedEvent = Button.ClickEvent, Source = row });
                Assert.True(row.IsChecked);
                viewer.SetOverflowOpen(false);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            void Press(Key key)
            {
                viewer.FocusGallerySurface();
                Assert.Same(viewer, window.FocusManager?.GetFocusedElement());
                var physical = key == Key.Left ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight;
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }

            T Find<T>(string name) where T : Control =>
                Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);
        });

    [Fact]
    public void ReturningFromActualPixelsToFitReplacesTheDetailInTheVisibleSpread() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            GalleryEntry[] entries = Entries("cover.png", "left.png", "right.png");
            GalleryImageInfo info = new(2000, 1600, "PNG", false);
            GalleryViewer viewer = new()
            {
                DecodeImageAsync = (_, request, _) =>
                {
                    // The fit buffer covers the test viewport but is smaller than the original.
                    using SKBitmap pixels = request is GalleryDecodeRequest.Fit ? new(1250, 1000) : new(info.Width, info.Height);
                    pixels.Erase(SKColors.Red);
                    using SKData encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
                    using var stream = new MemoryStream(encoded.ToArray());
                    return Task.FromResult((new Bitmap(stream), info));
                }
            };
            Window window = new() { Width = 1000, Height = 720, Content = viewer };
            try
            {
                window.Show();
                window.UpdateLayout();
                BooruComponentDispatcher.Wait(viewer.ShowAsync(entries[1], entries, 1, CancellationToken.None));
                viewer.SetOverflowOpen(true);
                RadioButton ltr = Assert.Single(viewer.OverflowItems.OfType<RadioButton>(),
                    option => AutomationProperties.GetAutomationId(option) == "gallery.spread.ltr");
                Click(ltr);
                viewer.SetOverflowOpen(false);

                Grid spread = Find<Grid>("GallerySpread");
                Image currentPage = Find<Image>("GallerySpreadCurrent");
                Image mainImage = Find<Image>("GalleryImage");
                Assert.True(spread.IsVisible);
                Bitmap fit = Assert.IsType<Bitmap>(mainImage.Source);
                Assert.Same(fit, currentPage.Source);

                Click(Find<Button>("GalleryActual"));
                Assert.True(viewer.IsViewManuallyZoomed);
                Assert.False(spread.IsVisible);
                Bitmap detail = Assert.IsType<Bitmap>(mainImage.Source);
                Assert.NotSame(fit, detail);

                Click(Find<Button>("GalleryFit"));
                // Inspect immediately: a later layout pass could refresh the stale spread source.
                Assert.False(viewer.IsViewManuallyZoomed);
                Assert.True(spread.IsVisible);
                Assert.Same(fit, mainImage.Source);
                Assert.Same(fit, currentPage.Source);
            }
            finally
            {
                BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
                window.Close();
            }

            static void Click(Button button) => button.RaiseEvent(new() { RoutedEvent = Button.ClickEvent, Source = button });

            T Find<T>(string name) where T : Control =>
                Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);
        });

    private static GalleryEntry[] Entries(params string[] names)
    {
        MediaAssetReference[] assets = names.Select(name => new MediaAssetReference(name, name, "original", name,
            Path.Combine("fixture", name), 3, new string('a', 64), "https://offline.invalid/" + name, name, true)).ToArray();
        MediaAssetSnapshot snapshot = new("fixture", MediaManifestStatus.Available, 3, "fixture", assets);
        ResourceId thread = new("test", "gallery", "1");
        return assets.Select(asset => new GalleryEntry(new GalleryAssetKey(thread, snapshot.Directory, asset.AssetId),
            snapshot, asset, null, null, Historical: false, Unassigned: false)).ToArray();
    }
}
