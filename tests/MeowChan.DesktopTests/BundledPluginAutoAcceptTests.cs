using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;
using Serilog;
using Serilog.Core;
using Serilog.Events;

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

    [Fact]
    public void HelpCliSectionsDocumentPinClearingReauthorizedRightsAndPersistence()
    {
        string help = ReadRepoFile("docs/Help.md");
        int englishStart = help.IndexOf("**Command line.** Start MeowChan with `--accept-bundled-plugins`", StringComparison.Ordinal);
        Assert.True(englishStart >= 0);
        string englishParagraph = help[englishStart..help.IndexOf("\n\n", englishStart, StringComparison.Ordinal)];
        Assert.Contains("permanently clears the rollback pin", englishParagraph, StringComparison.Ordinal);
        Assert.Contains("re-authorize existing special permissions", englishParagraph, StringComparison.Ordinal);
        Assert.Contains("continue to take effect on later starts", englishParagraph, StringComparison.Ordinal);

        int germanStart = help.IndexOf("**Kommandozeile.** Starte MeowChan mit `--accept-bundled-plugins`", StringComparison.Ordinal);
        Assert.True(germanStart >= 0);
        string germanParagraph = help[germanStart..help.IndexOf("\n\n", germanStart, StringComparison.Ordinal)];
        Assert.Contains("Rollback-Pin", germanParagraph, StringComparison.Ordinal);
        Assert.Contains("dauerhaft", germanParagraph, StringComparison.Ordinal);
        Assert.Contains("vorhandene Sonderrechte", germanParagraph, StringComparison.Ordinal);
        Assert.Contains("erneut freigeben", germanParagraph, StringComparison.Ordinal);
        Assert.Contains("beim nächsten Start weiter", germanParagraph, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.1.0", false, true)]
    [InlineData("1.2.0", false, true)]
    [InlineData("1.2.0", true, false)]
    public async Task EndchanUpgradeFromAnAlreadyRepairedInstallationUsesTheDeliveredSplitOnLaterStarts(
        string previousSdk, bool hadAliases, bool enabled)
    {
        const string pluginId = "meowchan.source.endchan";
        const string manifest = "MeowChan.Plugin.Endchan.plugin.json";
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        var permission = new SourceMediaIntegrityPermission(pluginId, "endchan", true, 2);
        var settings = Configure(profile);
        settings.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(pluginId, "endchan")] = permission;
        settings.SaveConfig(profile);
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        Configure(reference);
        using DesktopPluginFixtures offline = new() { RejectAll = true };
        PluginProfileStore store = new(profile);
        string anchor, previous;
        await using (DesktopSessionHost host = CreateHost(reference, offline, false))
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
            var shipped = Plugin(await plugins.ProfileStore.ReadAsync(), pluginId);
            var target = shipped.Active!.Description;
            var retained = target.Sources.Single(source => source.SourceId == "endchan");
            var added = target.Sources.Single(source => source.SourceId == "magrathea");
            if (hadAliases)
                retained = retained with { Routes = [.. retained.Routes, .. added.Routes.Select(route => route with { IsCanonical = false })] };
            PluginDescription predecessor = previousSdk == "1.1.0" ? Endchan113.Describe() : target with { PluginVersion = hadAliases ? "1.0.1" : "1.0.0",
                SdkVersion = previousSdk, Sources = [retained] };
            string slot = BundledCandidateMigration.Slot(manifest);
            Assert.Null(BundledFamilyExpansion.AddedSource(BundledCandidateMigration.Slot("Foreign.plugin.json"), predecessor, target));
            Assert.Null(BundledFamilyExpansion.AddedSource(slot, predecessor, target with {
                Sources = [target.Sources[0], added with { HttpHosts = [new("extra.example", HttpHostPurpose.Metadata)] }]
            }));

            string manifestPath = shipped.Candidates.Single().CandidatePath!;
            var first = await StageBundleAsync(plugins, Path.Combine(root.Path, "first", "plugins"), manifestPath, predecessor, true);
            var second = await StageBundleAsync(plugins, Path.Combine(root.Path, "second", "plugins"), manifestPath, predecessor, true);
            anchor = first.Proof.CandidateId;
            previous = second.Proof.CandidateId;
            var state = await store.ApplyBundledStartupAsync([first.Candidate], [first.Proof], ["endchan"], 0);
            state = await store.SetEnabledAsync(pluginId, enabled, state.Revision);
            state = await store.ApplyBundledStartupAsync([second.Candidate], [second.Proof], ["endchan"], state.Revision);
            var row = Assert.Single((await store.PreviewBundledRepairsAsync()).Rows);
            state = await store.ConfirmBundledRepairAsync(row, state.Revision);
            state = await store.ApplyBundledStartupAsync([second.Candidate], [second.Proof], ["endchan"], state.Revision);
            Assert.Equal(anchor, Plugin(state, pluginId).SelectedCandidateId);
            Assert.Equal(previous, Plugin(state, pluginId).Active!.CandidateId);
        }

        foreach (bool accept in new[] { true, false })
        {
            await using DesktopSessionHost host = CreateHost(profile, offline, accept);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            var session = Assert.IsType<PluginSession>(host.Plugins);
            var plugin = Plugin(await store.ReadAsync(), pluginId);
            Assert.Equal(anchor, plugin.SelectedCandidateId);
            Assert.Equal(previous, plugin.LastGood!.CandidateId);
            Assert.Equal(plugin.Active!.CandidateId, plugin.StartupCandidateId);
            Assert.NotEqual(previous, plugin.StartupCandidateId);
            Assert.Null(plugin.Problem);
            Assert.Equal(enabled, plugin.Enabled);
            Assert.Contains("magrathea", plugin.Active.Configuration.SourceSettings.Keys);
            foreach (var (sourceId, url) in new[] { ("endchan", "https://endchan.org/demo/res/123.html"),
                ("magrathea", "https://magrathea.endchan.net/demo/thread/123.html") })
            {
                var adapter = Assert.Single(session.Sources, source => source.CanHandle(new Uri(url)));
                Assert.Equal(sourceId, adapter.Name);
                Assert.Equal(enabled, adapter.Enabled);
            }
            Assert.Equal(permission, Assert.Single(Config.LoadConfig(profile).SourceMediaIntegrityPermissions).Value);
            Assert.DoesNotContain((await store.PreviewBundledRepairsAsync()).Rows, row => row.PluginId == pluginId);

            PluginManagementServices management = new(session.ProfileStore, session.CompilationService, session.Inventory,
                session.PluginDirectory, session.DescribeTestAsync, session.StartTestWorkerAsync, PluginProbe.ReadAsync);
            var catalog = await management.ReadCatalogAsync(default);
            var file = Assert.Single(catalog.Entries, entry => entry.PluginId == pluginId);
            var view = PluginEntryPresentation.Create(file);
            Assert.True(view.IsSelectedCandidate && view.IsActiveCandidate);
            Assert.False(view.CandidateChoiceRequired);
            Assert.Equal(enabled ? PluginNextAction.None : PluginNextAction.Enable, PluginLifecycleSteps.Create(file, view).Next);
        }
        Assert.Empty(offline.Requests);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task V1EndchanProfileCanChooseTheVerifiedSplitWithoutTransferringUnprovenRights(bool samePath, bool hasExistingRight)
    {
        const string pluginId = "meowchan.source.endchan";
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        Configure(reference);
        using DesktopPluginFixtures offline = new() { RejectAll = true };
        await using DesktopSessionHost host = CreateHost(reference, offline, false);
        await host.StartAsync().WaitAsync(Deadline);
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
        var shipped = Plugin(await plugins.ProfileStore.ReadAsync(), pluginId);
        string manifest = shipped.Candidates.Single().CandidatePath!;
        var target = shipped.Active!.Description;
        var old = target with { SdkVersion = "1.0.0", PluginVersion = "1.0.0",
            Sources = [target.Sources.Single(source => source.SourceId == "endchan")] };
        string install = Path.Combine(root.Path, "before", "plugins");
        var first = await StageBundleAsync(plugins, install, manifest, old, true);
        PluginProfileStore store = new(Path.Combine(root.Path, "v1-profile"));
        var state = await store.ApplyStartupAsync([first.Candidate], 0);
        byte[] original = File.ReadAllBytes(store.StorePath);
        var current = await StageBundleAsync(plugins, samePath ? install : Path.Combine(root.Path, "after", "plugins"), manifest, target, false);
        string[] rights = hasExistingRight ? ["endchan"] : [];
        state = await store.ApplyBundledStartupAsync([current.Candidate], [current.Proof], rights, state.Revision);
        Assert.Null(Assert.Single(state.Plugins).Active);
        Assert.Equal(original, File.ReadAllBytes(store.PreV2BackupPath));
        var row = Assert.Single((await store.PreviewBundledReselectionsAsync()).Rows);
        if (hasExistingRight)
        {
            Assert.Equal("inherited-grants", row.BlockedReason);
            Assert.False(row.CanConfirm);
            return;
        }
        Assert.True(row.CanConfirm, row.BlockedReason);
        state = await store.ConfirmBundledReselectionAsync(row, state.Revision);
        for (int i = 0; i < 2; i++)
        {
            state = await store.ApplyBundledStartupAsync([current.Candidate], [current.Proof], rights, state.Revision);
            var release = Assert.Single(state.Plugins).Active!;
            Assert.Equal(current.Proof.ExecutionRevision, release.ExecutionRevision);
            Assert.Equal(new[] { "endchan", "magrathea" }, release.Configuration.SourceSettings.Keys.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task BundledMountDesktopSessionRestoresReviewedSourceWithoutBannerOrAutoAccept()
    {
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        Configure(reference);
        Config settings = Configure(profile);
        var permission = new SourceMediaIntegrityPermission(RepairPlugin, "kohlchan", true, 5);
        settings.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(RepairPlugin, "kohlchan")] = permission;
        settings.SaveConfig(profile);
        using DesktopPluginFixtures offline = new() { RejectAll = true };
        string mount = Path.Combine(root.Path, ".mount_MeowChA", "plugins");
        PluginProfileStore store = new(profile);
        string currentId;
        await using (DesktopSessionHost host = CreateHost(reference, offline, acceptBundledPlugins: false))
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            var session = Assert.IsType<PluginSession>(host.Plugins);
            var shipped = Plugin(await session.ProfileStore.ReadAsync(), RepairPlugin);
            string manifest = Assert.Single(shipped.Candidates).CandidatePath!;
            currentId = shipped.Active!.CandidateId;
            var old = await StageBundleAsync(session, Path.Combine(root.Path, "dev", "plugins"), manifest,
                shipped.Active.Description, changedBuild: true);
            var reviewed = await StageBundleAsync(session, mount, manifest, shipped.Active.Description, changedBuild: false);
            Assert.NotEqual(currentId, reviewed.Proof.CandidateId);
            Assert.Equal(shipped.Active.ExecutionRevision, reviewed.Proof.ExecutionRevision);
            var state = await store.ApplyBundledStartupAsync([old.Candidate], [old.Proof], ["kohlchan"], 0);
            state = await store.ApplyBundledStartupAsync([reviewed.Candidate], [reviewed.Proof], ["kohlchan"], state.Revision);
            Assert.Null(Assert.Single(state.Plugins).Active);
            var repair = Assert.Single((await store.PreviewBundledRepairsAsync()).Rows);
            await store.ReauthorizeBundledRepairAsync(repair, state.Revision);
        }

        Directory.Delete(mount, recursive: true);
        await using DesktopSessionHost restarted = CreateHost(profile, offline, acceptBundledPlugins: false);
        await restarted.StartAsync().WaitAsync(Deadline);
        Assert.True(restarted.State == DesktopSessionState.Ready, restarted.StartupError);
        var plugins = Assert.IsType<PluginSession>(restarted.Plugins);
        var active = Plugin(await plugins.ProfileStore.ReadAsync(), RepairPlugin);
        Assert.Equal(currentId, active.Active?.CandidateId);
        Assert.Equal(currentId, active.StartupCandidateId);
        Assert.True(Assert.Single(plugins.Sources, source => source.Name == "kohlchan").Enabled);
        Assert.Null(plugins.StartupRepairWarning);
        Assert.Equal(permission, Assert.Single(Config.LoadConfig(profile).SourceMediaIntegrityPermissions).Value);
        Assert.Empty(offline.Requests);
    }

    private static async Task<(PluginCandidateObservation Candidate, DeliveredCandidateProvenance Proof)> StageBundleAsync(
        PluginSession plugins, string folder, string manifest, PluginDescription description, bool changedBuild)
    {
        CopyBundle(manifest, folder, changedBuild);
        var candidate = Assert.Single((await plugins.Inventory.ScanAsync(folder)).Candidates,
            item => item.Kind == PluginCandidateKind.PrebuiltManifest);
        var imported = await ((IPluginBundleInstaller)plugins.CompilationService).ImportBundleAsync(candidate.Path);
        var artifact = Assert.IsType<PluginArtifact>(imported.Artifact);
        return (new(candidate.CandidateId, description.PluginId, artifact, description, CandidatePath: candidate.Path),
            await PluginInstallationInventory.RecordDeliveredAsync(folder, candidate, artifact, description));
    }

    [Fact]
    public async Task StartupAutoAcceptLogsPinClearingAndReauthorizedPermissionKindsPerPlugin()
    {
        const string filterPlugin = "meowchan.filter.hash-blocklist";
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        Configure(reference);
        Config settings = Configure(profile);
        settings.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(RepairPlugin, "kohlchan")] =
            new(RepairPlugin, "kohlchan", true, 5);
        settings.SaveConfig(profile);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        await using DesktopSessionHost referenceHost = CreateHost(reference, offline, acceptBundledPlugins: false);
        await referenceHost.StartAsync().WaitAsync(Deadline);
        Assert.True(referenceHost.State == DesktopSessionState.Ready, referenceHost.StartupError);
        PluginSession referencePlugins = Assert.IsType<PluginSession>(referenceHost.Plugins);
        PluginProfileSnapshot referenceState = await referencePlugins.ProfileStore.ReadAsync();

        string oldBundle = Path.Combine(root.Path, "previous-install", "plugins");
        string oldLocal = Path.Combine(root.Path, "removed-local");
        var repairSource = await SeedCandidateAsync(oldBundle, RepairPlugin, changedBuild: true);
        var repairFilter = await SeedCandidateAsync(oldBundle, filterPlugin, changedBuild: true);
        var orphan = await SeedCandidateAsync(oldLocal, OrphanPlugin, changedBuild: false);
        DeliveredCandidateProvenance sourceProof = await PluginInstallationInventory.RecordDeliveredAsync(oldBundle,
            repairSource.Candidate, repairSource.Observation.Artifact!, repairSource.Observation.Description!);
        DeliveredCandidateProvenance filterProof = await PluginInstallationInventory.RecordDeliveredAsync(oldBundle,
            repairFilter.Candidate, repairFilter.Observation.Artifact!, repairFilter.Observation.Description!);

        PluginProfileStore store = new(profile);
        PluginProfileSnapshot prior = await store.ApplyBundledStartupAsync(
            [repairSource.Observation, repairFilter.Observation, orphan.Observation], [sourceProof, filterProof], ["kohlchan"], 0);
        string filterKey = Assert.Single(repairFilter.Observation.Description!.Filters).Key;
        prior = await store.SetGrantAsync(filterPlugin, filterKey, new PluginGrantScope("4chan"),
            FilterDataAccess.CandidateMetadata, prior.Revision);
        Assert.Contains(prior.Grants, grant => grant.PluginId == filterPlugin && grant.Access == FilterDataAccess.CandidateMetadata);
        Assert.Null(Plugin(prior, OrphanPlugin).Pinned);

        CapturingSink sink = new();
        using Logger logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        await using (DesktopSessionHost host = CreateHost(profile, offline, acceptBundledPlugins: true, logger))
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        }

        const string repairTemplate = "--accept-bundled-plugins accepted bundled repair for {PluginId} "
            + "(build {ExecutionRevision}; reauthorized existing rights: {ReauthorizedRights}).";
        Assert.Equal(3, AcceptanceEvents(sink).Count());
        LogEvent sourceRepair = AssertBundledAcceptance(sink, RepairPlugin, repairTemplate,
            Plugin(referenceState, RepairPlugin).Active!.ExecutionRevision);
        Assert.Equal("media-integrity-exceptions(kohlchan)", StringProperty(sourceRepair, "ReauthorizedRights"));
        LogEvent filterRepair = AssertBundledAcceptance(sink, filterPlugin, repairTemplate,
            Plugin(referenceState, filterPlugin).Active!.ExecutionRevision);
        Assert.Equal($"filter-data-grants({filterKey}:{FilterDataAccess.CandidateMetadata})",
            StringProperty(filterRepair, "ReauthorizedRights"));
        LogEvent unpinnedReplacement = AssertBundledAcceptance(sink, OrphanPlugin,
            "--accept-bundled-plugins accepted bundled replacement for {PluginId} "
            + "(build {ExecutionRevision}; rollback pin cleared: false).",
            Plugin(referenceState, OrphanPlugin).Active!.ExecutionRevision);
        Assert.DoesNotContain("PinnedExecutionRevision", unpinnedReplacement.Properties.Keys);

        // Verify rollback-pin clearing on a same-bundle replacement and its audit log entry.
        string pinProfile = Directory.CreateDirectory(Path.Combine(root.Path, "pin-profile")).FullName;
        string pinBundle = Directory.CreateDirectory(Path.Combine(root.Path, "pin-install", "plugins")).FullName;
        Configure(pinProfile);
        var buildA = await SeedCandidateAsync(pinBundle, RepairPlugin, changedBuild: true);
        DeliveredCandidateProvenance proofA = await PluginInstallationInventory.RecordDeliveredAsync(pinBundle,
            buildA.Candidate, buildA.Observation.Artifact!, buildA.Observation.Description!);
        PluginProfileStore pinStore = new(pinProfile);
        PluginProfileSnapshot pinState = await pinStore.ApplyBundledStartupAsync([buildA.Observation], [proofA], [], 0);
        pinState = await pinStore.SelectCandidateAsync(RepairPlugin, buildA.Candidate.CandidateId, pinState.Revision);
        pinState = await pinStore.ApplyBundledStartupAsync([buildA.Observation], [proofA], [], pinState.Revision);
        string pinnedRevision = Plugin(pinState, RepairPlugin).Active!.ExecutionRevision;

        var buildB = await SeedCandidateAsync(pinBundle, RepairPlugin, changedBuild: false);
        DeliveredCandidateProvenance proofB = await PluginInstallationInventory.RecordDeliveredAsync(pinBundle,
            buildB.Candidate, buildB.Observation.Artifact!, buildB.Observation.Description!);
        string replacementRevision = proofB.ExecutionRevision;
        Assert.NotEqual(pinnedRevision, replacementRevision);
        pinState = await pinStore.ApplyBundledStartupAsync([buildB.Observation], [proofB], [], pinState.Revision);
        Assert.Equal(replacementRevision, Plugin(pinState, RepairPlugin).Active!.ExecutionRevision);
        Assert.Equal(pinnedRevision, Plugin(pinState, RepairPlugin).LastGood!.ExecutionRevision);
        pinState = await pinStore.SelectRollbackAsync(RepairPlugin, pinState.Revision);
        Assert.Equal(pinnedRevision, Plugin(pinState, RepairPlugin).Pinned!.ExecutionRevision);

        // Complete the rollback in a profile left stale by an older startup without live permission authority.
        // A current startup may carry a same-release rebuild forward without clearing a healthy pin.
        PluginProfileStore staleStartup = new(pinProfile, static _ => true, () => Array.Empty<string>());
        pinState = await staleStartup.ApplyBundledStartupAsync([buildB.Observation], [proofB], [], pinState.Revision);
        Assert.Equal(pinnedRevision, Plugin(pinState, RepairPlugin).Active!.ExecutionRevision);
        Assert.Equal(pinnedRevision, Plugin(pinState, RepairPlugin).Pinned!.ExecutionRevision);
        var reselection = Assert.Single((await pinStore.PreviewBundledReselectionsAsync()).Rows, row => row.PluginId == RepairPlugin);
        Assert.True(reselection.CanConfirm, reselection.BlockedReason);

        CapturingSink pinSink = new();
        using Logger pinLogger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(pinSink).CreateLogger();
        using ProfileLease lease = ProfileLease.Acquire(pinProfile);
        using SemaphoreSlim permissionGate = new(1, 1);
        await using DownloadQueue queue = new(settings.MaxParallelDownloads, settings.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(pinProfile, lease, settings, queue, pinLogger,
                transportFactory: offline.Client, sourcePermissionCommitGate: permissionGate, acceptBundledPlugins: true);
            PluginProfileSnapshot accepted = await session.AutoAcceptBundledPluginsAsync(
                [buildB.Observation], [proofB], pinState, default);
            var afterAccept = Plugin(accepted, RepairPlugin);
            Assert.Null(afterAccept.Pinned);
            Assert.Equal(replacementRevision, afterAccept.Active!.ExecutionRevision);

            // Subsequent ordinary start without --accept-bundled-plugins retains the cleared pin and new build.
            PluginProfileSnapshot nextStart = await pinStore.ApplyBundledStartupAsync(
                [buildB.Observation], [proofB], [], accepted.Revision);
            Assert.Null(Plugin(nextStart, RepairPlugin).Pinned);
            Assert.Equal(replacementRevision, Plugin(nextStart, RepairPlugin).Active!.ExecutionRevision);
        }
        finally { await queue.StopAllAsync(); }

        Assert.Single(AcceptanceEvents(pinSink));
        LogEvent pinnedReplacement = AssertBundledAcceptance(pinSink, RepairPlugin,
            "--accept-bundled-plugins accepted bundled replacement for {PluginId} "
            + "(build {ExecutionRevision}; rollback pin cleared from {PinnedExecutionRevision}).",
            replacementRevision);
        Assert.Equal(pinnedRevision, StringProperty(pinnedReplacement, "PinnedExecutionRevision"));

        async Task<(PluginInstallationCandidate Candidate, PluginCandidateObservation Observation)> SeedCandidateAsync(
            string destination, string pluginId, bool changedBuild)
        {
            var shipped = Plugin(referenceState, pluginId);
            string path = Assert.IsType<string>(shipped.Candidates.Single().CandidatePath);
            CopyBundle(path, destination, changedBuild);
            PluginInstallationCandidate candidate = Assert.Single((await referencePlugins.Inventory.ScanAsync(destination)).Candidates,
                item => item.Kind == PluginCandidateKind.PrebuiltManifest && item.Path == Path.Combine(destination, Path.GetFileName(path)));
            var imported = await ((IPluginBundleInstaller)referencePlugins.CompilationService).ImportBundleAsync(candidate.Path);
            var artifact = Assert.IsType<PluginArtifact>(imported.Artifact);
            return (candidate, new(candidate.CandidateId, pluginId, artifact, shipped.Active!.Description, CandidatePath: candidate.Path));
        }
    }

    private static LogEvent AssertBundledAcceptance(CapturingSink sink, string pluginId, string messageTemplate, string executionRevision)
    {
        LogEvent entry = Assert.Single(AcceptanceEvents(sink), item =>
            item.MessageTemplate.Text == messageTemplate
            && item.Properties.TryGetValue("PluginId", out var id) && id is ScalarValue { Value: string loggedPluginId }
            && loggedPluginId == pluginId);
        Assert.Equal(LogEventLevel.Warning, entry.Level);
        Assert.Equal(executionRevision, StringProperty(entry, "ExecutionRevision"));
        return entry;
    }

    private static IEnumerable<LogEvent> AcceptanceEvents(CapturingSink sink) =>
        sink.Events.Where(item => item.MessageTemplate.Text.StartsWith("--accept-bundled-plugins accepted bundled ", StringComparison.Ordinal));

    private static string StringProperty(LogEvent entry, string name) =>
        Assert.IsType<string>(Assert.IsType<ScalarValue>(entry.Properties[name]).Value);

    private static DesktopSessionHost CreateHost(string profile, DesktopPluginFixtures offline, bool acceptBundledPlugins,
        ILogger? logger = null) =>
        new(profile, logger: logger,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, offline.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: offline.Client, acceptBundledPlugins: acceptBundledPlugins);

    private static string ReadRepoFile(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", relative))).ReplaceLineEndings("\n");

    private sealed class CapturingSink : ILogEventSink
    {
        internal ConcurrentQueue<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }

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
