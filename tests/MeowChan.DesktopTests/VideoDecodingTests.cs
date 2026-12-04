using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class VideoDecodingTests
{
    [Theory]
    [InlineData("{}", Config.VideoDecodingAutomatic)]
    [InlineData("""{"VideoHardwareDecoding":{"invalid":true},"VideoVolume":29}""", Config.VideoDecodingAutomatic)]
    [InlineData("""{"VideoHardwareDecoding":" off ","VideoVolume":29}""", Config.VideoDecodingOff)]
    public void SettingSurvivesOlderProfilesInvalidValuesAndPortableSettings(string json, string expected)
    {
        using TempDirectory profile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), json);
        Config config = Config.LoadConfig(profile.Path);
        Assert.Null(config.LoadWarning);
        Assert.Equal(expected, config.VideoHardwareDecoding);
        if (json != "{}") Assert.Equal(29, config.VideoVolume);

        Config copy = new();
        copy.CopyFrom(config.Clone());
        Config portable = JsonSerializer.Deserialize(SettingsTransfer.Export(copy, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        Config live = new();
        live.CopySettingsFieldsFrom(portable);
        live.SaveConfig(profile.Path);
        Assert.Equal(expected, Config.LoadConfig(profile.Path).VideoHardwareDecoding);
    }

    [Fact]
    public void SettingsExposeTheLocalizedChoiceAndSaveTheKeyboardSelection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new() { DownloadPath = profile.Path };
        using SettingsEditor editor = new(config, saved =>
        {
            saved.SaveConfig(profile.Path);
            return Task.CompletedTask;
        }) { IsAvailable = true };
        Window window = new() { Content = editor, Width = 1100, Height = 850 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Assert.True(editor.RevealSetting(nameof(Config.VideoHardwareDecoding)));
            ContextGestures.Settle(window);
            var input = editor.FindControl<ComboBox>("VideoHardwareDecodingInput")!;
            Assert.Equal(Config.VideoDecodingAutomatic, Assert.IsType<SettingsChoice>(input.SelectedItem).Value);
            Assert.Equal(editor.VideoDecodingHint, ToolTip.GetTip(input));
            Assert.Equal(editor.VideoDecodingLabel, AutomationProperties.GetName(input));

            ContextGestures.KeyStroke(input, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(Config.VideoDecodingOff, Assert.IsType<SettingsChoice>(input.SelectedItem).Value);
            Texts.SetLanguage("de");
            ContextGestures.Settle(window);
            Assert.Equal("Aus", Assert.IsType<SettingsChoice>(input.SelectedItem).Label);
            Assert.Contains("CPU", Assert.IsType<string>(ToolTip.GetTip(input)));
            ContextGestures.KeyStroke(editor.FindControl<Button>("SaveSettingsButton")!, Key.Enter, PhysicalKey.Enter);
            BooruComponentDispatcher.WaitUntil(() => File.Exists(Path.Combine(profile.Path, "settings.json")), "the saved video choice");
            Assert.Equal(Config.VideoDecodingOff, Config.LoadConfig(profile.Path).VideoHardwareDecoding);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CrashMarkerDisablesOneSessionAndWarningIsConsumedOnce()
    {
        using TempDirectory profile = new();
        var interrupted = new VideoDecodingSession(profile.Path);
        Assert.True(interrupted.BeginAutomatic("video"));
        Assert.True(File.Exists(Path.Combine(profile.Path, VideoDecodingSession.MarkerName)));

        var recovered = new VideoDecodingSession(profile.Path);
        Assert.False(recovered.AllowsAutomatic("video"));
        Assert.False(recovered.BeginAutomatic("video"));
        Assert.True(recovered.TakeRecoveryNotice());
        Assert.False(recovered.TakeRecoveryNotice());
        Assert.False(File.Exists(Path.Combine(profile.Path, VideoDecodingSession.MarkerName)));

        var next = new VideoDecodingSession(profile.Path);
        Assert.True(next.AllowsAutomatic("video"));
        Assert.False(next.TakeRecoveryNotice());
    }

    [Fact]
    public void MarkerLivesThroughOverlappingPlayersAndCleanCloseRemovesIt()
    {
        using TempDirectory profile = new();
        var session = new VideoDecodingSession(profile.Path);
        string marker = Path.Combine(profile.Path, VideoDecodingSession.MarkerName);
        Assert.True(session.BeginAutomatic("video"));
        Assert.True(session.BeginAutomatic("video"));
        session.EndAutomatic();
        Assert.True(File.Exists(marker));
        session.EndAutomatic();
        Assert.False(File.Exists(marker));
        Assert.False(new VideoDecodingSession(profile.Path).TakeRecoveryNotice());
    }

    [Fact]
    public void FallbackIsScopedToTheCodecAndVerifiedAsset()
    {
        using TempDirectory profile = new();
        var session = new VideoDecodingSession(profile.Path);
        session.UseSoftware("failed", 0);
        Assert.False(session.AllowsAutomatic("failed", 1));
        Assert.True(session.AllowsAutomatic("other", 1));
        session.UseSoftware("failed", 1);
        Assert.True(session.HasCodecFailures);
        Assert.False(session.AllowsAutomatic("other", 1));
        Assert.True(session.AllowsAutomatic("other", 2));
        Assert.True(new VideoDecodingSession(profile.Path).AllowsAutomatic("failed", 1));
    }

    [Fact]
    public void StartupWatchdogDistinguishesMissingFramesSustainedBlackAndActualContent()
    {
        VideoStartupProbe unavailable = new(0);
        Assert.Null(unavailable.Observe(0, null, TimeSpan.FromSeconds(4)));
        Assert.Equal(VideoDecodeFailure.NoFrame, unavailable.Observe(0, null, TimeSpan.FromSeconds(5)));

        VideoStartupProbe black = new(0);
        Assert.Null(black.Observe(3, false, TimeSpan.FromMilliseconds(250)));
        Assert.Null(black.Observe(3, false, TimeSpan.FromMilliseconds(2250)));
        Assert.Equal(VideoDecodeFailure.BlackFrames, black.Observe(6, false, TimeSpan.FromMilliseconds(2250)));

        VideoStartupProbe fadeIn = new(0);
        Assert.Null(fadeIn.Observe(1, false, TimeSpan.FromSeconds(1)));
        Assert.Null(fadeIn.Observe(31, true, TimeSpan.FromSeconds(2)));
        Assert.True(fadeIn.HasContent);
        Assert.True(fadeIn.Finished);

        VideoStartupProbe unavailableSnapshot = new(0);
        Assert.Null(unavailableSnapshot.Observe(30, null, TimeSpan.FromSeconds(5)));
        Assert.True(unavailableSnapshot.Finished);
    }

    private static VideoTimelineInteraction PlayingTimeline()
    {
        VideoTimelineInteraction timeline = new();
        timeline.Reset(1);
        Assert.True(timeline.Observe(1, timeline.Revision, 0));
        return timeline;
    }

    // One watchdog tick of the player: a seek since the last tick restarts the check and skips the observation.
    private static VideoDecodeFailure? Tick(VideoStartupWatch watch, int frames, TimeSpan now, out bool restarted)
    {
        restarted = watch.RestartAfterSeek(frames, now);
        return restarted ? null : watch.Observe(frames, null, now);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FocusLossWithoutSeekKeepsTheFirstFrameDeadlineAndStillFallsBack(bool heldPointer)
    {
        VideoTimelineInteraction timeline = PlayingTimeline();
        VideoStartupWatch watch = new(timeline, frames: 0);
        Assert.Null(Tick(watch, 0, TimeSpan.FromMilliseconds(250), out bool restarted));
        Assert.False(restarted);

        // Window deactivation (or the timeline losing focus) cancels the seek gesture and bumps the
        // timeline revision; with or without a pressed but unmoved thumb, no position was requested.
        if (heldPointer) timeline.BeginGesture(pointer: true);
        long revision = timeline.Revision;
        timeline.Cancel();
        Assert.NotEqual(revision, timeline.Revision);

        Assert.Null(Tick(watch, 0, TimeSpan.FromSeconds(4.75), out restarted));
        Assert.False(restarted);
        Assert.Equal(VideoDecodeFailure.NoFrame, Tick(watch, 0, TimeSpan.FromSeconds(5), out restarted));
        Assert.False(restarted);
        Assert.True(watch.Probe.Finished);
    }

    [Fact]
    public void EarlyKeyboardSeekRestartsTheCheckForTheNewPositionInsteadOfEndingIt()
    {
        VideoTimelineInteraction timeline = PlayingTimeline();
        VideoStartupWatch watch = new(timeline, frames: 0);
        Assert.Null(Tick(watch, 0, TimeSpan.FromMilliseconds(250), out _));

        // An arrow key on the focused timeline moves the slider: one latest-seek request, then its readback.
        var seek = Assert.IsType<VideoSeekRequest>(timeline.RequestPosition(1, 6000, 10000, seekable: true));
        Assert.Null(Tick(watch, 0, TimeSpan.FromMilliseconds(500), out bool restarted));
        Assert.True(restarted);
        Assert.True(timeline.Complete(seek, 6000));
        Assert.Null(Tick(watch, 0, TimeSpan.FromMilliseconds(750), out restarted));
        Assert.False(restarted); // the readback is no further seek

        // The original deadline has passed, the one for the new position has not.
        Assert.Null(Tick(watch, 0, TimeSpan.FromSeconds(5.25), out _));
        Assert.False(watch.Probe.Finished);
        // Still no frame at the new position: the CPU restart is requested after the full window.
        Assert.Equal(VideoDecodeFailure.NoFrame, Tick(watch, 0, TimeSpan.FromSeconds(5.5), out restarted));
        Assert.False(restarted);
    }

    [Fact]
    public void SeekRestartsBlackTrackingAndVisiblePixelsAtTheNewPositionConfirmContent()
    {
        VideoTimelineInteraction timeline = PlayingTimeline();
        VideoStartupWatch watch = new(timeline, frames: 0);
        TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);
        Assert.Null(watch.Observe(3, false, Seconds(1)));

        Assert.NotNull(timeline.RequestPosition(1, 3000, 10000, seekable: true));
        Assert.True(watch.RestartAfterSeek(5, Seconds(1.5)));
        Assert.False(watch.Probe.HasFrame);
        Assert.Null(watch.Observe(6, false, Seconds(2)));
        // Black before the seek does not count toward the two seconds at the new position.
        Assert.Null(watch.Observe(9, false, Seconds(3.5)));
        Assert.Null(watch.Observe(12, true, Seconds(3.75)));
        Assert.True(watch.Probe.HasContent);
        Assert.True(watch.Probe.Finished);

        VideoStartupWatch dark = new(timeline, frames: 0);
        Assert.Null(dark.Observe(3, false, Seconds(1)));
        Assert.NotNull(timeline.RequestPosition(1, 4000, 10000, seekable: true));
        Assert.True(dark.RestartAfterSeek(5, Seconds(1.5)));
        Assert.Null(dark.Observe(6, false, Seconds(2)));
        Assert.Equal(VideoDecodeFailure.BlackFrames, dark.Observe(9, false, Seconds(4)));
    }
}
