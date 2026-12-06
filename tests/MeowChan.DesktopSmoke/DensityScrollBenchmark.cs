using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopSmoke;

internal static class DensityScrollBenchmark
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("MEOWCHAN_DENSITY_PERF") == "1";

    internal static async Task CheckWorkspaceAsync(MainWindow window)
    {
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
        Config saved = window.SessionHost.Config;
        Config draft = saved.Clone();
        var body = window.FindControl<Grid>("WorkspaceBody")!;
        var table = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        var title = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
        var footer = window.FindControl<Border>("WorkspaceNavigation")!;
        var intake = window.FindControl<TextBox>("UrlInput")!;
        var add = window.FindControl<Button>("AddUrlButton")!;
        var footerButtons = window.FindControl<StackPanel>("WorkspaceNavigationButtons")!;
        var captionButtons = window.FindControl<StackPanel>("WindowCaptionButtons")!;
        double widthBefore = window.Width;
        double heightBefore = window.Height;
        var app = Application.Current!;
        Avalonia.Styling.ThemeVariant? variantBefore = app.RequestedThemeVariant;
        try
        {
            window.Height = 640;
            // TS-70 matrix: Light/Dark x theme profile x three widths at 150 % display. Every cell is captured, none may clip,
            // and the outer form (title bar 40, square caption, fixed footer) is identical in all of them.
            foreach ((Avalonia.Styling.ThemeVariant variant, string variantName) in new[] { (Avalonia.Styling.ThemeVariant.Dark, "dark"), (Avalonia.Styling.ThemeVariant.Light, "light") })
            foreach ((string profile, int shape, int density, double height) in new[] { ("standard", 100, 100, 32d), ("square-compact", 0, 80, 28d), ("round-roomy", 150, 125, 40d) })
            foreach (double width in new[] { 860d, 900d, 1440d })
            {
                app.RequestedThemeVariant = variant;
                window.Width = width;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, 640));
                if (Math.Abs(window.RenderScaling - 1.5) > 0.025)
                    throw new InvalidOperationException($"The density layout matrix needs a 150% display. Current scale {window.RenderScaling}.");

                draft.PersonalAppearance = draft.PersonalAppearance with { DensityPercent = density, ShapePercent = shape };
                if (!ThemeRuntime.TryApplyConfiguration(draft, out _))
                    throw new InvalidOperationException("Could not apply the density layout settings.");
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                LayoutTokens layout = DesignTokenRuntime.Current(window.ActualThemeVariant).Layout;
                string scene = $"{variantName}-{profile}-{width:0}";
                if (Math.Abs(title.Bounds.Height - 40) > 1 || Math.Abs(footer.Bounds.Height - 40) > 1
                    || table.RowHeight != height || body.Margin != layout.PageInset)
                    throw new InvalidOperationException($"Unexpected table, page or chrome geometry in {scene}.");
                if (title.CornerRadius != default || captionButtons.Children.OfType<Button>().Any(button => button.CornerRadius != default))
                    throw new InvalidOperationException($"The title bar or a caption button is rounded in {scene}.");
                foreach (Control control in new Control[] { intake, add })
                {
                    if (!Fits(control, body) || control.Bounds.Height < 27.5 || control.Bounds.Width < 27.5)
                        throw new InvalidOperationException($"{control.Name} is clipped or too small in {scene}.");
                }
                foreach (Button button in footerButtons.Children.OfType<Button>().Where(button => button.IsVisible))
                {
                    if (!Fits(button, footer))
                        throw new InvalidOperationException($"{button.Name} is clipped in {scene}.");
                }
                Program.CaptureWindow(window, $"smoke-density-{scene}.png");
            }
        }
        finally
        {
            app.RequestedThemeVariant = variantBefore;
            ThemeRuntime.TryApplyConfiguration(saved, out _);
            window.Width = widthBefore;
            window.Height = heightBefore;
        }

        static bool Fits(Control control, Control parent) => control.TranslatePoint(default, parent) is { } at
            && at.X >= -1 && at.Y >= -1 && at.X + control.Bounds.Width <= parent.Bounds.Width + 1
            && at.Y + control.Bounds.Height <= parent.Bounds.Height + 1;
    }

    private const int SampleCount = 90;

    /// <summary>TS-70: one surface is scrolled under density 80/100/125 % and shape 0/100/150 %, each twice (Standard first and last, so drift shows).
    /// Each run prints <c>DENSITY_SCROLL {json}</c>; the p95 frame time and UI allocations of a non-standard setting must stay within
    /// <c>MEOWCHAN_PERF_MAX_RATIO</c> (default 1.5, plus a 2 ms floor) of Standard, or the run fails.</summary>
    internal static async Task RunAsync(MainWindow window, string surface, double stepDip, Action<double> scrollTo, Func<double> offset)
    {
        if (!double.IsFinite(stepDip) || stepDip <= 0) throw new InvalidOperationException("The density fixture must scroll.");
        Config saved = window.SessionHost.Config;
        Config draft = saved.Clone();
        var runs = new List<(string axis, int percent, double p95, long bytes)>();
        try
        {
            // axis, percent; Standard (100) brackets every axis so a warm-up or thermal drift cannot hide a regression.
            foreach ((string axis, int percent) in new[]
                     {
                         ("density", 100), ("density", 80), ("density", 125), ("density", 125), ("density", 80), ("density", 100),
                         ("shape", 100), ("shape", 0), ("shape", 150), ("shape", 150), ("shape", 0), ("shape", 100)
                     })
            {
                draft.PersonalAppearance = axis == "density"
                    ? saved.PersonalAppearance with { DensityPercent = percent }
                    : saved.PersonalAppearance with { ShapePercent = percent };
                if (!ThemeRuntime.TryApplyConfiguration(draft, out _))
                    throw new InvalidOperationException("Could not apply the " + axis + " benchmark settings.");

                // Warm the render path and recycle containers through the same range before sampling.
                for (int step = 0; step <= SampleCount; step++)
                {
                    scrollTo(step * stepDip);
                    window.UpdateLayout();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                }

                scrollTo(0);
                window.UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                double startOffset = offset();
                long uiBytes = 0;
                var frameTimes = new double[SampleCount];
                for (int step = 0; step < SampleCount; step++)
                {
                    var frame = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                    long start = Stopwatch.GetTimestamp();
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    scrollTo((step + 1) * stepDip);
                    window.UpdateLayout();
                    uiBytes += GC.GetAllocatedBytesForCurrentThread() - before;
                    window.RequestAnimationFrame(_ => frame.TrySetResult(Stopwatch.GetTimestamp()));
                    long rendered = await frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    frameTimes[step] = Stopwatch.GetElapsedTime(start, rendered).TotalMilliseconds;
                }
                if (offset() < startOffset + 2 * stepDip)
                    throw new InvalidOperationException($"The {axis} {surface} fixture did not scroll through its sample range.");

                Array.Sort(frameTimes);
                double p95 = frameTimes[(int)Math.Ceiling(SampleCount * 0.95) - 1];
                runs.Add((axis, percent, p95, uiBytes));
                // `density` carries the density percent as before; `shape` is the radius scale in percent for the shape axis.
                Console.WriteLine("DENSITY_SCROLL " + JsonSerializer.Serialize(new
                {
                    surface, axis, density = axis == "density" ? percent : draft.PersonalAppearance.DensityPercent, shape = axis == "shape" ? percent : draft.PersonalAppearance.ShapePercent,
                    scale = window.RenderScaling, widthDip = window.ClientSize.Width, stepDip,
                    samples = SampleCount, actualDistanceDip = offset() - startOffset, p95Ms = p95, uiBytes
                }));
            }
        }
        finally { ThemeRuntime.TryApplyConfiguration(saved, out _); }

        double maxRatio = double.TryParse(Environment.GetEnvironmentVariable("MEOWCHAN_PERF_MAX_RATIO"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double configured) && configured >= 1 ? configured : 1.5;
        foreach (string axis in new[] { "density", "shape" })
        {
            var standard = runs.Where(r => r.axis == axis && r.percent == 100).ToArray();
            double standardP95 = standard.Average(r => r.p95), standardBytes = standard.Average(r => (double)r.bytes);
            foreach (int percent in runs.Where(r => r.axis == axis && r.percent != 100).Select(r => r.percent).Distinct())
            {
                var set = runs.Where(r => r.axis == axis && r.percent == percent).ToArray();
                double p95 = set.Average(r => r.p95), bytes = set.Average(r => (double)r.bytes);
                bool slower = p95 > standardP95 * maxRatio && p95 - standardP95 > 2;
                bool heavier = bytes > standardBytes * maxRatio + 16 * 1024;
                Console.WriteLine("PERF_RATIO " + JsonSerializer.Serialize(new { surface, axis, percent, p95Ms = p95, standardP95Ms = standardP95, bytes, standardBytes, maxRatio, slower, heavier }));
                if (slower || heavier)
                    throw new InvalidOperationException($"{surface} {axis} {percent} %: p95 {p95:F1} ms vs Standard {standardP95:F1} ms, UI allocations {bytes:F0} vs {standardBytes:F0} B exceed the {maxRatio:F2}x budget.");
            }
        }
    }
}
