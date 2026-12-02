using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Storage;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

public sealed partial class BooruOriginalQueueTests
{
    [Fact]
    public async Task TighteningWhileAnOriginalIsInFlightPreventsPublicationAndRetry()
    {
        using TempDirectory directory = new();
        using SemaphoreSlim response = new(0);
        using FakeCdn cdn = new() { Gate = response };
        using HttpClient client = new(cdn, disposeHandler: false);
        byte[] bytes = Bytes(6);
        BooruPostClaim post = Post("13", bytes, cdn) with { Rating = BooruPostClaimRating.Explicit, RawRating = "e" };
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.Explicit, "", []));
        await using Session session = new(directory.Path, cdn);
        BooruOriginalQueue originals = new(session.Queue, session.Catalog, session.OutputRoot, client,
            allowsContent: claim => Volatile.Read(ref filter).Evaluate(claim).IsAllowed);

        BooruOriginalAdmission admission = await originals.AdmitAsync(post, BooruFindingKind.OneShot);
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, admission.Status);
        try
        {
            await TestWait.UntilAsync(() => cdn.Requests.Count == 1);
            Volatile.Write(ref filter, new(2, new(BooruPostClaimRating.General, "", [])));
        }
        finally { response.Release(); }

        BooruOriginalDownloadOutcome outcome = await admission.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.ContentBlocked, outcome.State);
        BooruPostRecord stored = Assert.Single(session.Catalog.Read().Posts);
        Assert.Null(stored.LocalAssetId);
        Assert.Null(stored.LocalPath);
        Assert.Equal(BooruOriginalIntent.Requested, stored.OriginalIntent);
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, (await originals.RetryAsync("13")).Status);
        Assert.Equal(OriginalUrl("13"), Assert.Single(cdn.Requests));
        if (Directory.Exists(session.OutputRoot))
        {
            Assert.Empty(Directory.EnumerateFiles(session.OutputRoot, "*.png", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(session.OutputRoot, "*.part", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(session.OutputRoot, MediaStore.ManifestFileName, SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task TighteningAfterFileCommitBeforeCatalogLinkPreventsCatalogLink()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        byte[] bytes = Bytes(6);
        BooruPostClaim post = Post("14", bytes, cdn) with { Rating = BooruPostClaimRating.Explicit, RawRating = "e" };
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.Explicit, "", []));
        await using Session session = new(directory.Path, cdn);
        BooruOriginalQueue originals = new(session.Queue, session.Catalog, session.OutputRoot, client,
            allowsContent: claim => Volatile.Read(ref filter).Evaluate(claim).IsAllowed);
        TaskCompletionSource linking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseLink = new();
        originals.LinkingForTests = (_, _) =>
        {
            linking.TrySetResult();
            if (!releaseLink.Wait(TestWait.Timeout)) throw new TimeoutException("Timed out waiting for tightening.");
        };

        BooruOriginalAdmission admission = await originals.AdmitAsync(post, BooruFindingKind.OneShot);
        try
        {
            await linking.Task.WaitAsync(TestWait.Timeout);
            Volatile.Write(ref filter, new(2, new(BooruPostClaimRating.General, "", [])));
        }
        finally { releaseLink.Set(); }

        BooruOriginalDownloadOutcome outcome = await admission.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.ContentBlocked, outcome.State);
        BooruPostRecord stored = Assert.Single(session.Catalog.Read().Posts);
        Assert.Null(stored.LocalAssetId);
        Assert.Null(stored.LocalPath);
    }
}
