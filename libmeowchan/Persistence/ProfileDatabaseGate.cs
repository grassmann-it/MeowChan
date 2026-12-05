using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MeowChan.Persistence;

/// <summary>In-process database handle admission, including readers that do not own a profile lease.</summary>
internal sealed class ProfileDatabaseGate
{
    private static readonly Dictionary<string, WeakReference<ProfileDatabaseGate>> Gates = new(ProfileSnapshot.PathComparer);
    private static int _lookups;
    // The weak cache shares admission across leases and passive readers. No one
    // caller owns the gate's lifetime.
    private readonly object _sync = new();
    private readonly Dictionary<int, int> _pinsByThread = new();
    private int _drainThread;
    private int _drainDepth;
    private int _waitingReaders;
    private int _waitingDrains;
    private long _epoch;
    private readonly string _directory;

    private ProfileDatabaseGate(string directory) => _directory = directory;

    internal static ProfileDatabaseGate ForDirectory(string directory)
    {
        string key = ProfileLease.NormalizeDirectory(directory);
        // Passive readers may have reached the active directory through a different spelling or a link.
        // Missing directories still fail in the actual open, with its usual error contract.
        try { key = ProfileDirectoryIdentity.ResolvePhysicalDirectory(key).Path; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { }
        lock (Gates)
        {
            if (++_lookups == 128)
            {
                _lookups = 0;
                List<string> expired = new();
                foreach (var entry in Gates)
                    if (!entry.Value.TryGetTarget(out _)) expired.Add(entry.Key);
                foreach (string path in expired) Gates.Remove(path);
            }
            if (Gates.TryGetValue(key, out var weak) && weak.TryGetTarget(out var existing)) return existing;
            ProfileDatabaseGate created = new(key);
            Gates[key] = new(created);
            return created;
        }
    }

    internal static ProfileDatabaseGate ForDatabase(string path) => ForDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

    // Capture before scheduling a read, so a delayed worker cannot reopen a path after its owner released it.
    internal long Epoch => Interlocked.Read(ref _epoch);

    internal int WaitingReaders { get { lock (_sync) return _waitingReaders; } }
    internal int WaitingDrains { get { lock (_sync) return _waitingDrains; } }
    internal bool IsDrainingOnCurrentThread { get { lock (_sync) return _drainThread == Environment.CurrentManagedThreadId; } }

    internal IDisposable Pin(long? epoch = null)
    {
        int thread = Environment.CurrentManagedThreadId;
        lock (_sync)
        {
            if (_drainThread == thread)
                throw new InvalidOperationException("Ordinary database access is not allowed during profile database maintenance.");
            // A nested pin can complete while its outer pin is keeping a drain waiting.
            if (_pinsByThread.TryGetValue(thread, out int depth)) _pinsByThread[thread] = depth + 1;
            else
            {
                _waitingReaders++;
                try
                {
                    while (_drainThread != 0 || _waitingDrains != 0) Monitor.Wait(_sync);
                    _pinsByThread.Add(thread, 1);
                }
                finally { _waitingReaders--; }
            }
        }
        try
        {
            if (epoch is not null && epoch.Value != Epoch)
                throw new ObjectDisposedException(nameof(ProfileLease), "The reader's profile owner has released the profile.");
            try { ProfileLease.ThrowIfDiscarding(_directory); }
            catch (DirectoryNotFoundException) { } // The actual open reports the missing archive.
            return new Scope(this, exclusive: false);
        }
        catch
        {
            Unpin();
            throw;
        }
    }

    internal IDisposable Drain()
    {
        int thread = Environment.CurrentManagedThreadId;
        lock (_sync)
        {
            if (_pinsByThread.ContainsKey(thread))
                throw new LockRecursionException("A profile database pin cannot be upgraded to a drain.");
            if (_drainThread != thread)
            {
                _waitingDrains++;
                try
                {
                    while (_drainThread != 0 || _pinsByThread.Count != 0) Monitor.Wait(_sync);
                    _drainThread = thread;
                }
                finally
                {
                    _waitingDrains--;
                    // A reader may have been held back solely by an interrupted drain.
                    if (_waitingDrains == 0 && _drainThread == 0) Monitor.PulseAll(_sync);
                }
            }
            _drainDepth++;
        }
        return new Scope(this, exclusive: true);
    }

    internal void InvalidateReaders() => Interlocked.Increment(ref _epoch);

    private void Unpin()
    {
        int thread = Environment.CurrentManagedThreadId;
        lock (_sync)
        {
            if (!_pinsByThread.TryGetValue(thread, out int depth))
                throw new SynchronizationLockException("The current thread does not hold a profile database pin.");
            if (depth > 1)
            {
                _pinsByThread[thread] = depth - 1;
                return;
            }
            _pinsByThread.Remove(thread);
            if (_pinsByThread.Count == 0) Monitor.PulseAll(_sync);
        }
    }

    private void EndDrain()
    {
        lock (_sync)
        {
            if (_drainThread != Environment.CurrentManagedThreadId)
                throw new SynchronizationLockException("The current thread does not hold the profile database drain.");
            if (--_drainDepth != 0) return;
            _drainThread = 0;
            Monitor.PulseAll(_sync);
        }
    }

    private sealed class Scope(ProfileDatabaseGate owner, bool exclusive) : IDisposable
    {
        public void Dispose()
        {
            if (exclusive) owner.EndDrain();
            else owner.Unpin();
        }
    }
}
