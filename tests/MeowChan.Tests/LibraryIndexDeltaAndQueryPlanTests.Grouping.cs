using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class LibraryIndexDeltaAndQueryPlanTests
{
    // ---- P-085 · library groups: value keys, compact singletons ------------------------------------------------------------

    private static readonly DateTimeOffset GroupDay = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static MediaLibraryEntry GroupEntry(string thread, string? sha, long? length = 10, bool missing = false, string name = "a.png") =>
        new(new ResourceId("s", "b", thread), "T" + thread, 1, GroupDay.AddMinutes(int.Parse(thread)), GroupDay.AddMinutes(int.Parse(thread)),
            "1", 1, null, 0, "att-v1:" + thread, "/dir/" + thread, "asset-" + thread, sha, length, "m" + thread, "original", name,
            SavedMediaKind.Image, missing ? MediaLibraryPresence.Missing : MediaLibraryPresence.Present, false, false);

    [Fact]
    public void TheValueKeyIsEqualExactlyWhenTheStringKeyIsEqual()
    {
        string lower = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));
        string[] hashes = [lower, lower.ToUpperInvariant(), lower[..63] + "0", "nothex", "NOTHEX", "not-hex-but-sixty-four-characters-long-so-the-parser-must-refuse!"[..64],
            lower[..62] + "zz", ""];
        long[] lengths = [0, 10, 11, long.MaxValue];
        MediaLibraryEntry[] entries = (from hash in hashes from length in lengths select GroupEntry("1", hash, length))
            .Concat([GroupEntry("1", null), GroupEntry("1", lower, null), GroupEntry("1", lower, missing: true)]).ToArray();

        foreach (MediaLibraryEntry left in entries)
        {
            string? leftKey = MediaLibraryGrouping.ByteKey(left);
            MediaLibraryByteIdentity? leftValue = MediaLibraryByteIdentity.Of(left);
            Assert.Equal(leftKey == null, leftValue == null);
            Assert.Equal(leftKey != null, MediaLibraryGrouping.HasHash(left));
            if (leftValue is { } value) Assert.Equal(leftKey, value.ToString());
            foreach (MediaLibraryEntry right in entries)
            {
                if (MediaLibraryGrouping.ByteKey(right) is not { } rightKey || leftKey == null) continue;
                bool equal = leftValue!.Value.Equals(MediaLibraryByteIdentity.Of(right)!.Value);
                Assert.Equal(leftKey == rightKey, equal);
                if (equal) Assert.Equal(leftValue.Value.GetHashCode(), MediaLibraryByteIdentity.Of(right)!.Value.GetHashCode());
            }
        }
    }

    [Fact]
    public void HexCaseLengthsAndForeignHashesGroupAsBeforeOnBothPaths()
    {
        string hash = new('a', 64);
        MediaLibraryEntry upper = GroupEntry("1", hash.ToUpperInvariant()), lower = GroupEntry("2", hash), longer = GroupEntry("3", hash, 11),
            foreignA = GroupEntry("4", "Foreign"), foreignB = GroupEntry("5", "foreign"), unsaved = GroupEntry("6", null), gone = GroupEntry("7", hash, missing: true),
            single = GroupEntry("8", new string('b', 64));
        MediaLibraryEntry[] all = [upper, lower, longer, foreignA, foreignB, unsaved, gone, single];

        foreach (bool includeMissing in new[] { false, true })
        {
            IReadOnlyList<MediaLibraryTile> general = MediaLibraryGrouping.Build(all, all, MediaLibrarySort.ByThread, includeMissing);
            MediaLibraryPresentIndex index = new(all);
            IReadOnlyList<MediaLibraryTile> indexed = index.Build(null, MediaLibrarySort.ByThread, includeMissing);
            Assert.Equal(general.Select(tile => (tile.Entry, string.Join("|", tile.Occurrences.Select(entry => entry.AssetId)))),
                indexed.Select(tile => (tile.Entry, string.Join("|", tile.Occurrences.Select(entry => entry.AssetId)))));
            // Upper and lower case are one group; another length and another text are not; a foreign hash groups case-insensitively.
            Assert.Single(general, tile => tile.Occurrences.Contains(upper) && tile.Occurrences.Contains(lower) && tile.Occurrences.Count == 2);
            Assert.Single(general, tile => tile.Occurrences.Count == 1 && tile.Occurrences[0] == longer);
            Assert.Single(general, tile => tile.Occurrences.Contains(foreignA) && tile.Occurrences.Contains(foreignB));
            int expected = includeMissing ? 6 : 5;
            Assert.Equal(expected, general.Count);
            Assert.Equal(expected, MediaLibraryGrouping.CountTiles(all, includeMissing));
            Assert.Equal(expected, index.CountTiles(includeMissing));
        }
        Func<MediaLibraryEntry, int> count = MediaLibraryGrouping.OccurrenceCounter(all);
        Assert.Equal(2, count(upper));
        Assert.Equal(1, count(longer));
        Assert.Equal(1, count(unsaved));
        Assert.Equal(1, count(gone));
    }

    [Fact]
    public void ManySingletonGroupsGetOneExactArrayEach()
    {
        MediaLibraryEntry[] all = Enumerable.Range(1, 2_000).Select(i => GroupEntry(i.ToString(), i.ToString("x64"))).ToArray();
        MediaLibraryPresentIndex index = new(all);

        IReadOnlyList<MediaLibraryTile> tiles = index.Build(null, MediaLibrarySort.ByThread, includeMissing: false);

        Assert.Equal(2_000, tiles.Count);
        Assert.All(tiles, tile => Assert.True(tile.Occurrences is MediaLibraryEntry[] { Length: 1 } single && single[0] == tile.Entry));
        // The group's array is shared between builds: a second filter pass allocates no new occurrence lists for them.
        IReadOnlyList<MediaLibraryTile> again = index.Build(null, MediaLibrarySort.Name, includeMissing: false);
        Dictionary<MediaLibraryEntry, IReadOnlyList<MediaLibraryEntry>> first = tiles.ToDictionary(tile => tile.Entry, tile => tile.Occurrences);
        Assert.All(again, tile => Assert.Same(first[tile.Entry], tile.Occurrences));
    }
}
