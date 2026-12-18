using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration.Tests;

public sealed partial class PluginProfileStoreTests
{
    [Theory]
    [InlineData(".mount_MeowChA", ".mount_MeowChB", false)]
    [InlineData("tarball", "moved installation", true)]
    [InlineData("MeowChan-win-x64", "Portable Apps/MeowChan", false)]
    public async Task BundledMountRepairSurvivesChangingShippedDirectories(string first, string second, bool activated)
    {
        var old = await SdkDelivery("dev", "old", "1.1.0");
        var store = Store();
        var state = await store.ApplyBundledStartupAsync([old.Candidate], [old.Proof], [], 0);
        state = await store.SaveConfigurationAsync("test.plugin", old.Candidate.CandidateId,
            Active(state).Configuration with { PluginSettings = Values("1", 37) }, state.Revision);
        var reviewed = await SdkDelivery(first, "new", "1.2.0");
        state = await store.ApplyBundledStartupAsync([reviewed.Candidate], [reviewed.Proof], [], state.Revision);
        Assert.Null(Assert.Single(state.Plugins).Active);
        var row = Assert.Single((await store.PreviewBundledRepairsAsync()).Rows);
        Assert.True(row.CanConfirm && row.BuildChanged);
        state = await store.ConfirmBundledRepairAsync(row, state.Revision);
        if (activated)
        {
            state = await Store().ApplyBundledStartupAsync([reviewed.Candidate], [reviewed.Proof], [], state.Revision);
            Assert.Equal(reviewed.Proof.CandidateId, Active(state).CandidateId);
        }

        Directory.Delete(Path.Combine(profile, first), recursive: true);
        foreach (string directory in new[] { second, second + "-again" })
        {
            var next = await SdkDelivery(directory, "new", "1.2.0");
            Assert.NotEqual(reviewed.Proof.CandidateId, next.Proof.CandidateId);
            Assert.Equal(reviewed.Proof.ExecutionRevision, next.Proof.ExecutionRevision);
            Assert.Equal(reviewed.Proof.AssemblySha256, next.Proof.AssemblySha256);
            state = await Store().ApplyBundledStartupAsync([next.Candidate], [next.Proof], [], state.Revision);
            await AssertRepairedMountAsync(state, next.Proof);
            Assert.Equal(37, Number(Active(state)));
            Assert.Equal("shared", Assert.Single(Active(state).Description.Sources).SourceId);
        }
    }

    [Fact]
    public async Task BundledMountRecoversInactiveFilterWithMissingConfirmedTargetAndRecheckedGrants()
    {
        var old = await Delivered("dev", "old");
        var state = await Store().ApplyBundledStartupAsync([old.Candidate], [old.Proof], [], 0);
        state = await Store().SetGrantAsync("test.plugin", "dimensions", new("source"), FilterDataAccess.OriginalImage, state.Revision);
        var grant = Assert.Single(state.Grants);
        var reviewed = await Delivered(".mount_MeowChA", "new");
        state = await Store().ApplyBundledStartupAsync([reviewed.Candidate], [reviewed.Proof], [], state.Revision);
        var row = Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows);
        state = await Store().ReauthorizeBundledRepairAsync(row, state.Revision);
        Directory.Delete(Path.Combine(profile, ".mount_MeowChA"), recursive: true);

        // A failed start already persisted a missing target, an older LastGood and no Active.
        var missed = await Delivered(".mount_MeowChB", "new");
        state = await ReviewStore().ApplyBundledStartupAsync([missed.Candidate], [missed.Proof], [], state.Revision);
        var stuck = Assert.Single(state.Plugins);
        Assert.Null(stuck.Active);
        Assert.Contains("missing", stuck.Problem);
        Assert.Equal(old.Proof.CandidateId, stuck.LastGood!.CandidateId);
        Assert.Equal(reviewed.Proof.CandidateId, stuck.Pending!.CandidateId);
        Assert.False(Assert.Single(stuck.Candidates, c => c.CandidateId == reviewed.Proof.CandidateId).IsPresent);
        Assert.True(Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows).CanReauthorize);

        foreach (string directory in new[] { ".mount_MeowChC", ".mount_MeowChD" })
        {
            var next = await Delivered(directory, "new");
            state = await Store().ApplyBundledStartupAsync([next.Candidate], [next.Proof], [], state.Revision);
            await AssertRepairedMountAsync(state, next.Proof);
            Assert.Equal(grant, Assert.Single(state.Grants));
        }
    }

    private async Task AssertRepairedMountAsync(PluginProfileSnapshot state, DeliveredCandidateProvenance current)
    {
        var plugin = Assert.Single(state.Plugins);
        Assert.True(plugin.Enabled);
        Assert.Null(plugin.Problem);
        Assert.Equal(current.CandidateId, Active(state).CandidateId);
        Assert.Equal(current.ExecutionRevision, Active(state).ExecutionRevision);
        Assert.Null(plugin.Pending);
        // Both inputs to PluginSession.ReadStartupRepairIdsAsync must be empty.
        Assert.Empty((await Store().PreviewBundledRepairsAsync()).Rows);
        Assert.Empty((await Store().PreviewBundledReselectionsAsync()).Rows);
    }
}
