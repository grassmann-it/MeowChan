using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using MeowChan.Persistence;

namespace MeowChan.Tags;

/// <summary>
/// P53-PERF-V8 / P-062: profile JSON stores (tags, persons) are opened as new instances for nearly every action, so
/// per-instance knowledge was lost and each action parsed the primary and, before a write, the backup in full again.
/// This shares two facts per document path across instances, both bound to the file identity (device, inode, size,
/// modification and change time; see <see cref="RegularProfileFile.TryGetIdentity(string)"/>):
/// <list type="bullet">
/// <item>a validated snapshot of a primary document, reused while the primary keeps its identity;</item>
/// <item>that a backup document was validated in full, so the next write does not parse it again.</item>
/// </list>
/// Primary and backup are tracked separately: a defective primary never marks the backup, and a valid backup never
/// makes a damaged primary readable. An identity captured before a read is re-checked after it; a parallel writer or
/// an external change in between only ever causes a fresh read. A missing file has no identity and is never cached.
/// </summary>
internal static class ValidatedProfileDocuments
{
    private sealed record Snapshot(RegularProfileFileIdentity Identity, object Value);

    private static readonly ConcurrentDictionary<string, Snapshot> Snapshots = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, RegularProfileFileIdentity> ValidatedBackups = new(StringComparer.Ordinal);

    /// <summary>Test seam: full parses this helper allowed callers to skip on the current thread.</summary>
    [ThreadStatic] internal static int ReusedOnThread;

    internal static RegularProfileFileIdentity? Capture(string path) => RegularProfileFile.TryGetIdentity(Path.GetFullPath(path));

    /// <summary>The snapshot validated for exactly the current identity of <paramref name="path"/>, if any.</summary>
    internal static bool TryGetSnapshot<T>(string path, RegularProfileFileIdentity? current, out T value) where T : class
    {
        string key = Path.GetFullPath(path);
        value = null!;
        if (!Snapshots.TryGetValue(key, out var known)) return false;
        if (current is { } identity && known.Identity == identity && known.Value is T typed)
        {
            ReusedOnThread++;
            value = typed;
            return true;
        }
        // Any observed difference retires the entry, so a later state can never alias an old one (ABA on reused inodes).
        Snapshots.TryRemove(new(key, known));
        return false;
    }

    /// <summary>True when a snapshot was validated for exactly <paramref name="current"/>; does not count as a reuse.</summary>
    internal static bool HasSnapshot(string path, RegularProfileFileIdentity? current) =>
        current is { } identity && Snapshots.TryGetValue(Path.GetFullPath(path), out var known) && known.Identity == identity;

    /// <summary>Publishes a snapshot parsed from the bytes read while the file had identity <paramref name="before"/>.</summary>
    internal static void RememberSnapshot<T>(string path, RegularProfileFileIdentity? before, T value) where T : class
    {
        string key = Path.GetFullPath(path);
        if (before is { } identity && Capture(key) == identity) Snapshots[key] = new(identity, value);
        else Snapshots.TryRemove(key, out _);
    }

    /// <summary>True when the backup at <paramref name="backupPath"/> was validated in full in its current state.</summary>
    internal static bool IsBackupValidated(string backupPath, out RegularProfileFileIdentity? current)
    {
        string key = Path.GetFullPath(backupPath);
        current = Capture(key);
        if (!ValidatedBackups.TryGetValue(key, out var known)) return false;
        if (current is { } identity && known == identity)
        {
            ReusedOnThread++;
            return true;
        }
        ValidatedBackups.TryRemove(new(key, known));
        return false;
    }

    /// <summary>Records a full validation of the backup read under identity <paramref name="before"/>.</summary>
    internal static void RememberBackupValidated(string backupPath, RegularProfileFileIdentity? before)
    {
        string key = Path.GetFullPath(backupPath);
        if (before is { } identity && Capture(key) == identity) ValidatedBackups[key] = identity;
        else ValidatedBackups.TryRemove(key, out _);
    }

    /// <summary>
    /// After a rotating write the backup holds the previous primary, which this writer has just parsed in full. The
    /// rename gives it a new change time, so the fresh identity is recorded, but only when the length still matches
    /// the bytes that were validated (another writer between rename and capture would otherwise be trusted).
    /// </summary>
    internal static void RememberRotatedBackup(string backupPath, long validatedLength)
    {
        string key = Path.GetFullPath(backupPath);
        if (validatedLength > 0 && Capture(key) is { } identity && identity.Size == validatedLength) ValidatedBackups[key] = identity;
        else ValidatedBackups.TryRemove(key, out _);
    }

    internal static void Forget(string path)
    {
        string key = Path.GetFullPath(path);
        Snapshots.TryRemove(key, out _);
        ValidatedBackups.TryRemove(key, out _);
        ValidatedBackups.TryRemove(key + ".bak", out _);
    }
}
