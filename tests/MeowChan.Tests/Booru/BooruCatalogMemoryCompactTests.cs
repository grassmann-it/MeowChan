using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Tests.Booru;

public sealed class BooruCatalogMemoryCompactTests
{
    private static readonly DateTimeOffset Observed = new(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ColdLoadUsesSharedCompactTagTableInternedVocabularyAndCompactFindings()
    {
        using TempDirectory directory = new();
        string outputRoot = ProfileLease.NormalizeDirectory(Path.Combine(directory.Path, "downloads", "booru"));

        using (ProfileLease writerLease = ProfileLease.Acquire(directory.Path))
        {
            BooruCatalogStore writer = new(directory.Path, writerLease);
            writer.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed));
            for (int i = 1; i <= 5; i++)
            {
                string id = (1000 + i).ToString();
                BooruPostClaim claim = new(
                    "danbooru",
                    id,
                    BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags | BooruPostClaimPresence.Media,
                    PostUrl: $"https://danbooru.donmai.us/posts/{id}",
                    Rating: BooruPostClaimRating.General,
                    RawRating: "g",
                    Tags:
                    [
                        new BooruPostClaimTag("zebra_tag", BooruPostClaimTagCategory.General),
                        new BooruPostClaimTag("alpha_artist", BooruPostClaimTagCategory.Artist),
                        new BooruPostClaimTag("shared_name", i % 2 == 0 ? BooruPostClaimTagCategory.Character : BooruPostClaimTagCategory.General)
                    ],
                    Media:
                    [
                        new BooruPostClaimMedia(BooruPostClaimMediaRole.Original, $"https://cdn.donmai.us/original/{id}.jpg", Extension: ".jpg"),
                        new BooruPostClaimMedia(BooruPostClaimMediaRole.Preview, $"https://cdn.donmai.us/preview/{id}.jpg", Extension: ".jpg")
                    ]);
                writer.RecordObservation(claim, Observed.AddMinutes(i), BooruFindingKind.Watcher, "w-cat", "cat",
                    _ => new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, outputRoot));
            }
            // Also persist one post with empty tags/media/findings to verify singleton empty lists.
            writer.UpsertPost(new BooruPostClaim("danbooru", "9999", BooruPostClaimPresence.None), Observed);
        }

        byte[] beforeReloadBytes = File.ReadAllBytes(Path.Combine(directory.Path, BooruCatalogStore.FileName));

        using ProfileLease readerLease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore reader = new(directory.Path, readerLease);
        BooruCatalogSnapshot snapshot = reader.Read();

        BooruPostRecord first = Assert.IsType<BooruPostRecord>(snapshot.TryGetPost("danbooru", "1001"));
        BooruPostRecord second = Assert.IsType<BooruPostRecord>(snapshot.TryGetPost("danbooru", "1002"));
        BooruPostRecord empty = Assert.IsType<BooruPostRecord>(snapshot.TryGetPost("danbooru", "9999"));
        BooruWatcherRecord watcher = Assert.Single(snapshot.Watchers);

        // Compact tag arena: shared table, exact per-post order preserved, strictly read-only.
        BooruCompactTagList firstTags = Assert.IsType<BooruCompactTagList>(first.Post.Tags);
        BooruCompactTagList secondTags = Assert.IsType<BooruCompactTagList>(second.Post.Tags);
        Assert.Same(firstTags.Table, secondTags.Table);
        Assert.True(firstTags.Table.UsesCompactIndices);
        Assert.Equal(["zebra_tag", "alpha_artist", "shared_name"], firstTags.Select(t => t.Name));
        Assert.Same(firstTags[0], secondTags[0]);
        Assert.Same(firstTags[1], secondTags[1]);
        // Equal tag names in different categories still share the exact Name string.
        Assert.NotEqual(firstTags[2].Category, secondTags[2].Category);
        Assert.Same(firstTags[2].Name, secondTags[2].Name);
        Assert.Throws<NotSupportedException>(() => ((IList<BooruPostClaimTag>)firstTags)[0] = firstTags[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<BooruPostClaimTag>)firstTags).Add(firstTags[0]));

        // Empty collections reuse ReadOnlyCollection<T>.Empty singletons.
        Assert.Same(ReadOnlyCollection<BooruPostClaimTag>.Empty, empty.Post.Tags);
        Assert.Same(ReadOnlyCollection<BooruPostClaimMedia>.Empty, empty.Post.Media);
        Assert.Same(ReadOnlyCollection<BooruFinding>.Empty, empty.Findings);
        Assert.Same(ReadOnlyCollection<string>.Empty, watcher.KnownPostIds);

        // Interned low-cardinality strings share references across records, claims, media, findings and watchers.
        Assert.Same(watcher.SourceId, first.SourceId);
        Assert.Same(first.SourceId, first.Post.SourceId);
        Assert.Same(first.SourceId, second.SourceId);
        Assert.Same(first.PostId, first.Post.PostId);
        Assert.Same(first.Post.RawRating, second.Post.RawRating);
        Assert.Same(first.OriginalOutputRoot, second.OriginalOutputRoot);
        Assert.Same(first.Post.Media[0].Extension, first.Post.Media[1].Extension);
        Assert.Same(first.Post.Media[0].Extension, second.Post.Media[0].Extension);

        // Compact BooruFinding computes FindingId lazily while keeping exact value equality and JSON output.
        BooruFinding firstFinding = Assert.Single(first.Findings);
        BooruFinding secondFinding = Assert.Single(second.Findings);
        Assert.True(firstFinding.IsCompacted());
        Assert.Same(watcher.WatcherId, firstFinding.WatcherId);
        Assert.Same(watcher.Query, firstFinding.Query);
        Assert.Same(firstFinding.WatcherId, secondFinding.WatcherId);
        Assert.Same(firstFinding.Query, secondFinding.Query);

        string expectedFindingId = "danbooru|1001|Watcher|w-cat|cat";
        Assert.Equal(expectedFindingId, firstFinding.FindingId);
        BooruFinding uncompacted = new(expectedFindingId, BooruFindingKind.Watcher, "w-cat", "cat", firstFinding.FoundAtUtc);
        Assert.False(uncompacted.IsCompacted());
        Assert.Equal(uncompacted, firstFinding);
        Assert.Equal(firstFinding, uncompacted);
        Assert.Equal(uncompacted.GetHashCode(), firstFinding.GetHashCode());

        // Incremental mutation on an unrelated field preserves existing compact tag slices and interns new strings.
        BooruPostRecord linked = reader.LinkLocalAsset("danbooru", "1001", "asset-1001", Path.Combine(outputRoot, "1001.jpg"));
        Assert.Same(firstTags, linked.Post.Tags);

        // Appending a new post interns tags against the existing BooruTagTable without corrupting the earlier snapshot.
        BooruPostClaim addedClaim = new(
            new string("danbooru".ToCharArray()),
            "2000",
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General,
            RawRating: new string("g".ToCharArray()),
            Tags: [new BooruPostClaimTag(new string("zebra_tag".ToCharArray()), BooruPostClaimTagCategory.General)]);
        BooruPostRecord added = reader.UpsertPost(addedClaim, Observed.AddHours(1));
        Assert.Same(first.SourceId, added.SourceId);
        Assert.Same(first.Post.RawRating, added.Post.RawRating);
        Assert.Same(firstTags[0], added.Post.Tags[0]);
        Assert.Null(snapshot.TryGetPost("danbooru", "2000"));
        Assert.Equal("2000", reader.Read().TryGetPost("danbooru", "2000")?.PostId);

        // Page batch commits also share tags with the existing BooruTagTable and across posts within the batch.
        BooruCatalogPageBatch batch = reader.BeginPageBatch();
        BooruPostClaim batchPost1 = new(
            new string("danbooru".ToCharArray()), "2001", BooruPostClaimPresence.Tags,
            Tags:
            [
                new BooruPostClaimTag(new string("zebra_tag".ToCharArray()), BooruPostClaimTagCategory.General),
                new BooruPostClaimTag(new string("batch_only_tag".ToCharArray()), BooruPostClaimTagCategory.Meta)
            ]);
        BooruPostClaim batchPost2 = new(
            new string("danbooru".ToCharArray()), "2002", BooruPostClaimPresence.Tags,
            Tags:
            [
                new BooruPostClaimTag(new string("batch_only_tag".ToCharArray()), BooruPostClaimTagCategory.Meta)
            ]);
        reader.RecordObservation(batchPost1, Observed.AddHours(2), BooruFindingKind.Watcher, "w-cat", "cat", batch: batch);
        reader.RecordObservation(batchPost2, Observed.AddHours(2), BooruFindingKind.Watcher, "w-cat", "cat", batch: batch);
        Assert.True(reader.CommitPageBatch(batch, admission: null));
        BooruCatalogSnapshot afterBatch = reader.Read();
        BooruPostRecord staged1 = Assert.IsType<BooruPostRecord>(afterBatch.TryGetPost("danbooru", "2001"));
        BooruPostRecord staged2 = Assert.IsType<BooruPostRecord>(afterBatch.TryGetPost("danbooru", "2002"));
        Assert.Same(firstTags[0], staged1.Post.Tags[0]);
        Assert.Same(staged1.Post.Tags[1], staged2.Post.Tags[0]);

        // Re-serializing the untouched post set keeps findingId identical on disk.
        string reloadedJson = File.ReadAllText(Path.Combine(directory.Path, BooruCatalogStore.FileName));
        Assert.Contains("\"findingId\":\"danbooru|1001|Watcher|w-cat|cat\"", reloadedJson, StringComparison.Ordinal);
        Assert.True(beforeReloadBytes.Length > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompactFindingStillFailsClosedOnNullOrMismatchedFindingIdInJson(bool nullId)
    {
        using TempDirectory directory = new();
        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        {
            BooruCatalogStore store = new(directory.Path, lease);
            store.RecordObservation(new BooruPostClaim("danbooru", "42", BooruPostClaimPresence.None),
                Observed, BooruFindingKind.Search, null, "cat");
        }

        string path = Path.Combine(directory.Path, BooruCatalogStore.FileName);
        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        JsonObject finding = root["posts"]![0]!["findings"]![0]!.AsObject();
        finding["findingId"] = nullId ? null : JsonValue.Create("danbooru|42|Search||wrong");
        File.WriteAllText(path, root.ToJsonString());

        using ProfileLease reopened = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore storeAfterDamage = new(directory.Path, reopened);
        Assert.Throws<InvalidDataException>(() => storeAfterDamage.Read());
    }

    [Fact]
    public void FilteredUsageCacheRespectsContentFilterAndLocalRatingChanges()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);

        store.UpsertPost(new BooruPostClaim(
            "danbooru", "10",
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g",
            Tags: [new BooruPostClaimTag("cat", BooruPostClaimTagCategory.General)]), Observed);
        store.UpsertPost(new BooruPostClaim(
            "danbooru", "11",
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e",
            Tags: [new BooruPostClaimTag("cat", BooruPostClaimTagCategory.General)]), Observed);

        BooruContentFilter safeOnly = new(1, new BooruContentSettings(BooruPostClaimRating.General, "", []));
        BooruContentFilter allowAll = new(2, new BooruContentSettings(BooruPostClaimRating.Explicit, "", []));

        Assert.Equal(1, store.GetUsage(safeOnly).PostCount);
        Assert.Equal(1, store.GetUsage(safeOnly).PostCount);
        Assert.Equal(2, store.GetUsage(allowAll).PostCount);
        Assert.Equal(2, store.GetUsage().PostCount);

        // Changing post 10's rating must immediately invalidate the cached filtered count.
        store.UpsertPost(new BooruPostClaim(
            "danbooru", "10",
            BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e"), Observed.AddMinutes(1));
        Assert.Equal(0, store.GetUsage(safeOnly).PostCount);
        Assert.Equal(2, store.GetUsage(allowAll).PostCount);
    }
}
