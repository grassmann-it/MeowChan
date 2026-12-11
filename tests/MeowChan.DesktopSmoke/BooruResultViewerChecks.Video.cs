using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Updates;
using MeowChan.Testing;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static partial class BooruResultViewerChecks
{
    internal static async Task RunVideoAsync(Window owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("booru-video-smoke-");
        try { await CheckVideoAsync(owner, profile); }
        finally { Directory.Delete(profile, recursive: true); }
    }

    private static async Task CheckVideoAsync(Window owner, string profile)
    {
        byte[] mp4 = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "booru-playback-h264-audio.mp4"));
        byte[] portraitMp4 = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "booru-playback-portrait.mp4"));
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, OriginalVideo: mp4, SampleVideo: mp4, VideoExtension: "mp4"));
        DanbooruStubPost portrait = stub.Add(new(1004, OriginalVideo: portraitMp4, SampleVideo: portraitMp4, VideoExtension: "mp4"));
        stub.Publish("cat", portrait.Id, video.Id);
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), AutomaticUpdateChecks = false,
            FirstRunSetupVersion = 1, VideoVolume = 47, MinimizeToTray = false, CloseToTray = false
        }.SaveConfig(profile);
        File.WriteAllText(Path.Combine(profile, BooruContentProfileStore.FileName),
            """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"general","globalBlacklist":"","sourceBlacklists":[]}}""");
        using DanbooruTestBinding fixture = new(stub, pluginId: "meowchan.official.danbooru");
        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, stub.Client(), disableEnvironment: () => "1"))
        { BooruBindingForTests = () => fixture.Binding };
        await host.StartAsync();
        await Program.WaitUntilAsync(() => host.BooruServices is not null);

        using BooruPage page = new(host.BooruServices!);
        BooruWorkbenchView view = page.View;
        view.PlaybackConfig = () => host.Config;
        view.PlaybackGate = new() { VideoDecoding = host.VideoDecoding };
        view.RestoreMediaSidebar(true);
        Window window = new() { Content = page, Width = 1400, Height = 880, ShowInTaskbar = false };
        BooruResultViewerWindow? popup = null;
        HashSet<string> temporaryBefore = PlaybackFiles();
        try
        {
            window.Show(owner);
            await page.ActivateAsync();
            page.ShowQuery("cat");
            await view.Model.Search.SubmitAsync();
            view.RestoreMediaSidebar(true);
            await Program.WaitUntilAsync(() => view.MediaSidebarForTests.IsEffectivelyVisible,
                () => "the Booru details column for the video result");
            using MediaNativeInput native = new(window);
            await CheckInlineVideoAsync(native, portrait, (288, 512), withAudio: false);
            Require(view.OpenResultViewer(portrait.PostId), "The portrait video did not open in the Booru popout.");
            popup = window.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            GalleryVideoPlayer portraitPlayer = await FindPlayingVideoAsync(popup, withAudio: false);
            await CheckPopoutFitAsync(popup, portraitPlayer, (288, 512));
            popup.Close();
            await popup.Cleanup;
            popup = null;
            await SmokeDispatcher.SettleAsync();

            GalleryVideoPlayer stage = await CheckInlineVideoAsync(native, video, (160, 90), withAudio: true);
            Require(view.OpenResultViewer(video.PostId), "The video did not open in the Booru popout.");
            popup = window.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            GalleryVideoPlayer fullscreen = await FindPlayingVideoAsync(popup, withAudio: true);
            Require((await stage.InspectPlaybackAsync()).Disposed, "The stage decoder outlived its handoff to the popout.");
            await CheckPopoutFitAsync(popup, fullscreen, (160, 90));
            GalleryViewer picture = popup.GetVisualDescendants().OfType<GalleryViewer>().Single();
            string path = picture.CurrentEntry!.Asset.Path;
            Require(picture.Focus(), "The popout picture could not take keyboard focus.");
            Send(picture, Key.F11);
            await Program.WaitUntilAsync(() => popup.WindowState == WindowState.FullScreen);
            await CheckVideoFitAsync(fullscreen, Find<Control>(popup, "GalleryViewport"), (160, 90), "popout / fullscreen");
            Require(Find<Control>(popup, "GalleryVideoSeek").IsEffectivelyVisible
                && Find<Button>(popup, "GalleryVideoMute").IsEffectivelyVisible
                && Find<Button>(popup, "GalleryVideoLoop").IsEffectivelyVisible, "The fullscreen transport is incomplete.");
            await Program.WaitUntilAsync(() => fullscreen.CanAdjustVolume,
                () => "The popout audio output did not become available.");
            ToggleButton mute = Find<ToggleButton>(popup, "GalleryVideoMute");
            Require(mute.IsChecked == true, "The popout transport did not start muted.");
            await fullscreen.ToggleMuteAsync();
            Require(mute.IsChecked == false, "The popout transport did not accept the unmute action.");
            DateTime audioDeadline = DateTime.UtcNow.AddSeconds(5);
            GalleryVideoPlayer.PlaybackEvidence audio = await fullscreen.InspectPlaybackAsync();
            while (audio is not { Muted: false, Volume: 47 } && DateTime.UtcNow < audioDeadline)
            {
                await Task.Delay(50);
                audio = await fullscreen.InspectPlaybackAsync();
            }
            Require(audio is { Muted: false, Volume: 47 },
                $"Unmuting did not restore the configured volume (mute={audio.Muted}, volume={audio.Volume}).");

            view.Model.Search.PreviewContent!.SetPreviewPrivacy(true);
            Require(!fullscreen.IsEffectivelyVisible, "A clear video surface remained visible after reblur.");
            await Program.WaitUntilAsync(() => !File.Exists(path), () => "The private playback file remained after reblur.");
            Require((await fullscreen.InspectPlaybackAsync()).Disposed, "The popout decoder survived reblur.");
            popup.Close();
            await popup.Cleanup;
            Require(PlaybackFiles().SetEquals(temporaryBefore), "The playback handoffs left temporary files behind.");
            Require(stub.OriginalRequests == 0 && stub.Violations.IsEmpty,
                "Playing video bypassed the expected sample transport.");
            Console.WriteLine("SMOKE BOORU VIDEO PASS: portrait and landscape fit, muted loop, fullscreen transport, reblur and file retirement. "
                + $"Video GETs {stub.Requests.Count(url => url.EndsWith(".mp4", StringComparison.Ordinal))}.");
        }
        finally
        {
            popup?.Close();
            window.Close();
            await view.DisposeAsync();
        }

        async Task<GalleryVideoPlayer> CheckInlineVideoAsync(MediaNativeInput native, DanbooruStubPost post,
            (int Width, int Height) size, bool withAudio)
        {
            view.SetResultView(BooruResultView.List, save: false);
            string resultName = "BooruResult:" + post.PostId;
            await Program.WaitUntilAsync(() => view.GetVisualDescendants().OfType<Border>().Any(card =>
                card.Name == resultName && card.IsEffectivelyVisible && card.Bounds.Width > 0),
                () => $"The video result {post.PostId} was not visible.");
            Border result = Find<Border>(view, resultName);
            Require(result.Focus(), $"The video result {post.PostId} did not take focus.");
            // Clicking an already selected result requests the sample; restoring cursor focus alone does not.
            await native.ClickAsync(result);
            BooruMediaSidebar sidebar = view.MediaSidebarForTests;
            GalleryVideoPlayer details = await FindPlayingVideoAsync(sidebar, withAudio);
            var initial = await details.InspectPlaybackAsync();
            Require(initial.Muted && initial.LoopEnabled && initial.Volume == 47,
                "The Booru details player did not start muted, looping and with the configured volume.");
            Control preview = (Control)Find<Image>(sidebar, "BooruMediaPreview").GetVisualParent()!;
            view.ApplyMediaSidebarWidthForTests(540);
            await ResizeVideoWindowAsync(window, 1400, 880);
            await CheckVideoFitAsync(details, preview, size, "details / list / wide");
            if (withAudio)
            {
                string? captures = Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_SHOTS");
                if (!string.IsNullOrEmpty(captures)) Program.CaptureWindow(window, "booru-video-rechts.png", captures);
                view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Bottom);
                await Program.WaitUntilAsync(() => view.IsMediaSidebarAtBottom && sidebar.IsEffectivelyVisible);
                Require(ReferenceEquals(details, await FindPlayingVideoAsync(sidebar, withAudio)),
                    "Docking the Booru sidebar below the results replaced the live player.");
                await CheckVideoFitAsync(details, preview, size, "details / list / bottom");
                if (!string.IsNullOrEmpty(captures)) Program.CaptureWindow(window, "booru-video-unten.png", captures);
                view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Right);
                await Program.WaitUntilAsync(() => !view.IsMediaSidebarAtBottom && sidebar.IsEffectivelyVisible);
                Require(ReferenceEquals(details, await FindPlayingVideoAsync(sidebar, withAudio)),
                    "Docking the Booru sidebar back on the right replaced the live player.");
            }
            view.ApplyMediaSidebarWidthForTests(260);
            await ResizeVideoWindowAsync(window, 900, 640);
            sidebar.ToggleFacts();
            await CheckVideoFitAsync(details, preview, size, "details / list / narrow / info expanded");
            sidebar.ToggleFacts();
            view.SetResultView(BooruResultView.Grid, save: false);
            details = await FindPlayingVideoAsync(sidebar, withAudio);
            await CheckVideoFitAsync(details, preview, size, "details / grid / narrow / info collapsed");

            Require(view.OpenGallery(post.PostId), "The video did not open on the Booru gallery stage.");
            GalleryVideoPlayer stage = await FindPlayingVideoAsync(view.Gallery, withAudio);
            Require((await details.InspectPlaybackAsync()).Disposed, "The details decoder outlived its handoff to the stage.");
            await CheckVideoFitAsync(stage, view.Gallery.Stage, size, "gallery / narrow / dock open");
            view.RestoreMediaSidebar(false);
            await ResizeVideoWindowAsync(window, 1400, 880);
            await CheckVideoFitAsync(stage, view.Gallery.Stage, size, "gallery / wide / dock closed");
            view.RestoreMediaSidebar(true);
            return stage;
        }
    }

    private static async Task CheckPopoutFitAsync(Window popup, GalleryVideoPlayer player, (int Width, int Height) size)
    {
        Control viewport = Find<Control>(popup, "GalleryViewport");
        ToggleButton tags = Find<ToggleButton>(popup, "BooruViewerTagsToggle");
        await ResizeVideoWindowAsync(popup, 720, 600);
        Require(tags.IsChecked == true, "The video popout did not open with its tag dock.");
        await CheckVideoFitAsync(player, viewport, size, "popout / narrow / tags open");
        Click(tags);
        await ResizeVideoWindowAsync(popup, 1200, 820);
        Require(tags.IsChecked == false, "The video popout's tag dock did not close.");
        await CheckVideoFitAsync(player, viewport, size, "popout / wide / tags closed");
    }

    private static async Task ResizeVideoWindowAsync(Window window, double width, double height)
    {
        window.Width = width;
        window.Height = height;
        await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - width) <= 1
            && Math.Abs(window.ClientSize.Height - height) <= 1, () => $"Video test window is {window.ClientSize}, expected {width}x{height}.");
        await SmokeDispatcher.SettleAsync();
    }

    private static async Task CheckVideoFitAsync(GalleryVideoPlayer player, Control preview, (int Width, int Height) size, string context)
    {
        Image frame = Find<Image>(player, "GallerySoftwareVideo");
        Rect available = default, cell = default, drawn = default;
        await SmokeDispatcher.SettleAsync();
        await Program.WaitUntilAsync(() =>
        {
            if (!frame.IsEffectivelyVisible || frame.Source is not { } source || player.SourceSize != size
                || frame.TransformToVisual(preview) is not { } frameTransform
                || player.SurfaceControl.TransformToVisual(preview) is not { } cellTransform) return false;
            available = new Rect(preview.Bounds.Size);
            cell = new Rect(player.SurfaceSize).TransformToAABB(cellTransform);
            var frameBounds = new Rect(frame.Bounds.Size);
            // Use the full scaled destination before the Image or an ancestor clips it.
            Vector scale = frame.Stretch.CalculateScaling(frame.Bounds.Size, source.Size, frame.StretchDirection);
            drawn = frameBounds.CenterRect(new Rect(source.Size * scale)).TransformToAABB(frameTransform);
            double fit = Math.Min(cell.Width / size.Width, cell.Height / size.Height);
            return frame.Stretch == Stretch.Uniform && drawn.Width > 0 && drawn.Height > 0
                && Contains(available, cell) && Contains(cell, drawn)
                && Math.Abs(drawn.Width - size.Width * fit) <= 2 && Math.Abs(drawn.Height - size.Height * fit) <= 2
                && Math.Abs(drawn.Center.X - cell.Center.X) <= 2 && Math.Abs(drawn.Center.Y - cell.Center.Y) <= 2;
        }, () => $"{context}: {size.Width}x{size.Height} expected, source={player.SourceSize}, preview={available}, surface={cell}, drawn={drawn}.");

        static bool Contains(Rect outer, Rect inner) => inner.Left >= outer.Left - 1 && inner.Top >= outer.Top - 1
            && inner.Right <= outer.Right + 1 && inner.Bottom <= outer.Bottom + 1;
    }

    private static async Task<GalleryVideoPlayer> FindPlayingVideoAsync(Control root, bool withAudio)
    {
        GalleryVideoPlayer? CurrentPlayer() => root.GetVisualDescendants().OfType<GalleryVideoPlayer>()
            .SingleOrDefault(player => player.IsEffectivelyVisible);

        await Program.WaitUntilAsync(() => CurrentPlayer() is not null, () => "No Booru player was visible.");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        GalleryVideoPlayer.PlaybackEvidence? evidence = null;
        try
        {
            while (true)
            {
                // A result-view change can retire the visible player while its replacement starts.
                if (CurrentPlayer() is { } player)
                {
                    evidence = await player.InspectPlaybackAsync(cancellationToken: deadline.Token);
                    if (evidence is { State: "Playing", SurfaceFrames: > 0, Disposed: false }
                        && (!withAudio || evidence.AudioTracks > 0) && ReferenceEquals(player, CurrentPlayer()))
                        return player;
                }
                await Task.Delay(50, deadline.Token);
            }
        }
        catch (OperationCanceledException error) when (deadline.IsCancellationRequested)
        {
            throw new InvalidOperationException($"No visible Booru player reached playback in {root.GetType().Name}. Last observation: {evidence}", error);
        }
    }

    private static HashSet<string> PlaybackFiles() =>
        Directory.EnumerateDirectories(Path.GetTempPath(), "meowchan-booru-*")
            .Concat(Directory.EnumerateFiles(Path.GetTempPath(), "meowchan-vlc-*"))
            .ToHashSet(StringComparer.Ordinal);
}
