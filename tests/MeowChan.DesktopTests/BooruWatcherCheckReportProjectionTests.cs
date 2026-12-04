using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class BooruWatcherCheckReportProjectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public void TwoFindingsWithoutQueuedOrSavedOriginalsRetainTheirObservedReasons()
    {
        BooruWatcherRecord watcher = Watcher(new("101", DanbooruWatcherAdmissionResult.Unavailable),
            new("102", DanbooruWatcherAdmissionResult.NotAdmitted));
        BooruCatalogSnapshot catalog = new(1, [Post("101"), Post("102")], [watcher]);
        BooruWatcherView view = Assert.Single(BooruCatalogReadMapper.Watchers(catalog, "danbooru", Filter()));

        Assert.Equal(2, view.HitCount);
        Assert.Equal(0, view.LocalLinkCount);
        BooruWatcherCheckReportView report = Assert.IsType<BooruWatcherCheckReportView>(view.LastCheckReport);
        Assert.Equal(Now, report.FinishedAtUtc);
        Assert.Equal(new BooruWatcherCheckRowView[]
        {
            new("101", BooruWatcherCheckRowState.OriginalUnavailable),
            new("102", BooruWatcherCheckRowState.NotAdmitted)
        }, report.Rows);
    }

    [Fact]
    public void ScopedAllowedPostsBecomeSavedOnlyWithAVerifiedCatalogLinkAndAvailableFile()
    {
        using TempDirectory folder = new();
        string file = Path.Combine(folder.Path, "local.bin");
        File.WriteAllBytes(file, [1]);
        BooruWatcherRecord watcher = Watcher(
            new("101", DanbooruWatcherAdmissionResult.AlreadyLinked),
            new("102", DanbooruWatcherAdmissionResult.Queued),
            new("103", DanbooruWatcherAdmissionResult.Queued),
            new("104", DanbooruWatcherAdmissionResult.Queued),
            new("105", DanbooruWatcherAdmissionResult.Queued),
            new("106", DanbooruWatcherAdmissionResult.Queued),
            new("107", DanbooruWatcherAdmissionResult.AlreadyQueued),
            new("108", DanbooruWatcherAdmissionResult.Queued));
        BooruCatalogSnapshot catalog = new(2,
        [
            Post("101", "existing-asset", file),
            Post("102"),
            Post("103", "new-asset", file),
            Post("104", "hidden-asset", file, BooruPostClaimRating.Explicit),
            Post("105", "other-instance-asset", file, instance: "other"),
            Post("106", "other-source-asset", file, source: "e926"),
            Post("107"),
            Post("108") with { OriginalIntent = BooruOriginalIntent.Cancelled }
        ], [watcher]);

        BooruWatcherCheckReportView report = Assert.IsType<BooruWatcherCheckReportView>(
            BooruWatcherCheckReportProjection.Read(catalog, watcher, Filter(), post => Manifest(post)));
        Assert.Equal(new BooruWatcherCheckRowView[]
        {
            new("101", BooruWatcherCheckRowState.AlreadyLocal),
            new("102", BooruWatcherCheckRowState.Queued),
            new("103", BooruWatcherCheckRowState.Saved),
            new("107", BooruWatcherCheckRowState.AlreadyQueued),
            new("108", BooruWatcherCheckRowState.CancelledAfterQueue)
        }, report.Rows);

        Assert.Null(BooruWatcherCheckReportProjection.Read(catalog, watcher, null));
        BooruContentFilter blacklist = new(2, new(BooruPostClaimRating.Explicit, "cat", []));
        Assert.Empty(BooruWatcherCheckReportProjection.Read(catalog, watcher, blacklist)!.Rows);

        File.Delete(file);
        BooruWatcherCheckReportView unavailable = BooruWatcherCheckReportProjection.Read(catalog, watcher, Filter(),
            post => Manifest(post))!;
        Assert.Equal(BooruWatcherCheckRowState.LocalUnavailable, unavailable.Rows[0].State);
        Assert.Equal(BooruWatcherCheckRowState.LocalUnavailable, unavailable.Rows[2].State);
    }

    [Fact]
    public void AnExistingLinkedFileIsNotLocalWhenTheCurrentManifestNamesAnotherOriginal()
    {
        using TempDirectory folder = new();
        string file = Path.Combine(folder.Path, "newest.bin");
        File.WriteAllBytes(file, [1, 2, 3]);
        BooruWatcherRecord watcher = Watcher(new("101", DanbooruWatcherAdmissionResult.AlreadyLinked));
        BooruPostRecord post = Post("101", "saved-asset", file);
        BooruPostKey other = new("danbooru", BooruPostKey.DefaultInstance, "999");
        MediaAssetReference wrongOriginal = new("saved-asset", BooruMediaKey.Original(other).StorageId,
            BooruOriginalDownloadPlan.Variant, "newest.bin", file, 3, new string('a', 64),
            "https://downloads.invalid/999.bin", null, true);
        MediaAssetSnapshot current = new(folder.Path, MediaManifestStatus.Available, 1, "current", [wrongOriginal]);

        BooruWatcherCheckReportView report = BooruWatcherCheckReportProjection.Read(
            new(1, [post], [watcher]), watcher, Filter(), _ => current)!;

        Assert.Equal(BooruWatcherCheckRowState.LocalUnavailable, Assert.Single(report.Rows).State);
    }

    private static MediaAssetSnapshot Manifest(BooruPostRecord post)
    {
        string directory = Path.GetDirectoryName(post.LocalPath!)!;
        MediaAssetReference asset = new(post.LocalAssetId!, post.OriginalIdentity.StorageId,
            BooruOriginalDownloadPlan.Variant, Path.GetFileName(post.LocalPath!), post.LocalPath!, 1, new string('a', 64),
            "https://downloads.invalid/" + post.PostId + ".bin", null, true);
        return new(directory, MediaManifestStatus.Available, 1, "current", [asset]);
    }

    private static BooruWatcherRecord Watcher(params BooruWatcherCheckPost[] posts) =>
        new("w", "danbooru", "cat", "Active", Now)
        {
            LastCheckReport = new(Now, DanbooruWatcherCheckKind.Completed, posts)
        };

    private static BooruPostRecord Post(string id, string? asset = null, string? path = null,
        BooruPostClaimRating rating = BooruPostClaimRating.General, string? instance = null, string source = "danbooru")
    {
        BooruPostClaim post = new(source, id, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: rating, Tags: [new("cat", BooruPostClaimTagCategory.General)], InstanceId: instance);
        return new(source, id, post, Now, Now, asset, path, [new(id, BooruFindingKind.Watcher, "w", "cat", Now)],
            asset is null ? BooruOriginalIntent.None : BooruOriginalIntent.Linked, instance);
    }

    private static BooruContentFilter Filter() => new(1, new(BooruPostClaimRating.General, "", []));
}
