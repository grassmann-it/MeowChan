using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Testing;
using SkiaSharp;

using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

// Invoke from the parent's isolated video-fixture scenario, not a personal desktop.
// Uses real verified PNG/WebM reads and the ordinary viewer/MoveRequested boundary.
// Native Windows video overlays and MP4/audio acceptance are deliberately not claimed.
internal static partial class GalleryPlaybackFeatureChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ImageObservation = TimeSpan.FromMilliseconds(1350);

    internal static async Task RunAsync(MainWindow owner)
    {
        if (!OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_NATIVE_ALLOWED") != "1")
            throw new PlatformNotSupportedException("Feature smoke requires an explicitly authorized disposable native desktop.");
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1")
            throw new InvalidOperationException("MU feature smoke requires the parent's private Xvfb display on Linux, never a personal display.");
        if (Environment.GetEnvironmentVariable("MEOWCHAN_OWNED_CONTROL_TRANSFERS_ONLY") == "1")
        { await CheckOwnedControlTransfersAsync(owner); return; }
        string video = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_FIXTURE")
            ?? throw new InvalidOperationException("MU feature smoke requires a real synthetic WebM in MEOWCHAN_VIDEO_FIXTURE; supply the existing pinned playback fixture.");
        Require(File.Exists(video), "The supplied real video fixture does not exist.");
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-playback-features-");
        string language = Texts.Language;
        try
        {
            GalleryEntry first = await ImageAsync(directory, "first", SKColors.DarkOrange);
            GalleryEntry last = await ImageAsync(directory, "last", SKColors.SteelBlue);
            GalleryEntry clip = await AssetAsync(directory, "clip", "clip" + Path.GetExtension(video), await File.ReadAllBytesAsync(video));
            Require(clip.Kind == SavedMediaKind.Video, "The mixed fixture has no classified real video.");
            // The edge/volume suite cannot use the historically silent default clip.
            // Retain silent-video coverage above and require pinned synthetic audio here.
            byte[] edgeAudio = await File.ReadAllBytesAsync(FindSyntheticAudioFixture(video));
            Require(Convert.ToHexString(SHA256.HashData(edgeAudio)).Equals(
                "a88f7ec3fa76c11c38719662ba41d5538a5775cc58afce5bf32e14e0cd5d1ad8", StringComparison.OrdinalIgnoreCase),
                "Edge volume checks require the pinned synthetic VP8/Vorbis fixture.");
            GalleryEntry edgeClip = await AssetAsync(directory, "edge-audio", "edge-audio.webm", edgeAudio);
            if (Environment.GetEnvironmentVariable("MEOWCHAN_CROSS_ROOT_MIGRATION_ONLY") == "1")
            { await CheckCrossRootMigrationAsync(owner); return; }
            if (Environment.GetEnvironmentVariable("MEOWCHAN_NATIVE_OVERLAY_VISIBILITY_ONLY") == "1")
            { await CheckNativeOverlayVisibilityAsync(owner); return; }
            if (OperatingSystem.IsWindows()) await CheckNativeOverlayVisibilityAsync(owner);
            if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_EDGE_ONLY") == "1")
            { await CheckEdgeHoverAsync(owner, edgeClip); return; }
            // Positive coordinator regression is mandatory in the ordinary native
            // feature suite (including Windows); causal negative probe stays opt-in.
            await CheckOwnedControlTransfersAsync(owner);
            await CheckFirstNavigationAsync(owner, first, last);
            await CheckSavedSlideshowAutoplayAsync(owner, clip, first);
            await CheckNativePlaybackIntentAsync(owner, directory, video, first);
            CheckPairedPreferenceNormalization();
            await CheckSavedSlideshowAutoplayPolicyAsync(owner, first, clip);
            GalleryPlaybackPreferences remembered = await CheckRememberedChoicesAsync(owner, directory, first);
            await CheckOverlayAsync(owner, first, remembered);
            await CheckMixedSlideshowAsync(owner, new[] { first, clip, last });
            await CheckStartAfterEndedAsync(owner, clip, last);
            await CheckDecodeFailureStopsAsync(owner, directory, first);
            await CheckRepeatSwitchKeepsPlaybackAsync(owner, clip);
            await CheckEdgeHoverAsync(owner, edgeClip);
            Console.WriteLine("SMOKE gallery playback features: profile-backed viewer recreation without automatic progression; first/manual video autoplay independent of saved mode; paired overlay/auto-hide and focus/keyboard/docked controls; verified image -> real WebM end -> image; interaction gate, terminal stop and explicit replay after actual video end passed. Only this recorded platform/fixture is accepted; physical audio/GPU remain separate.");
        }
        finally
        {
            Texts.SetLanguage(language);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void CheckPairedPreferenceNormalization()
    {
        GalleryPlaybackPreferences defaults = new();
        Require(defaults.OverlayControls && defaults.AutoHideControls,
            "The DTO default is not coherent overlay/auto-hide ON.");
        foreach (bool overlay in new[] { false, true })
        foreach (bool autoHide in new[] { false, true })
        {
            GalleryPlaybackPreferences legacy = new(GalleryPlaybackMode.Slideshow, 17, true, overlay, autoHide, true);
            GalleryPlaybackPreferences normalized = legacy.Normalize();
            Require(normalized == (legacy with { AutoHideControls = overlay }),
                "Legacy normalization must use OverlayControls as authority, including dormant auto-hide=true.");
            Require(normalized.Normalize() == normalized, "Paired preference normalization is not idempotent.");
            foreach (bool enabled in new[] { false, true })
                Require(legacy.WithControlsOverlay(enabled) == (legacy with { OverlayControls = enabled, AutoHideControls = enabled }),
                    "Paired choice lost unrelated mode/duration/focus/post fields.");
            Config config = new() { GalleryOverlayControls = overlay, GalleryAutoHideControls = autoHide };
            GalleryPlaybackPreferences loaded = GalleryPlaybackPreferences.FromConfig(config);
            Require(loaded.OverlayControls == overlay && loaded.AutoHideControls == overlay,
                "Config-to-viewer projection resurrected an independent legacy auto-hide choice.");
        }
    }

    private static async Task CheckSavedSlideshowAutoplayPolicyAsync(MainWindow owner, GalleryEntry image, GalleryEntry clip)
    {
        foreach (bool autoplay in new[] { true, false })
        {
            await using Fixture fixture = new(owner);
            await fixture.ReadyAsync();
            GalleryViewer viewer = fixture.Viewer;
            viewer.Configure(contextOpen: false, showShortcutHelp: true, videoAutoplay: autoplay, videoStartMuted: true, videoVolume: 0);
            viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
            int moves = 0;
            viewer.MoveRequested += _ => moves++;
            foreach (bool manualSelection in new[] { false, true })
            {
                if (manualSelection) await fixture.ShowAsync(image); // Setup a subsequent manual selection, not Start.
                await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
                GalleryVideoPlayer player = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
                await UntilAsync(async () =>
                {
                    var state = await player.InspectPlaybackAsync();
                    return state.HasPlayback && (autoplay ? state.State == "Playing" && state.Time > 100
                        && MediaInteractionSmokeHelpers.HasDecodedFrames(state) : state.State is "NothingSpecial" or "Paused" or "Stopped" && state.Time <= 120
                            && state.DecodedFrames == 0);
                }, "Saved Slideshow suppressed configured video autoplay or started playback with autoplay OFF.");
                Require(!Running(viewer) && moves == 0, "Autoplay or manual video selection started automatic progression.");
                if (autoplay) await MediaInteractionSmokeHelpers.HoldStateAsync(player, "Playing", "Saved Slideshow autoplay");
                else
                {
                    var before = await player.InspectPlaybackAsync();
                    await Task.Delay(650);
                    var after = await player.InspectPlaybackAsync();
                    Require(after.State is "NothingSpecial" or "Paused" or "Stopped"
                        && Math.Abs(after.Time - before.Time) <= 120 && after.DecodedFrames == 0,
                        "Autoplay-OFF decoder advanced/decoded without an explicit Play/Start.");
                }
                await HoldAsync(ImageObservation, () => Require(!Running(viewer) && moves == 0,
                    "Remembered Slideshow mode started automatic next without explicit Start."));
                Console.WriteLine($"SMOKE saved Slideshow autoplay={autoplay}, manualSelection={manualSelection}: no automatic progression.");
            }
        }
    }

    private static async Task<GalleryPlaybackPreferences> CheckRememberedChoicesAsync(MainWindow owner, string directory, GalleryEntry image)
    {
        GalleryPlaybackPreferences? changed = null;
        GalleryPlaybackPreferences expected = new(GalleryPlaybackMode.Slideshow, 1, true, true, true, true, VideoRepeat: true);
        await using (Fixture fixture = new(owner))
        {
            await fixture.ReadyAsync();
            int notifications = 0;
            fixture.Viewer.PlaybackPreferencesChanged += preferences => { notifications++; changed = preferences; };
            fixture.Viewer.ConfigurePlayback(new(ImageSeconds: 1, OverlayControls: false, AutoHideControls: false)); // the scenario starts docked
            Require(notifications == 0, "Applying stored preferences emitted a user-change/save event.");
            await fixture.ShowAsync(image);
            Border chrome = Find<Border>(fixture.Viewer, "GalleryOverlayControls");
            Require(Visible(chrome) && !chrome.GetVisualAncestors().OfType<Control>().Any(parent => parent.Name == "GalleryOverlayFooter"),
                "The saved-choice fixture did not start with usable docked controls.");
            using MediaNativeInput native = new(fixture.Window);
            async Task OpenOverflowAsync()
            {
                fixture.Viewer.SetOverflowOpen(true);
                await UntilAsync(() => fixture.Viewer.IsOverflowOpen,
                    "Gallery playback overflow menu did not open for a menu-row action.");
            }
            try
            {
                var section = owner.SessionHost.Config.ShortcutBindings.Set("gallery.overlay-toggle", [ShortcutGesture.Parse("Primary+Shift+F6")]);
                ShortcutService.Publish(section);
                await native.ClickButtonAsync(await FocusToolsActionAsync(fixture, native));
                Require(changed?.MediaFocus == true, "The native tools action did not hide the optional tools.");
                fixture.Viewer.Focus();
                await native.KeyAsync(MediaNativeInput.F6, modified: true);
                Require(changed?.OverlayControls == true && changed.AutoHideControls, "Configured native shortcut did not enable the paired overlay action.");
                await native.KeyAsync(MediaNativeInput.F6, modified: true);
                Require(changed?.OverlayControls == false && !changed.AutoHideControls, "Repeated native shortcut did not disable both halves of the same choice.");
                await native.ClickButtonAsync(await FocusToolsActionAsync(fixture, native));
                Require(changed?.MediaFocus == false, "The native tools action did not restore the optional tools.");
                Require(ToolTip.GetTip(Find<Button>(fixture.Viewer, "GalleryOverlayToggle"))?.ToString()?.Contains("F6") == true,
                    "Live shortcut change is missing from the effective tooltip.");
                fixture.Viewer.SetInteractionAvailable(false);
                await fixture.Viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle");
                Require(!Running(fixture.Viewer), "Blocked shortcut executor started slideshow.");
                fixture.Viewer.SetInteractionAvailable(true);
            }
            finally { ShortcutService.Publish(owner.SessionHost.Config.ShortcutBindings); }
            Require(fixture.Viewer.SetLayoutMenuOpen(true), "Could not open View for playback settings.");
            await UntilAsync(() => MediaInteractionSmokeHelpers.PlaybackChoicesVisible(fixture.Viewer),
                "View must offer the exclusive Manual/Slideshow choices.");
            ToggleSwitch repeat = (ToggleSwitch)fixture.Viewer.GalleryView.EditorOf("gallery.view.repeat")!;
            Require(repeat.IsChecked == false && MediaInteractionSmokeHelpers.PlaybackChoice(fixture.Viewer, GalleryPlaybackMode.Manual)!.IsChecked == true,
                "Manual and Repeat must have independent initial states.");
            repeat.BringIntoView();
            Click(repeat);
            Require(changed?.VideoRepeat == true && changed.Mode == GalleryPlaybackMode.Manual,
                "The Repeat video row did not publish the matching preference without changing the mode.");
            ToggleButton slideshow = MediaInteractionSmokeHelpers.PlaybackChoice(fixture.Viewer, GalleryPlaybackMode.Slideshow)!;
            slideshow.BringIntoView();
            Click(slideshow);
            Require(changed?.Mode == GalleryPlaybackMode.Slideshow, "Selecting Slideshow did not publish the matching preference.");
            fixture.Viewer.SetLayoutMenuOpen(false);
            await UntilAsync(() => !fixture.Viewer.IsLayoutMenuOpen, "View remained open.");
            await OpenOverflowAsync();
            Click(Find<Button>(fixture.Viewer, "GalleryOverlayToggle"));
            Require(changed?.OverlayControls == true && changed.AutoHideControls, "The visible controls choice did not publish paired ON.");
            RequireSingleControlsChoice(fixture.Viewer);
            // Retain both command IDs as aliases, not a second independent visible choice.
            await fixture.Viewer.ExecutePlaybackActionAsync("gallery.overlay-autohide-toggle");
            Require(changed?.OverlayControls == false && !changed.AutoHideControls, "Legacy auto-hide alias did not publish paired OFF.");
            await fixture.Viewer.ExecutePlaybackActionAsync("gallery.overlay-autohide-toggle");
            Require(changed?.OverlayControls == true && changed.AutoHideControls, "Legacy auto-hide alias did not publish paired ON from OFF.");
            await OpenOverflowAsync();
            Click(Find<Button>(fixture.Viewer, "GalleryPostOverlayToggle"));
            Require(changed?.OverlayPostContext == true, "Post overlay did not publish its own preference.");
            await native.ClickButtonAsync(await FocusToolsActionAsync(fixture, native));
            Require(changed == expected, "UI preference changes lost another playback/display field.");
            Require(notifications >= 7, "Not all explicit UI changes reached the preference owner.");
        }
        string profile = Path.Combine(directory, "profile");
        Directory.CreateDirectory(profile);
        Config saved = new() { DownloadPath = Path.Combine(profile, "media"), AutomaticUpdateChecks = false };
        changed!.ApplyTo(saved);
        saved.SaveConfig(profile);
        GalleryPlaybackPreferences loaded = GalleryPlaybackPreferences.FromConfig(Config.LoadConfig(profile));
        Require(loaded == expected, "Profile save/reload changed a viewer preference.");
        await using (Fixture reopened = new(owner))
        {
            await reopened.ReadyAsync();
            int writes = 0, moves = 0;
            reopened.Viewer.PlaybackPreferencesChanged += _ => writes++;
            reopened.Viewer.MoveRequested += _ => moves++;
            reopened.Viewer.ConfigurePlayback(loaded);
            await reopened.ShowAsync(image);
            Require(reopened.Viewer.SetLayoutMenuOpen(true, reopened.Viewer), "Could not inspect restored playback choices.");
            await UntilAsync(() => MediaInteractionSmokeHelpers.PlaybackChoicesVisible(reopened.Viewer), "Restored playback choices are missing.");
            AssertChoices(reopened.Viewer, loaded);
            reopened.Viewer.SetLayoutMenuOpen(false);
            Require(writes == 0, "Recreating a configured viewer dirtied stored preferences.");
            Require(!Running(reopened.Viewer), "A remembered Slideshow mode automatically started playback.");
            TextBlock status = Find<TextBlock>(reopened.Viewer, "GallerySlideshowStatus");
            // Media focus intentionally hides the optional hint/info block. The saved choice above
            // is media-focused, so readiness is conveyed by the focused transport rather than a
            // transient info-line hint; do not treat that deliberate chrome choice as a lost state.
            Require(!status.IsVisible || string.IsNullOrWhiteSpace(status.Text),
                "Media-focused remembered mode exposed a stale slideshow hint.");
            reopened.Viewer.ConfigurePlayback(loaded); // Reapplying the same saved mode is not Start either.
            Require(!Running(reopened.Viewer), "Reapplying configured Slideshow mode became a Start request.");
            await HoldAsync(ImageObservation, () => Require(moves == 0 && !Running(reopened.Viewer),
                "A configured, never-started slideshow advanced after the saved image duration."));
        }
        return loaded;
    }

    private static async Task CheckOverlayAsync(MainWindow owner, GalleryEntry image, GalleryPlaybackPreferences remembered)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        int moves = 0, closes = 0;
        viewer.MoveRequested += _ => moves++;
        viewer.CloseRequested += () => closes++;
        GalleryPlaybackPreferences docked = remembered with
        { Mode = GalleryPlaybackMode.Manual, MediaFocus = false, OverlayPostContext = false };
        docked = docked.WithControlsOverlay(false);
        viewer.ConfigurePlayback(docked);
        await fixture.ShowAsync(image);
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        double dockedHeight = viewport.Bounds.Height;
        // The full toolbar is intentionally retained: OverlayControls and MediaFocus are
        // independent preferences. A checked request with docked effective placement is a failure
        // for this verified image (there is no native-video transparency fallback to excuse it).
        viewer.ConfigurePlayback(docked.WithControlsOverlay(true));
        viewer.Focus();
        await LayoutAsync(fixture.Window);
        ToggleButton focus = Find<ToggleButton>(viewer, "GalleryToolsToggle");
        ToggleButton overlay = Find<ToggleButton>(viewer, "GalleryOverlayToggle");
        RequireSingleControlsChoice(viewer);
        bool effectiveOverlay = chrome.GetVisualAncestors().OfType<Control>().Any(parent => parent.Name == "GalleryOverlayFooter");
        Console.WriteLine("SMOKE feature requested/effective overlay: " + JsonSerializer.Serialize(new
        {
            requestedOverlay = true, requestedMediaFocus = false, projectedOverlay = overlay.IsChecked,
            projectedMediaFocus = focus.IsChecked, effectiveOverlay, pairedChoice = overlay.IsChecked,
            dockedHeight, effectiveMediaHeight = viewport.Bounds.Height,
            nativeFallbackVisible = Find<Control>(viewer, "GalleryOverlayFallbackNotice").IsEffectivelyVisible
        }));
        Require(focus.IsChecked == false && overlay.IsChecked == true,
            "Overlay/auto-hide incorrectly requires MediaFocus, or its requested choice was not retained. See requested/effective overlay evidence.");
        Require(effectiveOverlay && viewport.Bounds.Height > dockedHeight + 20,
            "Requested OverlayControls=true with MediaFocus=false is not an effective overlay: chrome remains docked or still reserves media height.");
        Require(!Find<Control>(viewer, "GalleryOverlayFallbackNotice").IsEffectivelyVisible,
            "A verified image reported an unsupported-native fallback instead of honoring independent overlay controls.");
        viewer.ConfigurePlayback(docked.WithControlsOverlay(false));
        viewer.Focus();
        await LayoutAsync(fixture.Window);
        await HoldAsync(TimeSpan.FromSeconds(4), () => Require(Visible(chrome) && focus.IsChecked == false && overlay.IsChecked == false,
            "Paired OFF failed to retain visible docked controls with MediaFocus=false."));
        viewer.ConfigurePlayback(docked.WithControlsOverlay(true));
        object? pixels = Find<Image>(viewer, "GalleryImage").Source;
        int decodes = fixture.Decodes;
        using MediaNativeInput native = new(fixture.Window);
        foreach (var presentation in new[] { (Language: "en", Theme: ThemeVariant.Light, Width: 1000d), (Language: "de", Theme: ThemeVariant.Dark, Width: 760d) })
        {
            Texts.SetLanguage(presentation.Language);
            fixture.Window.RequestedThemeVariant = presentation.Theme;
            fixture.Window.Width = presentation.Width;
            await LayoutAsync(fixture.Window);
            viewer.Focus();
            await native.MoveAsync(viewer, new Point(viewer.Bounds.Width * .45, viewer.Bounds.Height * .30));
            await UntilAsync(() => !Visible(chrome), "Idle edge overlay did not collapse with MediaFocus=false.");
            Require(focus.IsChecked == false && overlay.IsChecked == true,
                "Effective auto-hide silently enabled MediaFocus or lost its independently requested overlay.");
            Require(!chrome.IsEffectivelyVisible || !chrome.IsHitTestVisible,
                "An invisible overlay still intercepts pointer input.");
            Button controlsIndicator = RequireEdgeIndicator(viewer, "GalleryControlsEdgeIndicator");
            Require(!viewer.GetGalleryVisualDescendants().OfType<Control>().Any(c => c.Name == "GalleryPostEdgeIndicator" && Visible(c)),
                "A disabled post overlay exposed a misleading edge indicator.");
            // Keyboard focus is setup, not input proof. Activation is a real OS Space press.
            Require(controlsIndicator.Focus(NavigationMethod.Tab), "Controls edge indicator is not keyboard focusable.");
            await native.KeyAsync(MediaNativeInput.Space);
            await UntilAsync(() => Visible(chrome), "Keyboard activation of controls indicator did not expose the controls.");
            viewer.Focus();
            await native.MoveAsync(viewer, new Point(viewer.Bounds.Width * .45, viewer.Bounds.Height * .30));
            await UntilAsync(() => !Visible(chrome), "Controls did not collapse after leaving the activated edge indicator.");
            await native.KeyAsync(MediaNativeInput.Tab); // Explicit keyboard access, not reveal-only navigation/modifiers.
            await UntilAsync(() => Visible(chrome), "Tab keyboard access could not reveal the hidden controls.");
            Border info = Find<Border>(viewer, "GalleryOverlayInfo");
            byte footerAlpha = VideoPlayMark.IsHighContrast(viewer) ? (byte)255
                : presentation.Theme == ThemeVariant.Light ? (byte)238 : (byte)232;
            Color tone = ((ISolidColorBrush)viewer.FindResource(presentation.Theme, "Workspace.Overlay")).Color;
            Color footerSurface = Color.FromArgb(footerAlpha, tone.R, tone.G, tone.B);
            Require(chrome.Background is ISolidColorBrush toolbarBrush && toolbarBrush.Color == footerSurface,
                "The overlay toolbar did not use the theme's footer surface.");
            Require(info.Background is ISolidColorBrush infoBrush && infoBrush.Color == footerSurface,
                "The overlay info line did not use the same footer surface.");
            RequireSingleOverlayChoice(viewer); // Actual expanded UI: exactly one visible, actionable choice.
            Require(moves == 0 && closes == 0 && viewer.CaptureState().Key == image.Key,
                "Merely revealing controls performed a media/navigation action.");
            Button close = Find<Button>(viewer, "GalleryClose");
            Point? closePosition = close.TranslatePoint(default, viewer);
            Require(closePosition.HasValue && closePosition.Value.X >= 0 && closePosition.Value.Y >= 0
                && closePosition.Value.X + close.Bounds.Width <= viewer.Bounds.Width + 1
                && closePosition.Value.Y + close.Bounds.Height <= viewer.Bounds.Height + 1, "Overlay Exit is clipped outside the usable viewport.");
            Require(close.IsEffectivelyVisible && close.Focusable && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(close)),
                "Overlay Exit is not visible, keyboard reachable and accessibly named.");
            // The picture background still has a cascading submenu in More.
            // Exercise the focused submenu and its separate Escape boundary.
            viewer.SetOverflowOpen(true);
            await UntilAsync(() => viewer.IsOverflowOpen, "Gallery overflow menu did not open.");
            CascadingMenu mode = viewer.OverflowMenuContent.GetVisualDescendants().OfType<CascadingMenu>()
                .Single(menu => AutomationProperties.GetAutomationId(menu) == "gallery.background");
            MediaInteractionSmokeHelpers.BringOverflowTargetIntoView(viewer, mode.Row);
            Require(mode.Row.Focus(NavigationMethod.Tab), "Could not focus an overlay control.");
            mode.Row.Open();
            await HoldAsync(TimeSpan.FromSeconds(4), () => Require(Visible(chrome) && mode.Row.IsSubMenuOpen,
                "Auto-hide removed a focused control or an open background menu."));
            await native.KeyAsync(MediaNativeInput.Escape);
            Require(!mode.Row.IsSubMenuOpen && viewer.IsOverflowOpen && closes == 0,
                "Escape in the background submenu must close just that submenu.");
            viewer.SetOverflowOpen(false);
            await UntilAsync(() => !viewer.IsOverflowOpen, "The playback overflow stayed open after closing its submenu.");
            Require(ReferenceEquals(pixels, Find<Image>(viewer, "GalleryImage").Source) && fixture.Decodes == decodes,
                "Overlay idle/reveal, focus or locale changes restarted the real verified image decode.");
            Program.CaptureWindow(fixture.Window, $"smoke-gallery-feature-overlay-{presentation.Language}-{presentation.Theme}.png");
        }
        fixture.Window.Width = 1000;
        // The favorite is known independently of the rating. The Post row
        // takes over the favorite action from the corner while it is open.
        viewer.SetFavorite(true);
        viewer.ConfigurePlayback(docked with { OverlayPostContext = true });
        // Native resize is asynchronous, especially at non-unit scale. A dispatcher
        // layout alone can still describe the previous 760-DIP window.
        await UntilAsync(() =>
        {
            fixture.Window.UpdateLayout();
            return Math.Abs(fixture.Window.ClientSize.Width - 1000) < 1 && Math.Abs(viewer.Bounds.Width - 1000) < 1;
        }, "Native fixture resize did not reach the requested context-test width.");
        double fullWidth = viewport.Bounds.Width;
        ToggleButton favoriteBadge = Find<ToggleButton>(viewer, "GalleryFavoriteIndicator");
        Require(Visible(favoriteBadge) && favoriteBadge.IsChecked == true && favoriteBadge.IsHitTestVisible && favoriteBadge.Focusable,
            "The closed post panel did not leave the saved favorite badge visible and actionable.");
        Button postIndicator = RequireEdgeIndicator(viewer, "GalleryPostEdgeIndicator");
        Require(postIndicator.Focus(NavigationMethod.Tab), "Image post-edge indicator is not keyboard reachable.");
        await native.KeyAsync(MediaNativeInput.Space);
        await UntilAsync(() => viewer.CaptureState().ContextOpen, "OS Space on the image post indicator did not open the post.");
        await LayoutAsync(fixture.Window);
        Border context = Find<Border>(viewer, "GalleryContext");
        Require(viewer.CaptureState().ContextOpen && context.IsEffectivelyVisible && context.Opacity == 1,
            "Optional post overlay is missing or fades its entire readable content.");
        Color postSurface = ((ISolidColorBrush)context.FindResource(context.ActualThemeVariant, "Workspace.Overlay")).Color;
        Require(context.Background is ISolidColorBrush background && background.Color == postSurface
            && background.Color.A == 255 && background.Opacity == 1,
            "The post panel must use the opaque themed overlay surface.");
        SelectableTextBlock[] postText = context.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(text => text.IsEffectivelyVisible).ToArray();
        Require(postText.Length > 0 && postText.All(text => text.Opacity == 1
            && text.Foreground is ISolidColorBrush { Opacity: 1, Color.A: 255 }),
            "The post overlay must render readable opaque text.");
        Console.WriteLine("SMOKE post overlay geometry: " + JsonSerializer.Serialize(new
        { before = fullWidth, after = viewport.Bounds.Width, window = fixture.Window.ClientSize.ToString(),
            viewer = viewer.Bounds.ToString(), contextParent = (context.Parent as Control)?.Name }));
        Program.CaptureWindow(fixture.Window, "smoke-gallery-feature-post-overlay.png");
        Require(Math.Abs(viewport.Bounds.Width - fullWidth) < 1, "Overlay post context still reserves the docked media column.");
        Button back = Find<Button>(viewer, "GalleryClose");
        Require(Visible(back) && back.TranslatePoint(default, viewer) is { } backPoint
            && context.TranslatePoint(default, viewer) is { } contextPoint
            && (backPoint.X + back.Bounds.Width <= contextPoint.X + 1 || backPoint.Y + back.Bounds.Height <= contextPoint.Y + 1),
            "The right-hand post context covers the gallery back button.");
        Require(!favoriteBadge.IsEffectivelyVisible, "The corner duplicates the favorite shown in the open Post row.");
        GalleryDecisionRow postDecision = viewer.PostDecisionRow
            ?? throw new InvalidOperationException("The open post overlay is missing its decision row.");
        ToggleButton panelFavorite = postDecision.FavoriteButton;
        Require(context.IsVisualAncestorOf(panelFavorite) && Visible(panelFavorite) && panelFavorite.IsEffectivelyEnabled
            && panelFavorite.IsChecked == true && panelFavorite.IsTabStop && panelFavorite.Focus(NavigationMethod.Tab),
            "The Post row did not expose a visible, checked and keyboard-reachable favorite with the rating unavailable.");
        Require(postDecision.StarButtons.All(star => !star.IsEffectivelyEnabled),
            "The Post row enabled rating controls without a known rating state.");
        List<GalleryEntry> favoriteRequests = new();
        viewer.FavoriteToggleRequested += favoriteRequests.Add;
        await native.ClickButtonAsync(panelFavorite);
        viewer.FavoriteToggleRequested -= favoriteRequests.Add;
        Require(favoriteRequests.Count == 1 && favoriteRequests[0] == image,
            "A native click on the Post favorite did not request exactly one toggle for the displayed image.");
        Click(Find<Button>(viewer, "GalleryToggleContext"));
        Require(!viewer.CaptureState().ContextOpen, "Closing the post overlay left it open.");
        viewer.ConfigurePlayback(docked); // Effective, fully usable fallback; no unsupported native transparency assumption.
        viewer.Focus();
        await LayoutAsync(fixture.Window);
        Require(Visible(favoriteBadge) && favoriteBadge.IsChecked == true && favoriteBadge.IsHitTestVisible && favoriteBadge.Focusable,
            "The checked corner favorite did not return after closing the post overlay.");
        await HoldAsync(TimeSpan.FromSeconds(4), () => Require(Visible(chrome), "Docked fallback inherited overlay auto-hide."));
        Point? dockedPosition = chrome.TranslatePoint(default, viewport);
        Require(dockedPosition.HasValue && dockedPosition.Value.Y >= viewport.Bounds.Height - 1,
            "Returning to docked controls did not restore their placement outside the media viewport.");
        RequireSingleControlsChoice(viewer);
        Require(overlay.IsEffectivelyEnabled && overlay.IsChecked == false,
            "The single paired control must remain actionable from docked OFF.");
        foreach (string name in new[] { "GalleryClose", "GalleryPrevious", "GalleryNext" })
            Require(Find<Control>(viewer, name).IsEffectivelyVisible, "Docked fallback lost an essential action: " + name);
        await CheckDockedToolsActionAsync(fixture, native);
        Program.CaptureWindow(fixture.Window, "smoke-gallery-feature-docked.png");
        viewer.ConfigurePlayback(docked with { MediaFocus = true });
        await LayoutAsync(fixture.Window);
        Require(focus.IsChecked == true && overlay.IsChecked == false
            && !chrome.GetVisualAncestors().OfType<Control>().Any(parent => parent.Name == "GalleryOverlayFooter"),
            "MediaFocus alone implicitly enabled overlay/auto-hide instead of retaining independent docked controls.");
    }

    private static async Task CheckMixedSlideshowAsync(MainWindow owner, GalleryEntry[] entries)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        await fixture.ShowAsync(entries[0]);
        int index = 0, moves = 0;
        Exception? failure = null;
        Task transition = Task.CompletedTask;
        GalleryVideoPlayer.PlaybackEvidence? ended = null;
        async Task NavigateAsync(int delta)
        {
            try
            {
                Require(delta == 1 && index < entries.Length - 1, "Slideshow requested an unexpected backward/terminal move.");
                if (index == 1)
                {
                    GalleryVideoPlayer player = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
                    ended = await player.InspectPlaybackAsync();
                    Require(ended.State == "Ended" || ended.Length > 0 && ended.Time >= ended.Length - 250,
                        "The mixed slideshow left the real video before its native end.");
                }
                index++;
                viewer.SetPosition($"{index + 1} / {entries.Length}", index > 0, index < entries.Length - 1);
                await viewer.ShowAsync(entries[index], CancellationToken.None);
            }
            catch (Exception exception) { failure = exception; }
        }
        viewer.MoveRequested += delta =>
        {
            moves++;
            if (!transition.IsCompleted) { failure = new InvalidOperationException("Duplicate navigation arrived during the previous media transition."); return; }
            transition = NavigateAsync(delta);
        };
        // The active-window/dialog gate stops real image timers, not just the toggle's rendering.
        Click(Find<Button>(viewer, "GallerySlideshowToggle"));
        Require(Running(viewer), "Explicit Start did not start the selected slideshow.");
        viewer.SetInteractionAvailable(false);
        await HoldAsync(ImageObservation, () => Require(moves == 0, "Unavailable interaction allowed a background slideshow advance."));
        viewer.SetInteractionAvailable(true);
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Manual, 1));
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        Require(!Running(viewer), "Configuring Slideshow mode implicitly resumed the previously blocked run.");
        Click(Find<Button>(viewer, "GallerySlideshowToggle"));
        await UntilAsync(() => failure != null || index == 1 && transition.IsCompleted, "The first ready image never advanced to the real video.");
        Require(failure == null, "Image-to-video transition failed: " + failure);
        GalleryVideoPlayer current = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
        GalleryVideoPlayer.PlaybackEvidence playback = await current.InspectPlaybackAsync();
        await UntilAsync(async () =>
        {
            playback = await current.InspectPlaybackAsync();
            return playback.Time > 100 && (OperatingSystem.IsWindows() ? playback.DisplayedFrames >= 3 : playback.SurfaceFrames >= 3 && playback.SurfaceNonUniform);
        }, "Explicit slideshow Start did not play/decode the real video with normal video autoplay disabled.");
        Require(playback.HasPlayback && !playback.LoopEnabled, "Mixed slideshow enabled contradictory single-video Repeat or has no real playback.");
        Console.WriteLine("SMOKE feature mixed video frames: " + JsonSerializer.Serialize(playback));
        using (MediaNativeInput native = new(fixture.Window))
        {
            // The video transport is retained while the slideshow changes the
            // presentation root. Reveal the auto-hidden transport and settle its
            // layout before resolving the current, hit-testable slider instead of
            // calling Single() on the previous visual snapshot.
            await RevealAutoHiddenTransportAsync(fixture);
            Slider seek = await NativeTargetAsync<Slider>(viewer, "GalleryVideoSeek");
            await native.ClickAsync(seek, await MediaInteractionSmokeHelpers.TrackPointAsync(seek, .10));
            await UntilAsync(async () =>
            {
                var seeking = await current.InspectPlaybackAsync();
                return seeking.State == "Playing" && seeking.Length > 0 && Math.Abs(seeking.Time - seeking.Length * .10) < 1000;
            }, "Playing slideshow seek paused native playback or failed to seek.");
            await native.MoveAsync(viewer, new Point(viewer.Bounds.Width * .45, viewer.Bounds.Height * .30));
            Require(Running(viewer), "Releasing a native seek permanently stopped slideshow navigation.");
            await MediaInteractionSmokeHelpers.HoldStateAsync(current, "Playing", "Running slideshow seek release");
        }
        await UntilAsync(() => failure != null || index == 2 && transition.IsCompleted, "The actual video end never advanced to the last image.");
        Require(failure == null && moves == 2 && ended != null, "Mixed slideshow lost or duplicated an owned video-end transition: " + failure);
        Require(Find<Image>(viewer, "GalleryImage").Source is Bitmap && viewer.CaptureState().Key == entries[2].Key,
            "The real video end did not publish the next verified image.");
        // The last image gets its full display period; stopping at arrival would
        // contradict the controller contract. Then verify it remains terminal.
        await UntilAsync(() => failure != null || moves != 2 || !Running(viewer),
            "The last image did not stop after its display period.");
        await HoldAsync(ImageObservation, () => Require(moves == 2 && failure == null && !Running(viewer),
            "Terminal slideshow image looped, replayed an old callback or left a running toggle."));
        Console.WriteLine("SMOKE feature mixed video native-end evidence: " + JsonSerializer.Serialize(ended));
    }

    private static async Task CheckEdgeHoverAsync(MainWindow owner, GalleryEntry clip)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        var prefs = new GalleryPlaybackPreferences(GalleryPlaybackMode.Slideshow, 1,
            OverlayControls: true, AutoHideControls: true, OverlayPostContext: true);
        viewer.ConfigurePlayback(prefs);
        viewer.SetPosition("1 / 1", false, false);
        await viewer.ShowAsync(clip, CancellationToken.None);
        using MediaNativeInput native = new(fixture.Window);
        Border controls = Find<Border>(viewer, "GalleryOverlayControls");
        Border post = Find<Border>(viewer, "GalleryContext");
        if (Find<Control>(viewer, "GalleryOverlayFallbackNotice").IsEffectivelyVisible)
        {
            // An unsupported native transparency backend must remain usable, not be
            // relabelled as successful edge coverage. Image edge checks still run separately.
            await HoldAsync(TimeSpan.FromMilliseconds(800), () => Require(Visible(controls), "Native fallback hid its docked controls."));
            foreach (string name in new[] { "GalleryClose", "GalleryPrevious", "GalleryNext", "GalleryVideoPlayPause" })
                Require(Find<Control>(viewer, name).IsEffectivelyVisible, "Native fallback lost an essential action: " + name);
            await CheckDockedToolsActionAsync(fixture, native);
            await native.ClickAsync(Find<Button>(viewer, "GalleryVideoPlayPause"));
            GalleryVideoPlayer fallbackPlayer = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
            await UntilAsync(async () => (await fallbackPlayer.InspectPlaybackAsync()).State == "Playing", "Native fallback Play failed.");
            await MediaInteractionSmokeHelpers.HoldStateAsync(fallbackPlayer, "Playing", "Docked native fallback");
            Require(!Running(viewer), "Native fallback Play implicitly started saved Slideshow progression.");
            Console.WriteLine("SMOKE native-video edge controls UNSUPPORTED: actionable docked fallback verified; no edge/transparent-video PASS claimed.");
            return;
        }
        // Windows video chrome can live in VideoView's owned window.
        async Task MoveInPictureAsync(double x, double y, bool verifyDelivery = false)
        {
            Control surface = (Control?)controls.GetVisualAncestors().OfType<NativeVideoOverlayRoot>().FirstOrDefault() ?? viewer;
            Point point = new(surface.Bounds.Width * x, surface.Bounds.Height * y);
            if (!verifyDelivery)
            {
                await native.MoveAsync(surface, point);
                return;
            }
            // Posting a native move can return before the window receives it.
            // A footer that was already hidden cannot prove that the first move arrived.
            PixelPoint expected = surface.PointToScreen(point);
            TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(object? sender, PointerEventArgs e)
            {
                if (e.Pointer.Type != PointerType.Mouse) return;
                PixelPoint actual = surface.PointToScreen(e.GetPosition(surface));
                if (Math.Abs(actual.X - expected.X) <= 1 && Math.Abs(actual.Y - expected.Y) <= 1)
                    arrived.TrySetResult();
            }
            surface.AddHandler(InputElement.PointerMovedEvent, Observe, RoutingStrategies.Tunnel, handledEventsToo: true);
            try
            {
                await native.MoveAsync(surface, point);
                await arrived.Task.WaitAsync(Deadline);
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"The gallery did not receive native motion at {expected}. "
                    + JsonSerializer.Serialize(ObserveEdges()), error);
            }
            finally { surface.RemoveHandler(InputElement.PointerMovedEvent, Observe); }
        }
        Task CenterAsync() => MoveInPictureAsync(.42, .50);
        object ObserveEdges() => new
        {
            viewer = viewer.Bounds.ToString(), body = Find<Grid>(viewer, "GalleryViewport").Bounds.ToString(),
            fields = new[] { "_lastPointerScreen", "_lastIndicatorMotion", "_lastOverlayActivity", "_overlayActivityHeld",
                "_controlsHot", "_postHot", "_pointerInControls", "_overlayHidden", "_keyboardInteraction" }
                .ToDictionary(name => name, name => typeof(GalleryViewer).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(viewer)?.ToString())
        };
        async Task BottomAsync()
        {
            Console.WriteLine("EDGE before move: " + JsonSerializer.Serialize(ObserveEdges()));
            // The edge band receives motion even while the idle handle is transparent to pointer hits.
            // Use its live screen position in the current presentation root.
            Button handle = Find<Button>(viewer, "GalleryControlsEdgeIndicator");
            Control target = handle.IsEffectivelyVisible ? handle : Find<Control>(viewer, "GalleryOverlayFooter");
            await native.MoveAsync(target, requireHitTest: false);
            Console.WriteLine("EDGE after move: " + JsonSerializer.Serialize(ObserveEdges()));
        }
        await LayoutAsync(fixture.Window);
        await MoveInPictureAsync(.42, .50, verifyDelivery: true);
        await UntilAsync(() => !Visible(controls), "A stored automatic overlay did not start collapsed.");
        Button controlsHint = RequireEdgeIndicator(viewer, "GalleryControlsEdgeIndicator");
        Button postIndicator = RequireEdgeIndicator(viewer, "GalleryPostEdgeIndicator");
        Require(!Visible(post), "Post overlay was visible before its right-edge activation.");
        bool CenterMotionVisible() => Visible(controls)
            && !controlsHint.IsEffectivelyVisible && !controlsHint.IsHitTestVisible
            && MediaInteractionSmokeHelpers.EdgeHintVisible(postIndicator);
        bool CenterMotionHidden() => !Visible(controls)
            && !MediaInteractionSmokeHelpers.EdgeHintVisible(controlsHint)
            && !MediaInteractionSmokeHelpers.EdgeHintVisible(postIndicator);
        await MoveInPictureAsync(.50, .50, verifyDelivery: true);
        await UntilAsync(CenterMotionVisible, "Actual center motion did not show the footer, remove its reveal target and show the post hint.");
        Require(!Visible(post), "Center motion opened the post panel.");
        Program.CaptureWindow(fixture.Window, "smoke-gallery-edge-motion-hints.png");
        await Program.WaitUntilAsync(CenterMotionHidden, Deadline, () => "Center-motion controls/hint did not expire after native pointer idle: "
            + JsonSerializer.Serialize(new
            {
                footer = Visible(controls), controlsHint = MediaInteractionSmokeHelpers.EdgeHintVisible(controlsHint),
                postHint = MediaInteractionSmokeHelpers.EdgeHintVisible(postIndicator), edges = ObserveEdges()
            }));
        await HoldAsync(TimeSpan.FromMilliseconds(1600), () => Require(CenterMotionHidden()
            && !Visible(controls) && !Visible(post), "Stationary timer ticks revived controls or opened panels."));
        Program.CaptureWindow(fixture.Window, "smoke-gallery-edge-idle-hints.png");
        await MoveInPictureAsync(.45, .55, verifyDelivery: true);
        await UntilAsync(CenterMotionVisible, "New native center motion did not reveal the footer and post hint with the controls target removed.");
        Require(!Visible(post), "Renewing center motion opened the post panel.");
        Console.WriteLine("SMOKE edge hint lifecycle PASS: native center motion reveals the footer and post hint, with the controls target removed; idle hides the footer until fresh motion.");
        await BottomAsync();
        await UntilAsync(() => Visible(controls), "Bottom-edge hover did not reveal transport.");
        await native.ClickAsync(Find<Button>(viewer, "GallerySlideshowToggle"));
        await UntilAsync(() => Running(viewer), "Native pointer click did not start slideshow.");
        GalleryVideoPlayer player = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
        await UntilAsync(async () => (await player.InspectPlaybackAsync()).State == "Playing",
            "Explicit Start failed to start the native video.");
        await CenterAsync();
        await UntilAsync(() => !Visible(controls), "Mouse focus on slideshow Start pinned the controls open.");
        Require(Running(viewer), "Hiding transport stopped a running slideshow.");
        await native.MoveAsync(viewer, new Point(viewer.Bounds.Width * .35, viewer.Bounds.Height * .35));
        await HoldAsync(TimeSpan.FromMilliseconds(700), () => Require(Running(viewer),
            "Movement in the middle of the media paused playback.")); // it shows the controls now; they collapse again when the mouse is idle
        await UntilAsync(() => !Visible(controls), "The controls did not hide again after mouse motion in the middle.");
        Program.CaptureWindow(fixture.Window, "smoke-gallery-edge-slideshow-hidden.png");
        await BottomAsync();
        await UntilAsync(() => Visible(controls), "Bottom edge did not reopen the controls.");
        // Reset near the beginning using the actual timeline: this also proves seek release
        // preserves both native Playing and eventual slideshow advancement (mixed test above).
        Slider seek = Find<Slider>(viewer, "GalleryVideoSeek");
        await native.ClickAsync(seek, await MediaInteractionSmokeHelpers.TrackPointAsync(seek, .05));
        await UntilAsync(async () =>
        {
            var state = await player.InspectPlaybackAsync();
            return state.State == "Playing" && state.Length > 0 && Math.Abs(state.Time - state.Length * .05) < 1000;
        }, "Edge transport seek changed native Playing intent.");
        foreach (string name in new[] { "GalleryVideoVolume", "GalleryVideoMenu" })
        {
            // Transport actions (including the player menu that houses Repeat) can move
            // between the dock and the overlay root. Keep the enabled transport as the
            // strict native target, then calculate the named action's point from that
            // same current transport instance. This avoids pairing a stale child control
            // with a newly transferred presentation.
            await native.MoveAsync(
                () => NativeTargetAsync<Border>(viewer, "GalleryVideoTransport"),
                currentTransport =>
                {
                    Control currentAction = currentTransport.GetVisualDescendants().OfType<Control>()
                        .Single(control => control.Name == name);
                    return Task.FromResult<Point?>(currentAction.TranslatePoint(
                        new Point(currentAction.Bounds.Width / 2, currentAction.Bounds.Height / 2), currentTransport)
                        ?? throw new ArgumentException("Gallery transport action has no current transport transform.", nameof(name)));
                });
            await HoldAsync(TimeSpan.FromMilliseconds(700), () => Require(Visible(controls) && !Visible(post)
                && !viewer.CaptureState().ContextOpen && Running(viewer),
                "Hovering bottom transport leaked into right-post reveal or stopped slideshow: " + name));
        }
        Slider volume = Find<Slider>(viewer, "GalleryVideoVolume");
        var volumeEvidence = await player.InspectPlaybackAsync();
        if (Environment.GetEnvironmentVariable("MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO") == "1")
            Require(volumeEvidence.AudioAvailable && volumeEvidence.AudioTracks > 0 && volumeEvidence.PlayedAudioBuffers > 0,
                "MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO=1 requires actual available audio, an audio track and played audio buffers before edge volume branch selection.");
        if (!volumeEvidence.AudioAvailable)
        {
            bool ProvesNativeUnavailable(GalleryVideoPlayer.PlaybackEvidence sample) =>
                sample.HasPlayback && !sample.AudioAvailable && sample.AudioTracks > 0
                && (sample.Volume < 0 || (sample.DecodedAudio > 0 && sample.PlayedAudioBuffers == 0));
            var selection = viewer.CaptureState();
            bool running = Running(viewer), postVisible = Visible(post);
            int volumeContextWrites = 0;
            void VolumeContextChanged(bool _) => volumeContextWrites++;
            viewer.ContextOpenChanged += VolumeContextChanged;
            try
            {
                ToggleButton mute = Find<ToggleButton>(viewer, "GalleryVideoMute");
                Require(ProvesNativeUnavailable(volumeEvidence) && volumeEvidence.State == "Playing"
                    && !volume.IsEffectivelyEnabled && !mute.IsEffectivelyEnabled && !player.CanAdjustVolume,
                    "Native no-output edge check requires disabled controls and actual unavailable evidence.");
                // Re-enter the current speaker before resolving the disabled popup
                // slider. This remains real native motion and strict hit-test
                // admission; the production host refresh above handles the case
                // where a cross-root move retained the pointer over the speaker.
                await native.MoveAsync(() => CurrentNamedTargetAsync<Control>(viewer, "GalleryVideoVolumeHost"));
                await native.MoveAsync(
                    () => CurrentNamedTargetAsync<Slider>(viewer, "GalleryVideoVolume"),
                    current => Task.FromResult((Point?)MediaInteractionSmokeHelpers.TrackPoint(current, .60)),
                    requireEnabled: false, requireHitTest: false);
                await native.ButtonAsync(true);
                await native.ButtonAsync(false);
                await MediaInteractionSmokeHelpers.HoldStateAsync(player, "Playing", "Disabled bottom-edge volume interaction");
                var after = await player.InspectPlaybackAsync();
                Require(ProvesNativeUnavailable(after) && after.Volume == volumeEvidence.Volume
                    && after.Muted == volumeEvidence.Muted && after.State == volumeEvidence.State
                    && viewer.CaptureState().PostId == selection.PostId
                    && viewer.CaptureState().Key == selection.Key && viewer.CaptureState().AttachmentPosition == selection.AttachmentPosition && Running(viewer) == running
                    && viewer.CaptureState().ContextOpen == selection.ContextOpen && Visible(post) == postVisible
                    && volumeContextWrites == 0 && !volume.IsEffectivelyEnabled && !mute.IsEffectivelyEnabled && !player.CanAdjustVolume,
                    "Disabled edge volume pointer changed native volume/mute/state, selection, slideshow or context.");
                Console.WriteLine("SMOKE coverage-limit edge volume: native output unavailable; volume editing/focus NOT exercised; physical disabled-pointer invariance verified. Evidence: "
                    + JsonSerializer.Serialize(new { before = volumeEvidence, after }));
            }
            finally { viewer.ContextOpenChanged -= VolumeContextChanged; }
        }
        else
        {
            await NativeSliderClickAsync(native, viewer, "GalleryVideoVolume", .60);
        }
        await MediaInteractionSmokeHelpers.HoldStateAsync(player, "Playing", "Bottom-edge volume interaction");
        Require(Running(viewer) && !Visible(post) && !viewer.CaptureState().ContextOpen,
            "Bottom volume interaction opened right post or stopped automatic advancement.");
        if (volumeEvidence.AudioAvailable)
            Console.WriteLine("SMOKE functional-audio-positive edge volume: " + JsonSerializer.Serialize(new
            { before = volumeEvidence, after = await player.InspectPlaybackAsync() }));
        await native.MoveAsync(controls);
        await HoldAsync(TimeSpan.FromMilliseconds(800), () => Require(Visible(controls), "Controls collapsed while pointer was inside them."));
        Button pause = Find<Button>(viewer, "GallerySlideshowToggle");
        await native.MoveAsync(pause);
        await native.ButtonAsync(true);
        try
        {
            await CenterAsync();
            await HoldAsync(TimeSpan.FromMilliseconds(700), () => Require(Visible(controls), "Active pointer capture allowed controls to collapse."));
        }
        finally { await native.ButtonAsync(false); }
        await UntilAsync(() => !Visible(controls), "Cancelled pointer gesture left controls pinned.");
        await BottomAsync();
        await UntilAsync(() => Visible(controls), "Transport did not recover after pointer-capture release.");
        int contextWrites = 0, preferenceWrites = 0;
        viewer.ContextOpenChanged += _ => contextWrites++;
        viewer.PlaybackPreferencesChanged += _ => preferenceWrites++;
        // The normal decorated Window owns an outer resize border. Test inside the
        // gallery's 24-DIP edge strip, not on the native resize chrome over its last pixels.
        Point rightPoint = new(viewer.Bounds.Width - 12, viewer.Bounds.Height * .25);
        PixelPoint rightPixel = viewer.PointToScreen(rightPoint);
        Console.WriteLine("EDGE right target: " + JsonSerializer.Serialize(new {
            rightPoint = rightPoint.ToString(), rightPixel = rightPixel.ToString(), window = fixture.Window.ClientSize.ToString(),
            hit = (fixture.Window.InputHitTest(fixture.Window.PointToClient(rightPixel)) as Control)?.GetType().Name,
            hitName = (fixture.Window.InputHitTest(fixture.Window.PointToClient(rightPixel)) as Control)?.Name,
            roots = new[] { "_body", "_visualRoot" }.ToDictionary(name => name,
                name => ((Control)typeof(GalleryViewer).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(viewer)!).Bounds.ToString()) }));
        await native.MoveAsync(viewer, rightPoint);
        Console.WriteLine("EDGE after right: " + JsonSerializer.Serialize(ObserveEdges()));
        await UntilAsync(() => Visible(post) && viewer.CaptureState().ContextOpen, "Right edge did not reveal captured post context.");
        await MediaInteractionSmokeHelpers.HoldStateAsync(player, "Playing", "Reading right-edge post");
        await native.MoveAsync(post, new Point(post.Bounds.Width / 2, Math.Min(80, post.Bounds.Height / 2)));
        await HoldAsync(TimeSpan.FromMilliseconds(700), () => Require(Visible(post), "Hover-opened post collapsed while being read."));
        Require(!Running(viewer), "Reading the hover post did not pause automatic progression.");
        Program.CaptureWindow(fixture.Window, "smoke-gallery-edge-post-open.png");
        await CenterAsync();
        await UntilAsync(() => !Visible(post) && !viewer.CaptureState().ContextOpen, "Post overlay did not collapse after leaving its area.");
        Require(contextWrites == 0 && preferenceWrites == 0, "Hover changed persisted gallery/context preferences.");
        Require(!Running(viewer), "Leaving the post overlay automatically resumed slideshow.");
        postIndicator = RequireEdgeIndicator(viewer, "GalleryPostEdgeIndicator");
        using var migrationTrace = new ShellGalleryLayoutTrace(fixture.Window, viewer);
        migrationTrace.Record("before post-indicator focus/Space");
        Require(postIndicator.Focus(NavigationMethod.Tab), "Post edge indicator is not keyboard focusable.");
        await native.KeyAsync(MediaNativeInput.Space);
        await UntilAsync(() => Visible(post) && viewer.CaptureState().ContextOpen,
            "Keyboard activation of post edge indicator did not expose readable post context.");
        Require(!Running(viewer), "Keyboard post activation resumed automatic progression.");
        // Dismiss by native Escape before the independent explicit context-open tests below.
        int nativeShellRequests = fixture.NativeShellKeyRequests;
        migrationTrace.Record("before post Escape");
        await native.KeyAsync(MediaNativeInput.Escape);
        migrationTrace.Record("after post Escape");
        Require(!viewer.CaptureState().ContextOpen, "Post-indicator Escape did not dismiss the active post.");
        if (OperatingSystem.IsWindows())
            Require(fixture.NativeShellKeyRequests == nativeShellRequests + 1,
                "Native post Escape did not cross the existing gallery-to-shell host boundary exactly once.");
        contextWrites = 0; // Explicit keyboard choices may persist; hover-only checks above must not.
        migrationTrace.Record("before disable controls overlay");
        viewer.ConfigurePlayback(prefs.WithControlsOverlay(false));
        migrationTrace.Record("after disable controls overlay");
        // Cross-presentation placement intentionally leaves the current event/layout
        // stack before draining the old manager. Do not activate chrome still inside
        // the just-hidden source footer in the same synchronous ConfigurePlayback call.
        await LayoutAsync(fixture.Window); // lower-priority barrier after placement, not a timed retry
        Button dockedContext = Find<Button>(viewer, "GalleryToggleContext");
        Require(ReferenceEquals(TopLevel.GetTopLevel(dockedContext), fixture.Window)
            && ReferenceEquals(TopLevel.GetTopLevel(player.TransportControl), fixture.Window),
            "Docked context and transport did not migrate to their actual main presentation.");
        migrationTrace.Record("after docked placement barrier");
        Click(dockedContext);
        migrationTrace.Record("after docked explicit context open");
        await CenterAsync();
        await HoldAsync(TimeSpan.FromMilliseconds(800), () => Require(Visible(post), "Explicitly opened post context was treated as transient hover."));
        Click(Find<Button>(viewer, "GalleryToggleContext"));
        Require(contextWrites == 2, "Explicit context choices did not retain their existing preference semantics.");
        migrationTrace.Record("before enable controls overlay");
        viewer.ConfigurePlayback(prefs);
        migrationTrace.Record("after enable controls overlay");
        viewer.Focus(); await CenterAsync();
        await UntilAsync(() => !Visible(controls), "Controls did not return to edge-auto mode.");
        viewer.SetLoadingNotice("Synthetic loading notice");
        await HoldAsync(TimeSpan.FromMilliseconds(650), () => Require(!Visible(controls), "Normal loading revealed hidden transport."));
        bool wasRunning = Running(viewer);
        int reports = 0;
        void Report(GalleryDiagnosticNotice notice) { if (notice.Operation == "notice") reports++; }
        viewer.DiagnosticNotice += Report;
        viewer.SetNotice("Synthetic source notification");
        Require(reports == 1 && Running(viewer) == wasRunning && !Visible(controls),
            "Pure source notification changed progression or revealed hidden controls.");
        viewer.DiagnosticNotice -= Report;
        // Actual codec/integrity failure coverage is separate in GalleryErrorInteractionChecks.
        await HoldAsync(TimeSpan.FromMilliseconds(650), () => Require(!Visible(controls), "Notification pinned controls."));
        Console.WriteLine("SMOKE edge panels PASS: " + JsonSerializer.Serialize(new
        { backend = native.Backend, scale = fixture.Window.RenderScaling, centerRevealsWithoutControlsHint = true,
            slideshowPointerFocusDoesNotPin = true, bottomReveals = true, rightPostReveals = true, hoverPreferenceWrites = preferenceWrites }));
    }

    private static async Task CheckRepeatSwitchKeepsPlaybackAsync(MainWindow owner, GalleryEntry clip)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        await viewer.ShowAsync(clip, CancellationToken.None);
        // Video startup can outlive the overlay idle timer on slower native hosts.
        // Reveal the production transport and focus the current action before Space/click.
        await RevealAutoHiddenTransportAsync(fixture);
        Button slideshow = await KeyboardReachableSlideshowActionAsync(fixture);
        Click(slideshow);
        GalleryVideoPlayer player = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
        await UntilAsync(async () => (await player.InspectPlaybackAsync()).Time > 250,
            "The video did not start before the repeat-mode transition.");
        player.ToggleLoop();
        GalleryVideoPlayer.PlaybackEvidence state = await player.InspectPlaybackAsync();
        Require(state.LoopEnabled && state.State == "Playing" && !Running(viewer),
            "Enabling Repeat during a running slideshow paused the current video or kept contradictory automatic navigation.");
        await HoldAsync(TimeSpan.FromMilliseconds(300), () => Require(!Running(viewer),
            "Repeat unexpectedly restarted slideshow navigation."));
        state = await player.InspectPlaybackAsync();
        Require(state.State == "Playing" && state.LoopEnabled, "A delayed mode-change callback paused Repeat playback.");
        Console.WriteLine("SMOKE feature repeat switch: preference changes stop slideshow navigation without pausing the current video.");
    }

    private static async Task CheckDecodeFailureStopsAsync(MainWindow owner, string directory, GalleryEntry image)
    {
        GalleryEntry invalid = await AssetAsync(directory, "invalid-video", "invalid.webm",
            System.Text.Encoding.UTF8.GetBytes("verified fixture bytes that are not a video"));
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        await fixture.ShowAsync(image);
        int moves = 0;
        Exception? failure = null;
        Task transition = Task.CompletedTask;
        async Task NavigateAsync()
        {
            try
            {
                viewer.SetPosition("2 / 3", true, true);
                await viewer.ShowAsync(invalid, CancellationToken.None);
            }
            catch (Exception error) { failure = error; }
        }
        viewer.MoveRequested += delta =>
        {
            moves++;
            if (moves != 1 || delta != 1) { failure = new InvalidOperationException("Decode failure advanced beyond its current media."); return; }
            transition = NavigateAsync();
        };
        Click(Find<Button>(viewer, "GallerySlideshowToggle"));
        await UntilAsync(() => failure != null || moves == 1 && transition.IsCompleted && !Running(viewer)
            && !Find<Button>(viewer, "GallerySlideshowToggle").IsEnabled,
            "A verified but undecodable video did not stop the running slideshow.");
        Require(failure == null, "Invalid-video transition failed outside the player failure surface: " + failure);
        await HoldAsync(ImageObservation, () => Require(moves == 1 && !Running(viewer),
            "A decode failure was silently skipped or automatically restarted."));
        Console.WriteLine("SMOKE feature decode failure: verified invalid video stops progression and keeps the error actionable.");
    }

    private static async Task CheckStartAfterEndedAsync(MainWindow owner, GalleryEntry clip, GalleryEntry nextImage)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Manual, 1));
        viewer.SetPosition("1 / 2", false, true);
        await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
        GalleryVideoPlayer player = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
        int nativeEnds = 0, moves = 0;
        player.PlaybackEnded += () => nativeEnds++;
        viewer.MoveRequested += _ => moves++;
        await player.PlayAsync().WaitAsync(Deadline);
        GalleryVideoPlayer.PlaybackEvidence original = await player.InspectPlaybackAsync();
        await UntilAsync(async () =>
        {
            original = await player.InspectPlaybackAsync();
            return original.HasPlayback && original.Time > 100 && (OperatingSystem.IsWindows() ? original.DisplayedFrames >= 3 : original.SurfaceFrames >= 3 && original.SurfaceNonUniform);
        }, "Replay fixture did not present real decoded frames during its initial manual playback.");
        await UntilAsync(() => nativeEnds == 1, "The manual replay fixture never reached its real native end.");
        original = await player.InspectPlaybackAsync();
        Require(original.State == "Ended" && original.Length > 500 && moves == 0,
            "Manual video end unexpectedly navigated or was not actually terminal before replay.");
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        await HoldAsync(ImageObservation, () => Require(!Running(viewer) && moves == 0 && nativeEnds == 1,
            "Configuring Slideshow consumed an already-ended video or started replay without an explicit request."));

        GalleryVideoPlayer.PlaybackEvidence configured = await player.InspectPlaybackAsync();
        Require(configured.State == "Ended" && !Running(viewer),
            "Applying Slideshow mode restarted the actual ended video even though no Start action was requested.");
        Task transition = Task.CompletedTask;
        Exception? failure = null;
        async Task ShowNextAsync(int delta)
        {
            try
            {
                // Viewer subscribed first: let the same native Ended delivery reach our
                // observer before asserting its count or disposing the ended player.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(delta == 1 && moves == 1 && nativeEnds == 2,
                    "Start-after-ended consumed the old end, duplicated navigation or advanced before the replay's real end.");
                viewer.SetPosition("2 / 2", true, false);
                await viewer.ShowAsync(nextImage, CancellationToken.None);
            }
            catch (Exception exception) { failure = exception; }
        }
        viewer.MoveRequested += delta => transition = ShowNextAsync(delta);
        // After the ended video the auto-hidden transport is no longer a visible
        // keyboard target. Opening More is the stable way to reveal it before
        // resolving the current toolbar action.
        await RevealAutoHiddenTransportAsync(fixture);
        Button currentAction = await KeyboardReachableSlideshowActionAsync(fixture);
        Click(currentAction);
        Require(Running(viewer), "Explicit Start after an ended video failed to create a runnable replay generation.");
        GalleryVideoPlayer.PlaybackEvidence replay = await player.InspectPlaybackAsync();
        await UntilAsync(async () =>
        {
            replay = await player.InspectPlaybackAsync();
            return replay.State == "Playing" && replay.Time > 100 && replay.Time < original.Length - 500
                && (OperatingSystem.IsWindows() ? replay.DisplayedFrames >= 3 : replay.SurfaceFrames >= 3 && replay.SurfaceNonUniform);
        }, "Explicit Start after end did not replay actual video frames from a new playback generation.");
        Require(moves == 0 && nativeEnds == 1 && !replay.LoopEnabled,
            "The prior terminal callback was replayed as a Next or single-video Repeat was enabled.");
        await UntilAsync(() => failure != null || moves == 1 && transition.IsCompleted,
            "Replayed video end did not advance exactly once to the next image.");
        Require(failure == null && nativeEnds == 2 && viewer.CaptureState().Key == nextImage.Key
            && Find<Image>(viewer, "GalleryImage").Source is Bitmap,
            "Explicit replay did not complete the new real video-end/image transition: " + failure);
        await UntilAsync(() => moves != 1 || nativeEnds != 2 || !Running(viewer),
            "The replay successor did not stop after its image display period.");
        await HoldAsync(ImageObservation, () => Require(moves == 1 && nativeEnds == 2 && !Running(viewer),
            "Replay completion left an active terminal slideshow or delivered a stale duplicate end."));
        Console.WriteLine("SMOKE feature start-after-ended: " + JsonSerializer.Serialize(new
        { nativeEnds, moves, original, configured, replay }));
    }

    private static void AssertChoices(GalleryViewer viewer, GalleryPlaybackPreferences preferences)
    {
        Require(MediaInteractionSmokeHelpers.PlaybackChoice(viewer, preferences.Mode)?.IsChecked == true
            && (viewer.GalleryView.EditorOf("gallery.view.repeat") as ToggleSwitch)?.IsChecked == preferences.VideoRepeat,
            "Recreated viewer lost its saved playback mode or repeat choice.");
        foreach ((string name, bool expected) in new[] {
            ("GalleryToolsToggle", preferences.MediaFocus), ("GalleryOverlayToggle", preferences.OverlayControls),
            ("GalleryPostOverlayToggle", preferences.OverlayPostContext) })
            Require(Find<ToggleButton>(viewer, name).IsChecked == expected, "Recreated viewer lost preference: " + name);
        Require(preferences.OverlayControls == preferences.AutoHideControls, "Stored controls preferences are not a normalized pair.");
        RequireSingleControlsChoice(viewer);
    }
    private static Button RequireEdgeIndicator(GalleryViewer viewer, string name)
    {
        Button indicator = Find<Button>(viewer, name);
        MediaInteractionSmokeHelpers.RequireBorderlessEdgeTarget(indicator);
        Require(Visible(indicator) && indicator.IsEffectivelyEnabled && indicator.Focusable
            && indicator.Bounds.Width >= 24 && indicator.Bounds.Height >= 24
            && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(indicator)),
            "Collapsed overlay has no discoverable, named keyboard target (minimum 24 DIP): " + name);
        MediaInteractionSmokeHelpers.RequireEdgeTargetWithinViewer(indicator, viewer);
        return indicator;
    }
    private static void RequireSingleControlsChoice(GalleryViewer viewer)
    {
        ToggleButton overlay = Find<ToggleButton>(viewer, "GalleryOverlayToggle");
        // Structural check also runs with remembered MediaFocus=true: both the parent
        // chrome and individual secondary tools may intentionally be collapsed. Native
        // shortcut and expanded-toolbar checks elsewhere establish actual reachability.
        Require(overlay.IsEnabled && overlay.Focusable
            && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(overlay)),
            "The single controls-overlay/auto-hide choice is not exposed, actionable and accessibly named.");
        Require(!viewer.GetGalleryVisualDescendants().OfType<Control>().Any(c => c.Name == "GalleryAutoHideToggle" && c.IsVisible),
            "Gallery still exposes two independent controls-overlay/auto-hide choices.");
    }
    private static bool Running(GalleryViewer viewer) => Find<ToggleButton>(viewer, "GallerySlideshowToggle").IsChecked == true;
    private static bool Visible(Control control) => control.IsEffectivelyVisible && control.Opacity > .01;
    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void SendKey(Control control, Key key)
    {
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = control });
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = control });
    }
    private static void Click(Button button)
    {
        Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focus(NavigationMethod.Tab),
            "Feature action is not visibly keyboard reachable: " + button.Name);
        SendKey(button, Key.Space); // Ordinary Button/ToggleButton activation, including its checked state.
    }
    private static async Task<Button> FocusToolsActionAsync(Fixture fixture, MediaNativeInput native)
    {
        GalleryViewer viewer = fixture.Viewer;
        const string command = "gallery.tools-toggle";
        await LayoutAsync(fixture.Window);
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Button toolbar = Find<Button>(viewer, "GalleryToolsToggle");
        Button row = viewer.OverflowItems.Single(button => AutomationProperties.GetAutomationId(button) == command);
        bool inOverflow = row.IsVisible;
        string Describe() => JsonSerializer.Serialize(new
        {
            viewer = viewer.Bounds.ToString(), viewer.ControlsHiddenNow, viewer.IsOverflowOpen, inOverflow,
            docked = !chrome.GetVisualAncestors().OfType<Control>()
                .Any(parent => parent.Name == "GalleryOverlayFooter"),
            toolbar = MediaInteractionSmokeHelpers.DescribeTarget(toolbar),
            row = MediaInteractionSmokeHelpers.DescribeTarget(row),
            focus = (fixture.Window.FocusManager?.GetFocusedElement() as Control)?.Name
        });
        Console.WriteLine("SMOKE gallery tools before activation " + Describe());
        Button action = toolbar;
        if (inOverflow)
        {
            Require(!toolbar.IsVisible, "The tools action appears both on the toolbar and in More.");
            if (!viewer.IsOverflowOpen)
            {
                Button more = await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer, () => viewer.OverflowButton,
                    "Gallery More was not reachable for the tools action.");
                await native.ClickButtonAsync(more);
            }
            await Program.WaitUntilAsync(() =>
            {
                if (!viewer.IsOverflowOpen || !row.IsAttachedToVisualTree()
                    || TopLevel.GetTopLevel(row) is not { } root
                    || !ReferenceEquals(root, TopLevel.GetTopLevel(viewer.OverflowMenuContent))) return false;
                MediaInteractionSmokeHelpers.BringOverflowTargetIntoView(viewer, row);
                return MediaInteractionSmokeHelpers.IsPointerTargetReady(row);
            }, () => "The tools action did not become a native hit target in More: " + Describe());
            action = row;
        }
        else
        {
            if (viewer.IsOverflowOpen)
            {
                viewer.SetOverflowOpen(false);
                await UntilAsync(() => !viewer.IsOverflowOpen, "The playback menu obscures the toolbar toggle.");
            }
            await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer, toolbar,
                "The toolbar tools action was not reachable.");
        }
        await Program.WaitUntilAsync(() => Visible(action) && action.IsEffectivelyEnabled && action.Focusable
            && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(action))
            && action.Focus(NavigationMethod.Tab) && action.IsKeyboardFocusWithin,
            () => "The tools action was not visibly keyboard reachable: " + Describe());
        Console.WriteLine("SMOKE gallery tools focused " + Describe());
        return action;
    }

    private static async Task CheckDockedToolsActionAsync(Fixture fixture, MediaNativeInput native)
    {
        await FocusToolsActionAsync(fixture, native);
        if (!fixture.Viewer.IsOverflowOpen) return;
        fixture.Viewer.SetOverflowOpen(false);
        await UntilAsync(() => !fixture.Viewer.IsOverflowOpen, "The docked tools menu did not close after checking focus.");
    }

    private static async Task RevealAutoHiddenTransportAsync(Fixture fixture)
    {
        GalleryViewer viewer = fixture.Viewer;
        // More is the production entry point that reveals auto-hidden transport. Close
        // its popup before resolving a toolbar target: an open popup intentionally gates
        // slideshow navigation and can leave the old presentation root hit-testable.
        viewer.SetOverflowOpen(true);
        await UntilAsync(() => viewer.IsOverflowOpen,
            "Playback controls overflow menu did not open while revealing auto-hidden transport.");
        viewer.SetOverflowOpen(false);
        await UntilAsync(() => !viewer.IsOverflowOpen,
            "Playback controls overflow menu did not close after revealing auto-hidden transport.");
        await LayoutAsync(fixture.Window);
    }
    private static async Task<Button> KeyboardReachableSlideshowActionAsync(Fixture fixture)
    {
        Button? action = null;
        await UntilAsync(async () =>
        {
            await LayoutAsync(fixture.Window);
            action = fixture.Viewer.SlideshowSplit.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == "GallerySlideshowToggle");
            return action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && action.IsAttachedToVisualTree()
                && action.Focus(NavigationMethod.Tab)
                && action.IsKeyboardFocusWithin;
        }, "Slideshow action did not become keyboard reachable after layout settled.");
        return action!;
    }
    private static async Task LayoutAsync(Window window) => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    private static async Task HoldAsync(TimeSpan duration, Action assertion)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        do { assertion(); await Task.Delay(25); } while (elapsed.Elapsed < duration);
        assertion();
    }
    private static Task UntilAsync(Func<bool> condition, string message) => UntilAsync(() => Task.FromResult(condition()), message);
    private static async Task UntilAsync(Func<Task<bool>> condition, string message)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (!await condition())
        {
            if (elapsed.Elapsed > Deadline) throw new TimeoutException(message);
            await Task.Delay(25);
        }
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class Fixture : IAsyncDisposable
    {
        internal GalleryViewer Viewer { get; } = new();
        internal Window Window { get; }
        internal int Decodes { get; private set; }
        internal int NativeShellKeyRequests { get; private set; }
        internal Fixture(MainWindow owner)
        {
            Viewer.Configure(contextOpen: false, showShortcutHelp: true, videoAutoplay: false, videoStartMuted: true, videoVolume: 0);
            Viewer.DecodeImageAsync = async (entry, request, token) =>
            { Decodes++; return await GalleryImageDecoder.DecodeAsync(entry, request, token); };
            Window = new Window { Width = 1000, Height = 700, MinWidth = 640, MinHeight = 480,
                Content = Viewer, Title = "Isolated gallery playback feature fixture" };
            // This owned fixture bypasses MainWindow's normal Escape hierarchy. Supply
            // only that host boundary: popups retain their first Escape, then the
            // existing production dismiss operation handles the viewer's own panels.
            void HostEscape(object? sender, KeyEventArgs e)
            {
                Control keyRoot = e.Source is Visual source ? (Control?)TopLevel.GetTopLevel(source) ?? Window : Window;
                if (!e.Handled && !ShortcutService.IsCapturing && e.Key == Key.Escape
                    && e.KeyModifiers == KeyModifiers.None && !CommandRouter.HasOpenPopup(Window)
                    && !CommandRouter.HasOpenPopup(keyRoot) && Viewer.TryDismissOverlay()) e.Handled = true;
            }
            Window.AddHandler(InputElement.KeyDownEvent, HostEscape, RoutingStrategies.Tunnel);
            // Match MainWindow's existing host subscription as well: on Windows,
            // the focused post lives in VideoView's separate native overlay root,
            // whose events cannot tunnel through this fixture Window.
            Viewer.ShellKeyRequested += (sender, e) =>
            {
                NativeShellKeyRequests++;
                HostEscape(sender, e);
            };
            Window.Show(owner);
            Window.Activate();
        }
        internal async Task ReadyAsync()
        {
            await UntilAsync(() => Window.IsActive && Viewer.Bounds.Width > 500
                && Find<Grid>(Viewer, "GalleryViewport").Bounds.Height > 100, "Owned feature window did not become ready on the isolated harness display.");
            Viewer.SetInteractionAvailable(true);
            Viewer.SetPosition("1 / 3", true, true);
        }
        internal async Task ShowAsync(GalleryEntry entry)
        {
            await Viewer.ShowAsync(entry, CancellationToken.None).WaitAsync(Deadline);
            await UntilAsync(() => Find<Image>(Viewer, "GalleryImage").Source is Bitmap, "The verified image never became visible.");
            await LayoutAsync(Window);
        }
        public async ValueTask DisposeAsync()
        {
            // Terminal cleanup must not restore controls from an owned native
            // overlay into this still-attached root. That can leave queued arrange
            // work owned by the old LayoutManager on Windows.
            Control[] externalControls = Viewer.GetGalleryVisualDescendants().OfType<Control>()
                .Where(control => control.Name is "GalleryOverlayFooter" or "GalleryOverlayControls"
                    or "GalleryOverlayInfo" or "GalleryContext" or "GalleryShortcutHelp"
                    or "GalleryVideoTransport")
                .Where(control => TopLevel.GetTopLevel(control) is { } root && !ReferenceEquals(root, Window))
                .Distinct().ToArray();
            int retiredHostAttachments = 0;
            void Attached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args)
            {
                if (sender is Control control && ReferenceEquals(TopLevel.GetTopLevel(control), Window))
                    retiredHostAttachments++;
            }
            foreach (Control control in externalControls) control.AttachedToVisualTree += Attached;
            Console.WriteLine($"SMOKE gallery fixture terminal stop begin: externalControls={externalControls.Length}");
            GalleryVideoPlayer? diagnosticPlayer = Viewer.GetVisualDescendants().OfType<GalleryVideoPlayer>().FirstOrDefault();
            int samples = 0;
            using var cleanupTimer = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_CLEANUP_TRACE") != "1"
                ? null : new Timer(_ =>
                {
                    if (Interlocked.Increment(ref samples) <= 6)
                        Console.WriteLine("SMOKE gallery fixture cleanup ownership "
                            + JsonSerializer.Serialize(diagnosticPlayer?.InspectPlaybackLifecycle()));
                }, null, 5000, 5000);
            try
            {
                // Actual cleanup is awaited before closing the owned native window or deleting files.
                await Viewer.StopAsync();
                Console.WriteLine("SMOKE gallery fixture owner stop returned");
                Require(retiredHostAttachments == 0,
                    "Terminal gallery retirement moved native overlay controls back into the host root.");
                await LayoutAsync(Window);
                Console.WriteLine("SMOKE gallery fixture terminal stop complete: no cross-root restoration");
            }
            finally
            {
                foreach (Control control in externalControls) control.AttachedToVisualTree -= Attached;
            }
            Window.Content = null;
            Window.Close();
        }
    }

    private static async Task<GalleryEntry> ImageAsync(string directory, string name, SKColor color)
    {
        using SKBitmap bitmap = new(320, 180);
        using (SKCanvas canvas = new(bitmap))
        {
            canvas.Clear(color);
            using SKPaint pen = new() { Color = SKColors.White, StrokeWidth = 3 };
            canvas.DrawLine(0, 0, 320, 180, pen);
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return await AssetAsync(directory, name, name + ".png", png.ToArray());
    }
    private static async Task<GalleryEntry> AssetAsync(string parent, string name, string fileName, byte[] bytes)
    {
        string directory = Path.Combine(parent, name);
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, fileName), bytes);
        object record = new { MediaIdentifier = name, SourceUrl = "https://offline.invalid/" + fileName, FileName = fileName,
            Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes)) };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        { Version = 1, Entries = new Dictionary<string, object> { [fileName] = record } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = manifest.GetPage().Single();
        return new(new GalleryAssetKey(new ResourceId("4chan", "g", "feature-fixture"), directory, asset.AssetId), manifest, asset,
            new CapturedPost(name, 0, PostFieldPresence.Html, Html: "<p>Synthetic playback feature fixture</p>"), null, false, false);
    }
}
