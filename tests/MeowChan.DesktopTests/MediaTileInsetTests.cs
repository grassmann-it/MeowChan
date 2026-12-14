using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaTileInsetTests
{
    [Theory]
    [InlineData(960, 2, 3)]
    [InlineData(1380, 4, 3)]
    [InlineData(1920, 16, 9)]
    public void MediaAndTaggingCenterPicturesButKeepFilenamesAtThePlateEdge(int width, int imageWidth, int imageHeight) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using WriteableBitmap bitmap = new(new PixelSize(imageWidth, imageHeight), new Vector(96, 96));
        MediaLibraryTileView media = new(MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All), stretchToCell: true);
        TaggingQueueTileView tagging = new(new TaggingThumbnails(), MediaTileMetrics.Standard, _ => default, 16);
        Window window = new() { Width = width, Height = 750, Content = new StackPanel { Children = { media, tagging } } };
        window.SetValue(SlotImage.CropProperty, false);
        try
        {
            window.Show();
            MediaTileView content = media.GetVisualDescendants().OfType<MediaTileView>().Single();
            content.Title.Text = tagging.NameText.Text = "file.png";
            content.Thumbnail = bitmap;
            SlotImage taggingPicture = tagging.Preview.GetVisualDescendants().OfType<SlotImage>().Single();
            taggingPicture.Bitmap = bitmap;
            window.UpdateLayout();

            double X(Control control, double left = 0) => control.TranslatePoint(new Point(left, 0), window)!.Value.X;
            SlotImage mediaPicture = content.GetVisualDescendants().OfType<SlotImage>().Single();
            Assert.Equal(X(content.Title), X(mediaPicture), 6);
            Assert.Equal(X(content.Title), X(media.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaTileThread")), 6);
            Assert.Equal(X(tagging.NameText), X(taggingPicture), 6);
            Assert.Equal(mediaPicture.Bounds.Width / 2, content.PictureBounds.Center.X, 6);
            Assert.Equal(taggingPicture.Bounds.Width / 2, taggingPicture.PictureBounds.Center.X, 6);
            if (imageWidth < imageHeight) Assert.True(content.PictureBounds.Left > 0);
            Assert.True(content.PictureBounds.Width > 0);
            Assert.True(taggingPicture.PictureBounds.Width > 0);
            window.SetValue(SlotImage.CropProperty, true);
            window.UpdateLayout();
            Assert.Equal(new Rect(mediaPicture.Bounds.Size), content.PictureBounds);
            Assert.Equal(new Rect(taggingPicture.Bounds.Size), taggingPicture.PictureBounds);
        }
        finally { window.Close(); }
    });

    // UIX-13 contract on the real MediaPage grid: containers are flush (Padding = 0, Margin = 0),
    // _grid.Padding (Space4) + _tile.Margin (TileGap / 2 = 4) yields a uniform Space8 outer inset
    // from MediaGridSurface on top, left and right, and identical horizontal and vertical TileGap
    // between neighboring tiles (no UI-H7 24 DIP horizontal inflation).
    [Fact]
    public void TheMediaGridKeepsSymmetricOuterInsetAndIdenticalHorizontalAndVerticalTileGaps() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        MediaPage page = new(_ => throw new InvalidOperationException("The inset test must not open archive data."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
        };
        page.ApplyLayout(page.PageLayout with { Panel = false, TagList = false }, save: false);
        page.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        MediaLibraryEntry[] entries = Enumerable.Range(0, 12).Select(index => new MediaLibraryEntry(
            new ResourceId("offline", "b", "1"), "Thread 1", 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            index.ToString(), index, null, 0, null, "/synthetic/not-opened", "asset-" + index, index.ToString("x64"), 7,
            "media-" + index, "original", index + ".png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false)).ToArray();
        MediaLibrarySnapshot snapshot = new(entries, Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), complete: true);
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            page.ShowSnapshotForTests(snapshot);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            page.Grid.SelectedIndex = 0;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(page.Grid.ItemsPanelRoot);
            Assert.True(panel.Columns >= 2, $"Expected at least 2 columns at 1200 DIP, got {panel.Columns}.");
            Assert.True(entries.Length > panel.Columns, $"Expected at least 2 rows for {panel.Columns} columns.");
            Assert.Equal(new Thickness(WorkspaceMetrics.Space4), page.Grid.Padding);

            ListBoxItem first = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0));
            ListBoxItem right = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(1));
            ListBoxItem below = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(panel.Columns));
            ListBoxItem rowEnd = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(panel.Columns - 1));
            foreach (ListBoxItem item in new[] { first, right, below, rowEnd })
            {
                Assert.Equal(new Thickness(0), item.Padding);
                Assert.Equal(new Thickness(0), item.Margin);
                Assert.Equal(new Thickness(0), item.BorderThickness);
            }

            Border surface = page.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "MediaGridSurface");
            MediaTileView BlockOf(ListBoxItem item) =>
                item.GetVisualDescendants().OfType<MediaLibraryTileView>().Single()
                    .GetVisualDescendants().OfType<MediaTileView>().Single();
            Rect InSurface(Control control) => new(control.TranslatePoint(default, surface)!.Value, control.Bounds.Size);

            double defaultGap = page.TileAppearance.Gap;
            Assert.Equal(WorkspaceMetrics.Space8, defaultGap);
            double frameLeft = surface.BorderThickness.Left;
            double frameTop = surface.BorderThickness.Top;
            double frameRight = surface.BorderThickness.Right;

            Rect firstCard = InSurface(first);
            Rect firstBlock = InSurface(BlockOf(first));
            Rect rightBlock = InSurface(BlockOf(right));
            Rect belowBlock = InSurface(BlockOf(below));
            Rect rowEndBlock = InSurface(BlockOf(rowEnd));

            // Both sides of the viewport have the same inset. The scroll track reserves its own space.
            Assert.Equal(WorkspaceMetrics.Space8, firstBlock.Left - frameLeft, 0.5);
            Assert.Equal(WorkspaceMetrics.Space8, firstBlock.Top - frameTop, 0.5);
            var scroll = Assert.IsType<ScrollViewer>(page.Grid.Scroll);
            var viewport = Assert.IsType<ScrollContentPresenter>(scroll.Presenter);
            var gutter = Assert.IsType<Thickness>(page.FindResource("Workspace.Scroll.VerticalGutter"));
            Assert.Equal(gutter, viewport.Margin);
            Assert.Equal(WorkspaceMetrics.Space8 + gutter.Right, surface.Bounds.Width - frameRight - rowEndBlock.Right, 0.5);

            // Half the gap on every side of the flush cell; identical horizontal and vertical TileGap between neighbors.
            Assert.Equal(defaultGap / 2d, firstBlock.Left - firstCard.Left, 0.5);
            Assert.Equal(defaultGap / 2d, firstBlock.Top - firstCard.Top, 0.5);
            Assert.Equal(defaultGap / 2d, firstCard.Right - firstBlock.Right, 0.5);
            Assert.Equal(defaultGap / 2d, firstCard.Bottom - firstBlock.Bottom, 0.5);
            double horizontalGap = rightBlock.Left - firstBlock.Right;
            double verticalGap = belowBlock.Top - firstBlock.Bottom;
            Assert.Equal(defaultGap, horizontalGap, 0.5);
            Assert.Equal(defaultGap, verticalGap, 0.5);
            Assert.Equal(horizontalGap, verticalGap, 0.5);

            // A custom TileGap scales horizontal and vertical gaps identically without container margin distortion.
            page.ApplySavedTileGap(16);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(16d, page.TileAppearance.Gap);
            ListBoxItem wideFirstItem = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0));
            ListBoxItem wideRightItem = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(1));
            ListBoxItem wideBelowItem = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(panel.Columns));
            Assert.Equal(new Thickness(0), wideFirstItem.Margin);
            Assert.Equal(new Thickness(0), wideRightItem.Margin);
            Assert.Equal(new Thickness(0), wideBelowItem.Margin);
            Rect wideFirst = InSurface(BlockOf(wideFirstItem));
            Rect wideRight = InSurface(BlockOf(wideRightItem));
            Rect wideBelow = InSurface(BlockOf(wideBelowItem));
            Assert.Equal(16d, wideRight.Left - wideFirst.Right, 0.5);
            Assert.Equal(16d, wideBelow.Top - wideFirst.Bottom, 0.5);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }
    });

    // UIX-15 parity on MediaPage: empty library and filtered empty states show the display title
    // and theme-following Mila/Simba mascot while preserving MediaEmpty text.
    [Fact]
    public void TheMediaEmptyStateShowsATokenizedIconAndStretchesItsActionsAcrossThemes() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        MediaPage page = new(_ => throw new InvalidOperationException("The empty-state test must not open archive data."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
        };
        MediaLibraryEntry entry = new(
            new ResourceId("offline", "b", "1"), "Thread 1", 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            "1", 1, null, 0, null, "/synthetic/not-opened", "asset-1", new string('a', 64), 7,
            "media-1", "original", "cat.png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibrarySnapshot populated = new([entry], Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), complete: true);
        Window window = new() { Content = page, Width = 1200, Height = 750, RequestedThemeVariant = ThemeVariant.Light };
        try
        {
            window.Show();
            page.ShowSnapshotForTests(MediaLibrarySnapshot.Empty);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            WorkspaceEmptyState emptyState = Assert.Single(page.GetVisualDescendants().OfType<WorkspaceEmptyState>(), control => control.Name == "MediaEmptyState");
            TextBlock sentence = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), control => control.Name == "MediaEmpty");
            Assert.True(emptyState.IsVisible);
            Assert.Equal(Texts.T("emptyState.archive.noMediaTitle"), emptyState.Title);
            Assert.Equal(Texts.T("emptyState.archive.noMediaTitle"), emptyState.TitleText!.Text);
            Assert.Equal(Texts.T("media.empty"), sentence.Text);
            Border IconField() => Assert.Single(emptyState.Children.OfType<Border>(), element => element.Classes.Contains("workspace-empty-icon"));
            Border icon = IconField();
            Assert.Equal(48d, icon.Width);
            Assert.Equal(48d, icon.Height);
            Assert.Equal(420d, emptyState.Bounds.Width);
            Assert.Equal(15d, emptyState.TitleText!.FontSize);
            Assert.Same(window.FindResource(ThemeVariant.Light, "Workspace.Raised"), icon.Background);

            // Theme switch repaints the same icon field.
            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(icon, IconField());
            Assert.Same(window.FindResource(ThemeVariant.Dark, "Workspace.Raised"), icon.Background);

            // Language switch updates the title on the same state.
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(Texts.T("emptyState.archive.noMediaTitle"), emptyState.Title);
            Assert.Equal(Texts.T("emptyState.archive.noMediaTitle"), emptyState.TitleText!.Text);
            Assert.Equal(Texts.T("media.empty"), sentence.Text);

            // Populated library hides the empty state and clears its title.
            Texts.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            page.ShowSnapshotForTests(populated);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(emptyState.IsVisible);
            Assert.Null(emptyState.Title);

            // A filter matching nothing shows the filter title and preserves media.filter.noMatch.
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.Source("other")));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(emptyState.IsVisible);
            Assert.Equal(Texts.T("emptyState.filtered.title"), emptyState.Title);
            Assert.Equal(Texts.T("media.filter.noMatch"), sentence.Text);
            Assert.Same(window.FindResource(ThemeVariant.Dark, "Workspace.Raised"), IconField().Background);
            Button reset = Assert.Single(emptyState.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaEmptyReset");
            Assert.Equal(32d, reset.Bounds.Height);
            Assert.Equal(emptyState.Bounds.Width, reset.Bounds.Width);
            Assert.Equal(HorizontalAlignment.Center, reset.HorizontalContentAlignment);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }
    });
}
