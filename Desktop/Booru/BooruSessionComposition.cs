using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// What the plugin runtime supplies for the Danbooru composition: the declared post-search source, the booru host
/// services the plugin worker was started with (one job registry and one bounded metadata transport shared by the
/// worker and the host-side search service), a worker resolver that returns null while the plugin is disabled or
/// not running, and the session's borrowed network transport (redirects off, no credentials).
/// </summary>
internal sealed class BooruProviderBinding
{
    private readonly RequestPolicyState _policy;
    private readonly ILogger _logger;

    internal BooruProviderBinding(SourceDescription source, BooruHostServices services, HttpClient transport,
        RequestPolicyState policy, Func<CancellationToken, Task<IPluginWorkerClient?>> worker, Func<bool> isEnabled,
        ILogger? logger = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Services = services ?? throw new ArgumentNullException(nameof(services));
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        GetWorkerAsync = worker ?? throw new ArgumentNullException(nameof(worker));
        IsEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _logger = logger ?? Serilog.Core.Logger.None;
    }

    internal SourceDescription Source { get; }

    internal bool SupportsWorkbench => Source.SourceId == DanbooruPostReference.ProviderId
        || Services.ProfileOf(Source.SourceId) is not null;

    /// <summary>The source can structurally carry watchers (ordering, cursor, original media); stored ones are listed.</summary>
    internal bool SupportsWatchers => Source.SourceId == DanbooruPostReference.ProviderId
        || Source.PostOrder == PostOrderKind.DecimalPostId && Services.ProfileOf(Source.SourceId) is { } profile
            && (profile.Query.BeforeCursorPrefix is not null || profile.Endpoints.Any(endpoint => endpoint.Kind == BooruEndpointKind.Search
                && endpoint.Parameters.Any(parameter => parameter.Kind == BooruParameterKind.PageOrBeforeCursor)))
            && Source.HttpHosts.Any(host => host.Purpose.HasFlag(HttpHostPurpose.OriginalMedia));

    /// <summary>
    /// The source's automatic watchers are withheld (gelbooru.com in 1.2.0, operator approval open). The host enforces
    /// this itself for the official gelbooru.com binding, whatever revision of the plugin is running: an older, still
    /// present candidate may still declare a Watcher operation. Any other source that needs an account but declares no
    /// Watcher operation is withheld as well. Existing watchers stay stored and visible, nothing is created, scheduled or
    /// checked, and the user is told why.
    /// </summary>
    internal bool WatchersWithheld => SupportsWatchers && (BooruEndpointPolicy.IsGelbooru(Source)
        || Source.Account is { Access: BooruAccountAccess.Required } account
        && !account.Operations.HasFlag(BooruAccountOperations.Watcher));

    /// <summary>Watchers may be created, scheduled and checked for this source.</summary>
    internal bool RunsWatchers => SupportsWatchers && !WatchersWithheld;
    internal BooruHostServices Services { get; }

    /// <summary>Borrowed; never disposed by the composition.</summary>
    internal HttpClient Transport { get; }
    internal Func<CancellationToken, Task<IPluginWorkerClient?>> GetWorkerAsync { get; }
    internal Func<bool> IsEnabled { get; }

    // The source registry supplies per-source state when it has an explicit choice.
    internal Func<bool>? SourceEnabled { get; init; }
    internal bool IsSourceEnabled => IsEnabled() && (SourceEnabled?.Invoke()
        ?? ChanSiteSwitches.DefaultBooruEnabled(Source.SourceId));

    /// <summary>The session's logger for this provider (never null).</summary>
    internal ILogger Logger => _logger;

    /// <summary>The plugin that declares this source, when the plugin session composed it; null in fixtures.</summary>
    internal string? PluginId { get; init; }

    /// <summary>
    /// Presentation hook: a worker call of this provider failed with <c>sdk-mismatch</c>. The session records the exact
    /// running build for the Danbooru and Plugins pages; nothing is selected, repaired or retried here.
    /// </summary>
    internal Action? SdkMismatchObserved { get; init; }

    /// <summary>Raised (on any thread) when the plugin was enabled or disabled at runtime.</summary>
    internal event Action? AvailabilityChanged;

    internal void RaiseAvailabilityChanged() => AvailabilityChanged?.Invoke();

    /// <summary>
    /// The existing original-media path of plugin sources (<see cref="PluginOriginalMediaHttp"/>): GET/HEAD only,
    /// declared original-media hosts, validated redirects, shared provider policy. The caller owns the client.
    /// </summary>
    internal HttpClient CreateOriginalMediaClient(HttpClient transport) =>
        PluginOriginalMediaHttp.CreateClient(transport, Source, _policy, _logger,
            (request, token) => Services.Http.SendMediaAsync(Source, request.RequestUri!,
                () => transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token), waitForCooldown: true, token));

    internal BooruPreviewHttp CreatePreviewHttp(TimeProvider? clock) =>
        new(Transport, Source, Services.Http, timeProvider: clock)
        {
            PreviewCacheBudget = PreviewCacheBytes, SharedPreviewBodies = SharedPreviewBodies
        };

    /// <summary>P-081: the configured byte budget of kept search thumbnails; null keeps the built-in default.</summary>
    internal Func<long>? PreviewCacheBytes { get; init; }
    internal BooruPreviewBodies? SharedPreviewBodies { get; init; }

    /// <summary>Raised (on any thread) when an account selection changed or was revoked; kept previews of the old access expire.</summary>
    internal event Action? AccessChanged;

    internal void RaiseAccessChanged() => AccessChanged?.Invoke();
}

/// <summary>
/// The production composition root of the Danbooru feature for one running profile. Built only after the profile
/// is Ready (registry restored, shared queue running) and only while the Danbooru plugin is enabled:
/// <see cref="BooruSearchService"/> over the plugin's booru host services, one <see cref="BooruOriginalQueue"/> over the
/// registry's existing download queue and the profile's <see cref="BooruCatalogStore"/>, the
/// <see cref="BooruWatcherSearchPort"/> and the <see cref="DanbooruWatcherHost"/> in its documented start order, plus
/// the four UI ports of the Danbooru window. <see cref="StopAsync"/> must run before the queue and the registry stop.
///
/// Stopping this object revokes Booru ingress and drains watcher work only. It is not a drain of the shared
/// DownloadQueue: an accepted original can still use the media client after <see cref="StopAsync"/> completes.
/// Consequently <see cref="ReleaseTransport"/> is owned by the session's post-queue-drain path, never by a
/// reversible availability change or watcher-host replacement.
/// </summary>
internal sealed class BooruSessionComposition : IAsyncDisposable
{
    private readonly HttpClient _mediaClient;
    private readonly HttpClient _mediaTransport;
    private readonly DownloadQueue _queue;
    private readonly BooruProducerLifecycle _producers;
    private readonly object _sessionPauseSync = new();
    private DanbooruWatcherHost _watcherHost = null!;
    private BooruAvailabilityWatcherSearchPort _watcherSearch = null!;
    private BooruPreviewHttp _previewHttp;
    private readonly BooruOriginalQueuePort _queuePort;
    private readonly BooruSchedulerWatcherPort _watcherPort;
    private readonly BooruProviderBinding _binding;
    private readonly BooruPortAvailabilityGate _availability;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly BooruWorkspaceContent? _content;
    private readonly TaskCompletionSource _stopCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider? _clock;
    private readonly DanbooruWatcherSchedulerOptions? _options;
    private readonly Func<TimeSpan>? _getWatcherInterval;
    private bool _started;
    private bool _watcherStopped;
    private int _enabled;
    private int _refreshing;
    private int _stopped;

    private BooruSessionComposition(BooruProviderBinding binding, DownloadQueue queue, BooruCatalogStore catalog,
        Func<DownloadRootBinding?> getConfirmedRoot, BooruProducerLifecycle producers, TimeProvider? clock, DanbooruWatcherSchedulerOptions? options,
        BooruWorkspaceContent? content, Func<TimeSpan>? getWatcherInterval)
    {
        _binding = binding;
        _content = content;
        _queue = queue;
        _producers = producers;
        _clock = clock;
        _options = options;
        _getWatcherInterval = getWatcherInterval;
        _enabled = binding.IsSourceEnabled ? 1 : 0;
        _availability = new BooruPortAvailabilityGate(() => binding.IsSourceEnabled
            && catalog.ProfileLease.Admission.Phase == ProfileAdmissionPhase.Ready);
        Catalog = catalog;
        // A worker failure keeps only its code in the result; the log gets the worker's reason (exception type and
        // bounded message), so a "plugin-error" or "sdk-mismatch" on the page can be traced without a debugger.
        ILogger log = binding.Logger;
        Search = new BooruSearchService(binding.Services)
        {
            AIBooruGeneralOnly = content is null ? null : () => content.HasGeneralOnlyCeiling,
            WorkerFailureObserved = (sourceId, failure) =>
            {
                log.Warning("The {Source} plugin worker call failed ({Code}): {Reason}", sourceId, failure.Code, failure.Message);
                if (failure.Code == BooruText.SdkMismatchCode) binding.SdkMismatchObserved?.Invoke();
            }
        };
        _mediaTransport = BooruOriginalRequestGuard.CreateClient(binding.Transport);
        try
        {
            _mediaClient = binding.CreateOriginalMediaClient(_mediaTransport);
        }
        catch
        {
            _mediaTransport.Dispose();
            throw;
        }
        try
        {
            string sourceId = binding.Source.SourceId;
            var mediaHosts = binding.Source.HttpHosts.Where(host => host.Purpose.HasFlag(HttpHostPurpose.OriginalMedia))
                .Select(host => host.Host).ToArray();
            Originals = new BooruOriginalQueue(queue, catalog, getConfirmedRoot, _mediaClient,
                allowedMediaHosts: sourceId == DanbooruPostReference.ProviderId && mediaHosts.Length == 0 ? null : mediaHosts,
                timeProvider: clock, sourceId: sourceId, isEnabled: content is null ? null : () => binding.IsSourceEnabled,
                contentFilter: content is null ? null : () => content.Snapshot.Filter);
            SearchPort = new BooruWatcherSearchPort(Search, binding.Services, binding.GetWorkerAsync, sourceId, clock);
            _watcherHost = CreateWatcherHost();
            _previewHttp = binding.CreatePreviewHttp(clock);
            _queuePort = new BooruOriginalQueuePort(Originals, catalog, binding.Source.SourceId, _availability, profile: binding.Source.BooruProfile);
            // Watcher commands need a source that runs watchers. Reads (the stored watchers, opening a stored finding)
            // only need the source to be available, so a withheld source keeps its local findings usable.
            var commandAvailability = binding.RunsWatchers ? _availability : new BooruPortAvailabilityGate(static () => false);
            _watcherPort = new BooruSchedulerWatcherPort(WatcherHost.Scheduler, catalog, binding.Source.SourceId, _availability,
                () => binding.Services.BeginCooldownReset(binding.Source.SourceId), content, withheld: binding.WatchersWithheld,
                commandAvailability: commandAvailability);
            Services = new BooruWorkbenchServices(
                new BooruHostSearchAdapter(
                    Search, binding.GetWorkerAsync, binding.Source.SourceId, binding.Source.Name, _availability),
                _queuePort, _watcherPort, new BooruHostPreviewPort(_previewHttp, binding.Source.SourceId, _availability,
                    () => _previewHttp, content, _queuePort.ResolveContent, catalog, _mediaClient), clock)
            {
                Source = binding.Source,
                PluginId = binding.PluginId,
                SupportsWatchers = binding.SupportsWatchers,
                WatchersWithheld = binding.WatchersWithheld,
                Content = content
            };
            _binding.AvailabilityChanged += OnAvailabilityChanged;
            _binding.AccessChanged += OnAccessChanged;
            if (_content is not null) _content.Changed += OnContentChanged;
        }
        catch
        {
            _availability.Close(terminal: true);
            _mediaClient.Dispose();
            _mediaTransport.Dispose();
            throw;
        }
    }

    internal BooruCatalogStore Catalog { get; }
    internal BooruSearchService Search { get; }
    internal BooruOriginalQueue Originals { get; }
    internal BooruWatcherSearchPort SearchPort { get; }
    internal DanbooruWatcherHost WatcherHost => Volatile.Read(ref _watcherHost);
    internal BooruWorkbenchServices Services { get; }
    internal BooruPreviewHttp Previews => _previewHttp;

    /// <summary>Drops idle cached preview and sample byte arrays while hidden in the tray without revoking access.</summary>
    internal long ReleaseCachedPreviewBytes() => Volatile.Read(ref _previewHttp).ReleaseCachedBytes();

    /// <summary>Also closed while a disabled generation is draining; old handles use the same gate.</summary>
    internal bool IsAvailable => _availability.IsAvailable;
    internal bool IsRefreshing => Volatile.Read(ref _refreshing) != 0;
    internal event Action? AvailabilityChanged;

    internal static BooruSessionComposition Create(BooruProviderBinding binding, DownloadQueue queue, BooruCatalogStore catalog,
        Func<DownloadRootBinding?> getConfirmedRoot, BooruProducerLifecycle producers, TimeProvider? clock = null, DanbooruWatcherSchedulerOptions? options = null,
        BooruWorkspaceContent? content = null, Func<TimeSpan>? getWatcherInterval = null)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(producers);
        ArgumentNullException.ThrowIfNull(getConfirmedRoot);
        if (content is null && binding.PluginId is not null)
            content = BooruWorkspaceContent.ForProfile(catalog.ProfileLease);
        return new BooruSessionComposition(binding, queue, catalog, getConfirmedRoot, producers, clock, options, content, getWatcherInterval);
    }

    /// <summary>
    /// <see cref="DanbooruWatcherHost.StartAsync"/> re-admits pending originals from local data.
    /// Sources that support watchers also load their stored watchers and start the scheduler.
    /// </summary>
    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_started || Volatile.Read(ref _stopped) != 0 || _content?.HasChoice == false) return;
            _started = true;
            SyncSessionPause();
            using BooruPortAvailabilityGate.Lease? start = _availability.TryEnter(cancellationToken);
            // Reserve the start under the ingress fence, but run the host's synchronous load/observers
            // outside its monitor. A lifecycle cut also notifies those observers, which may read availability;
            // holding the monitor across StartAsync's synchronous prefix deadlocks shutdown against a held start.
            // The canceled lease token prevents a scheduled-but-not-yet-entered start from doing any work.
            if (start != null && start.TryStart(() => Task.Run(() => WatcherHost.StartAsync(start.Token), CancellationToken.None), out Task pending))
            {
                await pending.ConfigureAwait(false);
                if (WatcherHost.Scheduler.GetSnapshot().FaultCode is not null) _watcherPort.NotifyChanged();
            }
        }
        catch { _started = false; throw; }
        finally { _lifecycle.Release(); }
    }

    private DanbooruWatcherHost CreateWatcherHost()
    {
        // SyncSessionPause is called before either the first Start or an F4 replacement can start its loop.
        _watcherSearch = new BooruAvailabilityWatcherSearchPort(SearchPort, _availability);
        DanbooruWatcherSchedulerOptions? options = _options;
        if (_getWatcherInterval is { } getInterval)
            options = (options ?? new DanbooruWatcherSchedulerOptions()) with { Interval = getInterval() };
        return new DanbooruWatcherHost(Catalog, Originals, _watcherSearch, _clock, options, _producers,
            _binding.Source.SourceId, startWatchers: _binding.RunsWatchers);
    }

    internal void SyncWatcherInterval()
    {
        if (_getWatcherInterval is not { } getInterval) return;
        // Re-read under the same lock on startup, settings save and host replacement. This prevents an older
        // refresh from overwriting the latest setting when two of those paths race.
        lock (_sessionPauseSync)
            WatcherHost.Scheduler.SetInterval(getInterval());
    }

    /// <summary>Read the confirmed shared queue state afresh, including during a concurrent F4 host replacement.</summary>
    internal void SyncSessionPause()
    {
        // Serialize the fresh queue read and its application. Without this, a slower start/re-enable sync could
        // temporarily overwrite a completed Pause with an older false snapshot before its convergence recheck.
        // No outer session/transport-owner monitor is held; observers can still inspect/reenter the session.
        lock (_sessionPauseSync)
            while (true)
            {
                // Aborted starts remain transport owners for F1; they no longer have a live pause target.
                if (Volatile.Read(ref _stopped) != 0) return;
                DanbooruWatcherHost host = WatcherHost;
                bool paused = _queue.IsPaused;
                host.SetSessionPaused(paused);
                if (ReferenceEquals(host, WatcherHost) && paused == _queue.IsPaused) return;
            }
    }

    // P-081/P-082: logout, revocation or a new account must not serve previews fetched under the old access.
    private void OnAccessChanged()
    {
        BooruPreviewHttp previews = Volatile.Read(ref _previewHttp);
        previews.InvalidateAccess();
        previews.PreviewBodies.Clear();
    }

    private void OnContentChanged()
    {
        // A tightened content profile must also drop preview bytes kept in RAM under the old rules.
        Volatile.Read(ref _previewHttp).InvalidateAccess();
        OpenActions.Start(() => StartAsync(CancellationToken.None), "booru.content.start");
    }

    private void OnAvailabilityChanged()
    {
        int enabled = _binding.IsSourceEnabled ? 1 : 0;
        if (Interlocked.Exchange(ref _enabled, enabled) == enabled) return;
        // Revocation is synchronous even if Start/Stop currently owns the lifecycle lane. Disposing the old
        // preview cache prevents an uncooperative old HTTP completion from populating the next generation.
        _availability.Close();
        _previewHttp.RevokeTransfers();
        Interlocked.Increment(ref _refreshing);
        _ = RefreshAvailabilityAsync();
        AvailabilityChanged?.Invoke();
    }

    private async Task RefreshAvailabilityAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopped) != 0 || _availability.IsStopped || _availability.IsAvailable) return;
            if (!_watcherStopped)
            {
                BooruAvailabilityWatcherSearchPort oldSearch = _watcherSearch;
                await WatcherHost.StopAsync().ConfigureAwait(false);
                await oldSearch.DrainWorkerCallsAsync().ConfigureAwait(false);
                _watcherStopped = true;
            }
            await _availability.DrainAsync().ConfigureAwait(false);
            await _previewHttp.DrainTransfersAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _stopped) != 0 || _availability.IsStopped || !_binding.IsSourceEnabled) return;
            // StopAsync is terminal in B5. Recreate only its lifecycle owner, after a real drain, over the SAME
            // OriginalQueue/catalog/search services. Never reuse pending manual requests from the disabled run.
            Volatile.Write(ref _watcherHost, CreateWatcherHost());
            SyncWatcherInterval();
            SyncSessionPause();
            _watcherPort.ReplaceScheduler(WatcherHost.Scheduler);
            _watcherStopped = false;
            _previewHttp = _binding.CreatePreviewHttp(_clock);
            _availability.Open();
            if (_started)
            {
                SyncSessionPause();
                using BooruPortAvailabilityGate.Lease? start = _availability.TryEnter(CancellationToken.None);
                if (start != null && start.TryStart(() => Task.Run(() => WatcherHost.StartAsync(start.Token), CancellationToken.None), out Task pending))
                    await pending.ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            _availability.Close();
            _previewHttp.RevokeTransfers();
            Log.Warning(exception, "Danbooru availability transition failed; ports remain unavailable");
        }
        finally
        {
            Interlocked.Decrement(ref _refreshing);
            _lifecycle.Release();
            AvailabilityChanged?.Invoke();
        }
    }

    /// <summary>
    /// Synchronous terminal cut for the session's shutdown ingress. No lifecycle wait or transport release; StopAsync
    /// still owns physical drain. May be called before the asynchronous engine-stop worker reaches this composition.
    /// </summary>
    internal void ClosePortIngress()
    {
        _availability.Close(terminal: true);
        _previewHttp.RevokeTransfers();
    }

    /// <summary>Revokes escaped ports synchronously, then drains the watcher generation. Idempotent.</summary>
    internal async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            await _stopCompletion.Task.ConfigureAwait(false);
            return;
        }
        try
        {
            _binding.AvailabilityChanged -= OnAvailabilityChanged;
            _binding.AccessChanged -= OnAccessChanged;
            if (_content is not null) _content.Changed -= OnContentChanged;
            ClosePortIngress();
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                BooruAvailabilityWatcherSearchPort oldSearch = _watcherSearch;
                await WatcherHost.StopAsync().ConfigureAwait(false);
                await oldSearch.DrainWorkerCallsAsync().ConfigureAwait(false);
                await _availability.DrainAsync().ConfigureAwait(false);
                await _previewHttp.DrainTransfersAsync().ConfigureAwait(false);
            }
            finally
            {
                _queuePort.Dispose();
                _watcherPort.Dispose();
                _previewHttp.Dispose();
                _lifecycle.Release();
            }
            _stopCompletion.TrySetResult();
        }
        catch (Exception exception)
        {
            _stopCompletion.TrySetException(exception);
            throw;
        }
    }

    /// <summary>
    /// Releases the media client after the session proved that the shared queue stopped. Do not call this from
    /// <see cref="StopAsync"/>: that method drains Booru ingress, not already accepted queue jobs.
    /// </summary>
    internal void ReleaseTransport()
    {
        _mediaClient.Dispose();
        _mediaTransport.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        // The final owner calls this only after the shared download queue has drained.
        try
        {
            await StopAsync().ConfigureAwait(false);
            await _watcherHost.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _watcherPort.Dispose();
            _previewHttp.Dispose();
            _mediaClient.Dispose();
            _mediaTransport.Dispose();
            _lifecycle.Dispose();
        }
    }
}
