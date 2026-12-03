using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static class PosixExclusiveRename
{
    // Both names are resolved relative to the supplied directory handles. Return the native errno on failure.
    internal static int Move(SafeFileHandle source, string sourceName, SafeFileHandle target, string targetName)
    {
        int result = OperatingSystem.IsMacOS()
            ? DarwinRename(source, sourceName, target, targetName, 0x4 /* RENAME_EXCL */)
            : LinuxRename(source, sourceName, target, targetName, 0x1 /* RENAME_NOREPLACE */);
        return result == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int LinuxRename(SafeFileHandle source, [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceName,
        SafeFileHandle target, [MarshalAs(UnmanagedType.LPUTF8Str)] string targetName, uint flags);

    [DllImport("libc", EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int DarwinRename(SafeFileHandle source, [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceName,
        SafeFileHandle target, [MarshalAs(UnmanagedType.LPUTF8Str)] string targetName, uint flags);
}
