using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// H8 (review R4 Neon): while a watcher or search page holds a stricter observation (HoldObservedPage), the local Booru
// autocomplete and the source tag group still listed tags of the now blocked post from the stored claim.
[Collection("Localization")]
public sealed class BooruHeldObservationSuggestionTests
{
    private static readonly BooruLocalTagSuggestions.Scope Danbooru = new("danbooru", "default", null,
        new BooruContentFilter(1, new(BooruPostClaimRating.Sensitive, "", [])));

    [Fact]
    public async Task LocalAutocompleteHidesTagsOfAPostWhoseHeldObservationIsBlocked()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore store = new(profile.Path, lease);
        BooruPostClaim stored = Claim(BooruPostClaimRating.General, "g");
        store.UpsertPost(stored, DateTimeOffset.UnixEpoch);
        BooruLocalTagSuggestions suggestions = new();

        Assert.Equal("cloud", Assert.Single(await suggestions.FindAsync(store.Read, Danbooru, "cl", 12)).Name);
        using (store.HoldObservedPage([Claim(BooruPostClaimRating.Explicit, "e")]))
        {
            BooruCatalogSnapshot held = store.Read();
            Assert.False(suggestions.IsCurrent(held));
            Assert.Empty(await suggestions.FindAsync(store.Read, Danbooru, "cl", 12));
        }
        // Dropping the page without a commit restores the stored evidence.
        Assert.Equal("cloud", Assert.Single(await suggestions.FindAsync(store.Read, Danbooru, "cl", 12)).Name);
    }

    [Fact]
    public void SourceTagGroupIsWithdrawnWhileAStricterPageIsHeld() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore store = new(profile.Path, lease);
        store.UpsertPost(Claim(BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch);
        SourceTagSuggestions source = new(store.Read);
        source.Load();
        await source.LoadTask;
        await BooruTestSupport.WaitAsync(() => source.Current is not null, "the source tag group");
        try
        {
            using (store.HoldObservedPage([Claim(BooruPostClaimRating.Explicit, "e")]))
                Assert.Null(source.Current);
            Assert.NotNull(source.Current);
        }
        finally { source.End(); }
    });

    [Fact]
    public async Task LocalAutocompleteStaysSelectableDuringAndAfterHeldObservationUntilNewObservationEnters()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore store = new(profile.Path, lease);
        store.UpsertPost(Claim(BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch);
        store.UpsertPost(new("danbooru", "42", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g",
            Tags: [new("sky", BooruPostClaimTagCategory.General)]), DateTimeOffset.UnixEpoch);
        BooruLocalTagSuggestions suggestions = new();

        using (store.HoldObservedPage([Claim(BooruPostClaimRating.Explicit, "e")]))
        {
            Assert.Equal("sky", Assert.Single(await suggestions.FindAsync(store.Read, Danbooru, "sk", 12)).Name);
            Assert.False(suggestions.HasCachedIndexes);
            // Selecting an already-filtered allowed suggestion while the same observation is held must succeed.
            Assert.True(suggestions.IsCurrent(store.Read()));

            // Entering another held observation must invalidate the open popup.
            using (store.HoldObservedPage([new("danbooru", "42", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.Explicit, RawRating: "e")]))
                Assert.False(suggestions.IsCurrent(store.Read()));
        }

        // First selection right after a held observation ends without committing must also succeed.
        using (store.HoldObservedPage([Claim(BooruPostClaimRating.Explicit, "e")]))
            Assert.Equal("sky", Assert.Single(await suggestions.FindAsync(store.Read, Danbooru, "sk", 12)).Name);
        Assert.True(suggestions.IsCurrent(store.Read()));
    }

    [Fact]
    public void MediaSourceTagIndexCacheBypassesCachedIndexWhileStricterObservationIsHeld()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore store = new(profile.Path, lease);
        store.UpsertPost(Claim(BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch);

        BooruCatalogSnapshot baseline = store.Read() with { PresentationFilter = Danbooru.Filter };
        MediaSourceTagIndexCache cache = new();
        Assert.Equal(1, cache.For(baseline).PostCount);

        using (store.HoldObservedPage([Claim(BooruPostClaimRating.Explicit, "e")]))
        {
            Assert.Equal(0, cache.For(baseline).PostCount);
            Assert.False(cache.HasCachedIndex);
        }

        Assert.Equal(1, cache.For(baseline).PostCount);
    }

    private static BooruPostClaim Claim(BooruPostClaimRating rating, string raw) => new("danbooru", "41",
        BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, Rating: rating, RawRating: raw,
        Tags: [new("cloud", BooruPostClaimTagCategory.General)]);
}
