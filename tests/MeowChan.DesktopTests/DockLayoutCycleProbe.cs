using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.VisualTree;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

internal sealed class DockLayoutCycleProbe : ILogSink, IDisposable
{
    private readonly ILogSink? _previous = Logger.Sink;
    private readonly ConcurrentQueue<string> _cycles = new();

    internal DockLayoutCycleProbe() => Logger.Sink = this;

    internal void AssertNoCycles(string operation) =>
        Assert.True(_cycles.IsEmpty, $"{operation}: {_cycles.Count} Avalonia layout cycles.\n{string.Join("\n", _cycles)}");

    internal static string DescribeToolbar(ActionToolBar bar) =>
        $"{bar.Bounds.Width:F1} DIP / {bar.DirectHost!.Bounds.Width:F1} DIP, "
        + string.Join(", ", bar.DirectHost.Children.Where(item => item.IsEffectivelyVisible)
            .Select(item => $"{item.Name}={item.Bounds.Width:F1}"));

    internal static void AssertToolbarFit(ActionToolBar bar, int before, string operation, int maximum = 2)
    {
        ActionToolBarPanel host = Assert.IsType<ActionToolBarPanel>(bar.DirectHost);
        int fits = host.FitPassCount - before;
        Assert.True(fits >= 0 && fits <= maximum, $"{operation}: {bar.Name} planned {fits} times, limit {maximum}.");
        if (bar.IsEffectivelyVisible && host.Bounds.Width > 0)
            Assert.InRange(bar.LabelDecisionWidth, host.Bounds.Width - 0.5, host.Bounds.Width + 0.5);
    }

    public bool IsEnabled(LogEventLevel level, string area) =>
        area == "Layout" && level >= LogEventLevel.Warning || _previous?.IsEnabled(level, area) == true;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
        Log(level, area, source, messageTemplate, []);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (area == "Layout" && level >= LogEventLevel.Warning
            && (messageTemplate.Contains("cycle", StringComparison.OrdinalIgnoreCase)
                || messageTemplate.Contains("loop", StringComparison.OrdinalIgnoreCase)))
        {
            Visual? item = propertyValues.OfType<Visual>().FirstOrDefault() ?? source as Visual;
            string path = item == null ? "" : string.Join(" > ", item.GetSelfAndVisualAncestors()
                .Select(visual => string.IsNullOrEmpty(visual.Name) ? visual.GetType().Name : $"{visual.GetType().Name}#{visual.Name}"));
            string geometry = item is Layoutable layout
                ? $" (measure={LayoutInformation.GetPreviousMeasureConstraint(layout)}, bounds={layout.Bounds})" : "";
            _cycles.Enqueue($"{messageTemplate} {string.Join(", ", propertyValues)} [{path}]{geometry}");
        }
        if (_previous?.IsEnabled(level, area) == true) _previous.Log(level, area, source, messageTemplate, propertyValues);
    }

    public void Dispose() => Logger.Sink = _previous;
}
