using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace MeowChan.Desktop.Updates;

/// <summary>
/// UI-independent R10-15a checking. Use one service per leased profile and a dedicated client.
/// The caller owns the client; no downloads, browser launches, identifiers or telemetry are sent.
/// </summary>
public sealed class UpdateService : IDisposable
{
    /// <summary>
    /// Tester switch: <c>MEOWCHAN_UPDATE_SIMULATE=&lt;semantic version&gt;</c> makes every check answer as if that version were the
    /// latest release, with no network request, so the update toast, title bar notice and tray entry can be triggered on any machine.
    /// Nothing of a simulated check is written to <c>update-state.json</c> (no check time, no found update, no skipped version):
    /// the next start without the variable behaves as if it never happened. <c>MEOWCHAN_DISABLE_UPDATE_CHECK=1</c> still wins.
    /// Unset, empty or not a valid semantic version: the switch is off and a real check runs.
    /// </summary>
    public const string SimulateVariable = "MEOWCHAN_UPDATE_SIMULATE";
    private readonly HttpClient _client;
    private readonly UpdateStateStore _store;
    private UpdateServiceOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<string?> _disableEnvironment;
    private readonly Func<string?> _simulateEnvironment;
    private UpdateInfo? _simulatedFound;
    private SemanticVersion? _simulatedSkipped;
    private string? _simulationLogged;
    private readonly Action<UpdateCheckError, Exception?> _diagnostic;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;
    private long _checkGeneration;
    private UpdateCheckResult? _lastResult;

    public UpdateService(HttpClient client, UpdateStateStore store, UpdateServiceOptions options,
        TimeProvider? timeProvider = null, Func<string?>? disableEnvironment = null,
        Action<UpdateCheckError, Exception?>? diagnostic = null, Func<string?>? simulateEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.CurrentVersion);
        if (options.RequestTimeout <= TimeSpan.Zero || options.RequestTimeout > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(options), "Request timeout must be positive and at most five minutes.");
        if (options.MaximumResponseBytes is < 1 or > 4 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "Response limit must be between 1 byte and 4 MiB.");
        _client = client;
        _store = store;
        _options = options with { Schedule = options.Schedule.Clamped() };
        _time = timeProvider ?? TimeProvider.System;
        _disableEnvironment = disableEnvironment ?? (() => Environment.GetEnvironmentVariable("MEOWCHAN_DISABLE_UPDATE_CHECK"));
        _simulateEnvironment = simulateEnvironment ?? (() => Environment.GetEnvironmentVariable(SimulateVariable));
        _diagnostic = diagnostic ?? ((error, exception) => Log.Information(exception, "Update check failed: {Reason}", error));
    }

    /// <summary>Creates the dedicated production transport: no redirects, cookies, credentials or default headers.</summary>
    public static HttpClient CreateHttpClient()
    {
        HttpClientHandler? handler = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false
        };
        try
        {
            HttpClient client = new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            handler = null; // Ownership passed to the returned client.
            return client;
        }
        finally { handler?.Dispose(); }
    }

    public async Task<UpdateCheckResult> CheckAfterStartupAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        UpdateCheckResult? disabled = Disabled(UpdateCheckKind.Automatic);
        if (disabled is not null) return disabled;
        await Task.Delay(TimeSpan.FromSeconds(30), _time, cancellationToken).ConfigureAwait(false);
        return await CheckAsync(UpdateCheckKind.Automatic, cancellationToken).ConfigureAwait(false);
    }

    internal async Task ConfigureAsync(bool automaticChecks, bool includePrereleases, Config.UpdateSchedule schedule, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _options = _options with { AutomaticChecksEnabled = automaticChecks, IncludePrereleases = includePrereleases, Schedule = schedule.Clamped() };
            _lastResult = null;
        }
        finally { _gate.Release(); }
    }

    public async Task<UpdateState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            UpdateState state = _store.Load();
            // A simulated update lives in memory only, and only while the switch is set.
            return Simulated() is null ? state : state with { FoundUpdate = _simulatedFound, SkippedVersion = _simulatedSkipped };
        }
        finally { _gate.Release(); }
    }

    public async Task SkipVersionAsync(SemanticVersion? version, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Simulated() is not null) _simulatedSkipped = version;
            else _store.Save(_store.Load() with { SkippedVersion = version }, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>The version the tester asked to simulate; null when the switch is unset or not a valid semantic version.</summary>
    internal static SemanticVersion? ParseSimulated(string? value) =>
        SemanticVersion.TryParse(value?.Trim(), out SemanticVersion? version) ? version : null;

    private SemanticVersion? Simulated()
    {
        string? raw = _simulateEnvironment();
        SemanticVersion? version = ParseSimulated(raw);
        string key = version?.ToString() ?? (string.IsNullOrWhiteSpace(raw) ? string.Empty : "invalid:" + raw.Trim());
        if (key.Length != 0 && key != _simulationLogged)
        {
            _simulationLogged = key;
            if (version is null) Log.Warning("{Variable} is not a valid semantic version and is ignored; real update checks run.", SimulateVariable);
            else Log.Warning("{Variable}={Version}: update checks are simulated, with no network request and nothing saved.", SimulateVariable, version);
        }
        return version;
    }

    private UpdateCheckResult Simulate(SemanticVersion version, UpdateCheckKind kind)
    {
        bool newer = version.CompareTo(_options.CurrentVersion) > 0 && (_options.IncludePrereleases || !version.IsPrerelease);
        if (!newer)
        {
            _simulatedFound = null;
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }
        Uri release = UpdateReleaseParser.ReleaseUri("v" + version);
        UpdateInfo update = new(version, release, release);
        _simulatedFound = update;
        bool skipped = kind == UpdateCheckKind.Automatic && version.Equals(_simulatedSkipped);
        return new UpdateCheckResult(skipped ? UpdateCheckStatus.Skipped : UpdateCheckStatus.Available, update);
    }

    public async Task<UpdateCheckResult> CheckAsync(UpdateCheckKind kind, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (kind is not (UpdateCheckKind.Automatic or UpdateCheckKind.Manual)) throw new ArgumentOutOfRangeException(nameof(kind));
        cancellationToken.ThrowIfCancellationRequested();
        UpdateCheckResult? disabled = Disabled(kind);
        if (disabled is not null) return disabled;
        long generation = Interlocked.Read(ref _checkGeneration);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            disabled = Disabled(kind);
            if (disabled is not null) return disabled;
            if (Simulated() is { } simulated) return Simulate(simulated, kind);
            if (generation != _checkGeneration && _lastResult is not null)
            {
                if (_lastResult.Status is not (UpdateCheckStatus.Available or UpdateCheckStatus.Skipped)) return _lastResult;
                bool skipped = kind == UpdateCheckKind.Automatic && _lastResult.Update!.Version.Equals(_store.Load().SkippedVersion);
                return _lastResult with { Status = skipped ? UpdateCheckStatus.Skipped : UpdateCheckStatus.Available };
            }
            UpdateState state = _store.LoadForCheck();
            DateTimeOffset now = _time.GetUtcNow();
            if (kind == UpdateCheckKind.Automatic && RemainingDelay(state, now) > TimeSpan.Zero)
                return new UpdateCheckResult(UpdateCheckStatus.Throttled, EligibleUpdate(state));
            // Keep the normal interval after interrupted attempts. Only a completed transport failure shortens it.
            state = state with { LastCheckedUtc = now, LastAttemptHadTransportFailure = false };
            _store.Save(state, cancellationToken);
            UpdateCheckResult result = await FetchAsync(state, kind, cancellationToken).ConfigureAwait(false);
            if (result.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.Available or UpdateCheckStatus.Skipped)
                _store.Save(state with { FoundUpdate = result.Update }, cancellationToken);
            else if (result.Error is UpdateCheckError.Network or UpdateCheckError.Timeout)
                _store.Save(state with { LastAttemptHadTransportFailure = true }, cancellationToken);
            _lastResult = result;
            Interlocked.Increment(ref _checkGeneration);
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _diagnostic(UpdateCheckError.Persistence, error);
            UpdateCheckResult failed = new(UpdateCheckStatus.Failed, Error: UpdateCheckError.Persistence);
            _lastResult = failed;
            Interlocked.Increment(ref _checkGeneration);
            return failed;
        }
        finally { _gate.Release(); }
    }

    internal async Task<TimeSpan> GetAutomaticDelayAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Disabled(UpdateCheckKind.Automatic) != null || Simulated() != null) return AutomaticInterval;
            return RemainingDelay(_store.Load(), _time.GetUtcNow());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return AutomaticInterval;
        }
        finally { _gate.Release(); }
    }

    internal TimeSpan AutomaticInterval => TimeSpan.FromHours(_options.Schedule.IntervalHours);

    private TimeSpan RemainingDelay(UpdateState state, DateTimeOffset now)
    {
        if (state.LastCheckedUtc is not { } last || now < last) return TimeSpan.Zero;
        TimeSpan interval = state.LastAttemptHadTransportFailure
            ? TimeSpan.FromMinutes(_options.Schedule.RetryMinutes) : AutomaticInterval;
        TimeSpan elapsed = now - last;
        return elapsed < interval ? interval - elapsed : TimeSpan.Zero;
    }

    private async Task<UpdateCheckResult> FetchAsync(UpdateState state, UpdateCheckKind kind, CancellationToken callerToken)
    {
        using CancellationTokenSource timeout = new(_options.RequestTimeout, _time);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, timeout.Token);
        try
        {
            // An injected client must also be dedicated: reject ambient auth/custom headers rather than leak them.
            foreach (System.Collections.Generic.KeyValuePair<string, System.Collections.Generic.IEnumerable<string>> header in _client.DefaultRequestHeaders)
                if (!string.Equals(header.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Update transport must not carry default headers other than User-Agent.");
            Uri endpoint = new(_options.IncludePrereleases
                ? "https://api.github.com/repos/grassmann-it/MeowChan/releases?per_page=100"
                : "https://api.github.com/repos/grassmann-it/MeowChan/releases/latest");
            using HttpRequestMessage request = new(HttpMethod.Get, endpoint);
            request.Headers.UserAgent.ParseAdd("MeowChan/" + _options.CurrentVersion);
            using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return Failure(UpdateCheckError.RateLimited);
            if (!response.IsSuccessStatusCode) return Failure(UpdateCheckError.Http);
            byte[] bytes = await ReadBoundedAsync(response.Content, linked.Token).ConfigureAwait(false);
            UpdateInfo? newest = UpdateReleaseParser.Parse(bytes, _options.IncludePrereleases, _options.RuntimeIdentifier, _options.Channel);
            if (newest is null && !_options.IncludePrereleases) return Failure(UpdateCheckError.InvalidResponse);
            UpdateInfo? update = newest is not null && newest.Version.CompareTo(_options.CurrentVersion) > 0 ? newest : null;
            if (update is null) return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            bool skipped = kind == UpdateCheckKind.Automatic && update.Version.Equals(state.SkippedVersion);
            return new UpdateCheckResult(skipped ? UpdateCheckStatus.Skipped : UpdateCheckStatus.Available, update);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested) { return Failure(UpdateCheckError.Timeout); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        { return Failure(UpdateCheckError.RateLimited, error); }
        catch (HttpRequestException error) when (error.StatusCode.HasValue) { return Failure(UpdateCheckError.Http, error); }
        catch (HttpRequestException error) { return Failure(UpdateCheckError.Network, error); }
        catch (JsonException error) { return Failure(UpdateCheckError.InvalidResponse, error); }
        catch (InvalidDataException error) { return Failure(UpdateCheckError.InvalidResponse, error); }
        catch (IOException error) { return Failure(UpdateCheckError.Network, error); }
    }

    private async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > _options.MaximumResponseBytes) throw new InvalidDataException("Release response is too large.");
        using Stream source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream destination = new();
        byte[] buffer = new byte[Math.Min(16 * 1024, _options.MaximumResponseBytes + 1)];
        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, _options.MaximumResponseBytes - (int)destination.Length + 1)), cancellationToken).ConfigureAwait(false);
            if (read == 0) return destination.ToArray();
            if (destination.Length + read > _options.MaximumResponseBytes) throw new InvalidDataException("Release response is too large.");
            destination.Write(buffer, 0, read);
        }
    }

    private UpdateInfo? EligibleUpdate(UpdateState state) => state.FoundUpdate is { } found
        && found.Version.CompareTo(_options.CurrentVersion) > 0 && !found.Version.Equals(state.SkippedVersion)
        && (_options.IncludePrereleases || !found.Version.IsPrerelease) ? found : null;

    private UpdateCheckResult? Disabled(UpdateCheckKind kind) => _disableEnvironment() == "1"
        ? new UpdateCheckResult(UpdateCheckStatus.Disabled, DisabledReason: UpdateDisabledReason.Environment)
        : kind == UpdateCheckKind.Automatic && !_options.AutomaticChecksEnabled
            ? new UpdateCheckResult(UpdateCheckStatus.Disabled, DisabledReason: UpdateDisabledReason.AutomaticChecksOff) : null;

    /// <summary>Releases the owned gate after callers have drained operations. The injected transport remains caller-owned.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _gate.Dispose();
    }

    private UpdateCheckResult Failure(UpdateCheckError error, Exception? exception = null)
    {
        _diagnostic(error, exception);
        return new UpdateCheckResult(UpdateCheckStatus.Failed, Error: error);
    }
}
