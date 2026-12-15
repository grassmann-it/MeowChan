using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopSmoke;

internal static class ReaderHoverVideoChecks
{
    internal static async Task RunAsync(MainWindow owner)
    {
        string fixture = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_FIXTURE")
            ?? throw new InvalidOperationException("Set MEOWCHAN_VIDEO_FIXTURE to a local clip with audio.");
        byte[] source = await File.ReadAllBytesAsync(fixture);
        string directory = Path.Combine(Path.GetTempPath(), "meowchan-reader-hover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string? previousMotion = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? previousReducedMotion = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        var root = new Grid();
        var anchors = new UniformGrid { Rows = 4, Columns = 5, Width = 440, Height = 240,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var away = new Button { Content = "Other control", HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom };
        root.Children.Add(anchors);
        root.Children.Add(away);
        var window = new Window { Width = 1120, Height = 720, Content = root, ShowInTaskbar = false };
        bool privatePreview = false;
        var cache = new VideoScrubPreviewCache(Path.Combine(directory, "scrub"), new VideoScrubPreviewOptions(8));
        var hover = new ReaderHoverEnlarge(root, () => !privatePreview, () => cache, () => null);
        ReaderMediaPreferences preferences = ReaderMediaPreferences.Default with { HoverEnlarge = true };
        int resolved = 0;
        var buttons = new List<Button>();
        try
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", "on");
            MotionPolicy.Refresh();
            var records = new Dictionary<string, object>();
            for (int i = 0; i < 20; i++)
            {
                string name = $"clip-{i:D2}" + Path.GetExtension(fixture);
                byte[] bytes = [.. source, (byte)i];
                await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
                records[name] = new
                {
                    MediaIdentifier = name, SourceUrl = "https://offline.invalid/" + name, FileName = name, OriginalFileName = name,
                    Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
                };
            }
            await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
                JsonSerializer.Serialize(new { Version = 1, Entries = records }));
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, directory, CancellationToken.None);
            foreach (MediaAssetReference asset in manifest.GetPage().OrderBy(asset => asset.RequestedFileName))
            {
                GalleryEntry entry = new(new(new("offline", "reader", "hover"), directory, asset.AssetId),
                    manifest, asset, null, null, false, false);
                ArchiveAttachmentRow row = new(new CapturedAttachment(0, asset.MediaIdentifier, OriginalFileName: asset.OriginalFileName))
                {
                    LoadSized = (_, _, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null),
                    ResolveEntry = _ => { resolved++; return Task.FromResult<GalleryEntry?>(entry); }
                };
                ArchiveAttachmentView view = new() { DataContext = row };
                Button anchor = new() { Content = asset.RequestedFileName, Margin = new Thickness(3),
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
                anchor.PointerEntered += (_, _) => hover.Enter(view, row, anchor);
                buttons.Add(anchor);
                anchors.Children.Add(anchor);
            }
            Require(buttons.Count == 20, "Missing saved fixture clips.");
            hover.Configure(preferences);
            window.Show(owner);
            using MediaNativeInput native = new(window);
            await Program.WaitUntilAsync(() => window.IsActive && away.IsArrangeValid);
            await native.MoveAsync(away);
            Require(away.Focus(), "Could not set a focus target for hover.");

            Stopwatch dwell = Stopwatch.StartNew();
            await native.MoveAsync(buttons[0]);
            await Program.WaitUntilAsync(() => hover.Player != null);
            Require(dwell.ElapsedMilliseconds >= preferences.HoverVideo.DelayMs, "The video started before dwell.");
            GalleryVideoPlayer player = hover.Player!;
            using var frameTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            GalleryVideoPlayer.PlaybackEvidence playing;
            do
            {
                playing = await player.InspectPlaybackAsync(cancellationToken: frameTimeout.Token);
                if (playing.SurfaceFrames < 2) await Task.Delay(50, frameTimeout.Token);
            }
            while (playing.SurfaceFrames < 2);
            Require(player.Muted && playing.DecodedAudio == 0 && playing.PlayedAudioBuffers <= 0 && playing.LoopEnabled,
                "Hover playback did not use mute and repeat.");
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), away), "Hover moved focus.");

            await native.MoveAsync(away);
            Task retiring = hover.VideoWork;
            await native.MoveAsync(buttons[5]);
            await Program.WaitUntilAsync(() => hover.Player is { } next && !ReferenceEquals(next, player));
            Require(retiring.IsCompletedSuccessfully, "The next hover allocated a player before retiring the first.");
            GalleryVideoPlayer.PlaybackEvidence released = await player.InspectPlaybackAsync();
            Require(released.Disposed && !released.HasPlayback && !released.HasEngine && released.CleanupFailures == 0,
                "Leaving the video retained native playback.");
            await native.MoveAsync(away);
            await hover.VideoWork.WaitAsync(TimeSpan.FromSeconds(15));

            using Process process = Process.GetCurrentProcess();
            long before = process.WorkingSet64;
            int starts = resolved;
            foreach (Button anchor in buttons)
            {
                await native.MoveAsync(anchor);
                Require(hover.Player == null, "A swept anchor created a player before dwell.");
            }
            await native.MoveAsync(away);
            await hover.VideoWork;
            process.Refresh();
            Require(resolved == starts && process.WorkingSet64 - before < 32L * 1024 * 1024,
                "The 20-clip sweep started optional work or retained more than 32 MiB RSS.");
            Console.WriteLine($"SMOKE reader hover sweep 20 clips: RSS {before} -> {process.WorkingSet64} bytes.");

            await native.MoveAsync(buttons[0]);
            await Program.WaitUntilAsync(() => hover.Player != null);
            privatePreview = true;
            hover.RecheckPrivacy();
            await hover.VideoWork;
            Require(!hover.IsOpen && hover.Player == null, "Privacy left an open native preview.");
            await native.MoveAsync(away);
            await native.MoveAsync(buttons[0]);
            await Task.Delay(preferences.HoverVideo.DelayMs + 100);
            Require(!hover.IsOpen, "Privacy allowed a new preview.");

            privatePreview = false;
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", "reduced");
            MotionPolicy.Refresh();
            await native.MoveAsync(away);
            await native.MoveAsync(buttons[0]);
            await Program.WaitUntilAsync(() => hover.IsOpen);
            Require(hover.Player == null && hover.SequenceFrame == null, "Reduced motion allowed a moving preview.");

            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", "on");
            MotionPolicy.Refresh();
            hover.Configure(preferences with { HoverVideo = preferences.HoverVideo with { Autoplay = false } });
            await native.MoveAsync(away);
            await native.MoveAsync(buttons[0]);
            await Program.WaitUntilAsync(() => hover.SequenceFrame != null);
            var first = hover.SequenceFrame;
            await Program.WaitUntilAsync(() => hover.SequenceFrame != null && !ReferenceEquals(hover.SequenceFrame, first));
            Require(hover.Player == null, "Autoplay was disabled but a video player was created.");
        }
        finally
        {
            await hover.CloseAndJoinAsync();
            window.Close();
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", previousMotion);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", previousReducedMotion);
            MotionPolicy.Refresh();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
