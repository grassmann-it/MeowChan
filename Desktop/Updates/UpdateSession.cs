using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace MeowChan.Desktop.Updates;

internal sealed record UpdateView(bool IsChecking = false, DateTimeOffset? LastCheckedUtc = null,
    UpdateInfo? Update = null, UpdateCheckResult? ManualResult = null, bool EnvironmentDisabled = false);

/// <summary>Owns the existing checker and its transport for one leased desktop profile.</summary>
internal sealed class UpdateSession : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly UpdateService _service;
    private readonly SemanticVersion _current;
    private readonly string _channel;
    private readonly string _runtimeIdentifier;
    private readonly TimeProvider _time;
    private readonly Func<string?> _disable;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private TaskCompletionSource _scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private UpdateView _view = new();
    private bool _prereleases;
    private Task? _background;
    private Task? _stop;
    private int _manualPending;

    internal UpdateSession(string profileDirectory, Config config, HttpClient? client = null,
        TimeProvider? timeProvider = null, Func<string?>? disableEnvironment = null,
        SemanticVersion? currentVersion = null, string? channel = null)
    {
        _client = client ?? UpdateService.CreateHttpClient();
        _time = timeProvider ?? TimeProvider.System;
        _disable = disableEnvironment ?? (() => Environment.GetEnvironmentVariable("MEOWCHAN_DISABLE_UPDATE_CHECK"));
        string version = typeof(UpdateSession).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(UpdateSession).Assembly.GetName().Version!.ToString(3);
        _current = currentVersion ?? SemanticVersion.Parse(version);
        _channel = channel ?? InstallChannelDetector.Current.Channel;
        _prereleases = config.IncludePrereleaseUpdates;
        UpdateServiceOptions options = new()
        {
            CurrentVersion = _current, AutomaticChecksEnabled = config.AutomaticUpdateChecks,
            IncludePrereleases = _prereleases, Channel = _channel, Schedule = config.GetUpdateSchedule()
        };
        _runtimeIdentifier = options.RuntimeIdentifier;
        _service = new UpdateService(_client, new UpdateStateStore(profileDirectory), options, _time, _disable);
        _view = new(EnvironmentDisabled: _disable() == "1");
    }

    internal event Action? Changed;
    internal UpdateView View { get { lock (_gate) return _view; } }

    internal void Start()
    {
        lock (_gate)
            if (_background == null && _stop == null) _background = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await RefreshAsync().ConfigureAwait(false);
            // MEOWCHAN_UPDATE_SIMULATE: no network is involved, so a tester does not need to wait out the start-up quiet time.
            bool simulating = UpdateService.ParseSimulated(Environment.GetEnvironmentVariable(UpdateService.SimulateVariable)) != null;
            await Task.Delay(TimeSpan.FromSeconds(simulating ? 3 : 30), _time, _lifetime.Token).ConfigureAwait(false);
            while (true)
            {
                UpdateCheckResult? result = await CheckAsync(UpdateCheckKind.Automatic).ConfigureAwait(false);
                await WaitForNextCheckAsync(result?.Error == UpdateCheckError.Persistence).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { Log.Information(error, "Background update checking stopped."); }
    }

    private async Task WaitForNextCheckAsync(bool persistenceFailed)
    {
        while (true)
        {
            Task changed;
            lock (_gate) changed = _scheduleChanged.Task;
            TimeSpan delay = persistenceFailed ? _service.AutomaticInterval
                : await _service.GetAutomaticDelayAsync(_lifetime.Token).ConfigureAwait(false);
            if (delay == TimeSpan.Zero) return;
            try { await changed.WaitAsync(delay, _time, _lifetime.Token).ConfigureAwait(false); }
            catch (TimeoutException) { return; }
            persistenceFailed = false;
        }
    }

    private void SignalScheduleChanged()
    {
        lock (_gate)
        {
            TaskCompletionSource previous = _scheduleChanged;
            _scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    internal async Task ConfigureAsync(Config config)
    {
        await _operations.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            await _service.ConfigureAsync(config.AutomaticUpdateChecks, config.IncludePrereleaseUpdates,
                config.GetUpdateSchedule(), _lifetime.Token).ConfigureAwait(false);
            _prereleases = config.IncludePrereleaseUpdates;
            await RefreshCoreAsync(clearManual: true).ConfigureAwait(false);
            SignalScheduleChanged();
        }
        finally { _operations.Release(); }
    }

    internal async Task<UpdateCheckResult?> CheckAsync(UpdateCheckKind kind = UpdateCheckKind.Manual)
    {
        bool manual = kind == UpdateCheckKind.Manual;
        if (manual && Interlocked.CompareExchange(ref _manualPending, 1, 0) != 0) return null;
        bool acquired = false;
        try
        {
            // Publish before waiting for an automatic request, so repeated clicks cannot queue more checks.
            if (manual) Publish(View with { IsChecking = true, ManualResult = null });
            await _operations.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            acquired = true;
            UpdateCheckResult result = await _service.CheckAsync(kind, _lifetime.Token).ConfigureAwait(false);
            await RefreshCoreAsync().ConfigureAwait(false);
            UpdateView view = View;
            // A manual check deliberately reveals even a previously skipped release.
            if (manual)
            {
                Publish(view with { ManualResult = result,
                    Update = result.Status == UpdateCheckStatus.Available ? result.Update : view.Update });
                SignalScheduleChanged();
            }
            return result;
        }
        finally
        {
            if (manual)
            {
                Publish(View with { IsChecking = false });
                Interlocked.Exchange(ref _manualPending, 0);
            }
            if (acquired) _operations.Release();
        }
    }

    /// <param name="expected">When given, only that version is skipped; a newer release found meanwhile stays visible.</param>
    internal async Task SkipAsync(SemanticVersion? expected = null)
    {
        await _operations.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            if (View.Update is not { } update || expected != null && !update.Version.Equals(expected)) return;
            await _service.SkipVersionAsync(update.Version, _lifetime.Token).ConfigureAwait(false);
            await RefreshCoreAsync(clearManual: true).ConfigureAwait(false);
        }
        finally { _operations.Release(); }
    }

    private async Task RefreshAsync()
    {
        await _operations.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try { await RefreshCoreAsync().ConfigureAwait(false); }
        finally { _operations.Release(); }
    }

    private async Task RefreshCoreAsync(bool clearManual = false)
    {
        try
        {
            UpdateState state = await _service.GetStateAsync(_lifetime.Token).ConfigureAwait(false);
            bool disabled = _disable() == "1";
            UpdateInfo? update = state.FoundUpdate is { } found && !disabled && found.Version.CompareTo(_current) > 0
                && !found.Version.Equals(state.SkippedVersion) && (_prereleases || !found.Version.IsPrerelease)
                ? UpdateReleaseParser.ForChannel(found, _runtimeIdentifier, _channel) : null;
            Publish(View with { LastCheckedUtc = state.LastCheckedUtc, Update = update,
                ManualResult = clearManual ? null : View.ManualResult, EnvironmentDisabled = disabled });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Information(error, "Could not read profile update state.");
        }
    }

    private void Publish(UpdateView view)
    {
        Action? changed;
        lock (_gate) { _view = view; changed = Changed; }
        if (changed == null) return;
        foreach (Action observer in changed.GetInvocationList())
            try { observer(); } catch (Exception error) { Log.Warning(error, "Update observer failed."); }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate) return new ValueTask(_stop ??= StopCoreAsync());
    }

    private async Task StopCoreAsync()
    {
        _lifetime.Cancel();
        if (_background != null) await _background.ConfigureAwait(false);
        await _operations.WaitAsync().ConfigureAwait(false);
        try { _service.Dispose(); _client.Dispose(); lock (_gate) Changed = null; }
        finally
        {
            _operations.Release();
            _operations.Dispose();
            _lifetime.Dispose();
        }
    }
}
