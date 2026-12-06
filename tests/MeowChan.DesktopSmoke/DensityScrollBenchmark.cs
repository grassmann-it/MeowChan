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
        var footer = window.FindControl<Border>("WorkspaceStatusBar")!;
        var intake = window.FindControl<TextBox>("UrlInput")!;
        var add = window.FindControl<Button>("AddUrlButton")!;
        var footerButtons = window.FindControl<StackPanel>("WorkspaceNavigationButtons")!;
        double widthBefore = window.Width;
        double heightBefore = window.Height;
        try
        {
            window.Height = 640;
            foreach (double width in new[] { 860d, 900d, 1440d })
            {
                window.Width = width;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, 640));
                if (Math.Abs(window.RenderScaling - 1.5) > 0.025)
                    throw new InvalidOperationException($"The density layout matrix needs a 150% display. Current scale {window.RenderScaling}.");

                foreach ((int density, double height) in new[] { (80, 28d), (100, 32d), (125, 40d) })
                {
                    draft.PersonalAppearance = draft.PersonalAppearance with { DensityPercent = density };
                    if (!ThemeRuntime.TryApplyConfiguration(draft, out _))
                        throw new InvalidOperationException("Could not apply the density layout settings.");
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    LayoutTokens layout = DesignTokenRuntime.Current(window.ActualThemeVariant).Layout;
                    string scene = $"{width:0}-density{density}";
                    if (Math.Abs(title.Bounds.Height - 40) > 1 || Math.Abs(footer.Bounds.Height - 40) > 1
                        || table.RowHeight != height || body.Margin != layout.PageInset)
                        throw new InvalidOperationException($"Unexpected table, page or chrome geometry in {scene}.");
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
        }
        finally
        {
            ThemeRuntime.TryApplyConfiguration(saved, out _);
            window.Width = widthBefore;
            window.Height = heightBefore;
        }

        static bool Fits(Control control, Control parent) => control.TranslatePoint(default, parent) is { } at
            && at.X >= -1 && at.Y >= -1 && at.X + control.Bounds.Width <= parent.Bounds.Width + 1
            && at.Y + control.Bounds.Height <= parent.Bounds.Height + 1;
    }

    internal static async Task RunAsync(MainWindow window, string surface, double stepDip, Action<double> scrollTo, Func<double> offset)
    {
        const int sampleCount = 90;
        if (!double.IsFinite(stepDip) || stepDip <= 0) throw new InvalidOperationException("The density fixture must scroll.");
        Config saved = window.SessionHost.Config;
        Config draft = saved.Clone();
        try
        {
            foreach (int density in new[] { 100, 80, 125, 125, 80, 100 })
            {
                draft.PersonalAppearance = draft.PersonalAppearance with { DensityPercent = density };
                if (!ThemeRuntime.TryApplyConfiguration(draft, out _))
                    throw new InvalidOperationException("Could not apply the density benchmark settings.");

                // Warm the render path and recycle containers through the same range before sampling.
                for (int step = 0; step <= sampleCount; step++)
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
                var frameTimes = new double[sampleCount];
                for (int step = 0; step < sampleCount; step++)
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
                    throw new InvalidOperationException($"The density {surface} fixture did not scroll through its sample range.");

                Array.Sort(frameTimes);
                Console.WriteLine("DENSITY_SCROLL " + JsonSerializer.Serialize(new
                {
                    surface, density, scale = window.RenderScaling, widthDip = window.ClientSize.Width, stepDip,
                    samples = sampleCount, actualDistanceDip = offset() - startOffset,
                    p95Ms = frameTimes[(int)Math.Ceiling(sampleCount * 0.95) - 1], uiBytes
                }));
            }
        }
        finally { ThemeRuntime.TryApplyConfiguration(saved, out _); }
    }
}
