using MeowChan.Admission;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.PluginHost.Activation;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class ExperimentalSourceActivationHostTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(45);

    [Theory]
    [InlineData("https://endchan.org/demo/res/123.html#124", "https://endchan.net/demo/res/123.html", "endchan", "Endchan")]
    [InlineData("https://magrathea.endchan.net/demo/thread/123.html#124", "https://magrathea.endchan.net/demo/thread/123.html", "magrathea", "Endchan Magrathea")]
    public async Task EndchanAndMagratheaDownloadsRouteToTheirOwnSources(string input, string canonical, string sourceId, string name)
    {
        using TempDirectory profile = new();
        using DesktopPluginFixtures network = new() { RejectAll = true };
        await using DesktopSessionHost host = await StartAsync(profile.Path, network);

        var disabled = Assert.IsType<DisabledSourceMatch>(host.FindDisabledSourceForUrl(input));
        Assert.Equal(sourceId, disabled.SourceId);
        Assert.Equal(name, disabled.DisplayName);
        Assert.Equal(canonical, disabled.CanonicalUrl);
        var projection = await host.ProjectExperimentalSourceActivationAsync(input);
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, projection.Status);
        var target = Assert.IsType<ExperimentalSourceActivationTarget>(projection.Target);
        Assert.Equal("meowchan.source.endchan", target.PluginOwnerId);
        Assert.Equal(sourceId, target.SourceId);
        Assert.Equal(canonical, target.Url);
        Assert.Equal(ExperimentalSourceActivationStatus.Succeeded,
            (await host.ActivateAndAllowExperimentalSourceAsync(target).WaitAsync(Deadline)).Status);

        var lookup = Assert.IsType<DownloadLinkResolution>(Assert.Single(await host.ReadDownloadLinkTargetsAsync([input], CancellationToken.None)));
        Assert.Equal(DownloadLinkState.Ready, lookup.State);
        Assert.Equal(new DownloadLinkTarget(canonical, name, "demo"), lookup.Target);
        DesktopAdmissionResult add = await host.AddAsync(input);
        Assert.Equal(AdmissionStatus.Added, add.Status);
        var watch = Assert.Single(host.GetView().Threads);
        Assert.Equal(watch.WatchId, add.WatchId);
        DesktopAdmissionResult duplicate = await host.AddAsync(input);
        Assert.Equal(AdmissionStatus.AlreadyPresent, duplicate.Status);
        Assert.Equal(watch.WatchId, duplicate.WatchId);
        Assert.Equal(sourceId, watch.Snapshot.Id.Source);
        Assert.Equal(canonical, watch.Snapshot.Url);
        Assert.Empty(network.Requests);
    }

    [Fact]
    public async Task FiftyReadOnlyPreflightsRequestNoCapturesAndLeavingConfirmationDoesNotEnableTheSource()
    {
        using TempDirectory profile = new();
        using DesktopPluginFixtures network = new() { RejectAll = true };
        await using DesktopSessionHost host = await StartAsync(profile.Path, network);
        await host.CaptureProjectionAsync();
        DesktopProjectionStats before = host.ProjectionStats;
        for (int i = 1; i <= 50; i++)
        {
            var result = await host.ProjectExperimentalSourceActivationAsync($"https://endchan.net/demo/res/{i}.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, result.Status);
            Assert.False(result.Target!.IsEnabled);
        }

        Assert.Equal(before, host.ProjectionStats);
        Assert.Empty(host.GetView().Threads);
        Assert.Empty(network.Requests);
        var saved = await host.Plugins!.ProfileStore.ReadAsync();
        Assert.False(Assert.Single(saved.Plugins, plugin => plugin.PluginId == "meowchan.source.endchan").Enabled);
    }

    [Fact]
    public async Task ProjectionIsPassiveExactAndActiveStrictUrlsNeverRegrant()
    {
        using TempDirectory profile = new();
        using DesktopPluginFixtures network = new() { RejectAll = true };
        await using DesktopSessionHost host = await StartAsync(profile.Path, network);
        foreach (var (source, url) in new[]
        {
            ("kohlchan", "https://kohlchan.net/demo/res/123.html"),
            ("wizchan", "https://wizchan.org/demo/index.html"),
            ("endchan", "https://endchan.org/demo/res/123.html")
        })
        {
            var projection = await host.ProjectExperimentalSourceActivationAsync(url);
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, projection.Status);
            Assert.Equal(source, projection.Target!.SourceId);
            // Wizchan is an experimental site of the (enabled) vichan family: its own switch is off.
            Assert.Equal(source == "wizchan" ? ChanSourceFamilies.Vichan : "meowchan.source." + source, projection.Target.PluginOwnerId);
            Assert.Equal(source == "wizchan" ? true : null, projection.Target.OwnerEnabled);
            Assert.False(projection.Target.IsEnabled);
            Assert.False(projection.Target.IsGranted);
            if (source == "endchan") Assert.Equal("https://endchan.net/demo/res/123.html", projection.Target.Url);
        }
        Assert.Empty(network.Requests);
        Assert.Empty(host.Plugins!.Runtime.GetSnapshots());
        Assert.Empty(host.GetView().Threads);
        Assert.Empty(host.GetView().Boards);
        var invalid = await host.ProjectExperimentalSourceActivationAsync("https://wizchan.org.attacker.invalid/demo/");
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.NotRequired, invalid.Status);
        Assert.Null(invalid.Target);

        var original = (await host.ProjectExperimentalSourceActivationAsync(DesktopPluginFixtures.ThreadUrl("kohlchan"))).Target!;
        var result = await host.ActivateAndAllowExperimentalSourceAsync(original).WaitAsync(Deadline);
        Assert.Equal(ExperimentalSourceActivationStatus.Succeeded, result.Status);
        Assert.True(result.ActualState!.IsEffective);
        var policy = Assert.Single(host.GetSourceMediaIntegrityPolicies(), row => row.Snapshot.SourceId == "kohlchan");
        await host.SetSourceMediaIntegrityPermissionAsync(original.PluginOwnerId, original.SourceId, false, policy.Snapshot.Revision);
        var revoked = Assert.Single(host.GetSourceMediaIntegrityPolicies(), row => row.Snapshot.SourceId == "kohlchan");
        Assert.False(revoked.IsGranted);
        var activeStrict = await host.ProjectExperimentalSourceActivationAsync("https://kohlchan.net/demo/res/124.html");
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.NotRequired, activeStrict.Status);
        Assert.Equal(original.SessionId, activeStrict.Target!.SessionId);
        Assert.Equal(original.ProfileId, activeStrict.Target.ProfileId);
        Assert.Equal(original.PluginOwnerId, activeStrict.Target.PluginOwnerId);
        Assert.Equal(original.SourceId, activeStrict.Target.SourceId);
        Assert.Equal(original.CandidateId, activeStrict.Target.CandidateId);
        Assert.Equal(original.ExecutionRevision, activeStrict.Target.ExecutionRevision);
        Assert.Equal(original.CompilationFingerprint, activeStrict.Target.CompilationFingerprint);
        Assert.Equal(original.AssemblySha256, activeStrict.Target.AssemblySha256);
        Assert.True(activeStrict.Target.IsEnabled);
        Assert.False(activeStrict.Target.IsGranted);
        Assert.Equal(revoked, Assert.Single(host.GetSourceMediaIntegrityPolicies(), row => row.Snapshot.SourceId == "kohlchan"));
        Assert.Equal(ExperimentalSourceActivationStatus.StaleTarget,
            (await host.ActivateAndAllowExperimentalSourceAsync(original)).Status);
        // Ordinary enable (here: the Wizchan site switch of the enabled vichan family) remains a strict path,
        // with no implicit source grant.
        Assert.True(await host.SetChanSiteEnabledAsync("wizchan", true));
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.NotRequired,
            (await host.ProjectExperimentalSourceActivationAsync("https://wizchan.org/demo/")).Status);
        Assert.False(Assert.Single(host.GetSourceMediaIntegrityPolicies(), row => row.Snapshot.SourceId == "wizchan").IsGranted);
        Assert.Empty(network.Requests);
        Assert.Empty(host.Plugins.Runtime.GetSnapshots());
        Assert.Empty(host.GetView().Threads);
    }

    [Fact]
    public async Task RealGrantSaveFailureHasActivePartialStateAndExplicitRetryWithoutDeadlock()
    {
        using TempDirectory profile = new();
        using DesktopPluginFixtures network = new() { RejectAll = true };
        await using DesktopSessionHost host = await StartAsync(profile.Path, network);
        var target = (await host.ProjectExperimentalSourceActivationAsync(DesktopPluginFixtures.ThreadUrl("kohlchan"))).Target!;
        string settings = Path.Combine(profile.Path, "settings.json"), retained = settings + ".retained";
        File.Move(settings, retained);
        Directory.CreateDirectory(settings); // Real Config persistence fails independently of the plugin store.
        ExperimentalSourceActivationResult result;
        try
        {
            result = await host.ActivateAndAllowExperimentalSourceAsync(target).WaitAsync(Deadline);
            Assert.Equal(ExperimentalSourceActivationStatus.GrantFailed, result.Status);
            Assert.True(result.ActualState!.IsEnabled);
            Assert.True(result.ActualState.IsActive);
            Assert.False(result.ActualState.IsGranted);
            Assert.False(result.ActualState.IsEffective);
            Assert.True(Assert.Single((await host.Plugins!.ProfileStore.ReadAsync()).Plugins, row => row.PluginId == target.PluginOwnerId).Enabled);
        }
        finally { Directory.Delete(settings); File.Move(retained, settings); }
        var retry = Assert.IsType<ExperimentalSourceActivationTarget>(result.RetryTarget);
        Assert.True(retry.IsEnabled);
        Assert.Equal(ExperimentalSourceActivationStatus.Succeeded,
            (await host.ActivateAndAllowExperimentalSourceAsync(retry).WaitAsync(Deadline)).Status);
        Assert.True(Assert.Single(Config.LoadConfig(profile.Path).SourceMediaIntegrityPermissions).Value.AllowProviderSizeMd5Mismatch);
        Assert.Empty(network.Requests);
        Assert.Empty(host.GetView().Threads);
    }

    [Fact]
    public async Task PostSaveLifecycleExceptionAndMissingSelectedBuildRemainObservable()
    {
        using TempDirectory profile = new();
        using DesktopPluginFixtures network = new() { RejectAll = true };
        await using DesktopSessionHost host = await StartAsync(profile.Path, network);
        var target = (await host.ProjectExperimentalSourceActivationAsync(DesktopPluginFixtures.ThreadUrl("kohlchan"))).Target!;
        void FailCallback(PluginLifecycleChange _) => throw new IOException("Fixture callback failed after durable enable.");
        host.Plugins!.ProfileStore.LifecycleChanged += FailCallback;
        ExperimentalSourceActivationResult result;
        try { result = await host.ActivateAndAllowExperimentalSourceAsync(target).WaitAsync(Deadline); }
        finally { host.Plugins.ProfileStore.LifecycleChanged -= FailCallback; }
        Assert.Equal(ExperimentalSourceActivationStatus.ActivationFailed, result.Status);
        Assert.True(result.ActualState!.IsEnabled);
        Assert.True(result.ActualState.IsActive);
        Assert.False(result.ActualState.IsGranted);
        Assert.Equal(ExperimentalSourceActivationStatus.Succeeded,
            (await host.ActivateAndAllowExperimentalSourceAsync(result.RetryTarget!).WaitAsync(Deadline)).Status);

        var endchan = (await host.ProjectExperimentalSourceActivationAsync("https://endchan.net/demo/")).Target!;
        var saved = await host.Plugins.ProfileStore.ReadAsync();
        await host.Plugins.ProfileStore.ReportActivationFailureAsync(endchan.PluginOwnerId, endchan.ExecutionRevision, "Fixture unavailable build", saved.Revision);
        var missing = await host.ProjectExperimentalSourceActivationAsync(endchan.Url);
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.Unavailable, missing.Status);
        Assert.Null(missing.Target);
        Assert.Equal(ExperimentalSourceActivationStatus.StaleTarget,
            (await host.ActivateAndAllowExperimentalSourceAsync(endchan)).Status);
        Assert.Empty(network.Requests);
    }

    private static async Task<DesktopSessionHost> StartAsync(string profile, DesktopPluginFixtures fixture)
    {
        new Config { DownloadPath = Path.Combine(profile, "media"), DownloadsPaused = true,
            AutomaticUpdateChecks = false, MinimumFreeSpaceGiB = 0 }.SaveConfig(profile);
        DesktopSessionHost host = new(profile,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, fixture.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: fixture.Client);
        try
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            return host;
        }
        catch { await host.DisposeAsync(); throw; }
    }
}
