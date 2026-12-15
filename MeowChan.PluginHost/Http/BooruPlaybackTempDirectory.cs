using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.PluginHost.Http;

internal sealed class BooruPlaybackTempDirectory : IDisposable
{
    private const string Prefix = "meowchan-booru-";
    private const string Marker = "playback.owner";
    private const string MarkerVersion = "MeowChan Booru playback 1";
    private static readonly TimeSpan MinimumAge = TimeSpan.FromHours(1);

    private readonly string _root;
    private readonly string _name;
    private readonly FileStream _lease;
    private int _disposed;
    internal string MediaPath { get; }

    private BooruPlaybackTempDirectory(string root, string name, string mediaName, FileStream lease)
    {
        _root = root;
        _name = name;
        _lease = lease;
        MediaPath = Path.Combine(root, name, mediaName);
    }

    internal static BooruPlaybackTempDirectory Create(string extension, string? tempRoot = null)
    {
        string mediaName = "media" + extension;
        if (!IsMediaName(mediaName)) throw new ArgumentOutOfRangeException(nameof(extension));
        var (root, rootIdentity) = ProfileDirectoryIdentity.ResolvePhysicalDirectory(tempRoot ?? Path.GetTempPath());
        string name = Prefix + Guid.NewGuid().ToString("N");
        string directory = Path.Combine(root, name);
        using SafeFileHandle parent = rootIdentity.OpenMatchingDirectory(root);
        if (OperatingSystem.IsWindows()) WindowsProfileCopyAccess.Instance.CreateProtectedDirectory(directory);
        else
        {
            using SafeFileHandle child = LegacyMediaPosixFile.CreatePrivateChild(parent, name);
        }

        string markerPath = Path.Combine(directory, Marker);
        FileStream? lease = null;
        try
        {
#pragma warning disable CA2000 // The returned directory owns the lease; setup failure closes it below.
            lease = new(markerPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
#pragma warning restore CA2000
            if (!TryLock(lease)) throw new IOException("The Booru playback lease could not be locked.");
            byte[] metadata = Encoding.UTF8.GetBytes(FormattableString.Invariant($"{MarkerVersion}\n{name}\n{Environment.ProcessId}\n{mediaName}"));
            lease.Write(metadata);
            lease.Flush(flushToDisk: true);
            return new BooruPlaybackTempDirectory(root, name, mediaName, lease);
        }
        catch
        {
            bool markerCreated = lease is not null;
            lease?.Dispose();
            try
            {
                if (markerCreated) File.Delete(markerPath);
                Directory.Delete(directory);
            }
            catch (Exception error) when (IsFileFailure(error)) { }
            throw;
        }
    }

    internal static void CleanupOrphans() => CleanupOrphans(Path.GetTempPath(), DateTime.UtcNow);

    internal static void CleanupOrphans(string tempRoot, DateTime utcNow)
    {
        try
        {
            var (root, rootIdentity) = ProfileDirectoryIdentity.ResolvePhysicalDirectory(tempRoot);
            using SafeFileHandle parent = rootIdentity.OpenMatchingDirectory(root);
            foreach (string directory in Directory.EnumerateDirectories(root, Prefix + "*"))
            {
                string name = Path.GetFileName(directory);
                if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name.AsSpan(Prefix.Length), "N", out _)) continue;
                try { RemoveOwnedDirectory(parent, root, name, utcNow - MinimumAge); }
                catch (Exception error) when (IsFileFailure(error)) { }
            }
        }
        catch (Exception error) when (IsFileFailure(error)) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            // The PID still fences startup cleanup while we reopen the marker for deletion.
            _lease.Dispose();
            using SafeFileHandle parent = ProfileDirectoryIdentity.Capture(_root).OpenMatchingDirectory(_root);
            RemoveOwnedDirectory(parent, _root, _name, orphanCutoff: null);
        }
        catch (Exception error) when (IsFileFailure(error))
        {
            // Keep the marker if the payload is still open. A later startup can retry it.
            Trace.TraceWarning("Booru playback temporary directory cleanup failed ({0}).", error.GetType().Name);
        }
    }

    private static void RemoveOwnedDirectory(SafeFileHandle parent, string root, string name, DateTime? orphanCutoff)
    {
        string path = Path.Combine(root, name);
        using SafeFileHandle? directory = OpenOwnedDirectory(parent, path);
        if (directory is null) return;

        using (FileStream marker = RegularProfileFile.OpenReadRelative(directory, Marker, allowRecall: false, forDelete: true, bufferSize: 256))
        {
            if (!TryLock(marker) || !RegularProfileFile.HasSingleLink(marker.SafeFileHandle) || marker.Length is <= 0 or > 256
                || (orphanCutoff is { } cutoff && File.GetLastWriteTimeUtc(marker.SafeFileHandle) > cutoff)) return;
            byte[] metadata = new byte[(int)marker.Length];
            marker.ReadExactly(metadata);
            string[] fields = Encoding.UTF8.GetString(metadata).Split('\n');
            if (fields.Length != 4 || fields[0] != MarkerVersion || fields[1] != name
                || !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0) return;
            string mediaName = fields[3];
            if (!IsMediaName(mediaName) || (orphanCutoff is null ? pid != Environment.ProcessId : !HasExited(pid))) return;

            // The marker names the only payload. Keep directories with extra contents intact.
            bool onlyOwnedNames = OperatingSystem.IsWindows()
                ? ProfileDirectoryIdentity.Capture(directory).Matches(path) && Directory.EnumerateFileSystemEntries(path)
                    .Select(entry => Path.GetFileName(entry)).All(entry => entry == Marker || entry == mediaName)
                : LegacyMediaPosixFile.HasOnlyEntries(directory, Marker, mediaName);
            if (!onlyOwnedNames) return;

            try
            {
                using FileStream media = RegularProfileFile.OpenReadRelative(directory, mediaName, allowRecall: false, forDelete: true);
                RemoveFile(directory, mediaName, media);
            }
            catch (FileNotFoundException) { } // A crash can precede creation of the payload.

            RemoveFile(directory, Marker, marker);
        }

        if (OperatingSystem.IsWindows()) LegacyMediaWindowsFile.DeleteEmptyRelocationDirectory(directory);
        else if (ProfileDirectoryIdentity.Capture(directory).Matches(path))
            RemoveUnixEntry(parent, name, OperatingSystem.IsMacOS() ? 0x80 : 0x200 /* AT_REMOVEDIR */);
    }

    private static SafeFileHandle? OpenOwnedDirectory(SafeFileHandle parent, string path)
    {
        if (!OperatingSystem.IsWindows()) return LegacyMediaPosixFile.TryOpenPrivateChild(parent, Path.GetFileName(path));
        if (ProfileDirectoryIdentity.TryCapture(path) is not { } identity
            || !WindowsProfileCopyAccess.Instance.Inspect(path).ProtectedOwnerOnly) return null;
        return LegacyMediaWindowsFile.OpenRelocationDirectory(path, identity.RelocationToken, forDeletion: true);
    }

    private static void RemoveFile(SafeFileHandle directory, string name, FileStream file)
    {
        if (OperatingSystem.IsWindows()) LegacyMediaWindowsFile.DeleteVerifiedHandle(file.SafeFileHandle);
        else
        {
            if (!RegularProfileFile.HasSingleLink(file.SafeFileHandle)) throw new InvalidDataException("The playback entry has multiple links.");
            RemoveUnixEntry(directory, name, 0);
        }
    }

    private static bool HasExited(int pid)
    {
        if (pid == Environment.ProcessId) return false;
        try { using Process process = Process.GetProcessById(pid); return process.HasExited; }
        catch (ArgumentException) { return true; } // The PID is no longer present.
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool IsMediaName(string name) => name is "media.webm" or "media.mp4" or "media.gif";

    private static bool IsFileFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException;

    private static bool TryLock(FileStream file) => OperatingSystem.IsWindows() || Flock(file.SafeFileHandle, 2 | 4 /* LOCK_EX | LOCK_NB */) == 0;

    private static void RemoveUnixEntry(SafeFileHandle directory, string name, int flags)
    {
        if (UnlinkAt(directory, name, flags) != 0 && Marshal.GetLastPInvokeError() != 2 /* ENOENT */)
            throw new IOException("The playback entry could not be removed.");
    }

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle file, int operation);

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
}
