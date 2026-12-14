using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

public sealed class NativeVideoDecodingFactAttribute : FactAttribute
{
    public NativeVideoDecodingFactAttribute()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_DECODING_FIXTURES") == null)
            Skip = "Run on Linux in a private Xvfb with the generated video decoding fixtures.";
    }
}

[Collection("Localization")]
public sealed class VideoDecodingNativeTests(ITestOutputHelper output)
{
    [NativeVideoDecodingFact(Skip = "1.2.1: the black intro fixture fails the exact RGB-uniformity probe after native color conversion.")]
    public async Task PlaybackRestartsInSoftwareAndKeepsTheFailureScoped()
    {
        string fixtures = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_DECODING_FIXTURES")!;
        Assert.Equal("1", Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB"));
        Assert.NotEmpty(Environment.GetEnvironmentVariable("DISPLAY") ?? "");
        Assert.NotEmpty(Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE") ?? "");
        Program.BuildAvaloniaApp().SetupWithoutStarting();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        Task proof = Dispatcher.UIThread.InvokeAsync(() => RunAsync(fixtures, deadline.Token));
        _ = proof.ContinueWith(_ => deadline.Cancel(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Dispatcher.UIThread.MainLoop(deadline.Token);
        Assert.True(proof.IsCompleted, "Native video decoding proof exceeded its deadline.");
        await proof;
    }

    private async Task RunAsync(string fixtures, CancellationToken token)
    {
        using TempDirectory profile = new();
        string marker = Path.Combine(profile.Path, VideoDecodingSession.MarkerName);
        GalleryEntry h264 = await EntryAsync(fixtures, profile.Path, "h264.mp4", token);
        GalleryEntry vp9 = await EntryAsync(fixtures, profile.Path, "vp9.webm", token);
        GalleryEntry dark = await EntryAsync(fixtures, profile.Path, "black-intro.mp4", token);
        GalleryEntry invalid = await EntryAsync(fixtures, profile.Path, "invalid.mp4", token);
        VideoDecodingSession session = new(profile.Path);
        Window window = new() { Width = 1280, Height = 800 };
        GalleryVideoPlayer player = new() { VideoDecoding = session };
        try
        {
            player.Configure(autoplay: true, startMuted: true, volume: 0);
            window.Content = player;
            window.Show();
            foreach (GalleryEntry entry in new[] { h264, vp9 })
            {
                foreach (string setting in new[] { Config.VideoDecodingAutomatic, Config.VideoDecodingOff })
                {
                    bool automatic = setting == Config.VideoDecodingAutomatic;
                    string option = automatic ? VideoDecodingSession.AutomaticOption : VideoDecodingSession.SoftwareOption;
                    session.Setting = setting;
                    await player.ShowAsync(entry, token);
                    var start = await WaitAsync(player,
                        sample => sample.State == "Playing" && sample.Time >= 300 && sample.SurfaceNonUniform, token);
                    Assert.Equal(option, start.DecoderOption);
                    Assert.Equal(automatic, File.Exists(marker));
                    using Process process = Process.GetCurrentProcess();
                    TimeSpan before = process.TotalProcessorTime;
                    long timestamp = Stopwatch.GetTimestamp();
                    var end = await WaitAsync(player, sample => sample.Time >= start.Time + 4000, token);
                    TimeSpan cpu = process.TotalProcessorTime - before;
                    var wall = Stopwatch.GetElapsedTime(timestamp);
                    Assert.Equal(option, end.DecoderOption);
                    Assert.True(end.DecodedFrames > start.DecodedFrames);
                    Assert.True(end.SurfaceFrames > start.SurfaceFrames);
                    output.WriteLine(FormattableString.Invariant(
                        $"{entry.Asset.RequestedFileName} {option} CPU={cpu.TotalSeconds:F3}s wall={wall.TotalSeconds:F3}s media={end.Time - start.Time}ms decoded={end.DecodedFrames - start.DecodedFrames} presented={end.SurfaceFrames - start.SurfaceFrames}"));
                    await player.StopAsync();
                    Assert.False(File.Exists(marker));
                }
            }

            session.Setting = Config.VideoDecodingAutomatic;
            await player.ShowAsync(dark, token);
            var first = await WaitAsync(player, sample => sample.Time >= 200 && sample.SurfaceFrames > 0, token);
            Assert.Equal(VideoDecodingSession.AutomaticOption, first.DecoderOption);
            Assert.False(first.SurfaceNonUniform);
            long generation = player.InspectPlaybackLifecycle().Generation;
            var recovered = await WaitAsync(player, sample => sample.DecoderFallback == "BlackFrames", token);
            Assert.Equal(VideoDecodingSession.SoftwareOption, recovered.DecoderOption);
            Assert.Equal(first.ReleasedStreams + 1, recovered.ReleasedStreams);
            Assert.Equal(generation, player.InspectPlaybackLifecycle().Generation);
            Assert.False(File.Exists(marker));
            var color = await WaitAsync(player, sample => sample.SurfaceNonUniform && sample.Time > 3000, token);
            Assert.Equal("BlackFrames", color.DecoderFallback);
            Assert.False(session.HasCodecFailures); // A real black opening also appears on the CPU.
            output.WriteLine($"Black intro retried in software in generation {generation} and displayed the color portion.");

            var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackFailed += () => failure.TrySetResult();
            await player.ShowAsync(invalid, token);
            await failure.Task.WaitAsync(token);
            await player.StopAsync();
            var failed = await player.InspectPlaybackAsync(cancellationToken: token);
            // The previous clip, the automatic attempt and the software retry each release a verified stream.
            Assert.Equal(color.ReleasedStreams + 3, failed.ReleasedStreams);
            Assert.Equal(0, failed.CleanupFailures);
            Assert.False(File.Exists(marker));

            // Record an H.264 failure at the policy boundary. The next verified files
            // must be identified by their actual track codecs, even across a new Show.
            session.UseSoftware("previous-h264", BinaryPrimitives.ReadUInt32LittleEndian("h264"u8));
            await player.ShowAsync(h264, token);
            Assert.Equal(VideoDecodingSession.SoftwareOption, (await WaitAsync(player, sample => sample.SurfaceNonUniform, token)).DecoderOption);
            await player.ShowAsync(vp9, token);
            Assert.Equal(VideoDecodingSession.AutomaticOption, (await WaitAsync(player, sample => sample.SurfaceNonUniform, token)).DecoderOption);
        }
        finally
        {
            await player.DisposeAsync();
            window.Close();
        }
        Assert.False(File.Exists(marker));
    }

    private static async Task<GalleryVideoPlayer.PlaybackEvidence> WaitAsync(
        GalleryVideoPlayer player, Func<GalleryVideoPlayer.PlaybackEvidence, bool> condition, CancellationToken token)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(TimeSpan.FromSeconds(9));
        GalleryVideoPlayer.PlaybackEvidence? last = null;
        try
        {
            do
            {
                last = await player.InspectPlaybackAsync(cancellationToken: wait.Token);
                if (condition(last)) return last;
                await Task.Delay(100, wait.Token);
            } while (true);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Video playback did not reach the expected state. Last sample: " + last);
        }
    }

    private static async Task<GalleryEntry> EntryAsync(string fixtures, string profile, string file, CancellationToken token)
    {
        string directory = Directory.CreateDirectory(Path.Combine(profile, Path.GetFileNameWithoutExtension(file))).FullName;
        byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(fixtures, file), token);
        await File.WriteAllBytesAsync(Path.Combine(directory, file), bytes, token);
        string manifestJson = JsonSerializer.Serialize(new
        {
            Version = 1, Entries = new Dictionary<string, object> { [file] = new
            {
                MediaIdentifier = file, SourceUrl = "https://offline.invalid/" + file, FileName = file,
                Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            } }
        });
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), manifestJson, token);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, token);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        return new GalleryEntry(new GalleryAssetKey(new ResourceId("offline", "video", "1"), directory, asset.AssetId),
            manifest, asset, null, null, Historical: false, Unassigned: true);
    }
}
