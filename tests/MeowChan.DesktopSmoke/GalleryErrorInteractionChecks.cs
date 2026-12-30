using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using System.Text.Json;
using MeowChan.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Feedback;
using MeowChan.Interfaces;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Testing;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

// Each split entry is intended for its own fresh harness process. RunAsync remains
// the original fail-fast, unsplit debug chain; selector wiring lives in Program.
internal static class GalleryErrorInteractionChecks
{
    internal static Task RunAsync(MainWindow owner) => GalleryPlaybackFeatureChecks.RunErrorInteractionChecksAsync(owner);
    internal static Task RunRetirementClipAsync(MainWindow owner) =>
        GalleryPlaybackFeatureChecks.RunErrorInteractionChecksAsync(owner, GalleryErrorCheckGroup.RetirementClip);
    internal static Task RunLayoutRootsAsync(MainWindow owner) =>
        GalleryPlaybackFeatureChecks.RunErrorInteractionChecksAsync(owner, GalleryErrorCheckGroup.LayoutRoots);
    internal static Task RunNotificationsAsync(MainWindow owner) =>
        GalleryPlaybackFeatureChecks.RunErrorInteractionChecksAsync(owner, GalleryErrorCheckGroup.Notifications);
    internal static Task RunFailureReaderReturnAsync(MainWindow owner) =>
        GalleryPlaybackFeatureChecks.RunErrorInteractionChecksAsync(owner, GalleryErrorCheckGroup.FailureReaderReturn);
}

internal static partial class GalleryPlaybackFeatureChecks
{
    internal static async Task RunErrorInteractionChecksAsync(MainWindow owner,
        GalleryErrorCheckGroup group = GalleryErrorCheckGroup.All)
    {
        if (!Enum.IsDefined(group)) throw new ArgumentOutOfRangeException(nameof(group));
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1"
            || !OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_NATIVE_ALLOWED") != "1")
            throw new InvalidOperationException("Error interaction checks require an authorized disposable native desktop.");
        string video = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_FIXTURE")
            ?? throw new InvalidOperationException("Error interaction checks require the pinned synthetic video fixture.");
        // Flush bounded existing native-operation evidence before an external watchdog
        // can terminate a stuck cleanup. This observer never acquires the native gate.
        using var trace = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_CLEANUP_TRACE") == "1"
            ? PerformanceDiagnostics.BeginRun("gallery-errors", "local-cleanup-diagnostic", "gallery-fixture") : null;
        long lastSequence = 0;
        object traceSync = new();
        void FlushTrace()
        {
            if (trace == null) return;
            lock (traceSync)
            {
                var snapshot = trace.Snapshot();
                var events = snapshot.Events.Where(e => e.Sequence > lastSequence
                    && (e.Phase.StartsWith("video.cleanup", StringComparison.Ordinal)
                        || e.Phase.StartsWith("video.native.", StringComparison.Ordinal)
                        || e.Phase is "video.stop" or "video.show" or "video.operations.wait")).ToArray();
                if (snapshot.Events.Length > 0) lastSequence = snapshot.Events[^1].Sequence;
                if (events.Length > 0) Console.WriteLine("SMOKE gallery cleanup trace "
                    + JsonSerializer.Serialize(snapshot with { Events = events }));
            }
        }
        using var traceTimer = trace == null ? null : new Timer(_ => FlushTrace(), null, 2000, 2000);
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-gallery-errors-");
        try
        {
            bool all = group == GalleryErrorCheckGroup.All;
            bool notifications = all || group == GalleryErrorCheckGroup.Notifications;
            bool failures = all || group == GalleryErrorCheckGroup.FailureReaderReturn;
            if (all || group == GalleryErrorCheckGroup.RetirementClip)
            {
                await CheckExternalTransportRetirementAsync(owner);
                await CheckNativeClipFeedbackAsync(owner);
            }
            // Only decoder-bearing groups materialize media. Bad/missing fixtures
            // still fail normally; never catch and continue into later checks.
            GalleryEntry? clip = notifications || failures
                ? await AssetAsync(directory, "notice-video", "notice-video.webm",
                    await File.ReadAllBytesAsync(FindSyntheticAudioFixture(video))) : null;
            GalleryEntry? image = notifications
                ? await ImageAsync(directory, "notice-image", SKColors.DarkSlateBlue) : null;
            if (all || group == GalleryErrorCheckGroup.LayoutRoots)
                await CheckContextLayoutRootsAsync(owner);
            if (notifications)
            {
                foreach (bool overlay in new[] { false, true })
                foreach (bool paused in new[] { false, true })
                    await CheckNotificationTransportAsync(owner, clip!, overlay, paused);
            }
            // Keep the unsplit chain's exact historical ordering, including the
            // image notice between explicit failure and missing-media checks.
            if (failures)
                await CheckExplicitActualFailureAsync(owner, clip!);
            if (notifications)
                await CheckImageNotificationAsync(owner, image!);
            if (failures)
            {
                await CheckActualMediaUnavailableAsync(owner, directory);
                GalleryEntry still = image ?? await ImageAsync(directory, "shell-filmstrip-image", SKColors.DarkSlateBlue);
                // Genuine shell/session IO and reader-return paths, not SetNotice stand-ins.
                foreach (bool paused in new[] { false, true })
                    await CheckShellFailureAndReaderReturnAsync(owner, clip!, still, paused);
            }
        }
        finally { traceTimer?.Change(Timeout.Infinite, Timeout.Infinite); FlushTrace(); Directory.Delete(directory, recursive: true); }
    }

    private static async Task CheckNativeClipFeedbackAsync(MainWindow owner)
    {
        // No native decoder: reproduce the exact owner-layout -> fresh Clip
        // projection from the pinned VideoView using real roots/focus adorners.
        bool raw = Environment.GetEnvironmentVariable("MEOWCHAN_REPRO_RAW_NATIVE_CLIP") == "1";
        Grid nativeRoot = raw ? new Grid() : new NativeVideoOverlayRoot();
        // The product's own focus ring opts out of the adorner-layer clip (AdornerLayer.IsClipEnabled=False,
        // 7610ba31), which is exactly what keeps it from subscribing to ancestor clips. This pin reproduces the
        // Avalonia 12.1.4 stale subscription, so it needs a ring that keeps the framework default (clip enabled),
        // as any control outside the styled set (third-party templates, popups) still has.
        Button moved = new() { Content = "Transfer focus target", Width = 180, Height = 44,
            FocusAdorner = new Avalonia.Controls.Templates.FuncTemplate<Control>(() => new Border
            { BorderBrush = Avalonia.Media.Brushes.Red, BorderThickness = new Avalonia.Thickness(2), IsHitTestVisible = false }) };
        Button other = new() { Content = "Retain focus target", Width = 180, Height = 44 };
        StackPanel controls = new(); controls.Children.Add(moved); controls.Children.Add(other);
        Window main = new() { Width = 650, Height = 500, Content = controls, Title = "Private focus-clip source" };
        Window overlay = new() { Width = 650, Height = 500, Content = nativeRoot, Title = "Private focus-clip overlay" };
        int passes = 0;
        Avalonia.Rect clip = new(0, 0, 650, 500);
        void ProjectClip(object? sender, EventArgs args)
        {
            passes++;
            nativeRoot.Clip = new Avalonia.Media.RectangleGeometry(clip);
        }
        try
        {
            main.Show(owner); main.Activate();
            await LayoutAsync(main);
            Require(moved.Focus(Avalonia.Input.NavigationMethod.Tab), "Focus-clip source is not keyboard reachable.");
            await LayoutAsync(main);
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(moved)!;
            Control ring = layer.Children.Single(adorner => AdornerLayer.GetAdornedElement(adorner)
                ?.GetSelfAndVisualAncestors().Contains(moved) == true);
            Require(other.Focus(Avalonia.Input.NavigationMethod.Tab), "Focus-clip source did not lose focus.");
            Require(!layer.Children.Contains(ring), "Former focus ring remained visibly attached.");
            // Drain the old root with the target detached, so this regression is
            // not an unrelated stale cross-root arrange-queue reproduction.
            controls.Children.Remove(moved);
            await LayoutAsync(main);
            nativeRoot.Children.Add(moved);
            overlay.Show(main);
            await LayoutAsync(overlay);
            await LayoutAsync(main);
            Require(layer.IsMeasureValid, "Former focus layer did not settle before clip-only probe.");
            nativeRoot.Clip = new Avalonia.Media.RectangleGeometry(clip);
            Require(!layer.IsMeasureValid,
                "Pinned orphan-focus reproduction did not observe the removed ring's old-layer clip subscription.");
            Console.WriteLine($"SMOKE native-clip orphan confirmed: raw={raw}, removed focus ring, target in other root, clip-only change invalidated former layer");
            await LayoutAsync(main);
            main.LayoutUpdated += ProjectClip;
            main.InvalidateMeasure();
            await Task.Delay(150);
            await LayoutAsync(main);
            Require(passes < 10, "Unchanged native clip repeatedly invalidated its former focus root.");
            int before = passes;
            clip = new Avalonia.Rect(4, 8, 620, 460);
            ProjectClip(null, EventArgs.Empty);
            await Task.Delay(150);
            await LayoutAsync(main);
            Require(passes - before < 10 && nativeRoot.Clip is Avalonia.Media.RectangleGeometry rectangle
                && rectangle.Rect == clip, "Changed clipping did not settle with its actual new bounds.");
            overlay.Activate();
            Require(moved.Focus(Avalonia.Input.NavigationMethod.Tab), "Transferred control lost keyboard focus capability.");
            await LayoutAsync(overlay);
            Require(AdornerLayer.GetAdornerLayer(moved)!.Children.Any(adorner => AdornerLayer.GetAdornedElement(adorner)
                ?.GetSelfAndVisualAncestors().Contains(moved) == true), "Transferred control lost its visible focus ring.");
            Console.WriteLine($"SMOKE native-clip feedback PASS: raw={raw}, passes={passes}, actual focus loss/root transfer, unchanged clip settled, changed clip/focus ring retained; no decoder claim");
        }
        finally
        {
            main.LayoutUpdated -= ProjectClip;
            overlay.Close(); main.Close();
        }
    }

    private static async Task CheckContextLayoutRootsAsync(MainWindow owner)
    {
        // Portable layout-ownership regression, NOT a native VideoView emulation.
        // Establish all parentage before showing either real layout root. Live
        // cross-root transfers remain covered by the actual native feature suite.
        foreach (bool externalRoot in new[] { false, true })
        foreach (bool postOverlay in new[] { false, true })
        {
            await using GalleryViewer viewer = new();
            viewer.Configure(contextOpen: true, showShortcutHelp: true, videoAutoplay: false,
                videoStartMuted: true, videoVolume: 0);
            // Change placement even when the case matches the default preferences.
            // The simulated native overlay flag alone does not reparent anything.
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences().WithControlsOverlay(false));
            if (externalRoot) ShellErrorSet(viewer, "_nativeOverlayActive", true);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayPostContext: postOverlay).WithControlsOverlay(true));
            Window window = new() { Width = 1000, Height = 700, Content = viewer,
                Title = "Private gallery layout ownership regression", WindowStartupLocation = WindowStartupLocation.CenterScreen };
            Window? overlay = externalRoot ? new Window
            {
                Width = 650, Height = 500, Content = ErrorField<Grid>(viewer, "_nativeVideoOverlay"),
                Title = "Private external gallery layout root", WindowStartupLocation = WindowStartupLocation.CenterOwner
            } : null;
            try
            {
                window.Show(owner);
                await ActivateLayoutRootAsync(window);
                viewer.SetInteractionAvailable(true);
                if (overlay != null)
                {
                    overlay.Show(window);
                    await ActivateLayoutRootAsync(overlay);
                }

                Window footerRoot = overlay ?? window;
                using var native = new MediaNativeInput(footerRoot);
                Border context = Find<Border>(viewer, "GalleryContext");
                StackPanel footer = Find<StackPanel>(viewer, "GalleryOverlayFooter");
                Task<Button> RevealAsync() => MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer,
                    () => MediaInteractionSmokeHelpers.GalleryControl<Button>(viewer, "GalleryMore"),
                    $"Root layout footer did not reveal: external={externalRoot}, postOverlay={postOverlay}.");

                // Use the painted toolbar button above the empty part of the forced
                // footer. Its current position changes when the footer is resized.
                Button target = await RevealAsync();
                foreach (double height in new[] { 180d, 280d, 180d })
                {
                    await native.MoveAsync(target);
                    footer.Height = height; // Actual SizeChanged callbacks, including repeated sizing.
                    await LayoutAsync(window);
                    if (overlay != null) await LayoutAsync(overlay);
                    Require(footer.IsEffectivelyVisible && footer.Bounds.Height > 0
                        && context.IsEffectivelyVisible && context.Bounds.Width > 0 && context.Bounds.Height > 0,
                        "Root layout regression requires actually visible footer/context controls.");
                    Require(Math.Abs(footer.Bounds.Height - height) < .01,
                        $"Footer did not realize the requested layout height {height}: {footer.Bounds.Height}.");
                    Require(ReferenceEquals(context.Parent, postOverlay
                        ? externalRoot ? ErrorField<Grid>(viewer, "_nativeVideoOverlay") : ErrorField<Grid>(viewer, "_visualRoot")
                        : ErrorField<Grid>(viewer, "_body"))
                        && ReferenceEquals(TopLevel.GetTopLevel(context), postOverlay ? footerRoot : window),
                        "Context left its selected layout parent or window.");
                    Require(ReferenceEquals(TopLevel.GetTopLevel(footer), footerRoot),
                        "Footer did not belong to the selected real layout root.");
                    double expected = postOverlay
                        ? footer.Bounds.Height + WorkspaceMetrics.GalleryChromeGap
                        : WorkspaceMetrics.GalleryChromeGap;
                    Require(Math.Abs(context.Margin.Bottom - expected) < .01,
                        $"Context inherited the wrong root's footer inset: external={externalRoot}, postOverlay={postOverlay}, actual={context.Margin.Bottom}, expected={expected}.");
                    if (postOverlay)
                    {
                        double contextBottom = context.TranslatePoint(new Point(0, context.Bounds.Height), footerRoot)!.Value.Y;
                        double footerTop = footer.TranslatePoint(default, footerRoot)!.Value.Y;
                        Require(Math.Abs(footerTop - contextBottom - WorkspaceMetrics.GalleryChromeGap) <= 1,
                            $"Context over the picture did not clear its own footer: contextBottom={contextBottom:0.##}, footerTop={footerTop:0.##}.");
                    }
                    else if (!externalRoot)
                    {
                        double footerRight = footer.TranslatePoint(new Point(footer.Bounds.Width, 0), viewer)!.Value.X;
                        double contextLeft = context.TranslatePoint(default, viewer)!.Value.X;
                        Require(Math.Abs((contextLeft - footerRight) - GalleryViewer.PanelSplitterWidth) < 0.5,
                            $"Docked full-height context must stay {GalleryViewer.PanelSplitterWidth} dip right of footer (footerRight={footerRight:0.##}, contextLeft={contextLeft:0.##}).");
                    }
                    target = await RevealAsync();
                }
                Require(target.GetVisualAncestors().Contains(footer),
                    "Closing-root pointer target is outside the sized footer.");
                await EnterClosingRootAsync(native, footerRoot, RevealAsync);
                Control pointerRoot = externalRoot ? ErrorField<Grid>(viewer, "_nativeVideoOverlay") : viewer;
                Require(footer.IsPointerOver && pointerRoot.IsPointerOver,
                    "Closing-root regression did not retain real OS pointer entry.");
                Console.WriteLine($"SMOKE gallery context root PASS: external={externalRoot}, postOverlay={postOverlay}, repeated footer sizing, own-root clearance retained; real pointer over closing root; no native playback claim");
            }
            finally
            {
                // Do not close either root before terminal cleanup has succeeded.
                await viewer.StopAsync();
                overlay?.Close();
                window.Close();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Require(ErrorField<object?>(viewer, "_lastPointer") == null
                        && ErrorField<Avalonia.PixelPoint?>(viewer, "_lastPointerScreen") == null,
                        "Closing-root pointer events revived the retired viewer's pointer state.");
                    Require(ErrorField<DispatcherTimer?>(viewer, "_indicatorExpiryTimer")?.IsEnabled != true,
                        "Closing-root pointer events restarted the retired indicator timer.");
                }, DispatcherPriority.Background);
            }
        }
    }

    private static async Task ActivateLayoutRootAsync(Window root)
    {
        root.Activate();
        await UntilAsync(() => root.IsVisible && root.IsActive,
            $"Native layout root did not activate: {root.Title}.");
        await LayoutAsync(root);
    }

    private static async Task EnterClosingRootAsync(MediaNativeInput native, Window root, Func<Task<Button>> resolveTarget)
    {
        // The previous scene may already have left the pointer on the first pixel.
        // Prime that position, then require actual movement in both directions.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int pointIndex = attempt % 2 == 0 ? 1 : 0;
            Button? target = null;
            PixelPoint expected = default;
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnMoved(object? sender, PointerEventArgs args)
            {
                if (target != null && args.Source is Visual source && ReferenceEquals(TopLevel.GetTopLevel(source), root)
                    && source.GetSelfAndVisualAncestors().Contains(target)
                    && GalleryNativePointerProbe.IsAt(args.GetPosition(root), root.PointToClient(expected)))
                    moved.TrySetResult();
            }
            root.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            try
            {
                await native.MoveAsync(resolveTarget, current =>
                {
                    Require(ReferenceEquals(TopLevel.GetTopLevel(current), root),
                        "Closing-root target moved to a different window.");
                    Point point = GalleryNativePointerProbe.EntryPoints(current.Bounds.Size)[pointIndex];
                    expected = current.PointToScreen(point);
                    target = current;
                    Require(root.Screens.ScreenFromPoint(expected)?.WorkingArea.Contains(expected) == true,
                        $"Closing-root pointer target is outside the native working area: {expected}.");
                    return Task.FromResult<Point?>(point);
                });
                if (attempt > 0) await moved.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
                throw new TimeoutException($"Closing-root OS motion was not delivered to {target?.Name}: "
                    + $"window={root.Title}, active={root.IsActive}, pixel={expected}.");
            }
            finally { root.RemoveHandler(InputElement.PointerMovedEvent, OnMoved); }
        }
    }

    private static async Task CheckExternalTransportRetirementAsync(MainWindow owner)
    {
        // Two real layout roots, even on software-video platforms. This isolates
        // terminal transport ownership from codecs and native audio availability.
        await using GalleryVideoPlayer player = new();
        StackPanel external = new();
        Window host = new() { Width = 700, Height = 400, Content = player,
            Title = "Private transport retirement host" };
        Window overlay = new() { Width = 700, Height = 180, Content = external,
            Title = "Private transport retirement overlay" };
        Control transport = player.TransportControl;
        int terminalHostAttachments = 0;
        bool retiring = false;
        void Attached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args)
        {
            if (retiring && ReferenceEquals(TopLevel.GetTopLevel(transport), host))
                terminalHostAttachments++;
        }
        transport.AttachedToVisualTree += Attached;
        try
        {
            // Establish ownership before either root is attached. Live placement
            // is tested by the feature suite; this check must isolate retirement,
            // not inherit pending work from a prior live root transfer.
            player.SetExternalTransportHost(external);
            host.Show(owner);
            overlay.Show(host);
            await LayoutAsync(host);
            await LayoutAsync(overlay);
            Require(ReferenceEquals(TopLevel.GetTopLevel(transport), overlay),
                "Retirement precondition: transport is not in the external layout root.");
            Console.WriteLine("SMOKE gallery terminal transport begin: external root settled; invalidating layout before disposal");
            transport.InvalidateMeasure();
            transport.InvalidateArrange();
            retiring = true;
            await player.DisposeAsync();
            Require(terminalHostAttachments == 0 && transport.Parent == null
                && TopLevel.GetTopLevel(transport) == null,
                "Terminal cleanup reattached retired transport to the host layout root instead of detaching it.");
            await LayoutAsync(overlay);
            await LayoutAsync(host);
            await player.DisposeAsync(); // Idempotent retirement cannot restore it later.
            Require(terminalHostAttachments == 0 && transport.Parent == null,
                "Repeated terminal cleanup restored retired transport.");
            Console.WriteLine("SMOKE gallery terminal transport PASS: queued-layout retirement detached without host reattachment");
        }
        finally
        {
            transport.AttachedToVisualTree -= Attached;
            await player.DisposeAsync();
            overlay.Content = null;
            overlay.Close();
            host.Content = null;
            host.Close();
        }
    }

    private static async Task CheckNotificationTransportAsync(MainWindow owner, GalleryEntry clip, bool overlay, bool paused)
    {
        Console.WriteLine($"SMOKE gallery notification begin: overlay={overlay}, paused={paused}");
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.Configure(false, true, true, false, 40);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(VideoRepeat: true).WithControlsOverlay(overlay));
        await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
        GalleryVideoPlayer player = Player(viewer);
        GalleryVideoPlayer.PlaybackEvidence playback = await player.InspectPlaybackAsync();
        await UntilAsync(async () =>
        {
            playback = await player.InspectPlaybackAsync();
            return HasRealFrames(playback);
        }, "Notice fixture did not decode real frames in Playing state.");
        using MediaNativeInput native = new(fixture.Window);
        Button? CurrentPause() => MediaInteractionSmokeHelpers.GalleryControl<Button>(viewer, "GalleryVideoPlayPause");
        if (paused)
        {
            Button playPause = await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer, CurrentPause,
                "Notice fixture did not expose its current native pause control.");
            Console.WriteLine($"SMOKE gallery notification before native pause: state={playback.State}, time={playback.Time}, length={playback.Length}, playingIntent={player.IsPlayingNow}");
            await native.ClickButtonAsync(playPause);
            Console.WriteLine("SMOKE gallery notification pause click delivered");
            try
            {
                await UntilAsync(async () => (playback = await player.InspectPlaybackAsync()).State == "Paused",
                    "Notice fixture received the pause Click but the player did not enter Paused.");
            }
            finally
            {
                Console.WriteLine($"SMOKE gallery notification after native pause: state={playback.State}, time={playback.Time}, length={playback.Length}, playingIntent={player.IsPlayingNow}");
            }
        }
        string expected = paused ? "Paused" : "Playing";
        viewer.FocusGallerySurface();
        Button transportAction = CurrentPause() ?? throw new InvalidOperationException("Notice transport detached after playback setup.");
        await MediaInteractionSmokeHelpers.MoveInGalleryAsync(native, viewer, transportAction, .4);
        Border controls = Find<Border>(viewer, "GalleryOverlayControls");
        if (overlay) await UntilAsync(() => !Visible(controls), "Notice precondition: overlay did not auto-hide.");
        TopLevel inputRoot = TopLevel.GetTopLevel(Find<Button>(viewer, "GalleryVideoPlayPause"))!;
        object? focused = inputRoot.FocusManager?.GetFocusedElement();
        GalleryViewerState selection = viewer.CaptureState();
        GalleryVideoPlayer.PlaybackEvidence before = await player.InspectPlaybackAsync();
        var reports = new List<GalleryDiagnosticNotice>();
        viewer.DiagnosticNotice += reports.Add;
        viewer.SetFavoriteError("synthetic favorite failure");
        viewer.SetRating(null, "synthetic rating failure");
        viewer.SetWarnings("synthetic provenance warning");
        viewer.SetNotice("synthetic preferences failure");
        await viewer.SetMediaUnavailable("stale shell resolution failure", viewer.MediaRequestGeneration - 1);
        // Diagnostic updates can arrive while the retained transport is moving between
        // the player, dock and overlay roots. Wait for that actual ownership transfer;
        // hidden Button content (notably the rating TextBlock) is intentionally not a
        // visual descendant until its presenter is realized.
        await UntilAsync(async () =>
        {
            await LayoutAsync(fixture.Window);
            if (TopLevel.GetTopLevel(player.TransportControl) is Window transportWindow
                && !ReferenceEquals(transportWindow, fixture.Window))
                await LayoutAsync(transportWindow);
            return player.TransportControl.IsAttachedToVisualTree()
                && TopLevel.GetTopLevel(player.TransportControl) != null
                && ErrorField<Border>(viewer, "_infoOverlay").IsAttachedToVisualTree();
        }, "Diagnostic info line did not settle after the native transport update.");
        Require(reports.Count == 4 && reports.All(n => n.Entry?.Key == clip.Key && !n.MediaUnavailable),
            "Notification identity/classification did not reach the central bridge.");
        Require(ReferenceEquals(focused, inputRoot.FocusManager?.GetFocusedElement()), "Notification stole focus.");
        Require(viewer.CaptureState() == selection, "Notification changed selection/context/zoom.");
        Require(!ErrorField<bool>(viewer, "_mediaFailed"), "Notification marked valid playback unavailable.");
        SelectableTextBlock favoriteError = ErrorField<SelectableTextBlock>(viewer, "_favoriteError");
        TextBlock warnings = ErrorField<TextBlock>(viewer, "_warnings");
        TextBlock ratingStatus = ErrorField<TextBlock>(viewer, "_ratingStatus");
        Require(!favoriteError.IsEffectivelyVisible
            && string.IsNullOrEmpty(warnings.Text)
            && !ratingStatus.Text!.Contains("synthetic"), "Technical inline error banner survived.");
        if (overlay) Require(!Visible(controls), "Notification immediately revealed controls.");
        await MediaInteractionSmokeHelpers.HoldStateAsync(player, expected, "technical notification");
        var after = await player.InspectPlaybackAsync();
        Require(before.LoopEnabled == after.LoopEnabled && before.Volume == after.Volume,
            "Notification changed repeat/volume intent.");
        if (overlay) Require(!Visible(controls), "Notification pinned controls after idle.");
        Console.WriteLine($"SMOKE gallery-error notice PASS: overlay={overlay}, state={expected}, centralReports={reports.Count}");
    }

    private static async Task CheckExplicitActualFailureAsync(MainWindow owner, GalleryEntry clip)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.Configure(false, true, true, false, 40);
        await viewer.ShowAsync(clip, CancellationToken.None).WaitAsync(Deadline);
        GalleryVideoPlayer player = Player(viewer);
        await UntilAsync(async () => HasRealFrames(await player.InspectPlaybackAsync()), "Actual-failure fixture did not start.");
        int request = viewer.MediaRequestGeneration;
        int moves = 0;
        viewer.MoveRequested += _ => moves++;
        await viewer.SetMediaUnavailable("synthetic actual shell load failure", request).WaitAsync(Deadline);
        var stopped = await player.InspectPlaybackAsync();
        Require(!stopped.HasPlayback && stopped.State != "Playing" && ErrorField<bool>(viewer, "_mediaFailed"),
            "Actual shell load failure left the prior video active or falsely ready.");
        Require(viewer.FileOnlyShown && viewer.RetryMediaButton.IsEffectivelyVisible && viewer.RetryMediaButton.IsEffectivelyEnabled
            && viewer.FileOnlyTextValue.StartsWith(Texts.T("gallery.mediaUnavailable"), StringComparison.Ordinal) && !player.IsVisible,
            "Actual failure did not offer retry with the neutral error message after native cleanup.");
        await HoldAsync(TimeSpan.FromMilliseconds(900), () => Require(moves == 0 && !Running(viewer),
            "Actual shell load failure replayed/advanced stale media."));
    }

    private static async Task CheckImageNotificationAsync(MainWindow owner, GalleryEntry image)
    {
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        await fixture.ShowAsync(image);
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences().WithControlsOverlay(true));
        viewer.FocusGallerySurface();
        using MediaNativeInput native = new(fixture.Window);
        await native.MoveAsync(viewer, new Avalonia.Point(viewer.Bounds.Width * .4, viewer.Bounds.Height * .3));
        Border controls = Find<Border>(viewer, "GalleryOverlayControls");
        await UntilAsync(() => !Visible(controls), "Image overlay did not hide before notice.");
        var selection = viewer.CaptureState();
        viewer.SetNotice("synthetic source failure is only a notice");
        await HoldAsync(TimeSpan.FromMilliseconds(800), () => Require(!Visible(controls)
            && viewer.CaptureState() == selection && !ErrorField<bool>(viewer, "_mediaFailed"),
            "Image notification changed readiness/navigation/auto-hide."));
    }

    private static async Task CheckActualMediaUnavailableAsync(MainWindow owner, string directory)
    {
        // A manifest-bound asset whose bytes have disappeared must fail verification,
        // not become playable because notification presentation has been removed.
        GalleryEntry missing = await AssetAsync(directory, "missing", "missing.webm", new byte[] { 1, 2, 3, 4 });
        File.Delete(Path.Combine(directory, "missing", "missing.webm"));
        await using Fixture fixture = new(owner);
        await fixture.ReadyAsync();
        GalleryViewer viewer = fixture.Viewer;
        viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, 1));
        var reports = new List<GalleryDiagnosticNotice>();
        viewer.DiagnosticNotice += reports.Add;
        int moves = 0;
        viewer.MoveRequested += _ => moves++;
        await viewer.ShowAsync(missing, CancellationToken.None).WaitAsync(Deadline);
        await UntilAsync(() => ErrorField<bool>(viewer, "_mediaFailed"), "Real missing video was not classified unavailable.");
        GalleryVideoPlayer player = Player(viewer);
        Require(!Running(viewer) && reports.Any(n => n.MediaUnavailable && n.Entry?.Key == missing.Key),
            "Actual media failure did not stop progression/report the bound asset.");
        var evidence = await player.InspectPlaybackAsync();
        Require(evidence.State is not ("Playing" or "Paused"), "Missing/unverified bytes became playable.");
        Require(!Find<Slider>(viewer, "GalleryVideoSeek").IsEnabled, "Failed media enabled seek.");
        string status = Find<TextBlock>(viewer, "GalleryVideoStatus").Text ?? "";
        Require(!status.Contains(directory, StringComparison.Ordinal) && !status.Contains("Exception", StringComparison.Ordinal),
            "Actual failure exposed a technical path/exception banner.");
        await HoldAsync(TimeSpan.FromMilliseconds(900), () => Require(moves == 0 && !Running(viewer),
            "Actual failure introduced automatic skip/retry/late progression."));
        await viewer.StopAsync();
        int stoppedCount = reports.Count;
        viewer.SetNotice("late stopped notification");
        Require(reports.Count == stoppedCount, "Stopped gallery accepted a late notice.");
        Console.WriteLine("SMOKE gallery-error actual failure PASS: missing verified asset, no false playback/automatic move, late notices rejected");
    }

    private static async Task CheckShellFailureAndReaderReturnAsync(MainWindow owner, GalleryEntry clip, GalleryEntry still, bool paused)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("meowchan-gallery-shell-errors-");
        string language = Texts.Language;
        string settings = Path.Combine(profile, "settings.json");
        try
        {
            new Config
            {
                DownloadPath = Path.Combine(profile, "media"), SaveUrlsOnExit = false,
                AutomaticUpdateChecks = false, CloseToTray = false, MinimizeToTray = false,
                WorkspaceMode = "Advanced", ShowErrorNotifications = true, ShowWarningNotifications = true,
                VideoAutoplay = true, VideoStartMuted = true, VideoVolume = 25,
                GalleryPlaybackMode = "Manual", GalleryContextOpen = false,
                GalleryOverlayControls = false, GalleryAutoHideControls = false, GalleryFilmstrip = true
            }.SaveConfig(profile);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await using MainWindow shell = new(host);
            try
            {
                shell.Show(owner); shell.Activate();
                await host.StartAsync().WaitAsync(Deadline);
                await UntilAsync(() => shell.IsActive && shell.FindControl<Button>("AddUrlButton")!.IsEnabled
                    && ShellErrorField<bool>(shell, "_windowPreferencesReady"), "Child shell did not reach real Ready.");
                ShellErrorStopTimers(shell);
                await ((Task)ShellErrorCall(shell, "FlushWindowPreferencesAsync")!).WaitAsync(Deadline);
                await host.FlushPreferencesAsync().WaitAsync(Deadline);
                // Prevent unrelated geometry writes from retrying/merging the fault under test.
                ShellErrorSet(shell, "_windowPreferencesReady", false);
                ShellErrorStopTimers(shell);
                await UntilAsync(() => host.PreferenceWriteCounts.Active == 0 && host.PreferenceWriteCounts.Pending == 0,
                    "Child shell startup preferences did not drain.");
                await shell.OpenMediaGalleryLaidOutAsync([clip, still], clip.EntryKey).WaitAsync(Deadline);
                GalleryViewer viewer = ShellErrorField<GalleryViewer>(shell, "_gallery");
                GalleryVideoPlayer player = Player(viewer);
                long? lastReadinessLog = null;
                await UntilAsync(async () =>
                {
                    var state = await player.InspectPlaybackAsync();
                    // Windows video chrome is hosted in its own owned native window.
                    // That valid input root can be active instead of the shell; do not
                    // misreport that focus handoff as missing audio readiness.
                    bool activeInput = shell.IsEnabled && viewer.IsEffectivelyVisible && viewer.IsEffectivelyEnabled
                        && (shell.IsActive || shell.OwnedWindows.Any(window => viewer.OwnsOverlayWindow(window)
                            && window.IsVisible && window.IsEnabled && window.IsActive));
                    bool decoded = HasRealFrames(state) && state.Time >= 500;
                    bool audio = state.AudioAvailable
                        || state.AudioTracks > 0 && state.DecodedAudio > 0 && state.PlayedAudioBuffers == 0;
                    if (lastReadinessLog == null || System.Diagnostics.Stopwatch.GetElapsedTime(lastReadinessLog.Value).TotalSeconds >= 1
                        || activeInput && decoded && audio)
                    {
                        lastReadinessLog = System.Diagnostics.Stopwatch.GetTimestamp();
                        Console.WriteLine("SMOKE gallery-shell readiness: " + System.Text.Json.JsonSerializer.Serialize(new
                        {
                            pausedCase = paused, shellActive = shell.IsActive, activeInput, decoded, audio,
                            ownedRoots = shell.OwnedWindows.Select(window => new
                            { overlay = viewer.OwnsOverlayWindow(window), window.IsActive, window.IsVisible, window.IsEnabled }).ToArray(),
                            playback = state
                        }));
                    }
                    return activeInput && decoded && audio;
                }, "Shell fixture readiness failed; inspect gallery-shell readiness records for input ownership, video and audio evidence.");
                if (paused)
                {
                    Click(Find<Button>(viewer, "GalleryVideoPlayPause"));
                    await UntilAsync(async () => (await player.InspectPlaybackAsync()).State == "Paused", "Shell fixture did not pause.");
                }
                string expected = paused ? "Paused" : "Playing";
                await CheckRealShellPreferenceFailureAsync(shell, host, viewer, player, settings, expected);
                await CheckRealShellReaderReturnAsync(shell, viewer, player, expected);
            }
            finally
            {
                // Only this newly created profile's path is faulted. Remove the owned empty
                // directory before shutdown so final flush can retry, even after an assertion.
                if (Directory.Exists(settings)) Directory.Delete(settings);
                ShellErrorStopTimers(shell);
                try { await ((Task)ShellErrorCall(shell, "FlushGalleryPreferencesAsync")!).WaitAsync(Deadline); }
                finally { await ((Task)ShellErrorCall(shell, "CloseApplicationAsync")!).WaitAsync(Deadline); }
            }
        }
        finally
        {
            Texts.SetLanguage(language);
            ShortcutService.Publish(owner.SessionHost.Config.ShortcutBindings);
            Directory.Delete(profile, recursive: true);
        }
    }

    private static async Task CheckRealShellPreferenceFailureAsync(MainWindow shell, DesktopSessionHost host,
        GalleryViewer viewer, GalleryVideoPlayer player, string settings, string expected)
    {
        Config durableBefore = Config.LoadConfig(Path.GetDirectoryName(settings)!);
        Require(durableBefore.VideoVolume == 25 && durableBefore.GalleryPlaybackMode == "Manual"
            && !durableBefore.GalleryContextOpen && !durableBefore.GalleryOverlayControls,
            "Shell persistence regression lacks a distinct durable predecessor.");
        File.Move(settings, settings + ".before-failure");
        Directory.CreateDirectory(settings); // Real atomic publication fails: destination is our own directory.
        Slider volume = Find<Slider>(viewer, "GalleryVideoVolume");
        var audioBefore = await player.InspectPlaybackAsync();
        bool availableAudio = audioBefore.AudioAvailable;
        if (availableAudio)
        {
            Require(volume.IsEnabled, "Working audio output has no enabled volume target.");
            volume.Value = 61; // Actual player ValueChanged -> shell QueueGalleryPreference -> host writer.
        }
        else
        {
            Require(!volume.IsEnabled && !Find<Button>(viewer, "GalleryVideoMute").IsEnabled
                && audioBefore.AudioTracks > 0 && audioBefore.DecodedAudio > 0 && audioBefore.PlayedAudioBuffers == 0,
                "Absent audio renderer must disable controls with explicit native evidence.");
            Console.WriteLine("SMOKE gallery-shell volume unavailable: decoded audio but zero rendered buffers; disabled-control contract checked, native volume edit NOT claimed.");
        }
        int expectedSavedVolume = availableAudio ? 61 : 25;
        using var layoutTrace = new ShellGalleryLayoutTrace(shell, viewer);
        async Task PresentForClickAsync(Button action)
        {
            bool InMorePopup() => action.GetSelfAndVisualAncestors().Contains(viewer.OverflowMenuContent);
            // A keep-open row (Repeat video) leaves More open. Close it before clicking a toolbar action,
            // and do not mistake the row's IsVisible state for a presented popup target.
            if (viewer.IsOverflowOpen && !InMorePopup())
            {
                viewer.SetOverflowOpen(false);
                await UntilAsync(() => !viewer.IsOverflowOpen, "Gallery More did not close before the toolbar action.");
            }
            if (action.IsAttachedToVisualTree() && action.IsEffectivelyVisible && action.IsEffectivelyEnabled
                && action.Bounds.Width > 0 && action.Bounds.Height > 0) return;
            // Rare gallery actions live in the real More flyout at this shell width. The action is under
            // GalleryOverflowMenu -> GalleryPlaybackTools, so wait for that actual popup ancestry, not just IsVisible.
            viewer.SetOverflowOpen(true);
            await UntilAsync(() => viewer.IsOverflowOpen && viewer.OverflowMenuContent.IsAttachedToVisualTree()
                && viewer.OverflowMenuContent.IsEffectivelyVisible && viewer.OverflowMenuContent.Bounds.Height > 0
                && InMorePopup() && action.IsAttachedToVisualTree() && action.IsEffectivelyVisible
                && action.IsEffectivelyEnabled && action.Bounds.Width > 0 && action.Bounds.Height > 0,
                "Gallery More did not present the hidden preference action.");
        }
        layoutTrace.Record("before repeat");
        // Repeat video is a switch of the shared View flyout.
        Require(viewer.SetLayoutMenuOpen(true), "Gallery View could not be opened.");
        await UntilAsync(() => viewer.GalleryView.IsOpen
            && viewer.GalleryView.EditorOf("gallery.view.repeat") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
            "Gallery View did not present Repeat video.");
        ToggleSwitch repeat = (ToggleSwitch)viewer.GalleryView.EditorOf("gallery.view.repeat")!;
        repeat.Focus(NavigationMethod.Tab);
        repeat.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, Source = repeat });
        repeat.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, Source = repeat });
        await UntilAsync(() => repeat.IsChecked == true, "Repeat video did not switch on.");
        viewer.SetLayoutMenuOpen(false);
        await UntilAsync(() => !viewer.GalleryView.IsOpen, "Gallery View did not close.");
        layoutTrace.Record("before context");
        Button context = Find<Button>(viewer, "GalleryToggleContext");
        await PresentForClickAsync(context);
        Click(context);
        await CheckShellFooterGeometryAsync(shell, viewer, player, overlayRequested: false);
        layoutTrace.Record("before overlay");
        ToggleButton overlay = Find<ToggleButton>(viewer, "GalleryOverlayToggle");
        await PresentForClickAsync(overlay);
        Click(overlay);
        layoutTrace.Record("after overlay");
        // Capture after the shell's real footer/context pass has settled. CaptureState also contains
        // fit-derived zoom, so taking it immediately after the toolbar click races the layout pass
        // and mistakes a legitimate re-fit for error presentation rolling back gallery state.
        await LayoutAsync(shell);
        GalleryViewerState intendedSelection = viewer.CaptureState();
        Require(intendedSelection.ContextOpen, "Actual context action did not open the gallery context.");
        Task observed = (Task)ShellErrorCall(shell, "FlushGalleryPreferencesAsync")!;
        Task raw = ShellErrorField<Task>(shell, "_galleryPreferenceWrite");
        await observed.WaitAsync(Deadline); // The UI observer catches; the actual writer must still fault.
        layoutTrace.Record("write observed");
        await CheckShellFooterGeometryAsync(shell, viewer, player, overlayRequested: true);
        bool ioFailed = false;
        try { await raw.WaitAsync(Deadline); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ioFailed = true; }
        Require(ioFailed && raw.IsFaulted && host.PreferenceWriteCounts.Failed > 0,
            "The actual settings.json IO failure was hidden or its retry draft was dropped.");
        var failed = ShellErrorField<System.Collections.IDictionary>(host, "_failedFinalWrites");
        Require(failed.Contains("view") && ShellErrorField<int?>(shell, "_desiredGalleryVolume") == (availableAudio ? 61 : null)
            && ShellErrorField<bool?>(shell, "_desiredGalleryContext") == true,
            "Failed host draft/live desired volume or context was cleared by error observation.");
        GalleryPlaybackPreferences? desired = ShellErrorField<GalleryPlaybackPreferences?>(shell, "_desiredGalleryPlayback");
        Require(desired is { Mode: GalleryPlaybackMode.Manual, VideoRepeat: true, OverlayControls: true, AutoHideControls: true },
            "Save failure rolled back desired mode/layout to the old durable snapshot.");
        Require(host.Config.VideoVolume == 25 && host.Config.GalleryPlaybackMode == "Manual" && !host.Config.GalleryVideoRepeat,
            "A failed raw write was incorrectly published as durable success.");
        if (availableAudio)
            await UntilAsync(async () => (await player.InspectPlaybackAsync()).Volume == 61,
                "Native volume was rolled back by the real shell save-failure observer.");
        GalleryVideoPlayer.PlaybackEvidence intent = await player.InspectPlaybackAsync();
        Require(intent.State == expected && intent.LoopEnabled
            && (availableAudio ? !intent.Muted : intent.Muted == audioBefore.Muted && intent.Volume == audioBefore.Volume),
            "Real save failure altered Playing/Paused/repeat or available/unavailable audio intent.");
        SessionFeedbackStore store = ShellErrorField<SessionFeedbackStore>(shell, "_feedback");
        SessionFeedback failure = store.Entries.LastOrDefault(entry => entry.Operation == "preferences.gallery" && entry.Category == FeedbackCategory.Error)
            ?? throw new InvalidOperationException("Actual gallery preference failure was not retained centrally.");
        await UntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<FeedbackToastContent>().Any(content =>
            content.Entry is { } entry && SessionFeedbackStore.SameOccurrence(entry, failure)
            && content.IsEffectivelyVisible && content.IsAttachedToVisualTree()
            && content.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text => text.IsEffectivelyVisible
                && text.Bounds.Width > 0 && text.Bounds.Height > 0 && text.Text == failure.Summary)),
            "The recorded failure did not appear on the active gallery surface.");
        Require(!store.IsDismissed(failure), "Presenting the gallery preference failure acknowledged it.");
        await HoldAsync(TimeSpan.FromMilliseconds(600), () =>
        {
            Require(viewer.CaptureState() == intendedSelection
                && ErrorField<GalleryPlaybackPreferences>(viewer, "_playbackPreferences").VideoRepeat
                && Find<ToggleButton>(viewer, "GalleryOverlayToggle").IsChecked == true,
                "Failure presentation reverted the actual gallery mode/context/layout.");
            RequireNoShellErrorPresentation(shell);
        });
        await RequireShellNativeIntentAsync(player, intent, expected, "failed settings publication");
        Require(viewer.SetLayoutMenuOpen(true), "Gallery View could not be reopened.");
        await UntilAsync(() => viewer.GalleryView.IsOpen && viewer.GalleryView.EditorOf("gallery.view.repeat") is ToggleSwitch { IsChecked: true },
            "The failed save turned the shown Repeat video switch off.");
        viewer.SetLayoutMenuOpen(false);
        await UntilAsync(() => !viewer.GalleryView.IsOpen, "Gallery View did not close.");
        Directory.Delete(settings); // Remove only the owned empty directory; retry without replaying UI edits.
        await ((Task)ShellErrorCall(shell, "FlushGalleryPreferencesAsync")!).WaitAsync(Deadline);
        Task retriedRaw = ShellErrorField<Task>(shell, "_galleryPreferenceWrite");
        await retriedRaw.WaitAsync(Deadline);
        await UntilAsync(() => host.PreferenceWriteCounts.Failed == 0, "Explicit shell retry did not clear the failed host draft.");
        Config saved = Config.LoadConfig(Path.GetDirectoryName(settings)!);
        Require(retriedRaw.IsCompletedSuccessfully && saved.VideoVolume == expectedSavedVolume && saved.GalleryVideoRepeat
            && saved.GalleryContextOpen && saved.GalleryOverlayControls && saved.GalleryAutoHideControls,
            "Explicit retry failed to commit the retained volume/mode/context/layout draft.");
        Require(viewer.CaptureState() == intendedSelection, "Successful retry changed gallery selection/context.");
        await RequireShellNativeIntentAsync(player, intent, expected, "explicit retained-draft retry");
        RequireNoShellErrorPresentation(shell);
        Console.WriteLine($"SMOKE gallery-shell preferences PASS: {expected}, real settings.json IO fault, raw fault/draft retained, live intent unchanged, explicit retry durable");
    }

    private static async Task CheckShellFooterGeometryAsync(Window shell, GalleryViewer viewer,
        GalleryVideoPlayer player, bool overlayRequested)
    {
        bool fallback = ErrorField<bool>(viewer, "_nativeOverlayFallback");
        bool overlay = overlayRequested && !fallback;
        StackPanel footer = ErrorField<StackPanel>(viewer, overlay ? "_overlayFooter" : "_dockStack");
        Border context = Find<Border>(viewer, "GalleryContext");
        Border tools = Find<Border>(viewer, "GalleryOverlayControls");
        Control toolbar = Find<Control>(viewer, "GalleryToolbar");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        Control strip = viewer.Filmstrip;
        Control transport = player.TransportControl;
        Control[] surfaces = [footer, context, tools, toolbar, info, strip, transport];
        await LayoutAsync(shell);
        if (TopLevel.GetTopLevel(footer) is Window root && !ReferenceEquals(root, shell)) await LayoutAsync(root);
        await UntilAsync(() => ReferenceEquals(strip.Parent, footer) && ReferenceEquals(tools.Parent, footer)
            && ReferenceEquals(info.Parent, footer)
            && (fallback ? player.IsVisualAncestorOf(transport) : footer.IsVisualAncestorOf(transport))
            && surfaces.All(control => control.IsEffectivelyVisible
                && control.IsAttachedToVisualTree() && control.Bounds.Width > 0 && control.Bounds.Height > 0),
            $"Gallery footer or context did not settle: overlay={overlay}, fallback={fallback}.");
        bool nativeFooter = overlay && ErrorField<bool>(viewer, "_nativeOverlayActive");
        Require(TopLevel.GetTopLevel(footer) is Window footerRoot
            && (nativeFooter ? viewer.OwnsOverlayWindow(footerRoot) : ReferenceEquals(footerRoot, shell)),
            $"Gallery footer is in the wrong window: overlay={overlay}, native={nativeFooter}, fallback={fallback}.");

        Rect InViewer(Control control) => control.TranslatePoint(default, viewer) is { } origin
            ? new Rect(origin, control.Bounds.Size) : MediaInteractionSmokeHelpers.ScreenBoundsIn(control, viewer);
        Rect footerRect = InViewer(footer), contextRect = InViewer(context), toolsRect = InViewer(tools),
            toolbarRect = InViewer(toolbar), infoRect = InViewer(info), stripRect = InViewer(strip), transportRect = InViewer(transport);
        const double tolerance = 1; // Layout rounding, including coordinates mapped from the native overlay window.
        const double gap = WorkspaceMetrics.GalleryChromeGap;
        bool Near(double actual, double expected) => Math.Abs(actual - expected) <= tolerance;
        Require(Near(stripRect.Top - footerRect.Top, overlay || fallback ? gap : 0)
            && (fallback ? transportRect.Bottom <= stripRect.Top + tolerance : stripRect.Bottom <= transportRect.Top + tolerance)
            && transportRect.Bottom <= toolbarRect.Top + tolerance && toolsRect.Bottom <= infoRect.Top + tolerance
            && (overlay || Near(toolsRect.Top, stripRect.Bottom)),
            $"Gallery footer order or spacing changed: overlay={overlay}, fallback={fallback}, footer={footerRect}, "
            + $"filmstrip={stripRect}, video={transportRect}, tools={toolsRect}, toolbar={toolbarRect}, info={infoRect}.");

        if (viewer.IsContextOverPicture)
        {
            Require(contextRect.Bottom + gap <= footerRect.Top + tolerance,
                $"Context over the picture did not clear the visible footer: context={contextRect}, footer={footerRect}.");
        }
        else
        {
            Grid body = ErrorField<Grid>(viewer, "_body");
            Rect viewport = InViewer(Find<Grid>(viewer, "GalleryViewport"));
            Require(ReferenceEquals(context.Parent, body) && Grid.GetRowSpan(context) == 3
                && Near(InViewer(body).Bottom - contextRect.Bottom, gap)
                && Near(contextRect.Left - viewport.Right, GalleryViewer.PanelSplitterWidth)
                && footerRect.Right <= contextRect.Left + tolerance,
                $"The docked context must span the body and clear the visible footer: context={contextRect}, "
                + $"viewport={viewport}, footer={footerRect}, overlay={overlay}.");
        }
    }

    private static async Task CheckRealShellReaderReturnAsync(MainWindow shell, GalleryViewer viewer,
        GalleryVideoPlayer player, string expected)
    {
        var before = await player.InspectPlaybackAsync();
        GalleryViewerState selection = viewer.CaptureState();
        Window? overlayBeforeSuspend = ErrorField<bool>(viewer, "_nativeOverlayActive")
            ? TopLevel.GetTopLevel(ErrorField<Grid>(viewer, "_nativeVideoOverlay")) as Window : null;
        // Exact production shell boundaries: no fake suspended flag or viewer-only notice.
        // OpenMediaGalleryAsync has no archive thread to fetch; avoid creating a source/network request.
        ShellErrorCall(shell, "OpenGalleryReader");
        ShellErrorCall(shell, "SuspendGallery");
        await shell.GalleryCleanupTask.WaitAsync(Deadline);
        Require(ShellErrorField<bool>(shell, "_largeReaderOpen") && ShellErrorField<bool>(shell, "_gallerySuspended")
            && !shell.FindControl<ContentControl>("GalleryHost")!.IsVisible,
            "Actual shell Reader/suspend path did not hide and retire gallery playback.");
        Require(!player.IsVisible && overlayBeforeSuspend?.IsVisible != true,
            "Reader suspension left the player or its separate native overlay visible.");
        string operation = "fixture.gallery-reader-warning." + Guid.NewGuid().ToString("N");
        ShellErrorCall(shell, "ShowNotification", "Reader warning", "Private synthetic Reader warning",
            NotificationType.Warning, "gallery-reader-fixture", operation);
        SessionFeedbackStore store = ShellErrorField<SessionFeedbackStore>(shell, "_feedback");
        await UntilAsync(() => store.Entries.Any(entry => entry.Operation == operation)
            && shell.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("ShellActionErrorBanner")!.IsVisible,
            "Real Reader warning did not produce its actual shell banner.");
        Require(!ShellErrorCards(shell).Any(card => card.Content is FeedbackToastContent { Entry: { } entry }
            && entry.Operation == operation), "Real Reader warning was duplicated as a toast in addition to the shell banner.");
        SessionFeedback warning = store.Entries.Single(entry => entry.Operation == operation);
        Require(!store.IsDismissed(warning), "Reader warning was acknowledged without an explicit dismissal.");
        Button back = shell.ArchivePage.FindControl<Button>("ArchiveGalleryReturn")!;
        Require(back.IsVisible && back.IsEnabled, "Production Reader return action is unavailable.");
        Click(back); // Actual OnGalleryReturnClick -> ReturnToGallery, not direct flag manipulation.
        await shell.GalleryCleanupTask.WaitAsync(Deadline);
        await UntilAsync(async () => !ShellErrorField<bool>(shell, "_gallerySuspended")
            && shell.FindControl<ContentControl>("GalleryHost")!.IsVisible
            && Find<Button>(viewer, "GalleryVideoPlayPause").IsEnabled
            && (expected == "Playing" ? (await player.InspectPlaybackAsync()).State == "Playing"
                : (await player.InspectPlaybackAsync()).State is "Paused" or "Stopped" or "NothingSpecial"),
            "Gallery return lost prior Playing/non-playing intent.");
        Require(ReferenceEquals(viewer, ShellErrorField<GalleryViewer>(shell, "_gallery"))
            && viewer.CaptureState() == selection, "Reader return replaced the gallery or lost selection/context.");
        await HoldAsync(TimeSpan.FromMilliseconds(700), () =>
        {
            RequireNoShellErrorPresentation(shell);
            Require(!viewer.GetGalleryVisualDescendants().OfType<FeedbackToastContent>().Any(content => content.IsEffectivelyVisible),
                "Returning to the gallery replayed a previous warning or error locally.");
            SessionFeedback kept = store.Entries.Single(entry => entry.Id == warning.Id);
            Require(kept.Count == warning.Count && !store.IsDismissed(kept),
                "Hiding Reader feedback on gallery return deleted/acknowledged/requeued diagnostic history.");
        });
        // Existing reader resume recreates a paused video's verified backend as Ready/
        // Stopped on some VLC versions. Preserve non-playing intent, not a fabricated
        // native Paused state; initial mute policy on backend recreation is unchanged.
        var resumed = await player.InspectPlaybackAsync();
        await MediaInteractionSmokeHelpers.HoldStateAsync(player, resumed.State, "Reader warning and gallery return");
        var settled = await player.InspectPlaybackAsync();
        Require(settled.Volume == before.Volume && settled.LoopEnabled == before.LoopEnabled
            && (expected == "Playing" ? settled.State == "Playing"
                : settled.State != "Playing" && Math.Abs(settled.Time - resumed.Time) <= 120),
            "Reader warning/return changed volume/repeat or restarted the paused playback clock.");
        Console.WriteLine($"SMOKE gallery-shell Reader return PASS: prior={expected}, resumed={settled.State}, real banner/toast hidden on reentry, history retained/unacknowledged, playing/non-playing intent preserved");
    }

    private sealed class ShellGalleryLayoutTrace : IDisposable
    {
        private readonly Window _shell;
        private readonly GalleryViewer _viewer;
        private readonly Window? _overlay;
        private int _remaining = 40;
        private string? _last;
        private int _layoutEvents;

        internal ShellGalleryLayoutTrace(Window shell, GalleryViewer viewer)
        {
            _shell = shell; _viewer = viewer;
            _overlay = TopLevel.GetTopLevel(ErrorField<Grid>(viewer, "_nativeVideoOverlay")) as Window;
            shell.LayoutUpdated += OnLayout;
            if (_overlay != null) _overlay.LayoutUpdated += OnLayout;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        }
        private void OnLayout(object? sender, EventArgs args)
        {
            _layoutEvents++;
            Record(ReferenceEquals(sender, _shell) ? "main layout" : "overlay layout");
            if (_layoutEvents <= 128 && (_layoutEvents & (_layoutEvents - 1)) == 0)
                RecordPendingCallbacks("layout-event-" + _layoutEvents);
        }
        private void OnUnhandled(object sender, UnhandledExceptionEventArgs args) => RecordPendingCallbacks("unhandled-fatal");

        // Read-only, bounded harness diagnostics against the pinned framework.
        // Never invoke/dequeue callbacks or swallow/change the original exception.
        private void RecordPendingCallbacks(string phase)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                object? Field(object? target, string name) => target?.GetType().GetField(name, flags)?.GetValue(target);
                object? Property(object? target, string name) => target?.GetType().GetProperty(name, flags)?.GetValue(target);
                string Label(object? target) => ReferenceEquals(target, _shell) ? "shell"
                    : ReferenceEquals(target, _overlay) ? "video-overlay"
                    : target is Control control ? control.GetType().Name + ":" + control.Name
                    : target?.GetType().FullName ?? "null";
                object[] Queue(object? target, string name) => Field(target, name) is System.Collections.IEnumerable values
                    ? values.Cast<object>().Take(12).Select(value => (object)new
                    {
                        control = Label(value), root = value is Control control ? Label(TopLevel.GetTopLevel(control)) : null,
                        measureValid = Property(value, "IsMeasureValid"), arrangeValid = Property(value, "IsArrangeValid")
                    }).ToArray() : [];
                Type? type = typeof(Avalonia.Visual).Assembly.GetType("Avalonia.Media.MediaContext");
                object? media = type?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                var callbacks = Field(media, "_invokeOnRenderCallbacks") as System.Collections.IEnumerable;
                object[] pending = callbacks?.Cast<Delegate>().Take(12).Select(callback => (object)new
                {
                    method = callback.Method.DeclaringType?.FullName + "." + callback.Method.Name,
                    target = Label(callback.Target),
                    owner = Label(Property(Field(callback.Target, "_owner"), "RootVisual")),
                    queued = Field(callback.Target, "_queued"), running = Field(callback.Target, "_running"),
                    passes = Field(callback.Target, "_totalPassCount"), disposed = Field(callback.Target, "_disposed"),
                    measure = Queue(callback.Target, "_toMeasure"), arrange = Queue(callback.Target, "_toArrange")
                }).ToArray() ?? [];
                object[] roots = new[] { _shell, _overlay }.OfType<Window>().Distinct().Select(root =>
                {
                    object manager = typeof(TopLevel).GetProperty("LayoutManager", flags)!.GetValue(root)!;
                    return (object)new
                    {
                        owner = Label(root), queued = Field(manager, "_queued"), running = Field(manager, "_running"),
                        passes = Field(manager, "_totalPassCount"), disposed = Field(manager, "_disposed"),
                        measure = Queue(manager, "_toMeasure"), arrange = Queue(manager, "_toArrange"),
                        afterMeasure = Queue(manager, "_toArrangeAfterMeasure")
                    };
                }).ToArray();
                Console.WriteLine("SMOKE gallery-render-callbacks " + phase + ": "
                    + System.Text.Json.JsonSerializer.Serialize(new { layoutEvents = _layoutEvents, roots, pending }));
            }
            catch (Exception error)
            {
                Console.WriteLine("SMOKE gallery-render-callback diagnostic unavailable: " + error.GetType().Name + ": " + error.Message);
            }
        }
        internal void Record(string phase)
        {
            if (_remaining <= 0) return;
            var footer = ErrorField<StackPanel>(_viewer, "_overlayFooter");
            var context = ErrorField<Border>(_viewer, "_contextPanel");
            var native = ErrorField<Grid>(_viewer, "_nativeVideoOverlay");
            var surface = Player(_viewer).GetVisualDescendants().OfType<LibVLCSharp.Avalonia.VideoView>().SingleOrDefault();
            string state = System.Text.Json.JsonSerializer.Serialize(new
            {
                viewer = _viewer.Bounds.ToString(), viewport = Find<Grid>(_viewer, "GalleryViewport").Bounds.ToString(),
                nativeActive = ErrorField<bool>(_viewer, "_nativeOverlayActive"),
                video = surface?.Bounds.ToString(), footer = footer.Bounds.ToString(),
                contextInset = context.Margin.Bottom, contextInMain = ReferenceEquals(TopLevel.GetTopLevel(context), _shell),
                overlay = _overlay?.Bounds.ToString(), overlayWidth = _overlay?.Width.ToString(),
                overlayHeight = _overlay?.Height.ToString(), sizeToContent = _overlay?.SizeToContent.ToString(),
                overlayValid = native.IsArrangeValid,
                banner = _shell.GetVisualDescendants().OfType<MeowChan.Desktop.Controls.WorkspaceBanner>()
                    .FirstOrDefault(control => control.Name == "ShellActionErrorBanner")?.IsVisible
            });
            if (phase.EndsWith("layout", StringComparison.Ordinal) && state == _last) return;
            _last = state; _remaining--;
            Console.WriteLine($"SMOKE gallery-shell layout {phase}: {state}");
        }
        public void Dispose()
        {
            _shell.LayoutUpdated -= OnLayout;
            if (_overlay != null) _overlay.LayoutUpdated -= OnLayout;
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
        }
    }

    private static async Task RequireShellNativeIntentAsync(GalleryVideoPlayer player,
        GalleryVideoPlayer.PlaybackEvidence expectedIntent, string expectedState, string scenario)
    {
        await MediaInteractionSmokeHelpers.HoldStateAsync(player, expectedState, scenario);
        var after = await player.InspectPlaybackAsync();
        Require(after.Volume == expectedIntent.Volume && after.Muted == expectedIntent.Muted
            && after.LoopEnabled == expectedIntent.LoopEnabled, scenario + " changed native volume/mute/loop intent.");
    }

    private static NotificationCard[] ShellErrorCards(MainWindow shell) => shell.GetVisualDescendants()
        .OfType<NotificationCard>().Where(card => !card.IsClosing && !card.IsClosed).ToArray();
    private static void RequireNoShellErrorPresentation(MainWindow shell)
    {
        Require(!shell.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("ShellActionErrorBanner")!.IsVisible
            && !ShellErrorCards(shell).Any(card => card.Content is FeedbackToastContent { Entry: { } entry }
                && entry.Category is FeedbackCategory.Warning or FeedbackCategory.Error),
            "Shell banner/toast overlays the active gallery after an actual shell error/return.");
        object queued = ShellErrorField<object>(shell, "_startupNotifications");
        Require((int)queued.GetType().GetProperty("Count")!.GetValue(queued)! == 0,
            "Gallery error was queued for a later shell notification flood.");
    }
    private static void ShellErrorStopTimers(MainWindow shell)
    {
        foreach (string name in new[] { "_windowPreferenceTimer", "_galleryPreferenceTimer" })
            (ShellErrorField<object?>(shell, name) as DispatcherTimer)?.Stop();
    }
    private static T ShellErrorField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void ShellErrorSet(object target, string name, object value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static object? ShellErrorCall(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static T ErrorField<T>(GalleryViewer viewer, string name) =>
        (T)typeof(GalleryViewer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewer)!;
}
