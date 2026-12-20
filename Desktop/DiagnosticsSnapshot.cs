using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal enum DiagnosticTargetKind { Thread, Board }
internal sealed record DiagnosticTarget(DiagnosticTargetKind Kind, long WatchId);
internal enum DiagnosticKind { Information, Check, Media, Capture, Selection, PendingWork, Request, Storage, TransportFailure }
internal sealed record DiagnosticEntry(string Key, string Category, string Resource, string Summary,
    string Details, DiagnosticTarget? Target, string? DownloadTargetPath = null)
{
    public ResourceId? ResourceId { get; init; }
    public string SourceBoard => ResourceId is { Board: { Length: > 0 } board } id
        ? id.Source + " /" + board + "/" : SourceId ?? string.Empty;
    internal string? TransportSourceId { get; init; }
    internal string? SourceId => ResourceId?.Source ?? TransportSourceId;
    public string? OriginalFailureMessage { get; init; }
    public DiagnosticKind Kind { get; init; }
    public bool CheckAlso { get; init; }
    public bool NeedsStorageConfirmation { get; init; }
    public bool IsProblem => Kind is DiagnosticKind.Check or DiagnosticKind.Media or DiagnosticKind.Capture
        or DiagnosticKind.Selection or DiagnosticKind.Storage or DiagnosticKind.TransportFailure;
}

/// <summary>Current state only: no invented timestamps or history, and no URL-based action targets.</summary>
internal sealed record DiagnosticsSnapshot(long Queued, long Active, int Threads, int Boards,
    IReadOnlyList<DiagnosticEntry> Entries)
{
    internal static DiagnosticsSnapshot From(DesktopSessionView view, IReadOnlyList<MeowChan.Downloader.DownloadTargetWaitState>? targetWaits = null)
    {
        List<DiagnosticEntry> entries = new List<DiagnosticEntry>();
        foreach (MeowChan.Downloader.DownloadTargetWaitState waiting in targetWaits ?? Array.Empty<MeowChan.Downloader.DownloadTargetWaitState>())
        {
            string reason = Texts.T(waiting.Reason switch { "free-space-reserve" => "targets.freeSpace", "disk-full" => "targets.diskFull", _ => "targets.unavailable" });
            entries.Add(new DiagnosticEntry("target:" + waiting.Path, Texts.T("targets.category"), waiting.Path, reason,
                DiagnosticFailurePresentation.FormatStorage(waiting.Path, reason, waiting.NextCheckAt), null, waiting.Path) { Kind = DiagnosticKind.Storage });
        }
        if (view.StartupError is string startupError)
            entries.Add(new DiagnosticEntry("startup", Texts.T("diagnostics.session"), "MeowChan", startupError, startupError, null));
        foreach (string warning in view.Warnings.Distinct(StringComparer.Ordinal))
            entries.Add(new DiagnosticEntry("warning:" + warning, Texts.T("diagnostics.warning"), "MeowChan", warning, warning, null));
        foreach (DesktopThreadEntry thread in view.Threads)
        {
            ThreadSnapshot snapshot = thread.Snapshot;
            DiagnosticTarget target = new DiagnosticTarget(DiagnosticTargetKind.Thread, thread.WatchId);
            AddResource(entries, target, snapshot.Url, snapshot.Title, snapshot.RequestProgress, snapshot.LastCheckFailure, snapshot.Id);
            if (snapshot.Work is ThreadWorkSnapshot work && (work.MissingMedia > 0 || work.CapturePending))
            {
                WorkStatusPresentation status = WorkStatusFormatter.Format(work);
                HashSet<string>? previewCovered = null;
                foreach (var media in work.Media)
                    if (MeowChan.Storage.ArchivePreviewMedia.IsPreviewVariant(media.Variant) && media.Status != MeowChan.Persistence.MediaWorkStatus.Excluded)
                        (previewCovered ??= new HashSet<string>(StringComparer.Ordinal)).Add(media.MediaIdentifier);
                bool IsActiveProblemMedia(MeowChan.Persistence.MediaWork media)
                {
                    if (MeowChan.Storage.ArchivePreviewMedia.IsPreviewVariant(media.Variant) && media.Status == MeowChan.Persistence.MediaWorkStatus.Excluded)
                        return false;
                    if (media.Status == MeowChan.Persistence.MediaWorkStatus.Expired
                        && media.FailureReason == MeowChan.Persistence.MediaWorkFailureReason.ArchivedOriginalMissing
                        && previewCovered != null && previewCovered.Contains(media.MediaIdentifier))
                        return false;
                    return media.Status is MeowChan.Persistence.MediaWorkStatus.NeedsIntervention
                        or MeowChan.Persistence.MediaWorkStatus.Expired || media.HasFailure;
                }
                bool mediaProblem = work.Media.Any(IsActiveProblemMedia);
                DiagnosticKind kind = mediaProblem ? DiagnosticKind.Media
                    : work.CapturePending ? DiagnosticKind.Capture : DiagnosticKind.PendingWork;
                bool unconfirmedOnly = work.UnconfirmedTargets > 0 && !work.Media.Any(media => !media.RequiresTargetConfirmation && IsActiveProblemMedia(media));
                string category = unconfirmedOnly
                    ? Texts.T("work.confirmLocation")
                    : kind == DiagnosticKind.PendingWork
                        ? Texts.T("diagnostics.mediaWaiting")
                        : kind == DiagnosticKind.Capture
                            ? Texts.T("nav.archive")
                            : Texts.T("diagnostics.media");
                entries.Add(new DiagnosticEntry($"thread:{thread.WatchId}:work", category, snapshot.Title,
                    status.Status + " · " + status.Progress, DiagnosticFailurePresentation.WatchUrl(snapshot.Url) + Environment.NewLine + DiagnosticFailurePresentation.FormatWork(work, status.Details), target)
                {
                    ResourceId = snapshot.Id, Kind = kind, CheckAlso = work.CapturePending,
                    NeedsStorageConfirmation = work.Intent != MeowChan.Persistence.WorkIntent.Suppressed && work.UnconfirmedTargets > 0
                });
            }
            if (snapshot.Content?.CaptureFailure is FailureInfo capture)
                entries.Add(new DiagnosticEntry($"thread:{thread.WatchId}:capture", Texts.T("nav.archive"), snapshot.Title,
                    FailureSummary(capture, DiagnosticOperation.Capture), DiagnosticFailurePresentation.WatchUrl(snapshot.Url) + Environment.NewLine + DiagnosticFailurePresentation.Format(capture, DiagnosticOperation.Capture), target)
                    { ResourceId = snapshot.Id, Kind = DiagnosticKind.Capture, OriginalFailureMessage = capture.Message });
            if (snapshot.Content?.SelectionFailure is FailureInfo selection)
                entries.Add(new DiagnosticEntry($"thread:{thread.WatchId}:selection", Texts.T("nav.rules"), snapshot.Title,
                    FailureSummary(selection, DiagnosticOperation.Selection), DiagnosticFailurePresentation.WatchUrl(snapshot.Url) + Environment.NewLine + DiagnosticFailurePresentation.Format(selection, DiagnosticOperation.Selection), target)
                    { ResourceId = snapshot.Id, Kind = DiagnosticKind.Selection, OriginalFailureMessage = selection.Message });
            List<KeyValuePair<string, FailureInfo>>? archivedNotFoundFailures = null;
            foreach (KeyValuePair<string, FailureInfo> failure in snapshot.MediaFailures.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (snapshot.SourceState == MeowChan.Interfaces.ThreadSourceState.Archived
                    && failure.Value.HttpStatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
                {
                    (archivedNotFoundFailures ??= new()).Add(failure);
                    continue;
                }
                string details = DiagnosticFailurePresentation.WatchUrl(snapshot.Url) + Environment.NewLine
                    + Texts.T("diagnostics.observed.mediaItem") + ": " + failure.Key + Environment.NewLine
                    + DiagnosticFailurePresentation.Format(failure.Value, DiagnosticOperation.Media);
                entries.Add(new DiagnosticEntry($"thread:{thread.WatchId}:media:{failure.Key}", Texts.T("diagnostics.media"),
                    snapshot.Title, FailureSummary(failure.Value, DiagnosticOperation.Media), details, target)
                    { ResourceId = snapshot.Id, Kind = DiagnosticKind.Media, OriginalFailureMessage = failure.Value.Message });
            }
            if (archivedNotFoundFailures is { Count: > 0 })
            {
                string summary = Texts.T("diagnostics.archivedOriginalMissingSummary", archivedNotFoundFailures.Count);
                List<string> detailLines =
                [
                    DiagnosticFailurePresentation.WatchUrl(snapshot.Url),
                    Texts.T("diagnostics.observed.archivedOriginalMissing")
                ];
                foreach (KeyValuePair<string, FailureInfo> item in archivedNotFoundFailures.Take(5))
                    detailLines.Add(Texts.T("diagnostics.observed.mediaItem") + ": " + item.Key);
                if (archivedNotFoundFailures.Count > 5)
                    detailLines.Add(Texts.T("work.moreItems", archivedNotFoundFailures.Count - 5));
                entries.Add(new DiagnosticEntry($"thread:{thread.WatchId}:media:archived-404", Texts.T("diagnostics.media"),
                    snapshot.Title, summary, string.Join(Environment.NewLine, detailLines), target)
                { ResourceId = snapshot.Id, Kind = DiagnosticKind.Media });
            }
        }
        foreach (DesktopBoardEntry board in view.Boards)
            AddResource(entries, new DiagnosticTarget(DiagnosticTargetKind.Board, board.WatchId), board.Snapshot.Url,
                board.HostName + " /" + board.Snapshot.Id.Board + "/", board.Snapshot.RequestProgress, board.Snapshot.LastCheckFailure, board.Snapshot.Id);
        return new DiagnosticsSnapshot(view.Threads.Sum(thread => (long)thread.Snapshot.Downloads.Queued),
            view.Threads.Sum(thread => (long)thread.Snapshot.Downloads.Active), view.Threads.Count, view.Boards.Count,
            // Redact display and search text. Keys, action targets and source snapshots stay unchanged.
            Array.AsReadOnly(entries.Select(entry => entry with
            {
                Resource = DesktopLog.RedactText(entry.Resource),
                Summary = DesktopLog.RedactText(entry.Summary),
                Details = DesktopLog.RedactText(entry.Details),
                OriginalFailureMessage = entry.OriginalFailureMessage is string message ? DesktopLog.RedactText(message) : null
            }).ToArray()));
    }

    internal static bool ContainsTarget(DesktopSessionView view, DiagnosticTarget target) => target.Kind switch
    {
        DiagnosticTargetKind.Thread => view.Threads.Any(thread => thread.WatchId == target.WatchId),
        DiagnosticTargetKind.Board => view.Boards.Any(board => board.WatchId == target.WatchId),
        _ => false
    };

    private static string FailureSummary(FailureInfo failure, DiagnosticOperation operation) =>
        DiagnosticFailurePresentation.Summary(failure, operation);

    private static void AddResource(List<DiagnosticEntry> entries, DiagnosticTarget target, string url,
        string title, Http.RequestPolicyProgress? progress, FailureInfo? failure, ResourceId id)
    {
        string key = target.Kind + ":" + target.WatchId;
        DiagnosticOperation operation = target.Kind == DiagnosticTargetKind.Thread
            ? DiagnosticOperation.Thread : DiagnosticOperation.Board;
        if (failure != null)
            entries.Add(new DiagnosticEntry(key + ":check", Texts.T("diagnostics.check"), title, FailureSummary(failure, operation),
                DiagnosticFailurePresentation.WatchUrl(url) + Environment.NewLine + DiagnosticFailurePresentation.Format(failure, operation, progress), target)
                { ResourceId = id, Kind = DiagnosticKind.Check, OriginalFailureMessage = failure.Message });
        if (RequestStatus.Format(progress) is string status)
            entries.Add(new DiagnosticEntry(key + ":request", Texts.T("diagnostics.request"), title, status,
                DiagnosticFailurePresentation.WatchUrl(url) + Environment.NewLine + DiagnosticFailurePresentation.FormatRequest(operation, progress!, status), target) { ResourceId = id, Kind = DiagnosticKind.Request });
    }
}
