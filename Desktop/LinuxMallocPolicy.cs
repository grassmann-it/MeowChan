using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MeowChan.Desktop;

internal static class LinuxMallocPolicy
{
    // glibc malloc.h selectors and the defaults measured against a media-browsing session.
    private const int ArenaMax = -8;
    private const int MmapThreshold = -3;
    private const int TrimThreshold = -1;
    private const int ThresholdBytes = 128 * 1024;

    internal static void Apply()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.RuntimeIdentifier.StartsWith("linux-musl", StringComparison.Ordinal))
            return;

        // Resolve against the libraries already loaded in the process. Other libcs may provide mallopt too.
        IntPtr process;
        try { process = NativeLibrary.GetMainProgramHandle(); }
        catch (Win32Exception) { return; }
        if (!NativeLibrary.TryGetExport(process, "gnu_get_libc_version", out _)
            || !NativeLibrary.TryGetExport(process, "mallopt", out IntPtr symbol))
            return;

        string[] tunables = Environment.GetEnvironmentVariable("GLIBC_TUNABLES")?.Split(':') ?? [];
        var mallopt = Marshal.GetDelegateForFunctionPointer<Mallopt>(symbol);
        // An explicit arena maximum would also stop glibc from using the user's arena-test setting.
        if (!HasOverride("MALLOC_ARENA_MAX", "glibc.malloc.arena_max=", tunables)
            && !HasOverride("MALLOC_ARENA_TEST", "glibc.malloc.arena_test=", tunables))
            _ = mallopt(ArenaMax, 2);
        if (!HasOverride("MALLOC_MMAP_THRESHOLD_", "glibc.malloc.mmap_threshold=", tunables))
            _ = mallopt(MmapThreshold, ThresholdBytes);
        if (!HasOverride("MALLOC_TRIM_THRESHOLD_", "glibc.malloc.trim_threshold=", tunables))
            _ = mallopt(TrimThreshold, ThresholdBytes);
    }

    private static bool HasOverride(string environmentVariable, string tunable, string[] tunables) =>
        Environment.GetEnvironmentVariable(environmentVariable) is not null
        || Array.Exists(tunables, value => value.StartsWith(tunable, StringComparison.Ordinal));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Mallopt(int parameter, int value);
}
