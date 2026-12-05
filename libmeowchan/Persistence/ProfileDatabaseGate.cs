using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MeowChan.Persistence;

/// <summary>In-process database handle admission, including readers that do not own a profile lease.</summary>
internal sealed class ProfileDatabaseGate
{
    private static readonly Dictionary<(ulong Device, ulong Inode), WeakReference<Admission>> PhysicalGates = new();
    private static readonly Dictionary<string, WeakReference<Admission>> PathGates = new(ProfileSnapshot.PathComparer);
    private static readonly object GateIndex = new();
    private static int _lookups;
    private readonly Admission _admission;
    private readonly string _directory;

    private ProfileDatabaseGate(string directory, Admission admission)
    {
        _directory = directory;
        _admission = admission;
    }

    internal static ProfileDatabaseGate ForDirectory(string directory)
    {
        string path = ProfileLease.NormalizeDirectory(directory);
        ProfileDirectoryIdentity? identity = null;
        // Bind mounts can have distinct canonical paths for the same directory. Share admission by identity,
        // while each caller keeps its own path for the discard check. Missing directories still fail at open.
        try { (path, identity) = ProfileDirectoryIdentity.ResolvePhysicalDirectory(path); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { }
        lock (GateIndex)
        {
            if (++_lookups == 128)
            {
                _lookups = 0;
                RemoveExpired(PhysicalGates);
                RemoveExpired(PathGates);
            }
            Admission admission = identity is null ? GetAdmission(PathGates, path) : GetAdmission(PhysicalGates, identity.Key);
            return new(path, admission);
        }
    }

    private static Admission GetAdmission<TKey>(Dictionary<TKey, WeakReference<Admission>> index, TKey key) where TKey : notnull
    {
        if (index.TryGetValue(key, out var weak) && weak.TryGetTarget(out var existing)) return existing;
        Admission created = new();
        index[key] = new(created);
        return created;
    }

    private static void RemoveExpired<TKey>(Dictionary<TKey, WeakReference<Admission>> index) where TKey : notnull
    {
        List<TKey> expired = new();
        foreach (var entry in index)
            if (!entry.Value.TryGetTarget(out _)) expired.Add(entry.Key);
        foreach (TKey key in expired) index.Remove(key);
    }

    internal static ProfileDatabaseGate ForDatabase(string path) => ForDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

    // Capture before scheduling a read, so a delayed worker cannot reopen a path after its owner released it.
    internal long Epoch => Interlocked.Read(ref _admission.Epoch);

    internal int WaitingReaders => _admission.WaitingReaders;
    internal int WaitingDrains => _admission.WaitingDrains;
    internal bool IsDrainingOnCurrentThread => _admission.IsDrainingOnCurrentThread;

    // Pins and drains belong to a synchronous database scope on the current thread.
    internal IDisposable Pin(long? epoch = null)
    {
        _admission.Pin();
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
            _admission.Unpin();
            throw;
        }
    }

    internal IDisposable Drain()
    {
        _admission.Drain();
        return new Scope(this, exclusive: true);
    }

    internal void InvalidateReaders() => Interlocked.Increment(ref _admission.Epoch);

    private sealed class Scope(ProfileDatabaseGate owner, bool exclusive) : IDisposable
    {
        public void Dispose()
        {
            if (exclusive) owner._admission.EndDrain();
            else owner._admission.Unpin();
        }
    }

    // The weak indexes share admission across leases and passive readers.
    private sealed class Admission
    {
        private readonly object _sync = new();
        private readonly Dictionary<int, int> _pinsByThread = new();
        private int _drainThread;
        private int _drainDepth;
        private int _waitingReaders;
        private int _waitingDrains;

        internal long Epoch;

        internal int WaitingReaders { get { lock (_sync) return _waitingReaders; } }
        internal int WaitingDrains { get { lock (_sync) return _waitingDrains; } }
        internal bool IsDrainingOnCurrentThread { get { lock (_sync) return _drainThread == Environment.CurrentManagedThreadId; } }

        internal void Pin()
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
        }

        internal void Drain()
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
        }

        internal void Unpin()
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

        internal void EndDrain()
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
    }
}
