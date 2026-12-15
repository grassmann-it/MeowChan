using System;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Controls;

internal enum ThreadStatusKind
{
    Watching, Checking, Saving, Waiting, Paused, Stopped, MediaFailed, CheckFailed, ConfirmLocation,
    Runout, Completed, NotWatched, Archived, Gone, LastKnown, Watcher, Board
}

internal enum ThreadStatusTone { Quiet, Active, Warning, Error, Passive }

[Flags]
internal enum ThreadStatusCommand { None = 0, Resume = 1, Check = 2, Retry = 4, ShowInDownloads = 8 }

internal sealed record ThreadStatusPresentation(ThreadStatusKind Kind, ThreadStatusTone Tone, string Icon,
    string Label, string NoteLine1, string? CompactLabel = null, string? CountLabel = null, string? Tip = null,
    double Progress = 0)
{
    internal string AutomationName => Texts.T("reader.status.automation", Label, NoteLine1);
    internal bool IsProblem => Kind is ThreadStatusKind.MediaFailed or ThreadStatusKind.CheckFailed or ThreadStatusKind.ConfirmLocation;
}

internal sealed record ThreadStatusMenuNote(string Line1, string Line2, string? ExactTimesTip, ThreadStatusPresentation Emphasis);

/// <summary>One passive projection of the existing watch row, shared by both headers.</summary>
internal static class ThreadStatusPresenter
{
    internal const string Dot = "status-dot", ProgressRing = "status-progress";

    internal static ThreadStatusPresentation Present(ThreadRow? row, bool paused,
        ThreadSourceState source = ThreadSourceState.Active, DateTimeOffset? captured = null, bool loading = false)
    {
        if (row == null || row.IsHistorical)
        {
            ThreadStatusKind kind = loading || row?.IsHistorical == true ? ThreadStatusKind.LastKnown : source switch
            {
                ThreadSourceState.Archived => ThreadStatusKind.Archived,
                ThreadSourceState.NotFound => ThreadStatusKind.Gone,
                _ => ThreadStatusKind.NotWatched
            };
            string origin = Texts.T(source switch
            {
                ThreadSourceState.Archived => "archive.sourceArchived",
                ThreadSourceState.NotFound => "archive.sourceMissing",
                _ => "archive.sourceActive"
            });
            string detail = captured is { } time
                ? Join(origin, T("captured", TimestampText.Detail(time)))
                : kind == ThreadStatusKind.LastKnown ? row?.StatusTip ?? T("loading") : origin;
            return kind switch
            {
                ThreadStatusKind.Archived => Passive(kind, "archive", T("archived"), detail),
                ThreadStatusKind.Gone => Passive(kind, "slash-circle", T("gone"), detail),
                ThreadStatusKind.LastKnown => Passive(kind, "circle", Texts.T("shell.lastKnownStatus"), detail),
                _ => Passive(kind, "circle", T("notWatched"), detail)
            };
        }

        ThreadStatusPresentation unpaused = PresentWatch(row);
        ThreadStatusPresentation status = paused
            ? new(ThreadStatusKind.Paused, ThreadStatusTone.Quiet, "pause", Texts.T("work.paused"),
                unpaused.IsProblem ? unpaused.NoteLine1 : T("pausedNote")) : unpaused;
        return status with { Tip = Join(status.NoteLine1, Endgame(row.Snapshot)) };
    }

    private static ThreadStatusPresentation PresentWatch(ThreadRow row)
    {
        ThreadSnapshot snapshot = row.Snapshot;
        ThreadWorkSnapshot? work = snapshot.Work;
        string saved = Saved(row);
        string? lastFailure = snapshot.LastCheckFailure is { } failure
            ? T("checkFailure", DiagnosticFailurePresentation.Line(failure, DiagnosticOperation.Thread)) : null;

        if (row.Activity == ThreadActivity.Checking && lastFailure != null)
            return Checking(Join(saved, lastFailure));

        // A legacy media failure is carried by HasBlockingError too. Keep its media wording
        // unless there is independent evidence of a failed check, capture or selection.
        if (snapshot.LastCheckFailure != null || snapshot.Content?.CaptureFailure != null || snapshot.Content?.SelectionFailure != null
            || row.HasBlockingError && row.MediaErrorCount == 0)
        {
            string note = lastFailure ?? row.IssueDetails.Split('\n', 2)[0].TrimEnd('\r');
            return new(ThreadStatusKind.CheckFailed, ThreadStatusTone.Error, WorkspaceIcons.SeverityError, T("checkFailed"),
                string.IsNullOrEmpty(note) ? T("checkFailureUnknown") : note);
        }
        if (work?.UnconfirmedTargets is > 0)
        {
            int files = work.UnconfirmedTargets;
            return new(ThreadStatusKind.ConfirmLocation, ThreadStatusTone.Warning, WorkspaceIcons.SeverityWarning,
                T("confirmLocation"), Count("locationFiles", files), CompactLabel: T("confirmFolder"));
        }
        if (row.WorkSeverity is WorkStatusSeverity.Error or WorkStatusSeverity.Attention || row.NeedsIntervention
            || work == null && row.MediaErrorCount > 0 || row.Activity == ThreadActivity.SourceUnavailable)
        {
            int failed = row.MediaErrorCount;
            return new(ThreadStatusKind.MediaFailed, ThreadStatusTone.Warning, WorkspaceIcons.SeverityWarning,
                failed > 0 ? Count("failed", failed) : T("attention"),
                failed > 0 ? Count("failedNote", failed, failed, row.SelectedMedia) : T("attentionNote"),
                CountLabel: failed > 0 ? failed.ToString(Texts.Culture) : null);
        }
        bool allSaved = row.SelectedMedia > 0 && row.MissingMedia == 0 && row.CompletedMedia >= row.SelectedMedia;
        bool stopped = work?.Intent == WorkIntent.Suppressed || row.Activity == ThreadActivity.Stopped;
        bool completed = work?.Intent == WorkIntent.Completed
            || (row.Activity == ThreadActivity.Finished || allSaved && row.Activity == ThreadActivity.Downloading)
                && (work?.Intent != WorkIntent.Watching || snapshot.NextCheckAtUtc == null);
        bool runout = work is { Intent: WorkIntent.Watching, Source: not ThreadSourceStateValue.Active }
            || work == null && row.SourceState != ThreadSourceState.Active;
        if (row.Activity == ThreadActivity.Checking) return Checking(saved);
        if (!allSaved && (row.Active > 0 || row.Activity == ThreadActivity.Downloading && (!row.IsWaitingOnly || row.Queued > 0)
            || row.MissingMedia > 0 && !row.IsWaitingOnly && !runout && !completed && !stopped))
        {
            string progress = Texts.Number(row.CompletedMedia) + " / " + Texts.Number(row.SelectedMedia);
            return new(ThreadStatusKind.Saving, ThreadStatusTone.Active, ProgressRing,
                T("saving", Texts.Number(row.CompletedMedia), Texts.Number(row.SelectedMedia)), Join(saved, row.Queued > 0 ? Count("queued", row.Queued) : null),
                CompactLabel: progress, CountLabel: progress,
                Progress: row.SelectedMedia > 0 ? (double)row.CompletedMedia / row.SelectedMedia : 0);
        }
        if (row.IsWaitingOnly)
        {
            int waiting = work?.WaitingMedia ?? 0;
            return new(ThreadStatusKind.Waiting, ThreadStatusTone.Active, "clock", Count("waiting", waiting),
                Join(saved, Count("waitingNote", waiting)), CountLabel: waiting.ToString(Texts.Culture));
        }
        if (stopped)
            return new(ThreadStatusKind.Stopped, ThreadStatusTone.Quiet, "square", T("stopped"), Join(T("stoppedNote"), saved));
        if (completed)
            return new(ThreadStatusKind.Completed, ThreadStatusTone.Quiet, WorkspaceIcons.Check, T("completed"), saved);
        if (runout)
            return new(ThreadStatusKind.Runout, ThreadStatusTone.Quiet, "circle", Count("ended", row.MissingMedia),
                Join(Texts.T(work?.Source == ThreadSourceStateValue.Archived || row.SourceState == ThreadSourceState.Archived
                    ? "work.sourceArchived" : "work.sourceEnded"), saved), CountLabel: row.MissingMedia.ToString(Texts.Culture));
        return new(ThreadStatusKind.Watching, ThreadStatusTone.Quiet, Dot, T("watching"), saved);

        static ThreadStatusPresentation Checking(string detail) =>
            new(ThreadStatusKind.Checking, ThreadStatusTone.Active, WorkspaceIcons.Refresh, T("checking"), detail);
    }

    internal static ThreadStatusMenuNote MenuNote(ThreadRow row, bool paused, DateTimeOffset now)
    {
        ThreadSnapshot snapshot = row.Snapshot;
        ThreadStatusPresentation underlying = PresentWatch(row);
        ThreadStatusPresentation shown = paused ? Present(row, true) : underlying;
        string? last = Relative(snapshot.LastCheckAtUtc);
        string? next = ThreadRow.FormatNextCheck(snapshot, paused, now).Length > 0
            ? Ahead(snapshot.NextCheckAtUtc) : null;
        string? retry = Ahead(row.EarliestRetry);
        string? deadline = snapshot.Work?.Deadline is { } limit
            ? limit.ToLocalTime().ToString("t", Texts.Culture) : null;
        string line1 = shown.NoteLine1;
        string? line2 = shown.Kind switch
        {
            ThreadStatusKind.Paused => Join(underlying.IsProblem ? T("pausedNote") : Saved(row), last is null ? null : T("lastCheck", last)),
            ThreadStatusKind.CheckFailed => next is null ? T("noAutomaticCheck") : T("nextAttempt", next),
            ThreadStatusKind.ConfirmLocation => T("confirmNote"),
            ThreadStatusKind.MediaFailed => string.IsNullOrEmpty(row.ActionGuidance) ? T("mediaGuidance") : row.ActionGuidance,
            ThreadStatusKind.Checking => Join(T("checkingNote"), last is null ? null : T("lastCheck", last)),
            ThreadStatusKind.Waiting => retry is null ? T("waitingForRetry") : T("nextRetry", retry),
            ThreadStatusKind.Stopped => T("noMoreChecks"),
            ThreadStatusKind.Completed => last is null ? T("finishedNote") : T("finishedWhen", last),
            ThreadStatusKind.Runout => deadline is null ? T("runoutNote") : T("retryUntil", deadline),
            _ => Join(last is null ? T("neverChecked") : T("checked", last), next is null ? null : T("next", next))
        };
        string exact = string.Join(Environment.NewLine, new[]
        {
            WithTime("lastCheck", snapshot.LastCheckAtUtc),
            next is null ? null : WithTime("next", snapshot.NextCheckAtUtc),
            paused ? null : WithTime("nextRetry", row.EarliestRetry),
            WithTime("retryUntil", snapshot.Work?.Deadline)
        }.Where(value => value != null));
        return new(line1, Join(line2, Endgame(snapshot)), exact.Length == 0 ? null : exact, underlying);

        string? Relative(DateTimeOffset? value) => value is { } time ? ReaderDateText.Relative(time, now) : null;
        string? Ahead(DateTimeOffset? value)
        {
            if (value is not { } time) return null;
            if (time <= now) return T("dueNow");
            (long count, string unit) = ReaderDateText.DurationParts(time - now);
            return T("in", Texts.T(unit, Math.Max(1, count)));
        }
        static string? WithTime(string key, DateTimeOffset? value) =>
            value is { } time ? T(key, TimestampText.Detail(time)) : null;
    }

    internal static ThreadStatusCommand Commands(ThreadStatusPresentation status, ThreadRow row,
        ThreadStatusCommand available)
    {
        if (row.IsHistorical) return ThreadStatusCommand.None;
        ThreadStatusCommand offered = ThreadStatusCommand.ShowInDownloads;
        if (status.Kind == ThreadStatusKind.Paused) offered |= ThreadStatusCommand.Resume;
        if (status.Kind is not (ThreadStatusKind.Paused or ThreadStatusKind.Stopped or ThreadStatusKind.Completed)
            && row.Snapshot.Work?.Intent is not (WorkIntent.Suppressed or WorkIntent.Completed)
            && row.Activity != ThreadActivity.Stopped)
            offered |= ThreadStatusCommand.Check;
        if (row.MissingMedia > 0 || row.MediaErrorCount > 0) offered |= ThreadStatusCommand.Retry;
        return offered & available;
    }

    internal static ThreadStatusPresentation Passive(ThreadStatusKind kind, string icon, string label, string tip) =>
        new(kind, ThreadStatusTone.Passive, icon, label, tip, Tip: tip);

    private static string Saved(ThreadRow row) => Count("saved", row.SelectedMedia, Texts.Number(row.CompletedMedia), Texts.Number(row.SelectedMedia));
    private static string? Endgame(ThreadSnapshot snapshot) => snapshot.Endgame is { } endgame
        ? Texts.T("status.catalogEndgame", endgame.ObservedAtUtc.ToLocalTime().ToString("t", Texts.Culture)) : null;
    private static string Join(string? first, string? second) =>
        string.IsNullOrEmpty(first) ? second ?? string.Empty : string.IsNullOrEmpty(second) ? first : first + " · " + second;
    private static string T(string key, params object?[] values) => Texts.T("reader.status." + key, values);
    private static string Count(string key, int count, params object?[] values) => Texts.Count("reader.status." + key, count, values);
}
