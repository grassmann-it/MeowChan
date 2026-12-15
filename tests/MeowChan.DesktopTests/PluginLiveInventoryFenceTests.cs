using System.Net.Http;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class PluginLiveInventoryFenceTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task AllMutatingPluginAndSourceOperationsRejectBeforePluginsReadyAndLeaveStateUnchanged()
    {
        using TempDirectory profile = new();
        Config config = Configure(profile.Path);
        string statePath = StatePath(profile.Path);
        string dummySource = Path.Combine(profile.Path, "dummy-plugin.cs");
        await File.WriteAllTextAsync(dummySource, "// empty plugin fixture");

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: () => new HttpClient(new Offline()));

            Assert.False(session.IsLiveInventoryReady);
            Assert.Null(session.StartupCommittedRevision);
            Assert.Equal(PluginInventoryNotReadyException.DefaultReasonKey, session.TryGetLiveInventoryBlockReasonKey());

            // Read-only access stays permitted without mutating state.json.
            PluginProfileSnapshot initial = await session.ManagementProfileStore.ReadAsync();
            Assert.Equal(0, initial.Revision);
            Assert.False(File.Exists(statePath));

            PluginConfiguration dummyConfiguration = new("cfg-0", new SettingsSnapshot("1", Array.Empty<SettingValue>()),
                new Dictionary<string, SettingsSnapshot>(StringComparer.Ordinal));
            PluginArtifact dummyArtifact = new("comp-0", "exec-0", Path.Combine(profile.Path, "dummy.dll"),
                "00", "sdk-0", "compiler-0", Array.Empty<PluginArtifactResource>());
            PluginCandidateObservation dummyObservation = new("cand-0", "fixture.plugin", dummyArtifact, null, null, dummySource);
            BundledCandidateRepair dummyRepair = new("fixture.plugin", "old-cand", "new-cand", "slot-0",
                "/old", "/new", "exec-old", "exec-new", true, null);
            BundledCandidateReselection dummyReselection = new("fixture.plugin", "old-cand", "new-cand", "slot-0",
                "/old", "/new", "exec-old", "exec-new", "{}", null);
            PluginGrantScope dummyScope = new("4chan", "g", null);

            await AssertRejectedAsync(() => session.SetPluginEnabledAsync("fixture.plugin", true, 0, CancellationToken.None));
            await AssertRejectedAsync(() => session.SelectCandidateAsync("fixture.plugin", "cand-0", 0));
            await AssertRejectedAsync(() => session.SaveConfigurationAsync("fixture.plugin", "cand-0", dummyConfiguration, 0));
            await AssertRejectedAsync(() => session.SelectRollbackAsync("fixture.plugin", 0));
            await AssertRejectedAsync(() => session.SetGrantAsync("fixture.plugin", "filter", dummyScope, FilterDataAccess.CandidateMetadata, 0));
            await AssertRejectedAsync(() => session.ObserveCandidateAsync(dummyObservation, 0));
            await AssertRejectedAsync(() => session.ConfirmBundledRepairAsync(dummyRepair, 0));
            await AssertRejectedAsync(() => session.ReauthorizeBundledRepairAsync(dummyRepair, 0));
            await AssertRejectedAsync(() => session.ConfirmBundledChangeAsync(dummyRepair, dummyConfiguration, true, true, 0));
            await AssertRejectedAsync(() => session.ConfirmBundledReselectionAsync(dummyReselection, 0));
            await AssertRejectedAsync(() => session.ExplicitlyApproveSdkTransitionAsync("fixture.plugin", "exec-0", 0));
            await AssertRejectedAsync(() => session.ManagementProfileStore.ReportActivationFailureAsync("fixture.plugin", "exec-0", "boom", 0));
            await AssertRejectedAsync(() => session.BuildPluginSourceAsync(dummySource));
            await AssertRejectedAsync(() => session.ManagementCompilationService.CleanupAsync(
                new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), TimeSpan.Zero));
            await AssertRejectedAsync(() => session.ManagementCompilationService.CleanupOnlyAsync(
                new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal)));
            await AssertRejectedAsync(() => session.DescribeForManagementAsync(dummyArtifact));
            await AssertRejectedAsync(() => session.StartTestWorkerAsync(dummyArtifact, dummyConfiguration));
            await AssertRejectedAsync(() => session.ImportPluginFileAsync(dummySource));
            await AssertRejectedAsync(() => session.RetryProductionWorkerAsync("fixture.plugin"));
            await AssertRejectedAsync(() => session.SetSourceSwitchesAsync("fixture.plugin", "4chan", true, false, 0));

            PluginInventoryNotReadyException chanSiteError = Assert.Throws<PluginInventoryNotReadyException>(
                () => session.SetChanSiteEnabled("wizchan", true));
            Assert.Equal(PluginInventoryNotReadyException.DefaultReasonKey, chanSiteError.ReasonKey);

            PluginInventoryNotReadyException booruSiteError = Assert.Throws<PluginInventoryNotReadyException>(
                () => session.SetBooruSiteEnabled("danbooru", true));
            Assert.Equal(PluginInventoryNotReadyException.DefaultReasonKey, booruSiteError.ReasonKey);

            SourceToggleResult toggle = await DesktopSessionHost.ApplySourceToggleCoreAsync(
                session, "fixture.plugin", "4chan", true, Serilog.Core.Logger.None, CancellationToken.None);
            Assert.False(toggle.Succeeded);
            Assert.Equal(RulesPluginsEarlyCatalog.T(PluginInventoryNotReadyException.DefaultReasonKey), toggle.ErrorMessage);

            // state.json must remain untouched (no revision advance, no file created).
            Assert.False(File.Exists(statePath));
            PluginProfileSnapshot after = await session.ManagementProfileStore.ReadAsync();
            Assert.Equal(0, after.Revision);
        }
        finally
        {
            await queue.StopAllAsync();
        }
    }

    [Fact]
    public async Task RejectedMutationsDuringHeldStartupStillLetStartupReachReadyInsteadOfRecoveryFailed()
    {
        using TempDirectory profile = new();
        Configure(profile.Path);
        string statePath = StatePath(profile.Path);
        string dummySource = Path.Combine(profile.Path, "late-plugin.cs");
        await File.WriteAllTextAsync(dummySource, "// held startup fixture");

        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DesktopSessionHost host = new(profile.Path, pluginTransportFactory: () => new HttpClient(new Offline()));
        host.AfterCatalogReadableForTests = ct =>
        {
            held.TrySetResult();
            return release.Task.WaitAsync(ct);
        };

        Task startup = host.StartAsync();
        await held.Task.WaitAsync(Deadline);

        PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
        Assert.Equal(DesktopSessionState.Starting, host.State);
        Assert.False(plugins.IsLiveInventoryReady);
        Assert.False(File.Exists(statePath));

        // Attempt mutating plugin/source calls while startup is held before PluginsReady.
        await AssertRejectedAsync(() => plugins.SetPluginEnabledAsync("meowchan.official.4chan", false, 0, CancellationToken.None));
        await AssertRejectedAsync(() => plugins.ManagementProfileStore.SetEnabledAsync("meowchan.official.4chan", false, 0));
        await AssertRejectedAsync(() => plugins.ManagementCompilationService.BuildAsync(dummySource));
        await AssertRejectedAsync(() => plugins.ImportPluginFileAsync(dummySource));
        Assert.Throws<PluginInventoryNotReadyException>(() => plugins.SetChanSiteEnabled("wizchan", true));

        // Still no profile mutation before activation.
        Assert.False(File.Exists(statePath));

        release.SetResult();
        await startup.WaitAsync(Deadline);

        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.Null(host.StartupError);
        Assert.True(plugins.IsLiveInventoryReady);
        Assert.NotNull(plugins.StartupCommittedRevision);
        Assert.True(File.Exists(statePath));

        // After PluginsReady, fenced management writes succeed against the live revision.
        PluginProfileSnapshot live = await plugins.ManagementProfileStore.ReadAsync();
        PluginActivationSnapshot target = Assert.IsAssignableFrom<PluginActivationSnapshot>(live.Plugins.First());
        PluginProfileSnapshot updated = await plugins.SetPluginEnabledAsync(
            target.PluginId, !target.Enabled, live.Revision, CancellationToken.None);
        Assert.True(updated.Revision > live.Revision);
    }

    private static async Task AssertRejectedAsync(Func<Task> action)
    {
        PluginInventoryNotReadyException exception = await Assert.ThrowsAsync<PluginInventoryNotReadyException>(action);
        Assert.Equal(PluginInventoryNotReadyException.DefaultReasonKey, exception.ReasonKey);
        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    private static string StatePath(string profile) => Path.Combine(profile, "plugin-state", "state.json");

    private static Config Configure(string profile)
    {
        Config config = new()
        {
            DownloadPath = Path.Combine(profile, "media"),
            DownloadsPaused = true,
            SaveUrlsOnExit = true,
            AutomaticUpdateChecks = false,
            RecheckTimer = 3600,
            MinimumFreeSpaceGiB = 0
        };
        config.SaveConfig(profile);
        return config;
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline test transport"));
    }
}

[Collection("Avalonia global state")]
public sealed class PluginLiveInventoryUiFenceTests
{
    [Fact]
    public void PluginsPageDisablesMutatingActionsBeforeLiveInventoryReadyAndCoalescesActivation() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            Config config = new()
            {
                DownloadPath = Path.Combine(profile.Path, "media"),
                DownloadsPaused = true,
                SaveUrlsOnExit = true,
                AutomaticUpdateChecks = false,
                RecheckTimer = 3600,
                MinimumFreeSpaceGiB = 0
            };
            config.SaveConfig(profile.Path);
            string pluginFile = Path.Combine(profile.Path, "local-sample.cs");
            await File.WriteAllTextAsync(pluginFile, "// local sample");

            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
            try
            {
                await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                    transportFactory: () => new HttpClient(new Offline()));
                PluginManagementServices services = new(
                    session.ManagementProfileStore,
                    session.ManagementCompilationService,
                    session.Inventory,
                    session.PluginDirectory,
                    session.DescribeForManagementAsync,
                    session.StartTestWorkerAsync,
                    PluginProbe.ReadAsync)
                {
                    Marketplace = session.Marketplace,
                    LocalTaggerModels = session.LocalTaggerModels,
                    SetPluginEnabledAsync = session.SetPluginEnabledAsync,
                    RetryProductionWorkerAsync = session.RetryProductionWorkerAsync
                };

                using PluginsPage page = new();
                page.Attach(services);
                page.SetLiveInventoryReady(false);

                Assert.False(page.IsLiveInventoryReady);
                Assert.Equal(PluginInventoryNotReadyException.DefaultReasonKey, page.BundledReviewBlockReasonKey());

                // Coalesced back-to-back activations (F7) complete cleanly without writing or mutating state.
                Task first = page.ActivateMergedAsync(SourcesPluginsFilter.Sources);
                Task second = page.ActivateMergedAsync(SourcesPluginsFilter.AllPlugins);
                await Task.WhenAll(first, second);

                Assert.False(page.FindControl<Button>("PluginsAdd")!.IsEnabled);
                Assert.False(page.FindControl<Button>("PluginsEmptyAdd")!.IsEnabled);
                Assert.False(page.FindControl<Button>("PluginBuild")!.IsEnabled);
                Assert.False(page.FindControl<Button>("PluginProbe")!.IsEnabled);
                Assert.False(page.FindControl<Button>("PluginSave")!.IsEnabled);
                Assert.False(page.FindControl<Button>("PluginsMarketplace")!.IsEnabled);
                Assert.False(page.FindControl<Button>("PluginsLocalTagger")!.IsEnabled);

                // Direct execution attempts are rejected locally before touching disk or compiler.
                await page.ImportPluginFileAsync(pluginFile);
                await page.BuildAndTestAsync();
                await page.ProbeAsync();
                Assert.False(File.Exists(Path.Combine(session.PluginDirectory, "local-sample.cs")));
            }
            finally
            {
                await queue.StopAllAsync();
            }
        });

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline test transport"));
    }
}
