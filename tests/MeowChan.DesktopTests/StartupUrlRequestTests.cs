using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class StartupUrlRequestTests
{
    private static readonly UrlCommand[] Commands = [new(UrlAction.Add, "https://example.org/board/")];

    [Fact]
    public async Task KeepsRequestUntilSetupCompletesAndDispatchesOnce()
    {
        var setup = new TaskCompletionSource<UrlResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reports = new List<UrlResult[]>();
        var request = new StartupUrlRequest(Commands, reports.Add);
        int dispatched = 0;
        Task<UrlResult[]> Submit(UrlCommand[] commands)
        {
            Assert.Equal(Commands, commands);
            dispatched++;
            return Task.FromResult(new[] { UrlResult.Added });
        }

        Task pending = request.RunAsync(setup.Task, Submit);
        Assert.Empty(reports);
        Assert.Equal(0, dispatched);
        await request.RunAsync(Task.FromResult<UrlResult?>(null), Submit);
        Assert.Equal(0, dispatched);
        setup.SetResult(null);
        await pending;
        request.Fail(UrlResult.Canceled);
        Assert.Equal(1, dispatched);
        Assert.Equal([UrlResult.Added], Assert.Single(reports));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeferredSetupOrShutdownReportsAReasonWithoutDispatch(bool shutdown)
    {
        var setup = new TaskCompletionSource<UrlResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reports = new List<UrlResult[]>();
        var request = new StartupUrlRequest(Commands, reports.Add);
        Task pending = request.RunAsync(setup.Task, _ => throw new InvalidOperationException("The request must not be dispatched."));
        if (shutdown) request.Fail(UrlResult.Canceled);
        setup.SetResult(UrlResult.SetupRequired);
        await pending;
        Assert.Equal([shutdown ? UrlResult.Canceled : UrlResult.SetupRequired], Assert.Single(reports));
    }

    [Fact]
    public void DisabledProfileRejectsThePendingSchemeRequest()
    {
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, main) =>
        {
            var report = new TaskCompletionSource<UrlResult[]>();
            var request = new StartupUrlRequest([new(UrlAction.Open, "https://example.invalid/", FromScheme: true)],
                result => report.SetResult(result));
            await main.RunStartupUrlsAsync(request);
            Assert.Equal([UrlResult.BrowserLinksDisabled], await report.Task);
            Assert.Empty(main.OwnedWindows.Where(window => window.IsVisible));
        }, config => config.AcceptBrowserLinks = false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartupWindowKeepsTheRequestUntilTheRealSetupDialogCloses(bool complete)
    {
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, main) =>
        {
            Directory.CreateDirectory(host.Config.DownloadPath);
            FirstRunSetupWindow? setup = null;
            await BooruTestSupport.WaitAsync(() =>
                (setup = main.OwnedWindows.OfType<FirstRunSetupWindow>().FirstOrDefault(window => window.IsVisible)) != null,
                "the first-run setup window");
            var report = new TaskCompletionSource<UrlResult[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = new StartupUrlRequest([new(UrlAction.Open, "https://example.invalid/")],
                result => report.SetResult(result));
            Task running = main.RunStartupUrlsAsync(request);
            Assert.False(report.Task.IsCompleted);

            string button = complete ? "SetupAcceptButton" : "SetupLaterButton";
            setup!.FindControl<Button>(button)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await running.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal([complete ? UrlResult.Preview : UrlResult.SetupRequired], await report.Task);
            Assert.Equal(complete ? 1 : 0, host.Config.FirstRunSetupVersion);
            Assert.Empty(host.Projection.View.Threads);
        }, config =>
        {
            config.FirstRunSetupVersion = 0;
            config.FirstRunSetupPending = true;
        });
    }
}
