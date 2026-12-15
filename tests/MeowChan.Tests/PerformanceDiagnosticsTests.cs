using MeowChan.Diagnostics;

namespace MeowChan.Tests;

[CollectionDefinition("PerformanceDiagnostics", DisableParallelization = true)]
public sealed class PerformanceDiagnosticsCollection { }

[Collection("PerformanceDiagnostics")]
public sealed class PerformanceDiagnosticsTests
{
    [Fact]
    public void RingRetainsLatestBoundedEventsAndCountsEvictions()
    {
        using var run = PerformanceDiagnostics.BeginRun("run", "source", "fixture", 16);
        for (int index = 0; index < 40; index++)
            PerformanceDiagnostics.Record("phase", "ok", index, "watch", "asset", 3, 7, index * 2);
        var result = run.Snapshot();
        Assert.Equal(16, result.Events.Length);
        Assert.Equal(24, result.Dropped);
        Assert.Equal(24, result.Events[0].Request);
        Assert.Equal(39, result.Events[^1].Request);
        Assert.All(result.Events, item => { Assert.True(item.Timestamp >= result.StartedAt); Assert.Equal(3, item.Epoch); Assert.Equal(7, item.Revision); });
        Assert.Equal("source", result.SourceHash);
        Assert.Equal("fixture", result.FixtureHash);
    }

    [Fact]
    public void ConcurrentWritersAccountForEveryAttemptWithoutUnboundedQueue()
    {
        using var run = PerformanceDiagnostics.BeginRun("concurrent", "source", "fixture", 16);
        Parallel.For(0, 10000, index => PerformanceDiagnostics.Record("parallel", request: index));
        var result = run.Snapshot();
        Assert.Equal(10000, result.Events.LongLength + result.Dropped);
        Assert.True(result.Events.Length <= 16);
        Assert.True(result.Events.Zip(result.Events.Skip(1)).All(pair => pair.First.Sequence < pair.Second.Sequence));
    }

    [Fact]
    public void LateScopeCannotWriteIntoNewRunAndDisposeIsIdempotent()
    {
        var old = PerformanceDiagnostics.BeginRun("old", "source", "fixture");
        var scope = PerformanceDiagnostics.Measure("scope");
        old.Dispose(); old.Dispose();
        using var current = PerformanceDiagnostics.BeginRun("current", "source", "fixture");
        scope.Dispose(); scope.Dispose();
        Assert.Empty(current.Snapshot().Events);
        Assert.Single(old.Snapshot().Events);
        PerformanceDiagnostics.Record("new");
        Assert.Single(current.Snapshot().Events);
    }

    [Fact]
    public void DisabledMeasurementDoesNotAllocateAndActiveMeasurementUsesTicks()
    {
        // Warm the relevant methods before checking steady disabled behavior.
        using (PerformanceDiagnostics.Measure("disabled")) { }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 1000; index++) using (PerformanceDiagnostics.Measure("disabled")) { }
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        using var run = PerformanceDiagnostics.BeginRun("active", "source", "fixture");
        using (PerformanceDiagnostics.Measure("work", 42)) { }
        var events = run.Snapshot().Events;
        Assert.Equal(new[] { "begin", "end" }, events.Select(item => item.Outcome));
        Assert.Equal(42, events[1].Request);
        Assert.True(events[1].Value >= 0);
    }

    [Fact]
    public void CapacityAndStringLengthsAreBounded()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PerformanceDiagnostics.BeginRun("bad", "", "", 15));
        using var run = PerformanceDiagnostics.BeginRun("valid", "source", "fixture", 16);
        PerformanceDiagnostics.Record(new string('x', 10000), asset: new string('y', 10000));
        Assert.Equal(256, run.Snapshot().Events[0].Phase.Length);
        Assert.Equal(256, run.Snapshot().Events[0].Asset!.Length);
        Assert.Throws<InvalidOperationException>(() => PerformanceDiagnostics.BeginRun("nested", "", ""));
    }

    [Fact]
    public void PhaseObserverCountsDeltasTotalsCoexistsWithBeginRunAndDoesNotAllocateInSteadyState()
    {
        Assert.False(PerformanceDiagnostics.Enabled);
        Assert.False(PerformanceDiagnostics.HasPhaseObserver);
        Assert.False(PerformanceDiagnostics.AnyActive);

        using var observer = PerformanceDiagnostics.TryBeginPhaseObservation();
        Assert.NotNull(observer);
        using (var duplicate = PerformanceDiagnostics.TryBeginPhaseObservation()) Assert.Null(duplicate);
        Assert.False(PerformanceDiagnostics.Enabled);
        Assert.True(PerformanceDiagnostics.HasPhaseObserver);
        Assert.True(PerformanceDiagnostics.AnyActive);

        // Warm both Measure and Record so first-time bucket registration happens before the allocation check.
        using (PerformanceDiagnostics.Measure("queue.worker")) { }
        PerformanceDiagnostics.Record("media.file.hash", value: 3);
        _ = observer.TakeDelta();

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 1000; index++)
        {
            using (PerformanceDiagnostics.Measure("queue.worker")) { }
            PerformanceDiagnostics.Record("media.file.hash", value: 2);
        }
        Assert.Equal(allocatedBefore, GC.GetAllocatedBytesForCurrentThread());

        PerformancePhaseSnapshot delta = observer.TakeDelta();
        Assert.Equal(2000, delta.TotalEvents);
        Assert.Equal(0, delta.OverflowEvents);
        PerformancePhaseTotal worker = Assert.Single(delta.Phases, item => item.Phase == "queue.worker");
        Assert.Equal(1000, worker.Count);
        Assert.True(worker.DurationTicks >= 0);
        PerformancePhaseTotal hash = Assert.Single(delta.Phases, item => item.Phase == "media.file.hash");
        Assert.Equal(1000, hash.Count);
        Assert.Equal(2000, hash.ValueSum);

        // A second delta with no new events is empty while cumulative totals remain intact.
        PerformancePhaseSnapshot empty = observer.TakeDelta();
        Assert.Equal(0, empty.TotalEvents);
        Assert.Empty(empty.Phases);
        PerformancePhaseSnapshot totals = observer.SnapshotTotals();
        Assert.Equal(2002, totals.TotalEvents);

        // An independent DiagnosticRun still starts and collects full events alongside the phase observer.
        using (var run = PerformanceDiagnostics.BeginRun("coexist", "source", "fixture", 32))
        {
            Assert.True(PerformanceDiagnostics.Enabled);
            using (PerformanceDiagnostics.Measure("host.projection.capture")) { }
            Assert.Equal(2, run.Snapshot().Events.Length);
        }
        PerformancePhaseSnapshot afterRun = observer.TakeDelta();
        Assert.Equal(1, afterRun.TotalEvents);
        Assert.Single(afterRun.Phases, item => item.Phase == "host.projection.capture" && item.Count == 1);
    }

    [Fact]
    public void PhaseObserverBoundsDistinctPhasesIntoOtherBucket()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var _ = PerformanceDiagnostics.TryBeginPhaseObservation(PerformanceDiagnostics.PhaseObserver.MinMaxPhases - 1);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var _ = PerformanceDiagnostics.TryBeginPhaseObservation(PerformanceDiagnostics.PhaseObserver.MaxMaxPhases + 1);
        });

        using var observer = PerformanceDiagnostics.TryBeginPhaseObservation(PerformanceDiagnostics.PhaseObserver.MinMaxPhases);
        Assert.NotNull(observer);
        for (int index = 0; index < PerformanceDiagnostics.PhaseObserver.MinMaxPhases + 4; index++)
            PerformanceDiagnostics.Record("phase." + index, value: 1);

        PerformancePhaseSnapshot snapshot = observer.TakeDelta();
        Assert.Equal(PerformanceDiagnostics.PhaseObserver.MinMaxPhases + 4, snapshot.TotalEvents);
        Assert.Equal(4, snapshot.OverflowEvents);
        PerformancePhaseTotal overflow = Assert.Single(snapshot.Phases, item => item.Phase == PerformanceDiagnostics.PhaseObserver.OverflowPhase);
        Assert.Equal(4, overflow.Count);
        Assert.Equal(4, overflow.ValueSum);
        Assert.Equal(PerformanceDiagnostics.PhaseObserver.MinMaxPhases + 1, snapshot.Phases.Length);
    }

    [Fact]
    public void PhaseObserverLateScopeCannotWriteIntoNextObserverAndDisposeIsIdempotent()
    {
        PerformanceDiagnostics.PhaseObserver first = PerformanceDiagnostics.TryBeginPhaseObservation()!;
        try
        {
            PerformanceDiagnostics.Measurement scope = PerformanceDiagnostics.Measure("late.phase");
            try
            {
                first.Dispose();
                first.Dispose();
                Assert.False(PerformanceDiagnostics.HasPhaseObserver);

                using PerformanceDiagnostics.PhaseObserver? second = PerformanceDiagnostics.TryBeginPhaseObservation();
                Assert.NotNull(second);
                scope.Dispose();
                scope.Dispose();
                Assert.Empty(second.TakeDelta().Phases);
                Assert.Empty(first.SnapshotTotals().Phases);
            }
            finally { scope.Dispose(); }
        }
        finally { first.Dispose(); }
    }
}
