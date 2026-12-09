using Avalonia.Controls;
using Avalonia.Input;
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
        using DanbooruStub stub = new();
        DanbooruStubPost video = stub.Add(new(1003, OriginalVideo: mp4, SampleVideo: mp4, VideoExtension: "mp4"));
        stub.Publish("cat", video.Id);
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
            GalleryVideoPlayer details = await FindPlayingVideoAsync(view.MediaSidebarForTests);
            var initial = await details.InspectPlaybackAsync();
            Require(initial.Muted && initial.LoopEnabled && initial.Volume == 47 && initial.AudioTracks > 0,
                "The Booru details player did not start muted, looping and with the configured volume.");

            Require(view.OpenGallery(video.PostId), "The video did not open on the Booru gallery stage.");
            GalleryVideoPlayer stage = await FindPlayingVideoAsync(view.Gallery);
            Require((await details.InspectPlaybackAsync()).Disposed, "The details decoder outlived its handoff to the stage.");
            Require(view.OpenResultViewer(video.PostId), "The video did not open in the Booru popout.");
            popup = window.OwnedWindows.OfType<BooruResultViewerWindow>().Single();
            GalleryVideoPlayer fullscreen = await FindPlayingVideoAsync(popup);
            Require((await stage.InspectPlaybackAsync()).Disposed, "The stage decoder outlived its handoff to the popout.");
            GalleryViewer picture = popup.GetVisualDescendants().OfType<GalleryViewer>().Single();
            string path = picture.CurrentEntry!.Asset.Path;
            Require(picture.Focus(), "The popout picture could not take keyboard focus.");
            Send(picture, Key.F11);
            await Program.WaitUntilAsync(() => popup.WindowState == WindowState.FullScreen);
            Require(Find<Control>(popup, "GalleryVideoSeek").IsEffectivelyVisible
                && Find<Button>(popup, "GalleryVideoMute").IsEffectivelyVisible
                && Find<Button>(popup, "GalleryVideoLoop").IsEffectivelyVisible, "The fullscreen transport is incomplete.");
            await fullscreen.ToggleMuteAsync();
            Require((await fullscreen.InspectPlaybackAsync()) is { Muted: false, Volume: 47 },
                "Unmuting did not restore the configured volume.");

            view.Model.Search.PreviewContent!.SetPreviewPrivacy(true);
            Require(!fullscreen.IsEffectivelyVisible, "A clear video surface remained visible after reblur.");
            await Program.WaitUntilAsync(() => !File.Exists(path), () => "The private playback file remained after reblur.");
            Require((await fullscreen.InspectPlaybackAsync()).Disposed, "The popout decoder survived reblur.");
            popup.Close();
            await popup.Cleanup;
            Require(PlaybackFiles().SetEquals(temporaryBefore), "The playback handoffs left temporary files behind.");
            Require(stub.OriginalRequests == 0 && stub.Violations.IsEmpty,
                "Playing video bypassed the expected sample transport.");
            Console.WriteLine("SMOKE BOORU VIDEO PASS: software frames, muted loop, fullscreen transport, reblur and file retirement. "
                + $"Video GETs {stub.Requests.Count(url => url.EndsWith(".mp4", StringComparison.Ordinal))}.");
        }
        finally
        {
            popup?.Close();
            window.Close();
            await view.DisposeAsync();
        }
    }

    private static async Task<GalleryVideoPlayer> FindPlayingVideoAsync(Control root)
    {
        GalleryVideoPlayer? found = null;
        await Program.WaitUntilAsync(() =>
        {
            found = root.GetVisualDescendants().OfType<GalleryVideoPlayer>().SingleOrDefault(player => player.IsEffectivelyVisible);
            return found is not null;
        }, () => "No Booru player was visible.");
        GalleryVideoPlayer video = found!;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        while (true)
        {
            GalleryVideoPlayer.PlaybackEvidence evidence = await video.InspectPlaybackAsync(cancellationToken: deadline.Token);
            if (evidence is { State: "Playing", SurfaceFrames: > 0, AudioTracks: > 0 }) return video;
            await Task.Delay(50, deadline.Token);
        }
    }

    private static HashSet<string> PlaybackFiles() =>
        Directory.EnumerateDirectories(Path.GetTempPath(), "meowchan-booru-*")
            .Concat(Directory.EnumerateFiles(Path.GetTempPath(), "meowchan-vlc-*"))
            .ToHashSet(StringComparer.Ordinal);
}
