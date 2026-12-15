using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Diagnostics;

namespace MeowChan.Gallery;

internal readonly record struct ArchiveIndexWork(long FullBuilds, long CatalogPages, long CatalogThreads,
    long ManifestThreads, long PointThreads, long DeltaThreads)
{
    internal ArchiveIndexWork Since(ArchiveIndexWork before) => new(FullBuilds - before.FullBuilds,
        CatalogPages - before.CatalogPages, CatalogThreads - before.CatalogThreads,
        ManifestThreads - before.ManifestThreads, PointThreads - before.PointThreads, DeltaThreads - before.DeltaThreads);
}

internal sealed partial class ArchiveIndexSession
{
    internal const string ReconciliationPhase = "archive.reconciliation";
    internal const string ManifestCheckPhase = "archive.reconciliation.manifests";
    internal const int ManifestChecksPerPoll = 64;
    private const int BatchSize = ArchiveReader.MediaIndexPageSize;
    private const int MinProbeSeconds = 2;
    internal const int RetryMinSeconds = 2;
    internal const int RetryMaxSeconds = 30 * 60;
    internal const int RetryDefaultSeconds = RetryMaxSeconds;

    private readonly Dictionary<ResourceId, BlockRetry> _blockRetries = new();
    private readonly record struct BlockRetry(long AttemptedAt, int DelaySeconds);

    private const int MaxProbeSeconds = 30;

    private readonly HashSet<ResourceId> _pendingThreads = new();
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _worker = Task.CompletedTask;
    private CatalogVersion? _checkedVersion;
    private long _lastCatalogCheck;
    private CatalogSweep? _catalogSweep;
    private int _manifestOffset;
    private int _probeSeconds = MinProbeSeconds;
    private long _fullBuilds, _catalogPages, _catalogThreads, _manifestThreads, _pointThreads, _deltaThreads;

    private sealed class CatalogSweep(CatalogVersion version, IReadOnlyList<ArchiveThreadSummary> known)
    {
        internal CatalogVersion Version { get; } = version;
        internal IReadOnlyList<ArchiveThreadSummary> Known { get; } = known;
        internal HashSet<ResourceId> Seen { get; } = new();
        internal ResourceId? After { get; set; }
        internal bool ReadingCatalog { get; set; } = true;
        internal int KnownOffset { get; set; }
    }

    internal ArchiveIndexWork Work => new(Interlocked.Read(ref _fullBuilds), Interlocked.Read(ref _catalogPages),
        Interlocked.Read(ref _catalogThreads), Interlocked.Read(ref _manifestThreads), Interlocked.Read(ref _pointThreads),
        Interlocked.Read(ref _deltaThreads));

    // Read under _gate. Pending notifications alone must not wake a preview-only session.
    private bool HasReconcilableChanges => _pendingThreads.Count != 0 && _projection != null
        && Volatile.Read(ref _context)?.DatabaseExists == true;

    private void WakePendingThreads()
    {
        lock (_gate)
            if (HasReconcilableChanges) _wake.TrySetResult();
    }

    internal void StartReconciliation()
    {
        lock (_gate) _worker = Task.Run(RunReconciliationAsync, _lifetime);
    }

    internal void MarkDirty(IEnumerable<ResourceId> ids)
    {
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested) return;
            foreach (ResourceId id in ids) _pendingThreads.Add(id);
            if (HasReconcilableChanges) _wake.TrySetResult();
        }
    }

    internal Task<MediaLibrarySnapshot> ReconcileAsync(bool checkExternal = true) =>
        Schedule(checkExternal ? Request.External : Request.Dirty);

    private async Task RunReconciliationAsync()
    {
        try
        {
            long lastProbe = Stopwatch.GetTimestamp();
            while (!_lifetime.IsCancellationRequested)
            {
                Task wake;
                lock (_gate)
                {
                    if (_wake.Task.IsCompleted && !HasReconcilableChanges)
                        _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    wake = _wake.Task;
                }
                TimeSpan wait = TimeSpan.FromSeconds(_probeSeconds) - Stopwatch.GetElapsedTime(lastProbe);
                if (wait > TimeSpan.Zero)
                {
                    try
                    {
                        await wake.WaitAsync(wait, _lifetime).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromMilliseconds(150), _lifetime).ConfigureAwait(false);
                    }
                    catch (TimeoutException) { }
                }

                bool external = Stopwatch.GetElapsedTime(lastProbe) >= TimeSpan.FromSeconds(_probeSeconds);
                if (external) lastProbe = Stopwatch.GetTimestamp();
                try { await ReconcileAsync(external).ConfigureAwait(false); }
                catch (Exception error) when (ArchiveIndexCache.IsCacheError(error))
                {
                    BackOffProbe();
                    await Task.Delay(TimeSpan.FromSeconds(_probeSeconds), _lifetime).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private async Task ReconcileCoreAsync(bool external, IndexContext context, CatalogVersion version)
    {
        bool measure = PerformanceDiagnostics.Enabled;
        using var reconciliation = measure ? PerformanceDiagnostics.Measure(ReconciliationPhase) : default;
        long? cpuStart = measure ? ReadThreadCpuNanoseconds() : null;
        // A window that has never needed the index does not build it on a timer or on a download event.
        if (_projection is not { } projection || !context.DatabaseExists)
        {
            if (external) BackOffProbe();
            RecordThreadCpu(ReconciliationPhase, cpuStart);
            return;
        }

        HashSet<ResourceId> affected;
        lock (_gate)
        {
            affected = _pendingThreads.Take(BatchSize).ToHashSet();
            _pendingThreads.ExceptWith(affected);
        }

        foreach (ResourceId id in affected) _blockRetries.Remove(id);
        try
        {
            if (external || affected.Count != 0) _manifests.Invalidate();
            if (external)
            {
                using (measure ? PerformanceDiagnostics.Measure(ManifestCheckPhase) : default)
                {
                    long? manifestCpuStart = measure ? ReadThreadCpuNanoseconds() : null;
                    try { AddManifestChanges(projection, affected); }
                    finally { RecordThreadCpu(ManifestCheckPhase, manifestCpuStart); }
                }
                // File timestamps can lag on some filesystems. Recheck a bounded page even
                // when the database and WAL have reported the same identity for a long time.
                if (_catalogSweep != null || !version.CanVerify || version != _checkedVersion
                    || Stopwatch.GetElapsedTime(_lastCatalogCheck) >= TimeSpan.FromMinutes(10))
                {
                    cpuStart = null;
                    await ReadCatalogChangesAsync(projection, version, affected).ConfigureAwait(false);
                }
            }

            ArchiveIndexProjection next = projection;
            if (affected.Count != 0)
            {
                cpuStart = null;
                bool trackBatchProgress = affected.Count >= 4;
                int batchDone = 0, batchReused = 0;
                long lastProgressTick = 0;
                try
                {
                    if (trackBatchProgress) ReportProgress(new(0, affected.Count, 0));
                    await using ArchiveReader reader = await _openReader(_lifetime).ConfigureAwait(false);
                    var blocks = projection.ById.ToBuilder();
                    foreach (ResourceId[] ids in affected.Chunk(BatchSize))
                    {
                        var inputs = await reader.ReadMediaIndexThreadsAsync(ids, _lifetime).ConfigureAwait(false);
                        Interlocked.Add(ref _pointThreads, ids.Length);
                        HashSet<ResourceId> missing = new(ids);
                        foreach (var (summary, directories) in inputs)
                        {
                            missing.Remove(summary.Id);
                            ArchiveThreadBlock? prior = projection.ById.GetValueOrDefault(summary.Id);
                            if (prior is { State: { } state } && prior.Summary == summary
                                && state.Manifests.Select(manifest => manifest.Directory).SequenceEqual(directories, StringComparer.Ordinal)
                                && MediaLibraryIndexBuilder.ManifestsUnchanged(state, _manifests, _lifetime))
                            {
                                _blockRetries.Remove(summary.Id);
                                batchDone++;
                                batchReused++;
                                ReportBatchProgress();
                                continue;
                            }

                            Interlocked.Increment(ref _deltaThreads);
                            var updated = await ReadBlockAsync(reader, summary, prior).ConfigureAwait(false);
                            batchDone++;
                            if (updated == null)
                            {
                                missing.Add(summary.Id);
                                ReportBatchProgress();
                                continue;
                            }
                            blocks[summary.Id] = updated;
                            if (ReferenceEquals(updated, prior))
                            {
                                batchReused++;
                                DelayBlockRetry(summary.Id);
                            }
                            else _blockRetries.Remove(summary.Id);
                            ReportBatchProgress();
                        }
                        foreach (ResourceId id in missing)
                        {
                            blocks.Remove(id);
                            _blockRetries.Remove(id);
                        }
                    }

                    var updatedBlocks = blocks.ToImmutable();
                    if (!ReferenceEquals(updatedBlocks, projection.ById)) next = new(updatedBlocks);
                }
                finally
                {
                    if (trackBatchProgress) ReportProgress(null);
                }

                void ReportBatchProgress()
                {
                    if (!trackBatchProgress) return;
                    long now = Stopwatch.GetTimestamp();
                    if (batchDone == 1 || batchDone >= affected.Count || lastProgressTick == 0
                        || Stopwatch.GetElapsedTime(lastProgressTick, now) >= TimeSpan.FromMilliseconds(100))
                    {
                        lastProgressTick = now;
                        ReportProgress(new(Math.Min(batchDone, affected.Count), affected.Count, batchReused));
                    }
                }
            }

            _lifetime.ThrowIfCancellationRequested();
            IndexContext after = ReadContext(out _);
            if (after != context) { Reset(after); return; }
            Publish(next, context);
            if (_catalogSweep != null || !ReferenceEquals(next, projection)) _probeSeconds = MinProbeSeconds;
            else if (external) BackOffProbe();
        }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error))
        {
            // A failed read can be retried even if the corresponding catalog page has advanced.
            MarkDirty(affected);
            throw;
        }
        finally { RecordThreadCpu(ReconciliationPhase, cpuStart); }
    }

    // The usual idle pass is synchronous. Passes that can await keep their wall timings, since a continuation
    // can land on another pool thread. The synchronous manifest timing remains available in either case.
    private static void RecordThreadCpu(string phase, long? start)
    {
        if (start is { } before && ReadThreadCpuNanoseconds() is { } after)
            PerformanceDiagnostics.Record(phase, "cpu-ns", value: after - before);
    }

    private static long? ReadThreadCpuNanoseconds()
    {
        const int ThreadCpuClock = 3; // Linux CLOCK_THREAD_CPUTIME_ID
        return OperatingSystem.IsLinux() && Environment.Is64BitProcess && ReadClock(ThreadCpuClock, out CpuTime time) == 0
            ? time.Seconds * 1_000_000_000L + time.Nanoseconds : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CpuTime { internal long Seconds; internal long Nanoseconds; }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ReadClock(int clock, out CpuTime time);

    private void AddManifestChanges(ArchiveIndexProjection projection, HashSet<ResourceId> affected)
    {
        var threads = projection.Blocks;
        if (_manifestOffset >= threads.Count) _manifestOffset = 0;
        int end = Math.Min(threads.Count, _manifestOffset + ManifestChecksPerPoll);
        Interlocked.Add(ref _manifestThreads, end - _manifestOffset);
        for (; _manifestOffset < end; _manifestOffset++)
        {
            _lifetime.ThrowIfCancellationRequested();
            ArchiveThreadBlock block = threads[_manifestOffset];
            if (_blockRetries.TryGetValue(block.Summary.Id, out BlockRetry retry)
                && _retryClock.GetElapsedTime(retry.AttemptedAt) < TimeSpan.FromSeconds(Math.Min(retry.DelaySeconds, BlockRetryLimit)))
                continue;
            if (block.State is not { } state || !MediaLibraryIndexBuilder.ManifestsUnchanged(state, _manifests, _lifetime))
                affected.Add(block.Summary.Id);
        }
    }

    private async Task ReadCatalogChangesAsync(ArchiveIndexProjection projection,
        CatalogVersion version, HashSet<ResourceId> affected)
    {
        CatalogSweep sweep = _catalogSweep ??= new(version, projection.Snapshot.ArchiveThreads);
        if (sweep.ReadingCatalog)
        {
            await using ArchiveReader reader = await _openReader(_lifetime).ConfigureAwait(false);
            var page = await reader.ReadArchiveIndexRevisionsAsync(sweep.After, _lifetime).ConfigureAwait(false);
            Interlocked.Increment(ref _catalogPages);
            Interlocked.Add(ref _catalogThreads, page.Count);
            foreach (ArchiveIndexRevision row in page)
            {
                sweep.Seen.Add(row.Id);
                if (!projection.ById.TryGetValue(row.Id, out ArchiveThreadBlock? block) || block.Summary.Revision != row.Revision
                    || block.Summary.FirstSeenAt != row.FirstSeenAt) affected.Add(row.Id);
            }
            if (page.Count != 0) sweep.After = page[^1].Id;
            if (page.Count == BatchSize) return;
            sweep.ReadingCatalog = false;
        }

        // Verify possible deletions by ID, including a thread inserted behind the cursor during this pass.
        int end = Math.Min(sweep.Known.Count, sweep.KnownOffset + BatchSize);
        for (; sweep.KnownOffset < end; sweep.KnownOffset++)
        {
            ResourceId id = sweep.Known[sweep.KnownOffset].Id;
            if (!sweep.Seen.Contains(id) && projection.ById.ContainsKey(id)) affected.Add(id);
        }
        if (sweep.KnownOffset < sweep.Known.Count) return;
        _checkedVersion = sweep.Version;
        _lastCatalogCheck = Stopwatch.GetTimestamp();
        _catalogSweep = null;
    }

    private int BlockRetryLimit => Math.Clamp(_retryLimitSeconds(), RetryMinSeconds, RetryMaxSeconds);

    private void DelayBlockRetry(ResourceId id)
    {
        int delay = _blockRetries.TryGetValue(id, out BlockRetry retry)
            ? Math.Min(BlockRetryLimit, retry.DelaySeconds * 2) : RetryMinSeconds;
        _blockRetries[id] = new(_retryClock.GetTimestamp(), delay);
    }

    private void BackOffProbe() => _probeSeconds = Math.Min(MaxProbeSeconds, _probeSeconds * 2);
}
