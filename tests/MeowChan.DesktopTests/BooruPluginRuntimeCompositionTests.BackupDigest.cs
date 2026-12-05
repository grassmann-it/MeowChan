using System.Text;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed partial class BooruPluginRuntimeCompositionTests
{
    // Review INT-B (hyg-plugins, high): an intact main state with a wrong `.sha256` companion of the retained
    // original new-selection backup made the next automatic family update throw before the CLI acceptance, and
    // the desktop went to RecoveryFailed for every source. Only the family update may be refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADamagedReselectionBackupDigestBlocksOnlyTheFamilyUpdateAndTheHostStartsReady(bool acceptBundledPlugins)
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        Directory.CreateDirectory(profile);
        Configure(profile);
        string targetPath = Path.Combine(ProcessEntry.PayloadDirectory(), "plugins", DanbooruManifest);
        string firstInstall = Path.Combine(folder.Path, "first-install", "plugins");
        string movedInstall = Path.Combine(folder.Path, "moved-install", "plugins");
        StagePredecessor(false, false, firstInstall, DanbooruManifest, targetPath);
        StagePredecessor(false, false, movedInstall, DanbooruManifest, targetPath);
        var switches = new ChanSiteSwitches(profile);
        Assert.True(switches.EnableBundledDefaultsForNewProfile());
        Assert.True(switches.SetBooruEnabled("danbooru", true));
        PluginProfileStore store = new(profile);
        PluginReleaseSnapshot established;
        byte[] retainedOriginal;

        using (DesktopPluginFixtures transport = new() { RejectAll = true })
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            Config config = new();
            await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
            try
            {
                await using PluginSession session = new(profile, lease, config, queue, Serilog.Core.Logger.None,
                    transportFactory: transport.Client);
                var first = await DeliveredPredecessorAsync(session, firstInstall);
                var moved = await DeliveredPredecessorAsync(session, movedInstall);
                Assert.Equal(first.Proof.ExecutionRevision, moved.Proof.ExecutionRevision);
                Assert.NotEqual(first.Observation.CandidateId, moved.Observation.CandidateId);
                var state = await store.ApplyBundledStartupAsync([first.Observation], [first.Proof], [], 0);
                state = await store.SelectCandidateAsync(PluginId, first.Observation.CandidateId, state.Revision);
                state = await store.ApplyBundledStartupAsync([first.Observation], [first.Proof], [], state.Revision);
                retainedOriginal = await File.ReadAllBytesAsync(store.StorePath);
                // The earlier automatic family update (the same build after an output move) bound and wrote the backup.
                state = await store.ApplyBundledStartupAsync([moved.Observation], [moved.Proof], [], state.Revision);
                established = Assert.IsType<PluginReleaseSnapshot>(Danbooru(state).Active);
                Assert.Equal(moved.Observation.CandidateId, established.CandidateId);
                Assert.Equal(retainedOriginal, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
            }
            finally { await queue.StopAllAsync(); }
        }
        // Leave only the retained profile/cache basis, as after an installation update.
        File.Delete(Path.Combine(firstInstall, DanbooruManifest));
        File.Delete(Path.Combine(movedInstall, DanbooruManifest));
        string digestPath = store.PreReselectionBackupPath + ".sha256";
        byte[] damagedDigest = Encoding.ASCII.GetBytes(new string('0', 64) + "\n");
        await File.WriteAllBytesAsync(digestPath, damagedDigest);
        byte[] intactMainState = await File.ReadAllBytesAsync(store.StorePath);
        Assert.NotEqual(retainedOriginal, intactMainState);

        using DanbooruStub stub = new();
        Directory.CreateDirectory(Path.Combine(profile, "media"));
        DesktopSessionHost host = new(profile, providers: null,
            updateSessionFactory: (path, settings) => new UpdateSession(path, settings, stub.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: stub.Client, acceptBundledPlugins: acceptBundledPlugins);
        try
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            PluginSession plugins = host.Plugins!;
            PluginProfileSnapshot state = await plugins.ProfileStore.ReadAsync();
            PluginActivationSnapshot family = Danbooru(state);
            Assert.Null(family.Active);
            Assert.Null(family.Pending);
            Assert.Equal(PluginActivationProblems.ReselectionBackupUnverified, family.Problem);
            Assert.Equal(established.CandidateId, family.SelectedCandidateId);
            Assert.Equal(established.ExecutionRevision, family.LastGood!.ExecutionRevision);
            Assert.Null(family.BundledSourceOptIn);
            // The independent bundled plugins of the same start still activate.
            Assert.Contains(state.Plugins, plugin => plugin.PluginId != PluginId && plugin.Active is not null);
            if (plugins.BooruSources.TryGetValue("danbooru", out var danbooru))
                Assert.Null(await danbooru.GetWorkerAsync(default));
            Assert.False(plugins.BooruSources.ContainsKey("aibooru"));
            // Both backup files stay exactly as found; nothing tried to repair or replace the evidence.
            Assert.Equal(retainedOriginal, await File.ReadAllBytesAsync(store.PreReselectionBackupPath));
            Assert.Equal(damagedDigest, await File.ReadAllBytesAsync(digestPath));
            Assert.Empty(stub.Requests);
        }
        finally { await StopAsync(host); }
    }

    private static async Task<(PluginCandidateObservation Observation, DeliveredCandidateProvenance Proof)> DeliveredPredecessorAsync(
        PluginSession session, string install)
    {
        var installed = Assert.Single((await session.Inventory.ScanAsync(install)).Candidates,
            candidate => candidate.Kind == PluginCandidateKind.PrebuiltManifest);
        var import = await ((IPluginBundleInstaller)session.CompilationService).ImportBundleAsync(installed.Path);
        var artifact = Assert.IsType<PluginArtifact>(import.Artifact);
        var description = await session.DescribeTestAsync(artifact).WaitAsync(Deadline);
        Assert.Equal(PluginId, description.PluginId);
        Assert.Equal("1.1.0", description.SdkVersion);
        Assert.Equal("danbooru", Assert.Single(description.Sources).SourceId);
        var proof = await PluginInstallationInventory.RecordDeliveredAsync(install, installed, artifact, description);
        return (new(installed.CandidateId, PluginId, artifact, description, CandidatePath: installed.Path), proof);
    }
}
