using System.Collections;
using System.Globalization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class MediaLibrarySizeOverviewTests
{
    private static string Hash(char digit) => new(digit, 64);

    private static MediaLibraryEntry Entry(int id, string? name, string? hash, long? length) =>
        new(new ResourceId("fixture", "g", id.ToString(CultureInfo.InvariantCulture)), "", 1,
            DateTimeOffset.UnixEpoch, null, null, null, null, null, null,
            "/unused", "asset-" + id, hash, length, "medium-" + id, "original", name, SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false);

    [Fact]
    public void FilenameAliasesAndRepeatedCapturesDistributeOccurrencesAndAssignBytesOnce()
    {
        MediaLibraryEntry[] entries =
        [
            Entry(1, "some.PNG", Hash('a'), 500),
            Entry(2, "other.png", Hash('A'), 500),
            Entry(3, "renamed.webp", Hash('a'), 500),
            Entry(4, "ordinary.png", Hash('b'), 200),
            Entry(5, "no-extension", Hash('c'), 100)
        ];

        MediaLibrarySizeOverview overview = MediaLibrarySizeOverview.Build(entries);

        Assert.Equal(5, overview.Totals.Occurrences);
        Assert.Equal(3, overview.Totals.KnownContents);
        Assert.Equal(800m, overview.Totals.LogicalBytes);
        Assert.Equal(overview.Totals.Occurrences, overview.Formats.Sum(row => row.Totals.Occurrences));
        Assert.Equal(overview.Totals.KnownContents, overview.Formats.Sum(row => row.Totals.KnownContents));
        Assert.Equal(overview.Totals.LogicalBytes, overview.Formats.Sum(row => row.Totals.LogicalBytes));
        MediaLibrarySizeFormat png = Assert.Single(overview.Formats, row => row.Key.Extension == "png");
        MediaLibrarySizeFormat webp = Assert.Single(overview.Formats, row => row.Key.Extension == "webp");
        MediaLibrarySizeFormat mixed = Assert.Single(overview.Formats, row => row.Key.Kind == MediaLibrarySizeFormatKind.Mixed);
        MediaLibrarySizeFormat unknown = Assert.Single(overview.Formats, row => row.Key.Kind == MediaLibrarySizeFormatKind.Unknown);
        Assert.Equal((3, 1, 200m), (png.Totals.Occurrences, png.Totals.KnownContents, png.Totals.LogicalBytes));
        Assert.Equal((1, 0, 0m), (webp.Totals.Occurrences, webp.Totals.KnownContents, webp.Totals.LogicalBytes));
        Assert.Equal((0, 1, 500m), (mixed.Totals.Occurrences, mixed.Totals.KnownContents, mixed.Totals.LogicalBytes));
        Assert.Equal((1, 1, 100m), (unknown.Totals.Occurrences, unknown.Totals.KnownContents, unknown.Totals.LogicalBytes));

        MediaLibrarySizeContent largest = overview.Largest()[0];
        Assert.Equal((Hash('a'), 500L, 3, mixed.Key), (largest.Sha256, largest.LogicalBytes, largest.Occurrences, largest.AssignedFormat));
        Assert.Equal(new[] { "png", "webp" }, largest.Formats.Select(key => key.Extension).Order());
        Assert.Equal(new[] { Hash('a'), Hash('b') }, overview.Largest(png.Key).Select(row => row.Sha256));
        Assert.Equal(largest.Sha256, Assert.Single(overview.Largest(webp.Key)).Sha256);
        Assert.Equal("renamed.webp", Assert.Single(overview.Largest(webp.Key)).Representative.Name);
        Assert.Equal(largest.Sha256, Assert.Single(overview.Largest(mixed.Key)).Sha256);
        Assert.Equal(Hash('c'), Assert.Single(overview.Largest(unknown.Key)).Sha256);
    }

    [Fact]
    public void MissingPreviewAndUninspectedExternalRowsCannotProveOriginalBytes()
    {
        MediaLibraryEntry[] entries =
        [
            Entry(1, "missing.png", Hash('a'), 1_000) with { Presence = MediaLibraryPresence.Missing },
            Entry(2, "preview.png", Hash('a'), 400) with { Variant = "preview" },
            Entry(3, "outside.png", null, 2_000) with { FolderItemId = "external-unhashed" },
            Entry(4, "outside-known.png", Hash('b'), 55) with { FolderItemId = "external-known" },
            Entry(5, "saved.png", Hash('a'), 100),
            Entry(6, "malformed.png", "not-a-sha256", 600)
        ];

        MediaLibrarySizeOverview overview = MediaLibrarySizeOverview.Build(entries);

        Assert.Equal(6, overview.Totals.Occurrences);
        Assert.Equal(1, overview.Totals.MissingOccurrences);
        Assert.Equal(1, overview.Totals.PreviewOnlyOccurrences);
        Assert.Equal(2, overview.Totals.ExternalOccurrences);
        Assert.Equal(2, overview.Totals.KnownContents);
        Assert.Equal(155m, overview.Totals.LogicalBytes);
        Assert.Equal(2, overview.Totals.UnknownHashOccurrences);
        IReadOnlyList<MediaLibrarySizeContent> largest = overview.Largest();
        Assert.Equal(new long[] { 2_000, 600, 100, 55 }, largest.Select(row => row.LogicalBytes));
        Assert.Equal(new[] { null, null, Hash('a'), Hash('b') }, largest.Select(row => row.Sha256));
        Assert.Equal("external-unhashed", largest[0].Representative.FolderItemId);
        Assert.DoesNotContain(largest, row => row.Representative.Name is "missing.png" or "preview.png");
    }

    [Fact]
    public void ContradictoryOrUnavailableLengthsAreNotGuessed()
    {
        MediaLibraryEntry[] entries =
        [
            Entry(1, "first.png", Hash('a'), 8),
            Entry(2, "same.png", Hash('a'), null),
            Entry(3, "conflict.png", Hash('b'), 400),
            Entry(4, "conflict-again.png", Hash('b'), 401),
            Entry(5, "unavailable.png", Hash('c'), -1)
        ];
        foreach (IEnumerable<MediaLibraryEntry> ordered in new[] { entries.AsEnumerable(), entries.Reverse() })
        {
            MediaLibrarySizeOverview overview = MediaLibrarySizeOverview.Build(ordered);
            Assert.Equal(8m, overview.Totals.LogicalBytes);
            Assert.Equal(2, overview.Totals.UnknownSizeOccurrences);
            Assert.Equal(1, overview.Totals.ConflictingSizeContents);
            Assert.Equal(3, overview.Totals.KnownContents);
            Assert.Equal(1, overview.Totals.UnknownSizeContents);
            Assert.DoesNotContain(overview.Largest(), row => row.Sha256 == Hash('c'));
            MediaLibrarySizeContent largest = Assert.Single(overview.Largest());
            Assert.Equal((Hash('a'), 8L), (largest.Sha256, largest.LogicalBytes));
        }
    }

    [Fact]
    public void LargestRanksByBytesThenHashAndLimitsTheReturnedRows()
    {
        MediaLibraryEntry[] entries = Enumerable.Range(1, 120)
            .Select(index => Entry(index, index % 2 == 0 ? "media.png" : "media.jpg",
                index.ToString("x64", CultureInfo.InvariantCulture), index <= 3 ? long.MaxValue : 100))
            .Reverse().ToArray();
        MediaLibrarySizeOverview overview = MediaLibrarySizeOverview.Build(entries);

        Assert.Equal(3m * long.MaxValue + 117 * 100, overview.Totals.LogicalBytes);
        Assert.Equal(10, overview.Largest().Count);
        Assert.Empty(overview.Largest(limit: 0));
        Assert.Equal(100, overview.Largest(limit: int.MaxValue).Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, overview.Largest(limit: 4).Select(row => Convert.ToInt32(row.Sha256![^2..], 16)));
        MediaLibrarySizeFormatKey png = Assert.Single(overview.Formats, row => row.Key.Extension == "png").Key;
        Assert.Equal(new[] { 2, 4, 6 }, overview.Largest(png, limit: 3).Select(row => Convert.ToInt32(row.Sha256![^2..], 16)));
    }

    [Fact]
    public void ZeroBytesAreKnownAndAnExtensionlessAliasDoesNotMakeAContentMixed()
    {
        MediaLibrarySizeOverview overview = MediaLibrarySizeOverview.Build(
            [Entry(1, "original.jpg", Hash('a'), 0), Entry(2, null, Hash('a'), null)]);

        Assert.Equal(1, overview.Totals.KnownContents);
        Assert.Equal(0m, overview.Totals.LogicalBytes);
        Assert.Equal(0, overview.Totals.UnknownSizeContents);
        Assert.Equal(1, overview.Totals.UnknownSizeOccurrences);
        Assert.DoesNotContain(overview.Formats, row => row.Key.Kind == MediaLibrarySizeFormatKind.Mixed);
        MediaLibrarySizeFormat jpg = Assert.Single(overview.Formats, row => row.Key.Extension == "jpg");
        MediaLibrarySizeFormat unknown = Assert.Single(overview.Formats, row => row.Key.Kind == MediaLibrarySizeFormatKind.Unknown);
        MediaLibrarySizeContent known = Assert.Single(overview.Largest(unknown.Key));
        Assert.Equal(jpg.Key, known.AssignedFormat);
        Assert.Equal(0L, known.LogicalBytes);
        Assert.Null(known.Representative.Name);
    }

    [Theory]
    [InlineData(2_000)]
    [InlineData(20_000)]
    public void LargeInputIsReadOnceAndLargestDoesNotRevisitIt(int count)
    {
        CountedEntries source = new(count);
        MediaLibrarySizeOverview overview = MediaLibrarySizeOverview.Build(source);

        Assert.Equal(count, overview.Totals.Occurrences);
        Assert.Equal(count / 2, overview.Totals.KnownContents);
        Assert.Equal(count / 2m, overview.Totals.LogicalBytes);
        Assert.Equal(10, overview.Largest().Count);
        Assert.Equal(100, overview.Largest(limit: 100).Count);
        Assert.Equal(count, source.Reads);
        Assert.Equal(1, source.Enumerations);
    }

    private sealed class CountedEntries(int count) : IEnumerable<MediaLibraryEntry>
    {
        internal int Reads { get; private set; }
        internal int Enumerations { get; private set; }

        public IEnumerator<MediaLibraryEntry> GetEnumerator()
        {
            Enumerations++;
            for (int index = 0; index < count; index++)
            {
                Reads++;
                yield return Entry(index, index % 2 == 0 ? "capture.png" : "capture.webp",
                    (index / 2).ToString("x64", CultureInfo.InvariantCulture), 1);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
