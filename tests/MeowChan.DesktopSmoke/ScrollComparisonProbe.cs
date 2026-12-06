using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopSmoke;

// Keep this workload compatible with UIX-14 (68ae6235d). The comparison script installs these same sources in the baseline.
internal static class ScrollComparisonProbe
{
    internal delegate Task ProfileRun(MainWindow window, string surface, double stepDip, Action<double> scrollTo, Func<double> offset);

    internal static bool Enabled => Environment.GetEnvironmentVariable("MEOWCHAN_SCROLL_COMPARE") == "1";
    private const int SampleCount = 90;

    internal static async Task RunReaderAsync(MainWindow window, ProfileRun? profileRun = null)
    {
        var application = Application.Current!;
        ThemeVariant? theme = application.RequestedThemeVariant;
        double width = window.Width, height = window.Height;
        ArchivePage page = window.ArchivePage;
        ReaderMediaPreferences media = ReaderSmokeSetup.Choose(page, sidebar: false);
        try
        {
            application.RequestedThemeVariant = ThemeVariant.Dark;
            window.Width = 900;
            window.Height = 640;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 900, 640));
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
            await Program.WaitUntilAsync(() => !page.IsBusy);
            page.FindControl<TextBox>("ArchiveSearchText")!.Text = "Post width scroll";
            await page.ApplySearchAsync();
            page.FindControl<ListBox>("ArchiveThreads")!.SelectedIndex = 0;
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id.Thread == "9996");
            page.FindControl<Button>("ArchiveReadPosts")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var host = window.FindControl<ContentControl>("ReaderHost")!;
            await Program.WaitUntilAsync(() => host.IsEffectivelyVisible && !page.IsBusy);
            await page.MediaLoadTask;
            page.ReaderPostWidthPreference = Config.ReaderPostWidthFit;
            ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            ScrollViewer scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            await (profileRun ?? StandardAsync)(window, "reader", 48, value => scroll.Offset = new Vector(0, value), () => scroll.Offset.Y);
        }
        finally
        {
            application.RequestedThemeVariant = theme;
            ReaderSmokeSetup.Restore(page, media);
            window.Width = width;
            window.Height = height;
        }
    }

    internal static async Task RunGalleryAsync(MainWindow window, GalleryViewer viewer, GalleryEntry entry, ProfileRun? profileRun = null)
    {
        var application = Application.Current!;
        ThemeVariant? theme = application.RequestedThemeVariant;
        try
        {
            application.RequestedThemeVariant = ThemeVariant.Dark;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 1280, 900));
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigureFilmstrip(true, 72, Config.GalleryFilmstripPreloadDefault);
            // Repeat one cached asset to exercise the real filmstrip and isolate it from disk and decoder variation.
            GalleryEntry[] entries = Enumerable.Repeat(entry, 192).ToArray();
            await viewer.ShowAsync(entry, entries, 1, CancellationToken.None);
            await Program.WaitUntilAsync(() => viewer.IsFilmstripVisible && viewer.Filmstrip.ViewportWidth > 100 && viewer.Filmstrip.IsTileLoaded(0));
            await (profileRun ?? StandardAsync)(window, "gallery-filmstrip", 36, viewer.Filmstrip.ScrollTo,
                () => viewer.Filmstrip.ScrollOffset);
        }
        finally { application.RequestedThemeVariant = theme; }
    }

    private static Task StandardAsync(MainWindow window, string surface, double stepDip, Action<double> scrollTo, Func<double> offset) =>
        MeasureAsync(window, surface, "standard", stepDip, scrollTo, offset);

    internal static async Task MeasureAsync(MainWindow window, string surface, string profile,
        double stepDip, Action<double> scrollTo, Func<double> offset)
    {
        // Warm the same scrolling range with the same render scheduling as the measured pass.
        await SweepAsync(record: false);
        (double[] frameMs, long[] uiBytes, double actualDistanceDip) = await SweepAsync(record: true);
        double[] sorted = frameMs.Order().ToArray();
        Console.WriteLine("SCROLL_COMPARISON " + JsonSerializer.Serialize(new
        {
            surface, profile, widthDip = window.ClientSize.Width, heightDip = window.ClientSize.Height,
            scale = window.RenderScaling, variant = window.ActualThemeVariant.ToString(),
            stepDip, samples = SampleCount, actualDistanceDip, frameMs, uiBytesPerFrame = uiBytes,
            p95Ms = sorted[(int)Math.Ceiling(SampleCount * 0.95) - 1], uiBytes = uiBytes.Sum()
        }));

        async Task<(double[] FrameMs, long[] UiBytes, double Distance)> SweepAsync(bool record)
        {
            scrollTo(0);
            window.UpdateLayout();
            await AfterRenderAsync(window);
            double startOffset = offset();
            if (Math.Abs(startOffset) > 1)
                throw new InvalidOperationException($"{surface}/{profile} did not reset to the start: {startOffset:F2} DIP.");
            var times = new double[SampleCount];
            var allocations = new long[SampleCount];
            for (int step = 0; step < SampleCount; step++)
            {
                Dispatcher.UIThread.VerifyAccess();
                var completion = new TaskCompletionSource<(long Timestamp, long Bytes)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Action finish = () => completion.TrySetResult((Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread()));
                Action<TimeSpan> onFrame = _ => Dispatcher.UIThread.Post(finish, DispatcherPriority.Background);
                Task<(long Timestamp, long Bytes)> done = completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
                long timestamp = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                scrollTo((step + 1) * stepDip);
                window.UpdateLayout();
                window.RequestAnimationFrame(onFrame);
                var end = await done;
                if (!record) continue;
                times[step] = Stopwatch.GetElapsedTime(timestamp, end.Timestamp).TotalMilliseconds;
                allocations[step] = end.Bytes - before;
            }
            double distance = offset() - startOffset;
            if (Math.Abs(distance - SampleCount * stepDip) > 1)
                throw new InvalidOperationException($"{surface}/{profile} scrolled {distance:F2} DIP; expected {SampleCount * stepDip:F2} DIP.");
            return (times, allocations, distance);
        }
    }

    private static Task AfterRenderAsync(Window window)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() => done.TrySetResult(), DispatcherPriority.Background));
        return done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
