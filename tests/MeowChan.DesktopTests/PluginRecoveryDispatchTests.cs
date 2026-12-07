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
    [Fact]
    public void ARecoveryTransitionCapturedBeforeDispatchSurvivesWorkerEviction() => BooruComponentDispatcher.Run(async () =>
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
        PluginWorkerClient worker = Assert.IsType<PluginWorkerClient>(await plugins.GetWorkerAsync(PluginId, token));
        string message = Texts.T("plugins.worker.restartedNotice", worker.Description.Name);

        // The worker transition and eviction happen on the pool while this thread owns the dispatcher. The queued
        // notice therefore sees neither the original ready state nor a live process when it finally runs.
        WhileRecoveryDispatcherIsHeld(async () =>
        {
            using Process process = Process.GetProcessById(Assert.IsType<int>(worker.Snapshot.ProcessId));
            process.Kill();
            await BooruTestSupport.WaitAsync(() => worker.Snapshot is { State: "ready", RecoveryCount: 1 },
                "the worker's first automatic restart", milliseconds: 12000);
            while (!await worker.EvictIfIdleAsync(TimeSpan.Zero)) await Task.Delay(10, token);
            Assert.Null(worker.Snapshot.ProcessId);
            Assert.Equal("idle", worker.Snapshot.State);
        });

        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return Notices().Any();
        }, "the recovery notice after the worker was evicted", milliseconds: 12000);
        Assert.Equal(message, Assert.Single(Notices()).Message);
        Assert.Empty(stub.Requests);

        IEnumerable<FeedbackToastContent> Notices() => window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .Where(toast => toast.Message == message);
    }, timeout: Deadline);

    private static void WhileRecoveryDispatcherIsHeld(Func<Task> work) =>
        Task.Run(work).WaitAsync(BooruComponentDispatcher.Cancellation).GetAwaiter().GetResult();
}
