using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MeowChan.Desktop;

/// <summary>Most recent visible tagline IDs and the current Daily choice. No text or display timestamps are stored.</summary>
internal sealed class TaglineHistory
{
    internal const int MaximumEntries = 256;
    private const int MaximumCharacters = (MaximumEntries + 1) * (TaglineCatalog.MaximumIdLength + 1) + 15;
    private readonly List<string> _recent = [];
    private DateOnly? _dailyDay;
    private string? _dailyId;

    internal IReadOnlyList<string> Recent => _recent;
    internal string? DailyId(DateOnly day) => _dailyDay == day ? _dailyId : null;

    internal bool RecordVisible(string id, DateOnly? dailyDay = null)
    {
        bool changed = false;
        if (_recent.Count == 0 || _recent[0] != id)
        {
            _recent.Remove(id);
            _recent.Insert(0, id);
            if (_recent.Count > MaximumEntries) _recent.RemoveAt(MaximumEntries);
            changed = true;
        }

        if (dailyDay is not { } day || DailyId(day) == id) return changed;
        _dailyDay = day;
        _dailyId = id;
        return true;
    }

    internal string Encode() => _recent.Count == 0 ? string.Empty
        : $"1|{_dailyDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}|{_dailyId}|{string.Join(',', _recent)}";

    internal static string Bound(string? value) => value is { Length: <= MaximumCharacters } ? value : string.Empty;

    internal static TaglineHistory Decode(string? value)
    {
        TaglineHistory history = new();
        string[] fields = Bound(value).Split('|', 4);
        if (fields.Length != 4 || fields[0] != "1") return history;

        HashSet<string> ids = new(StringComparer.Ordinal);
        history._recent.AddRange(fields[3].Split(',').Where(id => TaglineCatalog.IsValidId(id) && ids.Add(id)).Take(MaximumEntries));
        if (DateOnly.TryParseExact(fields[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            && TaglineCatalog.IsValidId(fields[2]))
        {
            history._dailyDay = day;
            history._dailyId = fields[2];
        }
        return history;
    }
}
