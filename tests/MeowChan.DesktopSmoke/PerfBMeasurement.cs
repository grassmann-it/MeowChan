using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Diagnostics;

namespace MeowChan.DesktopSmoke;

internal static class PerfBMeasurement
{
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    internal static async Task RunAsync<T>(string phase, Func<Task<T>> run, DesktopSessionHost? host = null,
        Action<PerformanceEvent[], int>? validate = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        int uiThread = Environment.CurrentManagedThreadId;
        TaskCompletionSource firstPing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource trailingPing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long end = long.MaxValue;
        using UiResponsivenessProbe probe = new(action => Dispatcher.UIThread.Post(action, DispatcherPriority.Input),
            TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(2), onAnswer: ping =>
            {
                if (ping.SentAt >= end) trailingPing.TrySetResult();
                else if (!firstPing.Task.IsCompleted) firstPing.TrySetResult();
            });
        probe.Start();
        await firstPing.Task.WaitAsync(Deadline);

        using var diagnostics = PerformanceDiagnostics.BeginRun(Guid.NewGuid().ToString("N"),
            Environment.GetEnvironmentVariable("MEOWCHAN_PERF_B_SOURCE") ?? "unbound", "perf-b-v2");
        var before = host?.LocalMediaCatalog?.Counters;
        int reads = host?.BooruCatalogReads ?? 0;
        long start = Stopwatch.GetTimestamp();
        T result = await run();
        end = Stopwatch.GetTimestamp();
        var after = host?.LocalMediaCatalog?.Counters;
        int readDelta = (host?.BooruCatalogReads ?? 0) - reads;
        diagnostics.Dispose();

        // Include the acknowledgement of a ping that was outstanding when the operation ended.
        await trailingPing.Task.WaitAsync(Deadline);
        probe.Dispose();
        var samples = probe.Samples;
        var pings = samples.Where(ping => ping.ExecutedAt >= start && ping.SentAt <= end).ToArray();
        var lag = pings.Select(ping => ping.LagMilliseconds).Order().ToArray();
        var gaps = samples.Zip(samples.Skip(1))
            .Where(pair => pair.First.ExecutedAt <= end && pair.Second.ExecutedAt >= start)
            .Select(pair => Stopwatch.GetElapsedTime(pair.First.ExecutedAt, pair.Second.ExecutedAt).TotalMilliseconds);
        var snapshot = diagnostics.Snapshot();
        Require(snapshot.Dropped == 0, $"{phase}: dropped {snapshot.Dropped} diagnostic events.");
        long droppedPings = probe.Summarize().DroppedSamples;
        Require(droppedPings == 0, $"{phase}: dropped {droppedPings} UI pings.");
        var events = snapshot.Events.Where(item => item.Timestamp >= start && item.Timestamp <= end
                && (item.Phase.StartsWith("booru.", StringComparison.Ordinal) || item.Phase == "media.rating.store.set"))
            .ToArray();
        validate?.Invoke(events, uiThread);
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
                samples = lag.Length, dropped = droppedPings,
                p95Ms = lag.Length > 0 ? lag[(int)Math.Ceiling(lag.Length * .95) - 1] : (double?)null,
                maxLagMs = lag.Length > 0 ? lag[^1] : (double?)null,
                maxGapMs = gaps.DefaultIfEmpty().Max(), pings
            },
            counters,
            publications = events.Where(item => item.Outcome == "published").Select(item => new { item.Phase, item.Timestamp }),
            result
        }));
    }

    internal static void RequireEventCount(string phase, PerformanceEvent[] events, string metric, string outcome, int expected)
    {
        int count = events.Count(item => item.Phase == metric && item.Outcome == outcome);
        Require(count == expected, $"{phase}: found {count} {metric}/{outcome} events, expected {expected}.");
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
