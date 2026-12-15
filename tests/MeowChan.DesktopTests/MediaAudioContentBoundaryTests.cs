using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaAudioContentBoundaryTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ProbeRechecksBooruContentAndCancellationAfterTheManifestWait(bool block, bool cancelAtOpen) => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore catalog = new(profile.Path, lease);
        BooruPostClaim allowed = new("danbooru", "41", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g");
        catalog.UpsertPost(allowed, DateTimeOffset.UnixEpoch);
        BooruContentSettings rules = new(BooruPostClaimRating.General, "", []);
        string path = Path.Combine(profile.Path, "video.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        MediaAssetReference asset = new("asset", BooruMediaIdentity.MediaIdentifier("41"), "original", "video.mp4", path,
            3, new string('b', 64), "https://offline.invalid/video.mp4", null, true);
        MediaLibraryEntry entry = new(BooruMediaIdentity.Thread("41"), "Post 41", 0, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, profile.Path, asset.AssetId, asset.Sha256, asset.Length,
            asset.MediaIdentifier, asset.Variant, asset.RequestedFileName, SavedMediaKind.Video, MediaLibraryPresence.Present,
            true, false) { BooruPostId = "41" };
        MediaAssetSnapshot manifest = new(profile.Path, MediaManifestStatus.Available, 1, null, [asset]);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaAssetSnapshot> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        using CancellationTokenSource scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        int reads = 0;
        MediaPage page = new(_ => throw new InvalidOperationException("No archive read expected"))
        {
            ReadBooruCatalog = () =>
            {
                if (cancelAtOpen && Interlocked.Increment(ref reads) == 2) scan.Cancel();
                return catalog.Read();
            },
            ReadContentProfile = () => new(BooruContentProfileState.Ready, rules, new(1, rules))
        };
        try
        {
            MediaPage.RecentManifestViews manifests = new(new MediaManifestCache((_, _) =>
            {
                started.TrySetResult();
                return release.Task;
            }));
            Task<Stream?> probe = page.OpenForAudioProbeAsync(manifests, entry, scan.Token);
            await started.Task.WaitAsync(token);
            using IDisposable? held = block ? catalog.HoldObservedPage([allowed with
                { Rating = BooruPostClaimRating.Explicit, RawRating = "e" }]) : null;
            release.TrySetResult(manifest);

            if (cancelAtOpen)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await using Stream? stream = await probe.WaitAsync(token);
                });
            else
            {
                await using Stream? stream = await probe.WaitAsync(token);
                if (block) Assert.Null(stream);
                else Assert.NotNull(stream);
            }
        }
        finally
        {
            release.TrySetResult(manifest);
            page.EndLifetime();
        }
    });
}
