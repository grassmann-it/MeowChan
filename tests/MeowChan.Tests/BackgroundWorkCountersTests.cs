using MeowChan.Diagnostics;

namespace MeowChan.Tests;

public sealed class BackgroundWorkCountersTests
{
    [Fact]
    public void EachKindCountsItsFilesAndBytesAndAMinuteIsTheDifferenceOfTwoReadings()
    {
        BackgroundWorkCounters counters = new();
        BackgroundWorkTotals start = counters.Read();
        Assert.Equal(default(BackgroundWorkTotals), start);

        counters.AddRecheck(3L << 20);
        counters.AddRecheck(0); // a recheck that never read its file still counts as a finished recheck
        counters.AddLegacyTarget(5L << 20);
        counters.AddFirstCheck();
        counters.AddFirstCheck();
        counters.AddCapture(1_000);
        BackgroundWorkTotals first = counters.Read();
        Assert.Equal(new BackgroundWorkTotals(2, 3L << 20, 1, 5L << 20, 2, 1, 1_000), first);

        counters.AddRecheck(-7); // a negative size never reduces the read bytes
        counters.AddCapture(500);
        BackgroundWorkTotals second = counters.Read();
        Assert.Equal(new BackgroundWorkTotals(1, 0, 0, 0, 0, 1, 500), second.Since(first));
        Assert.Equal(second, second.Since(start));
    }
}
