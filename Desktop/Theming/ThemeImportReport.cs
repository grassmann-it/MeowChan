using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Desktop.Theming;

/// <summary>How a role or source slot was handled while importing a foreign theme.</summary>
internal enum ThemeImportOutcome
{
    /// <summary>Taken directly from the foreign file without modification.</summary>
    Direct,
    /// <summary>Derived automatically by MeowChan from the base theme or another imported role.</summary>
    Derived,
    /// <summary>Imported (or switched to a contrast-safer candidate), then adjusted to meet MeowChan's contrast gate.</summary>
    AdjustedForContrast,
    /// <summary>Present in the foreign file or format (such as window chrome or unused palette slots) and not imported.</summary>
    Omitted
}

/// <summary>
/// One per-role or per-source-slot entry in a <see cref="ThemeImportReport"/>.
/// <paramref name="SourceKey"/> carries only fixed, known format slot/key identifiers (never arbitrary untrusted text or file paths).
/// </summary>
internal sealed record ThemeImportEntry(
    ThemeImportOutcome Outcome,
    string? TargetSeed,
    string? SourceKey,
    string? OriginalHex = null,
    string? FinalHex = null);

/// <summary>
/// Structured four-category import report produced by foreign theme importers and refined by <see cref="ExternalThemeContrast.Fit"/>.
/// Designed to be shared across Base16, Base24, KDE, VS Code, Windows Terminal and GTK importers.
/// </summary>
internal sealed class ThemeImportReport : IEquatable<ThemeImportReport>
{
    private readonly ThemeImportEntry[] _entries;

    internal ThemeImportReport(ThemeImportOrigin origin, IEnumerable<ThemeImportEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Origin = origin;
        _entries = entries.ToArray();
    }

    internal ThemeImportOrigin Origin { get; }
    internal IReadOnlyList<ThemeImportEntry> Entries => _entries;

    internal int DirectCount => Count(ThemeImportOutcome.Direct);
    internal int DerivedCount => Count(ThemeImportOutcome.Derived);
    internal int AdjustedCount => Count(ThemeImportOutcome.AdjustedForContrast);
    internal int OmittedCount => Count(ThemeImportOutcome.Omitted);
    internal bool HasContrastAdjustments => AdjustedCount > 0;

    internal IReadOnlyList<ThemeImportEntry> ByOutcome(ThemeImportOutcome outcome) =>
        _entries.Where(entry => entry.Outcome == outcome).ToArray();

    internal ThemeImportEntry? ForSeed(string seed) =>
        Array.Find(_entries, entry => string.Equals(entry.TargetSeed, seed, StringComparison.Ordinal));

    internal ThemeImportEntry? ForSource(string sourceKey) =>
        Array.Find(_entries, entry => string.Equals(entry.SourceKey, sourceKey, StringComparison.Ordinal));

    /// <summary>
    /// Builds a report from explicit mapped entries and omitted source slots, adding <see cref="ThemeImportOutcome.Derived"/>
    /// entries for every curated user role and related seed not explicitly populated.
    /// </summary>
    internal static ThemeImportReport Create(
        ThemeImportOrigin origin,
        IEnumerable<ThemeImportEntry> mapped,
        IEnumerable<ThemeImportEntry> omitted)
    {
        ArgumentNullException.ThrowIfNull(mapped);
        ArgumentNullException.ThrowIfNull(omitted);

        var entries = new List<ThemeImportEntry>();
        var coveredSeeds = new HashSet<string>(StringComparer.Ordinal);
        foreach (ThemeImportEntry entry in mapped)
        {
            entries.Add(entry);
            if (entry.TargetSeed != null) coveredSeeds.Add(entry.TargetSeed);
        }

        // Record every curated role and related seed that MeowChan derives from the base theme or imported roles.
        foreach (ThemeUserColor role in ThemeUserColors.All)
        {
            if (coveredSeeds.Add(role.Seed))
                entries.Add(new ThemeImportEntry(ThemeImportOutcome.Derived, role.Seed, SourceKey: null));
            foreach (ThemeRelatedSeed related in role.Related)
            {
                if (coveredSeeds.Add(related.Seed))
                    entries.Add(new ThemeImportEntry(ThemeImportOutcome.Derived, related.Seed, SourceKey: null));
            }
        }

        entries.AddRange(omitted);
        return new ThemeImportReport(origin, entries);
    }

    /// <summary>
    /// Returns a new report where every seed adjusted by <see cref="ExternalThemeContrast.Fit"/> is marked
    /// <see cref="ThemeImportOutcome.AdjustedForContrast"/> with its original and final hex colours, preserving
    /// its <see cref="ThemeImportEntry.SourceKey"/> when it came from the foreign file.
    /// </summary>
    internal ThemeImportReport WithContrastAdjustments(IReadOnlyDictionary<string, (string OriginalHex, string FinalHex)> adjustments)
    {
        ArgumentNullException.ThrowIfNull(adjustments);
        if (adjustments.Count == 0) return this;

        var remaining = new Dictionary<string, (string OriginalHex, string FinalHex)>(adjustments, StringComparer.Ordinal);
        var updated = new List<ThemeImportEntry>(_entries.Length + adjustments.Count);

        foreach (ThemeImportEntry entry in _entries)
        {
            if (entry.TargetSeed != null && remaining.Remove(entry.TargetSeed, out var change))
            {
                string original = entry.OriginalHex ?? change.OriginalHex;
                updated.Add(new ThemeImportEntry(ThemeImportOutcome.AdjustedForContrast, entry.TargetSeed, entry.SourceKey, original, change.FinalHex));
            }
            else
            {
                updated.Add(entry);
            }
        }

        if (remaining.Count > 0)
        {
            int insertAt = updated.FindIndex(entry => entry.Outcome == ThemeImportOutcome.Omitted);
            if (insertAt < 0) insertAt = updated.Count;
            foreach (var (seed, change) in remaining.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                updated.Insert(insertAt++, new ThemeImportEntry(ThemeImportOutcome.AdjustedForContrast, seed, SourceKey: null, change.OriginalHex, change.FinalHex));
            }
        }

        return new ThemeImportReport(Origin, updated);
    }

    private int Count(ThemeImportOutcome outcome)
    {
        int total = 0;
        for (int i = 0; i < _entries.Length; i++)
            if (_entries[i].Outcome == outcome) total++;
        return total;
    }

    public bool Equals(ThemeImportReport? other) =>
        other != null && Origin == other.Origin && _entries.SequenceEqual(other._entries);

    public override bool Equals(object? obj) => Equals(obj as ThemeImportReport);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Origin);
        foreach (ThemeImportEntry entry in _entries) hash.Add(entry);
        return hash.ToHashCode();
    }
}
