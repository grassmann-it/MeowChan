using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Gallery;

/// <summary>Locates each thread in an archive-only snapshot without regrouping the media entries.</summary>
internal sealed class ArchiveIndexDelta
{
    private readonly Dictionary<ResourceId, Row> _rows;
    private readonly MediaLibrarySnapshot _snapshot;

    private readonly record struct Row(ArchiveThreadSummary Summary, MediaLibraryThreadState? State,
        int Start, int Count, IReadOnlyList<string> Warnings);

    internal ArchiveIndexDelta(MediaLibrarySnapshot snapshot)
    {
        _snapshot = snapshot;
        _rows = new(snapshot.ArchiveThreads.Count);
        int entry = 0, state = 0;
        foreach (var summary in snapshot.ArchiveThreads)
        {
            ResourceId id = summary.Id;
            int start = entry;
            while (entry < snapshot.Entries.Count && snapshot.Entries[entry].Thread == id) entry++;
            MediaLibraryThreadState? input = state < snapshot.Threads.Count && snapshot.Threads[state].Thread == id
                ? snapshot.Threads[state++] : null;
            IReadOnlyList<string> warnings = snapshot.ArchiveWarnings?.TryGetValue(id, out var messages) == true
                ? messages : Array.Empty<string>();
            _rows.Add(id, new(summary, input, start, entry - start, warnings));
        }
    }

    internal bool Contains(ResourceId id) => _rows.ContainsKey(id);

    internal bool NeedsUpdate(ArchiveThreadSummary summary, IReadOnlyList<string> directories) =>
        !_rows.TryGetValue(summary.Id, out Row row) || summary != row.Summary || row.State is not { Complete: true } state
        || !state.Manifests.Select(manifest => manifest.Directory).SequenceEqual(directories, StringComparer.Ordinal);

    internal bool NeedsManifestCheck(ResourceId id, MediaManifestCache manifests)
    {
        Row row = _rows[id];
        return row.State is not { Complete: true } state
            || state.Manifests.Any(manifest => !MediaLibraryIndexBuilder.ManifestUnchanged(manifest, manifests));
    }

    internal MediaLibrarySnapshot Apply(MediaLibrarySnapshot delta, IEnumerable<ResourceId> affected, CancellationToken token)
    {
        ArchiveIndexDelta newer = new(delta);
        HashSet<ResourceId> changed = new();
        foreach (ResourceId id in affected)
        {
            bool had = _rows.TryGetValue(id, out Row before);
            bool has = newer._rows.TryGetValue(id, out Row after);
            if (had != has || had && !Same(before, after)) changed.Add(id);
        }
        if (changed.Count == 0) return _snapshot;

        List<MediaLibraryEntry> entries = new(_snapshot.Entries.Count);
        List<ArchiveThreadSummary> summaries = new(_snapshot.ArchiveThreads.Count);
        List<MediaLibraryThreadState> states = new(_snapshot.Threads.Count);
        List<string> warnings = new();
        Dictionary<ResourceId, List<string>> threadWarnings = new();
        bool complete = true;
        ArchiveThreadSummary[] replacements = delta.ArchiveThreads.Where(thread => changed.Contains(thread.Id)).ToArray();
        Array.Sort(replacements, CompareArchiveOrder);
        int next = 0;
        foreach (var summary in _snapshot.ArchiveThreads)
        {
            token.ThrowIfCancellationRequested();
            if (changed.Contains(summary.Id)) continue;
            while (next < replacements.Length && CompareArchiveOrder(replacements[next], summary) < 0)
                Add(newer._rows[replacements[next++].Id], delta);
            Add(_rows[summary.Id], _snapshot);
        }
        while (next < replacements.Length) Add(newer._rows[replacements[next++].Id], delta);
        return new MediaLibrarySnapshot(entries, states, warnings, complete, archiveThreads: summaries.AsReadOnly())
        {
            ArchiveWarnings = threadWarnings
        };

        void Add(Row row, MediaLibrarySnapshot source)
        {
            summaries.Add(row.Summary);
            if (row.State != null) states.Add(row.State);
            complete &= row.State?.Complete == true;
            for (int i = row.Start; i < row.Start + row.Count; i++) entries.Add(source.Entries[i]);
            if (row.Warnings.Count == 0) return;
            warnings.AddRange(row.Warnings);
            threadWarnings.Add(row.Summary.Id, new(row.Warnings));
        }

        bool Same(Row before, Row after)
        {
            if (before.Summary != after.Summary || before.Count != after.Count || !before.Warnings.SequenceEqual(after.Warnings))
                return false;
            if (before.State != null && after.State != null
                ? !MediaLibrarySnapshot.SameState(before.State, after.State)
                : before.State != after.State) return false;
            for (int i = 0; i < before.Count; i++)
                if (_snapshot.Entries[before.Start + i] != delta.Entries[after.Start + i]) return false;
            return true;
        }
    }

    private static int CompareArchiveOrder(ArchiveThreadSummary left, ArchiveThreadSummary right)
    {
        int order = (right.LastCapturedAt ?? right.FirstSeenAt).CompareTo(left.LastCapturedAt ?? left.FirstSeenAt);
        if (order != 0) return order;
        order = CompareBinary(left.Id.Source, right.Id.Source);
        if (order != 0) return order;
        order = CompareBinary(left.Id.Board, right.Id.Board);
        return order != 0 ? order : CompareBinary(left.Id.Thread!, right.Id.Thread!);
    }

    // SQLite's BINARY collation on this UTF-8 catalog sorts by Unicode scalar, including supplementary characters.
    private static int CompareBinary(string left, string right)
    {
        var a = left.EnumerateRunes();
        var b = right.EnumerateRunes();
        while (a.MoveNext())
        {
            if (!b.MoveNext()) return 1;
            int order = a.Current.Value.CompareTo(b.Current.Value);
            if (order != 0) return order;
        }
        return b.MoveNext() ? -1 : 0;
    }
}
