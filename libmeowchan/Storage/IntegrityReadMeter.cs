namespace MeowChan.Storage;

using System;
using MeowChan.Downloader;
using System.Threading;

/// <summary>
/// Counts the bytes that integrity reads of saved originals (hashes that release the page cache afterwards, see
/// <see cref="PageCacheAdvice"/>) actually read within a scope and the asynchronous work it starts. The background
/// recheck lane charges these bytes to its read budget: a recheck that ends in a download is not charged with the
/// transferred size, and one whose file was gone or replaced is not charged with the size of whatever sits at the
/// nominal path now.
/// </summary>
internal static class IntegrityReadMeter
{
    private static readonly AsyncLocal<Scope?> Current = new();

    /// <summary>Starts counting for the current asynchronous flow. Dispose ends it.</summary>
    internal static Scope Measure(BandwidthLimiter? limiter = null, MediaReadLane lane = MediaReadLane.Unclassified) => new(limiter, lane);

    internal static Scope? ActiveScope => Current.Value;
    internal static BandwidthLimiter? ReadLimit => ActiveScope?.Limiter;

    internal static void Add(long bytes, MediaReadLane fallback = MediaReadLane.Unclassified)
    {
        if (bytes <= 0) return;
        Scope? scope = ActiveScope;
        scope?.Record(bytes);
        if (scope?.Lane is null or MediaReadLane.Unclassified) MediaReadAttribution.Record(fallback, bytes);
    }

    internal sealed class Scope : IDisposable
    {
        private long _total;
        internal void Record(long bytes)
        {
            Interlocked.Add(ref _total, bytes);
            MediaReadAttribution.Record(Lane, bytes);
        }
        internal MediaReadLane Lane { get; }
        internal BandwidthLimiter? Limiter { get; }
        private readonly Scope? _outer;
        private bool _disposed;

        internal Scope(BandwidthLimiter? limiter, MediaReadLane lane)
        {
            _outer = Current.Value;
            Limiter = limiter;
            Lane = lane;
            Current.Value = this;
        }

        /// <summary>Bytes read so far by integrity hashes in this scope.</summary>
        internal long Bytes => Interlocked.Read(ref _total);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (ReferenceEquals(Current.Value, this)) Current.Value = _outer;
        }
    }
}
