using System;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Performance;

internal static class PerformanceCpu
{
    internal static double OneCorePercent(long cpuMilliseconds, double wallMilliseconds) =>
        wallMilliseconds > 0 ? Math.Max(0, cpuMilliseconds) * 100.0 / wallMilliseconds : 0;

    internal static double Percent(double oneCorePercent, int logicalCores, bool singleCore) =>
        oneCorePercent / (singleCore ? 1 : Math.Max(1, logicalCores));

    internal static double CoreEquivalents(double oneCorePercent) => oneCorePercent / 100;

    internal static string Value(double oneCorePercent, int logicalCores, bool singleCore) =>
        Texts.T(singleCore ? "perf.cpu.value.oneCore" : "perf.cpu.value.allCores",
            PerformanceUnits.Percent(Percent(oneCorePercent, logicalCores, singleCore)),
            PerformanceUnits.Count(logicalCores));

    internal static string Compact(double oneCorePercent, int logicalCores, bool singleCore) =>
        Texts.T(singleCore ? "perf.cpu.compact.oneCore" : "perf.cpu.compact.allCores",
            PerformanceUnits.Percent(Percent(oneCorePercent, logicalCores, singleCore)));
}
