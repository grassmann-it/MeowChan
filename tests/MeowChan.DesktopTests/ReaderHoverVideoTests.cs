using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class ReaderHoverVideoTests
{
    [Fact]
    public void DefaultsAndClampedConfigAreAvailableToTheReader()
    {
        Config config = new();
        ReaderHoverVideoOptions options = ReaderMediaPreferences.From(config).HoverVideo;
        Assert.True(options.Autoplay);
        Assert.Equal(250, options.DelayMs);
        Assert.Equal(Enumerable.Range(0, 10).Select(index => index * 1000L), options.FramePositions(10000));
        Assert.True(options.AllowsPlayback(16L * 1024 * 1024, 1280, 720));
        Assert.False(options.AllowsPlayback(16L * 1024 * 1024 + 1, 1280, 720));
        Assert.False(options.AllowsPlayback(1024, 1920, 1080));
        Assert.False(options.AllowsPlayback(1024, 0, 0));

        config.ReaderHoverVideoAutoplay = false;
        config.ReaderHoverVideoDelayMs = int.MaxValue;
        config.ReaderHoverVideoIntervalMode = "seconds";
        config.ReaderHoverVideoInterval = 2;
        options = ReaderMediaPreferences.From(config.Clone()).HoverVideo;
        Assert.False(options.AllowsPlayback(1024, 640, 480));
        Assert.Equal(Config.ReaderHoverVideoDelayMsMaximum, options.DelayMs);
        Assert.Equal(new long[] { 0, 2000, 4000 }, options.FramePositions(6000));
        long[] longClip = options.FramePositions(1000_000).ToArray();
        Assert.InRange(longClip.Length, 2, ReaderHoverVideoOptions.MaximumFrames);
        Assert.All(longClip, position => Assert.Equal(0L, position % 2000));
        Assert.True(longClip[^1] >= 900_000);
    }

    [Fact]
    public async Task OptionalPlaybackNeverPreemptsForegroundOrAnIncompleteRelease()
    {
        var coordinator = new VideoPlaybackCoordinator();
        object foreground = new(), hover = new();
        int foregroundRetired = 0, hoverRetired = 0;
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await coordinator.Claim(foreground, () => { foregroundRetired++; return drain.Task; });
        Assert.False(coordinator.TryClaimIdle(hover, () => Task.CompletedTask));
        Assert.Equal(0, foregroundRetired);

        coordinator.Release(foreground, drain.Task);
        Assert.False(coordinator.TryClaimIdle(hover, () => Task.CompletedTask));
        drain.SetResult();
        Assert.True(coordinator.TryClaimIdle(hover, () => { hoverRetired++; return Task.CompletedTask; }));
        Assert.False(coordinator.TryClaimIdle(new object(), () => Task.CompletedTask));
        await coordinator.Claim(foreground, () => Task.CompletedTask);
        Assert.Equal(1, hoverRetired);
    }
}
