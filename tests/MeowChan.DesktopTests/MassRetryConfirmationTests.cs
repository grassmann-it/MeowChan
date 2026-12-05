using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MassRetryConfirmationTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void DownloadsPlanSummarizesScopeUntouchedFilesUnconfirmedStorageAndPause(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            ThreadWorkSnapshot[] works =
            [
                Work(1, WorkIntent.Watching,
                    Media(1, "s1", MediaWorkStatus.Succeeded),
                    Media(1, "f1", MediaWorkStatus.NeedsIntervention),
                    Media(1, "q1", MediaWorkStatus.Waiting) with { ManualAttempt = true },
                    Media(1, "x1", MediaWorkStatus.Excluded)),
                Work(2, WorkIntent.Watching,
                    Media(2, "u1", MediaWorkStatus.Succeeded) with { TargetVolume = null },
                    Media(2, "u2", MediaWorkStatus.Succeeded) with { TargetVolume = null }),
                Work(3, WorkIntent.Watching, Media(3, "f3", MediaWorkStatus.Expired)),
                Work(4, WorkIntent.Watching, Media(4, "f4", MediaWorkStatus.Waiting)),
                Work(5, WorkIntent.Watching, Media(5, "f5", MediaWorkStatus.NeedsIntervention)),
                Work(6, WorkIntent.Suppressed, Media(6, "f6", MediaWorkStatus.NeedsIntervention)),
            ];

            MassRetryPlan below = MassRetryPlan.ForDownloads(works[..4], isPaused: false, confirmThreshold: 5);
            Assert.False(below.RequiresConfirmation);
            Assert.Equal(4, below.TargetCount);

            MassRetryPlan plan = MassRetryPlan.ForDownloads(works, isPaused: true, confirmThreshold: 5);
            Assert.True(plan.RequiresConfirmation);
            Assert.Equal(5, plan.TargetCount);
            Assert.Equal(6, plan.MediaToRetry);
            Assert.Equal(2, plan.UnconfirmedFiles);
            Assert.Equal(1, plan.UnconfirmedThreads);
            Assert.Equal(1, plan.AlreadySaved);
            Assert.Equal(1, plan.AlreadyQueued);
            Assert.Equal(1, plan.Excluded);
            Assert.Equal(10, plan.TotalMedia);

            string message = plan.Message();
            Assert.Contains(Texts.T("work.massRetry.downloadsScope", 5, 6), message);
            Assert.Contains(Texts.T("work.massRetry.downloadsUntouched", 1, 10, 1, 1), message);
            Assert.Contains(Texts.T("work.massRetry.downloadsUnconfirmed", 1, 2), message);
            Assert.Contains(Texts.T("work.massRetry.downloadsPaused"), message);
            Assert.DoesNotContain("{", message);
            Assert.Equal(Texts.T("work.massRetry.confirm", 5), plan.ConfirmLabel());
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void DiagnosticsPlanSummarizesFrozenTargetsActionsAndThresholdClamping(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            DiagnosticRetryTarget[] scope =
            [
                new(new DiagnosticTarget(DiagnosticTargetKind.Thread, 1), Check: true, Media: true),
                new(new DiagnosticTarget(DiagnosticTargetKind.Thread, 2), Check: false, Media: true),
                new(new DiagnosticTarget(DiagnosticTargetKind.Board, 3), Check: true, Media: false),
            ];

            MassRetryPlan clampedLow = MassRetryPlan.ForDiagnostics(scope, isPaused: true, confirmThreshold: 0);
            Assert.Equal(Config.BulkRetryConfirmTargetsMinimum, clampedLow.EffectiveThreshold);
            Assert.True(clampedLow.RequiresConfirmation);
            Assert.Equal((3, 2, 1, 2, 2),
                (clampedLow.TargetCount, clampedLow.ThreadTargets, clampedLow.BoardTargets, clampedLow.CheckTargets, clampedLow.MediaTargets));

            string message = clampedLow.Message();
            Assert.Contains(Texts.T("work.massRetry.diagnosticsScope", 3, 2, 1, 2, 2), message);
            Assert.Contains(Texts.T("work.massRetry.diagnosticsUntouched"), message);
            Assert.Contains(Texts.T("work.massRetry.diagnosticsPaused"), message);
            Assert.DoesNotContain("{", message);

            MassRetryPlan belowDefault = MassRetryPlan.ForDiagnostics(scope, isPaused: false, confirmThreshold: 5);
            Assert.False(belowDefault.RequiresConfirmation);
            Assert.DoesNotContain(Texts.T("work.massRetry.diagnosticsPaused"), belowDefault.Message());
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void DownloadsMassRetryAsksAboveThresholdCancelsCleanlyAndExecutesOnConfirm() => Run(async fixture =>
    {
        DesktopThreadEntry Row(long id) =>
            Thread(id, directory: Path.Combine(fixture.Window.SessionHost.Config.DownloadPath, "thread-" + id),
                status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume");

        long[] ids = [1, 2, 3, 4, 5];
        fixture.ShowThreads(ids.Select(Row).ToArray(), ids);

        MethodInfo checkSelection = typeof(MainWindow).GetMethod("CheckDownloadSelectionAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Task RunDownloadsRetryAsync() => (Task)checkSelection.Invoke(fixture.Window, [false, true])!;

        List<MassRetryPlan> prompts = [];
        bool answer = false;
        fixture.Window.ConfirmMassRetryForTests = plan => { prompts.Add(plan); return Task.FromResult(answer); };

        // Below default threshold (4 < 5): executes directly without prompting.
        fixture.Select(1, 2, 3, 4);
        using (PerformanceDiagnostics.DiagnosticRun belowTrace = PerformanceDiagnostics.BeginRun("mass-retry", "fixture", "below"))
        {
            await RunDownloadsRetryAsync();
            Assert.Empty(prompts);
            string?[] admitted = belowTrace.Snapshot().Events
                .Where(entry => entry.Phase == "host.command.admission" && entry.Outcome == "accepted")
                .Select(entry => entry.Watch).ToArray();
            Assert.Equal(["1", "2", "3", "4"], admitted);
        }

        // At threshold (5 >= 5) and declined: prompts once and admits nothing.
        fixture.Select(1, 2, 3, 4, 5);
        answer = false;
        using (PerformanceDiagnostics.DiagnosticRun cancelTrace = PerformanceDiagnostics.BeginRun("mass-retry", "fixture", "cancel"))
        {
            await RunDownloadsRetryAsync();
            MassRetryPlan prompt = Assert.Single(prompts);
            Assert.Equal(MassRetryKind.Downloads, prompt.Kind);
            Assert.Equal(5, prompt.TargetCount);
            Assert.Equal(5, prompt.MediaToRetry);
            Assert.DoesNotContain(cancelTrace.Snapshot().Events,
                entry => entry.Phase == "host.command.admission" && entry.Outcome == "accepted");
        }

        // At threshold (5 >= 5) and confirmed: prompts once more and admits all five watches.
        answer = true;
        using (PerformanceDiagnostics.DiagnosticRun confirmTrace = PerformanceDiagnostics.BeginRun("mass-retry", "fixture", "confirm"))
        {
            await RunDownloadsRetryAsync();
            Assert.Equal(2, prompts.Count);
            string?[] admitted = confirmTrace.Snapshot().Events
                .Where(entry => entry.Phase == "host.command.admission" && entry.Outcome == "accepted")
                .Select(entry => entry.Watch).ToArray();
            Assert.Equal(["1", "2", "3", "4", "5"], admitted);
        }
    });

    [Fact]
    public void DiagnosticsBulkRetryGuardsThresholdBlocksReentrancyCancelsPolitelyAndRunsOnConfirm() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();

        string previous = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        List<long> checks = [];
        List<long> media = [];
        List<MassRetryPlan> prompts = [];
        Func<MassRetryPlan, Task<bool>> confirm = plan => { prompts.Add(plan); return Task.FromResult(true); };

        using DiagnosticsPage page = new DiagnosticsPage(
            _ => false,
            _ => Task.CompletedTask,
            target => { checks.Add(target.WatchId); return Task.FromResult(CheckRequestStatus.Scheduled); },
            _ => true)
        {
            CanRetryMedia = _ => true,
            RetryMediaAsync = target => { media.Add(target.WatchId); return Task.FromResult(1); },
            BulkRetryConfirmThreshold = () => 5,
            IsSessionPaused = () => false,
            ConfirmBulkRetryAsync = plan => confirm(plan)
        };
        try
        {
            DesktopSessionView emptyView = new([], [], [], DesktopSessionState.Ready, null);
            Button retryFiltered = page.FindControl<Button>("RetryDiagnosticFilteredButton")!;
            TextBlock feedback = page.FindControl<TextBlock>("DiagnosticsActionError")!;

            // Below threshold (2 < 5): executes directly without confirmation.
            page.Refresh(emptyView, available: true, Snapshot(
                Problem("c1", 1, DiagnosticKind.Check),
                Problem("m2", 2, DiagnosticKind.Media)));
            retryFiltered.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => checks.Count == 1 && media.Count == 1, "below-threshold batch ran");
            Assert.Empty(prompts);

            // At threshold (5 >= 5): pending confirmation disables button and blocks re-entry; cancel runs nothing.
            checks.Clear();
            media.Clear();
            page.Refresh(emptyView, available: true, Snapshot(
                Problem("c1", 1, DiagnosticKind.Check),
                Problem("c2", 2, DiagnosticKind.Check),
                Problem("c3", 3, DiagnosticKind.Check),
                Problem("m4", 4, DiagnosticKind.Media),
                Problem("m5", 5, DiagnosticKind.Media)));

            TaskCompletionSource<bool> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            confirm = plan => { prompts.Add(plan); return pending.Task; };
            retryFiltered.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => prompts.Count == 1, "confirmation prompt opened");
            Assert.False(retryFiltered.IsEnabled);

            // Attempting a second activation while the prompt is open cannot open a second prompt.
            retryFiltered.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(prompts);
            Assert.Equal(5, prompts[0].TargetCount);
            Assert.Equal(3, prompts[0].CheckTargets);
            Assert.Equal(2, prompts[0].MediaTargets);

            pending.SetResult(false);
            BooruComponentDispatcher.WaitUntil(() => retryFiltered.IsEnabled, "canceled batch released busy flag");
            Assert.Empty(checks);
            Assert.Empty(media);
            Assert.Equal(Texts.T("work.massRetry.canceled"), feedback.Text);
            Assert.Contains("workspace-meta", feedback.Classes);
            Assert.DoesNotContain("workspace-error", feedback.Classes);

            // Confirming runs all 5 frozen targets.
            confirm = plan => { prompts.Add(plan); return Task.FromResult(true); };
            retryFiltered.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => checks.Count == 3 && media.Count == 2 && retryFiltered.IsEnabled,
                "confirmed batch executed all targets");
            Assert.Equal(2, prompts.Count);
            Assert.Equal([1L, 2L, 3L], checks);
            Assert.Equal([4L, 5L], media);
        }
        finally
        {
            page.EndLifetime();
            Texts.SetLanguage(previous);
        }
    });

    private static ThreadWorkSnapshot Work(long id, WorkIntent intent, params MediaWork[] media) => new(
        "https://fixture.test/b/thread/" + id, intent, ThreadSourceStateValue.Active, null, false, media);

    private static MediaWork Media(long threadId, string id, MediaWorkStatus status) => new()
    {
        ResourceUrl = "https://fixture.test/b/thread/" + threadId, Generation = 1, MediaIdentifier = id,
        DestinationPath = "/fixture/" + threadId + "/" + id + ".jpg",
        DownloadUrl = "https://fixture.test/" + threadId + "/" + id + ".jpg",
        OriginalFileName = id + ".jpg", Status = status, HttpStatus = 404, Attempts = 2, TargetVolume = "fixture:known"
    };

    private static DiagnosticEntry Problem(string key, long watchId, DiagnosticKind kind) => new(
        key, "Media", "Thread " + watchId, "Failed", key,
        new DiagnosticTarget(DiagnosticTargetKind.Thread, watchId))
    {
        Kind = kind,
        ResourceId = new ResourceId("fixture", "b", watchId.ToString())
    };

    private static DiagnosticsSnapshot Snapshot(params DiagnosticEntry[] entries) =>
        new(0, 0, entries.Length, 0, entries);
}
