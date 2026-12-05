namespace MeowChan.Persistence;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Serializes access to each key until its last owner or waiter leaves.</summary>
internal sealed class KeyedGate(StringComparer comparer)
{
    private readonly Dictionary<string, Entry> _gates = new(comparer);
    internal int Count { get { lock (_gates) return _gates.Count; } }

    internal IDisposable Enter(string key)
    {
        Entry entry = Retain(key);
        try { entry.Gate.Wait(); }
        catch { Release(key, entry, acquired: false); throw; }
        return new Lease(this, key, entry);
    }

    internal async ValueTask<IDisposable> EnterAsync(string key, CancellationToken token = default)
    {
        Entry entry = Retain(key);
        try { await entry.Gate.WaitAsync(token).ConfigureAwait(false); }
        catch { Release(key, entry, acquired: false); throw; }
        return new Lease(this, key, entry);
    }

    private Entry Retain(string key)
    {
        lock (_gates)
        {
            if (!_gates.TryGetValue(key, out Entry? entry)) _gates.Add(key, entry = new());
            entry.Users++;
            return entry;
        }
    }

    private void Release(string key, Entry entry, bool acquired)
    {
        lock (_gates)
        {
            if (acquired) entry.Gate.Release();
            if (--entry.Users == 0)
            {
                _gates.Remove(key);
                entry.Dispose();
            }
        }
    }

    private sealed class Entry : IDisposable
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int Users;
        public void Dispose() => Gate.Dispose();
    }

    private sealed class Lease(KeyedGate owner, string key, Entry entry) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(key, entry, acquired: true);
        }
    }
}
