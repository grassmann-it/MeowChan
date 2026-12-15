using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using SkiaSharp;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibVLCSharp.Shared;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopSmoke;

internal static class VideoGalleryChecks
{
    internal static readonly ResourceId Id = new("4chan", "g", "2000");
    internal static string? FixtureImageSha256 { get; private set; }
    internal static async Task SeedAsync(string profile, string fixture, bool includeSecondVideo = false)
    {
        string media = Path.Combine(profile, "Video media");
        Directory.CreateDirectory(media);
        byte[] video = await File.ReadAllBytesAsync(fixture);
        byte[] image = includeSecondVideo ? InteractionImage()
            : await File.ReadAllBytesAsync(Path.Combine(profile, "Reader media", "reader.png"));
        FixtureImageSha256 = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant();
        await File.WriteAllBytesAsync(Path.Combine(media, "clip.webm"), video);
        await File.WriteAllBytesAsync(Path.Combine(media, "image.png"), image);
        if (includeSecondVideo) await File.WriteAllBytesAsync(Path.Combine(media, "clip-b.webm"), video);
        // Fresh archive captures receive host revision keys. Seed exact current bindings
        // so the gallery keeps post order instead of sorting unassigned image before video.
        Dictionary<string, object> entries = new();
        Dictionary<string, object> assets = new();
        Dictionary<string, MediaAttachmentBinding> bindings = new();
        CapturedAttachment Entry(string postId, string id, string name, byte[] bytes)
        {
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string md5 = Convert.ToBase64String(MD5.HashData(bytes));
            MediaProviderMetadata provider = new(id, "original", "https://offline.invalid/" + name,
                name, bytes.Length, md5, sha256);
            MediaActualIntegrity actual = new(bytes.Length, md5, sha256);
            string revision = MediaRevisionKeys.CreateAttachmentKey(Id, postId, 0, provider);
            string assetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new[] { name, id, name, sha256 })))).ToLowerInvariant();
            object entry = new { MediaIdentifier = id, Variant = provider.Variant, SourceUrl = provider.Url,
                FileName = name, Length = bytes.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = name };
            entries[name] = entry;
            assets[assetId] = new { RequestedFileName = name, Entry = entry };
            bindings[revision] = new(new(Id, postId, 0, revision),
                MediaRevisionKeys.CreateAcquisitionKey(Id, provider), assetId, provider, actual,
                new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
            return new(0, id, provider.Variant, provider.Url, name,
                ExpectedSize: bytes.Length, ExpectedMd5: md5)
                { ExpectedSha256 = sha256, AttachmentRevisionKey = revision };
        }
        CapturedAttachment videoAttachment = Entry("2000", "video", "clip.webm", video);
        CapturedAttachment imageAttachment = Entry("2001", "image", "image.png", image);
        CapturedAttachment? secondVideo = includeSecondVideo ? Entry("2002", "video-b", "clip-b.webm", video) : null;
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings }));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        List<CapturedPost> posts = new() {
            new CapturedPost("2000", 0, PostFieldPresence.All, Html: "Saved WebM", Attachments: new[] { videoAttachment }),
            new CapturedPost("2001", 1, PostFieldPresence.All, Html: "Saved image", Attachments: new[] { imageAttachment }) };
        if (secondVideo != null) posts.Add(new CapturedPost("2002", 2, PostFieldPresence.All, Html: "Saved WebM B", Attachments: new[] { secondVideo }));
        await catalog.CaptureAsync(new CapturedThreadSnapshot(Id, "https://boards.4chan.org/g/thread/2000", "Video UX",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ArchivedThreadView thread = await reader.ReadThreadAsync(Id)
            ?? throw new InvalidOperationException("The video fixture archive was not captured.");
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(media);
        GalleryThreadResult selected = GallerySelection.Build(thread, new[] { manifest }, includeOtherMedia: true);
        Require(selected.Entries.Count == (includeSecondVideo ? 3 : 2) && selected.Entries[0].Kind == SavedMediaKind.Video
            && selected.Entries[0].Post?.PostId == "2000" && selected.Entries[1].Post?.PostId == "2001"
            && (!includeSecondVideo || selected.Entries[2].Kind == SavedMediaKind.Video && selected.Entries[2].Post?.PostId == "2002")
            && selected.Entries.All(entry => !entry.Unassigned && entry.AttachmentResolution?.Binding?.Acceptance.Kind == MediaAcceptanceKind.Strict),
            "The seeded video/image fixture must resolve exact strict bindings in captured post order.");
        Console.WriteLine($"SMOKE video fixture: {selected.Entries.Count} exact strict bindings in video/image{(includeSecondVideo ? "/video" : "")} post order.");
    }

    private static byte[] InteractionImage()
    {
        // Tiny synthetic PNG for the bounded normal-runner path; no 52-thread reader seed.
        using SKBitmap bitmap = new(256, 144);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.DarkSlateBlue);
        using SKPaint paint = new() { Color = SKColors.Gold };
        canvas.DrawRect(32, 24, 120, 80, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    internal static async Task RunAsync(MainWindow window)
    {
        await CheckSoftwareSurfaceAsync(window);
        await CheckDownloadsVideoTileAsync(window);
        await MediaPageChecks.RunPanelMixedFormatsAsync(window);
        await window.OpenGalleryAsync(Id);
        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        GalleryViewer viewer = (GalleryViewer)host.Content!;
        await Program.WaitUntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryVideoPlayPause" && button.IsEnabled));
        Slider seek = Control<Slider>(viewer, "GalleryVideoSeek");
        await Program.WaitUntilAsync(() => seek.Value > 10);
        Click(Control<Button>(viewer, "GalleryVideoPlayPause"));
        await Task.Delay(250);
        double paused = seek.Value;
        await Task.Delay(300);
        Require(Math.Abs(seek.Value - paused) < 20, "Video Pause did not stop its playback clock.");
        // Legacy programmatic mechanism check only. Native pointer/focus/key proof lives in
        // MediaInteractionChecks, opt-in through the existing normal runner.
        viewer.FocusGallerySurface();
        viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        await Program.WaitUntilAsync(() => viewer.CaptureState().PostId == "2001");
        viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
        await Program.WaitUntilAsync(() => viewer.CaptureState().PostId == "2000");
        await Program.WaitUntilAsync(() => Control<Slider>(viewer, "GalleryVideoSeek").IsEnabled);
        seek = Control<Slider>(viewer, "GalleryVideoSeek");
        // Return follows autoplay; restore explicit paused state for the original resume check.
        Click(Control<Button>(viewer, "GalleryVideoPlayPause"));
        await Task.Delay(300);
        seek.Value = 500;
        Click(Control<Button>(viewer, "GalleryVideoPlayPause"));
        await Task.Delay(300);
        if (Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
        {
            ProcessStartInfo info = new("import") { UseShellExecute = false };
            info.ArgumentList.Add("-window"); info.ArgumentList.Add(window.TryGetPlatformHandle()!.Handle.ToString());
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "smoke-gallery-native-video.png"));
            using Process capture = Process.Start(info)!;
            await capture.WaitForExitAsync();
            Require(capture.ExitCode == 0, "Private Xvfb video capture failed.");
        }
        // GA-01/GA-02: a mouse click on the transport, a toolbar toggle and the volume slider gives the keys back to the picture.
        await GalleryPointerFocusChecks.CheckVideoControlsAsync(window, viewer);
        Click(Control<Button>(viewer, "GalleryNext"));
        await Program.WaitUntilAsync(() => viewer.CaptureState().PostId == "2001" && Control<Button>(viewer, "GalleryActual").IsEnabled);
        Click(Control<Button>(viewer, "GalleryPrevious"));
        await Program.WaitUntilAsync(() => Control<Button>(viewer, "GalleryVideoPlayPause").IsEnabled);
        // Earlier galleries persist an open context; toggling blindly can close it while its controls remain.
        if (!viewer.CaptureState().ContextOpen) Click(Control<Button>(viewer, "GalleryToggleContext"));
        await Program.WaitUntilAsync(() => viewer.CaptureState().ContextOpen
            && viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryReadPost"
                && button.IsEffectivelyVisible && button.IsEffectivelyEnabled));
        Click(Control<Button>(viewer, "GalleryReadPost"));
        await Program.WaitUntilAsync(() => !host.IsVisible && window.FindControl<ContentControl>("ReaderHost")!.IsVisible);
        await window.GalleryCleanupTask;
        Click(window.ArchivePage.FindControl<Button>("ArchiveGalleryReturn")!);
        await Program.WaitUntilAsync(() => Control<Button>(viewer, "GalleryVideoPlayPause").IsEnabled);
        // Shutdown with a playing native video must await the verified stream and engine cleanup.
        Console.WriteLine("SMOKE production video (programmatic controls, NOT native-input acceptance): verified WebM clock, pause/play/seek, native frame capture, synthetic gallery media arrows, image switch and reader suspend/resume passed; leaving playback active for awaited shutdown.");
    }

    private static async Task CheckDownloadsVideoTileAsync(MainWindow window)
    {
        Click(window.FindControl<Button>("DownloadsNavigationButton")!);
        var thread = SnapshotFixtures.Thread(980002000, Id.Thread!, "Video UX", 2, 2, board: Id.Board);
        await using var rows = await SyntheticShellRows.CreateAsync(window, [thread]);
        var downloadList = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        await Program.WaitUntilAsync(() => downloadList.IsEffectivelyVisible);
        downloadList.SelectedItem = rows.Threads[0];
        var inspector = window.FindControl<Border>("WorkspaceInspector")!;
        if (!inspector.IsVisible) Click(window.FindControl<Button>("DetailsToggleButton")!);
        var previews = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        previews.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab");
        var grid = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
        var host = window.FindControl<ContentControl>("GalleryHost")!;
        await Program.WaitUntilAsync(() => grid.IsEffectivelyVisible && grid.Items.OfType<GalleryEntry>().Any(entry => entry.Kind == SavedMediaKind.Video));
        GalleryEntry selected = grid.Items.OfType<GalleryEntry>().First(entry => entry.Kind == SavedMediaKind.Video);
        int index = grid.Items.IndexOf(selected);

        // The second open uses the same verified file after the first playback has retired.
        foreach (bool twice in new[] { true, false })
        {
            grid.ScrollIntoView(index);
            await Program.WaitUntilAsync(() => grid.ContainerFromIndex(index) is ListBoxItem { IsEffectivelyVisible: true } tile
                && tile.GetVisualDescendants().OfType<VideoPlayMarkView>().Any(mark => mark.IsEffectivelyVisible));
            var origin = (ListBoxItem)grid.ContainerFromIndex(index)!;
            if (twice)
            {
                DownloadsInspectorChecks.Tap(origin, twice: true);
            }
            else
            {
                if (!Equals(grid.SelectedItem, selected)) DownloadsInspectorChecks.Tap(origin);
                Require(Equals(grid.SelectedItem, selected) && !host.IsVisible,
                    "Tapping the media tile did not select the video in place.");
                if (window.InspectorMediaStage?.IsEffectivelyVisible == true)
                {
                    // r87: the shared stage bar keeps ⤢ at its right edge at every width (it never steps back into "…").
                    var bar = window.GetVisualDescendants().OfType<MediaStageBar>().Single(stageBar => stageBar.Name == "InspectorStageBar");
                    await Program.WaitUntilAsync(() => bar.Bounds.Width > 0 && bar.Gallery is { Bounds.Width: > 0, IsEffectivelyVisible: true });
                    Button enlarge = bar.Gallery!;
                    Require(enlarge.Name == "InspectorStageGallery" && enlarge.IsHitTestVisible && enlarge.IsEffectivelyEnabled,
                        "The Downloads stage enlarge action is not reachable on the stage bar.");
                    Click(enlarge);
                }
                else
                {
                    origin.Focus();
                    origin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = origin });
                }
            }
            await Program.WaitUntilAsync(() => host.IsVisible && host.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == selected.EntryKey
                && viewer.GetVisualDescendants().OfType<GalleryVideoPlayer>().Any());
            var opened = (GalleryViewer)host.Content!;
            var player = opened.GetVisualDescendants().OfType<GalleryVideoPlayer>().Single();
            await WaitForPlayingFrameAsync(player);
            Require(ReferenceEquals(host.Content, opened) && opened.CurrentEntry?.EntryKey == selected.EntryKey,
                "The Downloads video did not start in its original gallery selection.");
            Require(!grid.GetVisualDescendants().OfType<GalleryVideoPlayer>().Any(),
                "A Downloads Media tile created an inline player while opening the gallery.");
            Click(Control<Button>(opened, "GalleryClose"));
            await window.GalleryCleanupTask;
            await Program.WaitUntilAsync(() => !host.IsVisible && grid.IsEffectivelyVisible);
        }

        Config config = window.SessionHost.Config;
        InspectorSplitMode originalSplit = config.InspectorSplitMode;
        try
        {
            config.InspectorSplitMode = InspectorSplitMode.Off;
            previews.SelectedItem = window.FindControl<TabItem>("InspectorPostTab");
            var posts = window.FindControl<InspectorRecentPostList>("InspectorRecentList")!;
            Button? Play() => posts.GetVisualDescendants().OfType<PostMediaView>()
                .Where(post => post.Current?.EntryKey == selected.EntryKey && post.IsEffectivelyVisible)
                .SelectMany(post => post.GetVisualDescendants().OfType<Button>())
                .FirstOrDefault(button => button.Name == "ReaderInlineVideoPlay" && button.IsEffectivelyVisible);
            await Program.WaitUntilAsync(() => Play() != null);
            Click(Play()!);
            GalleryVideoPlayer? InlinePlayer() => posts.GetVisualDescendants().OfType<GalleryVideoPlayer>()
                .FirstOrDefault(player => player.IsEffectivelyVisible);
            await Program.WaitUntilAsync(() => InlinePlayer() != null);
            GalleryVideoPlayer outgoing = InlinePlayer()!;
            await WaitForPlayingFrameAsync(outgoing);
            Button OpenGallery() => posts.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "ReaderInlineVideoOpen" && button.IsEffectivelyVisible);
            Click(OpenGallery());
            await Program.WaitUntilAsync(() => host.IsVisible && host.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == selected.EntryKey
                && viewer.GetVisualDescendants().OfType<GalleryVideoPlayer>().Any());
            var opened = (GalleryViewer)host.Content!;
            Require((await outgoing.InspectPlaybackAsync()).Disposed, "The post player still owned playback at gallery admission.");
            await WaitForPlayingFrameAsync(opened.GetVisualDescendants().OfType<GalleryVideoPlayer>().Single());
            Require(opened.CurrentEntry?.EntryKey == selected.EntryKey, "The handoff changed the starting video.");
            Click(Control<Button>(opened, "GalleryClose"));
            await window.GalleryCleanupTask;
        }
        finally { config.InspectorSplitMode = originalSplit; }

        Click(window.FindControl<Button>("ArchiveNavigationButton")!);
    }

    private static async Task WaitForPlayingFrameAsync(GalleryVideoPlayer player)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        while (true)
        {
            var playback = await player.InspectPlaybackAsync(cancellationToken: deadline.Token).WaitAsync(deadline.Token);
            if (playback.State == "Playing" && (OperatingSystem.IsWindows() ? playback.DisplayedFrames > 0 : playback.SurfaceFrames > 0))
                return;
            await Task.Delay(50, deadline.Token);
        }
    }

    private static async Task CheckSoftwareSurfaceAsync(Window owner)
    {
        if (OperatingSystem.IsWindows()) return;
        // Exercise the exact production software surface on Mac and Linux test hosts,
        // without changing the production platform selection or faking frame counts.
        string fixture = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_FIXTURE")!;
        Image image = new() { Stretch = Avalonia.Media.Stretch.Uniform };
        Window surfaceWindow = new() { Width = 400, Height = 260, Content = image, Title = "Software video surface proof" };
        string? snapshot = null;
        Exception? failureBeforeCleanup = null;
        List<Exception> cleanupFailures = [];
        try
        {
            surfaceWindow.Show(owner);
            NativeVideoRuntime.EnsureInitialized();
            using LibVLC engine = new("--no-audio", "--avcodec-hw=none", "--no-video-title-show");
            using Media media = new(engine, fixture, FromType.FromPath);
            MediaPlayer? player = null;
            SoftwareVideoSurface? surface = null;
            try
            {
                player = new MediaPlayer(engine);
                surface = new SoftwareVideoSurface(image, player);
                await ExerciseAsync(player, media, surface);
            }
            catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
            finally
            {
                // Native stop and release can block. Retire the player before the media and engine.
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                surface?.StopCapture();
                try { player?.Stop(); }
                catch (Exception exception) { cleanupFailures.Add(exception); }
                try
                {
                    player?.Dispose();
                    // A failed player release can leave callbacks live. The surface keeps itself rooted.
                    surface?.Dispose();
                }
                catch (Exception exception) { cleanupFailures.Add(exception); }
            }
        }
        catch (Exception cleanup) when (failureBeforeCleanup != null && !ReferenceEquals(cleanup, failureBeforeCleanup))
        {
            cleanupFailures.Add(cleanup);
            ExceptionDispatchInfo.Capture(failureBeforeCleanup).Throw();
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            try { await Dispatcher.UIThread.InvokeAsync(() => Program.WaitUntilAsync(() => image.Source == null)); }
            catch (Exception exception) { cleanupFailures.Add(exception); }
            try { await Dispatcher.UIThread.InvokeAsync(() => surfaceWindow.Close()); }
            catch (Exception exception) { cleanupFailures.Add(exception); }
            try { if (snapshot != null) File.Delete(snapshot); }
            catch (Exception exception) { cleanupFailures.Add(exception); }

            foreach (Exception exception in cleanupFailures)
                SmokeCleanup.Diagnose(() => Console.Error.WriteLine("SMOKE cleanup failed in VideoGalleryChecks: " + exception));
            if (failureBeforeCleanup == null && cleanupFailures.Count != 0)
                ExceptionDispatchInfo.Capture(cleanupFailures[0]).Throw();
        }

        async Task ExerciseAsync(MediaPlayer player, Media media, SoftwareVideoSurface surface)
        {
            // GalleryVideoPlayer owns this lifecycle in the app. This test drives the surface directly.
            surface.ResumeCapture();
            Require(player.Play(media), "Software video fixture was rejected.");
            await Program.WaitUntilAsync(() => surface.PresentedFrames >= 3 && surface.NonUniform && media.Statistics.DisplayedPictures >= 2);
            int first = surface.PresentedFrames;
            await Program.WaitUntilAsync(() => surface.PresentedFrames > first + 2);
            surface.PauseCapture();
            player.SetPause(true);
            await Program.WaitUntilAsync(() => player.State == VLCState.Paused);
            await Task.Delay(200);
            long paused = player.Time;
            int pausedFrames = surface.PresentedFrames;
            await Task.Delay(250);
            Require(Math.Abs(player.Time - paused) <= 100, "Software surface Pause did not hold its native clock.");
            Require(surface.PresentedFrames == pausedFrames, "The software surface presented another frame during stable pause.");
            snapshot = Path.Combine(Path.GetTempPath(), "meowchan-software-video-" + Guid.NewGuid().ToString("N") + ".png");
            Require(player.TakeSnapshot(0, snapshot, 0, 0), "Software surface rejected native snapshot.");
            await Program.WaitUntilAsync(() => File.Exists(snapshot) && new FileInfo(snapshot).Length > 0);
            first = surface.PresentedFrames;
            surface.ResumeCapture();
            player.SetPause(false);
            await Program.WaitUntilAsync(() => surface.PresentedFrames > first + 2);
            for (int restart = 0; restart < 6; restart++)
            {
                surface.StopCapture();
                await Task.Run(() => player.Stop());
                // R96 keeps the displayed bitmap when the native video format is torn down.
                // The surface's disposal below still checks that the bitmap is released.
                Require(image.Source != null, "The software surface lost its displayed frame during format teardown.");
                first = surface.PresentedFrames;
                surface.ResumeCapture();
                Require(player.Play(media), "Software surface restart was rejected.");
                await Program.WaitUntilAsync(() => surface.PresentedFrames > first + 2);
            }
            Console.WriteLine($"SMOKE production software surface: real frames={surface.PresentedFrames}, native displayed={media.Statistics.DisplayedPictures}, varied pixels, pause/resume and native snapshot passed.");
        }
    }

    private static T Control<T>(GalleryViewer viewer, string name) where T : Control => viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
