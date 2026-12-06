namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Persistence;

/// <summary>Why a destination is waiting and when its next availability check is due.</summary>
public sealed class DownloadTargetWaitState
{
    public string Path { get; }
    public string Reason { get; }
    public DateTimeOffset NextCheckAt { get; }
    internal DownloadTargetWaitState(string path, string reason, DateTimeOffset nextCheckAt)
        => (Path, Reason, NextCheckAt) = (path, reason, nextCheckAt);
}

internal sealed class DownloadTargetGate
{
    internal const long DefaultReserveBytes = 1L << 30;
    internal static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(60);
    internal const int RecheckIntervalSecondsDefault = 60, RecheckIntervalSecondsMinimum = 10, RecheckIntervalSecondsMaximum = 3600;
    internal const int MaximumTargetsDefault = 1024, MaximumTargetsMinimum = 16, MaximumTargetsMaximum = 16384;
    private TimeSpan _recheckInterval = RecheckInterval;
    private int _maximumTargets = MaximumTargetsDefault;
    private readonly object _sync = new();
    private readonly TimeProvider _clock;
    private readonly Dictionary<(string Path, string? Volume, bool CaptureVolume), Entry> _targets = new();
    private readonly BooruAsyncPermits _probes = new(4);
    private readonly CancellationToken _lifetime;
    private long _reserve = DefaultReserveBytes;
    private TaskCompletionSource _changed = Signal();
    private int _activeProbes;
    private long _measurementSequence;
    private TaskCompletionSource? _drained;
    private Task? _shutdown;
    internal Func<string, long, long?, CancellationToken, Task<string?>>? ProbeOverride { get; set; }
    // Replaces only the physical free-space read (null = unavailable). Unlike ProbeOverride it is
    // demand-free, so overlapping probes of one entry can share it and decide their own demand.
    internal Func<string, CancellationToken, Task<long?>>? MeasureOverride { get; set; }
    internal Func<string, string?> VolumeOverride { get; set; } = DownloadVolumeIdentity.Read;
    internal string? ReadVolume(string path) => VolumeOverride(path);
    // Sequence orders the physical read behind the answer (0 = none). Physical is set only when the
    // read is demand-free and can therefore be shared with overlapping probes of other demands.
    internal readonly record struct ProbeResult(bool Ready, string? Volume, PhysicalMeasurement? Physical = null, long Sequence = 0);
    /// <summary>
    /// One physical read of a target: volume identity plus free bytes (null = unavailable).
    /// Valid only for the entry revision and profile it was taken under; Sequence orders reads per entry.
    /// </summary>
    internal sealed record PhysicalMeasurement(long Revision, ProfileLease? Profile, long Reserve, string? Volume,
        long? Available, long Sequence)
    {
        public string? Decide(long? expectedSize)
        {
            if (Available is not long available) return "target-unavailable";
            long size = expectedSize ?? 0;
            return available < Reserve || size > available - Reserve ? "free-space-reserve" : null;
        }
    }
    public event Action? Changed;
    public long Reserve { get { lock (_sync) return _reserve; } }
    internal TimeSpan EffectiveRecheckInterval { get { lock (_sync) return _recheckInterval; } }
    internal int EffectiveMaximumTargets { get { lock (_sync) return _maximumTargets; } }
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
    public bool IsBlocked(string path, long? expectedSize, string? volume = null,
        bool allowSmallerReserveProbe = false, ProfileLease? profile = null)
    {
        lock (_sync) return _targets.TryGetValue(Key(path, volume), out Entry? entry) && entry.Blocks(expectedSize)
            && !(allowSmallerReserveProbe && entry.CanProbeSmallerReserve(expectedSize, profile));
    }

    // Called while publishing the accepted replacement under the queue lock.
    // Keep the block/volume until an authorized probe of the new demand succeeds.
    // The caller wakes the poller without invoking Changed under its lock.
    internal bool ReviseBlockedDemand(string path, string? volume, long? expectedSize)
    {
        lock (_sync)
        {
            if (!_targets.TryGetValue(Key(path, volume), out Entry? entry) || entry.Reason == null) return false;
            entry.Revision++;
            entry.ExpectedSize = expectedSize;
            entry.RevisedDemand = true;
            entry.NextCheckAt = _clock.GetUtcNow();
            PulseLocked();
            return true;
        }
    }

    public void UpdateReserve(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        lock (_sync)
        {
            if (_reserve == bytes) return;
            _reserve = bytes;
            foreach (Entry entry in _targets.Values)
            {
                entry.ReadyThrough = null;
                entry.Revision++;
                if (entry.Reason != null) entry.NextCheckAt = _clock.GetUtcNow();
            }
            PulseLocked();
        }
        Changed?.Invoke();
    }

    // Live-applies the configured recheck interval and tracked-target cap (clamped to the supported bounds).
    internal void UpdateLimits(TimeSpan recheckInterval, int maximumTargets)
    {
        TimeSpan interval = TimeSpan.FromSeconds(Math.Clamp(recheckInterval.TotalSeconds,
            RecheckIntervalSecondsMinimum, RecheckIntervalSecondsMaximum));
        int max = Math.Clamp(maximumTargets, MaximumTargetsMinimum, MaximumTargetsMaximum);
        lock (_sync)
        {
            if (_recheckInterval == interval && _maximumTargets == max) return;
            bool shorter = interval < _recheckInterval;
            _recheckInterval = interval;
            _maximumTargets = max;
            if (!shorter) return;
            DateTimeOffset limit = _clock.GetUtcNow() + interval;
            foreach (Entry entry in _targets.Values)
                if (entry.Reason != null && entry.NextCheckAt > limit) entry.NextCheckAt = limit;
            PulseLocked();
        }
        Changed?.Invoke();
    }

    /// <param name="freshMeasurement">
    /// Set immediately before a transfer: a ready answer then requires a physical read that began after
    /// this call, so a remount or volume change after an earlier overlapping probe is never inherited.
    /// </param>
    public async Task<bool> CheckAsync(string path, long? expectedSize, CancellationToken cancellationToken, bool force = false,
        string? volume = null, ProfileLease? profile = null, bool freshMeasurement = false) =>
        (await ProbeTargetAsync(path, expectedSize, cancellationToken, force, volume, profile: profile,
            freshMeasurement: freshMeasurement).ConfigureAwait(false)).Ready;

    internal async Task<ProbeResult> ProbeTargetAsync(string path, long? expectedSize, CancellationToken cancellationToken,
        bool force = false, string? volume = null, bool captureVolume = false, ProfileLease? profile = null,
        bool allowSmallerReserveProbe = false, bool freshMeasurement = false)
    {
        long arrival;
        lock (_sync) arrival = _measurementSequence;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<ProbeResult> check;
            Entry entry;
            bool matches;
            lock (_sync)
            {
                if (_shutdown != null || _lifetime.IsCancellationRequested) return default;
                entry = GetEntryLocked(path, volume, captureVolume);
                // A failed size does not rule out a smaller new admission. It must
                // prove its own demand without bypassing a volume or revision wait.
                if (!force && entry.Blocks(expectedSize)
                    && !(allowSmallerReserveProbe && entry.CanProbeSmallerReserve(expectedSize, profile)))
                    return default;
                check = entry.Probe ?? StartProbeLocked(entry, expectedSize, profile, recheck: force);
                matches = entry.ProbingSize == expectedSize && ReferenceEquals(entry.ProbingProfile, profile)
                    && entry.ProbingRevision == entry.Revision;
            }
            ProbeResult result = await check.WaitAsync(cancellationToken).ConfigureAwait(false);
            bool fresh = !freshMeasurement || result.Sequence > arrival;
            if (matches)
            {
                // A blocked answer from an older read is conservative. Only a ready one needs its own read.
                if (result.Ready && !fresh) continue;
            }
            else
            {
                // A probe for a different demand is not a transfer permit. Its physical read is
                // shared, but this caller decides reserve and remaining demand for itself.
                if (!fresh || !TryApplySharedMeasurement(entry, result.Physical, expectedSize, profile, force, out result))
                    continue;
            }
            if (captureVolume && result.Ready)
            {
                lock (_sync)
                    if (entry.Probe == null && entry.Reason == null && entry.ObservedVolume == result.Volume)
                        entry.ObservedVolume = null;
            }
            return result;
        }
    }

    // Applies an overlapping probe's physical read to this caller's own demand, exactly as its own
    // probe would have done. Refused after any revision change (block, reserve, revised demand).
    private bool TryApplySharedMeasurement(Entry entry, PhysicalMeasurement? measurement, long? expectedSize,
        ProfileLease? profile, bool recheck, out ProbeResult result)
    {
        result = default;
        if (measurement == null) return false;
        bool changed;
        lock (_sync)
        {
            if (_shutdown != null || _lifetime.IsCancellationRequested) return true;
            if (entry.Revision != measurement.Revision || !ReferenceEquals(measurement.Profile, profile)) return false;
            // A newer read of this entry has already been applied: never let an older one overwrite it.
            if (entry.MeasuredSequence > measurement.Sequence) return false;
            string? reason = measurement.Decide(expectedSize);
            WaitState previous = entry.State;
            ApplyDecisionLocked(entry, reason, expectedSize, profile, recheck);
            changed = PublishChangeLocked(entry, previous);
            result = new ProbeResult(reason == null, measurement.Volume, measurement, measurement.Sequence);
        }
        if (changed) Changed?.Invoke();
        return true;
    }

    public async Task CheckBlockedAsync(bool force, CancellationToken cancellationToken, Func<ProfileLease?, bool>? authorized = null)
    {
        Entry[] entries;
        lock (_sync) entries = _targets.Values.Where(e => e.Reason != null && (force || e.NextCheckAt <= _clock.GetUtcNow())).ToArray();
        // Never materialize one task per target; four physical probes are the shared upper limit.
        foreach (Entry entry in entries)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long revision;
                ProfileLease? profile;
                lock (_sync) { revision = entry.Revision; profile = entry.BlockedProfile; }
                // Profile validation may take queue/kernel locks. Do not hold the target lock.
                bool permitted = authorized?.Invoke(profile) ?? true;
                Task<ProbeResult>? check = null;
                bool matches = false;
                bool changed = false;
                lock (_sync)
                {
                    if (_shutdown != null || _lifetime.IsCancellationRequested) return;
                    if (entry.Reason == null || (!force && entry.NextCheckAt > _clock.GetUtcNow())) break;
                    if (entry.Revision != revision || !ReferenceEquals(entry.BlockedProfile, profile)) continue;
                    if (!permitted)
                    {
                        if (force) break;
                        WaitState previous = entry.State;
                        entry.NextCheckAt = _clock.GetUtcNow() + _recheckInterval;
                        changed = PublishChangeLocked(entry, previous);
                    }
                    else
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        check = entry.Probe ?? StartProbeLocked(entry, entry.ExpectedSize, profile, recheck: true);
                        matches = entry.ProbingRevision == revision && entry.ProbingSize == entry.ExpectedSize
                            && ReferenceEquals(entry.ProbingProfile, profile);
                    }
                }
                if (check == null)
                {
                    if (changed) Changed?.Invoke();
                    break;
                }
                // Keep the caller's producer Use until the physical check has finished.
                await check.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // A forced check may have met a superseded probe. Retry with its
                // current demand (the automatic loop already revisits due entries).
                lock (_sync) if (!force || matches && entry.Revision == revision) break;
            }
        }
    }

    public void Block(string path, Exception failure, string? volume = null, long? expectedSize = null, ProfileLease? profile = null)
    {
        bool changed;
        lock (_sync)
        {
            if (_shutdown != null) return;
            Entry entry = GetEntryLocked(path, volume);
            WaitState previous = entry.State;
            entry.Revision++;
            if (entry.Reason == null) entry.ExpectedSize = expectedSize;
            entry.BlockedProfile = profile;
            entry.ReadyThrough = null;
            entry.Reason = IsDiskFull(failure) ? "disk-full" : "target-unavailable";
            if (!entry.RevisedDemand) entry.NextCheckAt = _clock.GetUtcNow() + _recheckInterval;
            changed = PublishChangeLocked(entry, previous);
        }
        if (changed) Changed?.Invoke();
    }

    public static bool IsTargetFailure(Exception failure)
    {
        if (failure is DirectoryNotFoundException or DriveNotFoundException) return true;
        if (failure is not IOException || failure is InvalidDataException or System.Net.Http.HttpIOException) return false;
        int code = failure.HResult & 0xffff;
        return IsDiskFull(failure) || code is 5 or 19 or 21 or 53 or 64 or 67 or 121 or 1231 or 116;
    }
    private static bool IsDiskFull(Exception failure) => (failure.HResult & 0xffff) is 28 or 39 or 112;

    internal Task StopAsync()
    {
        lock (_sync)
        {
            // Callers can cancel before their physical probe finishes. Close admission
            // under the same lock used to count probes and wait for every one to exit.
            return _shutdown ??= _activeProbes == 0 ? Task.CompletedTask : (_drained = Signal()).Task;
        }
    }

    private Task<ProbeResult> StartProbeLocked(Entry entry, long? expectedSize, ProfileLease? profile, bool recheck)
    {
        long revision = entry.ProbingRevision = entry.Revision;
        long reserve = _reserve;
        entry.ProbingSize = expectedSize;
        entry.ProbingProfile = profile;
        // Run outside every queue/UI lock, with a fixed upper bound on physical probes.
        _activeProbes++;
        return entry.Probe = Task.Run(() => ProbeAsync(entry, revision, reserve, expectedSize, profile, recheck));
    }

    private async Task<ProbeResult> ProbeAsync(Entry entry, long revision, long reserve, long? expectedSize, ProfileLease? profile,
        bool recheck)
    {
        bool entered = false;
        bool changed = false;
        try
        {
            await _probes.WaitAsync(_lifetime).ConfigureAwait(false);
            entered = true;
            string? expectedVolume;
            lock (_sync)
            {
                if (entry.Revision != revision) return default;
                expectedVolume = entry.ExpectedVolume ?? entry.ObservedVolume;
            }
            long sequence;
            lock (_sync) sequence = ++_measurementSequence;
            string? volume = entry.RequiresIdentity ? ReadVolume(entry.Path) : null;
            bool identityFailed = entry.RequiresIdentity && (volume == null || (expectedVolume != null && volume != expectedVolume));
            PhysicalMeasurement? measurement = null;
            string? reason;
            if (identityFailed)
            {
                reason = "target-unavailable";
                measurement = new PhysicalMeasurement(revision, profile, reserve, volume, null, sequence);
            }
            else if (ProbeOverride != null)
                reason = await ProbeOverride(entry.Path, reserve, expectedSize, _lifetime).ConfigureAwait(false);
            else
            {
                long? available = MeasureOverride != null
                    ? await MeasureOverride(entry.Path, _lifetime).ConfigureAwait(false)
                    : MeasureFileSystem(entry);
                measurement = new PhysicalMeasurement(revision, profile, reserve, volume, available, sequence);
                reason = measurement.Decide(expectedSize);
            }
            lock (_sync)
            {
                // Keep the initial volume binding even if a reserve change invalidated the result.
                if (entry.CaptureVolume) entry.ObservedVolume ??= volume;
                if (entry.Revision != revision) return default;
                WaitState previous = entry.State;
                ApplyDecisionLocked(entry, reason, expectedSize, profile, recheck);
                entry.MeasuredSequence = Math.Max(entry.MeasuredSequence, sequence);
                changed = PublishChangeLocked(entry, previous);
                return new ProbeResult(reason == null, volume, measurement, sequence);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            lock (_sync)
            {
                if (entry.Revision == revision)
                {
                    WaitState previous = entry.State;
                    ApplyProbeLocked(entry, "target-unavailable", expectedSize, profile, recheck);
                    changed = PublishChangeLocked(entry, previous);
                }
            }
            return default;
        }
        finally
        {
            if (entered) _probes.Release();
            lock (_sync) { entry.Probe = null; entry.ProbingProfile = null; }
            try { if (changed) Changed?.Invoke(); }
            finally
            {
                lock (_sync)
                    if (--_activeProbes == 0) _drained?.TrySetResult();
            }
        }
    }

    private void ApplyDecisionLocked(Entry entry, string? reason, long? expectedSize, ProfileLease? profile, bool recheck)
    {
        long reserveDemand = expectedSize ?? 0;
        if (reason != null || recheck || entry.Reason == null)
            ApplyProbeLocked(entry, reason, expectedSize, profile, recheck);
        else if (entry.ReadyThrough == null || reserveDemand > entry.ReadyThrough)
        {
            // Let the proven size reach admission and its own pre-transfer
            // check without releasing the larger reservation.
            entry.ReadyThrough = reserveDemand;
        }
    }

    private void ApplyProbeLocked(Entry entry, string? reason, long? expectedSize, ProfileLease? profile, bool recheck)
    {
        entry.Reason = reason;
        entry.ExpectedSize = expectedSize;
        entry.RevisedDemand = false;
        entry.BlockedProfile = reason == null ? null : profile;
        long size = expectedSize ?? 0;
        if (reason == null)
        {
            if (recheck) entry.ReadyThrough = Math.Max(entry.ReadyThrough ?? 0, size);
        }
        else if (reason != "free-space-reserve" || size == 0) entry.ReadyThrough = null;
        else if (entry.ReadyThrough >= size) entry.ReadyThrough = size - 1;
        entry.LastUsed = _clock.GetUtcNow();
        entry.NextCheckAt = entry.LastUsed + _recheckInterval;
    }

    private bool PublishChangeLocked(Entry entry, WaitState previous)
    {
        if (entry.State == previous) return false;
        PulseLocked();
        return true;
    }

    // Physical part only: free bytes on the filesystem reached by the entry, or null when unavailable.
    private static long? MeasureFileSystem(Entry entry)
    {
        string? existing = DownloadVolumeIdentity.FindExistingDirectory(entry.Path, stopAtInvalidComponent: entry.RequiresIdentity);
        if (existing == null) return null;
        long available;
        if (entry.RequiresIdentity && OperatingSystem.IsWindows())
        {
            if (!DownloadVolumeIdentity.TryGetWindowsFreeSpace(existing, out available)) return null;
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
            if (drive == null || !drive.IsReady) return null;
            // A disappearing mounted target must not silently become a write to its parent filesystem.
            if (!entry.RequiresIdentity)
            {
                if (entry.Volume != null && !string.Equals(entry.Volume, drive.Name, comparison)) return null;
                entry.Volume ??= drive.Name;
            }
            available = drive.AvailableFreeSpace;
        }
        return available;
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
        if (_targets.Count >= _maximumTargets)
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
    private readonly record struct WaitState(string? Reason, DateTimeOffset NextCheckAt, long? ReadyThrough,
        long? ExpectedSize, bool RevisedDemand, ProfileLease? Profile);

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
        public bool RevisedDemand;
        public ProfileLease? BlockedProfile;
        public long? ReadyThrough;
        public WaitState State => Reason == null ? default :
            Reason == "free-space-reserve" && !RevisedDemand
                ? new(Reason, NextCheckAt, ReadyThrough, ExpectedSize ?? 0, false, BlockedProfile)
                : new(Reason, NextCheckAt, null, null, RevisedDemand, BlockedProfile);
        // A larger job can re-block a shared target before a smaller job gets
        // its worker. Let the smaller one reach its own fresh physical check.
        public bool Blocks(long? size) => Reason != null
            && (RevisedDemand || Reason != "free-space-reserve" || !(ReadyThrough >= (size ?? 0)));
        public bool CanProbeSmallerReserve(long? size, ProfileLease? profile) => Reason == "free-space-reserve"
            && !RevisedDemand && ReferenceEquals(BlockedProfile, profile) && (size ?? 0) < (ExpectedSize ?? 0);
        public Task<ProbeResult>? Probe;
        public long Revision;
        public long ProbingRevision;
        // Sequence of the newest physical read applied to this entry.
        public long MeasuredSequence;
        public long? ProbingSize;
        public ProfileLease? ProbingProfile;
    }
}
