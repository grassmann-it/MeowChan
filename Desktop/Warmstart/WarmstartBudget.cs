using System;
using System.Collections.Generic;

namespace MeowChan.Desktop.Warmstart;

internal readonly record struct WarmstartBudget(long CacheBytes, int SectionBytes, int MemoryBytes, bool SaveUrlsOnExit)
{
    internal const string Downloads = "downloads";

    internal static WarmstartBudget FromConfig(Config config) => new(
        (long)Math.Clamp(config.WarmstartCacheLimitMiB, Config.WarmstartCacheLimitMiBMinimum, Config.WarmstartCacheLimitMiBMaximum) * 1024 * 1024,
        Math.Clamp(config.WarmstartSectionLimitKiB, Config.WarmstartSectionLimitKiBMinimum, Config.WarmstartSectionLimitKiBMaximum) * 1024,
        Math.Clamp(config.WarmstartMemoryLimitMiB, Config.WarmstartMemoryLimitMiBMinimum, Config.WarmstartMemoryLimitMiBMaximum) * 1024 * 1024,
        config.SaveUrlsOnExit);

    internal bool Allows(string section) => CacheBytes > 0 && (section != Downloads || SaveUrlsOnExit);
}

/// <summary>Accounts for live read buffers and estimates reserved by decoded section owners.</summary>
internal sealed class WarmstartMemoryBudget
{
    private readonly object _gate = new();
    private readonly List<WeakReference<byte[]>> _buffers = [];
    private int _reserved;

    internal byte[]? TryAllocate(int bytes, int limit)
    {
        lock (_gate)
        {
            if (bytes > Available(limit)) return null;
            byte[] buffer = GC.AllocateUninitializedArray<byte>(bytes);
            _buffers.Add(new(buffer));
            return buffer;
        }
    }

    internal IDisposable? TryReserve(int bytes, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        lock (_gate)
        {
            if (bytes > Available(limit)) return null;
            _reserved += bytes;
            return new Reservation(this, bytes);
        }
    }

    // The contract returns ReadOnlyMemory<byte>. Retain no strong reference to its backing array.
    private int Available(int limit)
    {
        int remaining = limit - _reserved;
        for (int i = _buffers.Count - 1; i >= 0; i--)
        {
            if (_buffers[i].TryGetTarget(out byte[]? buffer)) remaining -= buffer.Length;
            else _buffers.RemoveAt(i);
        }
        return remaining;
    }

    private sealed class Reservation(WarmstartMemoryBudget owner, int bytes) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_released) return;
                _released = true;
                owner._reserved -= bytes;
            }
        }
    }
}
