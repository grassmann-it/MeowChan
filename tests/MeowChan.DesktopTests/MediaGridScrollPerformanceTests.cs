using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaGridScrollPerformanceTests(ITestOutputHelper output)
{
    private const int TileCount = 2_000;
    private const int ScrollSteps = 50;
    private const int WarmupSteps = 8;
    private const int MaxRealizedTiles = 120;
    private static readonly TimeSpan MeasurementDeadline = TimeSpan.FromMinutes(2);
    // Same 50 ms interaction budget as BottomDockVirtualizationTests. Use p95 across 50 steps
    // to leave room for isolated scheduling pauses in the integration test runner.
    private const double MaxStepP95Milliseconds = 50;
    // Managed UI-thread bytes, averaged over the scroll. Skia pixel buffers and worker allocations are separate.
    private const long MaxMeanBytesPerStep = 512 * 1024;

    [Fact]
    public void MediaGridKeepsScrollWorkWithinViewportBudget() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string language = Texts.Language;
        string? motion = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? reduced = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", "on");
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
            MeasureGrid();
        }
        finally
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", motion);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", reduced);
            Texts.SetLanguage(language);
        }
    }, timeout: MeasurementDeadline);

    private void MeasureGrid()
    {
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        MediaPage page = new(_ => throw new InvalidOperationException("The scroll fixture uses synthetic rows."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = async (_, token) =>
            {
                // Keep the real loading presentation in flight and let scrolling cancel it.
                // The time budget covers the UI, independent of disk and decoder speed.
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            }
        };
        ListBox grid = page.Grid;
        grid.ItemsSource = Enumerable.Range(0, TileCount).Select(CreateRow).ToArray();
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return MediaLibraryTileView.PendingThumbnailLoads > pendingBefore;
            }, "the first visible tiles to enter the thumbnail load path");
            Assert.Equal(TileCount, grid.ItemCount);
            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot);
            ScrollViewer scroll = Assert.IsAssignableFrom<ScrollViewer>(panel.FindAncestorOfType<ScrollViewer>());
            double distance = panel.ItemHeight / 2;
            Assert.True(scroll.Extent.Height - scroll.Viewport.Height > ScrollSteps * distance);

            for (int step = 1; step <= WarmupSteps; step++) ScrollAndLayout(window, scroll, step * distance);
            ScrollAndLayout(window, scroll, 0);
            using (WriteableBitmap frame = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame()))
                Assert.True(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0);

            ScrollSample[] samples = new ScrollSample[ScrollSteps];
            ScrollWorkProbe.Sample[,] phases = new ScrollWorkProbe.Sample[ScrollSteps, (int)ScrollWorkProbe.Phase.Count];
            int layoutPasses = 0;
            window.LayoutUpdated += (_, _) => layoutPasses++;
            int peakRealized = 0;
            for (int step = 0; step < samples.Length; step++)
            {
                double target = (step + 1) * distance;
                double previous = scroll.Offset.Y;
                using ScrollWorkProbe probe = new();
                long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                scroll.Offset = new Vector(0, target);
                window.UpdateLayout();
                long layoutEnd = Stopwatch.GetTimestamp();
                (double dispatcherMs, double tickMs) = Render(window);
                long renderEnd = Stopwatch.GetTimestamp();
                long bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
                samples[step] = new(Stopwatch.GetElapsedTime(start, layoutEnd).TotalMilliseconds,
                    Stopwatch.GetElapsedTime(layoutEnd, renderEnd).TotalMilliseconds, dispatcherMs, tickMs, bytes);
                for (int phase = 0; phase < phases.GetLength(1); phase++)
                    phases[step, phase] = probe[(ScrollWorkProbe.Phase)phase];

                Assert.True(scroll.Offset.Y > previous, $"Scroll offset did not advance at step {step + 1}.");
                peakRealized = Math.Max(peakRealized, grid.GetRealizedContainers().Count());
            }

            double stepP95 = P95(samples.Select(sample => sample.LayoutMs + sample.RenderMs));
            double meanBytes = samples.Average(sample => sample.Bytes);
            double meanLayoutMs = samples.Average(sample => sample.LayoutMs);
            double layoutP95 = P95(samples.Select(sample => sample.LayoutMs));
            double meanRenderMs = samples.Average(sample => sample.RenderMs);
            double renderP95 = P95(samples.Select(sample => sample.RenderMs));
            output.WriteLine(FormattableString.Invariant($"{TileCount} tiles / {ScrollSteps} steps"));
            output.WriteLine(FormattableString.Invariant($"Layout mean/p95 {meanLayoutMs:F2}/{layoutP95:F2} ms, notifications {layoutPasses}"));
            output.WriteLine(FormattableString.Invariant($"Render + dispatcher mean/p95 {meanRenderMs:F2}/{renderP95:F2} ms"));
            output.WriteLine(FormattableString.Invariant($"Render timer p95 {P95(samples.Select(sample => sample.TickMs)):F2} ms, dispatcher + trailing layout p95 {P95(samples.Select(sample => sample.DispatcherMs)):F2} ms"));
            for (int phase = 0; phase < phases.GetLength(1); phase++)
            {
                ScrollWorkProbe.Sample[] values = Enumerable.Range(0, ScrollSteps).Select(step => phases[step, phase]).ToArray();
                output.WriteLine(FormattableString.Invariant($"{(ScrollWorkProbe.Phase)phase}: {values.Sum(value => value.Calls)} calls, inclusive p95 {P95(values.Select(value => value.Milliseconds)):F2} ms/step, mean {values.Average(value => value.Bytes):F0} UI bytes/step"));
            }
            output.WriteLine(FormattableString.Invariant($"Total p95 {stepP95:F2} ms, mean UI bytes {meanBytes:F0}, peak realized {peakRealized}"));
            Assert.Null(grid.ContainerFromIndex(0));
            Assert.InRange(peakRealized, 1, MaxRealizedTiles);
            Assert.InRange(stepP95, 0, MaxStepP95Milliseconds);
            Assert.InRange(meanBytes, 0, MaxMeanBytesPerStep);
        }
        finally
        {
            try { page.EndLifetime(); }
            finally { window.Close(); }
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads <= pendingBefore,
                "the scroll fixture's cancelled preview loads to release their slots");
        }
    }

    private static void ScrollAndLayout(Window window, ScrollViewer scroll, double offset)
    {
        scroll.Offset = new Vector(0, offset);
        window.UpdateLayout();
        Render(window);
    }

    private static (double DispatcherMs, double TickMs) Render(Window window)
    {
        long start = Stopwatch.GetTimestamp();
        Dispatcher.UIThread.RunJobs();
        long beforeTick = Stopwatch.GetTimestamp();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        long afterTick = Stopwatch.GetTimestamp();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (Stopwatch.GetElapsedTime(start, beforeTick).TotalMilliseconds + Stopwatch.GetElapsedTime(afterTick).TotalMilliseconds,
            Stopwatch.GetElapsedTime(beforeTick, afterTick).TotalMilliseconds);
    }

    private static double P95(IEnumerable<double> samples) =>
        samples.Order().ElementAt((int)Math.Ceiling(ScrollSteps * .95) - 1);

    private static MediaLibraryTileRow CreateRow(int index)
    {
        string id = index.ToString(CultureInfo.InvariantCulture);
        MediaLibraryEntry entry = new(new ResourceId("offline", "media", "100"), "Scroll fixture", 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "100", 0, null, index, null,
            null, id, null, 1024, id, "original", $"media-{id}.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false);
        return new MediaLibraryTileRow(new MediaLibraryTile(entry, [entry]), index);
    }

    private readonly record struct ScrollSample(double LayoutMs, double RenderMs, double DispatcherMs, double TickMs, long Bytes);
}
