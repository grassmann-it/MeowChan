using System.Security.Cryptography;
using System.Text;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration.Tests;

public sealed partial class PluginProfileStoreTests
{
    private const string DanbooruPlugin = "meowchan.official.danbooru";
    private const string DanbooruSlot = "MeowChan.Plugin.Danbooru.plugin.json";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OrdinaryBooruStartupFollowsRepeatedOutputMovesAndLeavesAnUnchangedStartIdle(bool sameExecutable, bool integrityPermission)
    {
        var release = await BooruDelivery("Release", "release");
        var debug = await BooruDelivery("Debug", sameExecutable ? "release" : "debug");
        Assert.NotEqual(release.Proof.CandidateId, debug.Proof.CandidateId);
        Assert.Equal(sameExecutable, release.Proof.ExecutionRevision == debug.Proof.ExecutionRevision);
        string[] restricted = integrityPermission ? ["danbooru"] : [];
        var store = Store();
        var state = await store.ApplyBundledStartupAsync([release.Candidate], [release.Proof], restricted, 0);
        state = await store.SelectCandidateAsync(DanbooruPlugin, release.Candidate.CandidateId, state.Revision);
        state = await store.SaveConfigurationAsync(DanbooruPlugin, release.Candidate.CandidateId,
            Active(state).Configuration with { PluginSettings = Values("1", 73) }, state.Revision);
        state = await store.ApplyBundledStartupAsync([release.Candidate], [release.Proof], restricted, state.Revision);
        var previous = Active(state);
        byte[] before = await File.ReadAllBytesAsync(store.StorePath);
        Assert.False(File.Exists(store.PreReselectionBackupPath));

        foreach (var target in new[] { debug, release, debug, release })
        {
            state = await Store().ApplyBundledStartupAsync([target.Candidate], [target.Proof], restricted, state.Revision);
            var plugin = Assert.Single(state.Plugins);
            var active = Active(state);
            Assert.True(plugin.Enabled);
            Assert.Equal(target.Candidate.CandidateId, plugin.SelectedCandidateId);
            Assert.Equal(target.Proof.ExecutionRevision, active.ExecutionRevision);
            Assert.Equal(previous.CandidateId, plugin.LastGood!.CandidateId);
            Assert.Equal(previous.ExecutionRevision, plugin.LastGood.ExecutionRevision);
            Assert.Equal(previous.Configuration.Revision, active.Configuration.Revision);
            Assert.Equal(DanbooruPlugin, state.SelectedSourceOwners["danbooru"]);
            Assert.Equal(73, Number(active));
            Assert.Empty(state.Grants);
            Assert.Null(plugin.Pending);
            Assert.Null(plugin.Pinned);
            Assert.Null(plugin.Problem);
            Assert.Empty((await store.PreviewBundledRepairsAsync()).Rows);
            Assert.Empty((await store.PreviewBundledReselectionsAsync()).Rows);
            Assert.Equal(before, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
            byte[] current = await File.ReadAllBytesAsync(store.StorePath);
            var restarted = await store.ApplyBundledStartupAsync([target.Candidate], [target.Proof], restricted, state.Revision);
            Assert.Equal(state.Revision, restarted.Revision);
            Assert.Equal(current, await File.ReadAllBytesAsync(store.StorePath));
            previous = active;
        }
    }

    [Fact]
    public async Task ADamagedReselectionBackupDigestBlocksOnlyTheAutomaticBooruUpdateAndKeepsBothBackupFiles()
    {
        var release = await BooruDelivery("Release", "release");
        var debug = await BooruDelivery("Debug", "debug");
        var store = Store();
        var state = await store.ApplyBundledStartupAsync([release.Candidate], [release.Proof], [], 0);
        state = await store.SelectCandidateAsync(DanbooruPlugin, release.Candidate.CandidateId, state.Revision);
        state = await store.ApplyBundledStartupAsync([release.Candidate], [release.Proof], [], state.Revision);
        byte[] before = await File.ReadAllBytesAsync(store.StorePath);
        // The earlier automatic family update bound and wrote the original backup.
        state = await store.ApplyBundledStartupAsync([debug.Candidate], [debug.Proof], [], state.Revision);
        Assert.Equal(debug.Proof.ExecutionRevision, Active(state).ExecutionRevision);
        Assert.Equal(before, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
        string digestPath = store.PreReselectionBackupPath + ".sha256";
        // Main state and backup stay intact; only the companion digest is wrong.
        byte[] damagedDigest = Encoding.ASCII.GetBytes(new string('0', 64) + "\n");
        await File.WriteAllBytesAsync(digestPath, damagedDigest);
        byte[] established = await File.ReadAllBytesAsync(store.StorePath);
        Assert.NotEqual(before, established);
        // An independent plugin first seen at the blocked start still activates in the same write.
        PluginCandidateObservation independent = Candidate("independent");

        for (int start = 0; start < 2; start++)
        {
            state = await Store().ApplyBundledStartupAsync([release.Candidate, independent], [release.Proof], [], state.Revision);
            var family = Assert.Single(state.Plugins, plugin => plugin.PluginId == DanbooruPlugin);
            Assert.Null(family.Active);
            Assert.Null(family.Pending);
            Assert.Equal(PluginActivationProblems.ReselectionBackupUnverified, family.Problem);
            Assert.False(PluginActivationProblems.RequiresRepairReview(family.Problem));
            Assert.Equal(debug.Candidate.CandidateId, family.SelectedCandidateId);
            Assert.Equal(debug.Proof.ExecutionRevision, family.LastGood!.ExecutionRevision);
            Assert.Equal(DanbooruPlugin, state.SelectedSourceOwners["danbooru"]);
            Assert.NotNull(Assert.Single(state.Plugins, plugin => plugin.PluginId == independent.PluginId).Active);
            Assert.Equal(before, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
            Assert.Equal(damagedDigest, await File.ReadAllBytesAsync(digestPath));
            Assert.Equal(state.Revision, (await Store().ReadAsync()).Revision);
        }

        // The same start proceeds once the exact digest of the retained backup is back.
        await File.WriteAllBytesAsync(digestPath, Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(before)) + "\n"));
        state = await Store().ApplyBundledStartupAsync([release.Candidate, independent], [release.Proof], [], state.Revision);
        var updated = Assert.Single(state.Plugins, plugin => plugin.PluginId == DanbooruPlugin);
        Assert.Equal(release.Proof.ExecutionRevision, updated.Active!.ExecutionRevision);
        Assert.Equal(release.Candidate.CandidateId, updated.SelectedCandidateId);
        Assert.Null(updated.Problem);
        Assert.Equal(before, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
    }

    [Fact]
    public async Task OrdinaryBooruStartupAcceptsAnUnchangedDeclarationAtTheSamePathOnRebuild()
    {
        var old = await BooruDelivery("Debug", "first");
        var store = Store();
        var state = await store.ApplyBundledStartupAsync([old.Candidate], [old.Proof], [], 0);
        var target = await BooruDelivery("Debug", "rebuilt");
        Assert.Equal(old.Candidate.CandidateId, target.Candidate.CandidateId);
        Assert.NotEqual(old.Proof.ExecutionRevision, target.Proof.ExecutionRevision);
        state = await store.ApplyBundledStartupAsync([target.Candidate], [target.Proof], [], state.Revision);
        Assert.Equal(target.Proof.ExecutionRevision, Active(state).ExecutionRevision);
        Assert.Equal(old.Proof.ExecutionRevision, Assert.Single(state.Plugins).LastGood!.ExecutionRevision);
    }

    [Theory]
    [InlineData("account-host")]
    [InlineData("account-operations")]
    [InlineData("account-host-in-place")]
    [InlineData("media-host")]
    [InlineData("unexpected-source")]
    [InlineData("filter")]
    [InlineData("publisher")]
    [InlineData("identity")]
    [InlineData("slot")]
    [InlineData("unproven-previous")]
    [InlineData("unproven-current")]
    [InlineData("integrity-permission")]
    [InlineData("disabled")]
    [InlineData("collision")]
    [InlineData("owner-conflict")]
    [InlineData("downgrade")]
    public async Task OrdinaryBooruStartupRequiresTheSameEstablishedAuthority(string change)
    {
        var old = await BooruDelivery("Release", "release");
        var store = Store();
        var state = await store.ApplyBundledStartupAsync([old.Candidate], change == "unproven-previous" ? [] : [old.Proof], [], 0);
        state = await store.SelectCandidateAsync(DanbooruPlugin, old.Candidate.CandidateId, state.Revision);
        state = await store.ApplyBundledStartupAsync([old.Candidate], change == "unproven-previous" ? [] : [old.Proof], [], state.Revision);
        if (change == "disabled") state = await store.SetEnabledAsync(DanbooruPlugin, false, state.Revision);

        var target = await BooruDelivery(change == "account-host-in-place" ? "Release" : "Debug", "debug", Modify,
            change == "slot" ? "Foreign.plugin.json" : DanbooruSlot);
        var candidates = new List<PluginCandidateObservation> { target.Candidate };
        var proofs = new List<DeliveredCandidateProvenance>();
        if (change != "unproven-current") proofs.Add(target.Proof);
        if (change is "collision" or "owner-conflict")
        {
            var other = await BooruDelivery("Collision", "other", d => change == "owner-conflict" ? d with { PluginId = "other.plugin" } : d);
            candidates.Add(other.Candidate);
            proofs.Add(other.Proof);
        }

        state = await store.ApplyBundledStartupAsync(candidates, proofs, change == "integrity-permission" ? ["danbooru"] : [], state.Revision);
        var plugin = Assert.Single(state.Plugins, p => p.PluginId == DanbooruPlugin);
        Assert.Equal(change != "disabled", plugin.Enabled);
        Assert.Equal(old.Candidate.CandidateId, plugin.SelectedCandidateId);
        Assert.Equal(old.Proof.ExecutionRevision, plugin.LastGood!.ExecutionRevision);
        Assert.All(state.Plugins, p => Assert.Null(p.Active));
        Assert.Null(plugin.Pending);
        Assert.Equal(DanbooruPlugin, state.SelectedSourceOwners["danbooru"]);
        Assert.False(File.Exists(store.PreReselectionBackupPath));

        PluginDescription Modify(PluginDescription description)
        {
            SourceDescription source = Assert.Single(description.Sources);
            return change switch
            {
                "account-host" or "account-host-in-place" => description with { Sources = [source with
                    { Account = source.Account! with { HelpUri = new("https://different.example/profile") } }] },
                "account-operations" => description with { Sources = [source with
                    { Account = source.Account! with { Operations = source.Account!.Operations | BooruAccountOperations.Watcher } }] },
                "media-host" => description with { Sources = [source with
                    { HttpHosts = [.. source.HttpHosts, new("other.example", HttpHostPurpose.OriginalMedia)] }] },
                "unexpected-source" => description with { Sources = [source, source with { SourceId = "other-source" }] },
                "filter" => description with { Filters = Candidate("filter").Description!.Filters },
                "publisher" => description with { Author = "Other publisher" },
                "identity" => description with { PluginId = "other.plugin" },
                "downgrade" => description with { PluginVersion = "0.9.9" },
                _ => description
            };
        }
    }

    private Task<(PluginCandidateObservation Candidate, DeliveredCandidateProvenance Proof)> BooruDelivery(
        string output, string build, Func<PluginDescription, PluginDescription>? change = null, string slot = DanbooruSlot) =>
        SdkDelivery(output, build, "1.2.0", d =>
        {
            var description = d with
            {
                PluginId = DanbooruPlugin, Name = "Danbooru", Author = "MeowChan", PluginVersion = "1.0.0", Filters = [],
                Sources = [new("danbooru", "Danbooru", new("https://danbooru.donmai.us/"),
                    SourceCapabilities.PostSearch | SourceCapabilities.Previews | SourceCapabilities.OriginalMedia, [],
                    [new("danbooru.donmai.us", HttpHostPurpose.Metadata), new("cdn.donmai.us", HttpHostPurpose.OriginalMedia)], Empty)
                {
                    Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
                        [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("key", BooruAccountFieldKind.ApiKey, "API key", true)],
                        BooruAccountOperations.Search | BooruAccountOperations.ReadPost, new("https://danbooru.donmai.us/profile"))
                }]
            };
            return change?.Invoke(description) ?? description;
        }, fileName: slot);
}
