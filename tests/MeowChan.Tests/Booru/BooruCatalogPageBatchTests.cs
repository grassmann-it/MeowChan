using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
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
        List<BooruPostKey> notifications = new();
        store.WatcherFindingsChanged += notifications.Add;

        BooruCatalogPageBatch batch = store.BeginPageBatch();
        for (int id = 100; id < 120; id++)
            store.RecordObservation(Post(id.ToString()), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
                _ => BooruOriginalIntent.Requested, default, batch);

        // Neither readers nor change subscribers see uncommitted records.
        Assert.Empty(store.Read().Posts);
        Assert.Null(store.TryGetPost("danbooru", "105"));
        Assert.Empty(notifications);
        Assert.Equal(writes, store.Counters.Writes);
        Assert.Equal(before, File.ReadAllBytes(store.FilePath));

        Assert.True(store.CommitPageBatch(batch, admission: null));
        Assert.Equal(writes + 1, store.Counters.Writes);
        Assert.Equal(20, notifications.Count);
        Assert.Equal(20, notifications.Distinct().Count());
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
    public void AnUnrelatedWriteCannotPublishThePageAndIsPreservedByItsCommit()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat", null, default, batch);
        store.UpsertPost(Post("900"), ContractTime);
        BooruCatalogStore reopened = new(directory.Path, lease);
        Assert.Equal("900", Assert.Single(reopened.Read().Posts).PostId);
        Assert.Null(store.TryGetPost("danbooru", "100"));
        long writes = store.Counters.Writes;

        Assert.True(store.CommitPageBatch(batch, admission: null));
        Assert.Equal(writes + 1, store.Counters.Writes);
        Assert.Equal(new[] { "100", "900" }, reopened.Read().Posts.Select(post => post.PostId).Order());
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
    public void CancellationAtTheReplacementBoundaryLeavesTheCatalogUnchanged()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        using System.Threading.CancellationTokenSource cancel = new();
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        byte[] before = File.ReadAllBytes(store.FilePath);
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
            _ => BooruOriginalIntent.Requested, default, batch);
        store.BeforeAdmittedMutationForTests = _ => cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => store.CommitPageBatch(batch, null, cancel.Token));
        Assert.Empty(store.Read().Posts);
        Assert.Equal(before, File.ReadAllBytes(store.FilePath));
    }

    [Fact]
    public void AWatcherPausedBeforePublicationCannotPublishEvenBeforeItsTokenIsCancelled()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        BooruWatcherRecord watcher = store.UpsertWatcher(new("w1", "danbooru", "cat", "Checking", ContractTime,
            NextPage: 1, CheckStartHighWaterMarkCaptured: true, ResumeState: "Active", PageSize: 20, PageBudget: 5));
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
            _ => BooruOriginalIntent.Requested, default, batch);
        store.UpsertWatcher(watcher with { State = "Paused", ResumeState = "Paused" });

        Assert.Throws<BooruCatalogStore.PagePublicationCancelledException>(() =>
            store.CommitPageBatch(batch, admission: null, checkingWatcherId: watcher.WatcherId));
        Assert.Empty(store.Read().Posts);
        Assert.Equal("Paused", Assert.Single(store.Read().Watchers).State);
    }

    [Fact]
    public void AnUnrelatedFailedWriteDoesNotDiscardThePrivatePage()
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

        Assert.Null(store.TryGetPost("danbooru", "100"));
        Assert.True(store.CommitPageBatch(batch, admission: null));
        Assert.Equal("100", Assert.Single(store.Read().Posts).PostId);
    }

    [Fact]
    public void AChangedInputPostRejectsTheWholePageWithoutOverwritingCancellation()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new("w1", "danbooru", "cat", "Active", ContractTime));
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.OneShot, null, null,
            _ => BooruOriginalIntent.Requested);
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("101"), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
            _ => BooruOriginalIntent.Requested, default, batch);
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat", null, default, batch);
        BooruCatalogStore other = new(directory.Path, lease);
        other.SetOriginalIntent("danbooru", "100", BooruOriginalIntent.Cancelled);
        byte[] cancelled = File.ReadAllBytes(store.FilePath);

        Assert.Throws<IOException>(() => store.CommitPageBatch(batch, admission: null));
        Assert.Equal(cancelled, File.ReadAllBytes(store.FilePath));
        BooruPostRecord post = Assert.Single(store.Read().Posts);
        Assert.Equal(BooruOriginalIntent.Cancelled, post.OriginalIntent);
        Assert.Equal(BooruFindingKind.OneShot, Assert.Single(post.Findings).Kind);
    }

    [Fact]
    public void APageStagedWithoutAnExistingCatalogStillRequiresAnExplicitCommit()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        BooruCatalogPageBatch batch = store.BeginPageBatch();
        store.RecordObservation(Post("100"), ContractTime, BooruFindingKind.Watcher, "w1", "cat",
            _ => BooruOriginalIntent.Requested, default, batch);

        Assert.False(File.Exists(store.FilePath));
        Assert.Empty(store.Read().Posts);
        Assert.True(store.CommitPageBatch(batch, admission: null));
        Assert.True(Assert.Single(store.Read().Posts).HasPendingOriginal);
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
