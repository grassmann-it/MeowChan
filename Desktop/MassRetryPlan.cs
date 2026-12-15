using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal enum MassRetryKind { Downloads, Diagnostics }

/// <summary>
/// Concrete scope and effect summary shown before a mass retry starts so users see how many threads or
/// diagnostic targets will be re-queued, what stays untouched, and whether global pause or drive confirmation applies.
/// </summary>
internal sealed record MassRetryPlan(
    MassRetryKind Kind,
    int TargetCount,
    int ConfirmThreshold,
    bool IsPaused,
    int MediaToRetry = 0,
    int UnconfirmedFiles = 0,
    int UnconfirmedThreads = 0,
    int AlreadySaved = 0,
    int AlreadyQueued = 0,
    int Excluded = 0,
    int TotalMedia = 0,
    int ThreadTargets = 0,
    int BoardTargets = 0,
    int CheckTargets = 0,
    int MediaTargets = 0)
{
    internal int EffectiveThreshold => Math.Clamp(ConfirmThreshold,
        Config.BulkRetryConfirmTargetsMinimum, Config.BulkRetryConfirmTargetsMaximum);

    internal bool RequiresConfirmation => TargetCount >= EffectiveThreshold;

    internal static MassRetryPlan ForDownloads(IEnumerable<ThreadWorkSnapshot?> works, bool isPaused, int confirmThreshold)
    {
        ArgumentNullException.ThrowIfNull(works);
        ThreadWorkSnapshot[] snapshots = works.Where(work => work != null).Cast<ThreadWorkSnapshot>().ToArray();
        DownloadScopeSummary scope = DownloadScopeSummary.Compute(snapshots);
        int unconfirmedFiles = 0, unconfirmedThreads = 0, actionableThreads = 0;
        foreach (ThreadWorkSnapshot work in snapshots)
        {
            if (work.Intent == WorkIntent.Suppressed) continue;
            int unconfirmed = work.UnconfirmedTargets;
            if (unconfirmed > 0)
            {
                unconfirmedFiles += unconfirmed;
                unconfirmedThreads++;
            }
            if (unconfirmed > 0 || work.Media.Any(item => item.CanRequestRetry))
                actionableThreads++;
        }
        return new MassRetryPlan(
            Kind: MassRetryKind.Downloads,
            TargetCount: actionableThreads,
            ConfirmThreshold: confirmThreshold,
            IsPaused: isPaused,
            MediaToRetry: scope.Retriable,
            UnconfirmedFiles: unconfirmedFiles,
            UnconfirmedThreads: unconfirmedThreads,
            AlreadySaved: scope.Saved,
            AlreadyQueued: scope.AlreadyQueued,
            Excluded: scope.Excluded,
            TotalMedia: scope.Media);
    }

    internal static MassRetryPlan ForDiagnostics(IReadOnlyList<DiagnosticRetryTarget> scope, bool isPaused, int confirmThreshold)
    {
        ArgumentNullException.ThrowIfNull(scope);
        int threads = 0, boards = 0, checks = 0, media = 0;
        foreach (DiagnosticRetryTarget item in scope)
        {
            if (item.Target.Kind == DiagnosticTargetKind.Board) boards++;
            else threads++;
            if (item.Check) checks++;
            if (item.Media) media++;
        }
        return new MassRetryPlan(
            Kind: MassRetryKind.Diagnostics,
            TargetCount: scope.Count,
            ConfirmThreshold: confirmThreshold,
            IsPaused: isPaused,
            ThreadTargets: threads,
            BoardTargets: boards,
            CheckTargets: checks,
            MediaTargets: media);
    }

    internal string Title() => Texts.T("work.massRetry.title");

    internal string ConfirmLabel() => Texts.T("work.massRetry.confirm", TargetCount);

    internal string Message()
    {
        List<string> lines = new();
        if (Kind == MassRetryKind.Downloads)
        {
            lines.Add(Texts.T("work.massRetry.downloadsScope", TargetCount, MediaToRetry));
            lines.Add(Texts.T("work.massRetry.downloadsUntouched", AlreadySaved, TotalMedia, AlreadyQueued, Excluded));
            if (UnconfirmedFiles > 0)
                lines.Add(Texts.T("work.massRetry.downloadsUnconfirmed", UnconfirmedThreads, UnconfirmedFiles));
            if (IsPaused)
                lines.Add(Texts.T("work.massRetry.downloadsPaused"));
        }
        else
        {
            lines.Add(Texts.T("work.massRetry.diagnosticsScope", TargetCount, ThreadTargets, BoardTargets, CheckTargets, MediaTargets));
            lines.Add(Texts.T("work.massRetry.diagnosticsUntouched"));
            if (IsPaused)
                lines.Add(Texts.T("work.massRetry.diagnosticsPaused"));
        }
        return string.Join(Environment.NewLine + Environment.NewLine, lines);
    }
}
