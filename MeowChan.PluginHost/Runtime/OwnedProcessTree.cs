using System.Diagnostics;
using System.Runtime.InteropServices;
using MeowChan.PluginProtocol;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.PluginHost.Runtime;

/// <summary>Owns only a started worker and its descendants, including children after parent exit.</summary>
internal sealed class OwnedProcessTree : IDisposable
{
    private readonly Process _process;
    private readonly int _processId;
    private SafeFileHandle? _job;
    private bool _confirmedGroup;
    private int _exited;
    private int _disposed;
    public OwnedProcessTree(Process process, bool ownProcessGroup = false)
    {
        _process = process;
        _processId = process.Id;
        if (!OperatingSystem.IsWindows())
        {
            if (ownProcessGroup)
                _confirmedGroup = _processId > 0 && _processId != ProcessGroup.GetCurrentProcessGroup();
            return;
        }
        _job = CreateJobObject(IntPtr.Zero, null);
        if (_job.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            _job.Dispose();
            _job = null;
            throw new System.ComponentModel.Win32Exception(error);
        }
        ExtendedLimit limits = new() { BasicLimit = new BasicLimit { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(_job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimit>()))
        {
            int error = Marshal.GetLastWin32Error();
            _job.Dispose();
            _job = null;
            throw new System.ComponentModel.Win32Exception(error);
        }
        if (!AssignProcessToJobObject(_job, process.Handle))
        {
            int error = Marshal.GetLastWin32Error();
            _job.Dispose();
            _job = null;
            if (process.HasExited)
            {
                Volatile.Write(ref _exited, 1);
                return;
            }
            throw new System.ComponentModel.Win32Exception(error);
        }
    }
    public void ConfirmGroup() => _confirmedGroup = ProcessGroup.IsWorkerGroup(_processId);
    public void Kill()
    {
        if (Volatile.Read(ref _exited) != 0) return;
        SafeFileHandle? job = _job;
        if (job is { IsInvalid: false, IsClosed: false })
        {
            try { TerminateJobObject(job, 1); }
            catch (ObjectDisposedException) { }
        }
        else if (job is null)
        {
            ProcessGroup.KillWorkerGroup(_processId, _confirmedGroup);
        }
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
    }
    public async Task WaitForExitAsync(CancellationToken token)
    {
        await _process.WaitForExitAsync(token).ConfigureAwait(false);
        SafeFileHandle? job = _job;
        if (job is null)
        {
            if (_confirmedGroup)
            {
                await WorkerWorkspaceQuota.WaitForGroupExitAsync(_processId, token).ConfigureAwait(false);
                Volatile.Write(ref _exited, 1);
            }
            return;
        }
        // The parent can exit before descendants release their current directory and
        // loaded assemblies. Keep the job alive until its entire owned tree is gone.
        while (true)
        {
            if (job.IsClosed || job.IsInvalid)
            {
                Volatile.Write(ref _exited, 1);
                return;
            }
            if (!QueryInformationJobObject(job, 1, out BasicAccounting accounting,
                    (uint)Marshal.SizeOf<BasicAccounting>(), IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if (accounting.ActiveProcesses == 0)
            {
                Volatile.Write(ref _exited, 1);
                return;
            }
            await Task.Delay(10, token).ConfigureAwait(false);
        }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Kill();
        _job?.Dispose();
    }
    [StructLayout(LayoutKind.Sequential)] private struct BasicAccounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimit
    {
        public BasicLimit BasicLimit;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref ExtendedLimit information, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, out BasicAccounting information, uint length, IntPtr returnLength);
}
