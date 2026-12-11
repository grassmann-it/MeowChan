using System;
using System.Globalization;
using System.Text.RegularExpressions;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// Shared unambiguous timestamp and date formatting in the active UI culture (with UTC-to-local conversion).
/// Uses month names or CJK date markers instead of ambiguous numeric day/month orders (such as "11/12/2026").
/// </summary>
internal static partial class TimestampText
{
    /// <summary>
    /// Formats a timestamp for detail views and tooltips: converts UTC/offset to local time and renders an
    /// unambiguous month name (or CJK date characters) with a localized time, optionally including seconds.
    /// </summary>
    internal static string Detail(DateTimeOffset value, CultureInfo? culture = null, bool includeSeconds = false) =>
        Detail(value.ToLocalTime().DateTime, culture, includeSeconds);

    internal static string? Detail(DateTimeOffset? value, CultureInfo? culture = null, bool includeSeconds = false) =>
        value is { } timestamp ? Detail(timestamp, culture, includeSeconds) : null;

    internal static string Detail(DateTime localDateTime, CultureInfo? culture = null, bool includeSeconds = false)
    {
        CultureInfo effective = culture ?? Texts.Culture;
        string pattern = UnambiguousDatePattern(effective.DateTimeFormat.LongDatePattern)
            + DateTimeSeparator(effective)
            + (includeSeconds ? effective.DateTimeFormat.LongTimePattern : effective.DateTimeFormat.ShortTimePattern);
        return localDateTime.ToString(pattern, effective);
    }

    /// <summary>
    /// Formats a date without time using an unambiguous month name (or CJK date characters) and year.
    /// </summary>
    internal static string Date(DateTimeOffset value, CultureInfo? culture = null)
    {
        CultureInfo effective = culture ?? Texts.Culture;
        return value.ToLocalTime().ToString(UnambiguousDatePattern(effective.DateTimeFormat.LongDatePattern), effective);
    }

    internal static string Date(DateOnly value, CultureInfo? culture = null)
    {
        CultureInfo effective = culture ?? Texts.Culture;
        return value.ToString(UnambiguousDatePattern(effective.DateTimeFormat.LongDatePattern), effective);
    }

    internal static string? Date(DateOnly? value, CultureInfo? culture = null) =>
        value is { } date ? Date(date, culture) : null;

    /// <summary>
    /// Formats a list or status timestamp: relative time for past instants within 24 hours ("2 h ago", "vor 2 Std."),
    /// unambiguous month-day without year in the same local year, otherwise full date with year.
    /// </summary>
    internal static string List(DateTimeOffset value, DateTimeOffset? now = null, CultureInfo? culture = null)
    {
        DateTimeOffset local = value.ToLocalTime();
        DateTimeOffset reference = (now ?? DateTimeOffset.Now).ToLocalTime();
        TimeSpan elapsed = reference - local;
        if (elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromHours(24))
            return ReaderDateText.Relative(local, reference);

        CultureInfo effective = culture ?? Texts.Culture;
        string pattern = local.Year == reference.Year
            ? UnambiguousMonthDayPattern(effective.DateTimeFormat.MonthDayPattern)
            : UnambiguousDatePattern(effective.DateTimeFormat.LongDatePattern);
        return local.ToString(pattern, effective);
    }

    internal static string? List(DateTimeOffset? value, DateTimeOffset? now = null, CultureInfo? culture = null) =>
        value is { } timestamp ? List(timestamp, now, culture) : null;

    private static string UnambiguousDatePattern(string longDatePattern)
    {
        string withoutWeekday = LeadingWeekdayRegex().Replace(longDatePattern, string.Empty);
        withoutWeekday = TrailingWeekdayRegex().Replace(withoutWeekday, string.Empty).Trim();
        if (withoutWeekday.Length == 0) withoutWeekday = longDatePattern;
        return FullMonthTokenRegex().Replace(withoutWeekday, "MMM");
    }

    private static string UnambiguousMonthDayPattern(string monthDayPattern) =>
        FullMonthTokenRegex().Replace(monthDayPattern, "MMM");

    private static string DateTimeSeparator(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName is "ja" or "zh" or "ko" ? " " : ", ";

    [GeneratedRegex(@"^[\s,]*ddd{1,2}[\s,]*")]
    private static partial Regex LeadingWeekdayRegex();

    [GeneratedRegex(@"[\s,]*ddd{1,2}[\s,]*$")]
    private static partial Regex TrailingWeekdayRegex();

    [GeneratedRegex(@"(?<![a-zA-Z'])MMMM(?![a-zA-Z'])")]
    private static partial Regex FullMonthTokenRegex();
}
