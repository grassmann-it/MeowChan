using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class GallerySlideshowPresentationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void PictureOnlyBeginsOnStartAndRestoresTheOpenPanelOnEscapeOrClick(bool overlay, bool pointer) =>
        WithGallery((viewer, window, entries) =>
        {
            viewer.Configure(contextOpen: true, showShortcutHelp: false, videoAutoplay: false, videoStartMuted: false, videoVolume: 50);
            viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, OverlayControls: overlay, PictureOnly: true));
            Show(0, viewer, entries);
            window.UpdateLayout();

            Control close = Find(viewer, "GalleryClose");
            Control context = Find(viewer, "GalleryContext");
            Assert.True(close.IsEffectivelyVisible);
            Assert.True(context.IsEffectivelyVisible);
            Assert.False(viewer.IsPictureOnlySlideshow);

            BooruComponentDispatcher.Wait(viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle"));
            window.UpdateLayout();
            Assert.True(viewer.IsPictureOnlySlideshow);
            Assert.False(close.IsEffectivelyVisible);
            Assert.False(context.IsEffectivelyVisible);
            Assert.False(viewer.OverflowButton.IsEffectivelyVisible);
            Assert.NotNull(viewer.Cursor);
            window.MouseMove(new Point(window.ClientSize.Width / 2, window.ClientSize.Height - 5));
            Assert.False(viewer.OverflowButton.IsEffectivelyVisible);
            Assert.False(close.IsEffectivelyVisible);

            if (pointer)
            {
                var point = new Point(window.ClientSize.Width / 2, window.ClientSize.Height / 2);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            else
            {
                var escape = new KeyEventArgs { Key = Key.Escape };
                viewer.RouteKeyForTests(escape);
                Assert.True(escape.Handled);
            }
            window.UpdateLayout();
            Assert.False(viewer.IsPictureOnlySlideshow);
            Assert.True(close.IsEffectivelyVisible);
            Assert.True(context.IsEffectivelyVisible);
            Assert.Null(viewer.Cursor);
        });

    [Theory]
    [InlineData(Key.Left, -1, null)]
    [InlineData(Key.Right, 1, null)]
    [InlineData(Key.Home, 0, false)]
    [InlineData(Key.End, 0, true)]
    public void PictureOnlyAcceptsNavigationWithoutShowingControls(Key key, int delta, bool? last) =>
        WithGallery((viewer, _, entries) =>
        {
            viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, PictureOnly: true));
            Show(1, viewer, entries);
            BooruComponentDispatcher.Wait(viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle"));
            Assert.True(viewer.IsPictureOnlySlideshow);
            var moves = new List<int>();
            var boundaries = new List<bool>();
            viewer.MoveRequested += moves.Add;
            viewer.BoundaryMoveRequested += boundaries.Add;

            var press = new KeyEventArgs { Key = key, Source = viewer };
            viewer.RouteKeyForTests(press);
            Assert.True(press.Handled);
            if (last.HasValue)
            {
                Assert.Equal(last.Value, Assert.Single(boundaries));
                Assert.Empty(moves);
            }
            else
            {
                Assert.Equal(delta, Assert.Single(moves));
                Assert.Empty(boundaries);
            }
            Assert.True(viewer.IsPictureOnlySlideshow);
            Assert.False(Find(viewer, "GalleryClose").IsEffectivelyVisible);
        });

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 2, -1)]
    public void PlaybackUsesTheSelectedDirectionFromTheCurrentMedium(int order, int index, int expectedStep) =>
        WithGallery((viewer, _, entries) =>
        {
            Show(index, viewer, entries);
            viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, Order: (GallerySlideshowOrder)order));
            var moves = new List<int>();
            viewer.MoveRequested += moves.Add;
            BooruComponentDispatcher.Wait(viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle"));
            typeof(GalleryViewer).GetMethod("RequestSlideshowNext", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(viewer, null);
            Assert.Equal(expectedStep, Assert.Single(moves));
        });

    [Fact]
    public void ShuffleVisitsAllAvailableMediaOnceAndKeepsVisitsAcrossListRevisions() =>
        WithGallery((_, _, entries) =>
        {
            var shuffle = new GallerySlideshowShuffle(new Random(5));
            shuffle.Show(entries[1]);
            int next = Assert.IsType<int>(shuffle.Next(entries, revision: 1));
            Assert.NotEqual(1, next);
            shuffle.Show(entries[next]);
            var revised = new[] { entries[2], entries[1], entries[0] };
            int last = Assert.IsType<int>(shuffle.Next(revised, revision: 2));
            Assert.NotEqual(entries[next].EntryKey, revised[last].EntryKey);
            Assert.NotEqual(entries[1].EntryKey, revised[last].EntryKey);
            shuffle.Show(revised[last]);
            Assert.Null(shuffle.Next(revised, revision: 2));
            shuffle.Restart();
            Assert.NotEqual(last, Assert.IsType<int>(shuffle.Next(revised, revision: 2)));
        });

    private static void Show(int index, GalleryViewer viewer, GalleryEntry[] entries)
    {
        viewer.SetPosition($"{index + 1} / {entries.Length}", previous: index > 0, next: index < entries.Length - 1);
        BooruComponentDispatcher.Wait(viewer.ShowAsync(entries[index], entries, 1, CancellationToken.None));
    }

    private static Control Find(GalleryViewer viewer, string name) =>
        Assert.Single(viewer.GetGalleryVisualDescendants().OfType<Control>(), control => control.Name == name);

    private static void WithGallery(Action<GalleryViewer, Window, GalleryEntry[]> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        const string file = "test.png";
        string path = Path.Combine(directory.Path, file);
        using var bitmap = new SKBitmap(32, 64);
        bitmap.Erase(SKColors.Red);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = encoded.ToArray();
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new(file, file, "original", file, path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), "", file, true);
        MediaAssetSnapshot snapshot = new(directory.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
        GalleryEntry[] entries = Enumerable.Range(1, 3).Select(index => new GalleryEntry(
            new(new("fixture", "gallery", index.ToString()), directory.Path, asset.AssetId),
            snapshot, asset, null, null, false, false)).ToArray();

        var viewer = new GalleryViewer();
        var window = new Window { Width = 1000, Height = 720, Content = viewer };
        try
        {
            window.Show();
            window.UpdateLayout();
            test(viewer, window, entries);
        }
        finally
        {
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            window.Close();
        }
    });
}
