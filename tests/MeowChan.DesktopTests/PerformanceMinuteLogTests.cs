using System.Globalization;
using MeowChan.Desktop;
using MeowChan.Diagnostics;

namespace MeowChan.DesktopTests;

public sealed class PerformanceMinuteLogTests
{
    [Fact]
    public void TheMinuteLineNamesTheLastMinuteAndTheSessionInBinaryUnitsIndependentOfTheCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de"); // a decimal comma must not leak into the line
            BackgroundWorkTotals minute = new(12, 64L << 20, 1, 3L << 20, 41, 18, 1_572_864);
            BackgroundWorkTotals session = new(120, 5L << 30, 2, 6L << 20, 288, 900, 3L << 30);
            Assert.Equal("Performance minute uptime_s=240: rechecks 12 files 64.0 MiB, legacy targets 1 files 3.0 MiB, "
                + "first checks 41, captures 18 content 1.5 MiB; session: rechecks 120 files 5.0 GiB, legacy targets 2 files 6.0 MiB, "
                + "first checks 288, captures 900 content 3.0 GiB",
                DesktopSessionHost.FormatPerformanceMinute(TimeSpan.FromSeconds(240.7), minute, session));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
