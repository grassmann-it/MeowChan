using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginHost.Filters;
using MeowChan.PluginHost.Taggers;
using MeowChan.Persistence;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.Distribution;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.Desktop;

/// <summary>One profile's optional process runtime. Registry objects and archive stores never cross IPC.</summary>
internal sealed partial class PluginSession : IAsyncDisposable
{
    internal sealed record StartupRepairNotice(string Message, string Details);

    private const string DanbooruPluginId = "meowchan.official.danbooru";
    private readonly object _state = new object();
    private readonly (string SourceDirectory, ProfileSnapshotFile[] Files)? _startupPluginCopy;
    private readonly Dictionary<string, PluginActivationSnapshot> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPluginWorkerClient> _clients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _clientGates = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _services = new();
    private readonly HashSet<Task> _draining = new();
    private readonly FilterStageCoordinator _filterStages;
    private readonly Dictionary<string, PluginHostHttp> _pluginHttp = new(StringComparer.Ordinal);
    private readonly HttpClient _transport;
    private readonly RequestPolicyState _httpPolicy;
    private readonly DownloadQueue _queue;
    private readonly ILogger _logger;
    private readonly Config _config;
    private readonly string _shippedDirectory;
    private readonly bool _acceptBundledPlugins;
    // The saved size/MD5 exceptions as this session started with them; narrowed by RepairRestrictedSourceIds.
    private readonly SourceMediaIntegrityPermission[] _savedSourcePermissions;
    // Written only by startup (Volatile), read by the store's live restriction callback.
    private string[] _repairRestrictedSourceIds;
    private readonly PluginWorkerLaunch _launch;
    private readonly string _workerWorkspaceRoot;
    private int _workspaceSweepStarted;
    private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
    private readonly Dictionary<PluginSourceImageBoard, string> _sourceOwners = new();
    private readonly HashSet<string> _bundledPluginIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bundledCandidateIds = new(StringComparer.Ordinal);
    private string[] _warnings = Array.Empty<string>();
    private StartupRepairNotice? _startupRepairWarning;
    private bool _disposed;
    // The read-only startup probe, begun at most once before StartAsync (see BeginProbe).
    private Task<StartupProbe>? _probe;
    private CancellationTokenSource? _probeCancellation;

    internal PluginProfileStore ProfileStore { get; }
    internal IPluginCompilationService CompilationService { get; }
    internal IPluginInstallationInventory Inventory { get; }
    internal PluginWorkerManager Runtime { get; }
    /// <summary>Effective per-worker slot sharing limit applied when this session's runtime started.</summary>
    internal int SharedPluginsPerWorkerLimit { get; }
    internal LocalTaggerModelStore LocalTaggerModels { get; }
    internal MarketplaceSession Marketplace { get; }
    internal string PluginDirectory { get; }
    /// <summary>The own on/off switch of each site of an engine-family chan plugin (the plugin stays the master switch).</summary>
    internal ChanSiteSwitches SiteSwitches { get; }
    internal IReadOnlyList<PluginSourceImageBoard> Sources { get; private set; } = Array.Empty<PluginSourceImageBoard>();
    internal IReadOnlyList<string> Warnings => Volatile.Read(ref _warnings);
    internal StartupRepairNotice? StartupRepairWarning => Volatile.Read(ref _startupRepairWarning);
    // Observation only: the early probe's completion, never its result.
    internal Task? StartupProbeForTests { get { lock (_state) return _probe; } }

    internal PluginSession(string profileDirectory, ProfileLease profileLease, Config config, DownloadQueue queue, ILogger logger,
        Func<HttpClient>? transportFactory = null,
        Func<string, string, SourceMediaIntegrityPolicyService>? sourceMediaIntegrityPolicyFactory = null,
        SemaphoreSlim? sourcePermissionCommitGate = null, TimeProvider? httpClock = null, bool acceptBundledPlugins = false)
    {
        _queue = queue; _logger = logger; _config = config ?? throw new ArgumentNullException(nameof(config));
        _httpPolicy = new RequestPolicyState(httpClock);
        DanbooruUserAgent = new(profileLease, _state);
        _acceptBundledPlugins = acceptBundledPlugins;
        _sourceMediaIntegrityPolicyFactory = sourceMediaIntegrityPolicyFactory;
        string applicationDirectory = ProcessEntry.PayloadDirectory();
        PluginDirectory = Path.Combine(profileDirectory, "plugins");
        _startupPluginCopy = profileLease.StartupPluginCopy;
        LocalTaggerModels = new(profileLease, config.LocalTaggerSettings()) { MeasureVerificationReads = queue.MeasureVerificationReads };
        SiteSwitches = new ChanSiteSwitches(profileDirectory, logger);
        _shippedDirectory = Path.Combine(applicationDirectory, "plugins");
        _savedSourcePermissions = config.SourceMediaIntegrityPermissions.Values.Where(permission => permission.AllowProviderSizeMd5Mismatch).ToArray();
        // Until the plugin profile is read, every saved exception restricts (nothing is known to be retired yet).
        _repairRestrictedSourceIds = RepairRestrictedSourceIds(_savedSourcePermissions, null, Array.Empty<PluginCandidateObservation>());
        string compilerDirectory = Path.Combine(applicationDirectory, "plugin-compiler");
        string executableSuffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        string apphost = Path.Combine(AppContext.BaseDirectory, "MeowChan" + executableSuffix);
        string compilerHelper = Path.Combine(compilerDirectory, "MeowChan.PluginCompiler" + executableSuffix);
        bool standaloneCompiler = File.Exists(compilerHelper);
        CompilationService = new PluginCompilationService(new PluginCompilerOptions(
            standaloneCompiler ? compilerHelper : Environment.ProcessPath ?? apphost, compilerDirectory,
            Path.Combine(profileDirectory, "plugin-cache"))
        {
            EntryArgument = standaloneCompiler ? null : ProcessEntry.CompilerSwitch
        });
        Inventory = new PluginInstallationInventory();
        ProfileStore = new PluginProfileStore(profileDirectory, InitiallyEnablePlugin, () =>
        {
            lock (_state)
                return Sources.Where(source => source.MediaIntegrityPolicy is SourceMediaIntegrityPolicyService policy && policy.GetView().IsGranted)
                    .Select(source => source.Name).Concat(Volatile.Read(ref _repairRestrictedSourceIds)).Distinct(StringComparer.Ordinal).ToArray();
        }, sourcePermissionCommitGate)
        {
            SupersededBundledPlugins = ChanSourceFamilies.Successors, Logger = logger,
            MarketplacePackageIdForCandidatePath = MarketplaceStore.PackageIdForCandidatePath,
            CheckArtifactAsync = (artifact, id, path, token) => Marketplace!.CheckArtifactAsync(artifact, id, path, token)
        };
        ManagementProfileStore = new FencedPluginProfileStore(this, ProfileStore);
        ManagementCompilationService = new FencedPluginCompilationService(this, CompilationService);
        Marketplace = new(profileLease, ManagementProfileStore, (IPluginBundleInstaller)CompilationService, LocalTaggerModels, DescribeForManagementAsync);
        SharedPluginsPerWorkerLimit = Math.Clamp(config.PluginSourcesPerWorker,
            Config.PluginSourcesPerWorkerMinimum, Config.PluginSourcesPerWorkerMaximum);
        Config.PluginLimitOptions pluginLimits = config.GetPluginLimitOptions().Clamped();
        Runtime = new PluginWorkerManager(new PluginWorkerOptions
        {
            MaximumProductionWorkers = config.PluginMaximumProductionWorkers,
            MaximumSharedPluginsPerWorker = SharedPluginsPerWorkerLimit,
            SharedCrashIsolationThreshold = Config.ClampPluginCrashIsolationThreshold(config.PluginSharedCrashIsolationThreshold),
            MaximumConsecutiveFailedStarts = pluginLimits.ConsecutiveFailedStartLimit,
            ExitDrainGraceSeconds = pluginLimits.ExitDrainGraceSeconds,
            // Startup describes use the test-worker admission; the runtime contract allows two.
            MaximumTestWorkers = StartupProbeLanes,
            IdleTimeout = TimeSpan.FromMinutes(config.PluginWorkerIdleMinutes),
            SourceHeapLimitBytes = (long)config.PluginSourceHeapMiB * 1024 * 1024,
            FilterHeapLimitBytes = (long)config.PluginFilterHeapMiB * 1024 * 1024,
            Gen0BudgetBytes = (long)config.PluginWorkerGen0BudgetMiB * 1024 * 1024,
            ExternalTemporaryBytes = () => _filterStages?.Snapshot.StagedBytes ?? 0
        })
        {
            MeasureRecoveryReads = queue.MeasureVerificationReads,
            PrepareArtifactForStartAsync = Marketplace.PrepareArtifactForStartAsync
        };
        _filterStages = new FilterStageCoordinator(profileDirectory, profileLease,
            new FilterStageOptions { WorkerTemporaryBytes = Runtime.GetTemporaryBytes });
        string working = Path.Combine(profileDirectory, "plugin-workers");
        _workerWorkspaceRoot = working;
        string workerHelper = Path.Combine(applicationDirectory, "plugin-worker", "MeowChan.PluginWorker" + executableSuffix);
        _launch = File.Exists(workerHelper)
            ? new PluginWorkerLaunch(workerHelper, Array.Empty<string>(), working)
            : new PluginWorkerLaunch(Environment.ProcessPath ?? apphost, [ProcessEntry.WorkerSwitch], working);
        // The optional factory only replaces network transport; this session owns the returned client.
        _usesTestTransport = transportFactory != null;
        HttpClient? transport = CreateSessionTransport(transportFactory);
        try
        {
            ProfileStore.LifecycleChanged += OnLifecycleChanged;
            ProfileStore.GrantChanged += OnGrantChanged;
            Runtime.ProductionRecoveryChanged += OnProductionRecoveryChanged;
            _transport = transport;
            transport = null;
        }
        finally
        {
            transport?.Dispose();
        }
    }

    private bool InitiallyEnablePlugin(string pluginId)
    {
        if (ExperimentalSourceActivationPolicy.InitiallyEnabled(pluginId)) return true;
        lock (_state) return SiteSwitches.UsesBundledDefaults && _bundledPluginIds.Contains(pluginId);
    }

    internal async Task<PluginProfileSnapshot> SetPluginEnabledAsync(string pluginId, bool enabled, long revision,
        CancellationToken cancellationToken)
    {
        EnsureLiveInventoryReady("plugins.setEnabled");
        PluginProfileSnapshot snapshot = await ProfileStore.SetEnabledAsync(pluginId, enabled, revision, cancellationToken).ConfigureAwait(false);
        UpdateCachedProfileSnapshot(snapshot);
        return snapshot;
    }

    private readonly bool _usesTestTransport;

    private static HttpClient CreateSessionTransport(Func<HttpClient>? factory)
    {
        if (factory?.Invoke() is { } transport) return transport;
        return PluginHostHttp.CreateTransport();
    }

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        bool succeeded = false;
        using MeowChan.Diagnostics.PerformanceDiagnostics.Measurement span = PluginStartupDiagnostics.Span("total");
        try
        {
            await StartCoreAsync(cancellationToken).ConfigureAwait(false);
            succeeded = true;
        }
        finally { LogStartupPhase("total", null, started, succeeded); }
    }

    /// <summary>What the read-only probe observed; activation consumes it unchanged and in inventory order.</summary>
    private sealed record StartupProbe(PluginProfileSnapshot Previous, PluginInstallationCandidate[] Ordered,
        HashSet<string> ShippedIds, PluginCandidateObservation[] Probed, List<string> Warnings,
        IReadOnlyDictionary<string, string>? LocalMoves);

    /// <summary>
    /// Starts the read-only part of plugin startup (profile read, inventory, import, describe) in the background,
    /// at most once, so it can overlap other startup work. It never writes the plugin
    /// profile, activates, grants or routes anything: StartAsync awaits it and then
    /// performs provenance, activation and adapters unchanged. The probe ends with the session lifetime or
    /// <paramref name="cancellationToken"/>; DisposeAsync waits until it has (describe workers reaped).
    /// </summary>
    internal void BeginProbe(CancellationToken cancellationToken, DesktopStartup? startup = null)
    {
        lock (_state)
        {
            if (_disposed || _probe != null) return;
            CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            _probeCancellation = source;
            // Never on the caller's (UI) thread: even the synchronous prefix reads files.
            _probe = Task.Run(() => ProbeAsync(source.Token, startup), CancellationToken.None);
        }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        CancellationToken token = linked.Token;
        Task<StartupProbe>? early;
        CancellationTokenSource? earlyCancellation;
        lock (_state) { early = _probe; earlyCancellation = _probeCancellation; }
        StartupProbe probe;
        if (early is null) probe = await ProbeAsync(token).ConfigureAwait(false);
        else
        {
            // This start's token also ends the early probe, and startup returns only after the probe has
            // really stopped, as when it ran inline: no describe worker or cache write outlives StartAsync.
            Task<StartupProbe> pending = early;
            using (token.Register(static source => CancelQuietly((CancellationTokenSource)source!), earlyCancellation))
                probe = await MeasureStartupAsync("probe-wait", null, () => pending).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        (PluginProfileSnapshot previous, PluginInstallationCandidate[] ordered, HashSet<string> shippedIds,
            PluginCandidateObservation[] probed, List<string> warnings, IReadOnlyDictionary<string, string>? localMoves) = probe;
        // An exception owned by a replaced single-site plugin that already left the profile restricts nothing any more.
        Volatile.Write(ref _repairRestrictedSourceIds, RepairRestrictedSourceIds(_savedSourcePermissions, previous, probed));
        if (_config.Origin == ProfileOrigin.ConfirmedNew) SiteSwitches.EnableBundledDefaultsForNewProfile();
        // Before any adapter exists: a site of a family plugin takes over its replaced single-site plugin's state.
        SiteSwitches.MigrateFrom(previous);
        List<PluginCandidateObservation> observations = new();
        List<DeliveredCandidateProvenance> delivered = new();
        MeowChan.Diagnostics.PerformanceDiagnostics.Measurement provenance = PluginStartupDiagnostics.Span("provenance");
        for (int index = 0; index < ordered.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            PluginInstallationCandidate candidate = ordered[index];
            PluginCandidateObservation observation = probed[index];
            if (shippedIds.Contains(candidate.CandidateId) && observation is { Problem: null, Artifact: not null, Description: not null })
            {
                try
                {
                    using MeowChan.Diagnostics.PerformanceDiagnostics.Measurement proof = PluginStartupDiagnostics.Span("provenance-candidate",
                        MeowChan.Diagnostics.PerformanceDiagnostics.Enabled ? Path.GetFileName(candidate.Path) : null);
                    delivered.Add(await PluginInstallationInventory.RecordDeliveredAsync(_shippedDirectory, candidate,
                        observation.Artifact, observation.Description, token).ConfigureAwait(false));
                    lock (_state)
                    {
                        _bundledPluginIds.Add(observation.Description.PluginId);
                        _bundledCandidateIds.Add(candidate.CandidateId);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
                {
                    observation = observation with { Problem = "Delivered provenance validation failed: " + exception.Message };
                }
            }
            observations.Add(observation);
            if (observation.Problem is not null) warnings.Add(observation.Problem);
        }
        provenance.Dispose();
        PluginStartupDiagnostics.RecordResources("plugin.startup.activation", "begin", Runtime);
        PluginProfileSnapshot activated = await MeasureStartupAsync("activation", null,
            () => ProfileStore.ApplyBundledStartupAsync(observations, delivered, Volatile.Read(ref _repairRestrictedSourceIds),
                previous.Revision, token, localMoves)).ConfigureAwait(false);
        if (_acceptBundledPlugins)
            activated = await AutoAcceptBundledPluginsAsync(observations, delivered, activated, token).ConfigureAwait(false);
        PluginStartupDiagnostics.RecordResources("plugin.startup.activation", "end", Runtime);
        // A replaced single-site chan plugin whose site switch holds its state leaves the profile (backup kept) and its
        // cached builds go through the cache cleanup; its record would only show a stale state and keep files alive.
        activated = await RetireReplacedSingleSitePluginsAsync(activated, token).ConfigureAwait(false);
        // The plugins retired just now leave their (owner-keyed, unusable) exceptions behind as well.
        Volatile.Write(ref _repairRestrictedSourceIds, RepairRestrictedSourceIds(_savedSourcePermissions, activated, probed));
        foreach (PluginActivationSnapshot activation in activated.Plugins)
            PluginStartupDiagnostics.LogActivationProblem(_logger, activation);
        IReadOnlySet<string> repairIds = await ReadStartupRepairIdsAsync(activated.Revision, token).ConfigureAwait(false);
        var repairWarnings = activated.Plugins.Where(plugin => repairIds.Contains(plugin.PluginId))
            .Select(plugin => (Name: BundledRepairPresentation.DisplayName(plugin.PluginId, activated, plugin.StartupCandidateId),
                plugin.Problem)).ToArray();
        StartupRepairNotice? repairNotice = repairWarnings.Length == 0 ? null : new(
            string.Join("\n", repairWarnings.Select(warning => Texts.T("plugins.repair.startup", warning.Name))),
            string.Join("\n", repairWarnings.Where(warning => warning.Problem is not null)
                .Select(warning => warning.Name + ": " + warning.Problem)));
        long adaptersStarted = Stopwatch.GetTimestamp();
        using MeowChan.Diagnostics.PerformanceDiagnostics.Measurement adapters = PluginStartupDiagnostics.Span("adapters-routing");
        lock (_state) _grants = activated;
        // A bundled identity replaced by its delivered family plugin keeps its record but never owns a source again.
        IReadOnlySet<string> superseded = SupersededBundledPlugins.InProfile(activated, ChanSourceFamilies.Successors);
        List<(PluginActivationSnapshot Activation, PluginDescription Description)> descriptions = activated.Plugins
            .Where(plugin => !superseded.Contains(plugin.PluginId))
            .Select(plugin => (Activation: plugin, Description: plugin.Active?.Description ?? plugin.LastGood?.Description))
            .Where(item => item.Description != null).Select(item => (item.Activation, item.Description!)).ToList();
        // Activation owns explicit conflict choices. Keep an unavailable source's last declaration
        // for restoration, without starting its old implementation as an implicit fallback.
        List<PluginSourceImageBoard> sources = new();
        foreach ((PluginActivationSnapshot activation, PluginDescription description) in descriptions)
        {
            lock (_state)
            {
                _active[activation.PluginId] = activation;
                _clientGates[activation.PluginId] = new SemaphoreSlim(1, 1);
            }
            if (activation.Problem != null && !repairIds.Contains(activation.PluginId))
                warnings.Add(description.Name + ": " + (activation.Problem == PluginActivationProblems.InstalledBuildChanged
                    ? Texts.T("plugins.installedBuildChanged") : activation.Problem));
            foreach (SourceDescription source in description.Sources)
            {
                // A booru post-search source is served by the booru host services. It is never a chan board adapter,
                // so it must not appear in the chan source registry, URL routing or board/thread watch paths.
                if (source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
                {
                    RegisterBooruSource(activation, description, source, descriptions, activated);
                    continue;
                }
                string[] owners = descriptions.Where(item => item.Description.Sources.Any(value => value.SourceId == source.SourceId))
                    .Select(item => item.Activation.PluginId).Distinct(StringComparer.Ordinal).ToArray();
                if (owners.Length > 1 && (!activated.SelectedSourceOwners.TryGetValue(source.SourceId, out string? selected) || selected != activation.PluginId)) continue;
                HttpClient media = PluginOriginalMediaHttp.CreateClient(_transport, source, _httpPolicy, _logger);
                _services.Add(media);
                PluginSourceImageBoard adapter = new(description, source.SourceId, ct => GetWorkerAsync(activation.PluginId, ct), media, _logger, _queue)
                { MediaIntegrityPolicy = _sourceMediaIntegrityPolicyFactory?.Invoke(activation.PluginId, source.SourceId) };
                ApplyAdapterState(adapter, activation, activation.Enabled);
                sources.Add(adapter);
                lock (_state) _sourceOwners.Add(adapter, activation.PluginId);
            }
        }
        IReadOnlyList<ValidationIssue> conflicts = SdkValidation.ValidateDescriptions(descriptions.Select(item => item.Description).ToArray());
        foreach (ValidationIssue conflict in conflicts.Where(issue => issue.Code == "route_conflict")) warnings.Add(conflict.Message);
        // A conflicting declaration must never win through registry array order.
        PluginSourceImageBoard[] conflicting = sources.Where(source => sources.Any(other => !ReferenceEquals(other, source)
            && other.SupportedHosts.Intersect(source.SupportedHosts, StringComparer.OrdinalIgnoreCase).Any() && RouteConflict(source, other))).ToArray();
        foreach (PluginSourceImageBoard source in conflicting)
        {
            warnings.Add(source.NiceName + ": conflicting URL ownership; source unavailable.");
            sources.Remove(source);
            lock (_state) _sourceOwners.Remove(source);
            source.Dispose();
        }
        lock (_state)
        {
            Sources = sources.AsReadOnly();
            foreach (PluginSourceImageBoard source in Sources)
                SetSourceMediaIntegrityActive(source, IsSourceMediaIntegrityActive(source));
        }
        Volatile.Write(ref _startupRepairWarning, repairNotice);
        Volatile.Write(ref _warnings, warnings.Distinct(StringComparer.Ordinal).ToArray());
        LogStartupPhase("adapters-routing", null, adaptersStarted, true);
        MarkLiveInventoryReady(activated);
    }

    private async Task<IReadOnlySet<string>> ReadStartupRepairIdsAsync(long revision, CancellationToken token)
    {
        try
        {
            var repairs = await ProfileStore.PreviewBundledRepairsAsync(token).ConfigureAwait(false);
            var reselections = await ProfileStore.PreviewBundledReselectionsAsync(token).ConfigureAwait(false);
            if (repairs.ProfileRevision == revision && reselections.ProfileRevision == revision)
                return repairs.Rows.Where(row => row.CanConfirm || row.CanReauthorize || row.CanReviewChanges)
                    .Select(row => row.PluginId)
                    .Concat(reselections.Rows.Where(row => row.CanConfirm).Select(row => row.PluginId))
                    .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.Json.JsonException or PluginProfileConflictException)
        {
            _logger.Warning(exception, "The startup plugin repair preview could not be read");
        }
        return new HashSet<string>(StringComparer.Ordinal);
    }

    private async Task<PluginProfileSnapshot> RetireReplacedSingleSitePluginsAsync(PluginProfileSnapshot activated, CancellationToken token)
    {
        if (ProfileStore is not PluginProfileStore store) return activated;
        SupersededRetirement retirement;
        try { retirement = await store.RetireSupersededAsync(SiteSwitches.TakenOver(), activated.Revision, token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PluginProfileConflictException
            or InvalidDataException or ArgumentException)
        {
            // Retirement is housekeeping: the replaced records keep never owning a source, so startup goes on unchanged.
            _logger.Warning(exception, "The replaced single-site chan plugins could not be retired from the plugin profile; they stay as inactive history");
            return activated;
        }
        if (retirement.RetiredPluginIds.Count == 0) return retirement.Profile;
        _logger.Information("Retired {Count} single-site chan plugins replaced by their family plugins ({PluginIds}); their sites keep their own switches and the previous plugin state is kept in {Backup}",
            retirement.RetiredPluginIds.Count, retirement.RetiredPluginIds, Path.GetFileName(retirement.BackupPath));
        try
        {
            PluginCacheCleanupResult cleanup = await CompilationService.CleanupOnlyAsync(retirement.ReleasedExecutionRevisions,
                retirement.ReleasedCompilationFingerprints, retirement.Profile.RetainedExecutionRevisions,
                retirement.Profile.RetainedCompilationFingerprints, token).ConfigureAwait(false);
            if (cleanup.RemovedArtifacts + cleanup.RemovedCompilations > 0 || cleanup.Diagnostics.Count > 0)
                _logger.Information("Removed {Artifacts} cached builds and {Compilations} compilations of the retired plugins ({Diagnostics} kept with a warning)",
                    cleanup.RemovedArtifacts, cleanup.RemovedCompilations, cleanup.Diagnostics.Count);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { _logger.Warning(exception, "The cached builds of the retired plugins stay in the plugin cache"); }
        return retirement.Profile;
    }

    /// <summary>
    /// The sources whose saved size/MD5 exception keeps a changed bundled build that declares them in repair review.
    /// An exception is keyed by its owner plugin. Once that owner is a replaced 1.0.x single-site chan plugin that has
    /// been retired from the plugin profile, nothing can use the exception again (the family successor starts strict,
    /// and the Sources page can neither show nor revoke it), so it must not keep the family's updates in review. It keeps
    /// counting while the profile is not known yet (<paramref name="profile"/> null), while the old record is still in
    /// the profile, while a candidate with the old identity is installed, and for any other owner or source.
    /// </summary>
    internal static string[] RepairRestrictedSourceIds(IEnumerable<SourceMediaIntegrityPermission> permissions,
        PluginProfileSnapshot? profile, IEnumerable<PluginCandidateObservation> candidates)
    {
        HashSet<string>? present = profile is null ? null : profile.Plugins.Select(plugin => plugin.PluginId)
            .Concat(candidates.Select(candidate => candidate.PluginId)).ToHashSet(StringComparer.Ordinal);
        return permissions.Where(permission => permission.AllowProviderSizeMd5Mismatch
                && (present is null || !OwnedByRetiredReplacedPlugin(permission, present)))
            .Select(permission => permission.SourceId).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static bool OwnedByRetiredReplacedPlugin(SourceMediaIntegrityPermission permission, IReadOnlySet<string> present) =>
        ChanSourceFamilies.Replaced.TryGetValue(permission.PluginOwnerId, out (string Family, string SourceId) replaced)
        && string.Equals(replaced.SourceId, permission.SourceId, StringComparison.Ordinal)
        && !present.Contains(permission.PluginOwnerId);

    private static void CancelQuietly(CancellationTokenSource source)
    {
        try { source.Cancel(); }
        catch (ObjectDisposedException) { } // The session was disposed; its lifetime already ended the probe.
    }

    // Read-only: creates the plugin/worker directories and fills plugin-cache (its own area), never the profile.
    private async Task<StartupProbe> ProbeAsync(CancellationToken token, DesktopStartup? startup = null)
    {
        using var elapsed = startup?.Measure("plugin-probe-and-bundle-import");
        // Before the first worker of this session: what a forced exit of an earlier run left in plugin-workers is stale (the profile lease is ours).
        if (Interlocked.Exchange(ref _workspaceSweepStarted, 1) == 0)
            await Task.Run(() => PluginWorkerWorkspaceSweep.Sweep(_workerWorkspaceRoot, _logger), CancellationToken.None).ConfigureAwait(false);
        PluginStartupDiagnostics.RecordResources("plugin.startup.probe", "begin", Runtime);
        StartupProbe probe = await MeasureStartupAsync("probe", null, () => ProbeCoreAsync(token)).ConfigureAwait(false);
        PluginStartupDiagnostics.RecordResources("plugin.startup.probe", "end", Runtime);
        return probe;
    }

    private async Task<StartupProbe> ProbeCoreAsync(CancellationToken token)
    {
        // The batch starts verifying the delivered toolchain right away, so the hashing overlaps the profile read and
        // the inventory scans instead of running later under the build gate (each import re-checks it before use).
        using IPluginBundleImportBatch imports = ((IPluginBundleInstaller)CompilationService).BeginImportBatch();
        Directory.CreateDirectory(PluginDirectory);
        Plugins.PluginImportStaging.CleanupAbandoned(PluginDirectory);
        Directory.CreateDirectory(_launch.WorkingDirectory);
        PluginProfileSnapshot previous = await MeasureStartupAsync("profile-read", null, () => ProfileStore.ReadAsync(token)).ConfigureAwait(false);
        PluginInventory shipped = await MeasureStartupAsync("inventory-shipped", null, () => Inventory.ScanAsync(_shippedDirectory, token)).ConfigureAwait(false);
        PluginInventory local = await MeasureStartupAsync("inventory-local", null, () => Inventory.ScanAsync(PluginDirectory, token)).ConfigureAwait(false);
        List<string> warnings = shipped.Diagnostics.Concat(local.Diagnostics).Select(item => item.Message).ToList();
        HashSet<string> shippedIds = shipped.Candidates.Where(item => item.Kind == PluginCandidateKind.PrebuiltManifest)
            .Select(item => item.CandidateId).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, MarketplaceApprovedPlugin> marketplace = new(StringComparer.Ordinal);
        List<PluginInstallationCandidate> marketplaceCandidates = new();
        try
        {
            foreach (MarketplaceApprovedPlugin package in await Marketplace.ReadStartupPluginsAsync(token).ConfigureAwait(false))
            {
                PluginInstallationCandidate candidate = await PluginInstallationInventory.InspectAsync(package.ManifestPath, cancellationToken: token)
                    .ConfigureAwait(false);
                marketplace.Add(candidate.CandidateId, package);
                marketplaceCandidates.Add(candidate);
            }
        }
        catch (Exception error) when (MarketplaceStore.IsDataError(error))
        {
            _logger.Warning(error, "Could not read approved marketplace plugins");
        }
        PluginInstallationCandidate[] ordered = shipped.Candidates.Where(item => item.Kind == PluginCandidateKind.PrebuiltManifest)
            .Concat(local.Candidates).Concat(marketplaceCandidates).ToArray();
        // Probes overlap in bounded lanes; observations, provenance and activation keep inventory order.
        using SemaphoreSlim lanes = new(StartupProbeLanes, StartupProbeLanes);
        using MeowChan.Diagnostics.PerformanceDiagnostics.Measurement pass = PluginStartupDiagnostics.Span("probe-pass");
        PluginCandidateObservation[] probed = await Task.WhenAll(ordered.Select(async candidate =>
        {
            await lanes.WaitAsync(token).ConfigureAwait(false);
            try
            {
                PluginActivationSnapshot? previousOwner = previous.Plugins.FirstOrDefault(plugin =>
                    plugin.Candidates.Any(item => item.CandidateId == candidate.CandidateId));
                if (marketplace.TryGetValue(candidate.CandidateId, out MarketplaceApprovedPlugin? approved))
                    return await PluginStartupDiagnostics.ObserveAsync(candidate, previousOwner,
                        ct => MarketplaceSession.ImportApprovedAsync(approved, imports, ct),
                        async (artifact, ct) =>
                        {
                            PluginDescription description = await DescribeStartupAsync(previous, candidate.CandidateId,
                                artifact, approved.Receipt, ct).ConfigureAwait(false);
                            return approved.Receipt.Matches(description) ? description
                                : throw new InvalidDataException("The approved marketplace declaration changed.");
                        }, _logger, token).ConfigureAwait(false);
                return await PluginStartupDiagnostics.ObserveAsync(candidate, previousOwner,
                    ct => candidate.Kind == PluginCandidateKind.PrebuiltManifest
                        ? imports.ImportBundleAsync(candidate.Path, ct)
                        : CompilationService.BuildAsync(candidate.Path, cancellationToken: ct),
                    (artifact, ct) => DescribeStartupAsync(previous, candidate.CandidateId, artifact, null, ct), _logger, token).ConfigureAwait(false);
            }
            finally { lanes.Release(); }
        })).ConfigureAwait(false);
        imports.Dispose(); // The shared toolchain result serves this probe pass only.
        return new(previous, ordered, shippedIds, probed, warnings, VerifiedLocalMoves(previous, local.Candidates, token));
    }

    private IReadOnlyDictionary<string, string>? VerifiedLocalMoves(PluginProfileSnapshot previous,
        IReadOnlyList<PluginInstallationCandidate> candidates, CancellationToken token)
    {
        if (_startupPluginCopy is not { } copy || copy.Files.Length == 0) return null;
        var savedFiles = copy.Files.ToDictionary(file => Path.GetFileName(file.Name), ProfileSnapshot.PathComparer);
        HashSet<string> selected = previous.Plugins.Where(plugin => plugin.Enabled && plugin.Pinned is null)
            .Select(plugin => plugin.SelectedCandidateId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        Dictionary<string, string> moves = new(StringComparer.Ordinal);
        ProfileCopyOperation verify = new(null, null, token);
        foreach (PluginInstallationCandidate candidate in candidates)
        {
            if (candidate.Diagnostics.Count != 0 || !savedFiles.TryGetValue(Path.GetFileName(candidate.Path), out var saved)
                || candidate.Size != saved.Length) continue;
            string priorId = PluginInstallationInventory.CandidateIdForPath(Path.Combine(copy.SourceDirectory, saved.Name));
            if (!selected.Contains(priorId) || priorId == candidate.CandidateId) continue;
            try
            {
                ProfileSnapshot.CheckProfileEntry(candidate.Path);
                verify.Verify(candidate.Path, saved);
                moves.Add(priorId, candidate.CandidateId);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _logger.Debug(error, "Local plugin candidate did not match the pre-upgrade snapshot");
            }
        }
        return moves;
    }

    private Task<T> MeasureStartupAsync<T>(string phase, string? candidate, Func<Task<T>> operation) =>
        PluginStartupDiagnostics.MeasureAsync(_logger, phase, candidate, operation);

    private void LogStartupPhase(string phase, string? candidate, long started, bool succeeded) =>
        PluginStartupDiagnostics.LogPhase(_logger, phase, candidate, started, succeeded);

    private static bool RouteConflict(PluginSourceImageBoard left, PluginSourceImageBoard right)
    {
        PluginDescription Wrapper(PluginSourceImageBoard source) => new(source.Name, source.NiceName, "1.0.0", SdkContract.Version,
            "routing", new[] { source.Description }, Array.Empty<FilterDescription>(), new SettingsSchema("1", Array.Empty<SettingDefinition>()), Array.Empty<InformationEntry>());
        return SdkValidation.ValidateDescriptions(new[] { Wrapper(left), Wrapper(right) }).Any(issue => issue.Code == "route_conflict");
    }

    // Measured 11.11.2026: two lanes roughly halve the first-start describe phase; more were not measured.
    private const int StartupProbeLanes = 2;

    private Task<PluginDescription> DescribeStartupAsync(PluginProfileSnapshot previous, string candidateId,
        PluginArtifact artifact, MarketplaceReceipt? receipt, CancellationToken cancellationToken)
    {
        if (PluginStartupDiagnostics.ReusableDescription(previous, candidateId, artifact) is not { } known ||
            (receipt is not null && !receipt.Matches(known)))
            return Runtime.DescribeAsync(_launch, artifact, cancellationToken);
        _logger.Debug("Plugin startup description reused candidate {PluginStartupCandidateId}", candidateId);
        return Task.FromResult(known);
    }

    internal Task<PluginDescription> DescribeTestAsync(PluginArtifact artifact, CancellationToken cancellationToken = default) =>
        Runtime.DescribeAsync(_launch, artifact, cancellationToken);

    internal async Task<IPluginWorkerClient> StartTestWorkerAsync(PluginArtifact artifact, PluginConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        EnsureLiveInventoryReady("plugins.testWorker");
        PluginDescription description = await DescribeForManagementAsync(artifact, cancellationToken).ConfigureAwait(false);
        PluginHostHttp? http = new(_transport, _httpPolicy, description.Sources);
        try
        {
            IPluginWorkerClient client = await Runtime.StartAsync(_launch, artifact, configuration,
                new HostServices(http, _filterStages, description.PluginId), testWorker: true,
                cancellationToken: cancellationToken, filterWorker: description.Filters.Count > 0).ConfigureAwait(false);
            var worker = new TestWorker(client, http);
            http = null; // The returned worker owns the HTTP services after a successful start.
            return worker;
        }
        finally { http?.Dispose(); }
    }

    internal async Task<IPluginWorkerClient> GetWorkerAsync(string pluginId, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate;
        lock (_state) gate = _clientGates[pluginId];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PluginActivationSnapshot activation;
            bool shareBundledHost;
            lock (_state)
            {
                activation = _active[pluginId];
                if (_disposed || !activation.Enabled || activation.Active == null)
                    throw new PluginWorkerException("source_unavailable", activation.Problem ?? "Plugin is disabled.");
                if (_clients.TryGetValue(pluginId, out IPluginWorkerClient? current)) return current;
                PluginReleaseSnapshot activeRelease = activation.Active;
                shareBundledHost = _bundledCandidateIds.Contains(activeRelease.CandidateId)
                    && activeRelease.Description.Filters.Count == 0
                    && activeRelease.Description.TaggersOrEmpty().Count == 0
                    && activeRelease.Artifact.MarketplacePackageId is null;
            }
            PluginReleaseSnapshot release = activation.Active;
            IPluginWorkerClient client = await Runtime.StartAsync(_launch, release.Artifact, release.Configuration,
                CreateServices(release.Description), cancellationToken: cancellationToken,
                filterWorker: release.Description.Filters.Count > 0,
                sharingGroup: shareBundledHost ? "bundled-sources" : null).ConfigureAwait(false);
            bool stale;
            lock (_state)
            {
                stale = _disposed || !_active[pluginId].Enabled || _active[pluginId].LifecycleRevision != activation.LifecycleRevision;
                if (!stale) _clients[pluginId] = client;
            }
            if (stale) { await client.DisposeAsync().ConfigureAwait(false); throw new OperationCanceledException("Plugin activation changed.", cancellationToken); }
            // A worker can exit immediately after its first handshake, before the session registers it.
            if (client is PluginWorkerClient worker && worker.RecoveryOutcome is { RecoveryCount: > 0 } or { RequiresIntervention: true })
                OnProductionRecoveryChanged(worker);
            return client;
        }
        finally { gate.Release(); }
    }

    private IPluginHostServices CreateServices(PluginDescription description)
    {
        // A post-search plugin runs with the booru host services that the desktop composition also uses.
        if (TryGetBooruServices(description.PluginId, out IPluginHostServices booru)) return booru;
        return new HostServices(GetPluginHttp(description), _filterStages, description.PluginId);
    }

    private PluginHostHttp GetPluginHttp(PluginDescription description)
    {
        PluginHostHttp http;
        lock (_state)
        {
            if (!_pluginHttp.TryGetValue(description.PluginId, out http!))
            {
                http = new PluginHostHttp(_transport, _httpPolicy, description.Sources,
                    maximumCooldownProvider: () => TimeSpan.FromHours(_config.BooruRetryAfterCooldownHours));
                _pluginHttp.Add(description.PluginId, http);
                _services.Add(http);
            }
        }
        return http;
    }

    private void OnLifecycleChanged(PluginLifecycleChange change)
    {
        InvalidateCachedProfileSnapshot();
        IPluginWorkerClient? client = null;
        lock (_state)
        {
            if (_disposed || !_active.TryGetValue(change.PluginId, out PluginActivationSnapshot? activation)) return;
            _active[change.PluginId] = activation with { Enabled = change.Enabled, LifecycleRevision = change.LifecycleRevision };
            foreach (KeyValuePair<PluginSourceImageBoard, string> item in _sourceOwners.Where(item => item.Value == change.PluginId))
            {
                bool enabled = change.Enabled && activation.Active != null && IsChanSiteOn(activation, item.Key.Name);
                // Invalidate before returning from the synchronous lifecycle notification.
                SetSourceMediaIntegrityActive(item.Key, enabled);
                ApplyAdapterState(item.Key, activation, change.Enabled);
            }
            if (!change.Enabled)
            {
                client = _clients.GetValueOrDefault(change.PluginId);
                _clients.Remove(change.PluginId);
            }
        }
        if (client != null)
        {
            Task draining = client.DisposeAsync().AsTask();
            lock (_state) _draining.Add(draining);
            _ = draining.ContinueWith(completed => { lock (_state) _draining.Remove(completed); }, TaskScheduler.Default);
        }
        NotifyBooruLifecycle(change.PluginId);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_state)
        {
            if (_disposed) return;
            _disposed = true;
            _liveInventoryReady = false;
            foreach (var generation in _booruSiteGenerations.Values) generation.Ended.SetResult();
        }
        _booruAccounts?.Retire();
        foreach (PluginSourceImageBoard source in Sources)
            if (source.MediaIntegrityPolicy is SourceMediaIntegrityPolicyService policy) policy.Retire();
        ProfileStore.LifecycleChanged -= OnLifecycleChanged;
        ProfileStore.GrantChanged -= OnGrantChanged;
        Runtime.ProductionRecoveryChanged -= OnProductionRecoveryChanged;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        // An early probe that StartAsync never awaited (or abandoned) ends here, before the runtime and
        // compiler go away: describe workers are reaped and no cache write outlives the session.
        Task<StartupProbe>? probe;
        lock (_state) probe = _probe;
        if (probe != null)
        {
            try { await probe.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception exception) { _logger.Debug(exception, "The plugin startup probe ended with a failure during disposal."); }
        }
        _probeCancellation?.Dispose();
        foreach (PluginSourceImageBoard source in Sources) source.Dispose();
        await Runtime.DisposeAsync().ConfigureAwait(false);
        await _filterStages.DisposeAsync().ConfigureAwait(false);
        if (CompilationService is IAsyncDisposable compiler) await compiler.DisposeAsync().ConfigureAwait(false);
        Task[] draining;
        lock (_state) draining = _draining.ToArray();
        await Task.WhenAll(draining).ConfigureAwait(false);
        foreach (IDisposable service in _services) service.Dispose();
        _transport.Dispose();
        _lifetime.Dispose();
        foreach (SemaphoreSlim gate in _clientGates.Values) gate.Dispose();
    }

    private sealed class HostServices(PluginHostHttp http, FilterStageCoordinator stages, string pluginId) : IPluginHostServices
    {
        // Pass the typed operation through: post-search requests resolve the booru job bound
        // to it for the whole operation and fail closed without one.
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken) => http.SendAsync(request, operation, cancellationToken);
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken) =>
            stages.ReadImageAsync(pluginId, assetToken, offset, count, operation, cancellationToken);
    }

    private sealed class TestWorker(IPluginWorkerClient client, PluginHostHttp http) : IPluginWorkerClient
    {
        public PluginDescription Description => client.Description;
        public PluginWorkerIdentity Identity => client.Identity;
        public PluginWorkerSnapshot Snapshot => client.Snapshot;
        public Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default) => client.ReadCatalogAsync(request, operation, cancellationToken);
        public Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default) => client.ReadThreadAsync(request, operation, cancellationToken);
        public Task<ImageFilterResult> EvaluateAsync(ImageFilterRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default) => client.EvaluateAsync(request, operation, cancellationToken);
        public Task RetryAsync(CancellationToken cancellationToken = default) => client.RetryAsync(cancellationToken);
        public Task<IReadOnlyList<FieldValidationError>> ValidateSettingsAsync(SettingsValidationRequest request, CancellationToken cancellationToken = default) => client.ValidateSettingsAsync(request, cancellationToken);
        public async ValueTask DisposeAsync() { try { await client.DisposeAsync().ConfigureAwait(false); } finally { http.Dispose(); } }
    }
}
