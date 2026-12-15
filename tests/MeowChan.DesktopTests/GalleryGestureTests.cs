using System.Reflection;
using Avalonia.Input;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class GalleryGestureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapeCancelsOnlyTheActiveTimelineDrag(bool galleryFirst) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        await using var viewer = new GalleryViewer();
        var player = new GalleryVideoPlayer();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(GalleryViewer).GetField("_video", fields)!.SetValue(viewer, player);
        var timeline = (VideoTimelineInteraction)typeof(GalleryVideoPlayer).GetField("_timeline", fields)!.GetValue(player)!;
        timeline.Reset(1);
        timeline.BeginGesture(pointer: true);
        Assert.NotNull(timeline.Request(1, 500, 10000, true));
        bool closed = false;
        viewer.CloseRequested += () => closed = true;

        if (galleryFirst)
        {
            var escape = new KeyEventArgs { Key = Key.Escape, Source = viewer };
            viewer.RouteKeyForTests(escape);
            Assert.True(escape.Handled);
        }
        else Assert.True(viewer.TryDismissOverlay());

        Assert.False(closed);
        Assert.False(player.IsSeekInteracting);
        Assert.NotNull(timeline.Request(1, 750, 10000, true));
        Assert.False(viewer.TryDismissOverlay());
        Assert.True(timeline.HasPendingSeek);
    });
}
