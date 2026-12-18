using System.Security.Cryptography;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed partial class LibraryIndexDeltaAndQueryPlanTests
{
    // ---- P-061 · folder sources: segmented views, kept view on root writes, grouped counts, entry reuse --------------------------

    private static readonly DateTimeOffset FolderNow = DateTimeOffset.Parse("2026-12-04T10:00:00Z");

    private static string FolderDigest(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private sealed class FolderFixture : IDisposable
    {
        private readonly TempDirectory _temp = new();
        internal readonly ProfileLease Lease;
        internal readonly FolderSourceCatalog Catalog;
        internal string Profile => Path.Combine(_temp.Path, "profile");

        internal FolderFixture()
        {
            Lease = ProfileLease.Acquire(Profile);
            Catalog = new FolderSourceCatalog(Profile, Lease) { MaxFiles = FolderSourceCatalog.MaxFilesCeiling };
        }

        internal static FolderSourceScan Scan(IEnumerable<int> files) => new(files
            .Select(index => new FolderSourceScannedFile(index.ToString("D6") + ".png", 10 + index, index, SavedMediaKind.Image)).ToArray(),
            true, true, false, Array.Empty<string>(), 0);

        internal (FolderSourceRoot Root, FolderSourceItem[] Items) Synthetic(int count, string folder = "media")
        {
            string path = Path.Combine(_temp.Path, folder);
            Directory.CreateDirectory(path);
            FolderSourceRoot root = Catalog.AddRoot(path, folder, true, FolderNow);
            Catalog.ApplyScan(root.Id, Scan(Enumerable.Range(0, count)), FolderNow);
            return (root, Catalog.Read().Items.Where(item => item.RootId == root.Id).OrderBy(item => item.RelativePath).ToArray());
        }

        internal IReadOnlyList<bool> Hash(params FolderSourceItem[] items) => Catalog.RecordHashes(items
            .Select(item => new FolderSourceDigest(item.Id, item.Length, item.ModifiedTicks, FolderDigest(item.RelativePath))).ToArray(), FolderNow);

        public void Dispose() { Lease.Dispose(); _temp.Dispose(); }
    }

    [Fact]
    public void AHashBatchCopiesOnlyTheSegmentItTouches()
    {
        using FolderFixture fixture = new();
        int count = 2 * FolderSourceItemList.SegmentSize + 100;
        (_, FolderSourceItem[] items) = fixture.Synthetic(count);
        FolderSourceCatalogSnapshot before = fixture.Catalog.Read();
        int reads = fixture.Catalog.FullReads;
        int position = before.Items.ToList().FindIndex(item => item.Id == items[5].Id);

        Assert.All(fixture.Hash(items[5]), Assert.True);
        FolderSourceCatalogSnapshot after = fixture.Catalog.Read();

        Assert.Equal(reads, fixture.Catalog.FullReads);
        for (int index = 0; index < count; index += FolderSourceItemList.SegmentSize / 2)
            Assert.Equal(index >> FolderSourceItemList.SegmentShift != position >> FolderSourceItemList.SegmentShift,
                after.ItemList.SharesSegment(before.ItemList, index));
        Assert.Equal(FolderSourceItemState.Seen, before.Items[position].State); // the earlier view never changes
        Assert.Equal(FolderSourceItemState.Hashed, after.Items[position].State);
        Assert.Equal(count, after.Items.Count);
        Assert.Equal(before.Items.Select(item => item.Id), after.Items.Select(item => item.Id));
        Assert.Equal(new FolderSourceCatalog(fixture.Profile, fixture.Lease).Read().Items, after.Items);
    }

    [Fact]
    public void CountsComeFromTheKeptViewOrOneGroupedQueryAndAgree()
    {
        using FolderFixture fixture = new();
        (FolderSourceRoot root, FolderSourceItem[] items) = fixture.Synthetic(300);
        (FolderSourceRoot other, _) = fixture.Synthetic(20, "other");
        fixture.Hash(items.Take(40).ToArray());
        // A complete rescan without the last 10 files marks them missing.
        fixture.Catalog.ApplyScan(root.Id, FolderFixture.Scan(Enumerable.Range(0, 290)), FolderNow);
        FolderSourceCatalog fresh = new(fixture.Profile, fixture.Lease);

        IReadOnlyList<FolderSourceCounts> counted = fresh.Counts(); // no kept view: one grouped query
        Assert.Equal(1, fresh.CountQueries);
        Assert.Equal(new FolderSourceCounts[] { new(root.Id, 290, 40, 10), new(other.Id, 20, 0, 0) },
            counted.OrderBy(count => count.RootId == root.Id ? 0 : 1));

        fixture.Catalog.Read();
        int queries = fixture.Catalog.CountQueries;
        Assert.Equal(counted.ToHashSet(), fixture.Catalog.Counts().ToHashSet());
        // Hash batches carry the counts along; the kept view still answers.
        fixture.Hash(items.Skip(40).Take(5).ToArray());
        Assert.Contains(new FolderSourceCounts(root.Id, 290, 45, 10), fixture.Catalog.Counts());
        Assert.Equal(queries, fixture.Catalog.CountQueries);
        Assert.Equal(fixture.Catalog.Counts().ToHashSet(), new FolderSourceCatalog(fixture.Profile, fixture.Lease).Counts().ToHashSet());
    }

    [Fact]
    public void ANoOpRescanAndARenameKeepTheViewInsteadOfDroppingIt()
    {
        using FolderFixture fixture = new();
        (FolderSourceRoot root, _) = fixture.Synthetic(500);
        fixture.Catalog.Read();
        int reads = fixture.Catalog.FullReads;

        FolderSourceScanResult result = fixture.Catalog.ApplyScan(root.Id, FolderFixture.Scan(Enumerable.Range(0, 500)), FolderNow.AddMinutes(5));
        Assert.Equal(500, result.Unchanged);
        fixture.Catalog.RenameRoot(root.Id, "renamed");
        FolderSourceCatalogSnapshot kept = fixture.Catalog.Read();

        Assert.Equal(reads, fixture.Catalog.FullReads);
        FolderSourceCatalogSnapshot file = new FolderSourceCatalog(fixture.Profile, fixture.Lease).Read();
        Assert.Equal(file.Revision, kept.Revision);
        Assert.Equal(file.Roots, kept.Roots);
        Assert.Equal("renamed", kept.Root(root.Id)!.Name);
        Assert.Equal(FolderNow.AddMinutes(5), kept.Root(root.Id)!.LastScanUtc);
        Assert.Equal(file.Items, kept.Items);
        // A scan that changes rows still drops the view: the next read is a full one.
        fixture.Catalog.ApplyScan(root.Id, FolderFixture.Scan(Enumerable.Range(0, 501)), FolderNow);
        fixture.Catalog.Read();
        Assert.Equal(reads + 1, fixture.Catalog.FullReads);
    }

    [Fact]
    public void ReplacingFolderEntriesAllocatesOneReferenceArray()
    {
        const int count = 50_000;
        var archived = new MediaLibraryEntry(new("s", "b", "1"), "T", 1, FolderNow, FolderNow, "1", 1, null, 0,
            null, "/dir", "a1", null, 1, "m", "original", "x.png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibraryEntry folder = archived with { FolderItemId = "folder", Sha256 = FolderDigest("file") };
        var previous = new MediaLibrarySnapshot(Enumerable.Repeat(archived, count - 2).Append(folder),
            [new(archived.Thread, 1, [new("/dir", "generation")], true)], ["unrelated warning"], false, [new("/provider", "hash")]);
        MediaLibraryEntry added = folder with { FolderItemId = "added", Sha256 = null };
        MediaLibraryEntry[] replacement = [folder, added];
        MediaLibraryIndexBuilder.WithFolderSources(previous, replacement);
        long start = GC.GetAllocatedBytesForCurrentThread();
        MediaLibrarySnapshot next = MediaLibraryIndexBuilder.WithFolderSources(previous, replacement)!;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.InRange(bytes, count * IntPtr.Size, count * IntPtr.Size + 4096L);
        Assert.Equal(count, next.Entries.Count);
        Assert.Same(archived, next.Entries[count - 3]);
        Assert.Same(folder, next.Entries[count - 2]);
        Assert.Same(added, next.Entries[^1]);
        replacement[1] = folder;
        Assert.Same(added, next.Entries[^1]);
        Assert.Throws<NotSupportedException>(() => ((IList<MediaLibraryEntry>)next.Entries)[0] = added);
        Assert.Equal(previous.Threads, next.Threads);
        Assert.Equal(previous.Warnings, next.Warnings);
        Assert.Equal(previous.ProviderManifests, next.ProviderManifests);
        Assert.Equal(previous.Complete, next.Complete);
    }

    [Fact]
    public void AFolderHashPatchesOneEntryOfTheProjectionAndTheIndex()
    {
        using FolderFixture fixture = new();
        (_, FolderSourceItem[] items) = fixture.Synthetic(FolderSourceItemList.SegmentSize + 50);
        FolderSourceProjectionCache cache = new();
        FolderSourceCatalogSnapshot first = fixture.Catalog.Read();
        IReadOnlyList<MediaLibraryEntry> projected = cache.EntriesOf(first);
        Assert.Equal(first.Items.Count, cache.LastProjected);
        Assert.Equal(FolderSourceProjection.EntriesOf(first), projected);

        MediaLibraryEntry archived = new(new ResourceId("s", "b", "1"), "T", 1, FolderNow, FolderNow, "1", 1, null, 0, null, "/dir", "a1",
            new string('a', 64), 1, "m", "original", "x.png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibrarySnapshot index = new([archived, .. projected], [], [], true);

        fixture.Hash(items[7]);
        FolderSourceCatalogSnapshot second = fixture.Catalog.Read();
        IReadOnlyList<MediaLibraryEntry> patched = cache.EntriesOf(second);

        Assert.Equal(1, cache.LastProjected);
        Assert.Equal(FolderSourceProjection.EntriesOf(second), patched);
        HashSet<MediaLibraryEntry> earlier = new(projected, ReferenceEqualityComparer.Instance);
        Assert.Equal(first.Items.Count - 1, patched.Count(earlier.Contains));
        MediaLibrarySnapshot next = MediaLibraryIndexBuilder.WithFolderSources(index, patched)!;
        Assert.Same(archived, next.Entries[0]);
        Assert.Equal([archived, .. patched], next.Entries);
        Assert.Single(next.Entries, entry => entry.FolderItemId != null && entry.Sha256 != null);
        // Nothing new: the same index instance, so the page has nothing to present.
        Assert.Same(next, MediaLibraryIndexBuilder.WithFolderSources(next, cache.EntriesOf(second)));
        Assert.Equal(0, cache.LastProjected);
        // An index that kept stale folder files because its catalog was unreadable is only replaced by a full build.
        MediaLibrarySnapshot stale = new(index.Entries, [], [MediaLibraryIndexBuilder.FolderCatalogWarning], false);
        Assert.Null(MediaLibraryIndexBuilder.WithFolderSources(stale, patched));
        // A renamed source names every entry anew.
        fixture.Catalog.RenameRoot(items[0].RootId, "renamed");
        Assert.All(cache.EntriesOf(fixture.Catalog.Read()), entry => Assert.Equal("renamed", entry.ThreadTitle));
        Assert.Equal(first.Items.Count, cache.LastProjected);
    }
}
