using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

/// <summary>P53-PERF-V3: operating limits, host recovery, tray cadence and the background profile.</summary>
[Collection("Localization")]
public sealed class BackgroundPolicySettingsTests
{
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    // P-083 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task StableTrayKeepsOneConnectionWithoutPeriodicHandshakes()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);
        int lost = 0;

        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => Interlocked.Increment(ref lost));
        await Eventually(() => monitor.HasSubscription, "the owner-change subscription");

        // 60 s of a stable tray at the default control interval: not a single new handshake or property read.
        for (int second = 0; second < 60; second++) clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, bus.Connects);
        Assert.Equal(1, bus.Queries);
        Assert.Equal(0, monitor.Counts.ControlProbes);

        // The rare control probe reuses the held connection.
        clock.Advance(FiveMinutes - TimeSpan.FromSeconds(60));
        await Eventually(() => bus.Queries == 2, "the control probe");
        Assert.Equal(1, bus.Connects);
        Assert.Equal(1, monitor.Counts.ControlProbes);
        Assert.Equal(0, lost);
        Assert.Equal(1, bus.Connections.Single().ActiveSubscriptions);
    }

    [Fact]
    public async Task PanelLossSignalBringsTheWindowBackAtOnceAndOnlyOnce()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int lost = 0;

        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => { Interlocked.Increment(ref lost); shown.TrySetResult(); });
        await Eventually(() => monitor.HasSubscription, "the owner-change subscription");

        bus.Hosted = false;
        bus.Connections.Single().Signal(); // NameOwnerChanged / StatusNotifierHostUnregistered
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Connections.Single().Signal();
        clock.Advance(FiveMinutes);
        await Task.Delay(50);
        Assert.Equal(1, lost);
        Assert.Equal(0, monitor.Counts.ControlProbes);
        Assert.False(monitor.IsWatching);

        // The window's restore path stops the watch: no subscription and no timer remain.
        monitor.StopWatching();
        Assert.False(monitor.HasSubscription);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
    }

    [Fact]
    public async Task OwnIconUnregisteredSignalIsCheckedLikeAPanelLoss()
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => shown.TrySetResult());
        await Eventually(() => monitor.HasSubscription, "the watcher subscription");

        bus.IconRegistered = false;
        bus.Connections.Single().Signal();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, monitor.Counts.Signals);
    }

    [Fact]
    public async Task BusRestartReconnectsAndSubscribesAgainWithoutShowingTheWindow()
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        int lost = 0;
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => Interlocked.Increment(ref lost));
        await Eventually(() => monitor.HasSubscription, "the first subscription");
        FakeConnection first = bus.Connections.Single();

        first.Restart();
        await Eventually(() => bus.Connections.Count == 2 && bus.Connections[1].ActiveSubscriptions == 1, "a resubscription after the bus restart");
        Assert.True(first.Disposed);
        Assert.Equal(0, first.ActiveSubscriptions);
        Assert.Equal(0, lost);
        Assert.True(monitor.IsWatching);
    }

    [Fact]
    public async Task BusRestartWithoutReturningHostKeepsTheShellReachable()
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => shown.TrySetResult());
        await Eventually(() => monitor.HasSubscription, "the subscription");

        bus.FailConnect = true;
        bus.Connections.Single().Restart();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(monitor.HasConnection);
    }

    [Fact]
    public async Task UnresponsiveTrayServiceTimesOutAndDropsTheConnection()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new() { HangQueries = true };
        using LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);

        Task<bool> check = monitor.IsAvailableAsync();
        await Eventually(() => bus.Queries == 1, "the pending query");
        clock.Advance(LinuxTrayHost.QueryTimeout);
        Assert.False(await check.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(bus.Connections.Single().Disposed);
        Assert.False(monitor.HasConnection);

        bus.HangQueries = false;
        Assert.True(await monitor.IsAvailableAsync());
        Assert.Equal(2, bus.Connects);
    }

    [Fact]
    public async Task StopAndDisposeReleaseTimerSubscriptionsAndConnection()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new();
        LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => { });
        await Eventually(() => monitor.HasSubscription, "the subscription");

        monitor.StopWatching();
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, monitor.Counts.ControlProbes);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
        Assert.False(bus.Connections.Single().Disposed); // kept for the next minimize

        monitor.StartWatching(FiveMinutes, () => { });
        await Eventually(() => monitor.HasSubscription, "the second subscription");
        monitor.Dispose();
        Assert.True(bus.Connections.Single().Disposed);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
        Assert.False(await monitor.IsAvailableAsync());
        Assert.Equal(1, bus.Connects);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(60, 60)]
    [InlineData(61, 60)]
    public void ProbeIntervalStaysWithinTheVisibleRange(int minutes, int expected) =>
        Assert.Equal(TimeSpan.FromMinutes(expected), LinuxTrayHostMonitor.ProbeInterval(minutes));

    [Fact]
    public void TrayProbeSettingDefaultsRoundTripsAndClamps()
    {
        Config legacy = JsonSerializer.Deserialize<Config>("{}")!;
        Assert.Equal(Config.TrayHostProbeMinutesDefault, legacy.TrayHostProbeMinutes);
        Assert.Equal((5, 1, 60), (Config.TrayHostProbeMinutesDefault, Config.TrayHostProbeMinutesMinimum, Config.TrayHostProbeMinutesMaximum));

        Config original = new() { TrayHostProbeMinutes = 17 };
        Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize<Config>()!;
        Config applied = new();
        applied.CopySettingsFieldsFrom(imported);
        Config copied = new();
        copied.CopyFrom(applied);
        foreach (Config config in new[] { imported, applied, copied, copied.Clone() })
            Assert.Equal(17, config.TrayHostProbeMinutes);

        foreach ((int value, int clamped) in new[] { (0, 1), (61, 60) })
        {
            Config draft = new() { TrayHostProbeMinutes = value };
            Assert.Equal(nameof(Config.TrayHostProbeMinutes), Assert.Throws<ArgumentOutOfRangeException>(draft.Validate).ParamName);
            Config read = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(draft))!;
            Assert.Equal(clamped, read.TrayHostProbeMinutes);
        }
    }

    // Shared --------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("budgets.trayHostProbeMinutes")]
    [InlineData("budgets.trayHostProbeMinutesHint")]
    public void NewTextsExistInEnglishAndGerman(string key)
    {
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]));
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
        Assert.Contains(BackgroundPolicyCatalog.Entries, entry => entry.Key == key);
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + what + ".");
            await Task.Delay(5);
        }
    }

    private sealed class FakeBus : ITrayBusConnector
    {
        private int _connects, _queries;
        internal volatile bool Hosted = true, IconRegistered = true, FailConnect, HangQueries;
        internal List<FakeConnection> Connections { get; } = new();
        internal int Connects => Volatile.Read(ref _connects);
        internal int Queries => Volatile.Read(ref _queries);
        internal void CountQuery() => Interlocked.Increment(ref _queries);

        public Task<ITrayBusConnection> ConnectAsync()
        {
            Interlocked.Increment(ref _connects);
            if (FailConnect) return Task.FromException<ITrayBusConnection>(new InvalidOperationException("no bus"));
            FakeConnection connection = new(this);
            lock (Connections) Connections.Add(connection);
            return Task.FromResult<ITrayBusConnection>(connection);
        }
    }

    private sealed class FakeConnection(FakeBus bus) : ITrayBusConnection
    {
        private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<Action> _watchers = new();
        internal bool Disposed { get; private set; }
        internal int ActiveSubscriptions { get { lock (_watchers) return _watchers.Count; } }
        public Task Disconnected => _disconnected.Task;

        public Task<bool> QueryAsync(int processId)
        {
            Assert.Equal(123, processId);
            if (Disposed) return Task.FromException<bool>(new ObjectDisposedException(nameof(FakeConnection)));
            bus.CountQuery();
            return bus.HangQueries ? new TaskCompletionSource<bool>().Task : Task.FromResult(bus.Hosted && bus.IconRegistered);
        }

        public Task<IDisposable> WatchAsync(Action changed)
        {
            lock (_watchers) _watchers.Add(changed);
            return Task.FromResult<IDisposable>(new Subscription(this, changed));
        }

        internal void Signal()
        {
            Action[] watchers;
            lock (_watchers) watchers = _watchers.ToArray();
            foreach (Action watcher in watchers) watcher();
        }

        internal void Restart() => _disconnected.TrySetResult();

        public void Dispose()
        {
            Disposed = true;
            lock (_watchers) _watchers.Clear();
            _disconnected.TrySetResult();
        }

        private sealed class Subscription(FakeConnection owner, Action changed) : IDisposable
        {
            public void Dispose() { lock (owner._watchers) owner._watchers.Remove(changed); }
        }
    }
}
