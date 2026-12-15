using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Archive;

namespace MeowChan.Desktop;

/// <summary>A step of the calendar's cursor (the keys of the day calendar in the reader's thread-info popover).</summary>
internal enum CalendarMove { Left, Right, Up, Down, WeekStart, WeekEnd, PreviousMonth, NextMonth, PreviousYear, NextYear }

/// <summary>One cell of a month grid. <see cref="Intensity"/> is 0 (no posts) or 1..4; <see cref="FirstPostId"/> is the post to jump to.</summary>
internal sealed record ReaderCalendarCell(DateOnly Date, bool InMonth, int PostCount, int Intensity, string? FirstPostId, bool IsActiveDay);

/// <summary>A month as full weeks (4 to 6 rows of 7 cells, starting at the model's first day of the week).</summary>
internal sealed record ReaderCalendarMonth(int Year, int Month, IReadOnlyList<IReadOnlyList<ReaderCalendarCell>> Weeks);

/// <summary>
/// The day calendar of the reader's thread-info popover: which days of the open thread have posts, how busy each is, the month grids and the
/// cursor moves. Pure (no UI, no clock, no culture): the page hands in the thread's days from <see cref="ReaderThreadInfo"/>, the day of the
/// post the reader shows and the culture's first day of the week.
/// </summary>
internal sealed class ReaderDayCalendarModel
{
    private readonly Dictionary<DateOnly, ReaderThreadDay> _days = new();
    private readonly DateOnly[] _ordered;

    internal ReaderDayCalendarModel(IReadOnlyList<ReaderThreadDay> days, DateOnly? activeDay, DayOfWeek firstDayOfWeek)
    {
        ArgumentNullException.ThrowIfNull(days);
        FirstDayOfWeek = firstDayOfWeek;
        foreach (ReaderThreadDay day in days)
        {
            if (day.Count <= 0) continue;
            if (day.Day is not { } date)
            {
                Undated = Undated == null ? day : Undated with { Count = Undated.Count + day.Count };
                continue;
            }
            _days[date] = _days.TryGetValue(date, out ReaderThreadDay? seen) ? seen with { Count = seen.Count + day.Count } : day;
        }
        _ordered = _days.Keys.Order().ToArray();
        MaxCount = _days.Count == 0 ? 0 : _days.Values.Max(day => day.Count);
        TotalPosts = _days.Values.Sum(day => day.Count);
        ActiveDay = activeDay;
    }

    internal DayOfWeek FirstDayOfWeek { get; }

    /// <summary>The day of the post the reader shows (may lie outside the thread's days, e.g. for an undated post).</summary>
    internal DateOnly? ActiveDay { get; }

    /// <summary>Posts without a date (null when there are none).</summary>
    internal ReaderThreadDay? Undated { get; }

    internal int MaxCount { get; }
    internal int TotalDays => _ordered.Length;

    /// <summary>The dated posts (the undated ones are counted by <see cref="Undated"/>).</summary>
    internal int TotalPosts { get; }

    internal DateOnly? FirstActiveDay => _ordered.Length == 0 ? null : _ordered[0];
    internal DateOnly? LastActiveDay => _ordered.Length == 0 ? null : _ordered[^1];

    internal bool HasPosts(DateOnly date) => _days.ContainsKey(date);

    /// <summary>The first shown post of the day (null when the day has none).</summary>
    internal string? FirstPostId(DateOnly date) => _days.TryGetValue(date, out ReaderThreadDay? day) ? day.PostId : null;

    internal int PostCount(DateOnly date) => _days.TryGetValue(date, out ReaderThreadDay? day) ? day.Count : 0;

    /// <summary>The month the calendar opens on: the shown post's day when the thread has it, else the last day with posts.</summary>
    internal DateOnly? StartDay => ActiveDay is { } active && _days.ContainsKey(active) ? active : LastActiveDay ?? ActiveDay;

    /// <summary>Every month (first day of it, ascending) in which the thread has posts.</summary>
    internal IReadOnlyList<DateOnly> AvailableMonths => _ordered.Select(day => new DateOnly(day.Year, day.Month, 1)).Distinct().ToArray();

    /// <summary>The weekdays in column order.</summary>
    internal DayOfWeek[] Weekdays() => Enumerable.Range(0, 7).Select(offset => (DayOfWeek)(((int)FirstDayOfWeek + offset) % 7)).ToArray();

    /// <summary>0 for no posts; with at most one post per day anywhere every active day is level 2; otherwise four bands of the busiest day (25, 50, 75, 100 %).</summary>
    internal static int IntensityOf(int count, int maxCount)
    {
        if (count <= 0) return 0;
        if (maxCount <= 1) return 2;
        long scaled = (long)count * 4;
        if (scaled <= maxCount) return 1;
        if (scaled <= (long)maxCount * 2) return 2;
        if (scaled <= (long)maxCount * 3) return 3;
        return 4;
    }

    internal ReaderCalendarMonth BuildMonth(int year, int month)
    {
        DateOnly first = new(year, month, 1);
        int lead = ((int)first.DayOfWeek - (int)FirstDayOfWeek + 7) % 7;
        int rows = (lead + DateTime.DaysInMonth(year, month) + 6) / 7;
        DateOnly cursor = first.AddDays(-lead);
        List<IReadOnlyList<ReaderCalendarCell>> weeks = new(rows);
        for (int row = 0; row < rows; row++)
        {
            ReaderCalendarCell[] cells = new ReaderCalendarCell[7];
            for (int column = 0; column < 7; column++)
            {
                DateOnly date = cursor.AddDays(row * 7 + column);
                _days.TryGetValue(date, out ReaderThreadDay? day);
                int count = day?.Count ?? 0;
                cells[column] = new(date, date.Month == month && date.Year == year, count, IntensityOf(count, MaxCount), day?.PostId, date == ActiveDay);
            }
            weeks.Add(cells);
        }
        return new(year, month, weeks);
    }

    /// <summary>The date a cursor key leads to; a step past the calendar's range leaves the date where it is.</summary>
    internal DateOnly MoveDate(DateOnly current, CalendarMove move)
    {
        try
        {
            int fromWeekStart = ((int)current.DayOfWeek - (int)FirstDayOfWeek + 7) % 7;
            return move switch
            {
                CalendarMove.Left => current.AddDays(-1),
                CalendarMove.Right => current.AddDays(1),
                CalendarMove.Up => current.AddDays(-7),
                CalendarMove.Down => current.AddDays(7),
                CalendarMove.WeekStart => current.AddDays(-fromWeekStart),
                CalendarMove.WeekEnd => current.AddDays(6 - fromWeekStart),
                CalendarMove.PreviousMonth => current.AddMonths(-1),
                CalendarMove.NextMonth => current.AddMonths(1),
                CalendarMove.PreviousYear => current.AddYears(-1),
                CalendarMove.NextYear => current.AddYears(1),
                _ => current
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            return current;
        }
    }

    /// <summary>The nearest day with posts after (or before) <paramref name="current"/>; null when there is none that way.</summary>
    internal DateOnly? FindAdjacentActiveDay(DateOnly current, bool forward)
    {
        if (forward)
        {
            int index = Array.FindIndex(_ordered, day => day > current);
            return index < 0 ? null : _ordered[index];
        }
        int last = Array.FindLastIndex(_ordered, day => day < current);
        return last < 0 ? null : _ordered[last];
    }

    /// <summary>The local day of the post <paramref name="postId"/> in the reader's projection (null for an unknown or undated post).</summary>
    internal static DateOnly? DayOfPost(ReaderPostProjection projection, string? postId)
    {
        if (string.IsNullOrEmpty(postId)) return null;
        for (int position = 0; position < projection.Count; position++)
        {
            CapturedPost post = projection[position].Post;
            if (!string.Equals(post.PostId, postId, StringComparison.Ordinal)) continue;
            return post.PostedAt is { } posted ? DateOnly.FromDateTime(posted.ToLocalTime().Date) : null;
        }
        return null;
    }
}
