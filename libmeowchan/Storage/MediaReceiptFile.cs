using System;
using System.IO;
using MeowChan.Persistence;

namespace MeowChan.Storage;

/// <summary>File evidence reserved for the durable media shortcut, not a path-based cache fingerprint.</summary>
internal static class MediaReceiptFile
{
    internal static FileStream? TryOpen(string path)
    {
        try { return RegularProfileFile.OpenRead(path, lockSharedOnUnix: false); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        { return null; }
    }

    // On Windows the caller MUST have opened without write sharing. A weak path stamp (including
    // receipts written by previous releases without USN) can never compare equal to this version.
    // On Linux the version is the statx identity with its status-change time on a local filesystem, issued only when
    // the last change is older than the timestamp granularity and no writer holds the file open (see
    // RegularProfileFile.TryGetUnixReceiptIdentity): a strong change detector, not a proof of the bytes. Bit rot
    // without a metadata change is found by the periodic renewal of the receipt. macOS has no writer check and hashes.
    internal static RegularProfileFileIdentity? Capture(FileStream file)
    {
        if (!OperatingSystem.IsWindows()) return RegularProfileFile.TryGetUnixReceiptIdentity(file);
        try
        {
            return RegularProfileFile.TryGetIdentity(file) is { } identity
                && RegularProfileFile.IsStableWindowsHandleIdentity(identity)
                && RegularProfileFile.TryReadWindowsReceiptVersion(file.SafeFileHandle) is { } version
                ? identity with { ChangeJournal = version.Journal, ChangeSequence = version.Sequence } : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException
            or DllNotFoundException or EntryPointNotFoundException)
        { return null; }
    }

    internal static RegularProfileFileIdentity? Read(string path)
    {
        using FileStream? file = TryOpen(path);
        return file == null ? null : Capture(file);
    }

    internal static bool StillNames(string path, FileStream file, RegularProfileFileIdentity? expected) =>
        expected is { } proof && RegularProfileFile.TryGetIdentity(path) == proof.WithoutReceiptVersion
        && Capture(file) == proof && RegularProfileFile.UnixReceiptNameOnHandleMount(path, file);
}
