using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveOnceIntakeTests
{
    private const string Url = "https://boards.4chan.org/g/thread/123";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void NormalAddReportsTheExistingOneTimeRequestAndRetainsTheAddress() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            WorkspaceMode = "Advanced", Language = "en", SaveUrlsOnExit = false
        }.SaveConfig(profile.Path);
        using var transport = new HeldThreadTransport();
        using HttpClient client = new(transport, disposeHandler: false);
        await using DesktopSessionHost host = new(profile.Path, [new FourChanImageBoard(client)],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(host) { Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(Timeout);
        try
        {
            Assert.Equal(AdmissionStatus.Added, (await host.ArchiveThreadOnceAsync(Url)).Status);
            await transport.Started.Task.WaitAsync(Timeout);
            TextBox input = window.FindControl<TextBox>("UrlInput")!;
            input.Text = Url;
            window.FindControl<Button>("AddUrlButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Button status = window.FindControl<Button>("AdmissionStatusButton")!;
            using CancellationTokenSource deadline = new(Timeout);
            while (!status.IsVisible || AutomationProperties.GetLiveSetting(status) != AutomationLiveSetting.Assertive)
                await Task.Delay(10, deadline.Token);
            status.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var flyout = window.AdmissionFlyoutForTests;
            Assert.True(flyout.IsOpen);
            TextBox report = Assert.Single(((Control)flyout.Content!).GetVisualDescendants().OfType<TextBox>(),
                box => AutomationProperties.GetAutomationId(box) == "admission.results");
            Assert.Contains(Texts.T("admission.archiveOncePending"), report.Text);
            Assert.Equal(Url, input.Text);
            // Journal projection runs in the background after the admission operation has completed.
            while (host.GetThreadWorkSnapshots().Count == 0)
                await Task.Delay(10, deadline.Token);
            var archived = Assert.Single(host.GetThreadWorkSnapshots());
            Assert.Equal(Url, archived.Url);
            Assert.True(archived.ArchiveOnce);
        }
        finally { transport.Release.TrySetResult(); }
    });

    private sealed class HeldThreadTransport : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/boards.json")
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"boards":[{"board":"g","title":"Technology"}]}""") };
            Assert.Equal("/g/thread/123.json", request.RequestUri.AbsolutePath);
            Started.TrySetResult();
            await Release.Task.WaitAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"posts":[{"no":123}]}""") };
        }
    }
}
