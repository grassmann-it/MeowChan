using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class LocalBooruPreviewPolicyTests
{
    [Fact]
    public void PrivacyAndNamedTreatmentFollowTheLiveCeilingWithoutGrantingAHiddenPost()
    {
        BooruPostRecord general = Post("101", BooruPostClaimRating.General, "s");
        BooruPostRecord sensitive = Post("102", BooruPostClaimRating.Questionable, "q");
        BooruPostRecord explicitPost = Post("103", BooruPostClaimRating.Explicit, "e");
        BooruWorkspaceContent workspace = new(Rules(1, BooruPostClaimRating.Questionable, BooruPreviewTreatment.Blur));
        int reads = 0;
        LocalBooruPreviewPolicy policy = new(workspace, ReadCatalog);
        Assert.Equal(BooruPreviewTreatment.Show, policy.For(null));
        Assert.Equal(0, reads);
        Assert.Equal(BooruPreviewTreatment.Show, policy.For(general.Identity));
        Assert.Equal(BooruPreviewTreatment.Blur, policy.For(sensitive.Identity));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.For(explicitPost.Identity));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.For(general.Identity with { InstanceId = "other" }));
        Assert.Equal(1, reads);

        workspace.SetPreviewPrivacy(true);
        Assert.Equal(BooruPreviewTreatment.Blur, policy.For(general.Identity));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.For(explicitPost.Identity));
        workspace.Publish(Rules(2, BooruPostClaimRating.General, BooruPreviewTreatment.Show));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.For(general.Identity));
        policy = new(workspace, ReadCatalog);
        Assert.Equal(BooruPreviewTreatment.Blur, policy.For(general.Identity));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.For(sensitive.Identity));

        BooruCatalogSnapshot ReadCatalog()
        {
            reads++;
            return new(2, [general, sensitive, explicitPost], []);
        }
    }

    [Fact]
    public void GroupedOccurrencesAndMissingMetadataUseTheStrictestApplicableMask()
    {
        BooruPostRecord general = Post("101", BooruPostClaimRating.General, "s");
        BooruPostRecord sensitive = Post("102", BooruPostClaimRating.Questionable, "q");
        BooruWorkspaceContent workspace = new(Rules(1, BooruPostClaimRating.Questionable, BooruPreviewTreatment.Hide));
        workspace.SetPreviewPrivacy(true);
        LocalBooruPreviewPolicy policy = new(workspace, () => new BooruCatalogSnapshot(2, [general, sensitive], []));
        MediaLibraryEntry representative = Entry(general.Identity);
        Assert.Equal(BooruPreviewTreatment.Blur, policy.ForTile(new(representative, [representative])));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.ForTile(new(representative, [representative, Entry(sensitive.Identity)])));
        Assert.Equal(BooruPreviewTreatment.Hide, policy.ForTile(new(representative,
            [representative, representative with { BooruPostId = "stale-id" }])));
    }

    private static BooruPostRecord Post(string id, BooruPostClaimRating rating, string raw)
    {
        BooruPostClaim claim = new("e926", id, BooruPostClaimPresence.Rating, Rating: rating,
            RawRating: raw, InstanceId: "fixture");
        return new(claim.SourceId, id, claim, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, InstanceId: claim.InstanceId);
    }

    private static BooruContentProfileSnapshot Rules(long revision, BooruPostClaimRating ceiling, BooruPreviewTreatment treatment)
    {
        BooruContentSettings settings = new(ceiling, "", []) { SensitivePreviewTreatment = treatment };
        return new(BooruContentProfileState.Ready, settings, new(revision, settings));
    }

    private static MediaLibraryEntry Entry(BooruPostKey identity) =>
        new(BooruMediaIdentity.Thread(identity), "Fixture", 1, DateTimeOffset.UnixEpoch, null, null, null, null, null,
            null, null, "asset", null, 10, "primary", "original", "image.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false) { BooruPostId = identity.PostId };
}
