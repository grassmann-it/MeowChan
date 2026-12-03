using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MeowChan.Desktop;

/// <summary>What the picker chose: the quip (null for "show none") and whether it is the release highlight of a new version.</summary>
internal readonly record struct TaglinePick(TaglineEntry? Entry, bool ReleaseHighlight);

/// <summary>Chooses a tagline from the current pool and the profile's visible history.</summary>
internal static class TaglinePicker
{
    internal const string ModeOff = "Off", ModeFixed = "Fixed", ModeDaily = "Daily", ModePerStart = "PerStart", ModeInterval = "Interval", ModePerReopen = "PerReopen", ModeMixed = "Mixed";

    internal static IReadOnlyList<string> Modes { get; } = [ModeOff, ModeFixed, ModeDaily, ModePerStart, ModeInterval, ModePerReopen, ModeMixed];

    /// <summary>A stored mode as the setting keeps it (case-insensitive); anything else is the mixed default.</summary>
    internal static string NormalizeMode(string? value)
    {
        string? trimmed = value?.Trim();
        foreach (string mode in Modes)
            if (string.Equals(mode, trimmed, StringComparison.OrdinalIgnoreCase)) return mode;
        return ModeMixed;
    }

    internal static bool HasInterval(string? mode) => mode is ModeInterval or ModeMixed;

    internal static bool ShouldRotateOnRestore(string mode, TimeSpan elapsedSinceVisible) =>
        mode == ModePerReopen || mode == ModeMixed && elapsedSinceVisible >= TimeSpan.FromMinutes(2);

    /// <summary>FNV-1a (32 bit) over the UTF-8 bytes of <c>yyyy-MM-dd</c>: the same value in every process on every machine.</summary>
    internal static uint DayHash(DateOnly day)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
            hash = (hash ^ b) * 16777619;
        return hash;
    }

    internal static TaglinePick Pick(string mode, string fixedId, IReadOnlyList<TaglineEntry> pool, DateOnly today,
        Version? current, Version? lastSeen, bool atStart, Random random, TaglineHistory? history = null)
    {
        mode = NormalizeMode(mode);
        if (mode == ModeOff || pool.Count == 0) return default;
        TaglineEntry[] ordered = pool.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
        if (mode == ModeFixed)
            return new TaglinePick(ordered.FirstOrDefault(entry => entry.Id == fixedId)
                ?? ordered.FirstOrDefault(entry => entry.Id == TaglineCatalog.DefaultId) ?? ordered[0], false);

        uint? dailyHash = mode == ModeDaily ? DayHash(today) : null;
        if (atStart && ReleaseCandidates(ordered, current, lastSeen) is { Length: > 0 } release)
            return new TaglinePick(ChooseLeastRecent(release, history, dailyHash, random), true);
        if (mode == ModeDaily && history?.DailyId(today) is { } dailyId
            && ordered.FirstOrDefault(entry => entry.Id == dailyId && IsEligible(entry, today)) is { } daily)
            return new TaglinePick(daily, false);
        return new TaglinePick(ChooseRotating(ordered, today, history, dailyHash, random), false);
    }

    /// <summary>
    /// The release quips of the newest release the profile has not seen: those introduced after <paramref name="lastSeen"/> (none seen: ever) and not
    /// after <paramref name="current"/>, restricted to the highest such version. Empty when the profile is up to date or the version is unknown.
    /// </summary>
    internal static TaglineEntry[] ReleaseCandidates(IReadOnlyList<TaglineEntry> pool, Version? current, Version? lastSeen)
    {
        if (current == null || lastSeen != null && lastSeen >= current) return [];
        Version floor = lastSeen ?? new Version(0, 0, 0);
        TaglineEntry[] newer = pool.Where(entry => entry.Category == TaglineCategory.Release && entry.Since > floor && entry.Since <= current).ToArray();
        if (newer.Length == 0) return [];
        Version latest = newer.Max(entry => entry.Since)!;
        return newer.Where(entry => entry.Since == latest).ToArray();
    }

    internal static TaglineEntry? Rotate(IReadOnlyList<TaglineEntry> pool, string? currentId, DateOnly today, Random random,
        TaglineHistory? history = null) =>
        ChooseRotating(pool.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray(), today, history, null, random, currentId);

    internal static bool CanRotate(IReadOnlyList<TaglineEntry> pool, string? currentId, DateOnly today) =>
        pool.Any(entry => entry.Id != currentId && IsEligible(entry, today));

    private static TaglineEntry? ChooseRotating(TaglineEntry[] ordered, DateOnly today, TaglineHistory? history,
        uint? dailyHash, Random random, string? currentId = null)
    {
        TaglineEntry[] eligible = ordered.Where(entry => IsEligible(entry, today)).ToArray();
        currentId ??= history?.Recent.FirstOrDefault();
        if (eligible.Length > 1) eligible = eligible.Where(entry => entry.Id != currentId).ToArray();

        TaglineEntry[] regular = eligible.Where(entry => entry.Category != TaglineCategory.Seasonal).ToArray();
        TaglineEntry[] seasonal = eligible.Where(entry => entry.Category == TaglineCategory.Seasonal).ToArray();
        // One seasonal choice can come forward after three other visible choices. With a tiny pool,
        // keeping a different tagline takes priority when the usual group has no alternative.
        bool seasonDue = history == null || !history.Recent.Take(3)
            .Any(id => ordered.Any(entry => entry.Id == id && IsInSeason(entry, today)));
        TaglineEntry[] candidates = regular.Length == 0 || (seasonal.Length > 0 && seasonDue) ? seasonal : regular;
        return ChooseLeastRecent(candidates, history, dailyHash, random);
    }

    private static bool IsEligible(TaglineEntry entry, DateOnly today) =>
        entry.Category != TaglineCategory.Seasonal || IsInSeason(entry, today);

    private static bool IsInSeason(TaglineEntry entry, DateOnly today) =>
        entry.Category == TaglineCategory.Seasonal && entry.Season is { } season && season.Includes(today);

    private static TaglineEntry? ChooseLeastRecent(TaglineEntry[] candidates, TaglineHistory? history, uint? dailyHash, Random random)
    {
        if (candidates.Length == 0) return null;
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        if (history != null)
            for (int i = 0; i < history.Recent.Count; i++) ranks.Add(history.Recent[i], i);
        int oldest = candidates.Max(entry => ranks.GetValueOrDefault(entry.Id, int.MaxValue));
        TaglineEntry[] choices = candidates.Where(entry => ranks.GetValueOrDefault(entry.Id, int.MaxValue) == oldest).ToArray();
        return choices[dailyHash is uint hash ? (int)(hash % (uint)choices.Length) : random.Next(choices.Length)];
    }
}
