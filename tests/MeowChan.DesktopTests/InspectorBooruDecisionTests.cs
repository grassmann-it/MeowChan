using MeowChan.Archive;
using MeowChan.Booru;

namespace MeowChan.DesktopTests;

public sealed class InspectorBooruDecisionTests
{
    [Fact]
    public void PendingAndRevokedDecisionsDoNotAuthorizePixels()
    {
        ResourceId thread = new("provider", "post", "42");
        ResourceId other = new("provider", "post", "43");
        BooruContentSettings settings = new(BooruPostClaimRating.General, "", []);
        BooruContentProfileSnapshot profile = new(BooruContentProfileState.Ready, settings, new(1, settings));
        MainWindow.InspectorBooruStamp stamp = new(profile, false, 1, 0, 0, 0, 0);
        MainWindow.InspectorBooruDecision decision = new(thread, stamp);

        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp));
        decision.Treatment = BooruPreviewTreatment.Show;
        Assert.Equal(BooruPreviewTreatment.Show, decision.For(thread, stamp));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp with { ProfileWrite = 2 }));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp with { Rating = 1 }));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp with { Observations = 1 }));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp with { ObservationSignal = 1 }));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp with { ExternalRevision = 1 }));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(thread, stamp with { Privacy = true }));
        Assert.Equal(BooruPreviewTreatment.Hide, decision.For(other, stamp));
    }
}
