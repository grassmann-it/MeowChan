using MeowChan.Desktop.Feedback;
using System.Diagnostics;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.PluginHost.Runtime;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed partial class BooruPluginRuntimeCompositionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFirstRestartOfEachRegistrationShowsANotice(bool evictBeforeDispatch) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        Configure(profile.Path);
        StageDanbooru(profile.Path);
        await using DesktopSessionHost host = Create(profile.Path, stub);
        await using MainWindow window = new(host) { Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        await window.StartupTimingRestoreTask.WaitAsync(token);
        Assert.True(window.ReadStartupTimingGates().RestoreCompleted, host.StartupError);

        host.Config.SourceToastLevel = ToastLevel.IncludeSuccesses;
        PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
        PluginWorkerClient first = Assert.IsType<PluginWorkerClient>(await plugins.GetWorkerAsync(PluginId, token));
        string message = Texts.T("plugins.worker.restartedNotice", first.Description.Name);
        await RestartWorkerAsync(first);
        FeedbackToastContent firstNotice = await WaitForNoticeAsync();
        firstNotice.DismissButton.Command!.Execute(null);
        await BooruTestSupport.WaitAsync(() => !Notices().Any(), "the first restart notice to close");

        // Keep the dispatcher from sampling the disabled plugin or the second registration at count zero.
        PluginWorkerClient second = WhileDispatcherIsHeld(async () =>
        {
            var before = await plugins.ProfileStore.ReadAsync(token);
            var disabled = await plugins.SetPluginEnabledAsync(PluginId, false, before.Revision, token);
            await plugins.SetPluginEnabledAsync(PluginId, true, disabled.Revision, token);
            var worker = Assert.IsType<PluginWorkerClient>(await plugins.GetWorkerAsync(PluginId, token));
            Assert.NotSame(first, worker);
            Assert.Equal(0L, worker.Snapshot.RecoveryCount);
            await RestartWorkerAsync(worker);
            if (evictBeforeDispatch)
            {
                while (!await worker.EvictIfIdleAsync(TimeSpan.Zero)) await Task.Delay(10, token);
                Assert.Null(worker.Snapshot.ProcessId);
                Assert.Equal("idle", worker.Snapshot.State);
            }
            return worker;
        });
        Assert.Equal(1L, second.Snapshot.RecoveryCount);
        FeedbackToastContent secondNotice = await WaitForNoticeAsync();
        Assert.NotSame(firstNotice, secondNotice);
        Assert.Empty(stub.Requests);

        IEnumerable<FeedbackToastContent> Notices() => window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .Where(toast => toast.Message == message);

        async Task<FeedbackToastContent> WaitForNoticeAsync()
        {
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return Notices().Any();
            }, "the plugin restart toast", milliseconds: 12000);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            return Assert.Single(Notices());
        }

        static async Task RestartWorkerAsync(PluginWorkerClient worker)
        {
            using Process process = Process.GetProcessById(Assert.IsType<int>(worker.Snapshot.ProcessId));
            process.Kill();
            await BooruTestSupport.WaitAsync(() => worker.Snapshot is { State: "ready", RecoveryCount: 1 },
                "the worker's first automatic restart", milliseconds: 12000);
        }
    }, timeout: Deadline);

    // Both lifecycle changes and worker recovery run while the dispatcher is unable to show queued toasts.
    private static T WhileDispatcherIsHeld<T>(Func<Task<T>> work) =>
        Task.Run(work).WaitAsync(BooruComponentDispatcher.Cancellation).GetAwaiter().GetResult();
}
