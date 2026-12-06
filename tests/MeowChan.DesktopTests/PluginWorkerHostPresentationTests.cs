using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PluginWorkerHostPresentationTests
{
    private const string FourChanPluginId = "fixture.workerhost.fourchan";
    private const string VichanPluginId = "fixture.workerhost.vichan";
    private const string FilterPluginId = "fixture.workerhost.filter";
    private const string IdlePluginId = "fixture.workerhost.idle";

    [Fact]
    public void GroupsSharedMultiSlotWorkersByProcessIdFiltersDisabledFamilySitesAndExcludesIdleOrStopped()
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            PluginCatalogEntry fourChan = CatalogEntry(FourChanPluginId, "4chan", "exec-4chan",
                [Source("4chan", "4chan")]);
            PluginCatalogEntry vichan = CatalogEntry(VichanPluginId, "Vichan Family", "exec-vichan",
                [Source("lainchan", "Lainchan"), Source("dobrochan", "Dobrochan"), Source("8kun", "8kun")]);
            PluginCatalogEntry filter = FilterCatalogEntry(FilterPluginId, "Image Filter", "exec-filter");
            PluginCatalogEntry idle = CatalogEntry(IdlePluginId, "Idle Source", "exec-idle",
                [Source("idle", "Idle Site")]);

            PluginProductionWorkerSnapshot[] snapshots =
            [
                new(FilterPluginId, new(new("slot-filter", "exec-filter", "cfg"), "ready", 4900, null, null, [])),
                new(FourChanPluginId, new(new("slot-4chan", "exec-4chan", "cfg"), "ready", 4821, null, null, [])
                {
                    SharingGroup = "bundled-sources",
                    SlotCapacity = 8
                }),
                new(VichanPluginId, new(new("slot-vichan", "exec-vichan", "cfg"), "running", 4821, null, null, [])
                {
                    SharingGroup = "bundled-sources",
                    SlotCapacity = 8
                }),
                new(IdlePluginId, new(new("slot-idle", "exec-idle", "cfg"), "idle", null, null, null, [])),
                new("fixture.workerhost.dead", new(new("slot-dead", "exec-dead", "cfg"), "unavailable", 4999, "worker-exit", "Crashed", []))
            ];

            IReadOnlyList<PluginWorkerHostGroup> groups = PluginWorkerHostPresentation.Group(
                snapshots,
                [fourChan, vichan, filter, idle],
                getSourceSiteEnabled: (owner, site) => owner == VichanPluginId && site == "8kun" ? false : null);

            Assert.Equal(2, groups.Count);
            PluginWorkerHostGroup shared = groups[0];
            PluginWorkerHostGroup dedicated = groups[1];

            Assert.True(shared.IsSharedHost);
            Assert.Equal(4821, shared.ProcessId);
            Assert.Equal(2, shared.Slots.Count);
            Assert.Equal(8, shared.EffectiveCapacity);
            Assert.Equal(["4chan", "Dobrochan", "Lainchan"], shared.MemberLabels);
            Assert.Equal(
                Texts.T("plugins.workerHost.sharedRow", 4821, 2, 8, "4chan, Dobrochan, Lainchan"),
                PluginWorkerHostPresentation.DescribeOverviewRow(shared));

            Assert.False(dedicated.IsSharedHost);
            Assert.Equal(4900, dedicated.ProcessId);
            Assert.Single(dedicated.Slots);
            Assert.Equal(["Image Filter"], dedicated.MemberLabels);
            Assert.Equal(
                Texts.T("plugins.workerHost.dedicatedRow", 4900, "Image Filter"),
                PluginWorkerHostPresentation.DescribeOverviewRow(dedicated));

            Assert.Equal(
                Texts.T("plugins.workerHost.sharedWith", 4821, 2, 8, "Dobrochan, Lainchan"),
                PluginWorkerHostPresentation.DescribeForPlugin(groups, FourChanPluginId));
            Assert.Equal(
                Texts.T("plugins.workerHost.sharedWith", 4821, 2, 8, "4chan, Dobrochan"),
                PluginWorkerHostPresentation.DescribeForSource(groups, VichanPluginId, "lainchan"));
            Assert.Equal(
                Texts.T("plugins.workerHost.dedicatedSelf", 4900),
                PluginWorkerHostPresentation.DescribeForPlugin(groups, FilterPluginId));
            Assert.Null(PluginWorkerHostPresentation.DescribeForPlugin(groups, IdlePluginId));

            Assert.Equal(Texts.T("plugins.workerHost.idleShared", 8), PluginWorkerHostPresentation.DescribeIdlePolicy(8));
            Assert.Equal(Texts.T("plugins.workerHost.idleDedicated"), PluginWorkerHostPresentation.DescribeIdlePolicy(1));

            // Technical details include the shared worker host line alongside worker state.
            string hostLine = PluginWorkerHostPresentation.DescribeForPlugin(groups, FourChanPluginId)!;
            IReadOnlyList<PluginTechnicalDetail> details = PluginTechnicalDetails.Create(fourChan, snapshots[1].Worker, hostLine);
            PluginTechnicalDetail workerDetail = Assert.Single(details, item => item.Key == "worker");
            Assert.Contains("ready", workerDetail.Value, StringComparison.Ordinal);
            Assert.Contains(hostLine, workerDetail.Value, StringComparison.Ordinal);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void SinglePluginInSharedHostReportsAloneWithoutFabricatingPeers()
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            PluginCatalogEntry fourChan = CatalogEntry(FourChanPluginId, "4chan", "exec-4chan", [Source("4chan", "4chan")]);
            PluginProductionWorkerSnapshot[] snapshots =
            [
                new(FourChanPluginId, new(new("slot-only", "exec-4chan", "cfg"), "ready", 5100, null, null, [])
                {
                    SharingGroup = "bundled-sources",
                    SlotCapacity = 8
                })
            ];

            IReadOnlyList<PluginWorkerHostGroup> groups = PluginWorkerHostPresentation.Group(snapshots, [fourChan]);
            PluginWorkerHostGroup host = Assert.Single(groups);
            Assert.True(host.IsSharedHost);
            Assert.Equal(
                Texts.T("plugins.workerHost.sharedAlone", 5100, 1, 8),
                PluginWorkerHostPresentation.DescribeForPlugin(groups, FourChanPluginId));
            Assert.Equal(
                Texts.T("plugins.workerHost.sharedAlone", 5100, 1, 8),
                PluginWorkerHostPresentation.DescribeForSource(groups, FourChanPluginId, "4chan"));
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void SourcesAndPluginsPagesDisplaySharedWorkerHostsAndUpdateWhenPeersJoin() => OnUiAsync(async () =>
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        PluginProfileStore store = new(temp.Path);
        PluginCandidateObservation fourChanObs = new("cand-4chan", FourChanPluginId,
            Artifact("exec-4chan"), Description(FourChanPluginId, "4chan", [Source("4chan", "4chan")]),
            CandidatePath: Path.Combine(temp.Path, "fourchan.plugin.json"));
        PluginCandidateObservation danbooruObs = new("cand-danbooru", VichanPluginId,
            Artifact("exec-danbooru"), Description(VichanPluginId, "Danbooru", [Source("danbooru", "Danbooru")]),
            CandidatePath: Path.Combine(temp.Path, "danbooru.plugin.json"));
        PluginProfileSnapshot profile = await store.ApplyStartupAsync([fourChanObs, danbooruObs], 0);
        string fourChanCfg = profile.Plugins.Single(p => p.PluginId == FourChanPluginId).Active!.Configuration.Revision;
        string danbooruCfg = profile.Plugins.Single(p => p.PluginId == VichanPluginId).Active!.Configuration.Revision;

        IReadOnlyList<PluginProductionWorkerSnapshot> liveWorkers = Array.Empty<PluginProductionWorkerSnapshot>();
        PluginManagementServices services = new(store, new PassiveCompiler(), new PassiveInventory(
            new PluginInstallationCandidate(fourChanObs.CandidateId, fourChanObs.CandidatePath!, PluginCandidateKind.PrebuiltManifest, 100, Array.Empty<PluginBuildDiagnostic>()),
            new PluginInstallationCandidate(danbooruObs.CandidateId, danbooruObs.CandidatePath!, PluginCandidateKind.PrebuiltManifest, 100, Array.Empty<PluginBuildDiagnostic>())),
            temp.Path,
            (_, _) => throw new InvalidOperationException("Passive worker-host test described a worker."),
            (_, _, _) => throw new InvalidOperationException("Passive worker-host test started a worker."),
            (_, _, _, _, _) => throw new InvalidOperationException("Passive worker-host test probed a source."))
        {
            GetProductionWorkerSnapshots = () => liveWorkers,
            GetSharedPluginsPerWorker = () => 8
        };

        SourcesPage sources = new();
        PluginsPage plugins = sources.PluginManagement;
        Window window = Show(sources, width: 1414);
        try
        {
            plugins.Attach(services);
            await sources.ActivateAsync();
            Layout(window);

            // Idle state: Sources overview shows the configured multi-slot policy instead of inventing live PIDs.
            Border overviewWorkersPanel = sources.FindControl<Border>("SourceOverviewWorkersPanel")!;
            StackPanel overviewWorkers = sources.FindControl<StackPanel>("SourceOverviewWorkers")!;
            Assert.True(overviewWorkersPanel.IsVisible);
            TextBlock idleRow = Assert.Single(overviewWorkers.Children.OfType<TextBlock>());
            Assert.Equal(Texts.T("plugins.workerHost.idleShared", 8), idleRow.Text);

            // Wide AllPlugins view without selection shows PluginOverviewPanel while keeping PluginDetailCard closed.
            plugins.SetFilter(SourcesPluginsFilter.AllPlugins);
            Layout(window);
            Assert.False(plugins.FindControl<Border>("PluginDetailCard")!.IsVisible);
            Assert.True(plugins.FindControl<Border>("PluginOverviewPanel")!.IsVisible);
            Assert.Equal(Texts.T("plugins.workerHost.idleShared", 8),
                Assert.Single(plugins.FindControl<StackPanel>("PluginOverviewWorkers")!.Children.OfType<TextBlock>()).Text);

            // Both bundled source plugins now share PID 4821 in the multi-slot host.
            liveWorkers =
            [
                new(FourChanPluginId, new(new("slot-a", "exec-4chan", fourChanCfg), "ready", 4821, null, null, [])
                {
                    SharingGroup = "bundled-sources",
                    SlotCapacity = 8
                }),
                new(VichanPluginId, new(new("slot-b", "exec-danbooru", danbooruCfg), "ready", 4821, null, null, [])
                {
                    SharingGroup = "bundled-sources",
                    SlotCapacity = 8
                })
            ];
            await plugins.RefreshAsync();
            plugins.SetFilter(SourcesPluginsFilter.Sources);
            Layout(window);

            TextBlock sharedOverviewRow = Assert.Single(overviewWorkers.Children.OfType<TextBlock>());
            Assert.Equal(Texts.T("plugins.workerHost.sharedRow", 4821, 2, 8, "4chan, Danbooru"), sharedOverviewRow.Text);

            // Source detail shows that 4chan shares PID 4821 with Danbooru.
            sources.SelectSource("4chan");
            Layout(window);
            TextBlock sourceWorker = sources.FindControl<TextBlock>("SourcePluginWorker")!;
            Assert.True(sourceWorker.IsVisible);
            Assert.Equal(Texts.T("plugins.workerHost.sharedWith", 4821, 2, 8, "Danbooru"), sourceWorker.Text);
            Assert.Equal(sourceWorker.Text, AutomationProperties.GetName(sourceWorker));

            // Plugin detail status card also shows the shared worker peers.
            plugins.SelectSourcePlugin(fourChanObs.CandidateId, details: true);
            Layout(window);
            TextBlock pluginWorker = plugins.FindControl<TextBlock>("PluginStatusWorker")!;
            Assert.True(pluginWorker.IsVisible);
            Assert.Equal(Texts.T("plugins.workerHost.sharedWith", 4821, 2, 8, "Danbooru"), pluginWorker.Text);
        }
        finally
        {
            window.Close();
            sources.EndLifetime();
            Texts.SetLanguage(previous);
        }
    });

    [Fact]
    public void WorkerHostKeysExistInAllTenLanguagePacksWithoutExactEnglishCopies()
    {
        string[] keys =
        [
            "plugins.workerHost.title",
            "plugins.workerHost.idleShared",
            "plugins.workerHost.idleDedicated",
            "plugins.workerHost.sharedRow",
            "plugins.workerHost.dedicatedRow",
            "plugins.workerHost.sharedWith",
            "plugins.workerHost.sharedAlone",
            "plugins.workerHost.dedicatedSelf",
            "plugins.worker.crashIsolationPending"
        ];
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), "Missing EN key: " + key);
            Assert.True(BuiltInCatalog.German.ContainsKey(key), "Missing DE key: " + key);
        }
        Assert.Empty(Texts.ValidateBuiltInCatalogs());

        foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"Missing {key} in {code}");
                string text = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), $"Empty {key} in {code}");
                Assert.NotEqual(BuiltInCatalog.English[key], text);
            }
        }
    }

    private static void OnUiAsync(Func<Task> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(test());
    });

    private static Window Show(Control content, double width = 1414, double height = 850)
    {
        Window window = new() { Width = width, Height = height, Content = content, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        Layout(window);
        return window;
    }

    private static void Layout(TopLevel root)
    {
        Dispatcher.UIThread.RunJobs();
        root.UpdateLayout();
    }

    private static SourceDescription Source(string id, string name)
    {
        string host = id + ".example.test";
        return new(id, name, new Uri("https://" + host + "/"),
            SourceCapabilities.ThreadRead | SourceCapabilities.OriginalMedia,
            [new UrlRoute(SourceResourceKind.Thread, host, "/{board}/thread/{thread}", IsCanonical: true)],
            [new HttpHostDeclaration(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
            new("1", []));
    }

    private static PluginDescription Description(string pluginId, string name, IReadOnlyList<SourceDescription> sources) =>
        new(pluginId, name, "1.0.0", SdkContract.Version, "Worker host test plugin.", sources, [], new("1", []), []);

    private static PluginArtifact Artifact(string execution) =>
        new("compile-" + execution, execution, "/fixture/" + execution + ".dll",
            new string('a', 64), new string('b', 64), new string('c', 64), []);

    private static PluginCatalogEntry CatalogEntry(string pluginId, string name, string execution, IReadOnlyList<SourceDescription> sources)
    {
        PluginDescription description = Description(pluginId, name, sources);
        PluginArtifact artifact = Artifact(execution);
        PluginCandidateSnapshot candidate = new("cand-" + execution, pluginId, artifact, description, true, null, "/bundled/" + execution + ".plugin.json");
        PluginReleaseSnapshot release = new(candidate.CandidateId, artifact, description, new("cfg", new("1", []), new Dictionary<string, SettingsSnapshot>()));
        PluginActivationSnapshot activation = new(pluginId, true, 1, candidate.CandidateId, release, null, null, null, [candidate], null);
        return new(candidate.CandidateId, pluginId, candidate.CandidateId, null, description, activation, candidate, Array.Empty<PluginBuildDiagnostic>());
    }

    private static PluginCatalogEntry FilterCatalogEntry(string pluginId, string name, string execution)
    {
        FilterDescription filter = new("fixture-filter", name, "Checks media.", FilterDataAccess.OriginalImage, new("1", []), ["image/png"]);
        PluginDescription description = new(pluginId, name, "1.0.0", SdkContract.Version, "Worker host filter plugin.", [], [filter], new("1", []), []);
        PluginArtifact artifact = Artifact(execution);
        PluginCandidateSnapshot candidate = new("cand-" + execution, pluginId, artifact, description, true, null, "/bundled/" + execution + ".plugin.json");
        PluginReleaseSnapshot release = new(candidate.CandidateId, artifact, description, new("cfg", new("1", []), new Dictionary<string, SettingsSnapshot>()));
        PluginActivationSnapshot activation = new(pluginId, true, 1, candidate.CandidateId, release, null, null, null, [candidate], null);
        return new(candidate.CandidateId, pluginId, candidate.CandidateId, null, description, activation, candidate, Array.Empty<PluginBuildDiagnostic>());
    }

    private sealed class PassiveInventory(params PluginInstallationCandidate[] candidates) : IPluginInstallationInventory
    {
        public Task<PluginInventory> ScanAsync(string directory, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PluginInventory(candidates, false, Array.Empty<PluginBuildDiagnostic>()));
    }

    private sealed class PassiveCompiler : IPluginCompilationService
    {
        private static InvalidOperationException Fail() => new("Passive worker-host test invoked compilation.");
        public Task<PluginBuildResult> BuildAsync(string sourcePath, IReadOnlyList<PluginResourceInput>? resources = null,
            CancellationToken cancellationToken = default) => throw Fail();
        public Task<PluginArtifact?> FindArtifactAsync(string executionRevision, CancellationToken cancellationToken = default) => throw Fail();
        public Task<PluginCacheCleanupResult> CleanupAsync(IReadOnlySet<string> retainedExecutionRevisions,
            IReadOnlySet<string> retainedCompilationFingerprints, TimeSpan minimumAge,
            CancellationToken cancellationToken = default) => throw Fail();
    }
}
