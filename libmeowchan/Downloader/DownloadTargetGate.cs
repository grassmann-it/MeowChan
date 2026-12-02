namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Why a destination is waiting and when its next availability check is due.</summary>
public sealed class DownloadTargetWaitState
{
    public string Path { get; }
    public string Reason { get; }
    public DateTimeOffset NextCheckAt { get; }
    internal DownloadTargetWaitState(string path, string reason, DateTimeOffset nextCheckAt)
        => (Path, Reason, NextCheckAt) = (path, reason, nextCheckAt);
}

internal sealed class DownloadTargetGate : IAsyncDisposable
{
    internal const long DefaultReserveBytes = 1L << 30;
    internal static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(60);
    private const int MaximumTargets = 1024;
    private readonly object _sync = new();
    private readonly TimeProvider _clock;
    private readonly Dictionary<(string Path, string? Volume, bool CaptureVolume), Entry> _targets = new();
    private readonly SemaphoreSlim _probes = new(4, 4);
    private readonly CancellationToken _lifetime;
    private long _reserve = DefaultReserveBytes;
    private TaskCompletionSource _changed = Signal();
    private int _activeProbes;
    private TaskCompletionSource? _drained;
    private Task? _disposal;
    internal Func<string, long, long?, CancellationToken, Task<string?>>? ProbeOverride { get; set; }
    internal Func<string, string?> VolumeOverride { get; set; } = DownloadVolumeIdentity.Read;
    internal readonly record struct ProbeResult(bool Ready, string? Volume);
    public event Action? Changed;
    public long Reserve { get { lock (_sync) return _reserve; } }
    public Task ChangeTask { get { lock (_sync) return _changed.Task; } }

    public DownloadTargetGate(TimeProvider clock, CancellationToken lifetime) => (_clock, _lifetime) = (clock, lifetime);

    public IReadOnlyList<DownloadTargetWaitState> Snapshot()
    {
        lock (_sync) return _targets.Values.Where(e => e.Reason != null)
            .Select(e => new DownloadTargetWaitState(e.Path, e.Reason!, e.NextCheckAt)).ToArray();
    }
    public DateTimeOffset? NextCheckAt
    {
        get { lock (_sync) return _targets.Values.Where(e => e.Reason != null).Select(e => (DateTimeOffset?)e.NextCheckAt).Min(); }
    }
    public bool IsBlocked(string path, string? volume = null)
    { lock (_sync) return _targets.TryGetValue(Key(path, volume), out Entry? entry) && entry.Reason != null; }
    public void UpdateReserve(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        lock (_sync)
        {
            _reserve = bytes;
            foreach (Entry entry in _targets.Values.Where(e => e.Reason != null)) entry.NextCheckAt = _clock.GetUtcNow();
            PulseLocked();
        }
        Changed?.Invoke();
    }

    public async Task<bool> CheckAsync(string path, long? expectedSize, CancellationToken cancellationToken, bool force = false,
        string? volume = null) =>
        (await ProbeTargetAsync(path, expectedSize, cancellationToken, force, volume).ConfigureAwait(false)).Ready;

    internal async Task<ProbeResult> ProbeTargetAsync(string path, long? expectedSize, CancellationToken cancellationToken,
        bool force = false, string? volume = null, bool captureVolume = false, bool observeOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<ProbeResult> check;
        Entry entry;
        lock (_sync)
        {
            if (_disposal != null || _lifetime.IsCancellationRequested) return default;
            entry = GetEntryLocked(path, volume, captureVolume);
            entry.ExpectedSize = entry.Probe == null ? expectedSize : Math.Max(entry.ExpectedSize ?? 0, expectedSize ?? 0);
            if (entry.Probe != null) check = entry.Probe;
            else
            {
                if (!force && entry.Reason != null && entry.NextCheckAt > _clock.GetUtcNow()) return default;
                // Run outside every queue/UI lock, with a fixed upper bound on physical probes.
                _activeProbes++;
                check = entry.Probe = Task.Run(() => ProbeAsync(entry));
            }
        }
        ProbeResult result = await check.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (captureVolume && !observeOnly && result.Ready)
        {
            lock (_sync)
                if (entry.Probe == null && entry.Reason == null && entry.ObservedVolume == result.Volume)
                    entry.ObservedVolume = null;
        }
        return result;
    }

    public async Task CheckBlockedAsync(bool force, CancellationToken cancellationToken)
    {
        Entry[] entries;
        lock (_sync) entries = _targets.Values.Where(e => e.Reason != null && (force || e.NextCheckAt <= _clock.GetUtcNow())).ToArray();
        // Never materialize one task per target; four physical probes are the shared upper limit.
        foreach (Entry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProbeTargetAsync(entry.Path, entry.ExpectedSize, cancellationToken, force, entry.ExpectedVolume,
                entry.CaptureVolume, observeOnly: true).ConfigureAwait(false);
        }
    }

    public void Block(string path, Exception failure, string? volume = null)
    {
        lock (_sync)
        {
            if (_disposal != null) return;
            Entry entry = GetEntryLocked(path, volume);
            entry.Revision++;
            entry.Reason = IsDiskFull(failure) ? "disk-full" : "target-unavailable";
            entry.NextCheckAt = _clock.GetUtcNow() + RecheckInterval;
            PulseLocked();
        }
        Changed?.Invoke();
    }

    public static bool IsTargetFailure(Exception failure)
    {
        if (failure is DirectoryNotFoundException or DriveNotFoundException) return true;
        if (failure is not IOException || failure is InvalidDataException or System.Net.Http.HttpIOException) return false;
        int code = failure.HResult & 0xffff;
        return IsDiskFull(failure) || code is 5 or 19 or 21 or 53 or 64 or 67 or 121 or 1231 or 116;
    }
    private static bool IsDiskFull(Exception failure) => (failure.HResult & 0xffff) is 28 or 39 or 112;

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            // Caller cancellation can end a CheckAsync before its physical probe finishes.
            // Close probe creation under the same lock used to count probes; drain queued and
            // running probes before disposing their shared semaphore.
            return new ValueTask(_disposal ??= DrainAndDisposeAsync(
                _activeProbes == 0 ? Task.CompletedTask : (_drained = Signal()).Task));
        }
    }

    private async Task DrainAndDisposeAsync(Task drained)
    {
        await drained.ConfigureAwait(false);
        _probes.Dispose();
    }

    private async Task<ProbeResult> ProbeAsync(Entry entry)
    {
        bool entered = false;
        long revision;
        long reserve;
        lock (_sync) { revision = entry.Revision; reserve = _reserve; }
        try
        {
            await _probes.WaitAsync(_lifetime).ConfigureAwait(false);
            entered = true;
            string? expectedVolume = entry.ExpectedVolume ?? entry.ObservedVolume;
            string? volume = entry.RequiresIdentity ? VolumeOverride(entry.Path) : null;
            // Once a waiting request sees its volume, a retry must not silently adopt the
            // parent filesystem exposed by an unmount (or another volume at the same path).
            if (entry.CaptureVolume) entry.ObservedVolume ??= volume;
            string? reason = entry.RequiresIdentity && (volume == null || (expectedVolume != null && volume != expectedVolume))
                ? "target-unavailable"
                : ProbeOverride != null
                ? await ProbeOverride(entry.Path, reserve, entry.ExpectedSize, _lifetime).ConfigureAwait(false)
                : ProbeFileSystem(entry, reserve);
            lock (_sync)
            {
                if (entry.Revision != revision) return default;
                entry.Reason = reason;
                entry.LastUsed = _clock.GetUtcNow();
                entry.NextCheckAt = _clock.GetUtcNow() + RecheckInterval;
                PulseLocked();
                return new ProbeResult(reason == null, volume);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            lock (_sync)
            {
                entry.Reason = "target-unavailable";
                entry.NextCheckAt = _clock.GetUtcNow() + RecheckInterval;
                PulseLocked();
            }
            return default;
        }
        finally
        {
            if (entered) _probes.Release();
            lock (_sync) { entry.Probe = null; }
            try { Changed?.Invoke(); }
            finally
            {
                lock (_sync)
                    if (--_activeProbes == 0) _drained?.TrySetResult();
            }
        }
    }

    private static string? ProbeFileSystem(Entry entry, long reserve)
    {
        string? existing = DownloadVolumeIdentity.FindExistingDirectory(entry.Path, stopAtInvalidComponent: entry.RequiresIdentity);
        if (existing == null) return "target-unavailable";
        long available;
        if (entry.RequiresIdentity && OperatingSystem.IsWindows())
        {
            if (!DownloadVolumeIdentity.TryGetWindowsFreeSpace(existing, out available)) return "target-unavailable";
        }
        else
        {
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            // On Unix stat the actual directory for pinned jobs, including nested mounts and symlinks.
            // Unpinned work keeps the existing process-local drive-name behavior.
            DriveInfo? drive = entry.RequiresIdentity
                ? new DriveInfo(existing)
                : DriveInfo.GetDrives().Where(d => IsInside(existing, d.RootDirectory.FullName, comparison))
                .OrderByDescending(d => d.RootDirectory.FullName.Length).FirstOrDefault();
            if (drive == null || !drive.IsReady) return "target-unavailable";
            // A disappearing mounted target must not silently become a write to its parent filesystem.
            if (!entry.RequiresIdentity)
            {
                if (entry.Volume != null && !string.Equals(entry.Volume, drive.Name, comparison)) return "target-unavailable";
                entry.Volume ??= drive.Name;
            }
            available = drive.AvailableFreeSpace;
        }
        long size = entry.ExpectedSize ?? 0;
        return available < reserve || size > available - reserve ? "free-space-reserve" : null;
    }
    internal static bool IsInside(string path, string root, StringComparison comparison)
    {
        string prefix = System.IO.Path.EndsInDirectorySeparator(root) ? root : root + System.IO.Path.DirectorySeparatorChar;
        return string.Equals(path, root, comparison) || path.StartsWith(prefix, comparison);
    }

    private static (string Path, string? Volume, bool CaptureVolume) Key(string path, string? volume, bool captureVolume = false) =>
        (OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path, volume, captureVolume);

    private Entry GetEntryLocked(string path, string? volume, bool captureVolume = false)
    {
        var key = Key(path, volume, captureVolume);
        if (_targets.TryGetValue(key, out Entry? entry)) return entry;
        if (_targets.Count >= MaximumTargets)
        {
            Entry? oldest = _targets.Values.Where(e => e.Reason == null && e.Probe == null).MinBy(e => e.LastUsed);
            if (oldest != null) _targets.Remove(Key(oldest.Path, oldest.ExpectedVolume, oldest.CaptureVolume));
            else throw new IOException("The bounded destination availability table is full.");
        }
        _targets.Add(key, entry = new Entry(path, volume, captureVolume));
        return entry;
    }
    private void PulseLocked() { TaskCompletionSource old = _changed; _changed = Signal(); old.TrySetResult(); }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class Entry(string path, string? expectedVolume, bool captureVolume)
    {
        public string Path { get; } = path;
        public string? ExpectedVolume { get; } = expectedVolume;
        public bool CaptureVolume { get; } = captureVolume;
        public bool RequiresIdentity => CaptureVolume || ExpectedVolume != null;
        public string? ObservedVolume;
        public string? Reason;
        public string? Volume;
        public DateTimeOffset NextCheckAt;
        public DateTimeOffset LastUsed;
        public long? ExpectedSize;
        public Task<ProbeResult>? Probe;
        public long Revision;
    }
}
