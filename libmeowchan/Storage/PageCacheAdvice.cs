namespace MeowChan.Storage;

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// Integrity reads of saved originals (background rechecks, restores, legacy target checks) stream whole media files once
/// and do not need them again. Through the page cache those bytes push out the pages that are read again: the archive
/// database, the work journal, manifests and the application itself, whose next reads then go to the disk. On Linux the
/// kernel is told after such a read that the file's clean cached pages may go (<c>POSIX_FADV_DONTNEED</c>). The advice
/// never changes file content or the result of the read; other platforms and failures leave the cache as it is.
/// </summary>
internal static class PageCacheAdvice
{
    // Linux generic value (x64 and arm64, the platforms MeowChan's Unix file identity supports).
    private const int PosixFadviseDontNeed = 4;
    private static long _released;

    /// <summary>Successful advices since start (tests, diagnostics).</summary>
    internal static long Released => Interlocked.Read(ref _released);

    /// <summary>Test observer, unset in production: the path of each file whose pages were released.</summary>
    internal static Action<string>? ReleaseObserver { get; set; }

    internal static bool IsSupported => OperatingSystem.IsLinux()
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    /// <summary>Drops the clean cached pages of the whole file behind <paramref name="stream"/>; false when not applied.</summary>
    internal static bool ReleaseRead(FileStream stream)
    {
        if (!IsSupported) return false;
        try
        {
            if (!Release(stream.SafeFileHandle)) return false;
            ReleaseObserver?.Invoke(stream.Name);
            return true;
        }
        catch (Exception error) when (error is ObjectDisposedException or IOException or NotSupportedException) { return false; }
    }

    private static bool Release(SafeFileHandle handle)
    {
        if (handle.IsInvalid || handle.IsClosed) return false;
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            // posix_fadvise returns the error number itself instead of setting errno; zero length means "to the end".
            if (PosixFadvise(checked((int)handle.DangerousGetHandle()), 0, 0, PosixFadviseDontNeed) != 0) return false;
            Interlocked.Increment(ref _released);
            return true;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or OverflowException
            or ObjectDisposedException) { return false; }
        finally { if (added) handle.DangerousRelease(); }
    }

    [DllImport("libc", EntryPoint = "posix_fadvise")]
    private static extern int PosixFadvise(int fd, long offset, long length, int advice);
}
