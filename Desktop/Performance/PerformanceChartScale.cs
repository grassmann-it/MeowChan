using System;

namespace MeowChan.Desktop.Performance;

internal static class PerformanceChartScale
{
    // Choose the midpoint first so all three ticks use round numbers.
    internal static double Peak(double currentPeak, double observedPeak, double minimumPeak, bool binaryUnits = false)
    {
        double requiredPeak = Math.Max(observedPeak, minimumPeak);
        double target = binaryUnits ? Math.Pow(2, Math.Ceiling(Math.Log2(requiredPeak))) : DecimalPeak(requiredPeak);
        return currentPeak >= observedPeak && currentPeak > target && observedPeak > currentPeak * 0.45
            ? currentPeak
            : target;
    }

    private static double DecimalPeak(double requiredPeak)
    {
        double half = requiredPeak / 2;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(half)));
        double normalized = half / magnitude;
        double rounded = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return 2 * rounded * magnitude;
    }
}
