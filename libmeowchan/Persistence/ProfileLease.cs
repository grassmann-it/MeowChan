using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

/// <summary>
/// Owns exclusive write access to one profile for its entire lifetime. A profile
/// without a protocol marker is adopted while holding both the new lock
/// and, if legacy data exists, the old lock. The marker is published atomically
/// only after that adoption succeeds. Subsequent owners use only the new lock.
/// Old software restarted after adoption does not honor the new lock; concurrent
/// old/new use and downgrade of adopted data are unsupported.
/// </summary>
public sealed class ProfileLease : IDisposable
{
    private const string LockName = ".meowchan-profile.lock";
    internal const string DiscardMarkerName = ".meowchan-profile.discard";
    private const string LegacyLockName = ".ochan-profile.lock";
    private const string MarkerName = ".meowchan-profile.protocol";
    private const string MarkerValue = "MeowChan profile protocol v1\n";
    private const string LockConflictKey = "MeowChan.ProfileLease.LockConflict";
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private readonly object _sync = new object();
    private FileStream? _lockStream;
    private readonly ProfileDirectoryIdentity? _directoryIdentity;
    private readonly ProfileAdmission _admission;
    private object? _startupOwner;

    public string ProfileDirectory { get; }
    // Captured under the exclusive lease, before this acquisition publishes protocol traces.
    internal bool WasEmptyAtAcquisition { get; }

    // One cooperative admission domain belongs to exactly one lease lifetime.
    // It is intentionally internal: the kernel is not a public import/apply API.
    internal ProfileAdmission Admission => _admission;

    /// <summary>Write limits of the profile's private lists (user settings); the defaults are the former fixed values.</summary>
    internal ProfileStoreLimits StoreLimits { get; } = new();

    /// <summary>SQLite memory and WAL-checkpoint tuning shared by every session of this lease (user settings).</summary>
    internal ProfileSqliteTuning SqliteTuning { get; } = new();

    private ProfileLease(string profileDirectory, FileStream lockStream, bool wasEmpty, ProfileDirectoryIdentity? identity)
    {
        ProfileDirectory = profileDirectory;
        _lockStream = lockStream;
        WasEmptyAtAcquisition = wasEmpty;
        _directoryIdentity = identity;
        _admission = new ProfileAdmission();
        DatabaseGate = ProfileDatabaseGate.ForDirectory(profileDirectory);
        _admission.ShutdownCompleted = StopKeepingDatabaseConnections;
    }

    internal ProfileDatabaseGate DatabaseGate { get; }
    private readonly System.Collections.Generic.List<ProfileSqliteSession> _databaseSessions = new();
    private ProfileStorageKind? _storageKind;
    private ProfileInspectionSnapshot? _startupInspection;
    internal (string SourceDirectory, ProfileSnapshotFile[] Files)? StartupPluginCopy { get; set; }
    private long _booruCatalogInspections;

    internal long BooruCatalogInspections => Interlocked.Read(ref _booruCatalogInspections);
    internal void NoteBooruCatalogInspection() => Interlocked.Increment(ref _booruCatalogInspections);

    internal void RecordStartupInspection(ProfileInspectionSnapshot snapshot)
    {
        lock (_sync) _startupInspection = snapshot;
    }

    internal ProfileInspectionSnapshot? TakeStartupInspection()
    {
        lock (_sync)
        {
            ProfileInspectionSnapshot? snapshot = _startupInspection;
            _startupInspection = null;
            return snapshot;
        }
    }

    internal bool TryReadOpenDatabaseUserVersion(string path, out int userVersion)
    {
        userVersion = 0;
        return FindDatabaseSession(path)?.TryReadUserVersionDuringMaintenance(out userVersion) == true;
    }

    internal void QuiesceDatabaseForBootstrap(string path)
    {
        if (!Monitor.IsEntered(_sync) || !DatabaseGate.IsDrainingOnCurrentThread)
            throw new InvalidOperationException("Database bootstrap requires exclusive maintenance admission.");
        FindDatabaseSession(path)?.Quiesce(strict: true);
    }

    private ProfileSqliteSession? FindDatabaseSession(string path)
    {
        string full = Path.GetFullPath(path);
        lock (_databaseSessions)
            return IsHeld ? _databaseSessions.Find(session => ProfileSnapshot.PathComparer.Equals(session.Path, full)) : null;
    }

    /// <summary>The connection session of <paramref name="path"/>, shared by every store of this lease on that file.</summary>
    internal ProfileSqliteSession GetDatabaseSession(string path,
        Func<string, Microsoft.Data.Sqlite.SqliteOpenMode, Microsoft.Data.Sqlite.SqliteConnection>? open = null,
        Microsoft.Data.Sqlite.SqliteOpenMode writerMode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate)
    {
        string full = Path.GetFullPath(path);
        lock (_databaseSessions)
        {
            ObjectDisposedException.ThrowIf(!IsHeld, this);
            foreach (ProfileSqliteSession existing in _databaseSessions)
                if (ProfileSnapshot.PathComparer.Equals(existing.Path, full)) return existing;
            ProfileSqliteSession session = new(full, this, open, writerMode);
            _databaseSessions.Add(session);
            return session;
        }
    }

    internal ProfileStorageKind StorageKind() => _storageKind ??= ProfileStorageClass.Classify(ProfileDirectory);

    internal IDisposable PinDatabase()
    {
        IDisposable pin = DatabaseGate.Pin();
        if (IsHeld) return pin;
        pin.Dispose();
        throw new ObjectDisposedException(nameof(ProfileLease));
    }

    // Lock order: lease monitor -> database admission -> individual session. No DB pin may acquire the lease monitor.
    // Hold this scope until after the last maintenance connection closes. Copy/switch require single files;
    // startup only requires SQLite to confirm recovery (an unused SHM index may remain in DELETE mode).
    internal IDisposable DrainDatabaseSessions(bool forCopy = true)
    {
        if (!Monitor.IsEntered(_sync)) throw new InvalidOperationException("Database maintenance requires the lease monitor.");
        ObjectDisposedException.ThrowIf(!IsHeld, this);
        IDisposable drain = DatabaseGate.Drain();
        try
        {
            foreach (ProfileSqliteSession session in DatabaseSessions()) session.Quiesce(strict: true);
            if (forCopy) ProfileSqliteMaintenance.PrepareProfileCopy(ProfileDirectory, recover: true);
            else ProfileSqliteMaintenance.RecoverAfterCrashIfNeeded(ProfileDirectory);
            return drain;
        }
        catch
        {
            drain.Dispose();
            throw;
        }
    }

    private void StopKeepingDatabaseConnections()
    {
        lock (_sync)
        {
            if (!IsHeld) return;
            using IDisposable drain = DatabaseGate.Drain();
            foreach (ProfileSqliteSession session in DatabaseSessions()) session.Quiesce(strict: false);
        }
    }

    private ProfileSqliteSession[] DatabaseSessions()
    {
        lock (_databaseSessions) return _databaseSessions.ToArray();
    }

    /// <summary>
    /// Best-effort release of idle SQLite page-cache memory (and opt-in reader mmap windows) across open sessions
    /// of this lease. Non-blocking per session gate; safe to invoke from background memory trimmers.
    /// </summary>
    internal void TryTrimDatabaseMemory()
    {
        if (!IsHeld) return;
        foreach (ProfileSqliteSession session in DatabaseSessions()) session.TryShrinkMemory();
    }

    /// <summary>
    /// Explicitly creates and locks the profile; independent profiles can coexist.
    /// For pre-existing profiles, an active legacy owner prevents adoption before
    /// existing user data is changed. A failed or interrupted adoption can retry.
    /// </summary>
    public static ProfileLease Acquire(string profileDirectory)
    {
        string directory = NormalizeDirectory(profileDirectory);
        Directory.CreateDirectory(directory);
        ProfileDirectoryIdentity? identity = ProfileDirectoryIdentity.TryCapture(directory);
        ThrowIfDiscarding(directory);
        string lockPath = Path.Combine(directory, LockName);

        FileStream stream;
        bool createdLock;
        try
        {
            try
            {
                stream = AcquireLock(lockPath, FileMode.CreateNew, FileAccess.ReadWrite);
                createdLock = true;
            }
            catch (IOException) when (File.Exists(lockPath))
            {
                // CreateNew is the atomic provenance decision, never a prior existence sample.
                stream = AcquireLock(lockPath, FileMode.Open, FileAccess.ReadWrite);
                createdLock = false;
            }
        }
        catch (IOException ex)
        {
            // Preserve the IOException contract while letting the startup UI distinguish
            // a held lease from other I/O failures. Unix FileStream reports EWOULDBLOCK
            // as the raw errno, which is also passed through by our explicit flock below.
            IOException failure = new($"The profile '{directory}' could not be locked. Another MeowChan instance may already be using it.", ex);
            if (OperatingSystem.IsWindows() ? ex.HResult == WindowsSharingViolation : IsUnixLockConflict(ex.HResult))
                failure.Data[LockConflictKey] = true;
            throw failure;
        }

        try
        {
            identity?.EnsureMatches(directory);
            ThrowIfDiscarding(directory);
            bool wasEmpty = !Directory.EnumerateFileSystemEntries(directory)
                .Any(entry => !createdLock || Path.GetFileName(entry) != LockName);
            if (!HasProtocolMarker(directory))
            {
                if (HasLegacyData(directory))
                {
                    try
                    {
                        using FileStream legacy = AcquireLock(
                            Path.Combine(directory, LegacyLockName),
                            FileMode.OpenOrCreate, FileAccess.ReadWrite);
                        PublishProtocolMarker(directory);
                    }
                    catch (IOException ex)
                    {
                        throw new IOException(
                            $"The profile '{directory}' could not be adopted. An older app may still be using it, or the migration marker could not be written.", ex);
                    }
                }
                else
                {
                    PublishProtocolMarker(directory);
                }
            }

            return new ProfileLease(directory, stream, wasEmpty, identity);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static FileStream AcquireDiscardLock(string directory) =>
        AcquireLock(Path.Combine(directory, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite);

    internal static FileStream AcquireDiscardMarker(string marker) =>
        AcquireLock(marker, FileMode.Open, FileAccess.Read, FileShare.Delete);

    // The upgrade source is not adopted. Lock only inodes already used by the
    // old app; missing lock files must not be created in the source.
    internal static FileStream? LockUpgradeSource(string directory, bool legacy = false)
    {
        if (legacy && RegularProfileFile.ReadBoundedText(Path.Combine(directory, MarkerName), MarkerValue.Length, countDiskRead: true) is { } marker)
        {
            if (marker != MarkerValue) throw new InvalidDataException("The MeowChan profile protocol marker is invalid.");
            return null;
        }
        string path = Path.Combine(directory, legacy ? LegacyLockName : LockName);
        try
        {
            ProfileSnapshot.CheckProfileEntry(path);
            return OperatingSystem.IsWindows()
                ? AcquireLock(path, FileMode.Open, FileAccess.Read)
                : TakeUnixLock(RegularProfileFile.OpenRead(path, lockSharedOnUnix: false));
        }
        catch (FileNotFoundException) { return null; }
        catch (IOException error)
        {
            IOException failure = new($"The profile '{directory}' could not be locked for upgrade.", error);
            if (OperatingSystem.IsWindows() ? error.HResult == WindowsSharingViolation : IsUnixLockConflict(error.HResult))
                failure.Data[LockConflictKey] = true;
            throw failure;
        }
    }

    internal static bool IsLockConflict(IOException error) => error.Data[LockConflictKey] is true;

    internal static void ThrowIfDiscarding(string directory)
    {
        try { File.GetAttributes(Path.Combine(directory, DiscardMarkerName)); }
        catch (FileNotFoundException) { return; }
        throw new IOException("The profile is being discarded.");
    }

    /// <summary>
    /// Whether an owner (another window of this app, or this one) holds the lease of <paramref name="profileDirectory"/>
    /// right now. A probe only: it never creates the folder, the lock file or the marker, and a folder without a lock file
    /// is not in use. An unreadable lock counts as in use, so a caller never starts a second owner on a guess.
    /// </summary>
    internal static bool IsInUse(string profileDirectory)
    {
        string lockPath = Path.Combine(NormalizeDirectory(profileDirectory), LockName);
        try
        {
            using FileStream probe = AcquireLock(lockPath, FileMode.Open, FileAccess.Read);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static bool HasProtocolMarker(string directory)
    {
        try
        {
            string value = File.ReadAllText(Path.Combine(directory, MarkerName), Encoding.ASCII);
            if (value != MarkerValue)
                throw new InvalidDataException("The MeowChan profile protocol marker is invalid.");
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static bool HasLegacyData(string directory)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(entry);
            if (name != LockName && name != MarkerName &&
                !name.StartsWith(MarkerName + ".pending-", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static void PublishProtocolMarker(string directory)
    {
        string pending = Path.Combine(directory, MarkerName + ".pending-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (FileStream file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.ASCII.GetBytes(MarkerValue);
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }

            File.Move(pending, Path.Combine(directory, MarkerName));
        }
        finally
        {
            try
            {
                File.Delete(pending);
            }
            catch (FileNotFoundException)
            {
                // The pending file was already removed; the published marker stays intact.
            }
        }
    }

    private static FileStream AcquireLock(string path, FileMode mode, FileAccess access, FileShare windowsShare = FileShare.None)
    {
        // On Unix, .NET backs FileShare.None with flock(LOCK_EX | LOCK_NB), which
        // does not block either; a conflict would surface only as a generic
        // IOException. Open the durable inode with sharing enabled instead (for
        // which .NET takes an implicit flock(LOCK_SH | LOCK_NB) where the file
        // system supports it) and then request LOCK_EX | LOCK_NB explicitly, so a
        // conflict is told apart from other failures by its errno. flock(2)
        // converts the shared lock non-atomically, but exclusivity still holds:
        // the conversion fails while any other descriptor holds a lock, and no
        // other process can convert or acquire one while ours is exclusive.
        if (OperatingSystem.IsWindows())
            return new FileStream(path, mode, access, windowsShare);

        return TakeUnixLock(new FileStream(path, mode, access, FileShare.ReadWrite));
    }

    private static FileStream TakeUnixLock(FileStream stream)
    {
        try
        {
            if (UnixFlock(stream.SafeFileHandle.DangerousGetHandle(), LockExclusive | LockNonBlocking) == 0)
                return stream;

            int error = Marshal.GetLastPInvokeError();
            if (IsUnixLockConflict(error))
                throw new IOException("The profile lock is already held.", error);
            throw new IOException($"The profile lock could not be acquired (errno {error}).");
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static bool IsUnixLockConflict(int error) =>
        error == (OperatingSystem.IsMacOS() ? 35 : 11);

    private const int LockExclusive = 2;
    private const int LockNonBlocking = 4;

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int UnixFlock(IntPtr fileDescriptor, int operation);

    // Single coordinator per lease lifetime; a claim supplies no writer authority.
    // Keep failed claims owned so another Registry cannot resume partial startup.
    internal void ClaimStartupOwner(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        RunExclusive(() =>
        {
            if (_admission.Phase != ProfileAdmissionPhase.Starting)
                throw new InvalidOperationException("The profile is not starting.");
            if (_startupOwner != null && !ReferenceEquals(_startupOwner, owner))
                throw new InvalidOperationException("A different session owns profile startup.");
            _startupOwner = owner;
            return true;
        });
    }

    internal void EnsureMatches(string profileDirectory)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(ProfileDirectory, NormalizeDirectory(profileDirectory), comparison))
            throw new ArgumentException("The profile lease belongs to a different directory.", nameof(profileDirectory));

        RunExclusive(() => true);
    }

    // Stricter admission for the private journal. Ordinary store compatibility is
    // unchanged; this fence is in-process, not a persistent profile incarnation.
    internal void EnsureDirectoryIdentity() => RunExclusive(() =>
    {
        if (_directoryIdentity is null)
            throw new InvalidDataException("The leased profile directory identity is unavailable.");
        _directoryIdentity.EnsureMatches(ProfileDirectory);
        return true;
    });

    internal void EnsureDirectoryIdentity(SafeFileHandle directory) => RunExclusive(() =>
    {
        if (_directoryIdentity is null)
            throw new InvalidDataException("The leased profile directory identity is unavailable.");
        _directoryIdentity.EnsureMatches(directory);
        return true;
    });

    // Pin before waiting on the lease monitor, and release only after I/O returns.
    // The token authorizes the role; RunExclusive still verifies the live OS lease.
    internal T RunStoreWrite<T>(ProfileAdmissionToken admission, Func<T> operation) =>
        _admission.RunWithToken(admission, () => RunExclusive(operation),
            ProfileAdmissionKind.Startup, ProfileAdmissionKind.Ordinary);

    internal T RunPrivateStoreCommit<T>(ProfileAdmissionToken admission, Func<T> operation) =>
        _admission.RunWithToken(admission, () => RunExclusive(operation),
            ProfileAdmissionKind.Startup, ProfileAdmissionKind.Exclusive);

    /// <summary>
    /// Whether the OS lease is still held, read without the lease monitor. For a store with its own file and its own lock
    /// whose reads must not queue behind every other store's writes (the folder source catalog); writes still use
    /// <see cref="RunStoreWrite{T}"/>.
    /// </summary>
    internal bool IsHeld => System.Threading.Volatile.Read(ref _lockStream) != null;

    internal T RunExclusive<T>(Func<T> operation)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_lockStream == null, this);
            return operation();
        }
    }

    internal bool TryRunExclusive<T>(Func<T> operation, out T result)
    {
        result = default!;
        if (!Monitor.TryEnter(_sync)) return false;
        try
        {
            ObjectDisposedException.ThrowIf(_lockStream == null, this);
            result = operation();
            return true;
        }
        finally { Monitor.Exit(_sync); }
    }

    internal static string NormalizeDirectory(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileDirectory));
    }

    internal event Action? Closing;

    public void Dispose()
    {
        // Seal new cooperative entries before releasing the OS lock. Existing
        // accepted entries are drained by their owners; Dispose stays synchronous
        // and never waits while holding the lease monitor.
        _admission.Close();

        lock (_sync)
        {
            if (_lockStream == null) return;
            try { Closing?.Invoke(); }
            finally
            {
                Closing = null;
                using IDisposable drain = DatabaseGate.Drain();
                try
                {
                    foreach (ProfileSqliteSession session in DatabaseSessions()) session.Quiesce(strict: false);
                }
                finally
                {
                    // Invalidate queued passive readers before allowing another owner to reuse this path.
                    DatabaseGate.InvalidateReaders();
                    lock (_databaseSessions)
                    {
                        _lockStream.Dispose();
                        Volatile.Write(ref _lockStream, null);
                    }
                }
            }
        }

        // Keep the lock file: deleting it can let another process lock a different inode.
    }
}
