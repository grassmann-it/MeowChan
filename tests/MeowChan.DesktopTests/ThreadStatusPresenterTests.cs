using System.Net;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThreadStatusPresenterTests
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, "Watching", "Beobachtet", "Quiet", "status-dot", "Check, ShowInDownloads")]
    [InlineData(2, "Checking…", "Wird geprüft…", "Active", "refresh", "Check, ShowInDownloads")]
    [InlineData(3, "Saving 12 of 64", "Speichert 12 von 64", "Active", "status-progress", "Check, Retry, ShowInDownloads")]
    [InlineData(4, "3 waiting", "3 warten", "Active", "clock", "Check, Retry, ShowInDownloads")]
    [InlineData(5, "Paused (all)", "Pausiert (alle)", "Quiet", "pause", "Resume, Retry, ShowInDownloads")]
    [InlineData(6, "Stopped", "Gestoppt", "Quiet", "square", "ShowInDownloads")]
    [InlineData(7, "3 failed", "3 fehlgeschlagen", "Warning", "severity-warning", "Check, Retry, ShowInDownloads")]
    [InlineData(8, "Check failed", "Prüfung fehlgeschlagen", "Error", "severity-error", "Check, ShowInDownloads")]
    [InlineData(9, "Confirm location", "Speicherort bestätigen", "Warning", "severity-warning", "Check, Retry, ShowInDownloads")]
    [InlineData(10, "Ended · 2 left", "Beendet · 2 offen", "Quiet", "circle", "Retry, ShowInDownloads")]
    [InlineData(11, "Completed", "Abgeschlossen", "Quiet", "check", "ShowInDownloads")]
    [InlineData(12, "Not watched", "Nicht beobachtet", "Passive", "circle", "None")]
    [InlineData(13, "Archived at source", "An der Quelle archiviert", "Passive", "archive", "None")]
    [InlineData(14, "Gone from source", "Nicht mehr an der Quelle", "Passive", "slash-circle", "None")]
    [InlineData(15, "Last known", "Zuletzt bekannt", "Passive", "circle", "None")]
    public void TheStateTable(int number, string english, string german, string tone, string icon, string commands)
    {
        string previous = Texts.Language;
        try
        {
            foreach ((string language, string label) in new[] { ("en", english), ("de", german) })
            {
                Texts.SetLanguage(language);
                if (number <= 11)
                {
                    using ThreadRow row = new(Entry(number));
                    AssertState(row, label);
                }
                else
                {
                    AssertState(null, label);
                }
            }

            void AssertState(ThreadRow? row, string label)
            {
                ThreadSourceState source = number switch
                {
                    13 => ThreadSourceState.Archived, 14 => ThreadSourceState.NotFound, _ => ThreadSourceState.Active
                };
                ThreadStatusPresentation status = ThreadStatusPresenter.Present(row, number == 5, source, Now, number == 15);
                Assert.Equal(number - 1, (int)status.Kind);
                Assert.Equal(label, status.Label);
                Assert.Equal(tone, status.Tone.ToString());
                Assert.Equal(icon, status.Icon);
                Assert.Contains(label, status.AutomationName);
                Assert.Contains(status.NoteLine1, status.AutomationName);
                if (row == null)
                {
                    Assert.Contains(TimestampText.Detail(Now), status.Tip);
                    Assert.Equal("None", commands);
                    return;
                }

                ThreadStatusCommand available = ThreadStatusCommand.Resume | ThreadStatusCommand.Check | ThreadStatusCommand.ShowInDownloads;
                if (DesktopSessionHost.HasRetriableMedia(row.Snapshot.Work)) available |= ThreadStatusCommand.Retry;
                if (number == 10) available &= ~ThreadStatusCommand.Check;
                Assert.Equal(commands, ThreadStatusPresenter.Commands(status, row, available).ToString());
                Assert.Equal(ThreadStatusCommand.None, ThreadStatusPresenter.Commands(status, row, ThreadStatusCommand.None));

                ThreadStatusMenuNote note = ThreadStatusPresenter.MenuNote(row, number == 5, Now);
                Assert.Equal(status.NoteLine1, note.Line1);
                Assert.NotEqual(label, note.Line1);
                Assert.NotEqual(label, note.Line2);
                Assert.False(string.IsNullOrWhiteSpace(note.Line2));
                Assert.Contains(TimestampText.Detail(row.Snapshot.LastCheckAtUtc)!, note.ExactTimesTip);
                Assert.DoesNotContain(TimestampText.Detail(row.Snapshot.LastCheckAtUtc)!, note.Line2);
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void PausedRowsAndHeadersUseTheSameLabelInEveryLanguage()
    {
        string previous = Texts.Language;
        try
        {
            foreach (string language in Texts.Languages.Select(language => language.Code).ToArray())
            {
                Texts.SetLanguage(language);
                DesktopThreadEntry watching = Entry(1);
                foreach (DesktopThreadEntry entry in new[] { watching, watching with { Snapshot = watching.Snapshot with { Work = null } } })
                {
                    using ThreadRow row = new(entry);
                    row.SetPaused(true);
                    ThreadStatusPresentation header = ThreadStatusPresenter.Present(row, true);
                    Assert.Equal(Texts.T("work.paused"), header.Label);
                    Assert.EndsWith(" · " + header.Label, row.Status);
                    Assert.EndsWith(" · " + header.Label, row.CompactStatus);
                }
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void PausingKeepsTheProblemInTheNoteAndCheckingWinsOverTransfer()
    {
        foreach (int problem in new[] { 7, 8, 9 })
        {
            using ThreadRow row = new(Entry(problem));
            ThreadStatusPresentation fault = ThreadStatusPresenter.Present(row, false);
            ThreadStatusPresentation paused = ThreadStatusPresenter.Present(row, true);
            ThreadStatusMenuNote note = ThreadStatusPresenter.MenuNote(row, true, Now);
            Assert.Equal(ThreadStatusKind.Paused, paused.Kind);
            Assert.Equal(fault.Kind, note.Emphasis.Kind);
            Assert.Equal(fault.NoteLine1, note.Line1);
        }
        using ThreadRow transfer = new(Entry(3) with { Snapshot = Entry(3).Snapshot with { Activity = ThreadActivity.Checking } });
        Assert.Equal(ThreadStatusKind.Checking, ThreadStatusPresenter.Present(transfer, false).Kind);

        DesktopThreadEntry confirmation = Entry(9);
        using ThreadRow both = new(confirmation with { Snapshot = confirmation.Snapshot with
        {
            LastCheckFailure = new(FailureKind.Http, "Unavailable", HttpStatusCode.ServiceUnavailable)
        } });
        Assert.Equal(ThreadStatusKind.CheckFailed, ThreadStatusPresenter.Present(both, false).Kind);
        using ThreadRow locationPlusMedia = new(confirmation with { Snapshot = confirmation.Snapshot with
        {
            Work = confirmation.Snapshot.Work! with { Media = confirmation.Snapshot.Work!.Media.Concat(Entry(7).Snapshot.Work!.Media).ToArray() }
        } });
        Assert.Equal(ThreadStatusKind.ConfirmLocation, ThreadStatusPresenter.Present(locationPlusMedia, false).Kind);
    }

    [Fact]
    public void ACheckInProgressShowsTheOldFailureAsDetailAndReportsThatCheckingIsUnderway()
    {
        DesktopThreadEntry entry = Entry(8);
        using ThreadRow failed = new(entry);
        string oldFailure = ThreadStatusPresenter.Present(failed, false).NoteLine1;
        using ThreadRow checking = new(entry with { Snapshot = entry.Snapshot with { Activity = ThreadActivity.Checking } });

        ThreadStatusPresentation status = ThreadStatusPresenter.Present(checking, false);
        Assert.Equal(ThreadStatusKind.Checking, status.Kind);
        Assert.Equal(ThreadStatusTone.Active, status.Tone);
        Assert.Equal(Texts.T("reader.status.checking"), status.Label);
        Assert.Contains(oldFailure, status.Tip);

        ThreadStatusMenuNote note = ThreadStatusPresenter.MenuNote(checking, false, Now);
        Assert.Equal(ThreadStatusKind.Checking, note.Emphasis.Kind);
        Assert.Contains(oldFailure, note.Line1);
        Assert.Contains(Texts.T("reader.status.checkingNote"), note.Line2);
        Assert.DoesNotContain(Texts.T("reader.status.noAutomaticCheck"), note.Line2);
    }

    [Theory]
    [InlineData("en", "Checked 2 min ago · Next check in 1 min", "Next retry in 4 min")]
    [InlineData("de", "Geprüft vor 2 Min. · Nächste Prüfung · in 1 Min.", "Nächste Wiederholung · in 4 Min.")]
    public void RelativeTimesAreDerivedForEachOpening(string language, string checks, string retry)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            using ThreadRow watching = new(Entry(1));
            using ThreadRow waiting = new(Entry(4));
            ThreadStatusMenuNote note = ThreadStatusPresenter.MenuNote(watching, false, Now);
            Assert.Equal(checks, note.Line2);
            Assert.Equal(retry, ThreadStatusPresenter.MenuNote(waiting, false, Now).Line2);
            ThreadStatusMenuNote reopened = ThreadStatusPresenter.MenuNote(watching, false, Now.AddMinutes(1));
            Assert.NotEqual(note.Line2, reopened.Line2);
            Assert.Equal(note.ExactTimesTip, reopened.ExactTimesTip);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void AFinishedTransferWithANextSourceCheckIsStillWatched()
    {
        var entry = Entry(1);
        using ThreadRow watching = new(entry with { Snapshot = entry.Snapshot with { Activity = ThreadActivity.Finished } });
        Assert.Equal(ThreadStatusKind.Watching, ThreadStatusPresenter.Present(watching, false).Kind);
        using ThreadRow finished = new(entry with { Snapshot = entry.Snapshot with { Activity = ThreadActivity.Finished, NextCheckAtUtc = null } });
        Assert.Equal(ThreadStatusKind.Completed, ThreadStatusPresenter.Present(finished, false).Kind);
        using ThreadRow historical = ThreadRow.CreateHistorical(new StartupPreviewRow(false, "offline", "a", entry.Snapshot.Title,
            64, 64, entry.Snapshot.Url, "1"), 0, Now);
        Assert.Equal(ThreadStatusKind.LastKnown, ThreadStatusPresenter.Present(historical, true).Kind);
    }

    [Fact]
    public void AllSelectedMediaSavedReturnsToIdleInsteadOfSavingAll()
    {
        DesktopThreadEntry savedAll = Entry(1);
        using ThreadRow watchingLag = new(savedAll with
        {
            Snapshot = savedAll.Snapshot with
            {
                Activity = ThreadActivity.Downloading,
                Downloads = new DownloadCounts(0, 1)
            }
        });
        ThreadStatusPresentation idleWatching = ThreadStatusPresenter.Present(watchingLag, false);
        Assert.Equal(ThreadStatusKind.Watching, idleWatching.Kind);
        Assert.Equal(ThreadStatusTone.Quiet, idleWatching.Tone);

        using ThreadRow completedLag = new(savedAll with
        {
            Snapshot = savedAll.Snapshot with
            {
                Activity = ThreadActivity.Downloading,
                NextCheckAtUtc = null
            }
        });
        Assert.Equal(ThreadStatusKind.Completed, ThreadStatusPresenter.Present(completedLag, false).Kind);

        using ThreadRow stillChecking = new(savedAll with
        {
            Snapshot = savedAll.Snapshot with { Activity = ThreadActivity.Checking }
        });
        Assert.Equal(ThreadStatusKind.Checking, ThreadStatusPresenter.Present(stillChecking, false).Kind);

        DesktopThreadEntry partial = Entry(3);
        MediaWork[] oneMissing = partial.Snapshot.Work!.Media.Select((item, index) =>
            index < 63 ? item with { Status = MediaWorkStatus.Succeeded } : item with { Status = MediaWorkStatus.Ready }).ToArray();
        using ThreadRow almostDone = new(partial with
        {
            Snapshot = partial.Snapshot with
            {
                Activity = ThreadActivity.Downloading,
                CompletedMedia = 63,
                Downloads = new DownloadCounts(0, 1),
                Work = partial.Snapshot.Work! with { Media = oneMissing }
            }
        });
        ThreadStatusPresentation saving = ThreadStatusPresenter.Present(almostDone, false);
        Assert.Equal(ThreadStatusKind.Saving, saving.Kind);
        Assert.Equal(Texts.T("reader.status.saving", 63, 64), saving.Label);
    }

    internal static DesktopThreadEntry Entry(int number)
    {
        DesktopThreadEntry entry = DownloadWindowFixture.Thread(1);
        ThreadSourceState source = number == 10 ? ThreadSourceState.Archived : ThreadSourceState.Active;
        WorkIntent intent = number switch { 6 => WorkIntent.Suppressed, 11 => WorkIntent.Completed, _ => WorkIntent.Watching };
        MediaWork[] media = Enumerable.Range(1, 64).Select(id =>
        {
            MediaWorkStatus status = number switch
            {
                3 when id > 12 => MediaWorkStatus.Ready,
                4 when id > 61 => MediaWorkStatus.Waiting,
                5 when id > 40 => MediaWorkStatus.Ready,
                7 when id > 61 => MediaWorkStatus.NeedsIntervention,
                10 when id > 62 => MediaWorkStatus.Ready,
                _ => MediaWorkStatus.Succeeded
            };
            return new MediaWork
            {
                ResourceUrl = entry.Snapshot.Url,
                Generation = 1,
                MediaIdentifier = id.ToString(),
                DestinationPath = "/fixture/" + id + ".jpg",
                DownloadUrl = "https://downloads.invalid/" + id + ".jpg",
                Status = status,
                TargetVolume = number == 9 && id > 62 ? null : "fixture:known",
                DueAt = status == MediaWorkStatus.Waiting ? Now.AddMinutes(4) : null,
                HttpStatus = status == MediaWorkStatus.NeedsIntervention ? 403 : null
            };
        }).ToArray();
        ThreadWorkSnapshot work = new(entry.Snapshot.Url, intent,
            source == ThreadSourceState.Archived ? ThreadSourceStateValue.Archived : ThreadSourceStateValue.Active,
            number == 10 ? Now.AddHours(-1) : null, false, media);
        return entry with { Snapshot = entry.Snapshot with
        {
            Title = "Landscape sketchbook — mountains & coastal light",
            Activity = number switch { 2 => ThreadActivity.Checking, 3 => ThreadActivity.Downloading, _ => ThreadActivity.Pending },
            SourceState = source,
            KnownMedia = 64,
            CompletedMedia = work.SavedMedia,
            Downloads = number == 3 ? new DownloadCounts(52, 1) : default,
            LastCheckAtUtc = Now.AddMinutes(-2),
            NextCheckAtUtc = number is 6 or 10 or 11 ? null : Now.AddMinutes(1),
            LastCheckFailure = number == 8 ? new(FailureKind.Http, "Unavailable", HttpStatusCode.ServiceUnavailable) : null,
            Work = work
        } };
    }
}
