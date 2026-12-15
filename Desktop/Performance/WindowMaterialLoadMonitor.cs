using System;
using System.Diagnostics.Metrics;

namespace MeowChan.Desktop.Performance;

/// <summary>Pairs existing process CPU samples with Avalonia's actual compositor render passes.</summary>
internal sealed class WindowMaterialLoadMonitor : IDisposable
{
    internal static bool IsRenderTime(Instrument instrument) =>
        instrument.Meter.Name == "Avalonia.Diagnostic.Meter" && instrument.Name == "avalonia.comp.render.time";

    private readonly MeterListener _listener = new();
    private readonly object _renderGate = new();
    private double _renderMilliseconds;
    private double _quietSeconds;
    private double _quietCpuPercentSeconds;
    private double _busySeconds;
    private int _busySamples;
    private bool _skipInterval = true;

    internal WindowMaterialLoadMonitor()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (IsRenderTime(instrument))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>((_, milliseconds, _, _) =>
        {
            lock (_renderGate) _renderMilliseconds += milliseconds;
        });
        _listener.Start();
    }

    internal bool HasSustainedLoad { get; private set; }

    internal void Observe(double elapsedSeconds, double cpuPercent, double expectedIntervalSeconds)
    {
        double renderMilliseconds = TakeRenderMilliseconds();
        // The first CPU delta can span time before the material or listener was active.
        if (_skipInterval || elapsedSeconds <= 0 || elapsedSeconds > expectedIntervalSeconds * 2)
        {
            _skipInterval = false;
            _busySeconds = 0;
            _busySamples = 0;
            return;
        }

        if (HasSustainedLoad) return;

        double renderShare = renderMilliseconds / (elapsedSeconds * 1000);
        if (renderShare <= 0.005)
        {
            _quietSeconds += elapsedSeconds;
            _quietCpuPercentSeconds += cpuPercent * elapsedSeconds;
        }

        // CPU is expressed as a percentage of one core, as in the Performance tab.
        // Require render activity and both an absolute and relative rise over quiet CPU.
        double quietCpu = _quietSeconds > 0 ? _quietCpuPercentSeconds / _quietSeconds : 0;
        if (_quietSeconds >= 4 && renderShare >= 0.05 && cpuPercent >= Math.Max(quietCpu + 10, quietCpu * 1.25))
        {
            _busySeconds += elapsedSeconds;
            _busySamples++;
            HasSustainedLoad = _busySeconds >= 6 && _busySamples >= 3;
        }
        else
        {
            _busySeconds = 0;
            _busySamples = 0;
        }
    }

    internal void Clear()
    {
        TakeRenderMilliseconds();
        _quietSeconds = _quietCpuPercentSeconds = _busySeconds = 0;
        _busySamples = 0;
        HasSustainedLoad = false;
        _skipInterval = true;
    }

    private double TakeRenderMilliseconds()
    {
        lock (_renderGate)
        {
            double elapsed = _renderMilliseconds;
            _renderMilliseconds = 0;
            return elapsed;
        }
    }

    public void Dispose() => _listener.Dispose();
}
