using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Diagnostics;

namespace MeowChan.DesktopSmoke;

internal static class PerfBMeasurement
{
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    internal static async Task RunAsync<T>(string phase, Func<Task<T>> run, DesktopSessionHost? host = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        int uiThread = Environment.CurrentManagedThreadId;
        using var diagnostics = PerformanceDiagnostics.BeginRun(Guid.NewGuid().ToString("N"),
            Environment.GetEnvironmentVariable("MEOWCHAN_PERF_B_SOURCE") ?? "unbound", "perf-b-v1", capacity: 65536);
        using UiResponsivenessProbe probe = new(action => Dispatcher.UIThread.Post(action, DispatcherPriority.Input),
            TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(2));
        probe.Start();
        await Program.WaitUntilAsync(() => probe.Samples.Count > 0);

        var before = host?.LocalMediaCatalog?.Counters;
        int reads = host?.BooruCatalogReads ?? 0;
        long start = Stopwatch.GetTimestamp();
        T result = await run();
        long end = Stopwatch.GetTimestamp();
        var after = host?.LocalMediaCatalog?.Counters;
        int readDelta = (host?.BooruCatalogReads ?? 0) - reads;

        // Include the acknowledgement of a ping that was outstanding when the operation ended.
        await Program.WaitUntilAsync(() => probe.Samples.LastOrDefault().SentAt >= end);
        var samples = probe.Samples;
        var pings = samples.Where(ping => ping.ExecutedAt >= start && ping.SentAt <= end).ToArray();
        var lag = pings.Select(ping => ping.LagMilliseconds).Order().ToArray();
        var gaps = samples.Zip(samples.Skip(1))
            .Where(pair => pair.First.ExecutedAt <= end && pair.Second.ExecutedAt >= start)
            .Select(pair => Stopwatch.GetElapsedTime(pair.First.ExecutedAt, pair.Second.ExecutedAt).TotalMilliseconds);
        var snapshot = diagnostics.Snapshot();
        var events = snapshot.Events.Where(item => item.Timestamp >= start && item.Timestamp <= end
                && (item.Phase.StartsWith("booru.", StringComparison.Ordinal) || item.Phase == "media.rating.store.set"))
            .ToArray();
        var counters = events.GroupBy(item => new { item.Phase, item.Outcome, OnUi = item.Thread == uiThread })
            .Select(group => new
            {
                group.Key.Phase, group.Key.Outcome, group.Key.OnUi, Count = group.Count(),
                Value = group.Sum(item => item.Value)
            });
        Console.WriteLine("PERF_B " + JsonSerializer.Serialize(new
        {
            phase, snapshot.RunId, snapshot.SourceHash, snapshot.FixtureHash, snapshot.Frequency,
            elapsedMs = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds, snapshot.Dropped,
            catalog = before.HasValue && after.HasValue ? new
            {
                hostReads = readDelta,
                fullReads = after.Value.FullReads - before.Value.FullReads,
                cachedReads = after.Value.CachedReads - before.Value.CachedReads,
                writes = after.Value.Writes - before.Value.Writes
            } : null,
            ui = new
            {
                samples = lag.Length, dropped = probe.Summarize().DroppedSamples,
                p95Ms = lag.Length > 0 ? lag[(int)Math.Ceiling(lag.Length * .95) - 1] : (double?)null,
                maxLagMs = lag.Length > 0 ? lag[^1] : (double?)null,
                maxGapMs = gaps.DefaultIfEmpty().Max(), pings
            },
            counters,
            publications = events.Where(item => item.Outcome == "published").Select(item => new { item.Phase, item.Timestamp }),
            result
        }));
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
