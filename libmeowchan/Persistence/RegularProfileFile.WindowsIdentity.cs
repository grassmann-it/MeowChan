using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

/// <summary>
/// Windows cache-validation identity from the opened object itself: volume serial number, 128-bit file id,
/// end of file, last-write and change time, matching the Unix device/inode/size/mtime/ctime identity. Change
/// time is not settable through the usual timestamp APIs, so a same-size rewrite that restores the
/// last-write time (backup restore tools) and a rename-over that NTFS tunneling gives the old creation time
/// are still detected, and a handle reports the current size of a file another process is still writing.
/// When the handle queries are unavailable (older file systems, access), the path-based fields are used.
/// </summary>
internal static partial class RegularProfileFile
{
    private const FileAttributes WindowsNonRegularAttributes =
        FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device;

    // FILE_READ_ATTRIBUTES can be granted even where reading data is denied. Creation
    // remains exclusive. If this optional access is refused, the caller uses its normal
    // CreateNew + FileAccess.Write without touching a name that this call did not create.
    [SupportedOSPlatform("windows")]
    internal static SafeFileHandle? TryCreateWindowsWriteWithIdentity(string path)
    {
        SafeFileHandle handle = WindowsCreateFile(WindowsReadPath(path), 0x40000080 /* GENERIC_WRITE | FILE_READ_ATTRIBUTES */,
            0 /* no sharing */, IntPtr.Zero, 1 /* CREATE_NEW */,
            0x48100000 /* OVERLAPPED | SEQUENTIAL_SCAN | SECURITY_SQOS_PRESENT (anonymous) */, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static RegularProfileFileIdentity? TryGetWindowsIdentity(string path)
    {
        if (TryGetWindowsHandleIdentity(path, out RegularProfileFileIdentity? identity)) return identity;
        FileInfo info = new(path);
        if (!info.Exists || !IsWindowsRegularFile(info.Attributes)) return null;
        return WindowsPathIdentity(info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
    }

    /// <summary>
    /// True when the opened object decided the result: its identity, or null for an object that is not a regular
    /// file. False when the handle or one of its queries is unavailable; the caller then uses the path fields.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool TryGetWindowsHandleIdentity(string path, out RegularProfileFileIdentity? identity)
    {
        identity = null;
        // Attribute access only, sharing everything: a probe must never block the store's own rename or a reader.
        using SafeFileHandle handle = WindowsCreateFile(WindowsReadPath(path), 0x80 /* FILE_READ_ATTRIBUTES */,
            7 /* FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
            0x02200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        if (WindowsGetFileType(handle) != 1 /* FILE_TYPE_DISK */) return true;
        if (!WindowsGetAttributeTag(handle, 9 /* FileAttributeTagInfo */, out WindowsAttributeTag tag,
                (uint)Marshal.SizeOf<WindowsAttributeTag>()))
            return false;
        if (!IsWindowsRegularFile(tag.Attributes)) return true;
        if (!WindowsGetBasicInfo(handle, 0 /* FileBasicInfo */, out WindowsFileBasicInfo basic,
                (uint)Marshal.SizeOf<WindowsFileBasicInfo>())
            || !WindowsGetStandardInfo(handle, 1 /* FileStandardInfo */, out WindowsFileStandardInfo standard,
                (uint)Marshal.SizeOf<WindowsFileStandardInfo>())
            || !WindowsGetIdInfo(handle, 18 /* FileIdInfo */, out WindowsFileIdInfo id,
                (uint)Marshal.SizeOf<WindowsFileIdInfo>()))
            return false;
        identity = WindowsHandleIdentity(id.VolumeSerialNumber, id.FileIdLow, id.FileIdHigh, standard.EndOfFile,
            basic.LastWriteTime, basic.ChangeTime);
        return true;
    }

    /// <summary>
    /// P-041: the Windows identity of an opened media original that a session memo of verified previews may rely on, or null.
    /// Only a handle identity counts (volume serial number and a real 128-bit file id from FileIdInfo, never the path fallback
    /// whose device and inode are zero), and only for a handle that denies write sharing: when such an open succeeds no writer
    /// handle is open, so NTFS has published the last-write and change time of every earlier write, and no one can change the
    /// bytes while the handle is held. A replaced file has another file id; a file whose id cannot be read is hashed again.
    /// Timestamps alone can survive a same-length rewrite, so the identity is only returned together with the file's last
    /// change-journal record (USN); without a journal record the caller hashes the file.
    /// </summary>
    internal static (RegularProfileFileIdentity Identity, long ChangeSequence)? TryGetStableWindowsHandleIdentity(FileStream file,
        bool deniesWriters)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!deniesWriters) return null;
        if (TryGetIdentity(file) is not { } identity || !IsStableWindowsHandleIdentity(identity)) return null;
        try
        {
            return TryReadWindowsChangeSequence(file.SafeFileHandle) is { } sequence ? (identity, sequence) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    // READ_FILE_USN_DATA { MinMajorVersion = 2, MaxMajorVersion = 3 }: omitting the input buffer
    // defaults MaxMajorVersion to 2, which rejects ReFS volumes whose 128-bit file IDs require V3.
    internal static readonly byte[] ReadFileUsnDataQuery = [2, 0, 3, 0];

    /// <summary>The update sequence number of the file's last change-journal record (FSCTL_READ_FILE_USN_DATA), or null.</summary>
    [SupportedOSPlatform("windows")]
    internal static long? TryReadWindowsChangeSequence(SafeFileHandle file)
    {
        const uint readFileUsnData = 0x000900EB;
        byte[] record = new byte[1024]; // USN_RECORD header and one NTFS/ReFS filename
        if (!TryWindowsDeviceIoControl(file, readFileUsnData, ReadFileUsnDataQuery, record, out int size)
            && !TryWindowsDeviceIoControl(file, readFileUsnData, null, record, out size))
            return null;
        return ParseWindowsUsnRecordSequence(record.AsSpan(0, size));
    }

    internal static long? ParseWindowsUsnRecordSequence(ReadOnlySpan<byte> record)
    {
        if (record.Length < 8) return null;
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(4, 2)) switch { 2 => 24, 3 => 40, _ => -1 };
        if (offset < 0 || record.Length < offset + sizeof(long)) return null;
        long sequence = BinaryPrimitives.ReadInt64LittleEndian(record.Slice(offset, sizeof(long)));
        return sequence > 0 ? sequence : null;
    }

    [SupportedOSPlatform("windows")]
    internal static bool TryWindowsDeviceIoControl(SafeFileHandle handle, uint code, byte[]? input, byte[] output,
        out int bytesReturned)
    {
        bytesReturned = 0;
        if (!handle.IsAsync)
        {
            return WindowsDeviceIoControl(handle, code, input, input?.Length ?? 0, output, output.Length,
                out bytesReturned, IntPtr.Zero) && bytesReturned >= 0 && bytesReturned <= output.Length;
        }

        // Handles opened with FILE_FLAG_OVERLAPPED (such as FileStream with FileOptions.Asynchronous)
        // require an OVERLAPPED structure. Setting bit 0 of hEvent suppresses IOCP completion packets
        // so the ThreadPool completion port never dequeues this temporary NativeOverlapped.
        using ManualResetEvent completed = new(initialState: false);
        SafeWaitHandle waitHandle = completed.SafeWaitHandle;
        bool addedRef = false;
        GCHandle inputPin = default;
        GCHandle outputPin = default;
        GCHandle overlappedPin = default;
        bool pending = false;
        try
        {
            waitHandle.DangerousAddRef(ref addedRef);
            NativeOverlapped[] overlapped = new NativeOverlapped[1];
            overlapped[0].EventHandle = unchecked((IntPtr)((nuint)waitHandle.DangerousGetHandle() | 1u));
            if (input != null) inputPin = GCHandle.Alloc(input, GCHandleType.Pinned);
            outputPin = GCHandle.Alloc(output, GCHandleType.Pinned);
            overlappedPin = GCHandle.Alloc(overlapped, GCHandleType.Pinned);
            IntPtr inputPtr = input != null ? inputPin.AddrOfPinnedObject() : IntPtr.Zero;
            IntPtr outputPtr = outputPin.AddrOfPinnedObject();
            IntPtr overlappedPtr = overlappedPin.AddrOfPinnedObject();

            if (!WindowsDeviceIoControlOverlapped(handle, code, inputPtr, input?.Length ?? 0, outputPtr, output.Length,
                IntPtr.Zero, overlappedPtr))
            {
                const int errorIoPending = 997;
                if (Marshal.GetLastPInvokeError() != errorIoPending) return false;
                pending = true;
                completed.WaitOne();
            }
            bool ok = WindowsGetOverlappedResult(handle, overlappedPtr, out bytesReturned, wait: true);
            pending = false;
            return ok && bytesReturned >= 0 && bytesReturned <= output.Length;
        }
        finally
        {
            if (pending && overlappedPin.IsAllocated)
            {
                IntPtr overlappedPtr = overlappedPin.AddrOfPinnedObject();
                _ = WindowsCancelIoEx(handle, overlappedPtr);
                _ = WindowsGetOverlappedResult(handle, overlappedPtr, out _, wait: true);
            }
            if (overlappedPin.IsAllocated) overlappedPin.Free();
            if (outputPin.IsAllocated) outputPin.Free();
            if (inputPin.IsAllocated) inputPin.Free();
            if (addedRef) waitHandle.DangerousRelease();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WindowsDeviceIoControl(SafeFileHandle handle, uint code, [In] byte[]? input, int inputSize,
        [Out] byte[] output, int outputSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WindowsDeviceIoControlOverlapped(SafeFileHandle handle, uint code, IntPtr input, int inputSize,
        IntPtr output, int outputSize, IntPtr bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", EntryPoint = "GetOverlappedResult", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WindowsGetOverlappedResult(SafeFileHandle handle, IntPtr overlapped,
        out int bytesTransferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("kernel32.dll", EntryPoint = "CancelIoEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WindowsCancelIoEx(SafeFileHandle handle, IntPtr overlapped);

    /// <summary>Whether an identity came from a handle with a usable file id (not the path fallback, not an unknown id).</summary>
    internal static bool IsStableWindowsHandleIdentity(RegularProfileFileIdentity identity) =>
        (identity.Inode != 0 || identity.InodeHigh != 0)
        && !(identity.Inode == -1 && identity.InodeHigh == -1) // FILE_INVALID_FILE_ID
        && identity.Device != 0;

    internal static bool IsWindowsRegularFile(FileAttributes attributes) => (attributes & WindowsNonRegularAttributes) == 0;

    /// <summary>
    /// The handle identity. Device and inode carry the volume serial number and the low half of the 128-bit file
    /// id, <see cref="RegularProfileFileIdentity.InodeHigh"/> its high half (ReFS); the time fields carry raw
    /// FILETIME values (100 ns units), so the nanosecond fields stay zero.
    /// </summary>
    internal static RegularProfileFileIdentity WindowsHandleIdentity(ulong volumeSerialNumber, ulong fileIdLow,
        ulong fileIdHigh, long endOfFile, long lastWriteTime, long changeTime) =>
        new(unchecked((long)volumeSerialNumber), unchecked((long)fileIdLow), endOfFile, lastWriteTime, 0, changeTime, 0,
            unchecked((long)fileIdHigh));

    /// <summary>The weaker path identity used when the handle queries are unavailable (size, last-write, creation).</summary>
    internal static RegularProfileFileIdentity WindowsPathIdentity(long length, long lastWriteTicks, long creationTicks) =>
        new(0, 0, length, lastWriteTicks, 0, creationTicks, 0);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WindowsGetBasicInfo(SafeFileHandle handle, int informationClass,
        out WindowsFileBasicInfo information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WindowsGetStandardInfo(SafeFileHandle handle, int informationClass,
        out WindowsFileStandardInfo information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WindowsGetIdInfo(SafeFileHandle handle, int informationClass,
        out WindowsFileIdInfo information, uint size);

    /// <summary>FILE_BASIC_INFO (40 bytes): LARGE_INTEGER times, DWORD attributes, padded to 8.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowsFileBasicInfo
    {
        internal long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        internal uint FileAttributes;
    }

    /// <summary>FILE_STANDARD_INFO (24 bytes): LARGE_INTEGER sizes, DWORD links, two BOOLEANs, padded to 8.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowsFileStandardInfo
    {
        internal long AllocationSize, EndOfFile;
        internal uint NumberOfLinks;
        internal byte DeletePending, Directory;
    }

    /// <summary>FILE_ID_INFO (24 bytes): ULONGLONG volume serial number, FILE_ID_128 as two little-endian halves.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowsFileIdInfo
    {
        internal ulong VolumeSerialNumber, FileIdLow, FileIdHigh;
    }
}
