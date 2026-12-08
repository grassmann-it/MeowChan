using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan;

public partial class MainWindow
{
    private readonly HashSet<long> _mediaRetryCommands = new();
    private readonly Dictionary<string, RetryTargetProbeCursor> _retryTargetProbePositions = new(StringComparer.Ordinal);
    private long? _inspectorRetryWatch;
    private bool _massRetryConfirming;
    internal Func<MassRetryPlan, Task<bool>>? ConfirmMassRetryForTests { get; set; }

    private Task<bool> ConfirmMassRetryAsync(MassRetryPlan plan) =>
        ConfirmMassRetryForTests != null
            ? ConfirmMassRetryForTests(plan)
            : DialogPrompt.ConfirmAsync(this, plan.Title(), plan.Message(), plan.ConfirmLabel(),
                Texts.T("action.cancel"), danger: false, automationId: "MassRetryConfirm");

    private void OnRetryMissingMediaClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem && (!ReferenceEquals(sender, InspectorRetryMenu) || SelectedThreads().Length > 1))
            OpenActions.Start(() => CheckDownloadSelectionAsync(false, retry: true), "media.retry-selection");
        else if (ReferenceEquals(sender, InspectorMediaRetryButton) && IsDownloadsWatcherTab)
            OpenActions.Start(() => RetryDownloadsWatcherProblemsAsync(), "media.retry");
        else if (_inspectorRetryWatch is { } watch)
            OpenActions.Start(() => RetryInspectorThreadMediaAsync(watch), "media.retry-inspector");
    }

    private async Task RetryInspectorThreadMediaAsync(long watch, MediaWork? selectedFile = null)
    {
        if (!_restoreCompleted || WorkspaceCommandBusy || !_mediaRetryCommands.Add(watch)) return;
        try
        {
            while (_sessionRowsApplied is { } pending) await pending.Task;
            if (WorkspaceCommandBusy || GetWorkspaceSelection() is not ThreadRow row
                || row.WatchId != watch || !row.CanRetryMedia
                || (selectedFile != null && !CanRetryInspectorFile(row, selectedFile))) return;

            RefreshMediaRetryControls();
            int accepted = await RetryMissingMediaWithTargetConfirmationAsync(watch, selectedFile);
            ShowNotification(Texts.T("notification.session"), accepted == 0 ? Texts.T(RetryNoneKey(new[] { watch }))
                : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", accepted),
                accepted == 0 ? NotificationType.Warning : NotificationType.Success, context: watch.ToString(), operation: "media.retry");
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), DescribeMediaRetryFailure(exception), NotificationType.Error,
                context: watch.ToString(), operation: "media.retry");
        }
        finally
        {
            _mediaRetryCommands.Remove(watch);
            if (!_isClosing) RefreshWorkspace();
        }
    }

    private static string DescribeMediaRetryFailure(Exception failure)
    {
        Serilog.Log.Warning("Could not schedule the media retry ({FailureType}).", failure.GetType().Name);
        return Texts.T("work.retryFailed");
    }

    private const int MaximumRetryTargetProbeGroups = 8;

    private async Task<int> RetryMissingMediaWithTargetConfirmationAsync(long watch, MediaWork? selectedFile = null)
    {
        MediaWork[] ReadJournal() => _session.Projection.View.Threads.FirstOrDefault(entry => entry.WatchId == watch)?
            .Snapshot.Work?.Media.ToArray() ?? [];
        MediaWork[] journal = ReadJournal();
        Dictionary<MediaWork, string>? confirmed = await ConfirmJournalRetryTargetsAsync(journal, ReadJournal, selectedFile);
        return _isClosing || confirmed == null ? 0
            : await _session.RetryMissingMediaAsync(watch, selectedFile?.MediaIdentifier, confirmed, selectedFile);
    }

    private ThreadWorkSnapshot? FindCompletedTargetIntervention(string url) => string.IsNullOrEmpty(url) ? null
        : _session.GetThreadWorkSnapshots().FirstOrDefault(work => work.Url == url && work.Intent == WorkIntent.Completed
            && work.Media.Any(media => media.RequiresTargetConfirmation));

    private async Task RetryCompletedTargetInterventionAsync(string url)
    {
        if (FindCompletedTargetIntervention(url) is not { } work) return;
        try
        {
            MediaWork[] journal = work.Media.ToArray();
            var confirmed = await ConfirmJournalRetryTargetsAsync(journal,
                () => FindCompletedTargetIntervention(url)?.Media.ToArray() ?? Array.Empty<MediaWork>());
            if (_isClosing || confirmed is not { Count: > 0 }) return;
            int accepted = await _session.RetryCompletedMediaAsync(url, confirmedTargets: confirmed);
            ShowNotification(Texts.T("notification.session"), accepted == 0 ? Texts.T("work.retryNoneUnavailable")
                : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", accepted),
                accepted == 0 ? NotificationType.Warning : NotificationType.Success, context: url, operation: "media.retry");
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), DescribeMediaRetryFailure(exception), NotificationType.Error,
                context: url, operation: "media.retry");
        }
    }

    private Task<Dictionary<MediaWork, string>?> ConfirmJournalRetryTargetsAsync(MediaWork[] journal,
        Func<MediaWork[]> readJournal, MediaWork? selectedFile = null)
    {
        MediaWork[] pending = journal.Where(media => media.RequiresTargetConfirmation && (selectedFile == null || media == selectedFile)).ToArray();
        RetryTargetProbeCursor? cursor = null;
        if (selectedFile == null && journal.FirstOrDefault() is { } row)
        {
            if (pending.Length > MaximumRetryTargetProbeGroups)
            {
                if (!_retryTargetProbePositions.TryGetValue(row.ResourceUrl, out cursor))
                    _retryTargetProbePositions.Add(row.ResourceUrl, cursor = new());
            }
            else _retryTargetProbePositions.Remove(row.ResourceUrl);
        }
        return ConfirmRetryTargetsAsync(pending, directory => Task.Run(() => DownloadVolumeIdentity.Read(directory)),
            directory => DialogPrompt.ConfirmAsync(this, Texts.T("work.retryTargetTitle"),
                Texts.T("work.retryTargetHint", directory), Texts.T("work.retryTargetConfirm"), Texts.T("action.cancel"), danger: false),
            () => _isClosing, readJournal, journal, cursor);
    }

    internal sealed class RetryTargetProbeCursor
    {
        internal string? LastDirectory { get; set; }
    }

    // A historical journal can contain arbitrarily many unresolved roots. Never turn one click into
    // an unbounded native-volume/device scan or an unbounded series of modal prompts.
    internal static async Task<Dictionary<MediaWork, string>?> ConfirmRetryTargetsAsync(MediaWork[] pending,
        Func<string, Task<string?>> readVolume, Func<string, Task<bool>> confirm, Func<bool> closing,
        Func<MediaWork[]> readJournal, MediaWork[] expectedJournal, RetryTargetProbeCursor? cursor = null)
    {
        var groups = pending.GroupBy(media => Path.GetDirectoryName(media.DestinationPath)!)
            .OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
        string? previous = cursor?.LastDirectory;
        int start = previous == null || groups.Length <= MaximumRetryTargetProbeGroups ? 0
            : Math.Max(0, Array.FindIndex(groups, group => StringComparer.Ordinal.Compare(group.Key, previous) > 0));
        string? lastProbed = null;
        Dictionary<MediaWork, string> confirmed = new();
        foreach (var group in groups.Skip(start).Take(MaximumRetryTargetProbeGroups))
        {
            lastProbed = group.Key;
            string? volume = await readVolume(group.Key);
            if (closing()) return null;
            if (volume == null) continue;
            if (await confirm(group.Key))
                foreach (MediaWork media in group) confirmed.Add(media, volume);
        }
        // The prompt may outlive the projected journal row. Queue admission also fences each exact row;
        // this precheck prevents knowingly offering confirmations captured for a superseded generation.
        if (closing() || !readJournal().SequenceEqual(expectedJournal)) return null;
        // Advance even when the entire page was unavailable or declined. After the last page,
        // the next attempt wraps around so earlier folders can be retried if their drives return.
        if (cursor != null && groups.Length > MaximumRetryTargetProbeGroups) cursor.LastDirectory = lastProbed;
        return confirmed;
    }

    private void RefreshMediaRetryControls()
    {
        if (_sessionRowsApplying) return;
        _inspectorRetryWatch = GetWorkspaceSelection() is ThreadRow { CanRetryMedia: true } row ? row.WatchId : null;
        bool enabled = _restoreCompleted && !WorkspaceCommandBusy && _inspectorRetryWatch is { } watch
            && !_mediaRetryCommands.Contains(watch);
        if (!IsDownloadsWatcherTab && InspectorMediaRetryButton.IsEnabled != enabled) InspectorMediaRetryButton.IsEnabled = enabled;
        bool menuEnabled = enabled || (_restoreCompleted && !WorkspaceCommandBusy && DownloadsTabs.SelectedIndex == 0
            && SelectedThreads().Any(thread => thread.CanRetryMedia && !_mediaRetryCommands.Contains(thread.WatchId)));
        if (InspectorRetryMenu.IsEnabled != menuEnabled) InspectorRetryMenu.IsEnabled = menuEnabled;
        if (InspectorRetryAction.IsEnabled != menuEnabled) InspectorRetryAction.IsEnabled = menuEnabled;
    }
}
