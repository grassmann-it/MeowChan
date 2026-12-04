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
}
