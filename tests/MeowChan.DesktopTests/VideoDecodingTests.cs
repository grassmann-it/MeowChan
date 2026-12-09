using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using LibVLCSharp.Shared;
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

    [Fact]
    public void AutomaticEngineFailureReleasesThePartialAttemptAndOpensTheSameInputOnceWithSoftware()
    {
        List<string> steps = new();
        InvalidOperationException failure = new("libvlc_media_player_new failed");
        Exception? reported = null;
        bool automatic = VideoEngineFallback.Open(automatic: true, hardware =>
        {
            steps.Add(hardware ? "automatic" : "software");
            if (hardware) throw failure;
        }, () => steps.Add("release"), error =>
        {
            steps.Add("fell-back");
            reported = error;
        });

        Assert.False(automatic);
        Assert.Equal(new[] { "automatic", "release", "fell-back", "software" }, steps);
        Assert.Same(failure, reported);
    }

    [Fact]
    public void EngineFallbackTriesSoftwareOnlyOnceAndNeverForCancellationOrASoftwareChoice()
    {
        int software = 0, releases = 0, fallbacks = 0;
        void Fail(bool hardware)
        {
            if (!hardware) software++;
            throw new InvalidOperationException(hardware ? "automatic" : "software");
        }
        var both = Assert.Throws<InvalidOperationException>(() =>
            VideoEngineFallback.Open(true, Fail, () => releases++, _ => fallbacks++));
        Assert.Equal("software", both.Message);
        Assert.Equal((1, 1, 1), (software, releases, fallbacks));

        Assert.Throws<OperationCanceledException>(() => VideoEngineFallback.Open(true,
            hardware => { if (!hardware) software++; throw new OperationCanceledException(); },
            () => releases++, _ => fallbacks++));
        Assert.Equal((1, 1, 1), (software, releases, fallbacks));

        Assert.Equal("software", Assert.Throws<InvalidOperationException>(() =>
            VideoEngineFallback.Open(false, Fail, () => releases++, _ => fallbacks++)).Message);
        Assert.Equal((2, 1, 1), (software, releases, fallbacks));

        bool opened = false;
        Assert.False(VideoEngineFallback.Open(false, hardware => opened = !hardware, () => releases++, _ => fallbacks++));
        Assert.True(opened);
        Assert.True(VideoEngineFallback.Open(true, hardware => opened = hardware, () => releases++, _ => fallbacks++));
        Assert.True(opened);
        Assert.Equal((1, 1), (releases, fallbacks));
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

    [Fact]
    public void SoftwareDecoderOptionsDisableVideoToolboxOnlyOnMacOS()
    {
        string[] macSoftware = VideoDecodingSession.PlaybackEngineOptions(automatic: false, isMacOS: true);
        Assert.Contains(VideoDecodingSession.SoftwareOption, macSoftware);
        Assert.Contains(VideoDecodingSession.MacDisableHardwareOption, macSoftware);
        Assert.DoesNotContain(VideoDecodingSession.AutomaticOption, macSoftware);

        string[] macPoster = VideoDecodingSession.PosterEngineOptions(isMacOS: true);
        Assert.Contains(VideoDecodingSession.SoftwareOption, macPoster);
        Assert.Contains(VideoDecodingSession.MacDisableHardwareOption, macPoster);

        string[] macAutomatic = VideoDecodingSession.PlaybackEngineOptions(automatic: true, isMacOS: true);
        Assert.Contains(VideoDecodingSession.AutomaticOption, macAutomatic);
        Assert.DoesNotContain(VideoDecodingSession.MacDisableHardwareOption, macAutomatic);
        Assert.DoesNotContain(VideoDecodingSession.SoftwareOption, macAutomatic);

        string[] otherSoftware = VideoDecodingSession.PlaybackEngineOptions(automatic: false, isMacOS: false);
        Assert.Contains(VideoDecodingSession.SoftwareOption, otherSoftware);
        Assert.DoesNotContain(VideoDecodingSession.MacDisableHardwareOption, otherSoftware);

        string[] otherPoster = VideoDecodingSession.PosterEngineOptions(isMacOS: false);
        Assert.Contains(VideoDecodingSession.SoftwareOption, otherPoster);
        Assert.DoesNotContain(VideoDecodingSession.MacDisableHardwareOption, otherPoster);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PosterCallbacksKeepEachOutputBufferAndCaptureGeometryAcrossFormatChanges(bool captureOld)
    {
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        // Run the decoder's actual callback delegates without starting LibVLC.
        Type type = typeof(VideoPosterDecoder).GetNestedType("DecodeSession", BindingFlags.NonPublic)!;
        var ctor = type.GetConstructor(privateInstance, null,
            [typeof(Stream), typeof(string), typeof(TimeSpan), typeof(int), typeof(int),
                typeof(VideoPosterAttemptDiagnostics), typeof(VideoDecodeContext), typeof(bool), typeof(long)], null)!;
        using MemoryStream stream = new();
        await using var session = (IAsyncDisposable)ctor.Invoke([stream, null, TimeSpan.Zero, 960, 640, null, null, false, 0L]);
        T Field<T>(string name) => (T)type.GetField(name, privateInstance)!.GetValue(session)!;
        var format = Field<MediaPlayer.LibVLCVideoFormatCb>("_format");
        var videoLock = Field<MediaPlayer.LibVLCVideoLockCb>("_lock");
        var unlock = Field<MediaPlayer.LibVLCVideoUnlockCb>("_unlock");
        IntPtr scratch = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            (IntPtr Opaque, uint Width, uint Height, uint Pitch, uint Lines) Format(uint width, uint height)
            {
                IntPtr opaque = IntPtr.Zero;
                uint pitch = 0, lines = 0;
                Assert.Equal(1u, format(ref opaque, scratch, ref width, ref height, ref pitch, ref lines));
                return (opaque, width, height, pitch, lines);
            }

            var old = Format(1280, 720);
            IntPtr heldPicture = videoLock(old.Opaque, scratch);
            IntPtr oldPixels = Marshal.ReadIntPtr(scratch);
            var next = Format(64, 36);
            IntPtr nextPicture = videoLock(next.Opaque, scratch);
            IntPtr nextPixels = Marshal.ReadIntPtr(scratch);
            Assert.True(old.Pitch * old.Lines > next.Pitch * next.Lines);
            Assert.NotEqual(oldPixels, nextPixels);
            Assert.NotEqual(IntPtr.Zero, old.Opaque);
            Assert.NotEqual(old.Opaque, next.Opaque);
            Assert.NotEqual(IntPtr.Zero, next.Opaque);
            const byte oldMarker = 0x35, nextMarker = 0x72;
            Marshal.WriteByte(oldPixels, oldMarker);
            Marshal.WriteByte(nextPixels, nextMarker);
            unlock(old.Opaque, heldPicture, IntPtr.Zero);
            unlock(next.Opaque, nextPicture, IntPtr.Zero);

            var chosen = captureOld ? old : next;
            IntPtr picture = videoLock(chosen.Opaque, scratch);
            Assert.NotEqual(IntPtr.Zero, picture);
            Assert.Equal(captureOld ? oldPixels : nextPixels, Marshal.ReadIntPtr(scratch));
            unlock(chosen.Opaque, picture, IntPtr.Zero);

            var frame = await Field<TaskCompletionSource<VideoPosterDecoder.Frame>>("_frame").Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((int)chosen.Width, frame.Width);
            Assert.Equal((int)chosen.Height, frame.Height);
            Assert.Equal((int)chosen.Pitch, frame.Pitch);
            Assert.Equal(frame.Pitch * frame.Height, frame.Pixels.Length);
            Assert.Equal(captureOld ? 1280 : 64, frame.CodedWidth);
            Assert.Equal(captureOld ? 720 : 36, frame.CodedHeight);
            Assert.Equal(captureOld ? oldMarker : nextMarker, frame.Pixels[0]);
        }
        finally { Marshal.FreeHGlobal(scratch); }
    }

    [Fact]
    public void AutomaticFallbackTeardownPreservesNativeCallbackSafety()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "MeowChan.sln"))) root = Path.GetDirectoryName(root);
        if (root == null) throw new DirectoryNotFoundException("Repository root not found.");
        string Read(string relative) => File.ReadAllText(Path.Combine(root, relative)).Replace("\r\n", "\n");

        string player = Read("Desktop/GalleryVideoPlayer.cs");
        Assert.Contains("failedPlayer?.Dispose(); failedSurface?.Dispose(); failedMedia?.Dispose();", player);

        string scrub = Read("Desktop/GalleryVideoPlayer.Scrub.cs");
        Assert.DoesNotContain("catch (ArgumentException) when (!IsDisposed)", scrub);
    }
}
