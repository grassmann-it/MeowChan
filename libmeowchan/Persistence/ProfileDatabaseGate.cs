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

    internal int WaitingReaders => _admission.Lock.WaitingReadCount;
    internal int WaitingDrains => _admission.Lock.WaitingWriteCount;
    internal bool IsDrainingOnCurrentThread => _admission.Lock.IsWriteLockHeld;

    internal IDisposable Pin(long? epoch = null)
    {
        if (_admission.Lock.IsWriteLockHeld)
            throw new InvalidOperationException("Ordinary database access is not allowed during profile database maintenance.");
        _admission.Lock.EnterReadLock();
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
            _admission.Lock.ExitReadLock();
            throw;
        }
    }

    internal IDisposable Drain()
    {
        _admission.Lock.EnterWriteLock();
        return new Scope(this, exclusive: true);
    }

    internal void InvalidateReaders() => Interlocked.Increment(ref _admission.Epoch);

    private sealed class Scope(ProfileDatabaseGate owner, bool exclusive) : IDisposable
    {
        public void Dispose()
        {
            if (exclusive) owner._admission.Lock.ExitWriteLock();
            else owner._admission.Lock.ExitReadLock();
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
        Justification = "Admission is shared through a weak index. No single caller can dispose the lock; its wait handles are reclaimed with it.")]
    private sealed class Admission
    {
        internal readonly ReaderWriterLockSlim Lock = new(LockRecursionPolicy.SupportsRecursion);
        internal long Epoch;
    }
}
