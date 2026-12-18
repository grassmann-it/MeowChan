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
    [InlineData(0, false)]
    [InlineData(89999, false)]
    [InlineData(99999, false)]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public async Task ProbeFiltersEachOccurrenceOnceAndNeverOpensAWithheldVideo(int withheldAt, bool profileFails)
    {
        const int count = 100000;
        MediaLibraryEntry ordinary = new(new ResourceId("src", "g", "100"), "Archive", 0, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, "/media", "a", new string('a', 64), 1,
            "a", "original", "a.png", SavedMediaKind.Image, MediaLibraryPresence.Present, true, false);
        MediaLibraryEntry allowed = profileFails ? ordinary : ordinary with { Thread = BooruMediaIdentity.Thread("41"), BooruPostId = "41" };
        MediaLibraryEntry allowedVideo = allowed with { Kind = SavedMediaKind.Video, Name = "a.webm" };
        MediaLibraryEntry withheld = allowedVideo with { Thread = BooruMediaIdentity.Thread("42"), BooruPostId = "42", Sha256 = new string('b', 64) };
        MediaLibraryEntry[] items = Enumerable.Repeat(allowed, count).ToArray();
        items[withheldAt == 0 ? 1 : 0] = allowedVideo;
        if (withheldAt >= 0) items[withheldAt] = withheld;
        MediaLibrarySnapshot empty = MediaLibrarySnapshot.Empty;
        MediaLibrarySnapshot snapshot = MediaLibrarySnapshot.FromSharedEntries(Array.AsReadOnly(items), empty.Threads, empty.Warnings, true,
            empty.ProviderManifests, empty.ArchiveThreads);
        BooruContentSettings rules = new(BooruPostClaimRating.General, "", []);
        int catalogReads = 0, contentChecks = 0;
        BooruCatalogSnapshot catalog = new(1, [Post("41", BooruPostClaimRating.General), Post("42", BooruPostClaimRating.Explicit)], [])
        {
            ContentUnconfirmed = _ => { contentChecks++; return false; }
        };
        if (!profileFails)
        {
            MediaContentBoundary originalBoundary = new(new BooruContentFilter(1, rules), () => catalog);
            IReadOnlyList<MediaLibraryEntry> original = snapshot.Entries.All(originalBoundary.Allows) ? snapshot.Entries
                : snapshot.Entries.Where(originalBoundary.Allows).ToArray();
            Assert.Equal(withheldAt < 0 ? count : count - 1, original.Count);
            Assert.Equal(count + (withheldAt < 0 ? 0 : withheldAt + 1), contentChecks);
            contentChecks = 0;
        }
        MediaLibrarySnapshot candidate = MediaPage.SoundProbeSnapshot(snapshot,
            () => profileFails ? throw new IOException("profile unavailable") : new(BooruContentProfileState.Ready, rules, new(1, rules)),
            () => { catalogReads++; return catalog; });

        Assert.Equal(profileFails ? 0 : count, contentChecks);
        Assert.Equal(profileFails ? 0 : 1, catalogReads);
        if (withheldAt < 0) Assert.Same(snapshot, candidate);
        else Assert.Equal(items.Where(entry => !ReferenceEquals(entry, withheld)), candidate.Entries);
        Assert.Same(snapshot.Threads, candidate.Threads);
        Assert.Same(snapshot.Warnings, candidate.Warnings);
        Assert.Same(snapshot.ProviderManifests, candidate.ProviderManifests);
        Assert.True(candidate.Complete);

        List<MediaLibraryEntry> opens = new();
        await MediaLibraryAudioScanner.ScanAsync(candidate, MediaAudioMap.Empty, (entry, _) =>
        {
            opens.Add(entry);
            return Task.FromResult<Stream?>(null);
        });
        Assert.Same(allowedVideo, Assert.Single(opens));

        static BooruPostRecord Post(string id, BooruPostClaimRating rating) => new("danbooru", id,
            new("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    }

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
