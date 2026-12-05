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

    private static BooruPostClaim Claim(BooruPostClaimRating rating, string raw) => new("danbooru", "41",
        BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, Rating: rating, RawRating: raw,
        Tags: [new("cloud", BooruPostClaimTagCategory.General)]);
}
