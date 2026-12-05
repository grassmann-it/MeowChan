using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Tests.Booru;

public sealed partial class BooruCatalogStoreTests
{
    // M11 (review R4 Neon): a catalog write raised LocalRatingChanged and WatcherFindingsChanged while it still held the
    // profile lease and the store monitor. An observer that waits for another thread's catalog read then deadlocked.
    [Fact]
    public void CatalogChangeEventsRunAfterTheWriteReleasedItsLocks()
    {
        using TempDirectory directory = new();
        var key = BooruPostKey.FromLegacy("danbooru", "42");
        string pendingPath = Path.Combine(directory.Path, BooruPendingContentStore.FileName);
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        BooruPostClaim general = new("danbooru", "42", BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.General, RawRating: "g");
        store.UpsertPost(general, DateTimeOffset.UnixEpoch);

        List<string> seen = new();
        void Observe(string name)
        {
            // Another thread needs the lease monitor and the store monitor; under a held lock this never finishes.
            Task<BooruCatalogSnapshot> read = Task.Run(() => store.Read());
            Assert.True(read.Wait(Deadline), name + " was raised while the catalog write still held its locks.");
            seen.Add(name + ":" + read.Result.TryGetPost(key)!.Post.Rating);
        }
        Action rating = () => Observe("rating");
        Action<BooruPostKey> findings = _ => Observe("findings");
        store.LocalRatingChanged += rating;
        store.WatcherFindingsChanged += findings;
        try
        {
            // WritePostLocked: a changed content claim publishes the local rating after the replacement is visible.
            store.UpsertPost(general with { Rating = BooruPostClaimRating.Explicit, RawRating = "e" }, DateTimeOffset.UnixEpoch);
            Assert.Equal(new[] { "rating:Explicit" }, seen);

            // SaveObservedContent: releasing a pending confirmation publishes the confirmation change unlocked as well.
            seen.Clear();
            File.WriteAllText(pendingPath, """[{"Post":{"SourceId":"danbooru","InstanceId":"default","PostId":"42"},"Fields":2}]""");
            BooruCatalogStore reopened = new(directory.Path, lease);
            Assert.True(reopened.NeedsContentConfirmation(key));
            reopened.SaveObservedContent(key, DateTimeOffset.UnixEpoch.AddSeconds(1), default,
                general with { Rating = BooruPostClaimRating.Questionable, RawRating = "q" }, withdraw: false,
                confirmed: BooruPostClaimPresence.Rating);
            Assert.False(reopened.NeedsContentConfirmation(key));
            Assert.Contains("rating:Questionable", seen);
            Assert.Contains("findings:Questionable", seen);
            Assert.All(seen, entry => Assert.EndsWith(":Questionable", entry));
        }
        finally
        {
            store.LocalRatingChanged -= rating;
            store.WatcherFindingsChanged -= findings;
        }
    }
}
