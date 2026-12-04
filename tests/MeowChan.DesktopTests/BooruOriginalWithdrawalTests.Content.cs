using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed partial class BooruOriginalWithdrawalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task NewlyReportedBlockedTagPreventsTransferAndPublicationAcrossRestart(bool inFlight, bool restartWhilePaused)
    {
        using TempDirectory root = new();
        using Cdn cdn = new() { Hold = inFlight };
        BooruPostKey key = new("e621", "second-instance", "42");
        BooruWorkspaceContent content = GeneralOnly("blocked_tag");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            BooruPost original = GeneralPost(target);
            target.Answer = original;
            if (!inFlight) await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            BooruPostView older = BooruPostView.From(original, key.InstanceId);
            BooruPostRecord accepted = first.Catalog.TryGetPost(key)!;
            try
            {
                if (inFlight) await cdn.Entered.Task.WaitAsync(Deadline);
                target.Answer = original with { Tags = [new("blocked_tag", BooruTagCategory.General)] };
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.Empty(search.View.Rows);
                Assert.Single(search.View.HiddenPosts);

                // A later partial response omits Tags, while the rating is still General.
                target.Answer = new(original.Id, BooruFieldPresence.Rating, Rating: original.Rating, RawRating: original.RawRating);
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.Equal(BooruSearchStatus.Results, search.View.Status);
                BooruPostRecord updated = first.Catalog.TryGetPost(key)!;
                Assert.Equal(BooruPostClaimRating.General, updated.Post.Rating);
                Assert.Equal("blocked_tag", Assert.Single(updated.Post.Tags).Name);
                Assert.Equal((accepted.OriginalOutputRoot, accepted.OriginalOutputVolume, accepted.OriginalIntent),
                    (updated.OriginalOutputRoot, updated.OriginalOutputVolume, updated.OriginalIntent));
                Assert.Equal(BooruCodes.ContentBlocked, (await target.Port.LoadOriginalAsync(older, BooruLoadOrigin.Search,
                    default).WaitAsync(Deadline)).Code);
            }
            finally { cdn.Release.TrySetResult(); }
            if (!restartWhilePaused)
            {
                if (!inFlight) await first.Queue.SetPausedAsync(false);
                await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
                Assert.Equal(BooruOriginalDownloadState.ContentBlocked, target.Originals.Snapshot()["42"].State);
            }
            else Assert.Empty(cdn.Requests);
            AssertNoPublication(first, key);
        }

        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn, content);
        Assert.Equal("blocked_tag", Assert.Single(reopened.Catalog.TryGetPost(key)!.Post.Tags).Name);
        BooruOriginalAdmission recovered = Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline));
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, recovered.Status);
        AssertNoPublication(reopened, key);
        Assert.Equal(inFlight ? 1 : 0, cdn.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombinedTagAndScoreObservationBlocksAPausedOriginal(bool restart)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruWorkspaceContent content = GeneralOnly("cat score:<5");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            BooruPost general = GeneralPost(target);
            target.Answer = general with { Fields = general.Fields | BooruFieldPresence.Score,
                Tags = [new("dog", BooruTagCategory.General)], Score = 10 };
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            target.Answer = target.Answer with { Tags = general.Tags, Score = 3 };
            await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
            Assert.Empty(search.View.Rows);
            Assert.Equal(3, first.Catalog.TryGetPost(key)!.Post.Score);
            if (!restart)
            {
                await first.Queue.SetPausedAsync(false);
                await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
                Assert.Equal(BooruOriginalDownloadState.ContentBlocked, target.Originals.Snapshot()["42"].State);
            }
            AssertNoPublication(first, key);
        }
        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn, content);
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked,
            Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline)).Status);
        AssertNoPublication(reopened, key);
        Assert.Empty(cdn.Requests);
    }

    [Fact]
    public async Task NewExplicitRatingBlocksTheOlderSearchTabBeforeFirstOriginalRequest()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn, GeneralOnly());
        using BooruSearchModel search = target.Workbench();
        BooruSearchTabs tabs = new(search);
        BooruPost general = GeneralPost(target);
        target.Answer = general with
        {
            Media = [.. general.Media!, new(BooruMediaRole.Preview, new("https://static1.e621.net/42-preview.jpg"), ".jpg")]
        };
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        await BooruTestSupport.WaitAsync(() => search.View.Rows is [{ CanLoad: true, Preview: BooruPreviewState.Ready }],
            "the General result to become loadable with a preview");
        BooruPostView older = Assert.Single(search.View.Rows).Post;
        Assert.Null(session.Catalog.TryGetPost(target.Key));

        Assert.True(tabs.Add(copyCurrent: false) > 0);
        target.Answer = target.Answer with { Rating = BooruRating.Explicit, RawRating = "e" };
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        Assert.Empty(search.View.Rows);
        Assert.Single(search.View.HiddenPosts);

        Assert.True(tabs.Select(BooruSearchTabs.PrimaryId));
        Assert.Empty(search.View.Rows);
        Assert.Equal(older.Post.Id, Assert.Single(search.View.HiddenPosts));
        Assert.False(search.IsMediaAllowed(older));
        Assert.Equal(BooruCodes.ContentBlocked, (await target.Port.LoadOriginalAsync(older, BooruLoadOrigin.Search,
            default).WaitAsync(Deadline)).Code);
        Assert.Null(session.Catalog.TryGetPost(target.Key));
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewExplicitRatingInvalidatesAnAlreadyLinkedLocalPreviewAndSurvivesRestart(bool interruptWrite)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruWorkspaceContent content = GeneralOnly();
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            target.Answer = GeneralPost(target);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
            BooruPostRecord linked = first.Catalog.TryGetPost(key)!;
            Assert.NotNull(linked.LocalAssetId);

            var oldPreview = new LocalBooruPreviewPolicy(content, first.Catalog.Read, first.Catalog);
            Assert.Equal(BooruPreviewTreatment.Show, oldPreview.For(key));
            int ratingChanges = 0;
            first.Catalog.LocalRatingChanged += () => Interlocked.Increment(ref ratingChanges);
            target.Answer = new(target.Answer.Id, BooruFieldPresence.Rating, Rating: BooruRating.Explicit, RawRating: "e");
            if (interruptWrite)
            {
                first.Catalog.BeforeAdmittedMutationForTests = _ => throw new IOException("Catalog replacement interrupted.");
                try
                {
                    await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
                    Assert.Equal(BooruSearchStatus.Failed, search.View.Status);
                    Assert.Equal(BooruCodes.NotAdmitted, search.View.Code);
                    Assert.Equal(BooruPostClaimRating.General, first.Catalog.TryGetPost(key)!.Post.Rating);
                    Assert.Equal(BooruPreviewTreatment.Hide, oldPreview.For(key));
                    Assert.Equal(BooruPreviewTreatment.Hide,
                        new LocalBooruPreviewPolicy(content, first.Catalog.Read, first.Catalog).For(key));
                }
                finally { first.Catalog.BeforeAdmittedMutationForTests = null; }
            }
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Empty(search.View.Rows);
            Assert.Single(search.View.HiddenPosts);
            Assert.Equal(interruptWrite ? 3 : 1, Volatile.Read(ref ratingChanges));
            Assert.Equal(BooruPreviewTreatment.Hide, oldPreview.For(key));
            var refreshed = new LocalBooruPreviewPolicy(content, first.Catalog.Read, first.Catalog);
            Assert.Equal(BooruPreviewTreatment.Hide, refreshed.For(key));
            BooruPostRecord updated = first.Catalog.TryGetPost(key)!;
            Assert.Equal(BooruPostClaimRating.Explicit, updated.Post.Rating);
            Assert.Equal((linked.LocalAssetId, linked.LocalPath, linked.OriginalIntent),
                (updated.LocalAssetId, updated.LocalPath, updated.OriginalIntent));
        }

        await using Session reopened = new(root.Path);
        var afterRestart = new LocalBooruPreviewPolicy(content, reopened.Catalog.Read, reopened.Catalog);
        Assert.Equal(BooruPreviewTreatment.Hide, afterRestart.For(key));
        Assert.Single(cdn.Requests);
    }

    [Fact]
    public async Task DelayedWithdrawalFromOlderSearchCannotCancelANewerAcceptedOriginal()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn);
        using BooruSearchModel search = target.Workbench();
        await session.Queue.SetPausedAsync(true);
        BooruPostView older = BooruPostView.From(new(target.Answer.Id, BooruFieldPresence.IsDeleted, IsDeleted: true));
        TaskCompletionSource releasePage = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource pageWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Search.OnSearch = async (query, page, token) =>
        {
            pageWaiting.TrySetResult();
            await releasePage.Task.WaitAsync(token);
            return BooruCallResult<BooruResultPage>.Ok(new(query, page, [older], true));
        };
        Task searchTask = BooruTestSupport.SearchAsync(search, "cat");
        try
        {
            await pageWaiting.Task.WaitAsync(Deadline);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);
        }
        finally { releasePage.TrySetResult(); }
        await searchTask.WaitAsync(Deadline);
        Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);
        await session.Queue.SetPausedAsync(false);
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        Assert.Equal(BooruOriginalIntent.Linked, session.Catalog.TryGetPost(target.Key)!.OriginalIntent);
        Assert.Equal(target.Url, Assert.Single(cdn.Requests));
    }

    private static BooruPost GeneralPost(Source source) => source.Answer with
    {
        Fields = source.Answer.Fields | BooruFieldPresence.Rating | BooruFieldPresence.Tags,
        Rating = BooruRating.General,
        RawRating = "s",
        Tags = [new("cat", BooruTagCategory.General)]
    };

    private static BooruWorkspaceContent GeneralOnly(string blacklist = "")
    {
        BooruContentSettings settings = new(BooruPostClaimRating.General, blacklist, []);
        return new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
    }

    private static void AssertNoPublication(Session session, BooruPostKey key)
    {
        BooruPostRecord record = session.Catalog.TryGetPost(key)!;
        Assert.Null(record.LocalAssetId);
        Assert.Null(record.LocalPath);
        if (!Directory.Exists(session.Media)) return;
        Assert.Empty(Directory.GetFiles(session.Media, "*.jpg", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(session.Media, "*.part", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(session.Media, MediaStore.ManifestFileName, SearchOption.AllDirectories));
    }
}
