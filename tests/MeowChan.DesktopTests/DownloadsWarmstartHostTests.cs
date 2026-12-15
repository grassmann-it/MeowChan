using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Warmstart;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Serilog;
using Serilog.Events;

namespace MeowChan.DesktopTests;

public sealed class DownloadsWarmstartHostTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private const string BoundPrefix = "Downloads warm start: bound";
    private const string MissedPrefix = "Downloads warm start: missed:";

    [Fact]
    public async Task CachedDownloadsBindWhenTheVolumeIdentityChanges()
    {
        using TempDirectory profile = new();
        Seed(profile.Path);
        string path = Path.Combine(profile.Path, "cache", "warmstart-v1", "downloads.json");
        string snapshot = File.ReadAllText(path);
        string directoryIdentity = JsonNode.Parse(snapshot)!["header"]!["profileDirIdentity"]!.GetValue<string>();
        File.WriteAllText(path, snapshot.Replace(directoryIdentity, "0000000000000000-0000000000000001", StringComparison.Ordinal));

        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>(), (_, _) => new ObservedStore());
        await host.StartAsync().WaitAsync(Deadline);
        await WaitUntilAsync(() => host.StartupDownloadsWarmstart != null, Deadline);
        Assert.Single(host.StartupDownloadsWarmstart!.Threads);
        Assert.Single(host.StartupDownloadsWarmstart.Boards);
    }

    [Fact]
    public async Task LateHitBindsAfterReadyUntilLiveRowsAreDisplayed()
    {
        using TempDirectory profile = new();
        Seed(profile.Path);
        CollectingLogger log = new();
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>(), (_, _) => new ObservedStore(),
            logger: log, afterDownloadsWarmstartReadForTests: () => { read.TrySetResult(); release.Task.GetAwaiter().GetResult(); });
        Task startup = host.StartAsync();
        await read.Task.WaitAsync(Deadline);
        await startup.WaitAsync(Deadline);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.Null(host.StartupDownloadsWarmstart);

        release.TrySetResult();
        await WaitUntilAsync(() => host.StartupDownloadsWarmstart != null, Deadline);
        host.RecordDownloadsWarmstartBound(host.StartupDownloadsWarmstart!.Threads.Length
            + host.StartupDownloadsWarmstart.Boards.Length);

        Assert.Single(log.Messages, message => message.StartsWith(BoundPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, message => message.StartsWith(MissedPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RetirementBeforeALateHitPreventsResurrectionAndLogsOneMiss()
    {
        using TempDirectory profile = new();
        Seed(profile.Path);
        CollectingLogger log = new();
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>(), (_, _) => new ObservedStore(),
            logger: log, afterDownloadsWarmstartReadForTests: () => { read.TrySetResult(); release.Task.GetAwaiter().GetResult(); });
        Task startup = host.StartAsync();
        await read.Task.WaitAsync(Deadline);
        await startup.WaitAsync(Deadline);

        host.RetireStartupDownloadsWarmstart();
        release.TrySetResult();
        await Task.Delay(TimeSpan.FromMilliseconds(200));

        Assert.Null(host.StartupDownloadsWarmstart);
        Assert.Single(log.Messages, message => message.StartsWith(MissedPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, message => message.StartsWith(BoundPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProfileWithoutManifestLogsExactlyOneMissingDecision()
    {
        using TempDirectory profile = new();
        MinimalConfig(profile.Path);
        CollectingLogger log = new();
        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>(), (_, _) => new ObservedStore(),
            logger: log);
        await host.StartAsync().WaitAsync(Deadline);

        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.Null(host.StartupDownloadsWarmstart);
        Assert.Single(log.Messages, message => message.StartsWith(MissedPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, message => message.StartsWith(BoundPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PendingReadSuppressesThePlaceholderOnlyForAnExistingProfile()
    {
        using TempDirectory existing = new();
        Seed(existing.Path);
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DesktopSessionHost host = new(existing.Path, Array.Empty<IImageBoard>(), (_, _) => new ObservedStore(),
            afterDownloadsWarmstartReadForTests: () => { read.TrySetResult(); release.Task.GetAwaiter().GetResult(); });
        Task startup = host.StartAsync();
        await read.Task.WaitAsync(Deadline);
        Assert.True(host.StartupDownloadsWarmstartPending);

        using TempDirectory fresh = new();
        MinimalConfig(fresh.Path);
        await using DesktopSessionHost newProfile = new(fresh.Path, Array.Empty<IImageBoard>(), (_, _) => new ObservedStore());
        await newProfile.StartAsync().WaitAsync(Deadline);
        Assert.False(newProfile.StartupDownloadsWarmstartPending);

        release.TrySetResult();
        await startup.WaitAsync(Deadline);
        await WaitUntilAsync(() => host.StartupDownloadsWarmstart != null, Deadline);
        Assert.True(host.StartupDownloadsWarmstartPending);
        host.RecordDownloadsWarmstartBound(host.StartupDownloadsWarmstart!.Threads.Length
            + host.StartupDownloadsWarmstart.Boards.Length);
        await WaitUntilAsync(() => !host.StartupDownloadsWarmstartPending, Deadline);
    }

    private static Config MinimalConfig(string profile)
    {
        Directory.CreateDirectory(profile);
        Config config = new()
        {
            DownloadPath = Path.Combine(profile, "Downloads"), SaveUrlsOnExit = true, DownloadsPaused = true,
            CloseToTray = false, MinimizeToTray = false, MonitorClipboardUrls = false, AutomaticUpdateChecks = false,
            FirstRunSetupPending = false, FirstRunSetupVersion = 1, Language = "en"
        };
        config.SaveConfig(profile);
        return config;
    }

    private static void Seed(string profile)
    {
        Config config = MinimalConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, ProfileManifest.Inspect(lease), []);
        manifest.Write(profile);
        lease.Admission.CompleteStartup();
        WarmstartStore store = new(lease, manifest.ProfileId, manifest.Generation, config);
        store.Writer.Offer(DownloadsWarmstartSection.Name, DownloadsWarmstartSection.Schema, "fixture", Payload);
        store.Writer.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (!store.TryRead(DownloadsWarmstartSection.Name, DownloadsWarmstartSection.Schema, CancellationToken.None).IsHit)
            throw new InvalidOperationException("The fixture warmstart was not committed.");
    }

    private static ReadOnlyMemory<byte> Payload()
    {
        ThreadSnapshot threadSnapshot = new(new ResourceId("4chan", "g", "900000"), "https://boards.4chan.org/g/thread/900000",
            "Cached", "", ThreadActivity.Pending, ThreadSourceState.Active, null, 12, 4,
            new Dictionary<string, FailureInfo>(), null, default);
        DesktopThreadEntry thread = new(1, threadSnapshot, "4chan", "Technology") { WorkGeneration = 3 };
        BoardSnapshot boardSnapshot = new(new ResourceId("4chan", "b"), "https://boards.4chan.org/b/", "Cached board", "", null, null);
        DesktopBoardEntry board = new(1000, boardSnapshot, "4chan", "b") { WorkGeneration = 3 };
        DesktopSessionProjection projection = new(1, 1,
            new(new[] { thread }, new[] { board }, [], DesktopSessionState.Ready, null), false, false, 0, null);
        ReadOnlyMemory<byte> payload = DownloadsWarmstartSection.Capture(projection, DownloadsWarmstartView.Default,
            256 * 1024, DateTimeOffset.UtcNow);
        if (DownloadsWarmstartSection.Decode(payload, default) is null)
            throw new InvalidOperationException("The fixture payload does not decode.");
        return payload;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan deadline)
    {
        long started = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - started > deadline.TotalMilliseconds)
                throw new TimeoutException("Condition was not reached before the deadline.");
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
    }

    private sealed class ObservedStore : ISessionStore
    {
        public Task<SessionLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SessionLoadResult(new SessionSnapshot(), null, false));

        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CollectingLogger : ILogger
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = new();

        internal string[] Messages { get { lock (_gate) return _messages.ToArray(); } }

        public void Write(LogEvent logEvent)
        {
            if (logEvent.Level < LogEventLevel.Information) return;
            string message = logEvent.RenderMessage();
            lock (_gate) _messages.Add(message);
        }
    }
}
