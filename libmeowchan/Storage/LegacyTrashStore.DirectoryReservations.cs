using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Storage;

internal sealed class LegacyTrashDirectoryReservedException(string directory, bool isLegacyReservation)
    : IOException(isLegacyReservation
        ? "This archive media directory contains a path reserved by the recycle bin. Keep the archive and restore or resolve the file in the recycle bin first."
        : "Another archive file operation is using this directory.")
{
    internal string Directory { get; } = directory;
    internal bool IsLegacyReservation { get; } = isLegacyReservation;
}

internal sealed class LegacyTrashDirectoryReservations
{
    private readonly HashSet<string> _paths = new(LegacyTrashStore.DirectoryComparer);
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
    private readonly List<LegacyTrashLocation> _purged = new();

    internal void Add(LegacyTrashEntry entry)
    {
        var location = entry.Snapshot.Original;
        if (entry.Phase == LegacyTrashPhase.Purged) _purged.Add(location);
        else
        {
            _paths.Add(ProfileLease.NormalizeDirectory(location.AbsoluteDirectory));
            _tokens.Add(location.DirectoryIdentity);
        }
    }

    internal bool ContainsActive(string directory) => _paths.Count != 0
        && (_paths.Contains(ProfileLease.NormalizeDirectory(directory))
            || LegacyTrashStore.PhysicalDirectoryToken(directory) is { } token && _tokens.Contains(token));

    internal IReadOnlySet<string> PurgedNames(string directory)
    {
        var names = new HashSet<string>(LegacyTrashStore.DirectoryComparer);
        if (_purged.Count == 0) return names;
        string path = ProfileLease.NormalizeDirectory(directory);
        string? token = LegacyTrashStore.PhysicalDirectoryToken(directory);
        foreach (var original in _purged)
            if (LegacyTrashStore.DirectoryComparer.Equals(original.AbsoluteDirectory, path) || original.DirectoryIdentity == token)
                names.Add(original.Name);
        return names;
    }

    internal bool Contains(string directory) => ContainsActive(directory) || PurgedNames(directory).Count != 0;
}

internal sealed partial class LegacyTrashStore
{
    internal static StringComparer DirectoryComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConditionalWeakTable<ProfileLease, List<DirectoryUse>> Uses = new();

    internal static LegacyTrashDirectoryReservations ReadDirectoryReservations(string profileDirectory)
    {
        var result = new LegacyTrashDirectoryReservations();
        foreach (LegacyTrashEntry entry in ReadDirectoryReservationEntries(profileDirectory)) result.Add(entry);
        return result;
    }

    internal static IEnumerable<LegacyTrashEntry> ReadDirectoryReservationEntries(string profileDirectory)
    {
        using SqliteConnection? db = OpenReservations(profileDirectory);
        if (db == null) yield break;
        using var command = db.CreateCommand();
        // A copy of the profile cannot act on another owner's parked object, but must protect its name.
        command.CommandText = "SELECT id,original_path,phase,entry_json FROM legacy_trash";
        using var rows = command.ExecuteReader();
        while (rows.Read()) yield return ReadEntry(rows);
    }

    internal static bool HasDirectoryReservation(string profileDirectory, string directory) =>
        ReadDirectoryReservations(profileDirectory).Contains(directory);

    internal static string? PhysicalDirectoryToken(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0) return null;
            string physical = ProfileDirectoryIdentity.ResolvePhysicalDirectory(directory).Path;
            return OperatingSystem.IsWindows() ? LegacyMediaWindowsFile.CaptureDirectoryToken(physical)
                : LegacyMediaPosixFile.CaptureDirectoryToken(physical);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // Live operations compare directory handles within this process. This also works for
    // ordinary archive stores on volumes which do not support durable trash identities.
    private static string? LiveDirectoryToken(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0) return null;
            using var handle = ProfileDirectoryIdentity.OpenDirectory(directory);
            return ProfileDirectoryIdentity.Capture(handle).RelocationToken;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    internal static bool SameDirectory(string left, string right) =>
        DirectoryComparer.Equals(ProfileLease.NormalizeDirectory(left), ProfileLease.NormalizeDirectory(right))
        || LiveDirectoryToken(left) is { } token && token == LiveDirectoryToken(right);

    // Registration and Park's final check use the same OS-lease monitor as journal insertion.
    // The returned token spans the asynchronous mutations without retaining the monitor.
    internal static IDisposable ReserveDirectories(ProfileLease lease, IReadOnlyCollection<string> directories, bool retainPurgedNames = false) =>
        lease.RunExclusive(() =>
        {
            var existing = ReadDirectoryReservations(lease.ProfileDirectory);
            var held = Uses.GetOrCreateValue(lease);
            var pending = new DirectoryUse(held);
            lock (held)
            {
                foreach (string directory in directories.Distinct(DirectoryComparer))
                {
                    if (retainPurgedNames ? existing.ContainsActive(directory) : existing.Contains(directory))
                        throw new LegacyTrashDirectoryReservedException(directory, true);
                    if (held.Any(scope => scope.Contains(directory))) throw new LegacyTrashDirectoryReservedException(directory, false);
                    pending.Add(directory);
                }
                held.Add(pending);
            }
            return pending;
        });

    // Called while Park holds the profile writer monitor, before publishing any intent.
    internal static void RequireDirectoryAvailable(ProfileLease lease, string directory)
    {
        if (!Uses.TryGetValue(lease, out var held)) return;
        lock (held)
            if (held.Any(scope => scope.Contains(directory))) throw new LegacyTrashDirectoryReservedException(directory, false);
    }

    private sealed class DirectoryUse(List<DirectoryUse> held) : IDisposable
    {
        private readonly HashSet<string> _paths = new(DirectoryComparer);
        private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
        internal void Add(string directory)
        {
            _paths.Add(ProfileLease.NormalizeDirectory(directory));
            if (LiveDirectoryToken(directory) is { } token) _tokens.Add(token);
        }
        internal bool Contains(string directory) => _paths.Contains(ProfileLease.NormalizeDirectory(directory))
            || LiveDirectoryToken(directory) is { } token && _tokens.Contains(token);
        public void Dispose() { lock (held) held.Remove(this); }
    }
}
