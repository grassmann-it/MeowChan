using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    [SupportedOSPlatform("windows")]
    internal static (ulong Journal, long Sequence)? TryReadWindowsReceiptVersion(SafeFileHandle file)
    {
        // Ask the opened file for its volume GUID, not a potentially remounted pathname.
        StringBuilder name = new(1024);
        uint length = ReceiptFinalPath(file, name, (uint)name.Capacity, 9 /* VOLUME_NAME_GUID | FILE_NAME_OPENED */);
        if (length >= name.Capacity && length <= 32768)
        {
            name = new StringBuilder(checked((int)length + 1));
            length = ReceiptFinalPath(file, name, (uint)name.Capacity, 9);
        }
        if (length == 0 || length >= name.Capacity) return null;
        if (TryExtractVolumeGuidRoot(name.ToString()) is not { } volumePath) return null;
        // A zero-access open can expose the volume's device metadata without granting
        // access to the filesystem journal. Prefer a read handle to the same volume.
        using SafeFileHandle volume = WindowsCreateFile(volumePath, 0x80000000 /* GENERIC_READ */,
            7 /* share all */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (!volume.IsInvalid && QueryJournal(volume) is { } before)
            return VerifySequence(volume, before.Id);

        using SafeFileHandle queryOnly = WindowsCreateFile(volumePath, 0, 7 /* share all */,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        return !queryOnly.IsInvalid && QueryJournal(queryOnly) is { } journal
            ? VerifySequence(queryOnly, journal.Id) : null;

        (ulong Journal, long Sequence)? VerifySequence(SafeFileHandle journalVolume, ulong journalId)
        {
            if (TryReadWindowsChangeSequence(file) is not { } usn || QueryJournal(journalVolume) is not { } after
                || !IsCurrentReceiptSequence(journalId, after.Id, after.First, after.Next, after.LowestValid, usn)) return null;
            return (after.Id, usn);
        }
    }

    internal static string? TryExtractVolumeGuidRoot(string finalPath)
    {
        if (!finalPath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return null;
        int separator = finalPath.IndexOf('}');
        if (separator < 0 || separator + 1 >= finalPath.Length || finalPath[separator + 1] != '\\') return null;
        return finalPath[..(separator + 1)];
    }

    internal static bool IsCurrentReceiptSequence(ulong before, ulong after, long first, long next, long lowestValid, long sequence) =>
        before != 0 && before == after && sequence > 0 && sequence >= Math.Max(first, lowestValid) && sequence < next;

    [SupportedOSPlatform("windows")]
    private static (ulong Id, long First, long Next, long LowestValid)? QueryJournal(SafeFileHandle volume)
    {
        byte[] data = new byte[128];
        if (!TryWindowsDeviceIoControl(volume, 0x000900F4 /* FSCTL_QUERY_USN_JOURNAL */, null, data, out int size)
            || size < 32) return null;
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(data);
        if (id == 0) return null;
        return (id, BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(8)), BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(16)),
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(24)));
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint ReceiptFinalPath(SafeFileHandle file, StringBuilder name, uint capacity, uint flags);
}
