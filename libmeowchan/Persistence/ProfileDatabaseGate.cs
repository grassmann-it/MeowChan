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
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.SupportsRecursion);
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

    internal int WaitingReaders => _lock.WaitingReadCount;
    internal int WaitingDrains => _lock.WaitingWriteCount;
    internal bool IsDrainingOnCurrentThread => _lock.IsWriteLockHeld;

    internal IDisposable Pin(long? epoch = null)
    {
        if (_lock.IsWriteLockHeld)
            throw new InvalidOperationException("Ordinary database access is not allowed during profile database maintenance.");
        _lock.EnterReadLock();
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
            _lock.ExitReadLock();
            throw;
        }
    }

    internal IDisposable Drain()
    {
        _lock.EnterWriteLock();
        return new Scope(this, exclusive: true);
    }

    internal void InvalidateReaders() => Interlocked.Increment(ref _epoch);

    private sealed class Scope(ProfileDatabaseGate owner, bool exclusive) : IDisposable
    {
        public void Dispose()
        {
            if (exclusive) owner._lock.ExitWriteLock();
            else owner._lock.ExitReadLock();
        }
    }
}
