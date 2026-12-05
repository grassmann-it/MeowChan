using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsInspectorStatusToneTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 11, 30, 0, TimeSpan.Zero);

    [Fact]
    public void StatusToneKeepsWaitingCalmAndReservesErrorForBlockingFailures()
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            using ThreadRow waiting = Row(Work(WorkIntent.Watching, Media("w1", MediaWorkStatus.Waiting) with
            {
                HttpStatus = null, Failure = null, DueAt = Now.AddMinutes(5)
            }));
            Assert.Equal(MainWindow.InspectorStatusTone.Accent, MainWindow.ResolveInspectorStatusTone(false, true, waiting));
            Assert.Equal(MainWindow.InspectorStatusTone.Neutral, MainWindow.ResolveInspectorStatusTone(true, true, waiting));

            using ThreadRow unconfirmed = Row(Work(WorkIntent.Watching, Media("u1", MediaWorkStatus.Succeeded) with { TargetVolume = null }));
            Assert.Equal(MainWindow.InspectorStatusTone.Warning, MainWindow.ResolveInspectorStatusTone(false, true, unconfirmed));

            using ThreadRow manual = Row(Work(WorkIntent.Watching, Media("m1", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 404 }));
            Assert.Equal(MainWindow.InspectorStatusTone.Warning, MainWindow.ResolveInspectorStatusTone(false, true, manual));

            using ThreadRow expiredCompleted = Row(Work(WorkIntent.Completed, Media("x1", MediaWorkStatus.Expired) with { HttpStatus = 404 }));
            Assert.Equal(MainWindow.InspectorStatusTone.Warning, MainWindow.ResolveInspectorStatusTone(false, true, expiredCompleted));

            using ThreadRow cleanCompleted = Row(Work(WorkIntent.Completed, Media("s1", MediaWorkStatus.Succeeded)));
            Assert.Equal(MainWindow.InspectorStatusTone.Success, MainWindow.ResolveInspectorStatusTone(false, false, cleanCompleted));

            using ThreadRow suppressed = Row(Work(WorkIntent.Suppressed, Media("p1", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 404 }));
            Assert.Equal(MainWindow.InspectorStatusTone.Neutral, MainWindow.ResolveInspectorStatusTone(false, false, suppressed));

            using ThreadRow checkFailed = Row(Work(WorkIntent.Watching, Media("w2", MediaWorkStatus.Waiting) with { HttpStatus = null, Failure = null }),
                lastCheckFailure: new FailureInfo(FailureKind.Network, "Connection reset"));
            Assert.Equal(MainWindow.InspectorStatusTone.Error, MainWindow.ResolveInspectorStatusTone(false, true, checkFailed));

            Assert.Equal(MainWindow.InspectorStatusTone.Error, MainWindow.ResolveInspectorStatusTone(false, true, null));
            Assert.Equal(MainWindow.InspectorStatusTone.Neutral, MainWindow.ResolveInspectorStatusTone(false, false, null));
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void InspectorDisplaysCalmToneAndGuidanceAcrossWaitingConfirmLocationCheckFailureAndCapturePending() => Run(fixture =>
    {
        DesktopThreadEntry waiting = WithWork(Thread(1, status: MediaWorkStatus.Waiting, targetVolume: "fixture:known"),
            work => work with { Media = [work.Media[0] with { HttpStatus = null, Failure = null, DueAt = DateTimeOffset.UtcNow.AddMinutes(5) }] });
        fixture.ShowThreads([waiting], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Border chip = fixture.Find<Border>("InspectorStatusChip");
        Border section = fixture.Find<Border>("InspectorErrorSection");
        TextBlock nextStep = fixture.Find<TextBlock>("InspectorNextStep");
        Button retry = fixture.Find<Button>("InspectorMediaRetryButton");

        Assert.Contains("workspace-status-accent", chip.Classes);
        Assert.DoesNotContain("workspace-status-error", chip.Classes);
        Assert.DoesNotContain("workspace-status-warning", chip.Classes);
        Assert.Contains("workspace-status-active", section.Classes);
        Assert.DoesNotContain("workspace-status-warning", section.Classes);
        Assert.True(nextStep.IsEffectivelyVisible);
        Assert.Contains(Texts.T("work.guidance.waitingAuto"), nextStep.Text);
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled);

        DesktopThreadEntry unconfirmed = Thread(1, status: MediaWorkStatus.Succeeded, targetVolume: null);
        fixture.ShowThreads([unconfirmed], 1);
        fixture.Layout();

        Assert.Contains("workspace-status-warning", chip.Classes);
        Assert.DoesNotContain("workspace-status-error", chip.Classes);
        Assert.Contains("workspace-status-warning", section.Classes);
        Assert.DoesNotContain("workspace-status-active", section.Classes);
        Assert.True(nextStep.IsEffectivelyVisible);
        Assert.Contains(Texts.T("work.guidance.confirmLocation"), nextStep.Text);
        Assert.Equal(Texts.T("work.confirmLocation"), AutomationProperties.GetName(retry));

        DesktopThreadEntry checkFailure = waiting with
        {
            Snapshot = waiting.Snapshot with { LastCheckFailure = new FailureInfo(FailureKind.Network, "Connection reset") }
        };
        fixture.ShowThreads([checkFailure], 1);
        fixture.Layout();

        Assert.Contains("workspace-status-error", chip.Classes);
        Assert.Contains("workspace-status-warning", section.Classes);

        DesktopThreadEntry capturePending = WithWork(Thread(1, status: MediaWorkStatus.Succeeded, targetVolume: "fixture:known"),
            work => work with { CapturePending = true });
        fixture.ShowThreads([capturePending], 1);
        fixture.Layout();

        Assert.Contains("workspace-status-warning", chip.Classes);
        Assert.DoesNotContain("workspace-status-error", chip.Classes);
        Assert.True(section.IsEffectivelyVisible);
        Assert.True(nextStep.IsEffectivelyVisible);
        Assert.Equal(Texts.T("work.guidance.capturePending"), nextStep.Text);
        Assert.False(retry.IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    private static DesktopThreadEntry WithWork(DesktopThreadEntry entry, Func<ThreadWorkSnapshot, ThreadWorkSnapshot> update) =>
        entry with { Snapshot = entry.Snapshot with { Work = update(entry.Snapshot.Work!) } };

    private static ThreadWorkSnapshot Work(WorkIntent intent, params MediaWork[] media) => new(
        "https://fixture.test/b/thread/1", intent, ThreadSourceStateValue.Active, null, false, media);

    private static MediaWork Media(string id, MediaWorkStatus status) => new()
    {
        ResourceUrl = "https://fixture.test/b/thread/1", Generation = 1, MediaIdentifier = id,
        DestinationPath = "/fixture/" + id + ".jpg", DownloadUrl = "https://fixture.test/" + id + ".jpg",
        OriginalFileName = id + ".jpg", Status = status, HttpStatus = 404, Attempts = 2, TargetVolume = "fixture:known"
    };

    private static ThreadRow Row(ThreadWorkSnapshot work, FailureInfo? lastCheckFailure = null) => new(
        new DesktopThreadEntry(1, new ThreadSnapshot(new ResourceId("fixture", "b", "1"), work.Url, "Fixture", "/fixture",
            ThreadActivity.Downloading, ThreadSourceState.Active, null, work.Media.Count, work.SavedMedia,
            new Dictionary<string, FailureInfo>(), lastCheckFailure, new DownloadCounts(0, 0)) { Work = work }, "Fixture", "b"));
}
