using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class LocalPreviewScrollPerformanceTests
{
    [Fact]
    public void FilmstripPrivacyKeepsItsDecodeWindowAndMaskWorkBoundedByRealization() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using LocalPreviewScope scope = new();
        GalleryFilmstrip strip = new();
        int loads = 0;
        strip.ThumbnailLoader = (_, _, _) =>
        {
            Interlocked.Increment(ref loads);
            return Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(GalleryLocalPreviewPrivacyTests.Thumbnail());
        };
        strip.SetLocalPreviewPolicy(scope.For(LocalPreviewArea.GalleryFilmstrip));
        GalleryEntry[] entries = GalleryLocalPreviewPrivacyTests.Entries(2_000);
        Window window = new() { Content = strip, Width = 900, Height = 120 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            strip.SetEntries(entries, entries.Length);
            window.UpdateLayout();
            await WaitForWindowAsync();
            int decoded = Volatile.Read(ref loads);
            int realized = strip.LiveTileIndices.Count;
            int held = strip.HeldThumbnails;
            Assert.InRange(realized, 1, 32);
            Assert.InRange(held, realized, realized + 2 * strip.Preload);
            Assert.All(strip.LiveTileIndices, index =>
                Assert.False(GalleryLocalPreviewPrivacyTests.IsMasked(strip.TileControl(index)!)));

            scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            Assert.Equal(decoded, Volatile.Read(ref loads));
            Assert.Equal(held, strip.HeldThumbnails);
            Assert.All(strip.LiveTileIndices, index =>
                Assert.True(GalleryLocalPreviewPrivacyTests.IsMasked(strip.TileControl(index)!)));

            foreach (int index in new[] { 500, 1400, 0 })
            {
                strip.ScrollTo(index * GalleryFilmstripPlan.Pitch(strip.TileSize, strip.TileGapSize));
                await WaitForWindowAsync();
                Assert.InRange(strip.LiveTileIndices.Count, 1, 32);
                Assert.InRange(strip.HeldThumbnails, 1, strip.LiveTileIndices.Count + 2 * strip.Preload);
                Assert.All(strip.LiveTileIndices, visible =>
                    Assert.True(GalleryLocalPreviewPrivacyTests.IsMasked(strip.TileControl(visible)!)));
            }
            strip.Retire();
            Assert.Empty(strip.LiveTileIndices);
            Assert.Equal(0, strip.HeldThumbnails);
        }
        finally
        {
            if (strip.Count > 0) strip.Retire();
            window.Close();
        }

        Task WaitForWindowAsync() => BooruTestSupport.WaitAsync(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return strip.LiveTileIndices.Count > 0 && strip.PendingThumbnails == 0
                && strip.LiveTileIndices.All(strip.IsTileLoaded);
        }, "the bounded filmstrip decode window");
    });
}
