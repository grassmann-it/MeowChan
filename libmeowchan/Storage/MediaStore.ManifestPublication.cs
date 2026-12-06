using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    internal event Action? ManifestPublished;
    // While the writer claims the current generation, passive readers can still open it
    // under this name. A crash before publishing the replacement has the same read path.
    private const string ClaimedManifest = ".meowchan-manifest-publishing.json";

    private sealed class ManifestChangedException() : IOException("The media manifest changed during publication.");

    private static void MoveManifestWithoutReplacement(string from, string to)
    {
        if (OperatingSystem.IsWindows()) File.Move(from, to);
        else
        {
            using var directory = ProfileDirectoryIdentity.OpenDirectory(Path.GetDirectoryName(to)!);
            int error = PosixExclusiveRename.Move(directory, Path.GetFileName(from), directory, Path.GetFileName(to));
            if (error != 0) throw new IOException($"Could not reserve the manifest generation (errno {error}).");
        }
    }

    private static void RecoverClaimedManifest(string directory)
    {
        string claimed = Path.Combine(directory, ClaimedManifest);
        try { using var file = RegularProfileFile.OpenRead(claimed); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        RestoreClaim(claimed, Path.Combine(directory, ManifestFileName));
    }

    private static void RestoreClaim(string claimed, string primary)
    {
        try { MoveManifestWithoutReplacement(claimed, primary); }
        catch (IOException) when (File.Exists(primary))
        {
            // A non-cooperating publisher filled the name, or the process stopped
            // after the new publication. Preserve both generations.
            MoveManifestWithoutReplacement(claimed, primary + ".recovered-" + Guid.NewGuid().ToString("N"));
        }
    }

    private void PublishManifest(string temporary, string primary, ManifestRead expected)
    {
        string claimed = Path.Combine(Path.GetDirectoryName(primary)!, ClaimedManifest);
        bool hasClaim = false;
        try
        {
            if (!expected.Missing)
            {
                if (expected.Identity is { } identity && RegularProfileFile.TryGetIdentity(primary) != identity)
                    throw new ManifestChangedException();
                try { MoveManifestWithoutReplacement(primary, claimed); }
                catch (IOException) when (!File.Exists(primary)) { throw new ManifestChangedException(); }
                hasClaim = true;
                using (var previous = RegularProfileFile.OpenRead(claimed))
                {
                    if (expected.Generation == null || previous.Length > MaximumManifestBytes
                        || !Convert.ToHexStringLower(HashClaimedManifest(previous)).Equals(expected.Generation, StringComparison.Ordinal))
                        throw new ManifestChangedException();
                }
            }

            try { _moveFile(temporary, primary, false); }
            catch (IOException) when (File.Exists(primary)) { throw new ManifestChangedException(); }
            ManifestPublished?.Invoke();
            if (hasClaim)
            {
                if (expected.Corrupt) MoveManifestWithoutReplacement(claimed, primary + ".corrupt-" + Guid.NewGuid().ToString("N"));
                else if (expected.Indented)
                    MoveManifestWithoutReplacement(claimed, primary + ".pre-compact-" + Guid.NewGuid().ToString("N"));
                else DeleteClaimedManifest(claimed);
                hasClaim = false;
            }
        }
        finally
        {
            if (hasClaim) RestoreClaim(claimed, primary);
        }
    }

    private static byte[] HashClaimedManifest(FileStream stream)
    {
        long start = stream.Position;
        try { return SHA256.HashData(stream); }
        finally
        {
            long read = stream.Position - start;
            if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
        }
    }

    private static void DeleteClaimedManifest(string path)
    {
        if (OperatingSystem.IsWindows() && TryPosixDeleteClaimedManifest(path))
            return;
        File.Delete(path);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryPosixDeleteClaimedManifest(string path)
    {
        const uint deleteWithAttributes = 0x00010080; // DELETE | FILE_READ_ATTRIBUTES
        const uint shareAll = 7; // FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const int fileDispositionInfoEx = 21;
        const uint posixDelete = 0x1 | 0x2; // FILE_DISPOSITION_DELETE | FILE_DISPOSITION_POSIX_SEMANTICS
        using SafeFileHandle handle = RegularProfileFile.WindowsCreateFile(
            RegularProfileFile.WindowsReadPath(path), deleteWithAttributes, shareAll,
            IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            return error is 2 /* ERROR_FILE_NOT_FOUND */ or 3 /* ERROR_PATH_NOT_FOUND */;
        }
        uint flags = posixDelete;
        return SetManifestDispositionEx(handle, fileDispositionInfoEx, ref flags, sizeof(uint));
    }

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetManifestDispositionEx(SafeFileHandle file, int informationClass, ref uint flags, uint size);
}
