using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

/// <summary>Visual severity of a thread's durable work status so harmless waiting states are never styled as errors.</summary>
public enum WorkStatusSeverity { Normal, Waiting, Attention, Error }

public sealed record WorkStatusPresentation(string Status, string Progress, string Details, double Completion, bool CanRetry)
{
    public string ExceptionHint { get; init; } = string.Empty;
    public string IssueDetails { get; init; } = string.Empty;
    public string ContextDetails { get; init; } = string.Empty;
    /// <summary>The inspector offers a manual action for this status.</summary>
    public bool NeedsIntervention { get; init; }
    /// <summary>Files in this thread still need their storage drive confirmed.</summary>
    public bool NeedsLocationConfirmation { get; init; }
    /// <summary>At least one file is waiting for a scheduled automatic retry.</summary>
    public bool HasWaitingMedia { get; init; }
    public WorkStatusSeverity Severity { get; init; }
    /// <summary>Calm, plain-language guidance explaining what happened and what (if anything) to do next.</summary>
    public string ActionGuidance { get; init; } = string.Empty;
}

/// <summary>Passive, shared projection of authoritative work; displaying it never schedules work.</summary>
public static class WorkStatusFormatter
{
    internal static string? StorageConfirmationSummary(IEnumerable<ThreadWorkSnapshot> works)
    {
        long files = works.Where(work => work.Intent != WorkIntent.Suppressed).Sum(work => (long)work.UnconfirmedTargets);
        return files == 0 ? null : Texts.T("work.confirmLocationSummary", files);
    }

    public static WorkStatusPresentation Format(ThreadWorkSnapshot work, bool isPaused = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        HashSet<string>? previewCovered = null;
        foreach (MediaWork item in work.Media)
        {
            if (MeowChan.Storage.ArchivePreviewMedia.IsPreviewVariant(item.Variant) && item.Status != MediaWorkStatus.Excluded)
                (previewCovered ??= new HashSet<string>(StringComparer.Ordinal)).Add(item.MediaIdentifier);
        }
        MediaWork[] missing = work.Media
            .Where(item => item.Status != MediaWorkStatus.Succeeded
                && !item.RequiresTargetConfirmation
                && !(MeowChan.Storage.ArchivePreviewMedia.IsPreviewVariant(item.Variant) && item.Status == MediaWorkStatus.Excluded)
                && !(item.Status == MediaWorkStatus.Expired
                    && item.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing
                    && previewCovered != null && previewCovered.Contains(item.MediaIdentifier)))
            .OrderBy(item => StatusPriority(item.Status))
            .ToArray();
        bool capturePending = work.CapturePending && !work.ArchiveOnce;
        bool hasManualRetry = missing.Any(item => item.Status == MediaWorkStatus.NeedsIntervention);
        bool hasWaiting = missing.Any(item => item.Status == MediaWorkStatus.Waiting);
        bool hasExpired = missing.Any(item => item.Status == MediaWorkStatus.Expired);
        bool needsLocation = work.UnconfirmedTargets > 0;
        bool intervention = capturePending || hasManualRetry;
        string key = work.Intent switch
        {
            WorkIntent.Suppressed => "work.stopped",
            _ when needsLocation => "work.confirmLocation",
            WorkIntent.Completed => "work.completed",
            WorkIntent.Repairing => "work.repairing",
            _ when intervention => "work.intervention",
            _ when work.ArchiveOnce => "work.archiveOnce",
            _ when work.Source != ThreadSourceStateValue.Active => "work.runout",
            _ => "work.watching"
        };
        string status = Texts.T(key);
        if (isPaused && work.Intent is WorkIntent.Watching or WorkIntent.Repairing)
            status += " · " + Texts.T("work.paused");
        int totalMedia = work.ActiveMediaCount;
        string progress = Texts.T("work.saved", Texts.Number(work.SavedMedia), Texts.Number(totalMedia));
        List<string> details = new();
        List<string> exceptions = new();
        List<string> actionIssues = new();
        List<string> waitingIssues = new();
        List<string> unavailableIssues = new();
        List<string> context = new();
        if (work.Source != ThreadSourceStateValue.Active)
        {
            string source = Texts.T(work.Source == ThreadSourceStateValue.Archived ? "work.sourceArchived" : "work.sourceEnded");
            details.Add(source); context.Add(source);
        }
        if (work.HasArchivePreviewFallbacks)
        {
            string previewNotice = Texts.T(work.IsArchivedThumbnailsOnly ? "archive.thumbnailsOnly" : "archive.someThumbnailsOnly");
            details.Add(previewNotice);
            context.Add(previewNotice);
            progress += " · " + previewNotice;
        }
        if (needsLocation)
        {
            string location = Texts.T("work.unconfirmedFiles", work.UnconfirmedTargets);
            details.Add(location);
            actionIssues.Add(location);
        }
        foreach (var group in missing.GroupBy(item => (item.Status, Cause: ClassifyCause(item))))
        {
            string cause = FormatCause(group.Key.Cause);
            string state = group.Key.Status switch
            {
                MediaWorkStatus.Waiting => "work.waitingCount",
                MediaWorkStatus.NeedsIntervention => "work.interventionCount",
                MediaWorkStatus.Expired => "work.missingCount",
                MediaWorkStatus.Excluded => "work.excludedCount",
                _ => "work.pendingCount"
            };
            int groupSize = group.Count();
            string summary = Texts.Count(state, groupSize, groupSize, cause);
            progress += " · " + summary;
            if (group.Key.Status == MediaWorkStatus.NeedsIntervention)
            {
                exceptions.Add(summary);
                actionIssues.Add(summary);
            }
            else if (group.Key.Status == MediaWorkStatus.Waiting)
            {
                exceptions.Add(summary);
                waitingIssues.Add(summary);
            }
            else if (group.Key.Status == MediaWorkStatus.Expired)
            {
                exceptions.Add(summary);
                unavailableIssues.Add(summary);
            }
        }
        if (work.NextDueAt is DateTimeOffset due)
        {
            string retry = Texts.T("work.nextDue", TimestampText.Detail(due));
            details.Add(retry); context.Add(retry);
        }
        bool skipArchivedDeadline = work.Source == ThreadSourceStateValue.Archived
            && (work.HasArchivePreviewFallbacks || work.HasArchivedOriginalsMissing && !hasWaiting);
        if (work.Deadline is DateTimeOffset deadline && !skipArchivedDeadline)
        {
            string limit = Texts.T("work.deadline", TimestampText.Detail(deadline));
            details.Add(limit); context.Add(limit);
        }
        if (capturePending)
        {
            string capture = Texts.T("work.capturePending");
            details.Add(capture); actionIssues.Add(capture);
        }
        foreach (MediaWork item in missing.Take(5))
        {
            string name = string.IsNullOrWhiteSpace(item.OriginalFileName) ? Texts.T("work.unnamedMedia") : item.OriginalFileName;
            bool responseEnded = item.FailureReason == MediaWorkFailureReason.ResponseEnded;
            string cause = FormatCause(ClassifyCause(item));
            string detail = Texts.T("work.mediaDetail", name, cause, item.Attempts);
            details.Add(detail);
            List<string>? bucket = item.Status switch
            {
                MediaWorkStatus.NeedsIntervention => actionIssues,
                MediaWorkStatus.Waiting => waitingIssues,
                MediaWorkStatus.Expired => unavailableIssues,
                MediaWorkStatus.Ready when responseEnded || !string.IsNullOrWhiteSpace(item.Failure) => waitingIssues,
                _ => null
            };
            bucket?.Add(detail);
            if (!responseEnded && !string.IsNullOrWhiteSpace(item.Failure))
            {
                details.Add(item.Failure);
                bucket?.Add(item.Failure);
            }
            if (item.DueAt is DateTimeOffset mediaDue)
            {
                string retry = Texts.T("work.nextDue", TimestampText.Detail(mediaDue));
                if (mediaDue != work.NextDueAt) details.Add(retry);
                context.Add(retry);
            }
        }
        // Only the first five items are listed; say so instead of silently hiding the rest.
        if (missing.Length > 5) details.Add(Texts.T("work.moreItems", missing.Length - 5));
        List<string> issues = ComposeIssueDetails(actionIssues, waitingIssues, unavailableIssues);
        double completion = totalMedia == 0 ? 0 : 100d * work.SavedMedia / totalMedia;
        bool canRetry = work.Intent != WorkIntent.Suppressed && (needsLocation || missing.Any(item => item.CanRequestRetry));
        WorkStatusSeverity severity = work.Intent == WorkIntent.Suppressed
            ? WorkStatusSeverity.Normal
            : hasManualRetry ? WorkStatusSeverity.Error
            : needsLocation || capturePending || hasExpired ? WorkStatusSeverity.Attention
            : hasWaiting ? WorkStatusSeverity.Waiting
            : WorkStatusSeverity.Normal;
        string guidance = BuildActionGuidance(work.Intent, needsLocation, capturePending, missing, hasManualRetry, hasWaiting, hasExpired);
        return new WorkStatusPresentation(status, progress, string.Join(Environment.NewLine, details), completion, canRetry)
        {
            ExceptionHint = string.Join(" · ", exceptions),
            IssueDetails = string.Join(Environment.NewLine, issues),
            ContextDetails = string.Join(Environment.NewLine, context.Distinct()),
            NeedsIntervention = key is "work.intervention" or "work.confirmLocation",
            NeedsLocationConfirmation = needsLocation,
            HasWaitingMedia = hasWaiting,
            Severity = severity,
            ActionGuidance = guidance
        };
    }

    private static int StatusPriority(MediaWorkStatus status) => status switch
    {
        MediaWorkStatus.NeedsIntervention => 0,
        MediaWorkStatus.Waiting => 1,
        MediaWorkStatus.Expired => 2,
        MediaWorkStatus.Ready => 3,
        MediaWorkStatus.Excluded => 4,
        _ => 5
    };

    internal static (string Value, bool IsKey) ClassifyCause(MediaWork item)
    {
        if (item.RequiresTargetConfirmation || item.FailureReason == MediaWorkFailureReason.Storage) return ("failure.short.storage", true);
        if (item.Status == MediaWorkStatus.Excluded) return ("work.excludedCause", true);
        if (item.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing) return ("work.archivedOriginalMissing", true);
        if (item.FailureReason == MediaWorkFailureReason.SourceRemoved)
            return (item.HttpStatus == 410 ? "work.sourceRemovedGone" : "work.sourceRemoved", true);
        if (item.FailureReason == MediaWorkFailureReason.BrowserChallenge) return ("work.browserChallenge", true);
        if (item.HttpStatus is int code) return (code.ToString(CultureInfo.InvariantCulture), false);
        if (item.FailureReason == MediaWorkFailureReason.ResponseEnded) return ("work.responseEnded", true);
        if (item.Status == MediaWorkStatus.Ready && !item.HasFailure) return ("work.transferPending", true);
        if (item.Status == MediaWorkStatus.Waiting && !item.HasFailure) return ("work.waitingScheduled", true);
        return ("work.transferFailure", true);
    }

    internal static string FormatCause((string Value, bool IsKey) cause) =>
        cause.IsKey ? Texts.T(cause.Value) : cause.Value;

    private static List<string> ComposeIssueDetails(List<string> actionIssues, List<string> waitingIssues, List<string> unavailableIssues)
    {
        int buckets = (actionIssues.Count > 0 ? 1 : 0)
            + (waitingIssues.Count > 0 ? 1 : 0)
            + (unavailableIssues.Count > 0 ? 1 : 0);
        List<string> result = new();
        void Append(string headingKey, List<string> lines)
        {
            if (lines.Count == 0) return;
            if (buckets > 1)
            {
                if (result.Count > 0) result.Add(string.Empty);
                result.Add(Texts.T(headingKey) + ":");
            }
            foreach (string line in lines.Distinct()) result.Add(line);
        }
        Append("work.group.actionNeeded", actionIssues);
        Append("work.group.waiting", waitingIssues);
        Append("work.group.unavailable", unavailableIssues);
        return result;
    }

    private static string BuildActionGuidance(WorkIntent intent, bool needsLocation, bool capturePending,
        MediaWork[] missing, bool hasManualRetry, bool hasWaiting, bool hasExpired)
    {
        if (intent == WorkIntent.Suppressed) return string.Empty;
        if (needsLocation) return Texts.T("work.guidance.confirmLocation");
        if (capturePending) return Texts.T("work.guidance.capturePending");
        if (hasManualRetry)
        {
            MediaWork[] manual = missing.Where(item => item.Status == MediaWorkStatus.NeedsIntervention).ToArray();
            if (manual.Length > 0 && manual.All(item => item.HttpStatus == 404))
                return Texts.T("work.guidance.retryNotFound");
            if (manual.Any(item => item.HttpStatus == 429))
                return Texts.T("work.guidance.retryThrottled");
            if (manual.Any(item => item.HttpStatus == 403))
                return Texts.T("work.guidance.retryRefused");
            return Texts.T("work.guidance.retryManual");
        }
        if (hasWaiting)
        {
            MediaWork[] waiting = missing.Where(item => item.Status == MediaWorkStatus.Waiting).ToArray();
            return waiting.Length > 0 && waiting.All(item => item.HttpStatus == 429)
                ? Texts.T("work.guidance.waitingThrottled")
                : Texts.T("work.guidance.waitingAuto");
        }
        if (hasExpired)
        {
            MediaWork[] expired = missing.Where(item => item.Status == MediaWorkStatus.Expired).ToArray();
            if (expired.Length > 0 && expired.All(item => item.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing))
                return Texts.T("work.guidance.archivedOriginalMissing");
            if (expired.Any(item => item.FailureReason == MediaWorkFailureReason.SourceRemoved))
                return Texts.T("work.guidance.sourceRemoved");
            return Texts.T("work.guidance.expired");
        }
        return string.Empty;
    }
}
