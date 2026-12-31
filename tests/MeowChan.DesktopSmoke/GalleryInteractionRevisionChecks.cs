using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Diagnostics;
using MeowChan.Gallery;

using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

// Latest accepted interaction contract (29 October), reached through the existing feature
// entry point. Fixture/configuration/focus setup is not evidence for user input: every
// action under test below uses MediaNativeInput and the real native decoder observer.
internal static partial class GalleryPlaybackFeatureChecks
{
    private static void RequireSingleOverlayChoice(GalleryViewer viewer)
    {
        ToggleButton[] choices = viewer.GetGalleryVisualDescendants().OfType<ToggleButton>()
            .Where(c => c.Name is "GalleryOverlayToggle" or "GalleryAutoHideToggle")
            .Where(c => c.IsEffectivelyVisible).ToArray();
        Require(choices.Length == 1 && choices[0].IsEffectivelyEnabled,
            "Gallery must expose one actionable paired overlay/auto-hide choice, not two independent toggles.");
    }

    private static Button EdgeIndicator(GalleryViewer viewer, string name)
    {
        Button indicator = Find<Button>(viewer, name);
        MediaInteractionSmokeHelpers.RequireBorderlessEdgeTarget(indicator);
        Require(Visible(indicator) && indicator.IsEffectivelyEnabled
            && indicator.Focusable && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(indicator)),
            "Collapsed edge has no available named keyboard target (artwork may be idle-hidden): " + name);
        Require(indicator.Bounds.Width >= 16 && indicator.Bounds.Height >= 16,
            "Edge indicator has no usable pointer/touch hit area: " + name);
        MediaInteractionSmokeHelpers.RequireEdgeTargetWithinViewer(indicator, viewer);
        return indicator;
    }

    private static async Task CheckFirstNavigationAsync(MainWindow owner, GalleryEntry first, GalleryEntry last)
    {
        // Deliberately pin the ordinary arrows in the in-session shortcut service, not the
        // user's saved profile. Custom-binding first-key coverage lives in MediaInteractionChecks.
        var bindings = owner.SessionHost.Config.ShortcutBindings;
        ShortcutService.Publish(bindings.Set("gallery.previous", [ShortcutGesture.Parse("Left")])
            .Set("gallery.next", [ShortcutGesture.Parse("Right")]));
        try
        {
            await using Fixture fixture = new(owner);
            await fixture.ReadyAsync();
            GalleryViewer viewer = fixture.Viewer;
            viewer.ConfigurePlayback(new(OverlayControls: true, AutoHideControls: true, OverlayPostContext: true));
            GalleryEntry[] entries = [first, last];
            int index = 0, moves = 0;
            Exception? failure = null;
            Task transition = Task.CompletedTask;
            async Task ShowNextAsync(int delta)
            {
                try
                {
                    index += delta;
                    Require(index is 0 or 1, "One native key requested a duplicate/out-of-range navigation.");
                    viewer.SetPosition($"{index + 1} / 2", index > 0, index < 1);
                    await fixture.ShowAsync(entries[index]);
                }
                catch (Exception error) { failure = error; }
            }
            viewer.MoveRequested += delta =>
            {
                moves++;
                if (!transition.IsCompleted) { failure = new InvalidOperationException("Native navigation overlapped the prior transition."); return; }
                transition = ShowNextAsync(delta);
            };
            viewer.SetPosition("1 / 2", false, true);
            await fixture.ShowAsync(first);
            using MediaNativeInput native = new(fixture.Window);
            Border controls = Find<Border>(viewer, "GalleryOverlayControls");
            async Task HiddenAsync()
            {
                // Establish a non-native-editing focus context before testing a hidden key.
                viewer.FocusGallerySurface();
                await native.MoveAsync(viewer, new Point(viewer.Bounds.Width * .4, viewer.Bounds.Height * .3));
                await UntilAsync(() => !Visible(controls) && !viewer.CaptureState().ContextOpen,
                    "First-key precondition: controls/post never collapsed after leaving their panels.");
                // Idle handles keep their keyboard target and geometry. Motion over the edge reveals the panel.
                Button bottomHint = EdgeIndicator(viewer, "GalleryControlsEdgeIndicator");
                Button rightHint = EdgeIndicator(viewer, "GalleryPostEdgeIndicator");
                await UntilAsync(() => MediaInteractionSmokeHelpers.IsNativeGeometryReady(bottomHint)
                    && MediaInteractionSmokeHelpers.IsNativeGeometryReady(rightHint),
                    "Hidden gallery edge handles never became current native geometry targets.");
                MediaInteractionSmokeHelpers.RequireEdgeTargetWithinViewer(bottomHint, viewer);
                MediaInteractionSmokeHelpers.RequireEdgeTargetWithinViewer(rightHint, viewer);
            }
            async Task FirstKeyAsync(bool next, string scenario)
            {
                int before = moves;
                GalleryEntry expected = entries[next ? 1 : 0];
                await native.KeyAsync(next ? MediaNativeInput.Right : MediaNativeInput.Left); // exactly ONE press
                await UntilAsync(() => failure != null || moves == before + 1 && transition.IsCompleted
                    && viewer.CaptureState().Key == expected.Key, scenario + ": first arrow was swallowed as reveal-only.");
                Require(failure == null, scenario + ": " + failure);
                await HoldAsync(TimeSpan.FromMilliseconds(350), () => Require(moves == before + 1
                    && viewer.CaptureState().Key == expected.Key, scenario + ": one arrow navigated more than once."));
            }
            await HiddenAsync();
            await FirstKeyAsync(true, "hidden Right");
            await HiddenAsync();
            await FirstKeyAsync(false, "hidden Left");
            await HiddenAsync();
            await LayoutAsync(fixture.Window);
            await native.MoveAsync(EdgeIndicator(viewer, "GalleryControlsEdgeIndicator"), requireHitTest: false);
            await UntilAsync(() => Visible(controls), "Bottom indicator hover did not reveal controls.");
            await FirstKeyAsync(true, "after bottom-indicator hover");
            await HiddenAsync();
            Require(EdgeIndicator(viewer, "GalleryControlsEdgeIndicator").Focus(NavigationMethod.Tab), "Could not reveal the edge handle for a native click.");
            await native.ClickButtonAsync(await NativeTargetAsync<Button>(viewer, "GalleryControlsEdgeIndicator"));
            await UntilAsync(() => Visible(controls), "Bottom indicator click did not reveal controls.");
            await FirstKeyAsync(false, "after bottom-indicator click");
            await HiddenAsync();
            Button bottom = EdgeIndicator(viewer, "GalleryControlsEdgeIndicator");
            Require(bottom.Focus(NavigationMethod.Tab), "Bottom indicator cannot acquire keyboard focus.");
            await FirstKeyAsync(true, "focused bottom indicator");
            await HiddenAsync();
            Button right = EdgeIndicator(viewer, "GalleryPostEdgeIndicator");
            Require(right.Focus(NavigationMethod.Tab), "Post indicator cannot acquire keyboard focus.");
            await native.KeyAsync(MediaNativeInput.Space);
            await UntilAsync(() => viewer.CaptureState().ContextOpen, "Keyboard activation of the post indicator did not open context.");
            await FirstKeyAsync(false, "after keyboard post-indicator activation");
            await HiddenAsync();
            await native.MoveAsync(EdgeIndicator(viewer, "GalleryPostEdgeIndicator"), requireHitTest: false);
            await UntilAsync(() => viewer.CaptureState().ContextOpen, "Post indicator hover did not reveal context.");
            await FirstKeyAsync(true, "after post-indicator hover");
            await HiddenAsync();
            // Approaching the right edge opens the post panel before a mouse
            // press can reach the handle. Dismiss it while the pointer is still
            // at the edge, where the explicit dismissal suppresses hover reopen.
            await native.MoveAsync(EdgeIndicator(viewer, "GalleryPostEdgeIndicator"), requireHitTest: false);
            await UntilAsync(() => viewer.CaptureState().ContextOpen, "Post indicator did not reveal context before dismissal.");
            Require(viewer.TryDismissOverlay(), "The hovered post panel could not be dismissed at the edge.");
            await LayoutAsync(fixture.Window);
            Require(EdgeIndicator(viewer, "GalleryPostEdgeIndicator").Focus(NavigationMethod.Tab), "Could not reveal the edge handle for a native click.");
            await native.ClickButtonAsync(await NativeTargetAsync<Button>(viewer, "GalleryPostEdgeIndicator"));
            await UntilAsync(() => viewer.CaptureState().ContextOpen, "Post indicator click did not reveal context.");
            // The click focuses the Post segment. Right belongs to the Tags
            // segment there, while Left still requests the previous medium.
            await FirstKeyAsync(false, "after post-indicator click");
            Program.CaptureWindow(fixture.Window, "smoke-gallery-first-key-indicators.png");
            Console.WriteLine("SMOKE latest first-key PASS: hidden Right/Left and indicator hover/click/keyboard-focus, exactly one move per native press; " + native.Backend);
        }
        finally { ShortcutService.Publish(bindings); }
    }

    private static async Task CheckSavedSlideshowAutoplayAsync(MainWindow owner, GalleryEntry clip, GalleryEntry image)
    {
        await CheckSelectionAsync(manualSelection: false);
        await CheckSelectionAsync(manualSelection: true);

        async Task CheckSelectionAsync(bool manualSelection)
        {
            await using Fixture fixture = new(owner);
            await fixture.ReadyAsync();
            GalleryViewer viewer = fixture.Viewer;
            viewer.Configure(contextOpen: false, showShortcutHelp: true, videoAutoplay: true, videoStartMuted: true, videoVolume: 0);
            viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
            int moves = 0;
            viewer.MoveRequested += _ => moves++;
            if (manualSelection) await fixture.ShowAsync(image);
            viewer.SetPosition("1 / 2", false, true);
            await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
            GalleryVideoPlayer player = Player(viewer);
            await UntilAsync(async () => HasRealFrames(await player.InspectPlaybackAsync()),
                "VideoAutoplay=true did not play the first/manually selected video in remembered Slideshow mode.");
            await ObservePlayingAsync(player, "remembered slideshow autoplay");
            Require(!Running(viewer) && moves == 0, "Video autoplay silently started slideshow automatic advancement.");
            using MediaNativeInput native = new(fixture.Window);
            await NativeSeekAsync(native, viewer, .90, drag: false);
            await UntilAsync(async () => (await player.InspectPlaybackAsync()).State == "Ended",
                "Autoplay fixture did not reach its real terminal video end.");
            await HoldAsync(ImageObservation, () => Require(!Running(viewer) && moves == 0
                && viewer.CaptureState().Key == clip.Key,
                "Remembered Slideshow automatically navigated at video end without explicit Start."));
            Console.WriteLine($"SMOKE latest autoplay PASS: manualSelection={manualSelection}, native Playing then Ended, no automatic next.");
        }
    }

    private static async Task CheckNativePlaybackIntentAsync(MainWindow owner, string directory, string suppliedVideo, GalleryEntry image)
    {
        string audio = FindSyntheticAudioFixture(suppliedVideo);
        byte[] bytes = await File.ReadAllBytesAsync(audio);
        Require(Convert.ToHexString(SHA256.HashData(bytes)).Equals(
            "a88f7ec3fa76c11c38719662ba41d5538a5775cc58afce5bf32e14e0cd5d1ad8", StringComparison.OrdinalIgnoreCase),
            "Native intent acceptance requires the pinned release102 synthetic VP8+Vorbis fixture.");
        GalleryEntry clip = await AssetAsync(directory, "native-intent-audio", "synthetic-audio.webm", bytes);
        await CheckPlayingSeekAsync(owner, clip, image);
        await CheckPausedSeekAsync(owner, clip);
        await CheckTransportPanelIntentAsync(owner, clip);
        Console.WriteLine("SMOKE latest native playback intent: synthetic VP8/Vorbis only; native clock/audio-track/volume state, NOT physical speaker/audio output proof.");
    }

    private static async Task CheckPlayingSeekAsync(MainWindow owner, GalleryEntry clip, GalleryEntry image)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1)); // normal autoplay remains OFF
        viewer.SetPosition("1 / 2", false, true);
        await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
        using MediaNativeInput native = new(fixture.Window);
        int moves = 0;
        Task transition = Task.CompletedTask;
        Exception? failure = null;
        async Task NextAsync(int delta)
        {
            try
            {
                Require(delta == 1 && moves == 1, "Seek produced duplicate/backward slideshow navigation.");
                viewer.SetPosition("2 / 2", true, false);
                await fixture.ShowAsync(image);
            }
            catch (Exception error) { failure = error; }
        }
        viewer.MoveRequested += delta => { moves++; transition = NextAsync(delta); };
        await ClickRevealedPlaybackButtonAsync(native, viewer, "GallerySlideshowToggle");
        GalleryVideoPlayer player = Player(viewer);
        await UntilAsync(async () => HasRealFrames(await player.InspectPlaybackAsync()) && Running(viewer),
            "Explicit slideshow Start did not play the native clip with ordinary autoplay OFF.");
        Grid overlayContent = ErrorField<Grid>(viewer, "_nativeVideoOverlay");
        Window? nativeOverlay = ErrorField<bool>(viewer, "_nativeOverlayActive")
            ? TopLevel.GetTopLevel(overlayContent) as Window : null;
        Require(!ErrorField<bool>(viewer, "_nativeOverlayActive") || nativeOverlay is { IsVisible: true },
            "The active native video presentation has no visible overlay window to retire.");
        await NativeSeekAsync(native, viewer, .20, drag: false);
        await ObservePlayingAsync(player, "playing track seek");
        await NativeSeekAsync(native, viewer, .45, drag: true);
        await ObservePlayingAsync(player, "playing thumb drag");
        await UntilAsync(() => Running(viewer), "Seeking permanently stopped automatic slideshow advancement.");
        Require(moves == 0 && viewer.CaptureState().Key == clip.Key, "Seek navigated before the actual video end.");
        await NativeSeekAsync(native, viewer, .90, drag: false);
        await UntilAsync(() => failure != null || moves == 1 && transition.IsCompleted,
            "After native seeking, actual video end no longer advanced the running slideshow.");
        Require(failure == null && viewer.CaptureState().Key == image.Key, "Post-seek successor failed: " + failure);
        TracePostSeekImageState(fixture.Window, viewer, nativeOverlay);
        Require(nativeOverlay?.IsVisible != true,
            "Retired native video overlay stayed visible above the image and can block slideshow interaction.");
        Require(nativeOverlay == null || !ReferenceEquals(TopLevel.GetTopLevel(overlayContent), nativeOverlay),
            "Retired native video overlay still hosts the gallery controls.");
        long? lastStateLog = null;
        await UntilAsync(() =>
        {
            if (!Running(viewer)) return true;
            if (lastStateLog == null || System.Diagnostics.Stopwatch.GetElapsedTime(lastStateLog.Value).TotalSeconds >= 1)
            {
                lastStateLog = System.Diagnostics.Stopwatch.GetTimestamp();
                TracePostSeekImageState(fixture.Window, viewer, nativeOverlay);
            }
            return false;
        }, "Post-seek terminal image did not stop the sequence.");
        await HoldAsync(ImageObservation, () => Require(moves == 1 && !Running(viewer),
            "A stale seek/end callback restarted or duplicated terminal navigation."));
        Image successor = Find<Image>(viewer, "GalleryImage");
        Require(successor.Source != null && ReferenceEquals(TopLevel.GetTopLevel(successor), fixture.Window),
            "The successor image was not presented in the gallery window.");
        bool reachedImage = false;
        void ImageMoved(object? sender, PointerEventArgs args) => reachedImage = true;
        successor.AddHandler(InputElement.PointerMovedEvent, ImageMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        try
        {
            await native.MoveAsync(successor);
            await UntilAsync(() => reachedImage, "Native pointer motion did not reach the image beneath the retired overlay.");
        }
        finally { successor.RemoveHandler(InputElement.PointerMovedEvent, ImageMoved); }
    }

    private static void TracePostSeekImageState(Window host, GalleryViewer viewer, Window? retiredOverlay)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object? Property(string name) => typeof(GalleryViewer).GetProperty(name, flags)?.GetValue(viewer);
        Console.WriteLine("SMOKE post-seek image state: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            hostActive = host.IsActive, host.IsVisible, host.IsEnabled,
            viewerVisible = viewer.IsEffectivelyVisible, viewerEnabled = viewer.IsEffectivelyEnabled,
            running = Running(viewer), status = Property("CurrentSlideshowStatus")?.ToString(),
            canRun = Property("CanRunSlideshow"), popup = Property("HasGalleryPopup"), dialog = Property("HasGalleryDialog"),
            nativeActive = ErrorField<bool>(viewer, "_nativeOverlayActive"),
            retiredOverlayVisible = retiredOverlay?.IsVisible, retiredOverlayActive = retiredOverlay?.IsActive,
            retiredOverlayHandle = retiredOverlay?.TryGetPlatformHandle()?.Handle.ToString("x"),
            available = ErrorField<bool>(viewer, "_interactionAvailable"),
            context = ErrorField<bool>(viewer, "_contextOpen"), help = ErrorField<bool>(viewer, "_helpOpen"),
            navigation = ErrorField<bool>(viewer, "_navigationPending"), suspended = ErrorField<bool>(viewer, "_videoSuspended"),
            failed = ErrorField<bool>(viewer, "_mediaFailed"),
            request = ErrorField<int>(viewer, "_request"), imageReady = ErrorField<int>(viewer, "_imageReadyRequest"),
            timer = ErrorField<Avalonia.Threading.DispatcherTimer>(viewer, "_interactionTimer").IsEnabled,
            owned = host.OwnedWindows.Select(window => new
            { galleryOverlay = viewer.OwnsOverlayWindow(window), window.IsVisible, window.IsActive }).ToArray()
        }));
    }

    private static async Task CheckPausedSeekAsync(MainWindow owner, GalleryEntry clip)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.Configure(contextOpen: false, showShortcutHelp: true, videoAutoplay: true, videoStartMuted: true, videoVolume: 40);
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
        GalleryVideoPlayer player = Player(viewer);
        await UntilAsync(async () => HasRealFrames(await player.InspectPlaybackAsync()), "Paused-seek fixture did not play first.");
        using MediaNativeInput native = new(fixture.Window);
        await ClickRevealedPlaybackButtonAsync(native, viewer, "GalleryVideoPlayPause");
        await UntilAsync(async () => (await player.InspectPlaybackAsync()).State == "Paused", "Explicit native Pause did not pause.");
        await NativeSeekAsync(native, viewer, .25, drag: false);
        await ObservePausedAsync(player, "paused track seek");
        await NativeSeekAsync(native, viewer, .45, drag: true);
        await ObservePausedAsync(player, "paused thumb drag");
        double before = Find<Slider>(viewer, "GalleryVideoSeek").Value;
        int moves = 0;
        viewer.SetPosition("1 / 2", false, true);
        viewer.MoveRequested += delta => { Require(delta == 1, "Paused timeline routed the wrong direction."); moves++; };
        await native.KeyAsync(MediaNativeInput.Right);
        Require(moves == 1, "First Right after paused timeline drag did not request exactly one media move.");
        Require(Math.Abs(Find<Slider>(viewer, "GalleryVideoSeek").Value - before) < 1,
            "Media navigation also performed a forbidden keyboard seek.");
        await ObservePausedAsync(player, "paused media navigation request");
        Require(!Running(viewer) && viewer.CaptureState().Key == clip.Key, "Paused navigation request resumed automatic advancement.");
    }

    private static async Task CheckTransportPanelIntentAsync(MainWindow owner, GalleryEntry clip)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.Configure(contextOpen: false, showShortcutHelp: true, videoAutoplay: false, videoStartMuted: true, videoVolume: 40);
        var prefs = new GalleryPlaybackPreferences(GalleryPlaybackMode.Slideshow, 1,
            OverlayControls: true, AutoHideControls: true, OverlayPostContext: true);
        viewer.ConfigurePlayback(prefs);
        await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
        using MediaNativeInput native = new(fixture.Window);
        await ClickRevealedPlaybackButtonAsync(native, viewer, "GallerySlideshowToggle");
        GalleryVideoPlayer player = Player(viewer);
        await UntilAsync(async () => HasRealFrames(await player.InspectPlaybackAsync()) && Running(viewer), "Transport fixture did not start.");
        async Task<MenuItem> OpenRepeatAsync(bool enabled)
        {
            await native.ClickAsync(() => NativeTargetAsync<Button>(viewer, "GalleryVideoMenu"));
            MenuItem? repeat = null;
            await UntilAsync(() =>
            {
                if (!player.PlayerMenu.IsOpen) return false;
                repeat = player.PlayerMenu.Items.OfType<MenuItem>()
                    .SingleOrDefault(item => CommandBindings.ActionId(item) == "video.loop");
                return repeat != null && (enabled ? MediaInteractionSmokeHelpers.IsPointerTargetReady(repeat)
                    : MediaInteractionSmokeHelpers.IsNativeGeometryReady(repeat, requireEnabled: false));
            }, "Repeat did not appear in the video menu.");
            Require(repeat!.IsEffectivelyEnabled == enabled && repeat.ToggleType == MenuItemToggleType.CheckBox
                && repeat.IsChecked == player.LoopEnabled, "Repeat does not reflect ownership and the live player state.");
            return repeat;
        }
        var evidence = await player.InspectPlaybackAsync();
        int contextWrites = 0;
        viewer.ContextOpenChanged += _ => contextWrites++;
        Slider volume = Find<Slider>(viewer, "GalleryVideoVolume");
        if (Environment.GetEnvironmentVariable("MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO") == "1")
            await UntilAsync(async () =>
            {
                evidence = await player.InspectPlaybackAsync();
                return evidence.AudioAvailable && evidence.AudioTracks > 0 && evidence.PlayedAudioBuffers > 0
                    && volume.IsEffectivelyEnabled;
            }, "The real audio fixture did not report rendered audio buffers and enable volume.");
        bool nativeUnavailable = !evidence.AudioAvailable;
        bool ProvesNativeUnavailable(GalleryVideoPlayer.PlaybackEvidence sample) =>
            sample.HasPlayback && !sample.AudioAvailable && sample.AudioTracks > 0
            && (sample.Volume < 0 || (sample.DecodedAudio > 0 && sample.PlayedAudioBuffers == 0));
        if (nativeUnavailable)
            Require(ProvesNativeUnavailable(evidence), "Unavailable audio lacks native no-output evidence.");
        else
        {
            Require(evidence.AudioAvailable && evidence.AudioTracks > 0, "Synthetic audio track is unavailable; volume acceptance cannot silently skip.");
            await UntilAsync(() => volume.IsEffectivelyEnabled, "Real audio fixture did not enable volume.");
        }
        // A no-output fixture disables the volume slider. Its hover is still a real
        // pointer motion, but the disabled popup child is not an actionable native
        // hit target; keep strict admission for the enabled/audio-positive branch.
        await native.MoveAsync(volume, requireEnabled: !nativeUnavailable, requireHitTest: !nativeUnavailable);
        await ObservePlayingAsync(player, "volume hover");
        Require(Running(viewer) && !viewer.CaptureState().ContextOpen, "Volume hover opened post/paused slideshow.");
        if (nativeUnavailable)
        {
            var before = await player.InspectPlaybackAsync();
            var selection = viewer.CaptureState();
            bool running = Running(viewer);
            int writes = contextWrites;
            ToggleButton mute = Find<ToggleButton>(viewer, "GalleryVideoMute");
            Require(ProvesNativeUnavailable(before) && before.State == "Playing"
                && !volume.IsEffectivelyEnabled && !mute.IsEffectivelyEnabled && !player.CanAdjustVolume,
                "Native no-output volume check requires disabled controls and actual unavailable evidence.");
            // The disabled popup slider is a geometry-only invariance probe. Resolve
            // its current presentation and track point together, but do not require
            // disabled-control hit-test ownership; enabled edits remain strict below.
            await native.MoveAsync(
                () => Task.FromResult(volume),
                current => Task.FromResult((Point?)SliderPoint(current, .65)),
                requireEnabled: false, requireHitTest: false);
            await native.ButtonAsync(true);
            await native.ButtonAsync(false);
            await ObservePlayingAsync(player, "disabled volume click");
            var after = await player.InspectPlaybackAsync();
            Require(ProvesNativeUnavailable(after) && after.Volume == before.Volume && after.Muted == before.Muted
                && after.State == before.State && viewer.CaptureState().PostId == selection.PostId
                    && viewer.CaptureState().Key == selection.Key && viewer.CaptureState().AttachmentPosition == selection.AttachmentPosition
                && viewer.CaptureState().ContextOpen == selection.ContextOpen && Running(viewer) == running
                && contextWrites == writes && !volume.IsEffectivelyEnabled && !mute.IsEffectivelyEnabled && !player.CanAdjustVolume,
                "Disabled volume pointer changed native volume/mute/state, selection, slideshow or context.");
            Console.WriteLine("SMOKE coverage-limit transport volume: native output unavailable; volume editing/focus NOT exercised; physical disabled-pointer invariance verified. Evidence: "
                + System.Text.Json.JsonSerializer.Serialize(new { before, after }));
        }
        else
        {
            await NativeSliderClickAsync(native, viewer, "GalleryVideoVolume", .65);
            await UntilAsync(async () => (await player.InspectPlaybackAsync()).Volume >= 55, "Native volume click did not change decoder volume.");
        }
        await ObservePlayingAsync(player, "volume click");
        Require(Running(viewer) && !viewer.CaptureState().ContextOpen, "Volume click opened right post or stopped advancement.");
        if (!nativeUnavailable)
            Console.WriteLine("SMOKE functional-audio-positive transport volume: " + System.Text.Json.JsonSerializer.Serialize(new
            { before = evidence, after = await player.InspectPlaybackAsync() }));
        Border transport = Find<Border>(viewer, "GalleryVideoTransport");
        // Reproduce the actual overlapping right-strip/bottom-panel geometry, not only
        // the center of a slider which may sit outside the right-edge hotspot.
        await native.MoveAsync(transport, new Point(transport.Bounds.Width - 2, transport.Bounds.Height / 2));
        await ObservePlayingAsync(player, "bottom transport at right hotspot");
        Require(Running(viewer) && !viewer.CaptureState().ContextOpen, "Right hotspot over visible bottom transport stole precedence and opened post.");
        // Repeat is a checkable item in the player menu. During a slideshow
        // move over the disabled row through its enabled popup parent.
        await RewindForMenuAsync(player);
        MenuItem owned = await OpenRepeatAsync(enabled: false);
        // A disabled item does not accept pointer hits. A transparent items
        // panel passes them to the popup border. Require the actual hit at the
        // item's center to be on its own ancestor chain in this popup.
        Point center = new(owned.Bounds.Width / 2, owned.Bounds.Height / 2);
        TopLevel root = TopLevel.GetTopLevel(owned)!;
        Point pointer = root.PointToClient(owned.PointToScreen(center));
        if (root.InputHitTest(pointer) is not Control menu || menu is TopLevel || !menu.IsEffectivelyEnabled
            || !menu.IsVisualAncestorOf(owned))
            throw new InvalidOperationException("The center of Repeat is not over its own menu.");
        Point hover = owned.TranslatePoint(center, menu)
            ?? throw new InvalidOperationException("Repeat has no current menu coordinates.");
        await native.MoveAsync(menu, hover);
        await ObservePlayingAsync(player, "loop hover");
        Require(player.PlayerMenu.IsOpen && !owned.IsEffectivelyEnabled && Running(viewer) && !viewer.CaptureState().ContextOpen,
            "Hovering the disabled Repeat item opened the post, stopped progression or changed repeat ownership.");
        await native.KeyAsync(MediaNativeInput.Escape);
        await UntilAsync(() => !player.PlayerMenu.IsOpen, "Escape did not close the player menu.");
        viewer.ConfigurePlayback(prefs with { Mode = GalleryPlaybackMode.Manual });
        await UntilAsync(() => !Running(viewer), "Manual mode did not stop automatic advancement.");
        await ObservePlayingAsync(player, "manual repeat ownership");
        MenuItem loop = await OpenRepeatAsync(enabled: true);
        Require(!loop.IsChecked, "Manual playback unexpectedly started with Repeat on.");
        await native.ClickAsync(loop);
        await UntilAsync(() => !player.PlayerMenu.IsOpen && player.LoopEnabled, "Repeat did not enable the player loop.");
        await ObservePlayingAsync(player, "loop click");
        Require(!viewer.CaptureState().ContextOpen && contextWrites == 0, "Loop click opened post.");
        Require(!Running(viewer), "Explicit Repeat unexpectedly restarted slideshow automation.");
        loop = await OpenRepeatAsync(enabled: true);
        Require(loop.IsChecked, "Reopening the player menu lost the checked Repeat state.");
        await native.ClickAsync(loop);
        await UntilAsync(() => !player.PlayerMenu.IsOpen && !player.LoopEnabled, "Repeat did not turn off.");
        await RewindForMenuAsync(player);
        // Configuring mode is setup, not Start. Menu/panel interactions below must not
        // stop the native video even when they pause automatic advancement.
        viewer.ConfigurePlayback(prefs);
        Button restart = Find<Button>(viewer, "GallerySlideshowToggle");
        int restartClicks = 0;
        restart.Click += (_, _) => restartClicks++;
        // ConfigurePlayback changes toolbar labels/layout. A host layout pass alone
        // does not prove that the presenter has published its current hit geometry.
        await LayoutAsync(fixture.Window);
        // Configuration is fixture setup. Await an actual current-root hit target,
        // not merely arranged bounds while the presenter still hits its old parent.
        // The action remains one native click and exactly one Click event.
        await UntilAsync(() => MediaInteractionSmokeHelpers.IsPointerTargetReady(restart),
            "Slideshow restart setup never became a real current-root pointer target.");
        using var restartTrace = new ModeMenuInputTrace(fixture.Window, viewer, restart);
        restartTrace.Record("before-restart");
        await native.ClickAsync(restart);
        restartTrace.Record("after-restart");
        Require(restartClicks == 1, "Native slideshow restart click was lost or delivered twice; observed clicks=" + restartClicks);
        await UntilAsync(() => Running(viewer), "Could not restart automation before panel/menu intent checks.");
        await native.ClickAsync(Find<Button>(viewer, "GalleryToggleContext"));
        await UntilAsync(() => viewer.CaptureState().ContextOpen, "Explicit post panel did not open.");
        await ObservePlayingAsync(player, "reading explicit post panel");
        Require(!Running(viewer), "Reading post context did not pause automatic advancement.");
        await native.ClickAsync(Find<Button>(viewer, "GalleryToggleContext"));
        await ObservePlayingAsync(player, "closing explicit post panel");
        Require(!Running(viewer), "Closing post context silently resumed automatic advancement.");
        await native.ClickAsync(Find<Button>(viewer, "GallerySlideshowToggle"));
        await UntilAsync(() => Running(viewer), "Could not restart automation before menu intent check.");
        // Keep the short synthetic audio fixture away from its natural terminal
        // boundary while exercising the menu. Slower native runners can consume most
        // of its twelve seconds during the preceding transport assertions; rewinding
        // is deterministic setup, not a relaxation of the menu contract.
        await RewindForMenuAsync(player);
        // A running slideshow exposes the split-button menu on the bar. Its
        // live View flyout must keep the player and the native pointer route.
        Button mode = await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer,
            () => MediaInteractionSmokeHelpers.GalleryControl<Button>(viewer, "GallerySlideshowMenu"),
            "The slideshow split menu did not become a current native target.");
        using var menuTrace = new ModeMenuInputTrace(fixture.Window, viewer, mode);
        menuTrace.Record("before-click");
        await native.ClickButtonAsync(mode);
        menuTrace.Record("after-click");
        await UntilAsync(() => viewer.IsSlideshowMenuOpen && MediaInteractionSmokeHelpers.PlaybackChoicesVisible(viewer)
            && MediaInteractionSmokeHelpers.PlaybackChoice(viewer, GalleryPlaybackMode.Slideshow)?.IsChecked == true,
            "The native slideshow menu did not show the current playback mode.");
        Require(menuTrace.ModePressed && menuTrace.ModeReleased && !menuTrace.ViewportCaptured,
            "Native mode click did not retain its press/release route independently of image panning.");
        await ObservePlayingAsync(player, "open playback menu");
        await native.KeyAsync(MediaNativeInput.Escape);
        await UntilAsync(() => !viewer.IsLayoutMenuOpen, "Native Escape did not close the slideshow menu.");
        await ObservePlayingAsync(player, "closed playback menu");
        Require(contextWrites == 2, "Transient bottom-panel hover persisted post-context choices.");
        Console.WriteLine("SMOKE gallery playback menu PASS: native clock advanced with the menu open and after Escape.");
    }

    private static async Task<T> NativeTargetAsync<T>(GalleryViewer viewer, string name) where T : Control
    {
        // Resolve the retained control on every dispatcher turn. A native gallery
        // transport can be between roots while the same named visual is being moved;
        // a settled hit-test probe must never keep a retired instance.
        T? target = null;
        await UntilAsync(() =>
        {
            try
            {
                T[] matches = viewer.GetGalleryVisualDescendants().OfType<T>()
                    .Where(control => control.Name == name).ToArray();
                if (matches.Length != 1) { target = null; return false; }
                target = matches[0];
                return MediaInteractionSmokeHelpers.IsPointerTargetReady(target);
            }
            catch (InvalidOperationException)
            {
                target = null;
                return false;
            }
        }, $"The {name} control did not settle as a native hit target.");
        return target!;
    }

    private static GalleryVideoPlayer Player(GalleryViewer viewer) => viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
    private static bool HasRealFrames(GalleryVideoPlayer.PlaybackEvidence evidence) =>
        GalleryRewindClockProbe.HasRealFrames(evidence, OperatingSystem.IsWindows());

    private static async Task RewindForMenuAsync(GalleryVideoPlayer player)
    {
        long generation = player.InspectPlaybackLifecycle().Generation;
        var before = await player.InspectPlaybackAsync().WaitAsync(Deadline);
        Require(before.State == "Playing" && before.Time >= 0, "Menu intent setup requires a running native clock before rewind.");
        Require(player.InspectPlaybackLifecycle().PlaybackGeneration == generation,
            "Menu intent setup changed media before rewind.");
        using var trace = PerformanceDiagnostics.BeginRun("gallery-menu-rewind", "assembly-mvid:" + typeof(Program).Module.ModuleVersionId,
            "playback-vp8-audio.webm");
        long fromMs = player.PositionMs;
        try
        {
            const int deltaMs = -8000;
            Require(player.SeekRelative(TimeSpan.FromMilliseconds(deltaMs)), "Menu intent setup could not rewind the seekable video.");
            long targetMs = player.PositionMs;
            Console.WriteLine($"SMOKE gallery rewind request: generation={generation} deltaMs={deltaMs} timelineBeforeMs={fromMs} targetMs={targetMs} nativeBeforeMs={before.Time}");
            GalleryRewindClockProbe probe = new(generation, before.Time, targetMs);
            GalleryRewindClockResult result = GalleryRewindClockResult.WaitingForRewind;
            // Same bound and cadence as ObservePlayingAsync, including its final readback.
            for (int i = 0; i <= 16; i++)
            {
                if (i is > 0 and <= 15) await Task.Delay(100);
                var sample = await player.InspectPlaybackAsync().WaitAsync(Deadline);
                var lifecycle = player.InspectPlaybackLifecycle();
                result = probe.Observe(lifecycle.PlaybackGeneration, sample.State, sample.Time);
                Console.WriteLine($"SMOKE gallery rewind sample: index={i} generation={lifecycle.Generation} playbackGeneration={lifecycle.PlaybackGeneration} "
                    + $"state={sample.State} nativeMs={sample.Time} timelineMs={player.PositionMs} pending={player.IsSeekInteracting} result={result}");
                Require(lifecycle.Generation == generation && result != GalleryRewindClockResult.MediaChanged,
                    "Rewound menu intent setup changed media while observing the native clock.");
                Require(result != GalleryRewindClockResult.PlaybackChanged,
                    "Rewound menu intent setup changed native playback away from Playing.");
                if (result == GalleryRewindClockResult.Advanced) return;
            }
            Require(result != GalleryRewindClockResult.WaitingForRewind,
                "Rewound menu intent setup never observed the native clock move back to the seek target.");
            throw new InvalidOperationException("Rewound menu intent setup left a Playing label but a frozen native clock.");
        }
        finally
        {
            var snapshot = trace.Snapshot();
            var events = snapshot.Events.Where(e => e.Phase is "video.seek.set-time" or "video.seek.readback").ToArray();
            Console.WriteLine("SMOKE gallery rewind native operations: " + System.Text.Json.JsonSerializer.Serialize(new
            {
                snapshot.Frequency, snapshot.Dropped, events,
            }));
        }
    }

    private static async Task ObservePlayingAsync(GalleryVideoPlayer player, string action)
    {
        var first = await player.InspectPlaybackAsync().WaitAsync(Deadline);
        Require(first.State == "Playing", action + " changed native playback away from Playing.");
        // Native AVFoundation can publish the Playing state before its clock resumes
        // after a seek or popup reparent. Give that legitimate rebuffer a bounded
        // window, while still failing promptly if an interaction actually paused it.
        for (int i = 0; i < 15; i++)
        {
            await Task.Delay(100);
            var state = await player.InspectPlaybackAsync().WaitAsync(Deadline);
            Require(state.State == "Playing", action + " caused a delayed native pause/stop.");
            if (state.Time >= first.Time + GalleryRewindClockProbe.ClockAdvanceMs) return;
        }
        var frozen = await player.InspectPlaybackAsync().WaitAsync(Deadline);
        Require(frozen.Time >= first.Time + GalleryRewindClockProbe.ClockAdvanceMs, action + " left a Playing label but a frozen native clock.");
    }

    private static async Task ObservePausedAsync(GalleryVideoPlayer player, string action)
    {
        var first = await player.InspectPlaybackAsync().WaitAsync(Deadline);
        Require(first.State == "Paused", action + " resumed the native decoder.");
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(100);
            var state = await player.InspectPlaybackAsync().WaitAsync(Deadline);
            Require(state.State == "Paused" && Math.Abs(state.Time - first.Time) <= 120,
                action + " resumed/advanced the paused decoder clock.");
        }
    }

    private static Point SliderPoint(Slider slider, double fraction)
    {
        Track track = slider.GetVisualDescendants().OfType<Track>().Single();
        Point trackPoint = MediaInteractionSmokeHelpers.TrackPoint(track, slider.Orientation, fraction);
        return track.TranslatePoint(trackPoint, slider)
            ?? throw new InvalidOperationException("Native slider track has no screen transform.");
    }

    private static async Task NativeSliderClickAsync(MediaNativeInput native, GalleryViewer viewer, string name, double fraction)
    {
        // On software-video platforms the volume slider lives in an in-tree popup. Its
        // visibility is driven by pointer-over and the popup can be retired/reopened
        // while the native coordinate is being converted. Keep the speaker hovered
        // first, then resolve the slider and its PART_Track together for every bounded
        // native-input attempt. Never carry a track point across a popup transfer.
        if (name == "GalleryVideoVolume")
            await native.MoveAsync(() => CurrentNamedTargetAsync<Control>(viewer, "GalleryVideoVolumeHost"));

        List<string> route = new();
        void Pointer(object? _, PointerEventArgs e) => route.Add($"{e.RoutedEvent?.Name ?? "Pointer"}:{(e.Source is Control source ? source.Name ?? source.GetType().Name : e.Source?.GetType().Name)}:handled={e.Handled}");
        // The viewer is above both the docked and popup presentations. Listening there
        // survives a slider reparent, while the native target below remains strict.
        viewer.AddHandler(InputElement.PointerPressedEvent, Pointer, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        viewer.AddHandler(InputElement.PointerReleasedEvent, Pointer, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            await native.ClickAsync(
                () => CurrentNamedTargetAsync<Slider>(viewer, name),
                current =>
                {
                    Track track = current.GetVisualDescendants().OfType<Track>().Single();
                    Point trackPoint = MediaInteractionSmokeHelpers.TrackPoint(track, current.Orientation, fraction);
                    Point sliderPoint = track.TranslatePoint(trackPoint, current)
                        ?? throw new ArgumentException("Native slider track changed presentation during coordinate conversion.", nameof(current));
                    TopLevel root = TopLevel.GetTopLevel(current)
                        ?? throw new ArgumentException("Native slider has no current top-level input root.", nameof(current));
                    PixelPoint screen = current.PointToScreen(sliderPoint);
                    Point rootPoint = root.PointToClient(screen);
                    Visual? hit = root.InputHitTest(rootPoint) as Visual;
                    Console.WriteLine("SMOKE native slider input geometry: " + System.Text.Json.JsonSerializer.Serialize(new
                    {
                        slider = current.Name, orientation = current.Orientation.ToString(), fraction,
                        sliderBounds = current.Bounds.ToString(), trackBounds = track.Bounds.ToString(),
                        thumbBounds = track.Thumb?.Bounds.ToString(), trackPoint = trackPoint.ToString(),
                        sliderPoint = sliderPoint.ToString(), screen = screen.ToString(),
                        rootPoint = rootPoint.ToString(), hit = hit?.GetType().Name, hitName = (hit as Control)?.Name,
                        hitSlider = hit?.GetSelfAndVisualAncestors().Contains(current) == true,
                        popupVisible = current.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Name == "GalleryVideoVolumePopup")?.IsEffectivelyVisible
                    }));
                    // MediaNativeInput repeats this same current-target transaction and
                    // performs the authoritative hit-test immediately before delivery.
                    // This diagnostic catches geometry regressions without becoming a
                    // second stale preflight gate.
                    return Task.FromResult((Point?)sliderPoint);
                });
        }
        finally
        {
            viewer.RemoveHandler(InputElement.PointerPressedEvent, Pointer);
            viewer.RemoveHandler(InputElement.PointerReleasedEvent, Pointer);
        }
        Console.WriteLine("SMOKE native slider event route: " + System.Text.Json.JsonSerializer.Serialize(route));
        Require(route.Any(entry => entry.StartsWith("PointerPressed:", StringComparison.Ordinal))
            && route.Any(entry => entry.StartsWith("PointerReleased:", StringComparison.Ordinal)),
            "Native slider click did not traverse the slider pointer route; see native slider event route.");
    }

    private static Task<T> CurrentNamedTargetAsync<T>(GalleryViewer viewer, string name) where T : Control
    {
        try
        {
            T[] matches = viewer.GetGalleryVisualDescendants().OfType<T>()
                .Where(control => control.Name == name).ToArray();
            if (matches.Length != 1)
                throw new ArgumentException($"Expected exactly one current {name} target; found {matches.Length}.", nameof(name));
            return Task.FromResult(matches[0]);
        }
        catch (InvalidOperationException exception)
        {
            // A transfer can invalidate the visual enumeration for one dispatcher
            // turn. MediaNativeInput treats ArgumentException as a bounded retry and
            // will enumerate the new presentation instead of using a stale control.
            throw new ArgumentException($"The current {name} target changed during visual enumeration.", nameof(name), exception);
        }
    }

    private static async Task ClickRevealedPlaybackButtonAsync(MediaNativeInput native, GalleryViewer viewer, string name)
    {
        Button target = await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer,
            () => MediaInteractionSmokeHelpers.GalleryControl<Button>(viewer, name),
            $"Playback control {name} did not become a current native target after reveal.");
        await native.ClickButtonAsync(target);
    }

    private static async Task NativeSeekAsync(MediaNativeInput native, GalleryViewer viewer, double fraction, bool drag)
    {
        Slider seek = Find<Slider>(viewer, "GalleryVideoSeek");
        Require(seek.IsEffectivelyEnabled, "Native seek acceptance has no enabled seek slider.");
        // Saved autoplay deliberately waits long enough for auto-hide. Reveal the
        // transport with a real pointer move before asking the native backend to
        // target the slider; do not turn a hidden-control race into a routed click.
        await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer, seek,
            "Native seek controls did not become a current hit target after revealing the gallery transport.");
        if (!drag) await native.ClickAsync(seek, SliderPoint(seek, fraction));
        else
        {
            Thumb thumb = seek.GetVisualDescendants().OfType<Track>().Single().Thumb!;
            double start = (seek.Value - seek.Minimum) / (seek.Maximum - seek.Minimum);
            await native.MoveAsync(thumb);
            await native.ButtonAsync(true);
            try
            {
                for (int i = 1; i <= 4; i++)
                    await native.MoveAsync(seek, SliderPoint(seek, start + (fraction - start) * i / 4));
            }
            finally { await native.ButtonAsync(false); }
        }
        await UntilAsync(async () =>
        {
            var state = await Player(viewer).InspectPlaybackAsync();
            return state.Length > 0 && Math.Abs(state.Time - state.Length * fraction) < GalleryRewindClockProbe.SeekToleranceMs;
        }, "Native seek did not move the actual decoder to the intended position.");
    }

    private static string FindSyntheticAudioFixture(string suppliedVideo)
    {
        // Works for repository runners and relocated assemblies without depending on a
        // personal path or downloading media. Missing fixture is a failure, not a skip.
        foreach (string start in new[] { Path.GetDirectoryName(Path.GetFullPath(suppliedVideo))!, Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (DirectoryInfo? directory = new(start); directory != null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "tests", "Fixtures", "release102", "playback-vp8-audio.webm");
                if (File.Exists(candidate)) return candidate;
            }
        throw new FileNotFoundException("Pinned synthetic audio fixture tests/Fixtures/release102/playback-vp8-audio.webm is required.");
    }
}
