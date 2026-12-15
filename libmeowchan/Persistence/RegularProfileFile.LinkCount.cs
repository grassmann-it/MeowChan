using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    // Use the already opened file so an external name cannot provide link-count evidence.
    internal static bool HasSingleLink(SafeFileHandle file)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsGetStandardInfo(file, 1, out WindowsFileStandardInfo info,
                    (uint)Marshal.SizeOf<WindowsFileStandardInfo>()) && info.NumberOfLinks == 1;
            if (OperatingSystem.IsLinux())
            {
                const uint nlink = 0x4;
                return LinuxLinkStat(file, "", 0x1000 /* AT_EMPTY_PATH */, nlink, out LinuxLinkStatus status) == 0
                    && (status.Mask & nlink) != 0 && status.Links == 1;
            }
            if (OperatingSystem.IsMacOS())
            {
                if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                    return DarwinLinkStat(file, out DarwinLinkStatus armStatus) == 0 && armStatus.Links == 1;
                if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
                    return DarwinLinkStat64(file, out DarwinLinkStatus intelStatus) == 0 && intelStatus.Links == 1;
            }
            return false;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxLinkStatus
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
    }

    // 64-bit Darwin stat begins with dev_t (4), mode_t (2), and nlink_t (2).
    // Keep room for the rest of the struct without reading unrelated metadata.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinLinkStatus
    {
        [FieldOffset(6)] internal ushort Links;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int LinuxLinkStat(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxLinkStatus status);

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int DarwinLinkStat(SafeFileHandle file, out DarwinLinkStatus status);

    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int DarwinLinkStat64(SafeFileHandle file, out DarwinLinkStatus status);
}
