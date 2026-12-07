using MeowChan.Desktop.Performance;

namespace MeowChan.DesktopTests;

public sealed class ProcessDiskReadProbeTests
{
    [Fact]
    public void LinuxPrefersPhysicalCounterEvenAtZeroAndFallsBackOnlyWhenMissingOrInvalid()
    {
        Assert.Equal(new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxReadBytes, 0),
            ProcessDiskReadProbe.ParseLinuxProcIo("rchar: 90000\nread_bytes: 0\nwrite_bytes: 50\n"));
        Assert.Equal(new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxRchar, 90_000),
            ProcessDiskReadProbe.ParseLinuxProcIo("rchar: 90000\nwrite_bytes: 50\n"));
        Assert.Equal(new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxRchar, 90_000),
            ProcessDiskReadProbe.ParseLinuxProcIo("read_bytes: -42\nrchar: 90000\n"));
        Assert.Null(ProcessDiskReadProbe.ParseLinuxProcIo("rchar: nope\nread_bytes: 18446744073709551616\n"));
        var (physical, logical) = ProcessDiskReadProbe.ParseLinuxProcIoWithLogical("read_bytes: 0\nrchar: 90000\n");
        Assert.Equal(new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxReadBytes, 0), physical);
        Assert.Equal(new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxRchar, 90_000), logical);
    }

    [Fact]
    public void DeltaRequiresAnExistingMonotoneCounterOfTheSameSource()
    {
        ProcessDiskReadCounter start = new(ProcessDiskReadSource.LinuxReadBytes, 512);
        ProcessDiskReadCounter end = new(ProcessDiskReadSource.LinuxReadBytes, 1024);
        Assert.Equal(new ProcessDiskReadDelta(ProcessDiskReadSource.LinuxReadBytes, 512), end.Since(start));
        Assert.Equal(new ProcessDiskReadDelta(ProcessDiskReadSource.LinuxReadBytes, 0), start.Since(start));
        Assert.Null(start.Since(end));
        Assert.Null(end.Since(null));
        Assert.Null(end.Since(start with { Source = ProcessDiskReadSource.LinuxRchar }));
    }

    [Fact]
    public void NativeReadsAreMonotoneOnSupportedHosts()
    {
        ProcessDiskReadCounter? before = ProcessDiskReadProbe.Capture();
        ProcessDiskReadCounter? after = ProcessDiskReadProbe.Capture();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            || (OperatingSystem.IsLinux() && File.Exists("/proc/self/io")))
        {
            Assert.NotNull(before);
            Assert.NotNull(after);
        }
        if (before is { } start && after is { } end && start.Source == end.Source)
            Assert.True(end.Bytes >= start.Bytes);
    }
}
