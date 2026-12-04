using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Tests.Booru;

/// <summary>P-066: page observations and intents are staged and committed in one compact catalog write.</summary>
public sealed partial class BooruCatalogStoreTests
{
    [Fact]
    public void StagedObservationsStayInMemoryUntilOneCompactPageCommit()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        byte[] before = File.ReadAllBytes(store.FilePath);
        long writes = store.Counters.Writes;

        BooruCatalogPageBatch batch = store.BeginPageBatch();
        for (int id = 100; id < 120; id++)
            store.RecordObservation(Post(id.ToString()), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
                _ => BooruOriginalIntent.Requested, default, batch);

        // Visible to readers, but nothing durable yet.
        Assert.Equal(20, store.Read().Posts.Count);
        Assert.Equal(BooruOriginalIntent.Requested, store.TryGetPost("danbooru", "105")!.OriginalIntent);
        Assert.Equal(writes, store.Counters.Writes);
        Assert.Equal(before, File.ReadAllBytes(store.FilePath));

        Assert.True(store.CommitPageBatch(batch, admission: null));
        Assert.Equal(writes + 1, store.Counters.Writes);
        byte[] committed = File.ReadAllBytes(store.FilePath);
        Assert.DoesNotContain((byte)'\n', committed);
        JsonNode root = JsonNode.Parse(committed)!;
        Assert.Equal(20, root["posts"]!.AsArray().Count);
        Assert.All(root["posts"]!.AsArray(), post =>
            Assert.Equal(nameof(BooruOriginalIntent.Requested), post!["originalIntent"]!.GetValue<string>()));

        // A fresh store (restart) finds every staged record.
        BooruCatalogStore reopened = new(directory.Path, lease);
        Assert.Equal(20, reopened.Read().Posts.Count(post => post.HasPendingOriginal));
        // A committed batch cannot take further records.
        Assert.Throws<InvalidOperationException>(() => store.RecordObservation(Post("200"), ContractTime,
            BooruFindingKind.Watcher, "w1", "cat", null, default, batch));
    }

    [Fact]
    public void ALaterWriteThatPublishedTheStagedRecordsLeavesNothingToCommit()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat", null, default, batch);
        // Another flow writes (e.g. a user cancel or a link): it serializes the staged record too.
        store.UpsertPost(Post("900"), ContractTime);
        long writes = store.Counters.Writes;

        Assert.False(store.CommitPageBatch(batch, admission: null));
        Assert.Equal(writes, store.Counters.Writes);
        Assert.NotNull(new BooruCatalogStore(directory.Path, lease).TryGetPost("danbooru", "100"));
    }

    [Fact]
    public void AFailedPageCommitDropsEveryStagedRecordAndKeepsTheDurableDocument()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        byte[] before = File.ReadAllBytes(store.FilePath);
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
            _ => BooruOriginalIntent.Requested, default, batch);
        store.BeforeAdmittedMutationForTests = _ => throw new IOException("disk");

        Assert.Throws<IOException>(() => store.CommitPageBatch(batch, admission: null));
        store.BeforeAdmittedMutationForTests = null;

        Assert.Null(store.TryGetPost("danbooru", "100"));
        Assert.Equal(before, File.ReadAllBytes(store.FilePath));
    }

    [Fact]
    public void AForeignFailedWriteThatDiscardedStagedRecordsFailsThePageCommit()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat", null, default, batch);
        store.BeforeAdmittedMutationForTests = _ => throw new IOException("disk");
        Assert.Throws<IOException>(() => store.UpsertPost(Post("900"), ContractTime));
        store.BeforeAdmittedMutationForTests = null;

        // The staged record vanished with the cache; the page must replay instead of reporting success.
        Assert.Throws<IOException>(() => store.CommitPageBatch(batch, admission: null));
        Assert.Null(store.TryGetPost("danbooru", "100"));
    }

    [Fact]
    public void AnIndentedLegacyCatalogReadsUnchangedAndItsFirstCommitIsCompact()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore writer = new(directory.Path, lease);
        writer.UpsertPost(Post("100"), ContractTime);
        writer.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        // Rewrite the document the way 1.1.x stored it.
        JsonNode legacy = JsonNode.Parse(File.ReadAllBytes(writer.FilePath))!;
        File.WriteAllText(writer.FilePath, legacy.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        Assert.Contains((byte)'\n', File.ReadAllBytes(writer.FilePath));

        BooruCatalogStore store = new(directory.Path, lease);
        BooruCatalogSnapshot loaded = store.Read();
        Assert.Equal("100", Assert.Single(loaded.Posts).PostId);
        Assert.Equal("w1", Assert.Single(loaded.Watchers).WatcherId);

        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("101"), ContractTime, BooruFindingKind.Watcher, "w1", "cat", null, default, batch);
        Assert.True(store.CommitPageBatch(batch, admission: null));
        Assert.DoesNotContain((byte)'\n', File.ReadAllBytes(store.FilePath));
        Assert.Equal(2, new BooruCatalogStore(directory.Path, lease).Read().Posts.Count);
    }

    [Fact]
    public void AnEmptyPageBatchCommitsNothing()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        long writes = store.Counters.Writes;
        Assert.False(store.CommitPageBatch(store.BeginPageBatch(), admission: null));
        Assert.Equal(writes, store.Counters.Writes);
    }
}
