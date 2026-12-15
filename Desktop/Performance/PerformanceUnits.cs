using System;
using System.Globalization;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.Desktop.Performance;

/// <summary>
/// Culture-aware binary unit formatters (KiB/MiB/GiB/TiB, 1 KiB = 1024 B) for the Performance tab.
/// </summary>
internal static class PerformanceUnits
{
    private const double BytesPerMiB = 1048576.0;
    private static readonly string[] Units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" };

    /// <summary>Non-breaking space: keeps a number and its unit on one line.</summary>
    internal const char Nbsp = '\u00A0';

    internal static string Size(long bytes, CultureInfo? culture = null) =>
        ByteUnits.Size(Math.Max(0L, bytes), culture, Nbsp);

    internal static string SizeFromMiB(double mib, CultureInfo? culture = null)
    {
        double clamped = double.IsFinite(mib) && mib > 0 ? mib : 0;
        double bytes = Math.Min(clamped * BytesPerMiB, long.MaxValue);
        return ByteUnits.Size((long)Math.Round(bytes, MidpointRounding.AwayFromZero), culture, Nbsp);
    }

    /// <summary>Binary per-minute rate (e.g. "0 B/min", "512 KiB/min", "64 MiB/min", "1.5 GiB/min").</summary>
    internal static string RatePerMinute(double bytesPerMinute, CultureInfo? culture = null)
    {
        double value = double.IsFinite(bytesPerMinute) && bytesPerMinute > 0 ? bytesPerMinute : 0;
        CultureInfo format = culture ?? Texts.Culture;
        string perMinute = Texts.T("perf.unit.perMinute");
        for (int unit = 0; unit < Units.Length; unit++)
        {
            if (value < 1000)
            {
                int decimals = unit == 0 || value >= 100 ? 0 : value >= 10 ? 1 : 2;
                decimal rounded = Math.Round((decimal)value, decimals, MidpointRounding.AwayFromZero);
                if (rounded < 1000)
                    return rounded.ToString("0.##", format) + Nbsp + Units[unit] + perMinute;
            }
            value /= 1024.0;
        }
        return ">999" + Nbsp + Units[^1] + perMinute;
    }

    internal static string RatePerMinuteFromMiB(double mibPerMinute, CultureInfo? culture = null) =>
        RatePerMinute((double.IsFinite(mibPerMinute) && mibPerMinute > 0 ? mibPerMinute : 0) * BytesPerMiB, culture);

    internal static string SizeAxis(double valueMiB, double peakMiB, bool perMinute)
    {
        int unit = 2;
        while (peakMiB >= 1024 && unit < Units.Length - 1)
        {
            unit++;
            valueMiB /= 1024;
            peakMiB /= 1024;
        }
        while (peakMiB < 1 && unit > 0)
        {
            unit--;
            valueMiB *= 1024;
            peakMiB *= 1024;
        }
        return valueMiB.ToString("0.##", Texts.Culture) + Nbsp + Units[unit]
            + (perMinute ? Texts.T("perf.unit.perMinute") : string.Empty);
    }

    internal static string Percent(double value, CultureInfo? culture = null)
    {
        double clean = double.IsFinite(value) && value > 0 ? value : 0;
        CultureInfo format = culture ?? Texts.Culture;
        return clean >= 100
            ? Math.Round(clean, 0, MidpointRounding.AwayFromZero).ToString("0", format) + Nbsp + "%"
            : clean.ToString(clean < 1 ? "0.0#" : "0.0", format) + Nbsp + "%";
    }

    internal static string Count(double value, CultureInfo? culture = null)
    {
        double clean = double.IsFinite(value) && value > 0 ? value : 0;
        return Math.Round(clean, 0, MidpointRounding.AwayFromZero).ToString("N0", culture ?? Texts.Culture);
    }

    /// <summary>Compact history span for the left side of sparkline X-axes (e.g. "−6 min" or "−90 s").</summary>
    internal static string HistorySpanAxis(int samples, int sampleIntervalMs, CultureInfo? culture = null)
        => HistorySpanAxis(Math.Max(samples, 0) * (double)Math.Max(sampleIntervalMs, 0) / 1000.0, culture);

    internal static string HistorySpanAxis(double seconds, CultureInfo? culture = null)
    {
        int totalSeconds = (int)Math.Ceiling(seconds);
        CultureInfo format = culture ?? Texts.Culture;
        if (totalSeconds >= 60 && totalSeconds % 60 == 0)
            return Texts.T("perf.span.minutes", (totalSeconds / 60).ToString(format));
        return Texts.T("perf.span.seconds", totalSeconds.ToString(format));
    }

    internal static string Duration(long totalSeconds, CultureInfo? culture = null)
    {
        long seconds = Math.Max(0L, totalSeconds);
        CultureInfo format = culture ?? Texts.Culture;
        long hours = seconds / 3600;
        long minutes = (seconds % 3600) / 60;
        long remSeconds = seconds % 60;
        if (hours > 0)
            return Texts.T("perf.duration.hoursMinutes", hours.ToString(format), minutes.ToString("00", format));
        if (minutes > 0)
            return Texts.T("perf.duration.minutesSeconds", minutes.ToString(format), remSeconds.ToString("00", format));
        return Texts.T("perf.duration.seconds", remSeconds.ToString(format));
    }
}
