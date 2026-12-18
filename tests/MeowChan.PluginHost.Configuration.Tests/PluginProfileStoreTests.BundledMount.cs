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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BundledMountLegacyReselectionFollowsOnlyTheSameBuildBeforeFirstActivation(bool identical)
    {
        var legacy = await Delivered("legacy", "old");
        var state = await Store().ApplyStartupAsync([legacy.Candidate], 0);
        var selected = await Delivered("first", "new");
        state = await Store().ApplyBundledStartupAsync([selected.Candidate], [selected.Proof], [], state.Revision);
        var row = Assert.Single((await Store().PreviewBundledReselectionsAsync()).Rows);
        state = await Store().ConfirmBundledReselectionAsync(row, state.Revision);
        Assert.Null(state.Plugins[0].LastGood);
        var next = await Delivered("second", identical ? "new" : "another");
        state = await Store().ApplyBundledStartupAsync([next.Candidate], [next.Proof], [], state.Revision);
        if (identical)
        {
            await AssertRepairedMountAsync(state, next.Proof);
            Assert.Equal(next.Proof.CandidateId, state.Plugins[0].SelectedCandidateId);
        }
        else
        {
            Assert.Null(state.Plugins[0].Active);
            Assert.Equal(selected.Proof.CandidateId, state.Plugins[0].Pending!.CandidateId);
            Assert.True(Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows).CanConfirm);
        }
    }

    [Theory]
    [InlineData("build")]
    [InlineData("slot")]
    [InlineData("description")]
    [InlineData("local")]
    [InlineData("ambiguous")]
    [InlineData("cache")]
    [InlineData("assembly")]
    [InlineData("permission")]
    public async Task BundledMountDoesNotRedirectConsentToUnverifiedOrChangedTargets(string change)
    {
        var old = await SdkDelivery("dev", "old", "1.1.0");
        var state = await Store().ApplyBundledStartupAsync([old.Candidate], [old.Proof], [], 0);
        var reviewed = await SdkDelivery("first", "new", "1.2.0");
        state = await Store().ApplyBundledStartupAsync([reviewed.Candidate], [reviewed.Proof], [], state.Revision);
        var row = Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows);
        state = await Store().ConfirmBundledRepairAsync(row, state.Revision);
        var next = await SdkDelivery("second", change == "build" ? "another" : "new", "1.2.0",
            fileName: change == "slot" ? "other.plugin.json" : "fixture.plugin.json");
        if (change == "description") next = await Redeclared(next, d => d with { Name = "Unreviewed" });
        if (change == "cache") await File.WriteAllTextAsync(next.Candidate.Artifact!.AssemblyPath, "corrupt");
        if (change == "assembly") await File.WriteAllTextAsync(Path.Combine(profile, "second", "plugins", "fixture.dll"), "corrupt");
        var candidates = new List<PluginCandidateObservation> { next.Candidate };
        if (change == "ambiguous") candidates.Add((await Delivered("extra", "new", source: true)).Candidate);
        state = await Store().ApplyBundledStartupAsync(candidates, change == "local" ? [] : [next.Proof],
            change == "permission" ? ["shared"] : [], state.Revision);
        var plugin = Assert.Single(state.Plugins);
        Assert.Null(plugin.Active);
        Assert.Equal(reviewed.Proof.CandidateId, plugin.Pending!.CandidateId);
        Assert.Equal(old.Proof.CandidateId, plugin.LastGood!.CandidateId);
        Assert.Equal(reviewed.Proof.CandidateId, (await StoredSdkBinding(Store())).GetProperty("targetCandidateId").GetString());
        if (change == "permission") Assert.True(Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows).CanReauthorize);
        if (change == "build") Assert.True(Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows).CanConfirm);
    }

    [Fact]
    public async Task BundledMountKeepsExplicitlyReviewedSettingsAndRejectsChangedGrants()
    {
        var old = await Delivered("dev", "old");
        var state = await Store().ApplyBundledStartupAsync([old.Candidate], [old.Proof], [], 0);
        state = await Store().SetGrantAsync("test.plugin", "dimensions", new("source"), FilterDataAccess.OriginalImage, state.Revision);
        var reviewed = await Delivered("first", "new", settings: NumberSchema("2", 5));
        state = await Store().ApplyBundledStartupAsync([reviewed.Candidate], [reviewed.Proof], [], state.Revision);
        var row = Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows);
        var settings = state.Plugins[0].LastGood!.Configuration with { PluginSettings = Values("2", 73) };
        state = await Store().ConfirmBundledChangeAsync(row, settings, true, true, state.Revision);
        state = await Store().SetGrantAsync("test.plugin", "dimensions", new("other"), FilterDataAccess.OriginalImage, state.Revision);
        var next = await Delivered("second", "new", settings: NumberSchema("2", 5));
        state = await Store().ApplyBundledStartupAsync([next.Candidate], [next.Proof], [], state.Revision);
        Assert.Null(state.Plugins[0].Active);
        Assert.Equal(73, Number(state.Plugins[0].Pending!));
        row = Assert.Single((await Store().PreviewBundledRepairsAsync()).Rows);
        state = await Store().ConfirmBundledChangeAsync(row, settings, true, true, state.Revision);
        var final = await Delivered("third", "new", settings: NumberSchema("2", 5));
        state = await Store().ApplyBundledStartupAsync([final.Candidate], [final.Proof], [], state.Revision);
        await AssertRepairedMountAsync(state, final.Proof);
        Assert.Equal(73, Number(Active(state)));
        Assert.Equal(2, state.Grants.Count);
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
