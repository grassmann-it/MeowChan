using System;
using System.IO;
using System.Runtime.InteropServices;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    internal Action<string>? BeforePartialDiscardForTests { get; set; }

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
