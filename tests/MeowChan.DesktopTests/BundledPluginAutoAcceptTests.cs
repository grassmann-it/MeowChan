using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class BundledPluginAutoAcceptTests
{
    private const string RepairPlugin = "meowchan.source.kohlchan";
    private const string OrphanPlugin = "meowchan.source.fchan";
    private const string LocalPlugin = "meowchan.source.bbwchan";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(90);

    [Fact]
    public void FlagIsExtractedBeforePositionalAndExplicitProfileArguments()
    {
        using TempDirectory root = new();
        const string flag = "--accept-bundled-plugins";
        string[] args = BundledPluginCommandLine.Extract([flag], out bool accept);
        Assert.True(accept);
        Assert.Empty(args);

        args = BundledPluginCommandLine.Extract([flag, root.Path], out accept);
        Assert.True(accept);
        Assert.Equal(root.Path, StartupFolderSession.ReadPositionalPath(args));

        args = BundledPluginCommandLine.Extract([flag, "--profile", root.Path, "--other"], out accept);
        Assert.True(accept);
        Assert.Null(StartupFolderSession.ReadPositionalPath(args));
        Assert.Equal(["--other"], ProfileCommandLine.Extract(args, out string? profile));
        Assert.Equal(root.Path, profile);
        Assert.Equal(["--other"], BundledPluginCommandLine.Extract(["--other"], out accept));
        Assert.False(accept);
        Assert.Throws<ArgumentException>(() => BundledPluginCommandLine.Extract([flag, flag], out _));

        var child = ProcessProfileLauncher.CreateStartInfo(root.Path, "/test/MeowChan", null, null);
        Assert.DoesNotContain(flag, child.ArgumentList);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupAcceptsVerifiedRepairsAndReselectionsOnlyWithTheFlag(bool acceptBundledPlugins)
    {
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        Configure(reference);
        Config settings = Configure(profile);
        SourceMediaIntegrityPermission permission = new(RepairPlugin, "kohlchan", true, 5);
        settings.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(RepairPlugin, "kohlchan")] = permission;
        settings.SaveConfig(profile);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        await using DesktopSessionHost referenceHost = CreateHost(reference, offline, acceptBundledPlugins: false);
        await referenceHost.StartAsync().WaitAsync(Deadline);
        Assert.True(referenceHost.State == DesktopSessionState.Ready, referenceHost.StartupError);
        PluginSession referencePlugins = Assert.IsType<PluginSession>(referenceHost.Plugins);
        PluginProfileSnapshot referenceState = await referencePlugins.ProfileStore.ReadAsync();

        string oldBundle = Path.Combine(root.Path, "previous-install", "plugins");
        string oldLocal = Path.Combine(root.Path, "removed-local");
        string local = Path.Combine(profile, "plugins");
        var repair = await SeedCandidateAsync(oldBundle, RepairPlugin, changedBuild: true);
        var orphan = await SeedCandidateAsync(oldLocal, OrphanPlugin, changedBuild: false);
        var foreign = await SeedCandidateAsync(local, LocalPlugin, changedBuild: true);
        DeliveredCandidateProvenance proof = await PluginInstallationInventory.RecordDeliveredAsync(oldBundle, repair.Candidate,
            repair.Observation.Artifact!, repair.Observation.Description!);
        PluginProfileStore store = new(profile);
        PluginProfileSnapshot prior = await store.ApplyBundledStartupAsync(
            [repair.Observation, orphan.Observation, foreign.Observation], [proof], ["kohlchan"], 0);
        Assert.All(prior.Plugins, plugin => Assert.NotNull(plugin.Active));

        // Update the profile-local manifest in place. Its build, even if byte-identical
        // to the delivered one, has no delivery proof for this installed candidate.
        CopyBundle(Plugin(referenceState, LocalPlugin).Candidates.Single().CandidatePath!, local, changedBuild: false);

        await using DesktopSessionHost host = CreateHost(profile, offline, acceptBundledPlugins);
        await host.StartAsync().WaitAsync(Deadline);
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
        var state = await plugins.ProfileStore.ReadAsync();
        var repairPreview = await plugins.ProfileStore.PreviewBundledRepairsAsync();
        var reselectionPreview = await plugins.ProfileStore.PreviewBundledReselectionsAsync();

        if (acceptBundledPlugins)
        {
            AssertActivated(RepairPlugin, "kohlchan");
            AssertActivated(OrphanPlugin, "fchan");
            Assert.DoesNotContain(repairPreview.Rows, row => row.PluginId == RepairPlugin);
            Assert.DoesNotContain(reselectionPreview.Rows, row => row.PluginId == OrphanPlugin);
            Assert.True(File.Exists(store.PreReselectionBackupPath));
        }
        else
        {
            Assert.Null(Plugin(state, RepairPlugin).Active);
            Assert.Null(Plugin(state, OrphanPlugin).Active);
            Assert.False(Assert.Single(plugins.Sources, source => source.Name == "kohlchan").Enabled);
            Assert.False(Assert.Single(plugins.Sources, source => source.Name == "fchan").Enabled);
            Assert.True(Assert.Single(repairPreview.Rows, row => row.PluginId == RepairPlugin).CanReauthorize);
            Assert.True(Assert.Single(reselectionPreview.Rows, row => row.PluginId == OrphanPlugin).CanConfirm);
            Assert.False(File.Exists(store.PreReselectionBackupPath));
        }

        var localPlugin = Plugin(state, LocalPlugin);
        Assert.Equal(foreign.Candidate.CandidateId, localPlugin.SelectedCandidateId);
        Assert.Null(localPlugin.Active);
        Assert.Null(localPlugin.Pending);
        Assert.Equal(PluginActivationProblems.InstalledBuildChanged, localPlugin.Problem);
        var localCandidate = Assert.Single(localPlugin.Candidates, candidate => candidate.CandidateId == foreign.Candidate.CandidateId);
        Assert.True(localCandidate.IsPresent);
        Assert.Null(localCandidate.Problem);
        Assert.False(Assert.Single(plugins.Sources, source => source.Name == "bbwchan").Enabled);
        Assert.DoesNotContain("acceptBundledPlugins", File.ReadAllText(Path.Combine(profile, "settings.json")), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(offline.Requests);

        void AssertActivated(string pluginId, string sourceId)
        {
            PluginActivationSnapshot active = Plugin(state, pluginId);
            var release = Assert.IsType<PluginReleaseSnapshot>(active.Active);
            Assert.Equal(Plugin(referenceState, pluginId).Active!.ExecutionRevision, release.ExecutionRevision);
            Assert.Null(active.Problem);
            Assert.Null(active.Pending);
            Assert.True(Assert.Single(plugins.Sources, source => source.Name == sourceId).Enabled);
        }

        async Task<(PluginInstallationCandidate Candidate, PluginCandidateObservation Observation)> SeedCandidateAsync(
            string destination, string pluginId, bool changedBuild)
        {
            var shipped = Plugin(referenceState, pluginId);
            string path = Assert.IsType<string>(shipped.Candidates.Single().CandidatePath);
            CopyBundle(path, destination, changedBuild);
            PluginInstallationCandidate candidate = Assert.Single((await referencePlugins.Inventory.ScanAsync(destination)).Candidates,
                item => item.Kind == PluginCandidateKind.PrebuiltManifest);
            var imported = await ((IPluginBundleInstaller)referencePlugins.CompilationService).ImportBundleAsync(candidate.Path);
            var artifact = Assert.IsType<PluginArtifact>(imported.Artifact);
            return (candidate, new(candidate.CandidateId, pluginId, artifact, shipped.Active!.Description, CandidatePath: candidate.Path));
        }
    }

    private static DesktopSessionHost CreateHost(string profile, DesktopPluginFixtures offline, bool acceptBundledPlugins) =>
        new(profile, updateSessionFactory: (path, config) => new UpdateSession(path, config, offline.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: offline.Client, acceptBundledPlugins: acceptBundledPlugins);

    private static Config Configure(string profile)
    {
        Config config = new()
        {
            DownloadPath = Path.Combine(profile, "media"), DownloadsPaused = true, AutomaticUpdateChecks = false
        };
        config.SaveConfig(profile);
        return config;
    }

    private static PluginActivationSnapshot Plugin(PluginProfileSnapshot state, string pluginId) =>
        Assert.Single(state.Plugins, plugin => plugin.PluginId == pluginId);

    private static void CopyBundle(string source, string destination, bool changedBuild)
    {
        string sourceDirectory = Path.GetDirectoryName(source)!;
        string manifestText = File.ReadAllText(source);
        PluginBundleManifest manifest = JsonSerializer.Deserialize<PluginBundleManifest>(manifestText)!;
        string assembly = Path.Combine(destination, manifest.AssemblyRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(assembly)!);
        byte[] bytes = File.ReadAllBytes(Path.Combine(sourceDirectory, manifest.AssemblyRelativePath));
        if (changedBuild)
        {
            bytes = [.. bytes, 0x4d];
            JsonObject document = JsonNode.Parse(manifestText)!.AsObject();
            string hashKey = document.Single(pair => string.Equals(pair.Key, nameof(manifest.AssemblySha256), StringComparison.OrdinalIgnoreCase)).Key;
            document[hashKey] = Convert.ToHexStringLower(SHA256.HashData(bytes));
            manifestText = document.ToJsonString();
        }
        File.WriteAllBytes(assembly, bytes);
        foreach (var resource in manifest.Resources)
        {
            string target = Path.Combine(destination, resource.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(sourceDirectory, resource.RelativePath), target, overwrite: true);
        }
        File.WriteAllText(Path.Combine(destination, Path.GetFileName(source)), manifestText);
    }
}
