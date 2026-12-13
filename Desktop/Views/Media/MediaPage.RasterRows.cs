using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan;

// P-058: stable rows of the media grid. A presentation keeps the row object of every position whose tile did not change (same shown
// occurrence, same occurrences, same favourite summary) and that was made from the same own data, so a re-present does not build every
// row again and an already read row state is not read again. The grid is virtualized: a row's state is read only for a tile that is
// realized (viewport plus the panel's own overscan) or acted on; the counters below let tests prove that bound.
public sealed partial class MediaPage
{
    private readonly RowStateCounter _rowStates = new();
    // The own data the rows of the grid were made with; rows are carried over only for the same data (or past a checked tag delta).
    private MediaLibraryUserData? _rowsUserData;

    /// <summary>How many row states have been read (one per row that was realized or acted on), over the page's lifetime.</summary>
    internal int RealizedRowStates => Volatile.Read(ref _rowStates.Value);
    /// <summary>Row objects carried over unchanged from the previous presentation at their position, summed over every published presentation.</summary>
    internal int ReusedRows { get; private set; }
    /// <summary>Row objects made new, summed over every published presentation.</summary>
    internal int CreatedRows { get; private set; }

    private sealed class RowStateCounter
    {
        internal int Value;
        internal void Add() => Interlocked.Increment(ref Value);
    }

    private void NoteRows(PresentInputs input, PresentResult result)
    {
        _rowsUserData = input.UserData;
        ReusedRows += result.ReusedRows;
        CreatedRows += result.Rows.Length - result.ReusedRows;
    }

    /// <summary>
    /// The rows for <paramref name="tiles"/>. A row of <paramref name="previous"/> stays where its position shows the same tile and
    /// <paramref name="carry"/> allows it (the rows were made from data that gives the same state for it); its tile then also stands in
    /// <paramref name="stableTiles"/>, so a row and the page's tile list never disagree by reference.
    /// </summary>
    private static MediaLibraryTileRow[] StableRows(IReadOnlyList<MediaLibraryTile> tiles, MediaLibraryUserData userData, RowStateCounter? counter,
        MediaLibraryTileRow[]? previous, Func<MediaLibraryEntry, bool>? carry, CancellationToken token,
        out MediaLibraryTile[] stableTiles, out int reused)
    {
        Func<MediaLibraryEntry, MediaLibraryEntryState> state = entry =>
        {
            counter?.Add();
            return MediaLibraryEntryState.Of(entry, userData);
        };
        MediaLibraryTileRow[] rows = new MediaLibraryTileRow[tiles.Count];
        stableTiles = new MediaLibraryTile[tiles.Count];
        reused = 0;
        int shared = carry == null || previous == null ? 0 : Math.Min(previous.Length, tiles.Count);
        int shift = carry == null || previous == null ? 0 : tiles.Count - previous.Length;
        for (int i = 0; i < rows.Length; i++)
        {
            if (((i + 1) & MediaLibraryFilterEngine.CancellationCheckMask) == 0) token.ThrowIfCancellationRequested();
            MediaLibraryTile tile = tiles[i];
            if (i < shared && previous![i] is { } old && old.Index == i && SameTile(old.Tile, tile) && carry!(old.Entry))
            {
                rows[i] = old;
                stableTiles[i] = old.Tile;
                reused++;
                continue;
            }
            if (carry != null && previous != null)
            {
                int shifted = i - shift;
                if ((uint)shifted < (uint)previous.Length && previous[shifted] is { } prior
                    && prior.TryGetCachedState(out var cachedState)
                    && SameRowStateTarget(prior.Tile, tile) && carry(prior.Entry))
                {
                    rows[i] = MediaLibraryTileRow.WithCarriedState(tile, i, state, cachedState);
                    stableTiles[i] = tile;
                    continue;
                }
            }
            rows[i] = new MediaLibraryTileRow(tile, i, state);
            stableTiles[i] = tile;
        }
        return rows;
    }

    private static bool SameRowStateTarget(MediaLibraryTile old, MediaLibraryTile tile) =>
        old.Favorite == tile.Favorite && old.Occurrences.Count == tile.Occurrences.Count
        && SamePanelMediumOccurrence(old.Entry, tile.Entry);

    // The same picture, facts and favourite summary: the shown occurrence and every occurrence by reference.
    private static bool SameTile(MediaLibraryTile old, MediaLibraryTile tile)
    {
        if (ReferenceEquals(old, tile)) return true;
        if (!ReferenceEquals(old.Entry, tile.Entry) || old.Favorite != tile.Favorite) return false;
        if (ReferenceEquals(old.Occurrences, tile.Occurrences)) return true;
        if (old.Occurrences.Count != tile.Occurrences.Count) return false;
        for (int i = 0; i < old.Occurrences.Count; i++)
            if (!ReferenceEquals(old.Occurrences[i], tile.Occurrences[i])) return false;
        return true;
    }

    // ---- P-058: one tag delta patched instead of a full presentation ----

    /// <summary>Tag deltas applied by the targeted patch (the tile list was kept or only lost the tiles that left the filter).</summary>
    internal int TagDeltaPatches { get; private set; }
    /// <summary>Tag deltas that were not safe to patch and took the full presentation.</summary>
    internal int TagDeltaFallbacks { get; private set; }

    // The last published presentation: the base a following tag delta is patched onto.
    private PresentBase? _lastPresent;

    private sealed record PresentBase(PresentInputs Inputs, PresentResult Result);

    private void NoteTagDelta(PresentInputs input, PresentResult result)
    {
        _lastPresent = new PresentBase(input with
        {
            OldTiles = Array.Empty<MediaLibraryTile>(), SelectedPositions = Array.Empty<int>(), TagBase = null, PreviousRows = null,
            Untagged = result.Untagged
        }, result);
        if (result.PatchedTagDelta) TagDeltaPatches++;
        else if (input.TagBase != null) TagDeltaFallbacks++;
    }

    // Taken on the UI thread: the published base, when this presentation only follows a change of the own tags.
    private PresentBase? CaptureTagBase(PresentInputs inputs)
    {
        if (!inputs.KeepView || inputs.CollectionMembers is not null || _lastPresent is not { } last
            || last.Inputs.CollectionMembers is not null) return null;
        MediaLibraryUserData before = last.Inputs.UserData, after = inputs.UserData;
        if (ReferenceEquals(before, after) || before.TagSnapshot is null || after.TagSnapshot is null
            || ReferenceEquals(before.TagSnapshot, after.TagSnapshot)) return null;
        return last;
    }

    /// <summary>
    /// The presentation for a pure tag delta on top of <paramref name="input"/>'s published base, or null when only the full path is exact:
    /// another query, index, order, data store or page-side term; a tag sort; a text; a content cap; a tile that would join the filter (its
    /// place in the order is unknown here) or a grouped tile that would lose an occurrence (its shown occurrence may change).
    /// </summary>
    private static PresentResult? TryPatchTagDelta(PresentInputs input, RowStateCounter? counter, CancellationToken token)
    {
        if (input.TagBase is not { } tagBase || input.Holder is not { } holder) return null;
        PresentInputs before = tagBase.Inputs;
        PresentResult old = tagBase.Result;
        if (old.ErrorKey != null || input.InvalidFilter || before.InvalidFilter || input.Filter is not { } filter || before.Filter is not { } previous
            || !filter.Equals(previous)) return null;
        if (!ReferenceEquals(input.All, before.All) || !ReferenceEquals(input.ManagedSource, before.ManagedSource)
            || !ReferenceEquals(holder, before.Holder) || input.Sort != before.Sort
            || input.Direction != before.Direction || input.IncludeMissing != before.IncludeMissing || input.Seed != before.Seed
            || !ReferenceEquals(input.Audio, before.Audio)) return null;
        if (input.Sort == MediaLibrarySort.TagCount || filter.TextWords.Count > 0 || old.BoundaryHidden > 0) return null;
        if (input.PageTerms != null || before.PageTerms != null || input.ResolveAlbum != null || before.ResolveAlbum != null
            || input.OrientationMatches != null || before.OrientationMatches != null) return null;
        if (MediaLibraryTagDelta.Between(before.UserData, input.UserData) is not { } delta) return null;

        HashSet<MediaLibraryEntry> left = new(ReferenceEqualityComparer.Instance);
        if (MediaLibraryFilterEngine.DependsOnTags(filter) && !delta.IsEmpty)
        {
            ILookup<ResourceId, MediaLibraryEntry> byThread = holder.ByThread;
            IEnumerable<MediaLibraryEntry> touched = delta.AffectedThreads.SelectMany(thread => byThread[thread]).Where(delta.Touches);
            if (MediaLibraryFilterEngine.Patch(filter, before.UserData, input.UserData, touched, input.Audio, token) is not { } patch
                || patch.Joined.Count > 0) return null;
            foreach (MediaLibraryEntry entry in patch.Left) left.Add(entry);
        }
        token.ThrowIfCancellationRequested();

        IReadOnlyList<MediaLibraryTile> tiles = old.Tiles;
        IReadOnlyList<MediaLibraryEntry> passing = old.MatchingOccurrences;
        if (left.Count > 0)
        {
            List<MediaLibraryTile> kept = new(Math.Max(0, tiles.Count - left.Count));
            int removed = 0;
            foreach (MediaLibraryTile tile in tiles)
            {
                if (!left.Contains(tile.Entry))
                {
                    if (tile.IsGroup && tile.Occurrences.Any(left.Contains)) return null;
                    kept.Add(tile);
                    continue;
                }
                if (tile.IsGroup) return null;
                removed++;
            }
            if (removed != left.Count) return null; // an occurrence that left was not a tile of its own
            tiles = kept;
            passing = passing.Where(entry => !left.Contains(entry)).ToArray();
        }

        (IReadOnlyList<MediaLibraryEntry> all, _) = holder.Visible;
        MediaLibraryUntagged? untagged = input.Untagged;
        int? untaggedTiles = null;
        if (!filter.WithoutMediaTags)
        {
            if (untagged?.IsFor(all, input.UserData) != true) untagged = MediaLibraryUntagged.Of(all, input.UserData);
            untaggedTiles = untagged?.CountTiles(passing);
        }
        token.ThrowIfCancellationRequested();
        // Rows of untouched occurrences keep their state: the delta proved their tags, and every other store, unchanged.
        MediaLibraryTileRow[]? previousRows = ReferenceEquals(input.PreviousRowData, before.UserData) ? input.PreviousRows : null;
        MediaLibraryTileRow[] rows = StableRows(tiles, input.UserData, counter, previousRows, entry => !delta.Touches(entry), token,
            out MediaLibraryTile[] stableTiles, out int reused);
        MediaLibraryEntry[] shown = new MediaLibraryEntry[stableTiles.Length];
        int missing = 0;
        for (int i = 0; i < shown.Length; i++)
        {
            shown[i] = stableTiles[i].Entry;
            if (shown[i].Presence == MediaLibraryPresence.Missing) missing++;
        }
        IReadOnlySet<MediaLibraryEntry>? passingTagOccurrences = old.FilterActive && !ReferenceEquals(passing, all) && stableTiles.Any(tile => tile.IsGroup)
            ? passing.ToHashSet<MediaLibraryEntry>(ReferenceEqualityComparer.Instance) : null;
        return new PresentResult(stableTiles, shown, MediaLibraryView.PresentIndex(shown), rows, missing, old.Unfiltered, old.FilterActive, null,
            old.AudioUnknown, untaggedTiles, untagged, RestoredSelection(input, stableTiles), old.UserOrder, 0, old.StampOmittedTiles,
            passingTagOccurrences, passing, null, 0)
        { ReusedRows = reused, PatchedTagDelta = true, ManagedMatchingIds = ManagedMatches(input, filter, sourceTags: null, token) };
    }
}
