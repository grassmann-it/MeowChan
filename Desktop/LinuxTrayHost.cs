using System;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Diagnostics;
using Tmds.DBus.Protocol;

namespace MeowChan.Desktop;

/// <summary>Checks the actual StatusNotifier host and this process's registered icon.</summary>
internal static class LinuxTrayHost
{
    internal const string WatcherName = "org.kde.StatusNotifierWatcher";
    internal const string WatcherPath = "/StatusNotifierWatcher";
    /// <summary>Bound for a missing or unresponsive desktop service, per connect and per query.</summary>
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2);

    internal static Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        IsAvailableAsync(DBusAddress.Session, cancellationToken);

    internal static async Task<bool> IsAvailableAsync(string? address, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrEmpty(address)) return false;
            using DBusConnection connection = new(address);
            // Bound a missing or unresponsive desktop service. Disposing this private
            // connection also ends any outstanding request when the timeout expires.
            return await QueryAsync(connection, connect: true, Environment.ProcessId).WaitAsync(QueryTimeout, cancellationToken);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static async Task<bool> QueryAsync(DBusConnection connection, bool connect, int processId)
    {
        if (connect) await connection.ConnectAsync();
        bool hosted = await connection.CallMethodAsync(GetProperty(connection, "IsStatusNotifierHostRegistered"),
            static (message, _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadSignature("b");
                return reader.ReadBool();
            });
        if (!hosted) return false;
        string[] items = await connection.CallMethodAsync(GetProperty(connection, "RegisteredStatusNotifierItems"),
            static (message, _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadSignature("as");
                return reader.ReadArrayOfString();
            });
        return HasRegisteredIcon(items, processId);
    }

    internal static bool HasRegisteredIcon(string[] items, int processId)
    {
        string prefix = $"org.kde.StatusNotifierItem-{processId}-";
        // Avalonia owns org.kde.StatusNotifierItem-{pid}-{counter}. The production
        // desktop has one MainWindow/icon; rapid-window smoke also uses this process.
        return items.Any(item =>
        {
            string service = item.Split('/')[0];
            return service.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(service.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int counter) && counter >= 0;
        });
    }

    private static MessageBuffer GetProperty(DBusConnection connection, string property)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: WatcherName, path: WatcherPath,
            @interface: "org.freedesktop.DBus.Properties", member: "Get", signature: "ss");
        writer.WriteString(WatcherName);
        writer.WriteString(property);
        return writer.CreateMessage();
    }
}

/// <summary>One held session-bus connection used for tray host queries and change signals (P-083).</summary>
internal interface ITrayBusConnection : IDisposable
{
    /// <summary>Whether a StatusNotifier host runs and this process's icon is registered with it.</summary>
    Task<bool> QueryAsync(int processId);
    /// <summary>
    /// Subscribes to owner changes of the StatusNotifier watcher and to the watcher's own host/item signals.
    /// <paramref name="changed"/> runs on a bus thread, must be short and must not throw. Disposing ends both subscriptions.
    /// </summary>
    Task<IDisposable> WatchAsync(Action changed);
    /// <summary>Completes when the bus connection ends (bus restart, broken socket or disposal).</summary>
    Task Disconnected { get; }
}

internal interface ITrayBusConnector
{
    Task<ITrayBusConnection> ConnectAsync();
}

internal readonly record struct TrayHostMonitorCounts(long Connects, long Queries, long Signals, long ControlProbes);

/// <summary>
/// Keeps one D-Bus connection while the window is hidden in the tray instead of opening a new connection every second.
/// Owner changes of the StatusNotifier watcher and its host/item signals trigger an immediate check; a rare, configurable
/// control probe covers hosts that do not signal. A dropped bus (restart) is reconnected at the next check; when the host or
/// our icon cannot be confirmed, <c>lost</c> runs once so the caller can show the window again. Stopping releases every
/// subscription and the timer; disposing also closes the connection.
/// </summary>
internal sealed class LinuxTrayHostMonitor : IDisposable
{
    internal const int ProbeMinutesDefault = 5, ProbeMinutesMinimum = 1, ProbeMinutesMaximum = 60;

    private readonly ITrayBusConnector _connector;
    private readonly TimeProvider _clock;
    private readonly int _processId;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private ITrayBusConnection? _connection;
    private IDisposable? _subscription;
    private ITrayBusConnection? _subscribedConnection;
    private ITimer? _controlTimer;
    private Action? _lost;
    private long _watchGeneration;
    private bool _checkRunning, _checkAgain, _disposed;
    private long _connects, _queries, _signals, _controlProbes;

    internal LinuxTrayHostMonitor(ITrayBusConnector connector, TimeProvider? clock = null, int? processId = null)
    {
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _clock = clock ?? TimeProvider.System;
        _processId = processId ?? Environment.ProcessId;
    }

    /// <summary>The production monitor for the session bus; without a bus address every check reports "unavailable".</summary>
    internal static LinuxTrayHostMonitor CreateForSessionBus() => new(new SessionBusConnector(DBusAddress.Session));

    internal static TimeSpan ProbeInterval(int minutes) =>
        TimeSpan.FromMinutes(Math.Clamp(minutes, ProbeMinutesMinimum, ProbeMinutesMaximum));

    internal TrayHostMonitorCounts Counts => new(Interlocked.Read(ref _connects), Interlocked.Read(ref _queries),
        Interlocked.Read(ref _signals), Interlocked.Read(ref _controlProbes));

    internal bool IsWatching { get { lock (_sync) return _lost != null; } }
    internal bool HasSubscription { get { lock (_sync) return _subscription != null; } }
    internal bool HasConnection { get { lock (_sync) return _connection != null; } }

    /// <summary>One bounded check over the held connection, connecting (again) first if needed. Never throws.</summary>
    internal Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        CheckAvailabilityAsync(watchGeneration: null, cancellationToken);

    private async Task<bool> CheckAvailabilityAsync(long? watchGeneration, CancellationToken cancellationToken = default)
    {
        ITrayBusConnection? connection = null;
        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            connection = await EnsureConnectedAsync(linked.Token).ConfigureAwait(false);
            if (connection == null) return false;
            if (watchGeneration is { } generation && !await EnsureSubscribedAsync(connection, generation, linked.Token).ConfigureAwait(false))
                return false;
            Interlocked.Increment(ref _queries);
            PerformanceDiagnostics.Record("tray.host", "query", value: 1);
            return await connection.QueryAsync(_processId).WaitAsync(LinuxTrayHost.QueryTimeout, _clock, linked.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Closing the connection also ends an outstanding request after a timeout; the next check reconnects.
            if (connection != null) Drop(connection);
            return false;
        }
    }

    /// <summary>
    /// Watches the host while the window is hidden. <paramref name="lost"/> runs at most once per watch, on a background
    /// thread, when the host or this process's icon is gone and could not be confirmed again.
    /// </summary>
    internal void StartWatching(TimeSpan controlInterval, Action lost)
    {
        ArgumentNullException.ThrowIfNull(lost);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _watchGeneration++;
            _lost = lost;
            _controlTimer?.Dispose();
            _controlTimer = _clock.CreateTimer(static state => ((LinuxTrayHostMonitor)state!).OnControlTimer(), this,
                controlInterval, controlInterval);
        }
        PerformanceDiagnostics.Record("tray.host", "watch-start", value: (long)controlInterval.TotalSeconds);
        // Once subscribed, check immediately: host/item loss since the minimize check may not have sent us a signal.
        RequestCheck();
    }

    /// <summary>Ends a watch: no timer, no subscription and no further <c>lost</c> callback. The connection stays for the next minimize.</summary>
    internal void StopWatching()
    {
        IDisposable? subscription;
        lock (_sync)
        {
            _watchGeneration++;
            _lost = null;
            _controlTimer?.Dispose();
            _controlTimer = null;
            subscription = _subscription;
            _subscription = null;
            _subscribedConnection = null;
        }
        DisposeQuietly(subscription);
    }

    public void Dispose()
    {
        ITrayBusConnection? connection;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            connection = _connection;
            _connection = null;
        }
        StopWatching();
        _lifetime.Cancel();
        DisposeQuietly(connection);
        _lifetime.Dispose();
    }

    private void OnControlTimer()
    {
        Interlocked.Increment(ref _controlProbes);
        RequestCheck();
    }

    private void OnSignal()
    {
        Interlocked.Increment(ref _signals);
        RequestCheck();
    }

    // Coalesces signals, control probes and reconnects into one running check at a time.
    private void RequestCheck()
    {
        long generation;
        lock (_sync)
        {
            if (_disposed || _lost == null) return;
            if (_checkRunning) { _checkAgain = true; return; }
            _checkRunning = true;
            generation = _watchGeneration;
        }
        OpenActions.Start(() => RunChecksAsync(generation), "tray.host.check");
    }

    private async Task RunChecksAsync(long generation)
    {
        while (true)
        {
            bool available = await CheckAvailabilityAsync(generation).ConfigureAwait(false);
            Action? lost = null;
            IDisposable? subscription = null;
            lock (_sync)
            {
                if (!available && _lost != null && _watchGeneration == generation)
                {
                    lost = _lost;
                    _lost = null; // Once per watch: the caller shows the window again.
                    _controlTimer?.Dispose();
                    _controlTimer = null;
                    subscription = _subscription;
                    _subscription = null;
                    _subscribedConnection = null;
                }
                if (lost == null && _checkAgain && _lost != null && !_disposed)
                {
                    _checkAgain = false;
                    generation = _watchGeneration;
                    continue;
                }
                _checkRunning = false;
                _checkAgain = false;
            }
            if (lost != null)
            {
                PerformanceDiagnostics.Record("tray.host", "lost", value: 1);
                DisposeQuietly(subscription); // Release only this watch; a newer minimize may already be starting.
                try { lost(); }
                catch (Exception) { /* The window's own handler logs; a failing observer must not end the bus reader. */ }
            }
            return;
        }
    }

    private async Task<ITrayBusConnection?> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection != null) return _connection;
        }
        Interlocked.Increment(ref _connects);
        PerformanceDiagnostics.Record("tray.host", "connect", value: 1);
        Task<ITrayBusConnection> connecting = _connector.ConnectAsync();
        ITrayBusConnection connection;
        try { connection = await connecting.WaitAsync(LinuxTrayHost.QueryTimeout, _clock, cancellationToken).ConfigureAwait(false); }
        catch (Exception)
        {
            _ = connecting.ContinueWith(static task => { if (task.IsCompletedSuccessfully) task.Result.Dispose(); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        bool adopted = false;
        lock (_sync)
        {
            if (!_disposed && _connection == null) { _connection = connection; adopted = true; }
        }
        if (!adopted)
        {
            connection.Dispose();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _connection;
            }
        }
        _ = connection.Disconnected.ContinueWith(_ => OnDisconnected(connection), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return connection;
    }

    // Only the coalesced watch loop subscribes. A successful watch check always queries after the subscription is live.
    private async Task<bool> EnsureSubscribedAsync(ITrayBusConnection connection, long generation, CancellationToken token)
    {
        lock (_sync)
        {
            if (_disposed || _lost == null || _watchGeneration != generation || !ReferenceEquals(_connection, connection)) return false;
            if (_subscription != null) return true;
        }
        Task<IDisposable> subscribing = connection.WatchAsync(OnSignal);
        IDisposable subscription;
        try { subscription = await subscribing.WaitAsync(LinuxTrayHost.QueryTimeout, _clock, token).ConfigureAwait(false); }
        catch (Exception)
        {
            _ = subscribing.ContinueWith(static task =>
            {
                if (task.IsCompletedSuccessfully) DisposeQuietly(task.Result);
                else _ = task.Exception;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        lock (_sync)
        {
            if (!_disposed && _lost != null && _watchGeneration == generation && ReferenceEquals(_connection, connection))
            {
                _subscription = subscription;
                _subscribedConnection = connection;
                return true;
            }
        }
        DisposeQuietly(subscription);
        return false;
    }

    private void OnDisconnected(ITrayBusConnection connection)
    {
        IDisposable? subscription = null;
        bool watching;
        lock (_sync)
        {
            if (!ReferenceEquals(_connection, connection)) return;
            _connection = null;
            if (ReferenceEquals(_subscribedConnection, connection))
            {
                subscription = _subscription;
                _subscription = null;
                _subscribedConnection = null;
            }
            watching = _lost != null && !_disposed;
        }
        PerformanceDiagnostics.Record("tray.host", "disconnected", value: 1);
        DisposeQuietly(subscription);
        connection.Dispose();
        // A restarted bus: reconnect, query and subscribe again at once.
        if (watching) RequestCheck();
    }

    private void Drop(ITrayBusConnection connection)
    {
        IDisposable? subscription = null;
        lock (_sync)
        {
            if (!ReferenceEquals(_connection, connection)) return;
            _connection = null;
            if (ReferenceEquals(_subscribedConnection, connection))
            {
                subscription = _subscription;
                _subscription = null;
                _subscribedConnection = null;
            }
        }
        DisposeQuietly(subscription);
        DisposeQuietly(connection);
    }

    private static void DisposeQuietly(IDisposable? disposable)
    {
        try { disposable?.Dispose(); }
        catch (Exception) { /* Teardown of a broken bus connection must not reach the window. */ }
    }

    private sealed class SessionBusConnector(string? address) : ITrayBusConnector
    {
        public async Task<ITrayBusConnection> ConnectAsync()
        {
            if (string.IsNullOrEmpty(address)) throw new InvalidOperationException("No D-Bus session bus address.");
            // Ownership: returned inside SessionBusConnection, disposed on failure.
#pragma warning disable CA2000
            DBusConnection connection = new(address);
#pragma warning restore CA2000
            try
            {
                await connection.ConnectAsync().AsTask().ConfigureAwait(false);
                return new SessionBusConnection(connection);
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
    }

    private sealed class SessionBusConnection : ITrayBusConnection
    {
        private readonly DBusConnection _connection;

        internal SessionBusConnection(DBusConnection connection)
        {
            _connection = connection;
            Disconnected = connection.DisconnectedAsync();
        }

        public Task Disconnected { get; }

        public Task<bool> QueryAsync(int processId) => LinuxTrayHost.QueryAsync(_connection, connect: false, processId);

        public async Task<IDisposable> WatchAsync(Action changed)
        {
            MatchRule owner = new()
            {
                Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Path = "/org/freedesktop/DBus",
                Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = LinuxTrayHost.WatcherName
            };
            // Host and item (un)registration, e.g. StatusNotifierItemUnregistered for our own icon.
            MatchRule watcher = new()
            {
                Type = MessageType.Signal, Path = LinuxTrayHost.WatcherPath, Interface = LinuxTrayHost.WatcherName
            };
            IDisposable first = await Subscribe(owner).ConfigureAwait(false);
            try { return new Subscriptions(first, await Subscribe(watcher).ConfigureAwait(false)); }
            catch
            {
                first.Dispose();
                throw;
            }

            Task<IDisposable> Subscribe(MatchRule rule) => _connection.AddMatchAsync<bool>(rule, static (_, _) => true,
                notification =>
                {
                    // Completion notifications carry no value; the Disconnected task covers a closed connection.
                    if (!notification.HasValue) return;
                    try { changed(); }
                    catch (Exception) { /* Never throw on the bus reader: that would disconnect it. */ }
                }, emitOnCapturedContext: false, flags: ObserverFlags.None, state: null).AsTask();
        }

        public void Dispose() => _connection.Dispose();
    }

    private sealed class Subscriptions(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            try { first.Dispose(); }
            finally { second.Dispose(); }
        }
    }
}
