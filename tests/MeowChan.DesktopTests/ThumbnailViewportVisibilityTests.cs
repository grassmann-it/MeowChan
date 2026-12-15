using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Gallery;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ThumbnailViewportVisibilityTests
{
    [Fact]
    public void TrackReleasesVisibilityWhenAncestorPageHostHidesAndRestoresWhenShown() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        bool visible = false;
        int callbacks = 0;
        Border tile = new() { Width = 120, Height = 120 };
        ThumbnailViewport.Track(tile, value =>
        {
            visible = value;
            callbacks++;
        });
        ContentControl pageHost = new() { Content = tile };
        Window window = new() { Content = pageHost, Width = 400, Height = 300 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(visible);

            // Hiding an ancestor page host must release visibility immediately even without detaching from the visual tree.
            pageHost.IsVisible = false;
            Assert.False(visible);

            pageHost.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(visible);

            window.WindowState = WindowState.Minimized;
            Assert.False(visible);

            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.True(visible);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(visible);
        int detachedCallbacks = callbacks;
        pageHost.IsVisible = false;
        pageHost.IsVisible = true;
        Assert.Equal(detachedCallbacks, callbacks);
    });

    [Fact]
    public void TrackWindowStopsWhenAncestorHidesAndResumesWhenShown() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        bool shown = false;
        Border tile = new() { Width = 120, Height = 120 };
        ThumbnailViewport.TrackWindow(tile, value => shown = value);
        ContentControl outer = new() { Content = new ContentControl { Content = tile } };
        Window window = new() { Content = outer, Width = 400, Height = 300 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(shown);

            outer.IsVisible = false;
            Assert.False(shown);

            // Restoring an inner ancestor while an outer ancestor is still hidden must stay invisible.
            ((ContentControl)outer.Content!).IsVisible = false;
            ((ContentControl)outer.Content!).IsVisible = true;
            Assert.False(shown);

            outer.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(shown);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(shown);
    });

    [Fact]
    public void MediaLibraryTileViewReleasesThumbnailLeaseWhenPageHostHides() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Bitmap bitmap = CreateTestBitmap();
        int leases = 0;

        MediaLibraryEntry entry = new(
            BooruMediaIdentity.Thread("1"), "Post 1", 0,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null, "/synthetic/not-opened",
            "asset-1", new string('b', 64), 7, BooruMediaIdentity.MediaIdentifier("1"), "original", "1.jpg",
            SavedMediaKind.Image, MediaLibraryPresence.Present, true, false);
        MediaLibraryTile tile = new(entry, [entry]);
        MediaLibraryTileView view = new()
        {
            Width = 180,
            Height = 200,
            ThumbnailLoader = (_, _) => Task.FromResult<Bitmap?>(null),
            ThumbnailCached = _ => { leases++; return bitmap; },
            ThumbnailRelease = _ => leases--,
            DataContext = new MediaLibraryTileRow(tile, 0)
        };
        ContentControl mediaPageHost = new() { Content = view };
        Window window = new() { Content = mediaPageHost, Width = 400, Height = 320 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.HasThumbnail);
            Assert.Equal(1, leases);

            mediaPageHost.IsVisible = false;
            Assert.False(view.HasThumbnail);
            Assert.Equal(0, leases);

            mediaPageHost.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.HasThumbnail);
            Assert.Equal(1, leases);

            window.WindowState = WindowState.Minimized;
            Assert.False(view.HasThumbnail);
            Assert.Equal(0, leases);

            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Input);
            Assert.False(view.HasThumbnail);
            Assert.Equal(0, leases);
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.HasThumbnail);
            Assert.Equal(1, leases);

            window.WindowState = WindowState.Minimized;
            window.WindowState = WindowState.Normal;
            window.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.HasThumbnail);
            Assert.Equal(0, leases);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(0, leases);
    });

    private static Bitmap CreateTestBitmap()
    {
        using SKBitmap source = new(8, 8);
        using SKImage image = SKImage.FromBitmap(source);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using MemoryStream stream = new(data.ToArray(), writable: false);
        return new Bitmap(stream);
    }
}
