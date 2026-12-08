using System.Net.Http;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class EarlyPauseTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private const string ThreadUrl = "https://boards.4chan.org/g/thread/12345";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task BeforeAndAfterReplaceHoldProducerActivationAndOnlyConfirmSavedPause(bool holdAfterReplace, bool failWrite)
    {
        using TempDirectory profile = new();
        string media = Path.Combine(profile.Path, "media");
        new Config { DownloadPath = media, AutomaticUpdateChecks = false }.SaveConfig(profile.Path);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            await new SessionStore(profile.Path, lease).SaveAsync(new SessionSnapshot
            {
                ThreadUrls = [ThreadUrl],
                DownloadDirectories = new() { [ThreadUrl] = media }
            });

        TaskCompletionSource restoreReached = NewSignal(), releaseRestore = NewSignal();
        TaskCompletionSource replaceReached = NewSignal(), releaseReplace = NewSignal();
        using NetworkProbe probe = new();
        using HttpClient client = new(probe, disposeHandler: false);
        CountingProvider provider = new(client);
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile.Path, [provider]));
        host.AfterCatalogReadableForTests = async token =>
        {
            restoreReached.TrySetResult();
            await releaseRestore.Task.WaitAsync(token);
        };
        void HoldReplace(ProfileAdmissionToken admission)
        {
            if (admission.Kind != ProfileAdmissionKind.Startup)
                throw new InvalidOperationException("The startup pause lost the startup writer.");
            replaceReached.TrySetResult();
            releaseReplace.Task.WaitAsync(Deadline).GetAwaiter().GetResult();
            if (failWrite) throw new IOException("Synthetic replacement failure.");
        }
        if (holdAfterReplace) host.AfterEarlyPauseReplaceForTests = HoldReplace;
        else host.BeforeEarlyPauseReplaceForTests = HoldReplace;

        Task startup = host.StartAsync();
        try
        {
            await restoreReached.Task.WaitAsync(Deadline);
            Assert.False(host.Projection.IsPaused);
            Assert.True(host.CanPauseBeforeReady);
            Task pause = host.PauseBeforeReadyAsync();
            Assert.Same(pause, host.PauseBeforeReadyAsync());
            await replaceReached.Task.WaitAsync(Deadline);
            Assert.Equal(EarlyDownloadPause.Requested, host.EarlyPause);
            Assert.False(host.Projection.IsPaused);
            Assert.Equal(holdAfterReplace, Config.LoadConfig(profile.Path).DownloadsPaused);
            releaseRestore.TrySetResult();
            Assert.Equal(DesktopSessionState.Starting, host.State);
            Assert.Equal(0, provider.Checks);
            Assert.Equal(0, probe.Requests);
            releaseReplace.TrySetResult();
            await pause.WaitAsync(Deadline);
            await startup.WaitAsync(Deadline);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.Equal(failWrite ? EarlyDownloadPause.SessionOnly : EarlyDownloadPause.Confirmed, host.EarlyPause);
            Assert.Equal(!failWrite, Config.LoadConfig(profile.Path).DownloadsPaused);
            Assert.True(host.Projection.IsPaused);
            Assert.Single(host.Projection.View.Threads);
        }
        finally
        {
            releaseReplace.TrySetResult();
            releaseRestore.TrySetResult();
        }
        await host.DisposeAsync().AsTask().WaitAsync(Deadline);
        Assert.Equal(0, provider.Checks);
        Assert.Equal(0, probe.Requests);

        if (!failWrite)
        {
            await using DesktopSessionHost reopened = OwnedUiDispatcher.CreateHost(() => new(profile.Path, [provider]));
            Assert.True(reopened.Projection.IsPaused);
            Assert.False(reopened.CanPauseBeforeReady);
            await reopened.StartAsync().WaitAsync(Deadline);
            Assert.Equal(DesktopSessionState.Ready, reopened.State);
            Assert.True(reopened.Projection.IsPaused);
            await reopened.DisposeAsync().AsTask().WaitAsync(Deadline);
            Assert.Equal(0, provider.Checks);
            Assert.Equal(0, probe.Requests);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class CountingProvider(HttpClient transport) : FourChanImageBoard(transport)
    {
        private int _checks;
        internal int Checks => Volatile.Read(ref _checks);

        public override IThread GetThread(Uri uri) => new CountingThread(GetBoard(new Uri(BaseUri, uri.Segments[1])), uri, this);

        private sealed class CountingThread(IBoard board, Uri uri, CountingProvider owner) : FourChanThread(board, uri)
        {
            public override Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref owner._checks);
                return Task.CompletedTask;
            }
        }
    }

    private sealed class NetworkProbe : HttpMessageHandler
    {
        private int _requests;
        internal int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            throw new InvalidOperationException("The paused fixture attempted HTTP.");
        }
    }
}
