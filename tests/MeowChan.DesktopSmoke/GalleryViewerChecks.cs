using MeowChan.Testing;
using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

/// <summary>Real verified original/fit decode and layout, on the existing isolated harness display.</summary>
internal static class GalleryViewerChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        string directory = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-gallery-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        object? content = window.Content;
        GalleryViewer viewer = new();
        try
        {
            // Alternating single-pixel stripes beyond 1200px reveal accidental preview upscaling.
            using SKBitmap source = new(2401, 1601);
            using (SKCanvas canvas = new(source))
            {
                canvas.Clear(SKColors.White);
                using SKPaint pen = new() { Color = SKColors.Black, StrokeWidth = 1, IsAntialias = false };
                for (int x = 0; x < source.Width; x += 2) canvas.DrawLine(x + 0.5f, 0, x + 0.5f, source.Height, pen);
            }
            using SKImage image = SKImage.FromBitmap(source);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            byte[] bytes = data.ToArray();
            // Deliberately nonstandard suffix: decoder must inspect the verified contents.
            string path = Path.Combine(directory, "detail.data");
            await File.WriteAllBytesAsync(path, bytes);
            object entry = new { MediaIdentifier = "1", SourceUrl = "https://offline.invalid/detail", FileName = "detail.data",
                Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes)) };
            await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new {
                Version = 1, Entries = new Dictionary<string, object> { ["detail.data"] = entry } }));
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
            MediaAssetReference asset = manifest.GetPage().Single();
            GalleryEntry selected = new(new GalleryAssetKey(new ResourceId("4chan", "g", "123"), directory, asset.AssetId),
                manifest, asset, new CapturedPost("124", 0, PostFieldPresence.Html, Html: "<script>unsafe()</script><p>Gallery &amp; context</p>"), null, true, false);
            window.Content = viewer;
            viewer.SetPosition("Gallery smoke", false, true);
            await Program.WaitUntilAsync(() => viewer.Bounds.Width > 100 && GalleryControl<Grid>(viewer, "GalleryViewport").Bounds.Height > 100);
            viewer.SetScope("Images of matching threads · 52 threads");
            var reports = new List<GalleryDiagnosticNotice>();
            viewer.DiagnosticNotice += reports.Add;
            await viewer.ShowAsync(selected, CancellationToken.None);
            // The warning must leave the focus where it is. Since the auto-hide rule of 15.11. (29c270672) the way back is hidden and not
            // focusable while the controls are auto-hidden, which they may already be here, so the focus rests on the gallery surface: the
            // owner of the keys in every chrome state.
            Require(viewer.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), viewer), "Could not focus gallery before warning.");
            object? warningFocus = window.FocusManager?.GetFocusedElement();
            GalleryViewerState warningSelection = viewer.CaptureState();
            long warningRevision = viewer.AssociationRevision;
            viewer.SetWarnings("Manifest warning retained");
            GalleryDiagnosticNotice warning = reports.Single();
            Require(warning.Operation == "source-warning" && warning.Entry?.EntryKey == selected.EntryKey
                && warning.Revision == warningRevision && warning.Message == "Manifest warning retained" && !warning.MediaUnavailable,
                "Manifest warning lost its exact central diagnostic identity.");
            Require(ReferenceEquals(warningFocus, window.FocusManager?.GetFocusedElement()) && viewer.CaptureState() == warningSelection,
                "Manifest warning changed focus or gallery selection/context/zoom.");
            void RequireCentralWarning()
            {
                Require(reports.Count(report => report.Operation == "source-warning") == 1 && reports.Contains(warning)
                    && string.IsNullOrEmpty(GalleryControl<TextBlock>(viewer, "GalleryWarnings").Text),
                    "Manifest warning was lost/reported again or leaked into inline technical text.");
            }
            if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_FAVORITES_ONLY") == "1")
            {
                await GalleryFavoriteChecks.RunAsync(window, viewer, selected);
                return;
            }
            if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_FOCUS_ONLY") == "1")
            {
                await GalleryFocusChecks.RunAsync(window, viewer, selected);
                return;
            }
            if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_THEME_ONLY") == "1")
            {
                // Same verified asset, distinct post associations: exercise the real
                // virtualized selector popup without the full reader workflow.
                GalleryEntry[] associations = Enumerable.Range(1, 54).Select(index => selected with
                {
                    Post = new CapturedPost((124 + index).ToString(), index, PostFieldPresence.Html,
                        Html: "<p>Gallery theme association " + index + "</p>")
                }).Prepend(selected).ToArray();
                viewer.RefreshEntries(selected, associations, viewer.AssociationRevision + 1);
                await GalleryCaptionChecks.CheckLiveThemeAsync(window, viewer, expectedAssociations: associations.Length);
                Console.WriteLine("SMOKE gallery theme-only: verified image, live Light/Dark/Light, context/help/chrome/info/status colors, selector contrast and popup association passed.");
                return;
            }
            RequireCentralWarning();
            Require(GalleryControl<TextBlock>(viewer, "GalleryScope").Text!.Contains("52"), "Loading an image discarded the frozen scope.");
            Image displayed = GalleryControl<Image>(viewer, "GalleryImage");
            Require(displayed.Source is Bitmap fit && fit.PixelSize.Width < 2401, "Fit did not use a bounded display-sized decode.");
            Require(!GalleryControl<Border>(viewer, "GalleryContext").IsVisible, "Context must start closed.");
            Click(GalleryControl<Button>(viewer, "GalleryActual"));
            await Program.WaitUntilAsync(() => displayed.Source is Bitmap bitmap && bitmap.PixelSize.Width == 2401);
            double scale = TopLevel.GetTopLevel(viewer)!.RenderScaling;
            Require(Math.Abs(displayed.Width * scale - 2401) < 0.01, "1:1 does not map source pixels to physical display pixels.");
            using MemoryStream original = new();
            ((Bitmap)displayed.Source!).Save(original, PngBitmapEncoderOptions.Default);
            using SKBitmap actual = SKBitmap.Decode(original.ToArray());
            Require(actual.GetPixel(2000, 800) != actual.GetPixel(2001, 800), "Original single-pixel details beyond 1200px were lost.");
            GalleryViewerState state = viewer.CaptureState();
            Click(GalleryControl<Button>(viewer, "GalleryToggleContext"));
            Require(GalleryControl<Border>(viewer, "GalleryContext").IsVisible, "Post context did not open.");
            Program.CaptureWindow(window, "smoke-gallery-original-context.png");
            await viewer.ShowAsync(selected, CancellationToken.None); viewer.RestoreState(state);
            await Program.WaitUntilAsync(() => displayed.Source is Bitmap bitmap && bitmap.PixelSize.Width == 2401);
            Require(viewer.CaptureState().ManualZoom, "Reader return lost manual zoom.");
            // Repeated completed originals measure native decoded-memory behaviour, not only cache counts.
            List<long> resident = new();
            for (int cycle = 0; cycle < 12; cycle++)
            {
                await viewer.ShowAsync(selected, CancellationToken.None);
                Click(GalleryControl<Button>(viewer, "GalleryActual"));
                await Program.WaitUntilAsync(() => displayed.Source is Bitmap bitmap && bitmap.PixelSize.Width == 2401);
                if (cycle % 3 == 2)
                {
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    using Process process = Process.GetCurrentProcess(); process.Refresh(); resident.Add(process.WorkingSet64);
                }
            }
            Console.WriteLine("SMOKE gallery resident-byte samples after 3/6/9/12 original replacements: " + string.Join(", ", resident));
            Require(resident[^1] - resident[1] < 96L * 1024 * 1024, "Repeated original replacement shows excessive retained decoded memory.");
            GalleryControl<Button>(viewer, "GalleryClose").Focus();
            foreach (NavigationDirection direction in new[] { NavigationDirection.Next, NavigationDirection.Previous })
                for (int tab = 0; tab < 30; tab++)
                {
                    window.FocusManager!.TryMoveFocus(direction);
                    Require(window.FocusManager.GetFocusedElement() is Visual focus && (focus == viewer || focus.GetVisualAncestors().Contains(viewer)),
                        "Tab navigation escaped the viewer.");
                }
            Click(GalleryControl<Button>(viewer, "GalleryFit"));
            Require(!viewer.CaptureState().ManualZoom, "Fit did not reset manual zoom.");
            // Keep the small fixture below the available narrow-window viewport even with
            // docked controls: the below-Fit zoom test requires room for a full 10% step.
            // The 224x255 image did not establish Fit > 1.1 in narrow-window runs;
            // when Fit is below 1.1, the real 1.1x command correctly exceeds it.
            const int smallWidth = 112, smallHeight = 127;
            // Small originals must fill one viewport axis in Fit while 1:1 stays physical-pixel sized.
            string smallDirectory = Path.Combine(directory, "small");
            Directory.CreateDirectory(smallDirectory);
            using (SKBitmap smallSource = new(smallWidth, smallHeight))
            using (SKImage smallImage = SKImage.FromBitmap(smallSource))
            using (SKData smallData = smallImage.Encode(SKEncodedImageFormat.Png, 100))
            {
                byte[] smallBytes = smallData.ToArray();
                await File.WriteAllBytesAsync(Path.Combine(smallDirectory, "small.png"), smallBytes);
                object smallManifestEntry = new { MediaIdentifier = "2", SourceUrl = "https://offline.invalid/small",
                    FileName = "small.png", Length = smallBytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(smallBytes)), Md5 = Convert.ToBase64String(MD5.HashData(smallBytes)) };
                await File.WriteAllTextAsync(Path.Combine(smallDirectory, ".meowchan-manifest.json"),
                    JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { ["small.png"] = smallManifestEntry } }));
            }
            MediaAssetSnapshot smallManifest = await MediaAssetReader.OpenAsync(smallDirectory);
            MediaAssetReference smallAsset = smallManifest.GetPage().Single();
            GalleryEntry smallEntry = new(new GalleryAssetKey(new ResourceId("4chan", "g", "123"), smallDirectory, smallAsset.AssetId),
                smallManifest, smallAsset, new CapturedPost("125", 0, PostFieldPresence.Html, Html: "<p>Small image context</p>"),
                null, false, false);
            await viewer.ShowAsync(smallEntry, CancellationToken.None);
            Grid viewport = GalleryControl<Grid>(viewer, "GalleryViewport");
            double smallScale = TopLevel.GetTopLevel(viewer)!.RenderScaling;
            // A standalone viewer reserves 16 DIP on each edge for its chrome.
            Size PictureArea() => new(viewport.Bounds.Width - 2 * WorkspaceMetrics.Space16,
                viewport.Bounds.Height - 2 * WorkspaceMetrics.Space16);
            void CheckSmallFit(string stage)
            {
                Size area = PictureArea();
                double expected = GalleryGeometry.Fit(smallWidth, smallHeight, area.Width, area.Height, smallScale);
                Require(Math.Abs(viewer.CaptureState().PhysicalZoom - expected) < 0.001
                    && (Math.Abs(displayed.Width - area.Width) < 1 || Math.Abs(displayed.Height - area.Height) < 1)
                    && displayed.Width <= area.Width + 1 && displayed.Height <= area.Height + 1,
                    $"{stage}: Fit must fill the picture area without cropping. Image {displayed.Width} × {displayed.Height}, area {area}.");
            }
            Require(viewer.CaptureState().PhysicalZoom > 1, "Small image Fit did not upscale.");
            CheckSmallFit("Small image");
            Click(GalleryControl<Button>(viewer, "GalleryActual"));
            Require(Math.Abs(displayed.Width * smallScale - smallWidth) < 0.01 && Math.Abs(displayed.Height * smallScale - smallHeight) < 0.01,
                "Small image 1:1 did not map source pixels to physical pixels.");
            double smallFit = GalleryGeometry.Fit(smallWidth, smallHeight,
                PictureArea().Width, PictureArea().Height, smallScale);
            Require(smallFit > 1.1, $"Small-image zoom fixture lacks a below-Fit step: fit={smallFit}, viewport={viewport.Bounds}.");
            Click(GalleryControl<Button>(viewer, "GalleryPlus"));
            Console.WriteLine($"SMOKE small-image zoom: source={smallWidth}x{smallHeight}, viewport={viewport.Bounds}, scale={smallScale}, fit={smallFit}, actual={viewer.CaptureState().PhysicalZoom}");
            Require(Math.Abs(viewer.CaptureState().PhysicalZoom - 1.1) < 0.001
                && viewer.CaptureState().PhysicalZoom < smallFit,
                "Zoom-in from small-image 1:1 did not retain the actual 10% step below Fit.");
            GalleryViewerState smallState = viewer.CaptureState();
            double fullViewportWidth = viewport.Bounds.Width;
            Click(GalleryControl<Button>(viewer, "GalleryToggleContext"));
            Border context = GalleryControl<Border>(viewer, "GalleryContext");
            await Program.WaitUntilAsync(() => context.IsVisible &&
                (viewer.Bounds.Width < 850 || viewport.Bounds.Width < fullViewportWidth - 20));
            Require(Math.Abs(displayed.Width * smallScale - smallWidth * smallState.PhysicalZoom) < 0.01,
                "Opening context reset below-Fit manual zoom.");
            await viewer.ShowAsync(smallEntry, CancellationToken.None); viewer.RestoreState(smallState);
            Require(Math.Abs(viewer.CaptureState().PhysicalZoom - smallState.PhysicalZoom) < 0.001,
                "Restoring a small image lost below-Fit manual zoom.");
            Require(!context.IsVisible, "Restoring the small image did not close its context panel.");
            Click(GalleryControl<Button>(viewer, "GalleryFit"));
            double initialViewportWidth = viewport.Bounds.Width;
            viewer.Width = Math.Max(600, viewer.Bounds.Width - 100);
            await Program.WaitUntilAsync(() => Math.Abs(viewport.Bounds.Width - initialViewportWidth) > 20);
            CheckSmallFit("After resize");
            viewer.Width = double.NaN;
            await viewer.ShowAsync(selected, CancellationToken.None);
            // Cancel 100 superseded verified reads. Only the final generation may publish pixels.
            Task[] switches = Enumerable.Range(0, 100).Select(_ => viewer.ShowAsync(selected, CancellationToken.None)).ToArray();
            await Task.WhenAll(switches).WaitAsync(TimeSpan.FromSeconds(30));
            Require(displayed.Source is Bitmap, "Rapid image changes lost the current image.");
            int moves = 0; viewer.MoveRequested += delta => moves += delta;
            Click(GalleryControl<Button>(viewer, "GalleryPrevious"));
            Require(moves == 0, "Disabled previous navigation crossed the first-image boundary.");
            Click(GalleryControl<Button>(viewer, "GalleryNext"));
            Require(moves == 1, "Next button did not request exactly one image.");
            await File.WriteAllBytesAsync(path, "changed"u8.ToArray());
            await viewer.ShowAsync(selected, CancellationToken.None);
            Require(displayed.Source == null && viewer.FileOnlyShown && viewer.RetryMediaButton.IsEffectivelyVisible
                && !string.IsNullOrWhiteSpace(viewer.FileOnlyTextValue),
                "Changed manifest bytes produced a stale or unverified image.");
            await File.WriteAllBytesAsync(path, bytes);
            // Empty-state actions belong to a live viewer. StopAsync permanently closes
            // this instance; late notices/empty-state results must not revive it.
            int readRequests = 0;
            viewer.ReadPostsRequested += () => readRequests++;
            await viewer.SetEmpty("No saved images", true);
            Require(GalleryControl<Button>(viewer, "GalleryReadPosts").IsVisible, "Empty gallery lost Read posts action.");
            Click(GalleryControl<Button>(viewer, "GalleryReadPosts"));
            Require(readRequests == 1, "Empty gallery Read posts did not request the reader exactly once.");
            RequireCentralWarning();
            Task closingLoad = viewer.ShowAsync(selected, CancellationToken.None);
            await viewer.StopAsync(); await closingLoad;
            Require(displayed.Source == null, "A canceled decode published pixels after closing.");
            int closedRequest = viewer.MediaRequestGeneration, closedReports = reports.Count;
            await viewer.SetEmpty("Late empty result after close", true);
            Require(viewer.MediaRequestGeneration == closedRequest && reports.Count == closedReports
                && displayed.Source == null && readRequests == 1,
                "A late empty-state result revived a stopped viewer or emitted a diagnostic/action.");
            Console.WriteLine("SMOKE gallery: verified offline fit/original, >1200px pixel detail, physical 1:1, context, restore and 100 superseded loads passed.");
        }
        finally { await viewer.StopAsync(); window.Content = content; Directory.Delete(directory, true); }
    }
    private static T GalleryControl<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
