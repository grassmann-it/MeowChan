namespace MeowChan.Storage;

using System;
using System.Runtime.CompilerServices;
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
    private static readonly AsyncLocal<StrongBox<long>?> Current = new();

    /// <summary>Starts counting for the current asynchronous flow. Dispose ends it.</summary>
    internal static Scope Measure() => new();

    internal static void Add(long bytes)
    {
        if (bytes > 0 && Current.Value is { } total) Interlocked.Add(ref total.Value, bytes);
    }

    internal sealed class Scope : IDisposable
    {
        private readonly StrongBox<long> _total = new();
        private readonly StrongBox<long>? _outer;
        private bool _disposed;

        internal Scope()
        {
            _outer = Current.Value;
            Current.Value = _total;
        }

        /// <summary>Bytes read so far by integrity hashes in this scope.</summary>
        internal long Bytes => Interlocked.Read(ref _total.Value);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (ReferenceEquals(Current.Value, _total)) Current.Value = _outer;
        }
    }
}
