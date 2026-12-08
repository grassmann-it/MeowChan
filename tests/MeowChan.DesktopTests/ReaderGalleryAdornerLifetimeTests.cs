using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Threading;

namespace MeowChan.DesktopTests;

public sealed class ReaderGalleryAdornerLifetimeTests
{
    [Fact]
    public void AnimationPriorityReturnsARealRestorationHandleUnlikeLocalValue()
    {
        Border local = new();
        Assert.Null(local.SetValue(Visual.IsVisibleProperty, false, BindingPriority.LocalValue));
        Assert.False(local.IsVisible);

        Border animated = new();
        using (IDisposable? visibility = animated.SetValue(Visual.IsVisibleProperty, false, BindingPriority.Animation))
        {
            Assert.NotNull(visibility);
            Assert.False(animated.IsVisible);
        }
        Assert.True(animated.IsVisible);
    }

    [Fact]
    public void CoverageRetainsItsOverrideAcrossLayoutsAndReleasesOnlyItsOwnHandle()
    {
        Border button = new();
        StackPanel reader = new();
        reader.Children.Add(button);
        Border mask = new() { IsVisible = false };
        mask.SetValue(AdornerLayer.AdornedElementProperty, button);
        using (IDisposable? original = mask.SetValue(Visual.IsVisibleProperty, true, BindingPriority.Animation))
        {
            Assert.NotNull(original);
            Assert.True(mask.IsVisible);
            ReaderGalleryAdornerCoverage coverage = new();
            try
            {
                for (int layout = 0; layout < 3; layout++)
                {
                    coverage.Update(reader, null, [mask]);
                    Assert.False(mask.IsVisible); // The restoration handle must outlive Update.
                }
                coverage.Clear();
                Assert.True(mask.IsVisible); // The earlier animation override is still owned by its caller.
                coverage.Clear();
                Assert.True(mask.IsVisible);
            }
            finally
            {
                coverage.Clear();
            }
        }
        Assert.False(mask.IsVisible); // The underlying local value was never replaced.
    }

    [Fact]
    public void MainWindowGalleryDoesNotSubscribeLayoutUpdatedOrWalkAllVisualDescendantsForAdorners()
    {
        string source = ReadRepoSource("Desktop/Shell/MainWindow.Gallery.cs");
        Assert.DoesNotContain("LayoutUpdated +=", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetVisualDescendants()", source, StringComparison.Ordinal);
        Assert.Contains("_galleryReaderAdorners.Attach(ReaderHost, _archivePage);", source, StringComparison.Ordinal);
    }

    private static string ReadRepoSource(string relative, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));
}

[Collection("Avalonia global state")]
public sealed class ReaderGalleryAdornerObservationTests
{
    [Fact]
    public void TargetedAdornerObservationHandlesLateAdornersAssignmentsRemovalsAndPreservesScrollWithZeroLayoutWalks() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            StackPanel longPosts = new();
            for (int i = 0; i < 40; i++)
                longPosts.Children.Add(new Border { Height = 80 });
            Button readerPagination = new() { Content = "Next" };
            longPosts.Children.Add(readerPagination);
            ScrollViewer readerScroll = new() { Height = 300, Content = longPosts };
            Border readerHost = new() { Child = readerScroll };

            Button galleryControl = new() { Content = "Filmstrip" };
            Border filmstripBox = new() { Width = 200, Height = 64, Child = galleryControl };
            Grid root = new() { Children = { readerHost, filmstripBox } };
            Window window = new() { Width = 800, Height = 600, Content = root };

            ReaderGalleryAdornerCoverage coverage = new();
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();
                readerScroll.Offset = new Vector(0, 420);
                window.UpdateLayout();
                Vector anchorBefore = readerScroll.Offset;
                Assert.True(anchorBefore.Y > 0);

                AdornerLayer layer = Assert.IsType<AdornerLayer>(AdornerLayer.GetAdornerLayer(readerHost));
                Border initialMask = Mask(readerPagination);
                Border alreadyHiddenMask = Mask(readerPagination);
                alreadyHiddenMask.IsVisible = false;
                Border galleryMask = Mask(galleryControl);
                layer.Children.Add(initialMask);
                layer.Children.Add(alreadyHiddenMask);
                layer.Children.Add(galleryMask);

                coverage.Attach(readerHost, archive: null);
                Assert.Equal(1, coverage.SyncLayerCount);
                Assert.Equal(1, coverage.WatchedLayerCount);
                Assert.False(initialMask.IsVisible);
                Assert.False(alreadyHiddenMask.IsVisible);
                Assert.True(galleryMask.IsVisible);

                // Ordinary layout passes (such as filmstrip scrolling/resizing) trigger zero layer syncs or adorner walks.
                int syncsAfterAttach = coverage.SyncLayerCount;
                int evalsAfterAttach = coverage.AdornerEvaluationCount;
                for (int pass = 0; pass < 25; pass++)
                {
                    filmstripBox.Width = 200 + (pass % 5) * 16;
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Equal(syncsAfterAttach, coverage.SyncLayerCount);
                Assert.Equal(evalsAfterAttach, coverage.AdornerEvaluationCount);
                Assert.Equal(anchorBefore, readerScroll.Offset);

                // A late-created adorner is covered immediately upon insertion without a layout walk.
                Border lateMask = Mask(readerPagination);
                layer.Children.Add(lateMask);
                Assert.False(lateMask.IsVisible);
                Assert.Equal(syncsAfterAttach, coverage.SyncLayerCount);

                // A late AdornedElement assignment on an existing adorner is observed immediately.
                Border lateAssigned = new();
                layer.Children.Add(lateAssigned);
                Assert.True(lateAssigned.IsVisible);
                AdornerLayer.SetAdornedElement(lateAssigned, readerPagination);
                Assert.False(lateAssigned.IsVisible);

                // Reassigning AdornedElement away from the reader releases the visibility override immediately.
                AdornerLayer.SetAdornedElement(lateAssigned, galleryControl);
                Assert.True(lateAssigned.IsVisible);

                // Removing a hidden adorner from the layer releases its handle immediately.
                int hiddenBeforeRemove = coverage.HiddenAdornerCount;
                layer.Children.Remove(lateMask);
                Assert.True(lateMask.IsVisible);
                Assert.Equal(hiddenBeforeRemove - 1, coverage.HiddenAdornerCount);

                // Closing gallery coverage restores original visibility (including pre-hidden adorners) and keeps scroll anchor.
                coverage.Clear();
                Assert.Equal(0, coverage.WatchedLayerCount);
                Assert.Equal(0, coverage.HiddenAdornerCount);
                Assert.True(initialMask.IsVisible);
                Assert.False(alreadyHiddenMask.IsVisible);
                Assert.True(galleryMask.IsVisible);
                Assert.Equal(anchorBefore, readerScroll.Offset);
            }
            finally
            {
                coverage.Clear();
                window.Close();
            }
        });

    [Fact]
    public void SwitchingReaderBetweenAdornerLayersReleasesOldLayerHandlesAndCoversNewLayer() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button readerButton = new() { Content = "Page" };
            Border readerHost = new() { Child = readerButton };
            Border placeholder = new();
            VisualLayerManager firstSurface = new() { Child = readerHost };
            VisualLayerManager secondSurface = new() { Child = placeholder };
            Grid hostGrid = new() { Children = { firstSurface, secondSurface } };
            Window window = new() { Width = 640, Height = 480, Content = hostGrid };

            ReaderGalleryAdornerCoverage coverage = new();
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();

                AdornerLayer firstLayer = Assert.IsType<AdornerLayer>(AdornerLayer.GetAdornerLayer(readerHost));
                AdornerLayer secondLayer = Assert.IsType<AdornerLayer>(AdornerLayer.GetAdornerLayer(placeholder));
                Assert.NotSame(firstLayer, secondLayer);

                Border firstMask = Mask(readerButton);
                Border secondMask = Mask(readerButton);
                firstLayer.Children.Add(firstMask);
                secondLayer.Children.Add(secondMask);

                coverage.Attach(readerHost, archive: null);
                Assert.False(firstMask.IsVisible);
                Assert.True(secondMask.IsVisible); // Not on the reader's active layer yet.

                // Move reader to the second VisualLayerManager -> old layer handle is released, new layer adorner is covered.
                firstSurface.Child = null;
                secondSurface.Child = readerHost;
                window.UpdateLayout();

                Assert.True(firstMask.IsVisible);
                Assert.False(secondMask.IsVisible);

                // A late adorner added to the newly watched layer is also covered immediately.
                Border secondLateMask = Mask(readerButton);
                secondLayer.Children.Add(secondLateMask);
                Assert.False(secondLateMask.IsVisible);

                coverage.Clear();
                Assert.True(secondMask.IsVisible);
                Assert.True(secondLateMask.IsVisible);
            }
            finally
            {
                coverage.Clear();
                window.Close();
            }
        });

    private static Border Mask(Control owner)
    {
        Border mask = new();
        mask.SetValue(AdornerLayer.AdornedElementProperty, owner);
        return mask;
    }
}
