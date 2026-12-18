using System;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;

namespace MeowChan.Desktop;

/// <summary>
/// The one place where the reader formats a post's date. Relative text is calculated only when a page is rendered;
/// this class owns no timer and therefore never causes a reader list to refresh by itself.
/// </summary>
internal static class ReaderDateText
{
    internal static string Posted(DateTimeOffset? postedAt) => Posted(postedAt, ReaderDateStyle.System);

    internal static string Posted(DateTimeOffset? postedAt, ReaderDateStyle style,
        DateTimeOffset? openingPostAt = null, DateTimeOffset? now = null)
    {
        if (postedAt is not DateTimeOffset posted) return string.Empty;
        DateTimeOffset local = posted.ToLocalTime();
        return style switch
        {
            ReaderDateStyle.Long => local.ToString("F", Texts.Culture),
            ReaderDateStyle.SinceOp when openingPostAt is DateTimeOffset opening =>
                SinceOpening(local, opening.ToLocalTime()),
            ReaderDateStyle.RelativeToNow => Relative(local, (now ?? DateTimeOffset.Now).ToLocalTime()),
            _ => local.ToString("g", Texts.Culture)
        };
    }

    internal static string Summary(DateTimeOffset? posted, ReaderDateStyle style, DateTimeOffset? opening, DateTimeOffset now) =>
        posted == null ? string.Empty : style is ReaderDateStyle.SinceOp or ReaderDateStyle.RelativeToNow
            ? Posted(posted, style, opening, now) : DisplayTime.Compact(posted.Value, now);

    /// <summary>The tooltip is intentionally independent of the selected compact date style.</summary>
    internal static string PostedFull(DateTimeOffset? postedAt) =>
        postedAt?.ToLocalTime().ToString("F", Texts.Culture) ?? string.Empty;

    internal static string SinceOpening(DateTimeOffset postedAt, DateTimeOffset openingPostAt)
    {
        TimeSpan elapsed = postedAt - openingPostAt;
        return Texts.T("reader.date.sinceOp", FormatDuration(elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed));
    }

    internal static string Relative(DateTimeOffset postedAt, DateTimeOffset now)
    {
        TimeSpan elapsed = now - postedAt;
        if (elapsed < TimeSpan.FromSeconds(1)) return Texts.T("reader.date.justNow");
        return Texts.T("reader.date.ago", FormatDuration(elapsed));
    }

    internal static (long Value, string UnitKey) DurationParts(TimeSpan elapsed)
    {
        if (elapsed.TotalDays >= 1)
            return ((long)Math.Floor(elapsed.TotalDays), "reader.date.unit.d");
        if (elapsed.TotalHours >= 1)
            return ((long)Math.Floor(elapsed.TotalHours), "reader.date.unit.h");
        if (elapsed.TotalMinutes >= 1)
            return ((long)Math.Floor(elapsed.TotalMinutes), "reader.date.unit.min");
        return (Math.Max(0, (long)Math.Floor(elapsed.TotalSeconds)), "reader.date.unit.s");
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        (long value, string unitKey) = DurationParts(elapsed);
        return Texts.T(unitKey, value);
    }
}

/// <summary>
/// Rule 2.8 (polish plan 04.12.2026): the one formatting of a point in time outside the reader's post dates. Every value is shown in
/// local time and in the app language (<see cref="Texts.Culture"/>), with the month as a word so day and month cannot be swapped
/// ("11/12/2026" read both ways). Lists and status lines use <see cref="List"/> (relative under 24 hours in the past) or
/// <see cref="Compact"/> inside a sentence ("Retry at {0}"); the tooltip and detail views use <see cref="Exact"/>. Like
/// <see cref="ReaderDateText"/> it owns no timer: the caller decides when a relative text is formatted again.
/// </summary>
internal static class DisplayTime
{
    [ThreadStatic] private static (string Input, string Pattern) _datePattern;
    [ThreadStatic] private static (string Input, string Pattern) _monthDayPattern;

    /// <summary>
    /// A point in time for a sentence or a column: the time alone today, day and abbreviated month without the year in the current year,
    /// otherwise with the year ("15:55", "4. Dez. 15:55", "4. Dez. 2025 15:55").
    /// </summary>
    internal static string Compact(DateTimeOffset value, DateTimeOffset? now = null)
    {
        System.Globalization.CultureInfo culture = Texts.Culture;
        DateTimeOffset local = value.ToLocalTime(), today = (now ?? DateTimeOffset.Now).ToLocalTime();
        string time = local.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
        if (local.Date == today.Date) return time;
        string date = local.Year == today.Year ? local.ToString(MonthDayPattern(culture), culture) : local.ToString(DatePattern(culture), culture);
        return date + " " + time;
    }

    /// <summary>A list or status entry: "just now" or "2 h ago" under 24 hours in the past, otherwise <see cref="Compact"/>.</summary>
    internal static string List(DateTimeOffset value, DateTimeOffset? now = null)
    {
        DateTimeOffset current = now ?? DateTimeOffset.Now;
        TimeSpan elapsed = current - value;
        return elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromHours(24)
            ? ReaderDateText.Relative(value.ToLocalTime(), current.ToLocalTime())
            : Compact(value, current);
    }

    /// <summary>The exact point for a tooltip or a detail view, always with the year: "4. Dez. 2026 15:55".</summary>
    internal static string Exact(DateTimeOffset value)
    {
        System.Globalization.CultureInfo culture = Texts.Culture;
        DateTimeOffset local = value.ToLocalTime();
        return local.ToString(DatePattern(culture), culture) + " " + local.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
    }

    /// <summary>The culture's day and month with the abbreviated month name ("MMM d", "d. MMM", "M月d日").</summary>
    internal static string MonthDayPattern(System.Globalization.CultureInfo culture)
    {
        string input = culture.DateTimeFormat.MonthDayPattern;
        if (_monthDayPattern.Input == input) return _monthDayPattern.Pattern;
        string pattern = Abbreviate(input);
        _monthDayPattern = (input, pattern);
        PerformanceDiagnostics.Record("displaytime.pattern.build", value: 1);
        return pattern;
    }

    /// <summary>The culture's long date without the weekday and with the abbreviated month name ("MMM d, yyyy", "d. MMM yyyy").</summary>
    internal static string DatePattern(System.Globalization.CultureInfo culture)
    {
        string input = culture.DateTimeFormat.LongDatePattern;
        if (_datePattern.Input == input) return _datePattern.Pattern;
        string pattern = System.Text.RegularExpressions.Regex.Replace(input, @"\s*,?\s*dddd\s*,?\s*", " ").Trim();
        pattern = Abbreviate(pattern);
        _datePattern = (input, pattern);
        PerformanceDiagnostics.Record("displaytime.pattern.build", value: 2);
        return pattern;
    }

    private static string Abbreviate(string pattern) => pattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
}
