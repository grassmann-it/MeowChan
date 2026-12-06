using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Favorites;

/// <summary>Local write-ahead markers for temporary files written to a foreign volume.</summary>
internal static class FavoriteExportPendingJournal
{
    internal const string Prefix = ".favorite-export-journal-";
    private const int MaximumMarkerBytes = 256 * 1024;
    private static readonly object Sync = new();
    // Use the GUID-bearing leaf so spelling aliases of the profile cannot bypass this check.
    private static readonly HashSet<string> Active = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Marker(string Path, string DirectoryIdentity, string? VolumeIdentity = null);

    internal static bool IsLocalResidue(string name)
    {
        if (name.StartsWith("." + Prefix, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            name = name[1..^4];
        return IsMarkerName(name);
    }

    private static bool IsMarkerName(string name) =>
        name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
        && FavoriteOriginalExporter.IsProfileStagingFile(name[Prefix.Length..]);

    // Called with exclusive startup admission, before any export can start. Do not
    // sweep the profile staging names from Recover(), which also runs during exports.
    internal static void RecoverAtStartup(string profile)
    {
        Recover(profile);
        try
        {
            ProfileSnapshot.CheckProfileEntry(profile);
            foreach (string path in Directory.EnumerateFiles(profile, FavoriteOriginalExporter.PendingFilePrefix + "*"))
            {
                if (!FavoriteOriginalExporter.IsProfileStagingFile(Path.GetFileName(path))) continue;
                try
                {
                    if (RegularProfileFile.TryGetEntryAttributes(path, out FileAttributes attributes)
                        && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                        File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    internal static void Recover(string profile)
    {
        lock (Sync)
        {
            try
            {
                foreach (string marker in Directory.EnumerateFiles(profile, Prefix + "*"))
                {
                    string name = Path.GetFileName(marker);
                    if (Active.Contains(name) || !IsMarkerName(name)) continue;
                    TryRecover(marker);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void TryRecover(string marker, bool deleteTarget = true)
    {
        try
        {
            Marker? recorded;
            using (FileStream stream = RegularProfileFile.OpenRead(marker))
            {
                try
                {
                    if (stream.Length > MaximumMarkerBytes) return;
                    recorded = JsonSerializer.Deserialize<Marker>(stream);
                }
                finally
                {
                    long read = stream.Position;
                    if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
                }
            }
            if (recorded is not { Path: { } target, DirectoryIdentity: { } directoryIdentity }
                || !Path.IsPathFullyQualified(target)
                || Path.GetFullPath(target) != target
                || Path.GetFileName(target) != Path.GetFileName(marker)[Prefix.Length..]
                || Path.GetDirectoryName(target) is not { } directory)
                return;

            // Never follow a redirected ancestor. If the drive is absent, keep the marker
            // so that a later start/export can retry at the recorded mount path.
            ProfileSnapshot.CheckProfileEntry(target);
            string? currentVolume = DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true);
            if (currentVolume != null && recorded.VolumeIdentity != null && currentVolume != recorded.VolumeIdentity)
                return;
            if (!ProfileDirectoryIdentity.Capture(directory).MatchesRelocationToken(directoryIdentity,
                confirmedVolume: currentVolume != null && currentVolume == recorded.VolumeIdentity))
                return;
            if (deleteTarget && RegularProfileFile.TryGetEntryAttributes(target, out FileAttributes attributes))
            {
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return;
                File.Delete(target);
            }
            File.Delete(marker);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException) { }
    }

    internal sealed class Entry : IDisposable
    {
        private readonly string _marker;
        private readonly string _target;
        private bool _created;

        internal Entry(string profile, string target, CancellationToken token)
        {
            _target = Path.GetFullPath(target);
            _marker = Path.Combine(profile, Prefix + Path.GetFileName(_target));
            string directory = Path.GetDirectoryName(_target)!;
            var identity = ProfileDirectoryIdentity.Capture(directory);
            string? volume = DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true);
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new Marker(_target, identity.RelocationToken, volume));
            if (data.Length > MaximumMarkerBytes) throw new IOException();
            lock (Sync)
            {
                // Commit the marker before opening the destination file, not just before flushing it.
                AtomicJsonFile.ReplaceUnderLease(_marker, data, checkAuthority: null, cancellationToken: token,
                    flushDirectory: true);
                Active.Add(Path.GetFileName(_marker));
            }
        }

        internal FileStream OpenWrite()
        {
            FileStream stream = new(_target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            _created = true;
            try
            {
                if (OperatingSystem.IsWindows()) File.SetAttributes(stream.SafeFileHandle, FileAttributes.Hidden);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            lock (Sync)
            {
                Active.Remove(Path.GetFileName(_marker));
                TryRecover(_marker, deleteTarget: _created);
            }
        }
    }
}
