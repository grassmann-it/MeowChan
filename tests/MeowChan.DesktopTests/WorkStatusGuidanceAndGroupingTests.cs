using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WorkStatusGuidanceAndGroupingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 11, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void HarmlessWaitingAndExcludedMediaNeverSayTransferFailureAndStayCalm(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            MediaWork waiting = Media("w1", MediaWorkStatus.Waiting) with { HttpStatus = null, Failure = null, FailureReason = null, DueAt = Now.AddMinutes(5) };
            MediaWork excluded = Media("e1", MediaWorkStatus.Excluded) with { HttpStatus = null, Failure = "filter_nomatch", FailureReason = null };
            ThreadWorkSnapshot work = Work(WorkIntent.Watching, Media("s1", MediaWorkStatus.Succeeded), waiting, excluded);

            WorkStatusPresentation result = WorkStatusFormatter.Format(work);

            Assert.Equal(WorkStatusSeverity.Waiting, result.Severity);
            Assert.True(result.HasWaitingMedia);
            Assert.False(result.NeedsIntervention);
            Assert.False(result.NeedsLocationConfirmation);
            Assert.Contains(Texts.T("work.waitingScheduled"), result.Progress);
            Assert.Contains(Texts.T("work.excludedCause"), result.Progress);
            Assert.DoesNotContain(Texts.T("work.transferFailure"), result.Progress);
            Assert.DoesNotContain(Texts.T("work.transferFailure"), result.IssueDetails);
            Assert.DoesNotContain("filter_nomatch", result.IssueDetails);
            Assert.Contains("filter_nomatch", result.Details);
            Assert.Equal(Texts.T("work.guidance.waitingAuto"), result.ActionGuidance);

            using ThreadRow row = new(new DesktopThreadEntry(1, Snapshot(work), "Fixture", "b"));
            Assert.True(row.IsWaitingOnly);
            Assert.False(row.HasBlockingError);
            Assert.Equal(WorkStatusSeverity.Waiting, row.WorkSeverity);
            Assert.Equal(Texts.T("work.guidance.waitingAuto"), row.ActionGuidance);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void ResponseEndedGroupsSeparatelyFromGenericFailuresAndFailedItemsArePrioritizedOverQueuedOnes(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            List<MediaWork> items = new();
            // Six queued (Ready) items appear first in storage order; failed items come after them.
            for (int i = 1; i <= 6; i++)
                items.Add(Media($"queued-{i}", MediaWorkStatus.Ready) with { HttpStatus = null, Failure = null });
            items.Add(Media("cut", MediaWorkStatus.NeedsIntervention) with { HttpStatus = null, Failure = null, FailureReason = MediaWorkFailureReason.ResponseEnded });
            items.Add(Media("broken", MediaWorkStatus.NeedsIntervention) with { HttpStatus = null, Failure = "connection reset", FailureReason = null });
            ThreadWorkSnapshot work = Work(WorkIntent.Watching, items.ToArray());

            WorkStatusPresentation result = WorkStatusFormatter.Format(work);

            Assert.Equal(WorkStatusSeverity.Error, result.Severity);
            Assert.True(result.NeedsIntervention);
            Assert.Contains(Texts.T("work.responseEnded"), result.Progress);
            Assert.Contains(Texts.T("work.transferFailure"), result.Progress);
            Assert.Contains("cut.jpg", result.IssueDetails);
            Assert.Contains("broken.jpg", result.IssueDetails);
            Assert.Contains("connection reset", result.IssueDetails);
            Assert.Equal(Texts.T("work.guidance.retryManual"), result.ActionGuidance);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void MixedStatusesGroupIssueDetailsUnderActionWaitingAndUnavailableHeadings(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            MediaWork manual = Media("manual", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 503 };
            MediaWork waiting = Media("waiting", MediaWorkStatus.Waiting) with { HttpStatus = 429, DueAt = Now.AddMinutes(3) };
            MediaWork expired = Media("expired", MediaWorkStatus.Expired) with { HttpStatus = 404 };
            ThreadWorkSnapshot work = Work(WorkIntent.Watching, manual, waiting, expired);

            WorkStatusPresentation result = WorkStatusFormatter.Format(work);

            int actionPos = result.IssueDetails.IndexOf(Texts.T("work.group.actionNeeded") + ":", StringComparison.Ordinal);
            int waitingPos = result.IssueDetails.IndexOf(Texts.T("work.group.waiting") + ":", StringComparison.Ordinal);
            int unavailablePos = result.IssueDetails.IndexOf(Texts.T("work.group.unavailable") + ":", StringComparison.Ordinal);
            Assert.True(actionPos >= 0, "Missing action-needed group heading.");
            Assert.True(waitingPos > actionPos, "Waiting heading must follow action-needed heading.");
            Assert.True(unavailablePos > waitingPos, "Unavailable heading must follow waiting heading.");
            Assert.Contains("manual.jpg", result.IssueDetails);
            Assert.Contains("waiting.jpg", result.IssueDetails);
            Assert.Contains("expired.jpg", result.IssueDetails);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void GuidanceNamesTheRightActionForEachStatusAndUnconfirmedStorageExplainsSettingsConfirm(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            ThreadWorkSnapshot unconfirmed = Work(WorkIntent.Watching,
                Media("u1", MediaWorkStatus.Succeeded) with { TargetVolume = null });
            WorkStatusPresentation unconfirmedView = WorkStatusFormatter.Format(unconfirmed);
            Assert.Equal(WorkStatusSeverity.Attention, unconfirmedView.Severity);
            Assert.True(unconfirmedView.NeedsLocationConfirmation);
            Assert.Equal(Texts.T("work.guidance.confirmLocation"), unconfirmedView.ActionGuidance);
            Assert.Equal(Texts.T("work.unconfirmedFiles", 1), unconfirmedView.IssueDetails);

            ThreadWorkSnapshot capturePending = Work(WorkIntent.Watching, Media("s1", MediaWorkStatus.Succeeded)) with { CapturePending = true };
            Assert.Equal(WorkStatusSeverity.Attention, WorkStatusFormatter.Format(capturePending).Severity);
            Assert.Equal(Texts.T("work.guidance.capturePending"), WorkStatusFormatter.Format(capturePending).ActionGuidance);

            ThreadWorkSnapshot notFoundOnly = Work(WorkIntent.Watching, Media("m404", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 404 });
            Assert.Equal(Texts.T("work.guidance.retryNotFound"), WorkStatusFormatter.Format(notFoundOnly).ActionGuidance);

            ThreadWorkSnapshot throttledManual = Work(WorkIntent.Watching, Media("m429", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 429 });
            Assert.Equal(Texts.T("work.guidance.retryThrottled"), WorkStatusFormatter.Format(throttledManual).ActionGuidance);

            ThreadWorkSnapshot refusedManual = Work(WorkIntent.Watching, Media("m403", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 403 });
            Assert.Equal(Texts.T("work.guidance.retryRefused"), WorkStatusFormatter.Format(refusedManual).ActionGuidance);

            ThreadWorkSnapshot throttledWaiting = Work(WorkIntent.Watching, Media("w429", MediaWorkStatus.Waiting) with { HttpStatus = 429, DueAt = Now.AddMinutes(2) });
            Assert.Equal(WorkStatusSeverity.Waiting, WorkStatusFormatter.Format(throttledWaiting).Severity);
            Assert.Equal(Texts.T("work.guidance.waitingThrottled"), WorkStatusFormatter.Format(throttledWaiting).ActionGuidance);

            ThreadWorkSnapshot expiredOnly = Work(WorkIntent.Completed, Media("x404", MediaWorkStatus.Expired) with { HttpStatus = 404 });
            Assert.Equal(WorkStatusSeverity.Attention, WorkStatusFormatter.Format(expiredOnly).Severity);
            Assert.Equal(Texts.T("work.guidance.expired"), WorkStatusFormatter.Format(expiredOnly).ActionGuidance);

            ThreadWorkSnapshot stopped = Work(WorkIntent.Suppressed, Media("s", MediaWorkStatus.NeedsIntervention) with { HttpStatus = 404 });
            Assert.Equal(WorkStatusSeverity.Normal, WorkStatusFormatter.Format(stopped).Severity);
            Assert.Equal(string.Empty, WorkStatusFormatter.Format(stopped).ActionGuidance);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void DiagnosticsSnapshotLabelsHarmlessWaitingWorkAsMediaWaitingNotMediaError()
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            MediaWork waiting = Media("w1", MediaWorkStatus.Waiting) with { HttpStatus = null, Failure = null, DueAt = Now.AddMinutes(5) };
            ThreadWorkSnapshot work = Work(WorkIntent.Watching, waiting);
            DesktopThreadEntry entry = new(1, Snapshot(work), "Fixture", "b");
            DiagnosticsSnapshot diagnostics = DiagnosticsSnapshot.From(new DesktopSessionView(
                [entry], Array.Empty<DesktopBoardEntry>(), Array.Empty<string>(), DesktopSessionState.Ready, null));

            DiagnosticEntry row = Assert.Single(diagnostics.Entries);
            Assert.Equal(DiagnosticKind.PendingWork, row.Kind);
            Assert.False(row.IsProblem);
            Assert.Equal(Texts.T("diagnostics.mediaWaiting"), row.Category);
            Assert.NotEqual(Texts.T("diagnostics.media"), row.Category);

            ThreadWorkSnapshot unconfirmedLegacy = Work(WorkIntent.Watching, Media("u1", MediaWorkStatus.NeedsIntervention) with { TargetVolume = null, HttpStatus = null, Failure = null });
            DiagnosticsSnapshot unconfirmedDiag = DiagnosticsSnapshot.From(new DesktopSessionView(
                [new DesktopThreadEntry(2, Snapshot(unconfirmedLegacy), "Fixture", "b")],
                Array.Empty<DesktopBoardEntry>(), Array.Empty<string>(), DesktopSessionState.Ready, null));
            DiagnosticEntry unconfirmedRow = Assert.Single(unconfirmedDiag.Entries);
            Assert.Equal(Texts.T("work.confirmLocation"), unconfirmedRow.Category);
            Assert.NotEqual(Texts.T("diagnostics.media"), unconfirmedRow.Category);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static ThreadWorkSnapshot Work(WorkIntent intent, params MediaWork[] media) => new(
        "https://fixture.test/b/thread/1", intent, ThreadSourceStateValue.Active, null, false, media);

    private static MediaWork Media(string id, MediaWorkStatus status) => new()
    {
        ResourceUrl = "https://fixture.test/b/thread/1", Generation = 1, MediaIdentifier = id,
        DestinationPath = "/fixture/" + id + ".jpg", DownloadUrl = "https://fixture.test/" + id + ".jpg",
        OriginalFileName = id + ".jpg", Status = status, HttpStatus = 404, Attempts = 2, TargetVolume = "fixture:known"
    };

    private static ThreadSnapshot Snapshot(ThreadWorkSnapshot work) => new(
        new ResourceId("fixture", "b", "1"), work.Url, "Fixture", "/fixture",
        ThreadActivity.Downloading, ThreadSourceState.Active, null, work.Media.Count, work.SavedMedia,
        new Dictionary<string, FailureInfo>(), null, new DownloadCounts(0, 0)) { Work = work };
}
