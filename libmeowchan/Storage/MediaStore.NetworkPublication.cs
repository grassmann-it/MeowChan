using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Downloader;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    internal Action<string>? BeforePartialDiscardForTests { get; set; }

    // A folder can be shared by multiple profiles and resources. Preserve the 32-hex
    // receipt format, with a random nonce and an owner checksum. Old random names
    // alone are not evidence that an unreceipted file belongs to this profile.
    private static string? DownloadPartOwner(DownloadItem item, string directory)
    {
        if (item.ContentProfileLease is not { IsHeld: true } lease || item.WorkResourceUrl == null
            || item.ExpectedTargetVolume == null || ProfileDirectoryIdentity.TryCapture(lease.ProfileDirectory) is not { } profile
            || ProfileDirectoryIdentity.TryCapture(directory) is not { } target) return null;
        return JsonSerializer.Serialize(new[] { profile.RelocationToken, target.RelocationToken,
            item.ExpectedTargetVolume, item.WorkResourceUrl, item.WorkGeneration?.ToString(System.Globalization.CultureInfo.InvariantCulture) });
    }

    private static string NewDownloadPartName(DownloadItem? item, string directory) =>
        item != null && DownloadPartOwner(item, directory) is { } owner
            ? DownloadPartName(owner, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)))
            : ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part";

    private static string DownloadPartName(string owner, string nonce)
    {
        byte[] hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(owner + nonce));
        return ".meowchan-media-" + nonce + Convert.ToHexStringLower(hash.AsSpan(0, 8)) + ".part";
    }

    internal void CleanupOrphanedParts(IEnumerable<DownloadItem> pending, IReadOnlyList<MediaWork> saved, DateTime cutoffUtc)
    {
        var retained = saved.Where(row => row.ResumeReceipt != null).Select(row => row.ResumeReceipt!.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in pending.GroupBy(item => (Directory: Path.GetDirectoryName(item.DestinationPath)!, item.ExpectedTargetVolume)))
        {
            string directory = group.Key.Directory;
            DownloadItem item = group.First();
            try
            {
                const string prefix = ".meowchan-media-";
                if (DownloadPartOwner(item, directory) is not { } owner || !MatchesTargetVolume(directory, item)) continue;
                ProfileSnapshot.CheckProfileEntry(directory);
                foreach (string path in Directory.EnumerateFiles(directory, prefix + "*.part"))
                {
                    string name = Path.GetFileName(path);
                    if (name.Length != prefix.Length + 32 + 5 || retained.Contains(name)
                        || name.AsSpan(prefix.Length, 16).IndexOfAnyExcept("0123456789abcdef") >= 0
                        || name != DownloadPartName(owner, name.Substring(prefix.Length, 16))
                        || RegularProfileFile.TryGetIdentity(path) is not { } identity
                        || File.GetLastWriteTimeUtc(path) >= cutoffUtc) continue;
                    item.ContentProfileLease!.EnsureDirectoryIdentity();
                    if (DownloadPartOwner(item, directory) != owner || !MatchesTargetVolume(directory, item)) break;
                    DeleteTemporaryGeneration(path, identity, BeforePartialDiscardForTests);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            { /* Cleanup must never prevent restoring the queue. */ }
        }
    }

    private static InvalidDataException ChangedDownload() => new("The verified download file changed before publication.");

    private static void DeleteTemporaryGeneration(string path, RegularProfileFileIdentity identity, Action<string>? beforeClaim = null)
    {
        if (identity.Inode == 0 && identity.InodeHigh == 0) return;
        try
        {
            string name = Path.GetFileName(path);
            using var parent = ProfileDirectoryIdentity.OpenDirectory(Path.GetDirectoryName(path)!);
            if (RegularProfileFile.TryGetIdentity(path) != identity) return;
            if (OperatingSystem.IsWindows()) beforeClaim?.Invoke(path);
            using FileStream held = RegularProfileFile.OpenReadRelative(parent, name, forDelete: OperatingSystem.IsWindows(),
                pinName: OperatingSystem.IsWindows());
            if (RegularProfileFile.TryGetIdentity(held) != identity) return;
            if (OperatingSystem.IsWindows())
            {
                LegacyMediaWindowsFile.DeleteVerifiedHandle(held.SafeFileHandle);
                return;
            }

            // POSIX unlinks a name. Claim it in a private directory first and return
            // any replacement without overwriting an entry that appeared in the meantime.
            string privateName = ".meowchan-discard-" + Guid.NewGuid().ToString("N");
            using var stage = LegacyMediaPosixFile.CreatePrivateChild(parent, privateName);
            try
            {
                beforeClaim?.Invoke(path);
                if (PosixExclusiveRename.Move(parent, name, stage, "entry") != 0) return;
                bool removed = false;
                try
                {
                    using var claimed = RegularProfileFile.OpenReadRelative(stage, "entry");
                    if (RegularProfileFile.TryGetIdentity(claimed) is { } current
                        && current == RegularProfileFile.TryGetIdentity(held)
                        && identity == (current with { ChangedSeconds = identity.ChangedSeconds, ChangedNanoseconds = identity.ChangedNanoseconds }))
                        removed = UnlinkTemporary(stage, "entry", 0) == 0;
                }
                finally
                {
                    if (!removed) PosixExclusiveRename.Move(stage, "entry", parent, name);
                }
            }
            finally
            {
                UnlinkTemporary(parent, privateName, OperatingSystem.IsMacOS() ? 0x80 : 0x200);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or EntryPointNotFoundException)
        { /* An unproven or unavailable part stays on disk. */ }
    }

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkTemporary(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
}
