using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan.Desktop;

/// <summary>Passive binding state. Its owner applies snapshots on the desktop dispatcher.</summary>
public sealed class ThreadRow : INotifyPropertyChanged, IDisposable
{
    private bool _disposed;
    private bool _isPaused;
    private bool _presentedPaused;
    private string? _presentationLanguage;
    // Initialize replaces this immutable list even when reloading the same language.
    private IReadOnlyList<LanguageInfo>? _presentationLanguages;

    public long WatchId { get; }
    /// <summary>Display-only row from the last session's cache. Never in the handle maps, never a command target.</summary>
    public bool IsHistorical { get; private set; }

    internal static ThreadRow CreateHistorical(StartupPreviewRow cached, int index)
    {
        ThreadSnapshot snapshot = new(new ResourceId(cached.Source, cached.Board, cached.ThreadId), cached.Url, cached.Title,
            string.Empty, ThreadActivity.Pending, ThreadSourceState.Active, null, cached.KnownMedia, cached.CompletedMedia,
            new Dictionary<string, FailureInfo>(), null, default);
        ThreadRow row = new(new DesktopThreadEntry(-(long)index - 1, snapshot, cached.Source, cached.Board)) { IsHistorical = true };
        // Honest placeholders: the cache holds no live state, so none is shown.
        row.ThreadId = cached.ThreadId.Length == 0 ? "—" : cached.ThreadId; row.ThreadNumber = null;
        row.Status = row.CompactStatus = Texts.T("shell.lastKnownStatus");
        row.Progress = Texts.T("progress.mediaOf", cached.CompletedMedia, cached.KnownMedia);
        row.Completion = cached.KnownMedia == 0 ? 0 : 100d * cached.CompletedMedia / cached.KnownMedia;
        row.ErrorDetails = row.IssueDetails = row.ContextDetails = row.ExceptionHint = string.Empty;
        return row;
    }
    public ThreadSnapshot Snapshot { get; private set; }
    public string Url => Snapshot.Url;
    public string DownloadDirectory => Snapshot.DownloadDirectory;
    public int KnownMedia => Snapshot.KnownMedia;
    public int CompletedMedia => Snapshot.Work?.SavedMedia ?? Snapshot.CompletedMedia;
    public int SelectedMedia => Snapshot.Work?.Media.Count ?? Snapshot.SelectedMedia;
    public int ExcludedMedia => Snapshot.Content?.ExcludedMedia ?? 0;
    public int MissingMedia => Snapshot.Work?.MissingMedia ?? Math.Max(0, SelectedMedia - CompletedMedia);
    public int MediaErrorCount => Snapshot.Work?.Media.Count(item => item.Status is MeowChan.Persistence.MediaWorkStatus.NeedsIntervention or MeowChan.Persistence.MediaWorkStatus.Expired)
        ?? Snapshot.MediaFailures.Count;
    public string MissingMediaText => Texts.Count("work.missingAndErrors", MediaErrorCount, MissingMedia, MediaErrorCount);
    public DateTimeOffset? EarliestRetry => Snapshot.Work?.NextDueAt;
    public string EarliestRetryText => EarliestRetry?.ToLocalTime().ToString("g", Texts.Culture) ?? "—";
    public string ExceptionHint { get; private set; } = string.Empty;
    public bool HasExceptionHint => ExceptionHint.Length > 0;
    public ThreadActivity Activity => Snapshot.Activity;
    public ThreadSourceState SourceState => Snapshot.SourceState;
    public string HostName { get; private set; } = string.Empty;
    public string BoardName { get; private set; } = string.Empty;
    public string BoardLabel => "/" + Snapshot.Id.Board + "/";
    public string SourceBoard => HostName + " " + BoardLabel;
    public string ThreadId { get; private set; } = string.Empty;
    public long? ThreadNumber { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Status { get; private set; } = string.Empty;
    // Row-only projection: never use this in the authoritative detail/status column.
    public string CompactStatus { get; private set; } = string.Empty;
    // The shell sets this while the Status column is visible: the same words twice in one row only cost room
    // for the real addition (hint, pause, cooldown). The text stays in tooltip and accessible name.
    private bool _statusColumnVisible;
    internal bool StatusColumnVisible
    {
        get => _statusColumnVisible;
        set
        {
            if (_statusColumnVisible == value) return;
            _statusColumnVisible = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowCompactStatus)));
        }
    }
    public bool ShowCompactStatus => !(_statusColumnVisible && CompactStatus == Status);
    /// <summary>The next step for this row is the retry command (the generic "needs a retry" state).</summary>
    public bool NeedsIntervention { get; private set; }
    public bool IsHighPriority { get; private set; }
    public string PriorityDescription => IsHighPriority
        ? Texts.T("priority.rowDescription") : string.Empty;
    /// <summary>The arrow's tooltip and name: what the priority means, and that a click restores normal priority.</summary>
    public string PriorityActionDescription => IsHighPriority
        ? Texts.T("priority.rowDescription") + "\n" + Texts.T("priority.rowRestore") : string.Empty;

    // Authoritative host projection only; do not optimistically change on click.
    internal void ApplyUserPriority(bool high)
    {
        if (IsHighPriority == high) return;
        IsHighPriority = high;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsHighPriority)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PriorityDescription)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PriorityActionDescription)));
    }

    public string CompactDetails => string.Join(Environment.NewLine,
        new[] { CompactStatus, EndgameDetails, SavedProgress, ErrorDetails }.Where(value => !string.IsNullOrEmpty(value)));
    public string Progress { get; private set; } = string.Empty;
    public string SavedProgress => Texts.T("work.saved", CompletedMedia, SelectedMedia);
    public string IssueDetails { get; private set; } = string.Empty;
    public string ContextDetails { get; private set; } = string.Empty;
    public string ErrorDetails { get; private set; } = string.Empty;
    public bool CanRetryMedia { get; private set; }
    public string StatusDetails => string.Join(Environment.NewLine,
        new[] { Status, EndgameDetails, ErrorDetails }.Where(value => !string.IsNullOrEmpty(value)));
    private string? EndgameDetails => !_isPaused && Snapshot.Endgame is { } endgame
        ? Texts.T("status.catalogEndgameDetails", endgame.LastPage, endgame.ObservedAtUtc.ToLocalTime().ToString("g", Texts.Culture))
        : null;
    public double Completion { get; private set; }
    public int Queued { get; private set; }
    public int Active { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ThreadRow(DesktopThreadEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        WatchId = entry.WatchId;
        Snapshot = entry.Snapshot;
        UpdateSnapshot(entry);
    }

    public void UpdateSnapshot(DesktopThreadEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_disposed)
        {
            return;
        }

        if (entry.WatchId != WatchId)
            throw new ArgumentException("A row cannot be rebound to another watch lifetime.", nameof(entry));
        ThreadSnapshot snapshot = entry.Snapshot;
        bool unchanged = _presentationLanguage == Texts.Language
            && ReferenceEquals(_presentationLanguages, Texts.Languages)
            && _presentedPaused == _isPaused
            && HostName == entry.HostName && BoardName == entry.BoardName
            && SameSnapshot(Snapshot, snapshot);
        // Keep the latest immutable capture even when its presentation is unchanged.
        Snapshot = snapshot;
        if (unchanged)
        {
            RefreshNextCheck(DateTimeOffset.UtcNow);
            return;
        }
        _presentationLanguage = Texts.Language;
        _presentationLanguages = Texts.Languages;
        _presentedPaused = _isPaused;
        HostName = entry.HostName;
        BoardName = entry.BoardName;
        ThreadId = snapshot.Id.Thread ?? string.Empty;
        ThreadNumber = long.TryParse(ThreadId, NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : null;
        Title = snapshot.Title;
        string activity = snapshot.Activity switch
        {
            ThreadActivity.Pending => Texts.T("status.pending"),
            ThreadActivity.Checking => Texts.T("status.checking"),
            ThreadActivity.Downloading => Texts.T("status.downloading"),
            ThreadActivity.Finished => Texts.T("status.finished"),
            ThreadActivity.NoMedia => Texts.T("status.noMedia"),
            ThreadActivity.Error => Texts.T("status.error"),
            ThreadActivity.NotFound => Texts.T("status.notFound"),
            ThreadActivity.Stopped => Texts.T("status.stopped"),
            ThreadActivity.SourceUnavailable => Texts.T("status.sourceUnavailable"),
            _ => Texts.T("status.unknown")
        };
        string? request = RequestStatus.Format(snapshot.RequestProgress);
        if (request != null && request != activity)
        {
            activity += " · " + request;
        }

        // One failure, one wording: the row carries the same headline Downloads details, Diagnostics and Sources use.
        string? checkHeadline = snapshot.LastCheckFailure is FailureInfo checkFailure
            ? DiagnosticFailurePresentation.Headline(checkFailure, DiagnosticOperation.Thread) : null;
        if (checkHeadline != null)
        {
            activity = Texts.T("status.checkFailed", activity) + " · " + checkHeadline;
        }

        Status = snapshot.SourceState switch
        {
            ThreadSourceState.Archived => Texts.T("status.archived", activity),
            ThreadSourceState.NotFound => Texts.T("status.unavailable", activity),
            _ => activity
        };
        Completion = snapshot.SelectedMedia == 0 ? 0 : 100d * snapshot.CompletedMedia / snapshot.SelectedMedia;
        Progress = Texts.T("progress.media", CompletedMedia, SelectedMedia, Completion);
        ExceptionHint = snapshot.MediaFailures.Count > 0 ? Texts.Count("work.errorSummary", snapshot.MediaFailures.Count) : string.Empty;
        if (snapshot.Content?.ExcludedMedia > 0)
            Progress += " · " + Texts.T("progress.excluded", snapshot.Content.ExcludedMedia);
        Queued = snapshot.Downloads.Queued;
        Active = snapshot.Downloads.Active;
        string[] allMediaErrors = snapshot.MediaFailures.Values
            .Select(mediaFailure => DiagnosticFailurePresentation.Line(mediaFailure, DiagnosticOperation.Media)).Distinct().ToArray();
        string[] mediaErrors = allMediaErrors.Take(5).ToArray();
        ErrorDetails = string.Join(Environment.NewLine, allMediaErrors.Length > 5 ? mediaErrors.Append(Texts.T("work.moreItems", allMediaErrors.Length - 5)) : mediaErrors);
        if (snapshot.LastCheckFailure is FailureInfo failure)
        {
            string inspector = DiagnosticFailurePresentation.Inspector(failure, DiagnosticOperation.Thread);
            ErrorDetails = string.IsNullOrEmpty(ErrorDetails) ? inspector : inspector + Environment.NewLine + ErrorDetails;
        }
        if (snapshot.Content?.CaptureFailure is FailureInfo captureFailure)
            ErrorDetails += (ErrorDetails.Length == 0 ? string.Empty : Environment.NewLine) + Texts.T("nav.archive") + ": " + DiagnosticFailurePresentation.Line(captureFailure, DiagnosticOperation.Capture);
        if (snapshot.Content?.SelectionFailure is FailureInfo selectionFailure)
            ErrorDetails += (ErrorDetails.Length == 0 ? string.Empty : Environment.NewLine) + Texts.T("nav.rules") + ": " + DiagnosticFailurePresentation.Line(selectionFailure, DiagnosticOperation.Selection);

        IssueDetails = ErrorDetails;
        ContextDetails = string.Empty;
        NeedsIntervention = false;
        CanRetryMedia = false;
        if (snapshot.Work is ThreadWorkSnapshot work)
        {
            WorkStatusPresentation presentation = WorkStatusFormatter.Format(work, _isPaused);
            NeedsIntervention = presentation.NeedsIntervention;
            CanRetryMedia = presentation.CanRetry;
            Status = presentation.Status;
            IssueDetails = string.Join(Environment.NewLine, new[] { presentation.IssueDetails, ErrorDetails }.Where(value => !string.IsNullOrEmpty(value)));
            ContextDetails = presentation.ContextDetails;
            ExceptionHint = presentation.ExceptionHint;
            Progress = presentation.Status + " · " + presentation.Progress;
            if (snapshot.Content?.ExcludedMedia > 0)
                Progress += " · " + Texts.T("progress.excluded", snapshot.Content.ExcludedMedia);
            Completion = presentation.Completion;
            ErrorDetails = string.Join(Environment.NewLine, new[] { presentation.Details, ErrorDetails }.Where(value => !string.IsNullOrEmpty(value)));
        }
        // Only the generic intervention label is redundant with a quantified hint.
        // Other lifecycle states (and pause) must survive even alongside exceptions.
        bool genericIntervention = Snapshot.Work is { Intent: MeowChan.Persistence.WorkIntent.Watching } currentWork
            && (!currentWork.ArchiveOnce && currentWork.CapturePending || currentWork.Media.Any(item => item.Status == MeowChan.Persistence.MediaWorkStatus.NeedsIntervention));
        CompactStatus = HasExceptionHint
            ? genericIntervention
                ? ExceptionHint + (_isPaused ? " · " + Texts.T("work.paused") : string.Empty)
                : Status + " · " + ExceptionHint
            : Status;
        // Durable media work does not erase the current check failure. Keep the
        // full failure in details and the lifecycle cue in the compact surface.
        if (snapshot.Work != null && snapshot.LastCheckFailure != null)
            CompactStatus = Texts.T("status.checkFailed", CompactStatus) + " · " + checkHeadline;
        if (snapshot.Work == null && _isPaused
            && snapshot.Activity is not (ThreadActivity.Stopped or ThreadActivity.Finished or ThreadActivity.NotFound))
            CompactStatus += " · " + Texts.T("work.paused");
        if (Snapshot.Endgame is { } endgame && EndgameDetails is { } endgameDetails)
        {
            string label = Texts.T("status.catalogEndgame", endgame.ObservedAtUtc.ToLocalTime().ToString("t", Texts.Culture));
            Status = label + " · " + Status;
            CompactStatus = label + " · " + CompactStatus;
            ContextDetails = ContextDetails.Length == 0 ? endgameDetails : ContextDetails + Environment.NewLine + endgameDetails;
        }
        NextCheckText = FormatNextCheck(Snapshot, _isPaused, DateTimeOffset.UtcNow);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>"Next check in …" while the watch waits for its next automatic check; empty otherwise.</summary>
    public string NextCheckText { get; private set; } = string.Empty;

    /// <summary>The status cell's tooltip: the status details and, while waiting, the time to the next automatic check.</summary>
    public string StatusTip => NextCheckText.Length == 0 ? StatusDetails : StatusDetails + Environment.NewLine + NextCheckText;

    /// <summary>
    /// Recomputes <see cref="NextCheckText"/> for <paramref name="now"/>. The shell calls this from one timer that runs
    /// only while the downloads list is on screen; it raises a change only when the shown text changes.
    /// </summary>
    internal bool RefreshNextCheck(DateTimeOffset now)
    {
        if (_disposed || IsHistorical) return false;
        string text = FormatNextCheck(Snapshot, _isPaused, now);
        if (text == NextCheckText) return false;
        NextCheckText = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NextCheckText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusTip)));
        return true;
    }

    internal static string FormatNextCheck(ThreadSnapshot snapshot, bool paused, DateTimeOffset now)
    {
        if (paused || snapshot.NextCheckAtUtc is not { } next || snapshot.SourceState != ThreadSourceState.Active
            || snapshot.Activity is ThreadActivity.Checking or ThreadActivity.Stopped or ThreadActivity.SourceUnavailable)
            return string.Empty;
        TimeSpan remaining = next - now;
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        return remaining < TimeSpan.FromMinutes(1)
            ? Texts.T("thread.nextCheckSeconds", (int)Math.Ceiling(remaining.TotalSeconds))
            : Texts.T("thread.nextCheckMinutes", (int)Math.Ceiling(remaining.TotalMinutes));
    }

    private static bool SameSnapshot(ThreadSnapshot previous, ThreadSnapshot current) =>
        ReferenceEquals(previous, current) ||
        previous.Id == current.Id && previous.Url == current.Url && previous.Title == current.Title
        && previous.DownloadDirectory == current.DownloadDirectory && previous.Activity == current.Activity
        && previous.SourceState == current.SourceState && previous.RequestProgress == current.RequestProgress
        && previous.KnownMedia == current.KnownMedia && previous.CompletedMedia == current.CompletedMedia
        && previous.LastCheckFailure == current.LastCheckFailure && previous.Downloads == current.Downloads
        && previous.Content == current.Content && previous.Endgame == current.Endgame
        && previous.NextCheckAtUtc == current.NextCheckAtUtc
        && (ReferenceEquals(previous.MediaFailures, current.MediaFailures)
            || previous.MediaFailures.SequenceEqual(current.MediaFailures))
        && SameWork(previous.Work, current.Work);

    private static bool SameWork(ThreadWorkSnapshot? previous, ThreadWorkSnapshot? current) =>
        ReferenceEquals(previous, current) || previous != null && current != null
        && previous.Url == current.Url && previous.Intent == current.Intent && previous.Source == current.Source
        && previous.EndObservedAt == current.EndObservedAt && previous.CapturePending == current.CapturePending
        && previous.ArchiveOnce == current.ArchiveOnce
        && (ReferenceEquals(previous.Media, current.Media) || previous.Media.SequenceEqual(current.Media));

    public void SetPaused(bool isPaused)
    {
        if (_disposed || _isPaused == isPaused) return;
        _isPaused = isPaused;
        UpdateSnapshot(new DesktopThreadEntry(WatchId, Snapshot, HostName, BoardName));
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
