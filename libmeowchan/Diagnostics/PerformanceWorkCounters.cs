using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Diagnostics;

/// <summary>
/// Process-wide totals of background and download work for the unified per-minute performance diagnostics
/// (<c>MEOWCHAN_PERF_MINUTES</c>): background rechecks and their read bytes, legacy-target checks and bytes,
/// watch first checks, archive captures (read-back and written post content bytes), downloads and plugin worker
/// calls/starts. All hot-path callers check <see cref="IsSharedActive"/> before doing any extra work, so normal
/// operation without <c>MEOWCHAN_PERF_MINUTES</c> pays only a single volatile branch and zero allocations.
/// </summary>
internal sealed class PerformanceWorkCounters
{
    /// <summary>The shared process-wide counters recorded by the library and plugin host.</summary>
    internal static PerformanceWorkCounters Shared { get; } = new();

    private static int s_sharedActiveCount;

    /// <summary>True while at least one per-minute reporter (or test scope) has activated shared collection.</summary>
    internal static bool IsSharedActive => Volatile.Read(ref s_sharedActiveCount) > 0;

    /// <summary>Enables shared workload counting until the returned handle is disposed.</summary>
    internal static IDisposable ActivateShared()
    {
        Interlocked.Increment(ref s_sharedActiveCount);
        return new SharedActivation();
    }

    private sealed class SharedActivation : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                Interlocked.Decrement(ref s_sharedActiveCount);
        }
    }

    private long _recheckFiles, _recheckBytes;
    private long _legacyTargetFiles, _legacyTargetBytes;
    private long _firstChecks;
    private long _captures, _captureReadBytes, _captureWrittenBytes;
    private long _downloadJobs, _downloadSucceeded, _downloadFailed, _downloadReused, _downloadBytes;
    private long _pluginCalls, _pluginCallErrors, _pluginWorkerStarts;

    /// <summary>A background recheck finished; <paramref name="bytes"/> is what its integrity hashes actually read.</summary>
    internal void AddRecheck(long bytes)
    {
        Interlocked.Increment(ref _recheckFiles);
        if (bytes > 0) Interlocked.Add(ref _recheckBytes, bytes);
    }

    /// <summary>The legacy-target check measured one saved file of <paramref name="bytes"/>.</summary>
    internal void AddLegacyTarget(long bytes)
    {
        Interlocked.Increment(ref _legacyTargetFiles);
        if (bytes > 0) Interlocked.Add(ref _legacyTargetBytes, bytes);
    }

    /// <summary>A watch started its first check of this monitoring run.</summary>
    internal void AddFirstCheck() => Interlocked.Increment(ref _firstChecks);

    /// <summary>An archive capture committed; counts the post content bytes read back and written.</summary>
    internal void AddCapture(long readBytes, long writtenBytes)
    {
        Interlocked.Increment(ref _captures);
        if (readBytes > 0) Interlocked.Add(ref _captureReadBytes, readBytes);
        if (writtenBytes > 0) Interlocked.Add(ref _captureWrittenBytes, writtenBytes);
    }

    /// <summary>A non-verification download job finished.</summary>
    internal void AddDownload(bool succeeded, bool failed, bool reused, long bytes)
    {
        Interlocked.Increment(ref _downloadJobs);
        if (succeeded) Interlocked.Increment(ref _downloadSucceeded);
        if (failed) Interlocked.Increment(ref _downloadFailed);
        if (reused) Interlocked.Increment(ref _downloadReused);
        if (bytes > 0) Interlocked.Add(ref _downloadBytes, bytes);
    }

    /// <summary>A plugin worker RPC call completed.</summary>
    internal void AddPluginCall(bool failed)
    {
        Interlocked.Increment(ref _pluginCalls);
        if (failed) Interlocked.Increment(ref _pluginCallErrors);
    }

    /// <summary>A plugin worker OS process was spawned.</summary>
    internal void AddPluginWorkerStart() => Interlocked.Increment(ref _pluginWorkerStarts);

    internal PerformanceWorkTotals Read() => new(
        Interlocked.Read(ref _recheckFiles),
        Interlocked.Read(ref _recheckBytes),
        Interlocked.Read(ref _legacyTargetFiles),
        Interlocked.Read(ref _legacyTargetBytes),
        Interlocked.Read(ref _firstChecks),
        Interlocked.Read(ref _captures),
        Interlocked.Read(ref _captureReadBytes),
        Interlocked.Read(ref _captureWrittenBytes),
        Interlocked.Read(ref _downloadJobs),
        Interlocked.Read(ref _downloadSucceeded),
        Interlocked.Read(ref _downloadFailed),
        Interlocked.Read(ref _downloadReused),
        Interlocked.Read(ref _downloadBytes),
        Interlocked.Read(ref _pluginCalls),
        Interlocked.Read(ref _pluginCallErrors),
        Interlocked.Read(ref _pluginWorkerStarts));

    /// <summary>UTF-8 byte estimate of the text fields read or written for one captured post.</summary>
    internal static long EstimatePostContentBytes(CapturedPost post)
    {
        long bytes = 0;
        if (post.Html is { Length: > 0 } html) bytes += Encoding.UTF8.GetByteCount(html);
        if (post.Subject is { Length: > 0 } subject) bytes += Encoding.UTF8.GetByteCount(subject);
        if (post.Author is { Length: > 0 } author) bytes += Encoding.UTF8.GetByteCount(author);
        return bytes;
    }

    /// <summary>UTF-8 byte estimate of the text fields across a list of captured posts.</summary>
    internal static long EstimatePostContentBytes(IReadOnlyList<CapturedPost> posts)
    {
        long total = 0;
        for (int index = 0; index < posts.Count; index++)
            total += EstimatePostContentBytes(posts[index]);
        return total;
    }
}

internal readonly record struct PerformanceWorkTotals(
    long RecheckFiles,
    long RecheckBytes,
    long LegacyTargetFiles,
    long LegacyTargetBytes,
    long FirstChecks,
    long Captures,
    long CaptureReadBytes,
    long CaptureWrittenBytes,
    long DownloadJobs,
    long DownloadSucceeded,
    long DownloadFailed,
    long DownloadReused,
    long DownloadBytes,
    long PluginCalls,
    long PluginCallErrors,
    long PluginWorkerStarts)
{
    /// <summary>The work performed between <paramref name="earlier"/> and this reading.</summary>
    internal PerformanceWorkTotals Since(PerformanceWorkTotals earlier) => new(
        Math.Max(0L, RecheckFiles - earlier.RecheckFiles),
        Math.Max(0L, RecheckBytes - earlier.RecheckBytes),
        Math.Max(0L, LegacyTargetFiles - earlier.LegacyTargetFiles),
        Math.Max(0L, LegacyTargetBytes - earlier.LegacyTargetBytes),
        Math.Max(0L, FirstChecks - earlier.FirstChecks),
        Math.Max(0L, Captures - earlier.Captures),
        Math.Max(0L, CaptureReadBytes - earlier.CaptureReadBytes),
        Math.Max(0L, CaptureWrittenBytes - earlier.CaptureWrittenBytes),
        Math.Max(0L, DownloadJobs - earlier.DownloadJobs),
        Math.Max(0L, DownloadSucceeded - earlier.DownloadSucceeded),
        Math.Max(0L, DownloadFailed - earlier.DownloadFailed),
        Math.Max(0L, DownloadReused - earlier.DownloadReused),
        Math.Max(0L, DownloadBytes - earlier.DownloadBytes),
        Math.Max(0L, PluginCalls - earlier.PluginCalls),
        Math.Max(0L, PluginCallErrors - earlier.PluginCallErrors),
        Math.Max(0L, PluginWorkerStarts - earlier.PluginWorkerStarts));
}

/// <summary>
/// Opt-in async-local accumulator for actual integrity-hash bytes read within a verification or legacy-target scope.
/// When no scope is active (<see cref="s_activeScopes"/> == 0), <see cref="Add"/> returns on a single volatile read
/// without touching <see cref="AsyncLocal{T}"/>; <see cref="BeginIfActive"/> returns <c>default</c> without allocating.
/// </summary>
internal struct PerformanceReadScope : IDisposable
{
    private static readonly AsyncLocal<StrongBox<long>?> Current = new();
    private static int s_activeScopes;

    private readonly StrongBox<long>? _total;
    private readonly StrongBox<long>? _outer;
    private int _disposed;

    private PerformanceReadScope(StrongBox<long> total, StrongBox<long>? outer)
    {
        _total = total;
        _outer = outer;
    }

    /// <summary>Starts a read scope only when shared minute collection is active; otherwise inert and allocation-free.</summary>
    internal static PerformanceReadScope BeginIfActive() =>
        PerformanceWorkCounters.IsSharedActive ? Begin() : default;

    /// <summary>Unconditionally starts a read scope (used by unit tests and active collection).</summary>
    internal static PerformanceReadScope Begin()
    {
        StrongBox<long>? outer = Current.Value;
        StrongBox<long> total = new(0);
        Interlocked.Increment(ref s_activeScopes);
        Current.Value = total;
        return new PerformanceReadScope(total, outer);
    }

    /// <summary>Credits bytes hashed on the current async flow when at least one scope is active.</summary>
    internal static void Add(long bytes)
    {
        if (bytes <= 0 || Volatile.Read(ref s_activeScopes) == 0) return;
        if (Current.Value is { } total) Interlocked.Add(ref total.Value, bytes);
    }

    /// <summary>Bytes accumulated in this scope so far.</summary>
    internal long Bytes => _total is { } total ? Interlocked.Read(ref total.Value) : 0;

    public void Dispose()
    {
        if (_total == null || Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (ReferenceEquals(Current.Value, _total)) Current.Value = _outer;
        if (_outer != null)
        {
            long bytes = Interlocked.Read(ref _total.Value);
            if (bytes > 0) Interlocked.Add(ref _outer.Value, bytes);
        }
        Interlocked.Decrement(ref s_activeScopes);
    }
}
