using System.Diagnostics;
using Avalonia.Threading;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

/// <summary>PF-01: the UI reads a complete published projection and never waits for the engine.</summary>
[Collection("Avalonia global state")]
public sealed class DesktopSessionProjectionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // Host construction and settings saves publish into the process-wide shortcut registry.
    // Keep the test on a fresh dispatcher until the host is disposed and posted refreshes have drained.
    private static void OnDispatcher(Func<Task> test) =>
        BooruComponentDispatcher.Run(() => BooruComponentDispatcher.Wait(test()));

    private sealed class Store : ISessionStore
    {
        public Task<SessionLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new SessionLoadResult(new SessionSnapshot(), null, false));
        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public void HiddenProjectionPublishesOnlyNewDownloadCompletionsFromTheWorker() => OnDispatcher(async () =>
    {
        using TempDirectory directory = new();
        new Config().SaveConfig(directory.Path);
        using HttpClient client = new(new NoNetwork());
        DownloadSource source = new(client);
        await using DesktopSessionHost host = new(directory.Path, [source], (_, _) => new Store());
        var delivered = new System.Collections.Concurrent.ConcurrentQueue<(DownloadCompletionTracker Tracker,
            CompletedThreadDownload Completion, bool OnUiThread)>();
        host.ThreadDownloadsCompleted += (tracker, completions) =>
        {
            foreach (CompletedThreadDownload completion in completions)
                delivered.Enqueue((tracker, completion, Dispatcher.UIThread.CheckAccess()));
        };

        await host.StartAsync().WaitAsync(Timeout);
        DesktopAdmissionResult admission = await host.AddAsync(source.Thread.Url).WaitAsync(Timeout);
        long watchId = admission.WatchId ?? throw new InvalidOperationException("The fixture watch was not admitted.");
        host.SetProjectionWindowVisible(false);
        source.Thread.MarkMediaAsDownloaded("before-enable");
        await host.CaptureProjectionAsync().WaitAsync(Timeout);
        host.SetDownloadCompletionTracking(true);
        await host.CaptureProjectionAsync().WaitAsync(Timeout);
        Assert.Empty(delivered);

        source.Thread.MarkMediaAsDownloaded("while-enabled");
        await host.CaptureProjectionAsync().WaitAsync(Timeout);
        var first = Assert.Single(delivered);
        Assert.False(first.OnUiThread);
        Assert.Equal((watchId, 2), (first.Completion.WatchId, first.Completion.CompletedMedia));

        host.SetDownloadCompletionTracking(false);
        Assert.False(host.IsCurrentDownloadCompletionTracking(first.Tracker));
        source.Thread.MarkMediaAsDownloaded("while-disabled");
        await host.CaptureProjectionAsync().WaitAsync(Timeout);
        host.SetDownloadCompletionTracking(true);
        await host.CaptureProjectionAsync().WaitAsync(Timeout);
        Assert.Single(delivered);

        source.Thread.MarkMediaAsDownloaded("after-reenable");
        await host.CaptureProjectionAsync().WaitAsync(Timeout);
        var second = Assert.Single(delivered.Where(item => item.Completion.CompletedMedia == 4));
        Assert.Equal(2, delivered.Count);
        Assert.True(host.IsCurrentDownloadCompletionTracking(second.Tracker));
    });

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The projection fixture does not send HTTP requests.");
    }

    private sealed class DownloadSource(HttpClient client) : FourChanImageBoard(client)
    {
        private FixtureThread? _thread;
        internal FourChanThread Thread => _thread ??= new FixtureThread(GetBoard(new Uri("https://boards.4chan.org/g/")),
            new Uri("https://boards.4chan.org/g/thread/123"));

        public override IThread GetThread(Uri threadUri) => Thread;

        private sealed class FixtureThread(IBoard board, Uri uri) : FourChanThread(board, uri)
        {
            public override Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default) =>
                Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    [Fact]
    public void StartingProjectionNeedsNoCaptureAndStartPublishesReadyBeforeCompletion() => OnDispatcher(async () =>
    {
        using TempDirectory directory = new();
        new Config().SaveConfig(directory.Path);
        DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), (_, _) => new Store());
        try
        {
            DesktopSessionProjection initial = host.Projection;
            Assert.Equal(DesktopSessionState.Starting, initial.View.State);
            Assert.Equal(0, initial.Version);
            Assert.False(initial.IsStale);
            await host.StartAsync().WaitAsync(Timeout);
            DesktopSessionProjection ready = host.Projection;
            Assert.Equal(DesktopSessionState.Ready, ready.View.State);
            Assert.Equal(initial.Epoch, ready.Epoch);
            Assert.True(ready.Version > initial.Version);
        }
        finally { await host.DisposeAsync().AsTask().WaitAsync(Timeout); }
    });

    [Fact]
    public void EachHostHasItsOwnEpochAndVersionsOnlyIncrease() => OnDispatcher(async () =>
    {
        using TempDirectory first = new();
        using TempDirectory second = new();
        new Config().SaveConfig(first.Path);
        new Config().SaveConfig(second.Path);
        DesktopSessionHost one = new(first.Path, Array.Empty<IImageBoard>(), (_, _) => new Store());
        DesktopSessionHost two = new(second.Path, Array.Empty<IImageBoard>(), (_, _) => new Store());
        try
        {
            await one.StartAsync().WaitAsync(Timeout);
            await two.StartAsync().WaitAsync(Timeout);
            Assert.NotEqual(one.Projection.Epoch, two.Projection.Epoch);
            long before = one.Projection.Version;
            DesktopSessionProjection later = await one.CaptureProjectionAsync().WaitAsync(Timeout);
            Assert.True(later.Version > before);
        }
        finally
        {
            await one.DisposeAsync().AsTask().WaitAsync(Timeout);
            await two.DisposeAsync().AsTask().WaitAsync(Timeout);
        }
    });

    [Fact]
    public void PauseCompletionHasAlreadyPublishedTheConfirmedState() => OnDispatcher(async () =>
    {
        using TempDirectory directory = new();
        new Config().SaveConfig(directory.Path);
        DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), (_, _) => new Store());
        try
        {
            await host.StartAsync().WaitAsync(Timeout);
            Assert.False(host.Projection.IsPaused);
            await host.SetPausedAsync(true).WaitAsync(Timeout);
            Assert.True(host.Projection.IsPaused);
            Assert.False(host.Projection.IsPauseTransitioning);
            await host.SetPausedAsync(false).WaitAsync(Timeout);
            Assert.False(host.Projection.IsPaused);
        }
        finally { await host.DisposeAsync().AsTask().WaitAsync(Timeout); }
    });

    [Fact]
    public void BurstOfInvalidationsIsCoalescedAndNotifiesObservers() => OnDispatcher(async () =>
    {
        using TempDirectory directory = new();
        new Config().SaveConfig(directory.Path);
        DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), (_, _) => new Store());
        try
        {
            await host.StartAsync().WaitAsync(Timeout);
            await host.CaptureProjectionAsync().WaitAsync(Timeout);
            DesktopProjectionStats before = host.ProjectionStats;
            int published = 0;
            host.ProjectionPublished += () => Interlocked.Increment(ref published);
            // Settings applications signal the session; many in a row must not queue one capture each.
            Config draft = host.Config.Clone();
            for (int index = 0; index < 20; index++) await host.ApplySettingsAsync(draft).WaitAsync(Timeout);
            Assert.True(SpinWait.SpinUntil(() => host.ProjectionStats.Captures > before.Captures, Timeout));
            Assert.True(Volatile.Read(ref published) >= 1);
            DesktopSessionProjection last = host.Projection;
            await Task.Delay(100);
            Assert.True(host.Projection.Version >= last.Version);
            Assert.False(host.Projection.IsStale);
        }
        finally { await host.DisposeAsync().AsTask().WaitAsync(Timeout); }
    });

    [Fact]
    public void HiddenBackgroundCapturesShareOneBatchAndAnImmediateCaptureWakesIt() => OnDispatcher(async () =>
    {
        using TempDirectory directory = new();
        new Config().SaveConfig(directory.Path);
        FakeTimeProvider clock = new();
        DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), (_, _) => new Store(), downloadClock: clock);
        try
        {
            await host.StartAsync().WaitAsync(Timeout);
            host.SetProjectionWindowVisible(false);
            await host.CaptureProjectionAsync().WaitAsync(Timeout);
            DesktopProjectionStats before = host.ProjectionStats;
            Task<DesktopSessionProjection> pending = host.QueueProjection(urgent: false);
            for (int index = 0; index < 1000; index++)
                Assert.Same(pending, host.QueueProjection(urgent: false));
            Assert.False(pending.IsCompleted);
            Assert.Equal(before.Captures, host.ProjectionStats.Captures);

            DesktopSessionProjection immediate = await host.CaptureProjectionAsync().WaitAsync(Timeout);
            Assert.Same(immediate, await pending.WaitAsync(Timeout));
            Assert.Equal(before.Captures + 1, host.ProjectionStats.Captures);
        }
        finally { await host.DisposeAsync().AsTask().WaitAsync(Timeout); }
    });

    [Fact]
    public void ReadingTheProjectionNeverWaitsForAHeldCapture() => OnDispatcher(async () =>
    {
        using TempDirectory directory = new();
        new Config().SaveConfig(directory.Path);
        DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), (_, _) => new Store());
        try
        {
            await host.StartAsync().WaitAsync(Timeout);
            // A concurrent synchronous capture holds the capture lock; the published read is lock-free.
            using ManualResetEventSlim gate = new();
            Task holder = Task.Factory.StartNew(() => host.HoldCaptureLockForTest(gate), TaskCreationOptions.LongRunning);
            try
            {
                SpinWait.SpinUntil(() => host.CaptureLockHeldForTest, Timeout);
                // The gate stays closed until after this read: a read that waited for the held capture could only finish once
                // the gate opens, so completing at all on a worker thread is the proof, with no timing sample involved.
                DesktopSessionProjection read = await Task.Run(() => host.Projection).WaitAsync(Timeout);
                Assert.Equal(DesktopSessionState.Ready, read.View.State);
                Assert.False(host.CanRequestCheck(new DiagnosticTarget(DiagnosticTargetKind.Thread, 12345)));
            }
            finally { gate.Set(); await holder.WaitAsync(Timeout); }
        }
        finally { await host.DisposeAsync().AsTask().WaitAsync(Timeout); }
    });
}
