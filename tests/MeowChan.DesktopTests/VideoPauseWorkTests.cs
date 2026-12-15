using System.Reflection;
using Avalonia.Threading;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class VideoPauseWorkTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void PauseStopsTransportTimersAndLatePlayingTimeCannotRearmTheLoop() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            await using var player = new GalleryVideoPlayer();
            var lifetime = Field<VideoPlaybackLifetime>(player, "_lifetime");
            CancellationToken token = BooruComponentDispatcher.Cancellation;
            VideoPlaybackLifetime.ShowRequest show = Assert.IsType<VideoPlaybackLifetime.ShowRequest>(lifetime.AcceptShow(token));
            try
            {
                Field<VideoPlaybackIntent>(player, "_intent").Set(show.Generation, VideoPlaybackMode.Playing);
                typeof(GalleryVideoPlayer).GetField("_isPlaying", PrivateInstance)!.SetValue(player, true);
                var loop = Field<VideoAbLoop>(player, "_abLoop");
                loop.Press(1000, 5000);
                loop.Press(2000, 5000);
                var checkLoop = typeof(GalleryVideoPlayer).GetMethod("CheckAbLoop", PrivateInstance)!;
                var loopTimer = Field<DispatcherTimer>(player, "_loopJumpTimer");
                var scrubTimer = Field<DispatcherTimer>(player, "_scrubWatchdog");
                int loopTicks = 0, scrubTicks = 0;
                loopTimer.Tick += (_, _) => loopTicks++;
                scrubTimer.Tick += (_, _) => scrubTicks++;

                checkLoop.Invoke(player, [1700L]);
                Assert.True(loopTimer.IsEnabled);
                scrubTimer.Start(); // Model an already open hover preview during playback.
                await player.PauseAsync();
                checkLoop.Invoke(player, [1800L]); // Native acknowledgement can follow the pause request.

                Assert.False(loopTimer.IsEnabled);
                Assert.False(scrubTimer.IsEnabled);
                await Task.Delay(350, token);
                Assert.Equal(0, loopTicks);
                Assert.Equal(0, scrubTicks);
                Assert.True(loop.IsActive);
            }
            finally { lifetime.FinishShow(show); }
        });

    private static T Field<T>(GalleryVideoPlayer player, string name) =>
        (T)typeof(GalleryVideoPlayer).GetField(name, PrivateInstance)!.GetValue(player)!;
}
