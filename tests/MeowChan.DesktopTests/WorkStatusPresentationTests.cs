using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WorkStatusPresentationTests
{
    private static readonly DateTimeOffset End = new(2026, 10, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BrowserChallengeUsesItsOwnTextInEveryLanguage()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            var work = Work(WorkIntent.Watching, MediaWorkStatus.NeedsIntervention);
            work = work with { Media = work.Media.Select(item => item.Status == MediaWorkStatus.NeedsIntervention
                ? item with { HttpStatus = null, Failure = null, FailureReason = MediaWorkFailureReason.BrowserChallenge }
                : item).ToArray() };
            var failure = new FailureInfo(FailureKind.Http, "", System.Net.HttpStatusCode.Forbidden)
                { DiagnosticCode = "browser-challenge" };
            HashSet<string> translations = new(StringComparer.Ordinal);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string text = Texts.T("work.browserChallenge");
                Assert.True(translations.Add(text), language.Code);
                Assert.Equal(text, BooruMessages.Failure("browser-challenge"));
                Assert.Equal(text, DiagnosticFailurePresentation.Short(failure, DiagnosticOperation.Thread));
                Assert.Contains(text, WorkStatusFormatter.Format(work).IssueDetails);
            }
            Assert.Equal(12, translations.Count);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData("de", "Speicherort bestätigen")]
    [InlineData("en", "Confirm storage location")]
    public void UnconfirmedTargetsHaveOneRestoreNoticeAndNoTransferFailure(string language, string label)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            var watched = Work(WorkIntent.Watching, MediaWorkStatus.Succeeded);
            Assert.Null(WorkStatusFormatter.StorageConfirmationSummary([watched]));
            var legacy = watched with { Media = watched.Media.Select(row => row with { TargetVolume = null }).ToArray() };
            var single = legacy with { Media = [legacy.Media[0]] };
            Assert.Equal(language == "de" ? "Bestätige den Download-Ordner, um die lokalen Dateien zu prüfen (1)."
                : "Confirm the download folder to check local files (1).", WorkStatusFormatter.StorageConfirmationSummary([single]));
            var completed = legacy with { Intent = WorkIntent.Completed };
            Assert.Equal(Texts.T("work.confirmLocationSummary", 4), WorkStatusFormatter.StorageConfirmationSummary(
                [legacy, completed, legacy with { Intent = WorkIntent.Suppressed }]));
            foreach (var work in new[] { legacy, completed })
            {
                var status = WorkStatusFormatter.Format(work);
                Assert.Equal(label, status.Status);
                Assert.True(status.CanRetry);
                Assert.Empty(status.ExceptionHint);
                Assert.Equal(Texts.T("work.unconfirmedFiles", 2), status.IssueDetails);
                Assert.DoesNotContain(Texts.T("work.transferFailure"), status.Details);
                Assert.DoesNotContain(Texts.T("work.intervention"), status.Progress);
            }
            var mixed = legacy with { Media = [legacy.Media[0], Media("failed", MediaWorkStatus.NeedsIntervention)] };
            Assert.Contains("404", WorkStatusFormatter.Format(mixed).ExceptionHint);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void RowUsesDurableMissingCountEvenIfLegacyActivitySaysFinished()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Completed, MediaWorkStatus.Expired);
        ThreadSnapshot snapshot = new(new ResourceId("fixture", "b", "1"), work.Url, "Fixture", "/fixture",
            MeowChan.Interfaces.ThreadActivity.Finished, MeowChan.Interfaces.ThreadSourceState.NotFound,
            null, 2, 2, new Dictionary<string, FailureInfo>(), null, new MeowChan.Downloader.DownloadCounts(0, 0)) { Work = work };
        using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
        Assert.Equal(50, row.Completion);
        Assert.Contains(Texts.T("work.saved", 1, 2), row.Progress);
        Assert.True(row.CanRetryMedia);
        Assert.Contains("404", row.StatusDetails);
    }

    [Fact]
    public void CompletedMissingMediaNeverAppearsFullySavedAndHasNoInventedDueDate()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Completed, MediaWorkStatus.Expired);
        WorkStatusPresentation result = WorkStatusFormatter.Format(work);
        Assert.Equal(50, result.Completion);
        Assert.Equal(Texts.T("work.completed"), result.Status);
        Assert.Contains(Texts.T("work.missingCount", 1, "404"), result.Progress);
        Assert.DoesNotContain(Texts.T("work.nextDue", ""), result.Details);
        Assert.True(result.CanRetry);
    }

    [Fact]
    public void PrematureResponseUsesLocalizedDetailsInEveryLanguage()
    {
        const string TechnicalMessage = "The media response ended before its advertised length.";
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.Waiting);
            work = work with { Media = work.Media.Select(item => item.Status == MediaWorkStatus.Waiting ? item with
                { HttpStatus = null, Failure = null, FailureReason = MediaWorkFailureReason.ResponseEnded } : item).ToArray() };
            FailureInfo failure = FailureInfo.FromException(new System.Net.Http.HttpIOException(
                System.Net.Http.HttpRequestError.ResponseEnded, TechnicalMessage), media: true);
            ThreadSnapshot snapshot = RowSnapshot(work) with { MediaFailures = new Dictionary<string, FailureInfo> { ["video"] = failure } };
            HashSet<string> translations = new(StringComparer.Ordinal);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
                string localized = Texts.T("work.responseEnded");
                Assert.True(translations.Add(localized), language.Code);
                Assert.Contains(localized, WorkStatusFormatter.Format(work).IssueDetails);
                Assert.Contains(localized, row.IssueDetails);
                Assert.DoesNotContain(TechnicalMessage, row.ErrorDetails, StringComparison.Ordinal);
            }
            Assert.Equal(12, translations.Count);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void WatchingAtFullMediaCompletionStillWatchesAndPauseDoesNotChangeDeadline()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.Succeeded) with { Source = ThreadSourceStateValue.Active, EndObservedAt = null };
        Assert.Equal(Texts.T("work.watching"), WorkStatusFormatter.Format(work).Status);
        Assert.Equal(100, WorkStatusFormatter.Format(work).Completion);
        Assert.False(WorkStatusFormatter.Format(work).CanRetry);
        Assert.Contains(Texts.T("work.paused"), WorkStatusFormatter.Format(work, true).Status);
    }

    [Fact]
    public void RunoutInterventionManualStopAndRepairRemainDistinctAndManualJobsCoalesce()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.Waiting);
        WorkStatusPresentation runout = WorkStatusFormatter.Format(work);
        Assert.Equal(Texts.T("work.runout"), runout.Status);
        Assert.Contains(Texts.T("work.nextDue", TimestampText.Detail(End.AddMinutes(15))), runout.Details);
        Assert.Contains(Texts.T("work.deadline", TimestampText.Detail(End.AddHours(12))), runout.Details);
        Assert.Equal(Texts.T("work.intervention"), WorkStatusFormatter.Format(work with { CapturePending = true }).Status);
        Assert.Equal(Texts.T("work.stopped"), WorkStatusFormatter.Format(work with { Intent = WorkIntent.Suppressed }).Status);
        Assert.False(WorkStatusFormatter.Format(work with { Intent = WorkIntent.Suppressed }).CanRetry);
        Assert.Equal(Texts.T("work.repairing"), WorkStatusFormatter.Format(work with { Intent = WorkIntent.Repairing }).Status);
        Assert.False(WorkStatusFormatter.Format(work with { Media = work.Media.Select(item => item with { ManualAttempt = true }).ToArray() }).CanRetry);
    }

    [Fact]
    public void WaitingStaysWaitingBeforeDuringAndAfterGlobalPause()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.Waiting);
        WorkStatusPresentation before = WorkStatusFormatter.Format(work);
        WorkStatusPresentation paused = WorkStatusFormatter.Format(work, true);
        WorkStatusPresentation resumed = WorkStatusFormatter.Format(work);
        Assert.Contains(Texts.T("work.waitingCount", 1, "404"), before.ExceptionHint);
        Assert.Equal(before.ExceptionHint, paused.ExceptionHint);
        Assert.Equal(before, resumed);
        Assert.Equal(before.Details, paused.Details);
        Assert.Equal(before.ContextDetails, paused.ContextDetails);
        Assert.Equal(before.IssueDetails, paused.IssueDetails);
        string due = Texts.T("work.nextDue", TimestampText.Detail(End.AddMinutes(15)));
        string deadline = Texts.T("work.deadline", TimestampText.Detail(End.AddHours(12)));
        Assert.Contains(due, before.ContextDetails);
        Assert.Contains(deadline, before.ContextDetails);
        Assert.DoesNotContain(due, before.IssueDetails);
        Assert.DoesNotContain(deadline, before.IssueDetails);
        Assert.Contains("404", before.IssueDetails);
        Assert.Contains(Texts.T("work.paused"), paused.Status);
        Assert.DoesNotContain(Texts.T("work.paused"), resumed.Status);
    }

    [Fact]
    public void OptionalColumnsUseTypedSnapshotsAndSuccessHasNoExceptionHint()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.Waiting);
        ThreadSnapshot snapshot = new(new ResourceId("fixture", "b", "1"), work.Url, "Fixture", "/never/read",
            MeowChan.Interfaces.ThreadActivity.Finished, MeowChan.Interfaces.ThreadSourceState.Active,
            null, 10, 10, new Dictionary<string, FailureInfo>(), null, new MeowChan.Downloader.DownloadCounts(0, 0))
            { Work = work, Content = new MeowChan.Archive.ThreadContentStatus(true, null, null, null, 8) };
        using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
        Assert.Equal(2, row.SelectedMedia);
        Assert.Equal(1, row.CompletedMedia);
        Assert.Equal(1, row.MissingMedia);
        Assert.Equal(0, row.MediaErrorCount);
        Assert.Equal(8, row.ExcludedMedia);
        Assert.Equal(End.AddMinutes(15), row.EarliestRetry);
        Assert.True(row.HasExceptionHint);
        row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { Work = Work(WorkIntent.Watching, MediaWorkStatus.Succeeded) }, "Fixture", "b"));
        Assert.False(row.HasExceptionHint);
        Assert.Equal(0, row.MissingMedia);
        Assert.Null(row.EarliestRetry);
        Assert.Equal("—", row.EarliestRetryText);
        Assert.Equal(100, row.Completion);
        Assert.NotEqual(Texts.T("work.completed"), row.Status);
    }

    [Fact]
    public void SavedQuantityUsesSelectedMediaAndKeepsWatchingDistinct()
    {
        ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.Succeeded) with
        {
            Source = ThreadSourceStateValue.Active, EndObservedAt = null,
            Media = Enumerable.Range(1, 5).Select(id => Media(id.ToString(), MediaWorkStatus.Succeeded)).ToArray()
        };
        ThreadSnapshot snapshot = new(new ResourceId("fixture", "b", "1"), work.Url, "Fixture", "/never/read",
            MeowChan.Interfaces.ThreadActivity.Finished, MeowChan.Interfaces.ThreadSourceState.Active,
            null, 10, 10, new Dictionary<string, FailureInfo>(), null, new MeowChan.Downloader.DownloadCounts(0, 0))
            { Work = work, Content = new MeowChan.Archive.ThreadContentStatus(true, null, null, null, 5) };
        using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
        Assert.Equal(10, row.KnownMedia);
        Assert.Equal(5, row.ExcludedMedia);
        Assert.Equal(5, row.CompletedMedia);
        Assert.Equal(5, row.SelectedMedia);
        Assert.Equal(Texts.T("work.saved", 5, 5), row.SavedProgress);
        Assert.Equal(100, row.Completion);
        Assert.Equal(Texts.T("work.watching"), row.Status);
        Assert.Empty(row.IssueDetails);
        Assert.Empty(row.ContextDetails);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void CompactInterventionTransitionsKeepOneHintAndCompleteDetails(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            ThreadWorkSnapshot work = Work(WorkIntent.Watching, MediaWorkStatus.NeedsIntervention);
            ThreadSnapshot snapshot = RowSnapshot(work);
            using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
            Assert.Equal(row.ExceptionHint, row.CompactStatus);
            Assert.Equal(Texts.T("work.intervention"), row.Status);
            Assert.Contains("404", row.CompactStatus);
            Assert.Equal(Texts.T("work.saved", 1, 2), row.SavedProgress);
            Assert.Contains(row.Status, row.StatusDetails);
            row.SetPaused(true);
            Assert.Equal(row.ExceptionHint + " · " + Texts.T("work.paused"), row.CompactStatus);
            row.SetPaused(false);
            Assert.Equal(row.ExceptionHint, row.CompactStatus);
            foreach (WorkIntent intent in new[] { WorkIntent.Completed, WorkIntent.Suppressed, WorkIntent.Repairing })
            {
                row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { Work = work with { Intent = intent } }, "Fixture", "b"));
                Assert.Equal(row.Status + " · " + row.ExceptionHint, row.CompactStatus);
            }
            work = Work(WorkIntent.Watching, MediaWorkStatus.Waiting);
            row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { Work = work }, "Fixture", "b"));
            Assert.Equal(row.Status + " · " + row.ExceptionHint, row.CompactStatus);
            Assert.Contains(Texts.T("work.waitingCount", 1, "404"), row.CompactStatus);
            work = Work(WorkIntent.Watching, MediaWorkStatus.Succeeded);
            row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { Work = work }, "Fixture", "b"));
            Assert.Empty(row.ExceptionHint);
            Assert.Equal(row.Status, row.CompactStatus);
            work = work with { CapturePending = true };
            row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { Work = work }, "Fixture", "b"));
            Assert.Empty(row.ExceptionHint);
            Assert.Equal(Texts.T("work.intervention"), row.CompactStatus);
            Assert.Contains(Texts.T("work.capturePending"), row.StatusDetails);
            row.SetPaused(true);
            Assert.Contains(Texts.T("work.paused"), row.CompactStatus);
            Texts.SetLanguage(language == "en" ? "de" : "en");
            row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { Work = work }, "Fixture", "b"));
            Assert.Equal(WorkStatusFormatter.Format(work, true).Status, row.CompactStatus);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData(WorkIntent.Watching, MediaWorkStatus.Ready)]
    [InlineData(WorkIntent.Watching, MediaWorkStatus.Waiting)]
    [InlineData(WorkIntent.Watching, MediaWorkStatus.NeedsIntervention)]
    [InlineData(WorkIntent.Completed, MediaWorkStatus.Expired)]
    [InlineData(WorkIntent.Suppressed, MediaWorkStatus.NeedsIntervention)]
    [InlineData(WorkIntent.Repairing, MediaWorkStatus.NeedsIntervention)]
    public void CompactProjectionRetainsCountsPauseLifecycleAndCurrentCheckFailure(WorkIntent intent, MediaWorkStatus state)
    {
        ThreadWorkSnapshot work = Work(intent, state);
        ThreadSnapshot snapshot = RowSnapshot(work) with
        { LastCheckFailure = new FailureInfo(FailureKind.Network, "check fixture failure") };
        using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
        row.SetPaused(true);
        Assert.Contains(Texts.T("status.checkFailed", ""), row.CompactStatus);
        Assert.Contains("check fixture failure", row.CompactDetails);
        Assert.Contains(Texts.T("work.saved", 1, 2), row.CompactDetails);
        Assert.Equal(1, row.MissingMedia);
        Assert.Equal(state is MediaWorkStatus.NeedsIntervention or MediaWorkStatus.Expired ? 1 : 0, row.MediaErrorCount);
        if (intent is WorkIntent.Watching or WorkIntent.Repairing)
            Assert.Contains(Texts.T("work.paused"), row.CompactStatus);
        else
            Assert.DoesNotContain(Texts.T("work.paused"), row.CompactStatus);
        if (intent != WorkIntent.Watching || state != MediaWorkStatus.NeedsIntervention)
            Assert.Contains(row.Status, row.CompactStatus);
        row.UpdateSnapshot(new DesktopThreadEntry(1, snapshot with { LastCheckFailure = null }, "Fixture", "b"));
        Assert.DoesNotContain("check fixture failure", row.CompactDetails);
        Assert.DoesNotContain(Texts.T("status.checkFailed", ""), row.CompactStatus);
    }

    [Fact]
    public void LegacyRowPauseRemainsVisibleWithoutInventingDurableWork()
    {
        ThreadSnapshot snapshot = RowSnapshot(Work(WorkIntent.Watching, MediaWorkStatus.Ready)) with
        { Work = null, Activity = MeowChan.Interfaces.ThreadActivity.Pending };
        using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "Fixture", "b"));
        string before = row.Status;
        row.SetPaused(true);
        Assert.Equal(before + " · " + Texts.T("work.paused"), row.CompactStatus);
        Assert.Equal(before + " · " + Texts.T("work.paused"), row.Status);
        Assert.Null(row.Snapshot.Work);
        row.SetPaused(false);
        Assert.Equal(before, row.CompactStatus);
    }

    private static ThreadSnapshot RowSnapshot(ThreadWorkSnapshot work) => new(
        new ResourceId("fixture", "b", "1"), work.Url, "Fixture", "/fixture",
        MeowChan.Interfaces.ThreadActivity.Finished, MeowChan.Interfaces.ThreadSourceState.Active,
        null, 2, 2, new Dictionary<string, FailureInfo>(), null, new MeowChan.Downloader.DownloadCounts(0, 0)) { Work = work };

    [Fact]
    public void ScopeSummaryCountsOnlyUnfinishedUnqueuedMediaAndNeverTouchesSavedOnes()
    {
        ThreadWorkSnapshot mixed = Work(WorkIntent.Watching, MediaWorkStatus.Expired) with
        {
            Media = new[]
            {
                Media("saved", MediaWorkStatus.Succeeded), Media("failed", MediaWorkStatus.Expired),
                Media("queued", MediaWorkStatus.Waiting) with { ManualAttempt = true },
                Media("excluded", MediaWorkStatus.Excluded)
            }
        };
        ThreadWorkSnapshot stopped = Work(WorkIntent.Suppressed, MediaWorkStatus.NeedsIntervention);
        DownloadScopeSummary summary = DownloadScopeSummary.Compute(new ThreadWorkSnapshot?[] { mixed, stopped, null });
        Assert.Equal(new DownloadScopeSummary(2, 6, 2, 1, 1, 1), summary);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void ScopeSummaryTextNamesRetryScopeAndUntouchedFiles(string language)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            string text = new DownloadScopeSummary(3, 20, 15, 4, 1, 0).Describe();
            Assert.Contains("4", text);
            Assert.Contains("15", text);
            Assert.Contains("20", text);
            Assert.DoesNotContain("{", text);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static ThreadWorkSnapshot Work(WorkIntent intent, MediaWorkStatus missingStatus) => new(
        "https://fixture.test/b/thread/1", intent, ThreadSourceStateValue.NotFound, End, false,
        new[] { Media("saved", MediaWorkStatus.Succeeded), Media("missing", missingStatus) });

    private static MediaWork Media(string id, MediaWorkStatus status) => new()
    {
        ResourceUrl = "https://fixture.test/b/thread/1", Generation = 1, MediaIdentifier = id,
        DestinationPath = "/fixture/" + id, DownloadUrl = "https://fixture.test/" + id,
        OriginalFileName = id + ".jpg", Status = status, HttpStatus = 404, Attempts = 2, TargetVolume = "fixture:known",
        DueAt = status == MediaWorkStatus.Waiting ? End.AddMinutes(15) : null
    };
}
