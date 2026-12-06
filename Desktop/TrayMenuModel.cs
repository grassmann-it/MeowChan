using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Texts and icon of the tray entries that follow the session state (pause) as a plain model.</summary>
internal static class TrayMenuModel
{
    private const string Separator = " · ";
    internal const string BaseTooltip = "MeowChan";

    /// <summary>What a hidden window does after a clipboard import triggered from the tray.</summary>
    internal enum TrayClipboardAction
    {
        KeepHidden,
        RestoreToDownloads,
        RestoreCurrentPage
    }

    /// <summary>The raw counts of one tray clipboard import, kept so the outcome can be re-rendered in any language.</summary>
    internal readonly record struct TrayClipboardResult(int Added, int Duplicate, int Rejected, bool Failed,
        bool DisabledSourceOffered, bool OpenedOtherPage, bool Canceled)
    {
        internal bool HasCleanMatches => !Failed && !Canceled && !DisabledSourceOffered && !OpenedOtherPage
            && Rejected == 0 && (Added > 0 || Duplicate > 0);
    }

    /// <summary>A cancelled import keeps the window in the tray; an opened Booru/archive page shows it without leaving that page;
    /// a clean match keeps it hidden; everything else (empty, rejected, failed, disabled source) restores Downloads.</summary>
    internal static TrayClipboardAction DecideHiddenAction(TrayClipboardResult result)
    {
        if (result.Canceled) return TrayClipboardAction.KeepHidden;
        if (result.OpenedOtherPage) return TrayClipboardAction.RestoreCurrentPage;
        if (result.HasCleanMatches) return TrayClipboardAction.KeepHidden;
        return TrayClipboardAction.RestoreToDownloads;
    }

    /// <summary>The localized summary of a clean import ("2 added"), or null when the outcome is not a clean match.</summary>
    internal static string? FormatClipboardOutcome(TrayClipboardResult? result) =>
        result is { HasCleanMatches: true } clean ? CountPhrases.AdmissionSummary(clean.Added, clean.Duplicate, 0) : null;

    /// <summary>The clipboard entry keeps its catalog label; a clean outcome is appended to it.</summary>
    internal static string ClipboardHeader(string? outcome)
    {
        string label = CommandCatalog.Label("watch.import-clipboard");
        return string.IsNullOrWhiteSpace(outcome) ? label : label + Separator + outcome;
    }

    internal static string AppendStatus(string baseTooltip, string? status) =>
        string.IsNullOrWhiteSpace(status) ? baseTooltip : baseTooltip + Separator + status;

    /// <summary>The entry names the action it will perform, not the current state.</summary>
    internal static string PauseHeader(bool paused, string? shortcut = null)
    {
        string label = Texts.T(paused ? "action.resume" : "action.pause");
        return string.IsNullOrEmpty(shortcut) ? label : label + Separator + shortcut;
    }

    internal static string PauseIcon(bool paused) => CommandCatalog.IconForState("session.pause", paused ? "paused" : "running");

    internal static string UpdateIcon => CommandCatalog.Get("updates.check").Icon;

    internal static string UpdateHeader(string? version) => version == null ? string.Empty : Texts.T("updates.available", version);

    /// <summary>The tooltip says whether MeowChan is paused or how many downloads are running; otherwise it keeps its name.</summary>
    internal static string Tooltip(bool paused, int activeDownloads, string? extraStatus = null) =>
        AppendStatus(paused ? "MeowChan" + Separator + Texts.T("tray.tooltipPaused")
        : activeDownloads > 0 ? "MeowChan" + Separator + Texts.T("tray.tooltipActive", activeDownloads)
        : BaseTooltip, extraStatus);

    /// <summary>"Add URLs from clipboard" runs only on a restored, idle session (the same guard as the import itself): otherwise the entry says so
    /// instead of doing nothing.</summary>
    internal static bool ClipboardEnabled(bool restoreCompleted, bool importing, bool commandBusy) => restoreCompleted && !importing && !commandBusy;

    internal static bool PauseEnabled(bool restoreCompleted, bool editorBusy, bool pauseTransitioning) =>
        restoreCompleted && !editorBusy && !pauseTransitioning;
}
