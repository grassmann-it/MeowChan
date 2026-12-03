using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    // The verified parent is the lookup root, even if its old path now names another directory.
    internal static FileStream OpenReadRelative(SafeFileHandle directory, string name, bool allowRecall = true,
        bool forRename = false, bool pinName = false)
    {
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new InvalidDataException("A single regular filename was expected.");
        SafeFileHandle? file = null;
        FileStream stream;
        try
        {
            bool windows = OperatingSystem.IsWindows();
            bool localDarwin = !allowRecall && OperatingSystem.IsMacOS();
            if (localDarwin && !Storage.LegacyMediaPosixFile.IsMaterializedDarwinFile(directory, name, distinguishMissing: true))
                throw new IOException("The local file is unavailable.");
            file = windows ? OpenWindowsRelative(directory, name, allowRecall, forRename, pinName) : OpenUnixRelative(directory, name);
            bool regular = windows
                ? WindowsGetFileType(file) == 1 && WindowsGetAttributeTag(file, 9 /* FileAttributeTagInfo */,
                    out WindowsAttributeTag tag, (uint)Marshal.SizeOf<WindowsAttributeTag>()) && IsWindowsRegularFile(tag.Attributes)
                    && (allowRecall || !FolderSources.FolderSourceEntries.NeedsRecall(tag.Attributes))
                : IsUnixRegularHandle(file);
            if (!regular) throw new InvalidDataException("The saved file is not a regular file.");
            if (localDarwin && !Storage.LegacyMediaPosixFile.IsMaterializedDarwinFile(file, null))
                throw new IOException("The local file is unavailable.");
            stream = new FileStream(file, FileAccess.Read, 81920, isAsync: false);
            file = null; // The constructed stream now owns the validated handle.
        }
        finally
        {
            file?.Dispose();
        }
        return stream;
    }

    private static SafeFileHandle OpenUnixRelative(SafeFileHandle directory, string name)
    {
        // Linux ARM64 inherits ARM's O_NOFOLLOW bit, not the asm-generic bit used by x64.
        int flags = OperatingSystem.IsMacOS()
            ? 0x0004 | 0x0100 | 0x1000000 // O_NONBLOCK | O_NOFOLLOW | O_CLOEXEC (Darwin)
            : 0x0800 | (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000) | 0x80000; // Linux
        int descriptor = UnixOpenAt(directory, name, flags, 0);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        int error = Marshal.GetLastPInvokeError();
        if (error == ErrorNoSuchFile) throw new FileNotFoundException("The saved file is missing.");
        if (error is ErrorPermissionDenied or ErrorAccessDenied) throw new UnauthorizedAccessException("The saved file could not be read.");
        throw new IOException("The saved file could not be opened.");
    }

    private static SafeFileHandle OpenWindowsRelative(SafeFileHandle directory, string name, bool allowRecall,
        bool forRename, bool pinName)
    {
        IntPtr text = Marshal.StringToHGlobalUni(name);
        IntPtr nameBuffer = IntPtr.Zero;
        bool retained = false;
        try
        {
            ushort length = checked((ushort)(name.Length * sizeof(char)));
            nameBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            Marshal.StructureToPtr(new UnicodeString { Length = length, MaximumLength = length, Buffer = text }, nameBuffer, false);
            directory.DangerousAddRef(ref retained);
            ObjectAttributes attributes = new()
            {
                Length = Marshal.SizeOf<ObjectAttributes>(), RootDirectory = directory.DangerousGetHandle(),
                ObjectName = nameBuffer, Attributes = 0x40 /* OBJ_CASE_INSENSITIVE */,
            };
            uint access = 0x100081 /* SYNCHRONIZE | FILE_READ_ATTRIBUTES | FILE_READ_DATA */ | (forRename ? 0x10000u /* DELETE */ : 0u);
            uint share = forRename || pinName ? 1u /* SHARE_READ */ : 5u /* SHARE_READ | SHARE_DELETE */;
            int status = NtOpenFile(out SafeFileHandle file, access, ref attributes, out _, share,
                0x200060 /* FILE_OPEN_REPARSE_POINT | FILE_NON_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT */
                    | (allowRecall ? 0u : 0x00400000u /* FILE_OPEN_NO_RECALL */));
            if (status >= 0 && !file.IsInvalid) return file;
            file.Dispose();
            throw WindowsOpenError(unchecked((int)RtlNtStatusToDosError(status)));
        }
        finally
        {
            if (retained) directory.DangerousRelease();
            Marshal.FreeHGlobal(nameBuffer);
            Marshal.FreeHGlobal(text);
        }
    }

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int UnixOpenAt(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, int mode);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtOpenFile(out SafeFileHandle file, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, uint share, uint options);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        internal ushort Length, MaximumLength;
        internal IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        internal int Length;
        internal IntPtr RootDirectory, ObjectName;
        internal uint Attributes;
        internal IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        internal IntPtr Status, Information;
    }
}
