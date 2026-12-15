using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Testing;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

/// <summary>Native-window Fit checks; every successful decode reads a verified offline manifest.</summary>
internal static class GalleryFitChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        string? requestedLanguage = Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_TEST_LANGUAGE");
        string? requestedTheme = Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_TEST_THEME");
        if (!string.IsNullOrEmpty(requestedLanguage)) Texts.SetLanguage(requestedLanguage);
        if (!string.IsNullOrEmpty(requestedTheme))
        {
            ThemeVariant theme = requestedTheme.Equals("dark", StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Dark : ThemeVariant.Light;
            Application.Current!.RequestedThemeVariant = theme;
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == theme);
        }
        CheckNativeFitTargets();
        string directory = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-fit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        object? previousContent = window.Content;
        await using GalleryViewer initialViewer = new();
        GalleryViewer viewer = initialViewer;
        DecodeProbe probe = new();
        viewer.DecodeImageAsync = probe.DecodeAsync;
        Image image = null!;
        Grid viewport = null!;
        // StopAsync is terminal (6251d86 removes the chrome and info footer from the tree and never
        // restores them), so every fresh scenario needs a new viewer instead of reusing a stopped one.
        async Task ReplaceViewerAsync()
        {
            await viewer.StopAsync();
            await viewer.DisposeAsync();
            viewer = new GalleryViewer { DecodeImageAsync = probe.DecodeAsync };
            // ResizeAsync measures the picture plus both docked rows, including before the first decode.
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences().WithControlsOverlay(false));
            viewer.SetRating(3, error: null);
            window.Content = viewer;
            await Program.WaitUntilAsync(() => viewer.GetGalleryVisualDescendants().Any(control => control is Image { Name: "GalleryImage" }));
            viewer.SetPosition("Fit integration", false, false);
            viewer.SetWarnings("Retained manifest warning");
            image = Control<Image>(viewer, "GalleryImage");
            viewport = Control<Grid>(viewer, "GalleryViewport");
        }
        async Task ResetAsync(GalleryEntry entry)
        {
            await ReplaceViewerAsync(); await ResizeAsync(viewer, 760, 500);
            await viewer.ShowAsync(entry, CancellationToken.None); await SettledAsync();
        }
        Exception? failureBeforeCleanup = null;
        try
        {
            GalleryEntry large = await FixtureAsync(directory, "large", 6000, 4000, SKColors.DarkOrange);
            GalleryEntry small = await FixtureAsync(directory, "small", 224, 255, SKColors.CornflowerBlue);
            await ReplaceViewerAsync();
            await ResizeAsync(viewer, 760, 500);
            await viewer.ShowAsync(large, CancellationToken.None);
            await SettledAsync();
            Require(image.Source is Bitmap, "Initial verified Fit did not publish an image.");
            AssertTarget(viewer, image, viewport, 6000, 4000);
            int beforeBurst = probe.Calls.Count;
            await ResizeAsync(viewer, 800, 525); await Task.Delay(25);
            await ResizeAsync(viewer, 850, 555); await Task.Delay(25);
            await ResizeAsync(viewer, 950, 625);
            long finalResize = Stopwatch.GetTimestamp();
            await Program.WaitUntilAsync(() => probe.Calls.Count > beforeBurst && probe.Active == 0);
            await SettledAsync();
            Require(probe.Calls.Count == beforeBurst + 1, "A resize burst decoded intermediate Fit targets.");
            Require(Stopwatch.GetElapsedTime(finalResize, probe.Calls[^1].Started).TotalMilliseconds >= 100,
                "Fit resize decode did not wait for the trailing debounce.");
            AssertTarget(viewer, image, viewport, 6000, 4000);
            Bitmap retained = (Bitmap)image.Source!;
            int beforeShrink = probe.Calls.Count;
            await ResizeAsync(viewer, 780, 510); await SettledAsync();
            await ResizeAsync(viewer, 905, 595); await SettledAsync();
            Require(probe.Calls.Count == beforeShrink && ReferenceEquals(retained, image.Source),
                "Shrink or growth covered by the retained Fit decoded again.");
            Require(probe.Calls.All(call => call.Request is GalleryDecodeRequest.Fit), "Automatic resize requested Original.");

            // Oversized control layout exercises the cap without resizing the native window.
            await ResetAsync(large);
            int capStart = probe.Calls.Count;
            await ResizeAsync(viewer, 7000, 5000);
            await Program.WaitUntilAsync(() => probe.Calls.Count == capStart + 1 && probe.Active == 0);
            AssertTarget(viewer, image, viewport, 6000, 4000);
            Bitmap capped = (Bitmap)image.Source!;
            Require((long)capped.PixelSize.Width * capped.PixelSize.Height > 15_900_000,
                "Oversized viewport did not reach the 16 MP Fit cap.");
            int cappedCalls = probe.Calls.Count;
            await ResizeAsync(viewer, 7600, 5600); await SettledAsync();
            await ResizeAsync(viewer, 760, 500); await SettledAsync();
            Require(probe.Calls.Count == cappedCalls && ReferenceEquals(capped, image.Source),
                "Growth above the Fit cap or subsequent shrink decoded another buffer.");
            Require(probe.Calls.Skip(capStart).All(call => call.Request is GalleryDecodeRequest.Fit),
                "Capped automatic Fit requested Original.");

            // Start with a context-reduced viewport so closing it really requires more pixels.
            await ReplaceViewerAsync(); await ResizeAsync(viewer, 1100, 800);
            Click(viewer, "GalleryToggleContext"); viewer.UpdateLayout();
            await Program.WaitUntilAsync(() => Control<Border>(viewer, "GalleryContext").IsVisible && viewport.Bounds.Width < 900);
            int contextStart = probe.Calls.Count;
            await viewer.ShowAsync(large, CancellationToken.None); await SettledAsync();
            AssertTarget(viewer, image, viewport, 6000, 4000);
            double contextViewportWidth = viewport.Bounds.Width;
            int contextInitialCalls = probe.Calls.Count;
            Click(viewer, "GalleryToggleContext"); viewer.UpdateLayout();
            await Program.WaitUntilAsync(() => !Control<Border>(viewer, "GalleryContext").IsVisible && viewport.Bounds.Width > contextViewportWidth + 100);
            await Program.WaitUntilAsync(() => probe.Calls.Count == contextInitialCalls + 1 && probe.Active == 0);
            AssertTarget(viewer, image, viewport, 6000, 4000);
            object? contextFull = image.Source;
            Click(viewer, "GalleryToggleContext"); viewer.UpdateLayout(); await SettledAsync();
            Click(viewer, "GalleryToggleContext"); viewer.UpdateLayout(); await SettledAsync();
            Require(!viewer.CaptureState().ManualZoom && ReferenceEquals(contextFull, image.Source)
                && probe.Calls.Count == contextInitialCalls + 1,
                "Repeated automatic context open/close failed to reuse the larger Fit.");
            Require(probe.Calls.Skip(contextStart).All(call => call.Request is GalleryDecodeRequest.Fit),
                "Automatic context layout requested Original.");

            // A noncancelable old Fit must stay the sole active operation; only the latest pending target runs.
            await ResetAsync(large);
            DecodeGate latestGate = probe.HoldNext();
            await ResizeAsync(viewer, 830, 545); await latestGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            object? oldImage = image.Source;
            int whileHeld = probe.Calls.Count;
            await ResizeAsync(viewer, 880, 580);
            await ResizeAsync(viewer, 950, 625);
            await SettledAsync();
            Require(probe.Calls.Count == whileHeld && ReferenceEquals(oldImage, image.Source),
                "A pending Fit started concurrently or replaced the retained image before completion.");
            List<object?> publications = new();
            image.PropertyChanged += TrackPublication;
            latestGate.Release.TrySetResult();
            await Program.WaitUntilAsync(() => probe.Calls.Count == whileHeld + 1 && probe.Active == 0);
            await SettledAsync();
            image.PropertyChanged -= TrackPublication;
            Require(!publications.Any(source => ReferenceEquals(source, latestGate.Decoded)), "Superseded Fit published stale pixels.");
            AssertTarget(viewer, image, viewport, 6000, 4000);
            void TrackPublication(object? sender, AvaloniaPropertyChangedEventArgs args)
            { if (args.Property == Image.SourceProperty) publications.Add(image.Source); }

            await ResetAsync(large);
            DecodeGate switchGate = probe.HoldNext();
            await ResizeAsync(viewer, 890, 585); await switchGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task switchTask = viewer.ShowAsync(small, CancellationToken.None);
            switchGate.Release.TrySetResult();
            await switchTask.WaitAsync(TimeSpan.FromSeconds(5)); await SettledAsync();
            Require(image.Source is Bitmap switched && switched.PixelSize == new PixelSize(224, 255),
                "Image switch published the previous asset's delayed Fit.");
            int beforeSmallOriginal = probe.Calls.Count;
            Click(viewer, "GalleryActual"); await SettledAsync();
            Require(probe.Calls.Count == beforeSmallOriginal, "A complete small Fit was decoded again for 1:1.");
            Require(Math.Abs(image.Width * window.RenderScaling - 224) < 0.01,
                "Small Fit reuse lost physical-pixel 1:1 geometry.");

            await ResetAsync(large);
            DecodeGate zoomGate = probe.HoldNext();
            await ResizeAsync(viewer, 890, 585); await zoomGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Click(viewer, "GalleryActual"); zoomGate.Release.TrySetResult();
            await Program.WaitUntilAsync(() => image.Source is Bitmap original && original.PixelSize.Width == 6000);
            object? full = image.Source;
            await ResizeAsync(viewer, 950, 625); await SettledAsync();
            Require(ReferenceEquals(full, image.Source) && viewer.CaptureState().ManualZoom,
                "Delayed Fit or resize downgraded Original/manual zoom.");
            Click(viewer, "GalleryFit"); await SettledAsync();
            Require(ReferenceEquals(full, image.Source), "Returning to Fit discarded reusable Original pixels.");

            // Growing Fit past a slight manual zoom must preserve an Original already in flight.
            await ResetAsync(large);
            DecodeGate originalGate = probe.HoldNext();
            object? beforeOriginal = image.Source;
            Click(viewer, "GalleryPlus");
            await originalGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(viewer.CaptureState().ManualZoom && probe.Calls[^1].Request is GalleryDecodeRequest.Original,
                "A slight zoom did not start the controlled Original decode.");
            double slightZoom = viewer.CaptureState().PhysicalZoom;
            int originalCalls = probe.Calls.Count;
            await ResizeAsync(viewer, 950, 625); await SettledAsync();
            Require(GalleryGeometry.Fit(6000, 4000, viewport.Bounds.Width, viewport.Bounds.Height, window.RenderScaling) > slightZoom,
                "Resize fixture did not grow Fit above the previous slight manual zoom.");
            Require(!originalGate.Cancellation.IsCancellationRequested && probe.Calls.Count == originalCalls && ReferenceEquals(beforeOriginal, image.Source),
                "Automatic Fit canceled or replaced the Original already in flight.");
            originalGate.Release.TrySetResult();
            await Program.WaitUntilAsync(() => ReferenceEquals(image.Source, originalGate.Decoded) && probe.Active == 0);
            await SettledAsync();
            Require(probe.Calls.Count == originalCalls && image.Source is Bitmap enlargedOriginal && enlargedOriginal.PixelSize.Width == 6000,
                "Automatic Fit queued a replacement or downgraded the completed Original.");

            // A failed Fit decode is a neutral, recoverable media-unavailable state (f3ed52f): the image is
            // cleared, the error goes to diagnostics, image commands stop, and unchanged layout churn does
            // not retry. Showing the media again recovers it.
            await ResetAsync(large);
            List<GalleryDiagnosticNotice> notices = new();
            Action<GalleryDiagnosticNotice> collect = notices.Add;
            viewer.DiagnosticNotice += collect;
            probe.FailNext = true;
            await ResizeAsync(viewer, 890, 585);
            await Program.WaitUntilAsync(() => notices.Any(notice => notice.MediaUnavailable && notice.Message.Contains("controlled Fit failure")));
            viewer.DiagnosticNotice -= collect;
            int failedCalls = probe.Calls.Count;
            Require(image.Source == null, "A failed Fit decode left a stale image visible.");
            Require(viewer.FileOnlyShown && viewer.RetryMediaButton.IsEffectivelyVisible && viewer.RetryMediaButton.IsEffectivelyEnabled
                && !string.IsNullOrWhiteSpace(viewer.FileOnlyTextValue)
                && !viewer.FileOnlyTextValue.Contains("controlled Fit failure", StringComparison.Ordinal),
                "A failed Fit decode did not show the recoverable media error without technical details.");
            Require(!Control<Button>(viewer, "GalleryFit").IsEnabled, "Image commands stayed enabled after a failed Fit decode.");
            viewer.InvalidateMeasure(); viewer.UpdateLayout(); await SettledAsync();
            Require(probe.Calls.Count == failedCalls, "An unchanged failed Fit target was retried automatically.");
            await viewer.ShowAsync(large, CancellationToken.None);
            await Program.WaitUntilAsync(() => probe.Calls.Count == failedCalls + 1 && probe.Active == 0); await SettledAsync();
            Require(image.Source is Bitmap && !viewer.FileOnlyShown && string.IsNullOrEmpty(Control<TextBlock>(viewer, "GalleryStatus").Text)
                && Control<Button>(viewer, "GalleryFit").IsEnabled, "Showing the media again did not recover from the failed Fit decode.");
            AssertTarget(viewer, image, viewport, 6000, 4000);

            await ResetAsync(large);
            DecodeGate stopGate = probe.HoldNext();
            await ResizeAsync(viewer, 890, 585); await stopGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await viewer.StopAsync(); stopGate.Release.TrySetResult();
            await Program.WaitUntilAsync(() => probe.Active == 0); await SettledAsync();
            Require(image.Source == null, "Closing published a delayed Fit after StopAsync.");

            await ReplaceViewerAsync(); await ResizeAsync(viewer, 760, 500);
            DecodeGate cancellationGate = probe.HoldNext();
            using (CancellationTokenSource cancellation = new())
            {
                Task canceledShow = viewer.ShowAsync(large, cancellation.Token);
                await cancellationGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                cancellation.Cancel(); cancellationGate.Release.TrySetResult();
                await canceledShow.WaitAsync(TimeSpan.FromSeconds(5)); await SettledAsync();
                Require(image.Source == null, "Canceled session published a noncancelable decode result.");
            }

            // Plan V4: a rotation is a view transform. The picture turns, Fit follows the swapped shape, nothing is decoded again
            // for it, a new medium is upright, and the live region says it.
            await ResetAsync(large);
            double uprightZoom = viewer.CaptureState().PhysicalZoom;
            int beforeRotate = probe.Calls.Count;
            Click(viewer, "GalleryRotate"); await SettledAsync();
            Require(viewer.Rotation == 90 && viewer.CaptureState().Rotation == 90 && !viewer.CaptureState().ManualZoom,
                "Rotating a fitted image did not turn it and keep Fit.");
            Require(viewer.CaptureState().PhysicalZoom < uprightZoom, "A turned 3:2 picture did not fit its swapped shape.");
            Require(image.RenderTransform is Avalonia.Media.TransformGroup group && group.Children.OfType<Avalonia.Media.RotateTransform>().Single().Angle == 90,
                "The image's render transform did not carry the rotation.");
            Require(probe.Calls.Skip(beforeRotate).All(call => call.Request is GalleryDecodeRequest.Fit), "Rotating requested Original.");
            await Program.WaitUntilAsync(() => viewer.ViewAnnouncementText.Contains("90"));
            for (int turn = 0; turn < 3; turn++) viewer.RotateView();
            await SettledAsync();
            Require(viewer.Rotation == 0 && Math.Abs(viewer.CaptureState().PhysicalZoom - uprightZoom) < 1e-9, "Four turns did not return to the upright Fit.");
            viewer.RotateView(); await SettledAsync();
            await viewer.ShowAsync(small, CancellationToken.None); await SettledAsync();
            Require(viewer.Rotation == 0, "A new medium did not start upright.");

            GalleryEntry tall = await FixtureAsync(directory, "tall", 1000, 12000, SKColors.DarkCyan);
            await ResetAsync(tall);
            await CheckFitModesAsync(window, viewer, tall, small);

            List<long> resident = new(); List<double> latencies = new();
            int perfStart = probe.Calls.Count;
            for (int cycle = 0; cycle < 6; cycle++)
            {
                await ResetAsync(large);
                object? compact = image.Source;
                PrintState($"cycle-{cycle}-compact", viewer, image, viewport, probe);
                AssertTarget(viewer, image, viewport, 6000, 4000);
                Stopwatch latency = Stopwatch.StartNew();
                await ResizeAsync(viewer, 950, 625);
                PrintState($"cycle-{cycle}-resized", viewer, image, viewport, probe);
                try { await Program.WaitUntilAsync(() => !ReferenceEquals(compact, image.Source) && probe.Active == 0); }
                catch { PrintState($"cycle-{cycle}-timeout", viewer, image, viewport, probe); throw; }
                latencies.Add(latency.Elapsed.TotalMilliseconds);
                await ResizeAsync(viewer, 760, 500); await SettledAsync();
                if (cycle % 2 == 1)
                {
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    using Process process = Process.GetCurrentProcess(); process.Refresh(); resident.Add(process.WorkingSet64);
                }
            }
            Require(probe.Calls.Skip(perfStart).All(call => call.Request is GalleryDecodeRequest.Fit), "Resize performance cycles decoded Original.");
            Require(probe.Calls.Count - perfStart == 12, "Six Fit cycles did not perform exactly six initial and six upgrade decodes.");
            Require(resident[^1] - resident[0] < 128L * 1024 * 1024, "Repeated Fit cycles retained excessive native decoded memory.");
            Require(probe.MaximumActive == 1, "Viewer allowed multiple active decodes.");
            Program.CaptureWindow(window, $"smoke-gallery-fit-{window.RenderScaling:0.0}-{Texts.Language}-{window.ActualThemeVariant}.png");
            Console.WriteLine("SMOKE gallery-fit metrics: " + JsonSerializer.Serialize(new {
                scale = window.RenderScaling, language = MeowChan.Desktop.Localization.Texts.Language,
                theme = window.ActualThemeVariant.ToString(), source = "6000x4000",
                cycles = 6, decodes = probe.Calls.Count - perfStart, maximumActive = probe.MaximumActive,
                upgradeLatencyMilliseconds = latencies, workingSetBytesAfter2_4_6Cycles = resident
            }));
            Console.WriteLine("SMOKE gallery-fit: physical targets, trailing latest resize, retained shrink, single worker, switch/zoom/stop/cancel races, small original reuse, failure/retry and real decode memory cycles passed.");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                probe.ReleaseAll(); await viewer.StopAsync(); await viewer.DisposeAsync();
                await Program.WaitUntilAsync(() => probe.Active == 0);
                window.Content = previousContent;
                Directory.Delete(directory, true);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in GalleryFitChecks: " + exception));
        }
    }

    private static async Task CheckFitModesAsync(MainWindow window, GalleryViewer viewer, GalleryEntry tall, GalleryEntry small)
    {
        T Find<T>(string id) where T : Control =>
            viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);
        Image image = Find<Image>("GalleryImage");
        Grid viewport = Find<Grid>("GalleryViewport");
        TextBlock quality = Find<TextBlock>("GalleryQuality");
        List<GalleryFitMode> choices = new();
        viewer.FitModeChanged += choices.Add;

        void Select(string id)
        {
            viewer.SetOverflowOpen(true);
            ToggleButton row = viewer.OverflowItems.OfType<ToggleButton>()
                .Single(button => AutomationProperties.GetAutomationId(button) == id);
            Require(row.IsEnabled, $"Fit mode {id} was unavailable for the picture.");
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(row.IsChecked == true, $"Fit mode {id} was not marked as selected.");
            viewer.SetOverflowOpen(false);
            viewer.UpdateLayout();
        }

        void Press(Key key)
        {
            KeyEventArgs input = new() { RoutedEvent = InputElement.KeyDownEvent, Source = viewer, Key = key };
            viewer.RaiseEvent(input);
            Require(input.Handled, $"The fit viewport did not handle {key}.");
        }

        void AssertPosition(double position)
        {
            string expected = Texts.T("gallery.fitMode.position", position.ToString("P0", Texts.Culture));
            Require(quality.Text?.Contains(expected, StringComparison.Ordinal) == true,
                $"Expected '{expected}', got '{quality.Text}'.");
        }

        Select("gallery.fit-width");
        double displayedWidth = image.Width;
        double displayedHeight = image.Height;
        Require(Math.Abs(displayedWidth - viewport.Bounds.Width) < 1
            && Math.Abs(displayedHeight - 12 * displayedWidth) < 1, "Width mode did not fill the viewport with the 1000 × 12000 image.");
        Require(image.TranslatePoint(default, viewport) is { } top && Math.Abs(top.Y) < 1,
            "The top of the image was outside the viewport at the start of width fit.");
        AssertPosition(0);

        using (Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true))
        {
            Point point = viewport.TranslatePoint(new Point(5, 5), window)!.Value;
            viewport.RaiseEvent(new PointerWheelEventArgs(viewport, pointer, window, point, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, -1)));
        }
        Require(viewer.CaptureState().PanY < (displayedHeight - viewport.Bounds.Height) / 2, "The wheel did not scroll down.");
        double afterWheel = viewer.CaptureState().PanY;
        Press(Key.Down);
        Require(viewer.CaptureState().PanY < afterWheel, "Down did not continue scrolling the tall image.");
        double pageHeight = viewport.Bounds.Height;
        double bottomPan = (pageHeight - displayedHeight) / 2;
        int pages = (int)Math.Ceiling((viewer.CaptureState().PanY - bottomPan) / pageHeight);
        for (int page = 0; page < pages && viewer.CaptureState().PanY > bottomPan + 0.01; page++)
        {
            double beforePage = viewer.CaptureState().PanY;
            Press(Key.PageDown);
            double expected = Math.Max(bottomPan, beforePage - pageHeight);
            Require(Math.Abs(viewer.CaptureState().PanY - expected) < 0.01,
                "Page Down did not scroll by one viewport or stop at the bottom edge.");
        }
        Require(image.TranslatePoint(new Point(0, displayedHeight), viewport) is { } bottom
            && Math.Abs(bottom.Y - viewport.Bounds.Height) < 1, "Page Down could not reach the bottom of the image.");
        AssertPosition(1);
        Press(Key.PageUp);
        Require(viewer.CaptureState().PanY > (viewport.Bounds.Height - displayedHeight) / 2, "Page Up did not scroll back.");

        await viewer.ShowAsync(small, CancellationToken.None);
        await viewer.ShowAsync(tall, CancellationToken.None);
        Require(Math.Abs(image.Width - viewport.Bounds.Width) < 1, "Media navigation reset the width mode.");
        AssertPosition(0);
        viewer.RotateView();
        Select("gallery.fit-height");
        Require(Math.Abs(image.Width - viewport.Bounds.Height) < 1, "Height mode did not fill the rotated image's short axis.");
        double beforeRight = viewer.CaptureState().PanX;
        Press(Key.Right);
        Require(viewer.CaptureState().PanX < beforeRight && viewer.CaptureState().PanY == 0,
            "Right did not scroll horizontally in height mode.");
        Select("gallery.fit");
        Require(viewer.CaptureState().PanX == 0 && viewer.CaptureState().PanY == 0
            && choices.SequenceEqual(new[] { GalleryFitMode.Width, GalleryFitMode.Height, GalleryFitMode.Fit }),
            "Mode changes did not publish the chosen preference once each or Fit retained a scroll offset.");
        Console.WriteLine("SMOKE gallery-fit modes: 1000 × 12000 width fit, wheel, arrows, page keys, both edges, position and media navigation passed.");
    }

    private static void PrintState(string stage, GalleryViewer viewer, Image image, Grid viewport, DecodeProbe probe)
    {
        Console.WriteLine("SMOKE gallery-fit diagnostic: " + JsonSerializer.Serialize(new {
            stage, viewer = viewer.Bounds.ToString(), viewport = viewport.Bounds.ToString(),
            bitmap = (image.Source as Bitmap)?.PixelSize.ToString(), state = viewer.CaptureState(),
            active = probe.Active, calls = probe.Calls.Count,
            recentRequests = probe.Calls.TakeLast(4).Select(call => call.Request.ToString()).ToArray(),
            status = Control<TextBlock>(viewer, "GalleryStatus").Text
        }));
    }

    private static void CheckNativeFitTargets()
    {
        foreach (var fixture in new[] {
            (Width: 100, Height: 200, ViewWidth: 73d, ViewHeight: 109d),
            (Width: 1, Height: 2000, ViewWidth: 1d, ViewHeight: 500d),
            (Width: 17, Height: 11, ViewWidth: 1d, ViewHeight: 1d),
            (Width: 5001, Height: 4000, ViewWidth: 20000d, ViewHeight: 20000d) })
        {
            using SKBitmap source = new(fixture.Width, fixture.Height);
            using (SKCanvas canvas = new(source)) canvas.Clear(SKColors.MediumPurple);
            using SKImage encodedImage = SKImage.FromBitmap(source);
            using SKData data = encodedImage.Encode(SKEncodedImageFormat.Png, 100);
            using MemoryStream stream = new(data.ToArray());
            GalleryImageInfo info = GalleryImageDecoder.Inspect(stream);
            PixelSize target = GalleryFitTarget.Calculate(info, new(fixture.ViewWidth, fixture.ViewHeight));
            stream.Position = 0;
            using Bitmap decoded = GalleryImageDecoder.DecodeFit(stream, target);
            Require(decoded.PixelSize == target, $"Native Fit {fixture.Width}x{fixture.Height} decoded {decoded.PixelSize}, expected {target}.");
            Require(target.Width >= 1 && target.Height >= 1 && (long)target.Width * target.Height <= GalleryFitTarget.MaximumPixels,
                "Native Fit decoded an invalid or over-cap buffer.");
            Console.WriteLine($"SMOKE gallery-fit native target: source={fixture.Width}x{fixture.Height}; target={target}; actual={decoded.PixelSize}");
        }
    }

    // Sizes stay at or above the main window minimum (760x500). The gallery footer grew with
    // rating, tag, slideshow and overlay tools and wraps into several rows; at the former 360x260
    // it consumed the whole viewer, leaving a zero-height media area and no Fit target to verify.
    private static async Task ResizeAsync(GalleryViewer viewer, double width, double height)
    {
        viewer.Width = width; viewer.Height = height; viewer.UpdateLayout();
        Grid viewport = Control<Grid>(viewer, "GalleryViewport");
        Border tools = Control<Border>(viewer, "GalleryOverlayControls");
        Border caption = Control<Border>(viewer, "GalleryOverlayInfo");
        // Parent Bounds can update before its children. Wait for the actual
        // media area AND the reserved footer before Show captures its Fit target.
        await Program.WaitUntilAsync(() =>
        {
            if (Math.Abs(viewer.Bounds.Width - width) >= 1 || Math.Abs(viewer.Bounds.Height - height) >= 1
                || viewport.Bounds.Width < width - 9 || viewport.Bounds.Width > width + 1
                || viewport.Bounds.Height <= 0 || tools.Bounds.Height <= 0 || caption.Bounds.Height <= 0
                || !tools.IsEffectivelyVisible || !caption.IsEffectivelyVisible
                || viewport.TranslatePoint(default, viewer) is not Point mediaOrigin
                || tools.TranslatePoint(default, viewer) is not Point toolsOrigin
                || caption.TranslatePoint(default, viewer) is not Point captionOrigin) return false;
            double mediaBottom = mediaOrigin.Y + viewport.Bounds.Height;
            double toolsBottom = toolsOrigin.Y + tools.Bounds.Height;
            double captionBottom = captionOrigin.Y + caption.Bounds.Height;
            // GL1: a bottom filmstrip band shown in the dock is the dock's first row, so the tools no longer sit directly under the
            // viewport: the band (its height and margins) sits between them. A hidden or top strip adds nothing.
            Control? band = viewer.GetGalleryVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => control.Name == "GalleryFilmstrip" && control.IsEffectivelyVisible && control.Parent is Control { Name: "GalleryDock" });
            double bandSpace = band == null ? 0 : band.Bounds.Height + band.Margin.Top + band.Margin.Bottom;
            double footerHeight = bandSpace + tools.Bounds.Height + tools.Margin.Top + tools.Margin.Bottom
                + caption.Bounds.Height + caption.Margin.Top + caption.Margin.Bottom;
            return Math.Abs(mediaOrigin.Y) < 1 && Math.Abs(mediaBottom + bandSpace + tools.Margin.Top - toolsOrigin.Y) < 1
                && Math.Abs(toolsBottom + tools.Margin.Bottom + caption.Margin.Top - captionOrigin.Y) < 1
                && Math.Abs(captionBottom + caption.Margin.Bottom - height) < 1
                && Math.Abs(viewport.Bounds.Height + footerHeight - height) < 1;
        }, () => $"requested {width} × {height}; viewer {viewer.Bounds}; media {viewport.Bounds} at {viewport.TranslatePoint(default, viewer)}; "
            + $"tools {tools.Bounds} at {tools.TranslatePoint(default, viewer)}, margin {tools.Margin}, visible {tools.IsEffectivelyVisible}; "
            + $"info {caption.Bounds} at {caption.TranslatePoint(default, viewer)}, margin {caption.Margin}, visible {caption.IsEffectivelyVisible}");
    }

    private static Task SettledAsync() => Task.Delay(350);

    private static void AssertTarget(GalleryViewer viewer, Image image, Grid viewport, int width, int height)
    {
        double scale = TopLevel.GetTopLevel(viewer)!.RenderScaling;
        PixelSize target = GalleryFitTarget.Calculate(new(width, height, "Png", false), new(viewport.Bounds.Width * scale, viewport.Bounds.Height * scale));
        Bitmap bitmap = (Bitmap)image.Source!;
        Require(Math.Abs(bitmap.PixelSize.Width - target.Width) <= 1 && Math.Abs(bitmap.PixelSize.Height - target.Height) <= 1,
            $"Fit pixels {bitmap.PixelSize} do not match physical viewport target {target} at scale {scale}.");
        Require((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height <= 16_000_000, "Fit exceeded 16 MP.");
    }

    private static T Control<T>(GalleryViewer viewer, string name) where T : Avalonia.Controls.Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void Click(GalleryViewer viewer, string name) => Control<Button>(viewer, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static async Task<GalleryEntry> FixtureAsync(string parent, string name, int width, int height, SKColor color)
    {
        string directory = Path.Combine(parent, name); Directory.CreateDirectory(directory);
        byte[] bytes;
        using (SKBitmap bitmap = new(width, height))
        {
            using (SKCanvas canvas = new(bitmap))
            {
                canvas.Clear(color);
                using SKPaint paint = new() { Color = SKColors.White, StrokeWidth = 3 };
                for (int x = 0; x < width; x += 37) canvas.DrawLine(x, 0, width - x, height, paint);
            }
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            bytes = data.ToArray();
        }
        string fileName = name + ".png";
        await File.WriteAllBytesAsync(Path.Combine(directory, fileName), bytes);
        object record = new { MediaIdentifier = name, SourceUrl = "https://offline.invalid/" + name, FileName = fileName,
            Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes)) };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new {
            Version = 1, Entries = new Dictionary<string, object> { [fileName] = record } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = manifest.GetPage().Single();
        return new GalleryEntry(new GalleryAssetKey(new ResourceId("4chan", "g", "123"), directory, asset.AssetId),
            manifest, asset, new CapturedPost(name, 0, PostFieldPresence.Html, Html: "<p>Fit race fixture</p>"), null, false, false);
    }

    private sealed record DecodeCall(GalleryDecodeRequest Request, long Started);
    private sealed class DecodeGate
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Bitmap? Decoded { get; set; }
        internal CancellationToken Cancellation { get; set; }
    }
    private sealed class DecodeProbe
    {
        internal List<DecodeCall> Calls { get; } = new();
        internal int Active { get; private set; }
        internal int MaximumActive { get; private set; }
        internal bool FailNext { get; set; }
        private DecodeGate? _next;
        private readonly List<DecodeGate> _gates = new();
        internal DecodeGate HoldNext() { DecodeGate gate = new(); _gates.Add(gate); _next = gate; return gate; }
        internal void ReleaseAll() { foreach (DecodeGate gate in _gates) gate.Release.TrySetResult(); }
        internal async Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodeAsync(GalleryEntry entry, GalleryDecodeRequest request, CancellationToken cancellation)
        {
            Calls.Add(new(request, Stopwatch.GetTimestamp())); Active++; MaximumActive = Math.Max(MaximumActive, Active);
            DecodeGate? gate = _next; _next = null;
            bool fail = FailNext; FailNext = false;
            try
            {
                if (fail) throw new IOException("controlled Fit failure");
                // Ignore cancellation only for a controlled codec race, returning ownership to the viewer.
                var decoded = await GalleryImageDecoder.DecodeAsync(entry, request, gate == null ? cancellation : CancellationToken.None);
                if (gate != null)
                {
                    gate.Decoded = decoded.Bitmap; gate.Cancellation = cancellation; gate.Entered.TrySetResult();
                    await gate.Release.Task;
                }
                return decoded;
            }
            finally { Active--; }
        }
    }
}
