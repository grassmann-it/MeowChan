using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed partial class BooruOriginalWithdrawalTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly byte[] Image = [0xff, 0xd8, 0xff, 1, 2, 3, 4];
    private static readonly byte[] ReplacementImage = [0xff, 0xd8, 0xff, 9, 8, 7, 6];

    [Theory]
    [InlineData("e621", true)]
    [InlineData("e621", false)]
    [InlineData("e926", true)]
    [InlineData("e926", false)]
    public async Task SinglePostWithdrawalRetiresFailedOriginalAcrossRetryAndRestart(string source, bool deleted)
    {
        using TempDirectory root = new();
        using Cdn cdn = new() { Fail = true };
        BooruPostKey key = BooruPostKey.FromLegacy(source, "42");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.Equal(BooruOriginalDownloadState.DownloadFailed, target.Originals.Snapshot()["42"].State);
            Assert.True(first.Catalog.TryGetPost(key)!.HasPendingOriginal);

            // A partial reply without a media observation has no authority over the stored URL.
            target.Answer = new(target.Answer.Id, BooruFieldPresence.None);
            Assert.Null((await target.AddAsync()).Status);
            Assert.True(first.Catalog.TryGetPost(key)!.HasPendingOriginal);
            target.SetWithdrawal(deleted);
            target.AllowContent = false;
            Assert.Null((await target.AddAsync()).Status);
            AssertWithdrawn(first, key);
            target.AllowContent = true;
            Assert.Equal(BooruLoadStatus.Restricted, (await target.Port.RetryOriginalAsync("42", default)).Status);
            Assert.Single(cdn.Requests);
        }

        cdn.Fail = false;
        await using Session reopened = new(root.Path);
        using Source again = new(reopened, key, cdn);
        AssertWithdrawn(reopened, key);
        Assert.Empty(await again.Originals.RecoverPendingAsync());
        Assert.Equal(BooruLoadStatus.Restricted, (await again.Port.RetryOriginalAsync("42", default)).Status);
        await reopened.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        Assert.Equal(again.Url, Assert.Single(cdn.Requests));
    }

    [Theory]
    [InlineData("e621", "e926", "default", true)]
    [InlineData("e926", "e621", "default", false)]
    [InlineData("e621", "e621", "second-instance", false)]
    public async Task WithdrawalWhileCdnIsInFlightBlocksOnlyThatOriginal(string source, string siblingSource,
        string siblingInstance, bool deleted)
    {
        using TempDirectory root = new();
        using Cdn held = new() { Hold = true, IgnoreCancel = true };
        using Cdn other = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy(source, "42"), held);
        using Source sibling = new(session, new(siblingSource, siblingInstance, "42"), other);
        Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
        try
        {
            await held.Entered.Task.WaitAsync(Deadline);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync("43")).Status);
            Assert.Equal(AdmissionStatus.Added, (await sibling.AddAsync()).Status);
            target.SetWithdrawal(deleted);
            Assert.Null((await target.AddAsync()).Status);
            AssertWithdrawn(session, target.Key);
            Assert.Equal(BooruLocalState.Unavailable, (await target.Port.GetLocalStatesAsync(["42"], default))["42"]);
        }
        finally { held.Release.TrySetResult(); }
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);

        Assert.Equal(BooruOriginalDownloadState.Unavailable, target.Originals.Snapshot()["42"].State);
        AssertWithdrawn(session, target.Key);
        BooruPostRecord linked = session.Catalog.TryGetPost(sibling.Key)!;
        Assert.Equal(BooruOriginalIntent.Linked, linked.OriginalIntent);
        Assert.NotNull(linked.LocalAssetId);
        Assert.Equal(Image, File.ReadAllBytes(linked.LocalPath!));
        Assert.Equal(sibling.Url, Assert.Single(linked.Post.Media).Url);
        BooruPostRecord otherPost = session.Catalog.TryGetPost(target.Key with { PostId = "43" })!;
        Assert.Equal(BooruOriginalIntent.Linked, otherPost.OriginalIntent);
        Assert.Equal(Image, File.ReadAllBytes(otherPost.LocalPath!));
        Assert.Equal(new[] { target.Url, target.UrlFor("43") }, held.Requests.ToArray());
        Assert.Equal(sibling.Url, Assert.Single(other.Requests));
        string[] published = [linked.LocalPath!, otherPost.LocalPath!];
        Assert.Equal(published.Order(StringComparer.Ordinal),
            Directory.GetFiles(session.Media, "*.jpg", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        var manifests = published.Select(path => Path.Combine(Path.GetDirectoryName(path)!, MediaStore.ManifestFileName));
        Assert.Equal(manifests.Order(StringComparer.Ordinal),
            Directory.GetFiles(session.Media, MediaStore.ManifestFileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal));

        // Reading the sibling later can retract its provider URL while preserving its prior local receipt.
        sibling.SetWithdrawal(deleted: true);
        await sibling.ReadInWorkbenchAsync();
        BooruPostRecord priorSuccess = session.Catalog.TryGetPost(sibling.Key)!;
        Assert.Null(Assert.Single(priorSuccess.Post.Media).Url);
        Assert.Equal((BooruOriginalIntent.Linked, linked.LocalAssetId, linked.LocalPath),
            (priorSuccess.OriginalIntent, priorSuccess.LocalAssetId, priorSuccess.LocalPath));
    }

    [Fact]
    public async Task WithdrawalAfterFileCommitBeforeCatalogLinkRejectsTheLateReceipt()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn);
        await session.Queue.SetPausedAsync(true);
        Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
        TaskCompletionSource linking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseLink = new();
        target.Originals.LinkingForTests = (_, _) =>
        {
            linking.TrySetResult();
            if (!releaseLink.Wait(Deadline)) throw new TimeoutException("Timed out waiting for the withdrawal.");
        };
        try
        {
            await session.Queue.SetPausedAsync(false);
            await linking.Task.WaitAsync(Deadline);
            Assert.Single(Directory.GetFiles(session.Media, MediaStore.ManifestFileName, SearchOption.AllDirectories));
            target.SetWithdrawal(deleted: false);
            Assert.Null((await target.AddAsync()).Status);
        }
        finally { releaseLink.Set(); }
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        AssertWithdrawn(session, target.Key);
        Assert.Equal(BooruOriginalDownloadState.Unavailable, target.Originals.Snapshot()["42"].State);
        Assert.Empty(await target.Originals.RecoverPendingAsync());
        Assert.Single(cdn.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithdrawalBeforeFirstDownloadBlocksTheRestoredTabAndAllowsFreshApproval(bool deleted)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = new("e621", "second-instance", "42");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn);
            using BooruSearchModel search = target.Workbench();
            BooruSearchTabs tabs = new(search);

            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            await BooruTestSupport.WaitAsync(() => search.View.Rows is [{ CanLoad: true }], "the original to become loadable");
            BooruPostView stalePost = Assert.Single(search.View.Rows).Post;
            Assert.Null(first.Catalog.TryGetPost(key));
            Assert.True(tabs.Add(copyCurrent: false) > 0);
            target.SetWithdrawal(deleted);
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Equal(BooruSearchStatus.Results, search.View.Status);
            AssertWithdrawn(first, key);
            Assert.Empty(first.Catalog.TryGetPost(key)!.Findings);
            Assert.True(tabs.Select(BooruSearchTabs.PrimaryId));
            Assert.Equal(BooruLoadStatus.Restricted,
                (await target.Port.LoadOriginalAsync(stalePost, BooruLoadOrigin.Search, default).WaitAsync(Deadline)).Status);
            Assert.Equal(BooruLoadStatus.NoOriginal,
                (await target.Port.RetryOriginalAsync(stalePost, BooruLoadOrigin.Search, null, default).WaitAsync(Deadline)).Status);
            AssertWithdrawn(first, key);
            Assert.Empty(first.Catalog.TryGetPost(key)!.Findings);
            first.Tabs.Write(tabs.CaptureTargets());
        }

        await using Session session = new(root.Path);
        using Source reopened = new(session, key, cdn);
        using BooruSearchModel restored = reopened.Workbench();
        BooruSearchTabs reopenedTabs = new(restored);
        reopenedTabs.RestoreTargets(Assert.IsType<BooruSearchTabState>(await session.Tabs.RestoreAsync().WaitAsync(Deadline)));
        await restored.RefreshLocalStatesAsync().WaitAsync(Deadline);
        BooruResultRowView oldRow = Assert.Single(restored.View.Rows);
        Assert.Equal(reopened.Url, oldRow.Post.Original?.Url?.AbsoluteUri);
        Assert.Equal(0L, oldRow.Post.ObservationStamp);
        Assert.Equal(BooruLocalState.Unavailable, oldRow.LocalState);
        Assert.False(oldRow.CanLoad);
        Assert.False(oldRow.CanRetry);
        await restored.RetryOriginalAsync("42", BooruResultTarget.From(restored.View, oldRow)).WaitAsync(Deadline);
        Assert.Equal(BooruRowLoad.Restricted, Assert.Single(restored.View.Rows).Load);

        Assert.Equal(BooruLoadStatus.Restricted,
            (await reopened.Port.LoadOriginalAsync(oldRow.Post, BooruLoadOrigin.Search, default).WaitAsync(Deadline)).Status);
        Assert.Equal(BooruLoadStatus.NoOriginal,
            (await reopened.Port.RetryOriginalAsync(oldRow.Post, BooruLoadOrigin.Search, null, default).WaitAsync(Deadline)).Status);
        Assert.Empty(await reopened.Originals.RecoverPendingAsync().WaitAsync(Deadline));
        AssertWithdrawn(session, key);
        Assert.Single(session.Catalog.Read().Posts);
        foreach (BooruPostKey other in new[] { key with { SourceId = "e926" }, key with { InstanceId = "default" } })
        {
            using Source sibling = new(session, other, cdn);
            BooruPostView cached = BooruPostView.From(sibling.Answer, other.InstanceId, cached: true);
            Assert.Equal(BooruLocalState.NotLoaded,
                (await sibling.Port.GetResultLocalStatesAsync([cached], default).WaitAsync(Deadline))["42"].State);
        }
        Assert.Empty(cdn.Requests);

        await BooruTestSupport.SearchAsync(restored, "42", BooruInputMode.Post).WaitAsync(Deadline);
        await BooruTestSupport.WaitAsync(() => restored.View.Rows is [{ CanLoad: true }], "the fresh original to become loadable");
        BooruResultRowView freshRow = Assert.Single(restored.View.Rows);
        await restored.LoadOriginalAsync("42", BooruResultTarget.From(restored.View, freshRow)).WaitAsync(Deadline);
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        BooruPostRecord linked = session.Catalog.TryGetPost(key)!;
        Assert.Equal(BooruOriginalIntent.Linked, linked.OriginalIntent);
        Assert.Equal(Image, File.ReadAllBytes(linked.LocalPath!));
        Assert.Equal(BooruLoadStatus.Restricted,
            (await reopened.Port.LoadOriginalAsync(oldRow.Post, BooruLoadOrigin.Search, default).WaitAsync(Deadline)).Status);
        Assert.Equal(reopened.Url, Assert.Single(cdn.Requests));
    }

    [Fact]
    public async Task TagSearchWithdrawalRetiresAnAcceptedOriginalBeforePublishingResults()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy("yandere", "42"), cdn);
        using BooruSearchModel search = target.Workbench();
        await session.Queue.SetPausedAsync(true);
        Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
        Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);

        BooruPost original = target.Answer;
        // A partial response with no Media observation must not revoke the pending claim.
        target.Answer = new(original.Id, BooruFieldPresence.None);
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        Assert.Equal(BooruSearchStatus.Results, search.View.Status);
        Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);

        // Moebooru can report status=deleted while still supplying the old file URL.
        target.Answer = original with { Fields = original.Fields | BooruFieldPresence.IsDeleted, IsDeleted = true };
        target.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            new(query, page, [BooruPostView.From(target.Answer, "second-instance")], true)));
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        Assert.Equal("page_binding", search.View.Code);
        Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);

        target.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            new(query, page, [BooruPostView.From(target.Answer), BooruPostView.From(target.Available("43"))], true)));
        BooruPostRecord? atPublication = null;
        search.Changed += () =>
        {
            if (search.View.Status == BooruSearchStatus.Results)
                atPublication ??= session.Catalog.TryGetPost(target.Key);
        };
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        Assert.Equal(BooruSearchStatus.Results, search.View.Status);
        Assert.Equal(BooruOriginalIntent.Unavailable, atPublication?.OriginalIntent);
        AssertWithdrawn(session, target.Key);
        Assert.Single(session.Catalog.Read().Posts);
        Assert.Single(session.Catalog.TryGetPost(target.Key)!.Findings);

        await session.Queue.SetPausedAsync(false);
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        AssertWithdrawn(session, target.Key);
        Assert.Empty(cdn.Requests);
        Assert.Empty(await target.Originals.RecoverPendingAsync().WaitAsync(Deadline));
    }

    [Fact]
    public async Task OnlyConfirmedAbsenceForTheRequestedPostRetiresItsAcceptedOriginalAcrossRestart()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = new("szurubooru.booru.example", "second-instance", "42");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn);
            using BooruSearchModel search = target.Workbench();
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            BooruPostRecord accepted = first.Catalog.TryGetPost(key)!;
            Assert.NotNull(accepted.OriginalOutputRoot);
            Assert.NotNull(accepted.OriginalOutputVolume);

            var failure = new BooruPostFailure(target.Answer.Id, new FailureDetail("not-found", "ambiguous response", 404));
            target.Search.OnPost = (_, _) => Task.FromResult(BooruSdkMapper.Map(failure));
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Equal(BooruSearchStatus.NotFound, search.View.Status);
            Assert.True(first.Catalog.TryGetPost(key)!.HasPendingOriginal);

            var otherPost = new BooruPostNotFound(new(key.SourceId, "43"), 404);
            target.Search.OnPost = (_, _) => Task.FromResult(BooruSdkMapper.Map(otherPost));
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            BooruPostRecord unchanged = Assert.Single(first.Catalog.Read().Posts);
            Assert.True(unchanged.HasPendingOriginal);
            Assert.Equal(accepted.OriginalOutputRoot, unchanged.OriginalOutputRoot);
            Assert.Equal(accepted.OriginalOutputVolume, unchanged.OriginalOutputVolume);

            var confirmed = new BooruPostNotFound(target.Answer.Id, 404);
            target.Search.OnPost = (_, _) => Task.FromResult(BooruSdkMapper.Map(confirmed));
            BooruOriginalIntent? atPublication = null;
            search.Changed += () =>
            {
                if (search.View.Status == BooruSearchStatus.NotFound)
                    atPublication ??= first.Catalog.TryGetPost(key)?.OriginalIntent;
            };
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Equal(BooruSearchStatus.NotFound, search.View.Status);
            Assert.Equal(BooruOriginalIntent.Unavailable, atPublication);
            AssertWithdrawn(first, key);
        }

        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn);
        AssertWithdrawn(reopened, key);
        Assert.Empty(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline));
        Assert.Empty(cdn.Requests);
    }

    [Fact]
    public async Task DownloadAllPersistsADeletionBeforeCountingThePostWithoutOriginal()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = BooruPostKey.FromLegacy("yandere", "42");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn);
            using BooruSearchModel search = target.Workbench();
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
            Assert.True(first.Catalog.TryGetPost(key)!.HasPendingOriginal);

            target.Answer = target.Answer with
            {
                Fields = target.Answer.Fields | BooruFieldPresence.IsDeleted,
                IsDeleted = true
            };
            BooruOriginalIntent? atPublication = null;
            search.Changed += () =>
            {
                if (search.Bulk.NoOriginal == 1)
                    atPublication ??= first.Catalog.TryGetPost(key)?.OriginalIntent;
            };
            await search.DownloadAllAsync().WaitAsync(Deadline);
            Assert.Equal((BooruBulkEnd.SourceEnd, 1, 0), (search.Bulk.End, search.Bulk.NoOriginal, search.Bulk.Queued));
            Assert.Equal(BooruOriginalIntent.Unavailable, atPublication);
            AssertWithdrawn(first, key);
            Assert.Single(first.Catalog.TryGetPost(key)!.Findings);
        }

        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn);
        AssertWithdrawn(reopened, key);
        Assert.Empty(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline));
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StricterSourceRatingBlocksAnAcceptedOriginalAndSurvivesRestart(bool inFlight)
    {
        using TempDirectory root = new();
        using Cdn cdn = new() { Hold = inFlight, IgnoreCancel = true };
        BooruPostKey key = BooruPostKey.FromLegacy("szurubooru.booru.example", "42");
        BooruContentSettings settings = new(BooruPostClaimRating.General, "", []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
        BooruPost original;
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            original = target.Answer with
            {
                Fields = target.Answer.Fields | BooruFieldPresence.Rating,
                Rating = BooruRating.General,
                RawRating = "safe"
            };
            target.Answer = original;
            if (!inFlight) await first.Queue.SetPausedAsync(true);
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            BooruPostView older = Assert.Single(search.View.Rows).Post;
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            try
            {
                if (inFlight) await cdn.Entered.Task.WaitAsync(Deadline);
                BooruPostRecord accepted = first.Catalog.TryGetPost(key)!;
                Assert.NotNull(accepted.OriginalOutputRoot);
                Assert.NotNull(accepted.OriginalOutputVolume);
                target.Answer = original with { Rating = BooruRating.Explicit, RawRating = "unsafe" };
                BooruPostClaimRating? atPublication = null;
                search.Changed += () =>
                {
                    if (search.View.HiddenPosts.Length == 1)
                        atPublication ??= first.Catalog.TryGetPost(key)?.Post.Rating;
                };
                await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
                Assert.Empty(search.View.Rows);
                Assert.Single(search.View.HiddenPosts);
                Assert.Equal(BooruPostClaimRating.Explicit, atPublication);
                BooruPostRecord updated = first.Catalog.TryGetPost(key)!;
                Assert.True(updated.HasPendingOriginal);
                Assert.Equal(accepted.OriginalOutputRoot, updated.OriginalOutputRoot);
                Assert.Equal(accepted.OriginalOutputVolume, updated.OriginalOutputVolume);
                Assert.Equal(target.Url, Assert.Single(updated.Post.Media).Url);
                Assert.Single(updated.Findings);
                Assert.Equal(BooruCodes.ContentBlocked, (await target.Port.LoadOriginalAsync(older, BooruLoadOrigin.Search,
                    default).WaitAsync(Deadline)).Code);
            }
            finally { cdn.Release.TrySetResult(); }
            if (!inFlight) await first.Queue.SetPausedAsync(false);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.Equal(BooruOriginalDownloadState.ContentBlocked, target.Originals.Snapshot()["42"].State);
            Assert.Null(first.Catalog.TryGetPost(key)!.LocalAssetId);
            if (Directory.Exists(first.Media))
            {
                Assert.Empty(Directory.GetFiles(first.Media, "*.jpg", SearchOption.AllDirectories));
                Assert.Empty(Directory.GetFiles(first.Media, MediaStore.ManifestFileName, SearchOption.AllDirectories));
            }
        }

        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn, content);
        Assert.Equal("unsafe", reopened.Catalog.TryGetPost(key)!.Post.RawRating);
        BooruPostView cached = BooruPostView.From(original, key.InstanceId, cached: true);
        Assert.Equal(BooruCodes.ContentBlocked, (await restarted.Port.LoadOriginalAsync(cached, BooruLoadOrigin.Search,
            default).WaitAsync(Deadline)).Code);
        BooruOriginalAdmission recovered = Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline));
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, recovered.Status);
        Assert.Null(reopened.Catalog.TryGetPost(key)!.LocalAssetId);
        Assert.Equal(inFlight ? 1 : 0, cdn.Requests.Count);
    }

    [Fact]
    public async Task StaleOldTabDoesNotResetUnavailableOrReactivateWithdrawnOriginal()
    {
        using TempDirectory root = new();
        using Cdn cdn = new() { Hold = true };
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruPost staleRawPost;
        await using (Session session = new(root.Path))
        {
            using Source target = new(session, key, cdn);
            staleRawPost = target.Answer;
            using BooruSearchModel search = new(target.Services.Search, target.Port, target.Services.Previews, target.Services.Clock);
            BooruSearchTabs tabs = new(search);

            // Tab 1 captures a positive single-post result and starts downloading it.
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            await BooruTestSupport.WaitAsync(() => search.View.Rows is [{ CanLoad: true }], "the original to become loadable");
            BooruResultRowView tab1Row = Assert.Single(search.View.Rows);
            BooruPostView staleTab1Post = tab1Row.Post;
            await search.LoadOriginalAsync("42", BooruResultTarget.From(search.View, tab1Row)).WaitAsync(Deadline);
            try
            {
                await cdn.Entered.Task.WaitAsync(Deadline);
                // Tab 2 observes the withdrawal of post 42.
                int tab2 = tabs.Add(copyCurrent: false);
                Assert.True(tab2 > 0);
                target.SetWithdrawal(deleted: true);
                await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
                AssertWithdrawn(session, key);
            }
            finally { cdn.Release.TrySetResult(); }
            await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);

            // Switching back to Tab 1 must keep Unavailable instead of resetting it to NotLoaded.
            Assert.True(tabs.Select(BooruSearchTabs.PrimaryId));
            await search.RefreshLocalStatesAsync().WaitAsync(Deadline);
            BooruResultRowView refreshed = Assert.Single(search.View.Rows);
            Assert.Equal(BooruLocalState.Unavailable, refreshed.LocalState);
            Assert.False(refreshed.CanLoad);

            // Even a direct LoadOriginalAsync with the stale tab row must be rejected without touching the catalog.
            BooruLoadResult staleAttempt = await target.Port.LoadOriginalAsync(staleTab1Post, BooruLoadOrigin.Search, default).WaitAsync(Deadline);
            Assert.Equal(BooruLoadStatus.Restricted, staleAttempt.Status);
            await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
            AssertWithdrawn(session, key);
            Assert.Single(cdn.Requests);
            if (Directory.Exists(session.Media))
            {
                Assert.Empty(Directory.GetFiles(session.Media, "*.jpg", SearchOption.AllDirectories));
                Assert.Empty(Directory.GetFiles(session.Media, MediaStore.ManifestFileName, SearchOption.AllDirectories));
            }
        }

        // Across restart, a restored cached tab row (ObservationStamp == 0) must also stay Unavailable.
        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn);
        BooruPostView cachedPost = BooruPostView.From(staleRawPost, key.InstanceId, cached: true);
        var states = await restarted.Port.GetResultLocalStatesAsync([cachedPost], default).WaitAsync(Deadline);
        Assert.Equal(BooruLocalState.Unavailable, states["42"].State);
        Assert.Equal(BooruLoadStatus.Restricted,
            (await restarted.Port.LoadOriginalAsync(cachedPost, BooruLoadOrigin.Search, default).WaitAsync(Deadline)).Status);
        AssertWithdrawn(reopened, key);
        Assert.Single(cdn.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FreshApprovalWhileWithdrawnTransferIsStillInFlightQueuesAndLinksSuccessor(bool sameUrl)
    {
        using TempDirectory root = new();
        using Cdn cdn = new() { Hold = true, IgnoreCancel = true };
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        await using Session session = new(root.Path);
        using Source target = new(session, key, cdn);
        Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
        Task<BooruAddPostOutcome>? fresh = null;
        try
        {
            await cdn.Entered.Task.WaitAsync(Deadline);
            // Withdraw while the initial transfer is still in flight (holding the old HTTP response).
            target.SetWithdrawal(deleted: false);
            Assert.Null((await target.AddAsync()).Status);
            AssertWithdrawn(session, key);
            Assert.Equal(1, target.Originals.ActiveCount);

            // Re-approve post 42 (either with the exact same URL or a replacement URL) while the old owner is still active.
            cdn.Hold = false;
            if (sameUrl)
                target.SetAvailable(target.Url, Image);
            else
            {
                cdn.ReplacementBody = ReplacementImage;
                target.SetAvailable($"https://static1.{key.SourceId}.net/42-fresh.jpg", ReplacementImage);
            }

            fresh = target.AddAsync();
            // Release the retiring withdrawn owner's held HTTP response; it must not publish or swallow the fresh claim.
            cdn.Release.TrySetResult();
            BooruAddPostOutcome outcome = await fresh;
            Assert.Equal(AdmissionStatus.Added, outcome.Status);
        }
        finally { cdn.Release.TrySetResult(); }

        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        BooruPostRecord linked = session.Catalog.TryGetPost(key)!;
        Assert.Equal(BooruOriginalIntent.Linked, linked.OriginalIntent);
        Assert.NotNull(linked.LocalAssetId);
        Assert.Equal(sameUrl ? Image : ReplacementImage, File.ReadAllBytes(linked.LocalPath!));
        Assert.Equal(BooruOriginalDownloadState.Linked, target.Originals.Snapshot()["42"].State);
        Assert.Equal(2, cdn.Requests.Count);
    }

    private static void AssertWithdrawn(Session session, BooruPostKey key)
    {
        BooruPostRecord stored = session.Catalog.TryGetPost(key)!;
        Assert.True(stored.OriginalWasWithdrawn);
        Assert.Equal(BooruOriginalIntent.Unavailable, stored.OriginalIntent);
        Assert.DoesNotContain(stored.Post.Media, m => m.Role == BooruPostClaimMediaRole.Original && m.Url != null);
        Assert.Null(stored.LocalAssetId);
        Assert.Null(stored.LocalPath);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly ProfileLease _lease;
        internal Session(string root)
        {
            _lease = ProfileLease.Acquire(Path.Combine(root, "profile"));
            Media = Path.Combine(root, "media");
            Queue = new DownloadQueue(2, 1L << 30);
            Queue.ConfigureWorkState(new WorkStateStore(_lease.ProfileDirectory, _lease));
            Queue.BindProfileLease(_lease);
            Catalog = new BooruCatalogStore(_lease.ProfileDirectory, _lease);
            _lease.Admission.CompleteStartup();
        }
        internal string Media { get; }
        internal BooruSearchTabStore Tabs => new(_lease);
        internal BooruCatalogStore Catalog { get; }
        internal DownloadQueue Queue { get; }
        public async ValueTask DisposeAsync()
        {
            try { await Queue.DisposeAsync().AsTask().WaitAsync(Deadline); }
            finally { _lease.Dispose(); }
        }
    }

    private sealed class Source : IDisposable
    {
        private readonly HttpClient _client;
        internal Source(Session session, BooruPostKey key, Cdn cdn, BooruWorkspaceContent? content = null)
        {
            Key = key;
            string host = $"static1.{key.SourceId}.net";
            Answer = Available(key.PostId);
            _client = new HttpClient(cdn, disposeHandler: false);
            Originals = new(session.Queue, session.Catalog, session.Media, _client, [host],
                sourceId: key.SourceId, instanceId: key.InstanceId, allowsContent: post => AllowContent && content?.Allows(post) != false);
            Port = new(Originals, session.Catalog, key.SourceId, instanceId: key.InstanceId);
            Search = new()
            {
                ProviderId = key.SourceId, InstanceId = key.InstanceId,
                OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                    new(query, page, [BooruPostView.From(Answer, key.InstanceId)], true))),
                OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(
                    BooruPostView.From(id == key.PostId ? Answer : Available(id), key.InstanceId)))
            };
            BooruUiHarness ui = new();
            Services = new(Search, Port, ui.Watchers, ui.Previews) { Content = content };
        }
        internal BooruWorkbenchServices Services { get; }
        internal FakeBooruSearchPort Search { get; }
        internal BooruSearchModel Workbench() => new([new(Services.Search, Port, Services.Previews, Content: Services.Content)], Services.Clock);
        internal bool AllowContent { get; set; } = true;
        internal BooruPostKey Key { get; }
        internal string Url => UrlFor(Key.PostId);
        internal string UrlFor(string id) => $"https://static1.{Key.SourceId}.net/{id}.jpg";
        internal BooruPost Available(string id) => new(new(Key.SourceId, id), BooruFieldPresence.Media,
            Media: [new(BooruMediaRole.Original, new Uri(UrlFor(id)), ".jpg", Image.Length,
                ExpectedMd5: Convert.ToBase64String(MD5.HashData(Image)))]);

        internal BooruPost Answer { get; set; }
        internal BooruOriginalQueue Originals { get; }
        internal BooruOriginalQueuePort Port { get; }
        internal Task<BooruAddPostOutcome> AddAsync(string? id = null) =>
            BooruAddUrl.LoadPostAsync(Services, id ?? Key.PostId, default).WaitAsync(Deadline);
        internal async Task ReadInWorkbenchAsync()
        {
            using BooruSearchModel search = new(Services.Search, Port, Services.Previews, Services.Clock);
            await BooruTestSupport.SearchAsync(search, Key.PostId, BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Equal(BooruSearchStatus.Results, search.View.Status);
        }

        internal void SetAvailable(string url, byte[] body) => Answer = new(Answer.Id, BooruFieldPresence.Media,
            Media: [new(BooruMediaRole.Original, new Uri(url), ".jpg", body.Length,
                ExpectedMd5: Convert.ToBase64String(MD5.HashData(body)))]);

        internal void SetWithdrawal(bool deleted) => Answer = deleted
            ? new(Answer.Id, BooruFieldPresence.IsDeleted, IsDeleted: true)
            : new(Answer.Id, BooruFieldPresence.Media, Media: [new(BooruMediaRole.Original, null)]);
        public void Dispose()
        {
            Port.Dispose();
            _client.Dispose();
        }
    }

    private sealed class Cdn : HttpMessageHandler
    {
        internal ConcurrentQueue<string> Requests { get; } = new();
        internal bool Fail { get; set; }
        internal bool Hold { get; set; }
        internal bool IgnoreCancel { get; init; }
        internal byte[]? ReplacementBody { get; set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Enqueue(request.RequestUri!.AbsoluteUri);
            Entered.TrySetResult();
            if (Hold && request.RequestUri.AbsolutePath == "/42.jpg")
            {
                if (IgnoreCancel) await Release.Task;
                else await Release.Task.WaitAsync(token);
            }
            byte[] body = request.RequestUri.AbsolutePath.Contains("fresh", StringComparison.Ordinal) && ReplacementBody != null
                ? ReplacementBody : Image;
            ByteArrayContent? content = new(body);
            try
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                HttpResponseMessage response = new(Fail ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = content };
                content = null;
                return response;
            }
            finally { content?.Dispose(); }
        }
    }
}
