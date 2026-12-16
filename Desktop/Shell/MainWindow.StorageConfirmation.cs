using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan;

// Downloads offers the confirmation in the "⋯" menu beside Add (all waiting threads, their count in the label) and in the
// thread list's context menu (the selection). There is no row under the URL field: a running check shows in the footer's
// state text, its result arrives as a toast, and it can be canceled from the same menu entry or from the progress toast.
// Status › Diagnostics keeps its own button and status line.
public partial class MainWindow
{
    private const string ConfirmStorageIcon = "folder-check";
    private const string CancelStorageIcon = "x";
    // A check that is still running after this delay offers its cancel as a toast; a quick one ends with the result alone.
    private static readonly TimeSpan StorageProgressToastDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan StorageProgressToastDuration = TimeSpan.FromSeconds(30);

    private readonly MenuItem _confirmStorageItem = new();
    private string? _confirmStorageItemIcon;
    private bool _confirmingStorage;
    private StorageConfirmationResult? _storageResult;
    private bool _storageCanceled;
    private bool _cancelingAutomaticStorage;
    // Set only while the check itself runs (after the dialog): the token the menu entry and the progress toast cancel.
    private CancellationTokenSource? _storageCheck;
    private (int Done, int Total)? _storageProgress;
    private IDisposable? _storageProgressDelay;
    private FeedbackToastContent? _storageProgressToast;
    private SessionFeedback? _storageConfirmationBannerEntry;
    private string? _storageConfirmationBannerKey;

    /// <summary>Test seam: the threads that wait for a confirmed download folder (URL and generation) instead of the session's.</summary>
    internal Func<IReadOnlyDictionary<string, long>>? StorageCandidatesForTests { get; set; }
    /// <summary>Test seam: selects the scope to confirm or returns null to simulate dialog cancellation.</summary>
    internal Func<IReadOnlyDictionary<string, long>, IReadOnlyDictionary<string, long>, Task<IReadOnlyDictionary<string, long>?>>? ConfirmStorageScopeForTests { get; set; }
    /// <summary>Test seam: runs the storage confirmation step instead of the live session registry.</summary>
    internal Func<DownloadRootBinding, IReadOnlyDictionary<string, long>, IProgress<(int Done, int Total)>?, CancellationToken, Task<StorageConfirmationResult>>? ConfirmStorageRunForTests { get; set; }

    internal MenuItem ConfirmStorageMenuItem => _confirmStorageItem;

    // Threads whose stored files still wait for a confirmed download folder, with the generation the confirmation is bound to.
    private Dictionary<string, long> StorageCandidates()
    {
        if (StorageCandidatesForTests is { } probe) return new Dictionary<string, long>(probe(), StringComparer.Ordinal);
        Dictionary<string, long> candidates = new(StringComparer.Ordinal);
        if (!_restoreCompleted) return candidates;
        foreach (ThreadWorkSnapshot work in _session.GetThreadWorkSnapshots())
            if (work.Intent != WorkIntent.Suppressed && work.HasStorageCandidates) candidates[work.Url] = work.Media[0].Generation;
        return candidates;
    }

    private static string StorageResultText(StorageConfirmationResult result) =>
        Texts.T("work.storageResult", result.Adopted, result.Missing, result.Scheduled, result.Downloaded, result.Unresolved);

    private (int Done, int Total)? StorageProgress => _storageCheck != null ? _storageProgress
        : _restoreCompleted ? _session.AutomaticStorageProgress : null;

    internal static string StorageProgressText((int Done, int Total) count) =>
        Texts.T("work.storageChecking") + " " + Texts.T("footer.statistics.progress", count.Done, count.Total);

    private string? StorageCheckStatus => StorageProgress is { } count
        ? StorageProgressText(count)
        : _storageCheck != null ? Texts.T("work.storageChecking") : null;

    private void InitializeStorageConfirmation()
    {
        AutomationProperties.SetAutomationId(_confirmStorageItem, "DownloadsConfirmStorage");
        ToolTip.SetShowOnDisabled(_confirmStorageItem, true);
        _confirmStorageItem.Click += OnConfirmStorageMenuClick;
    }

    private void RefreshStorageConfirmation()
    {
        Dictionary<string, long> candidates = StorageCandidates();
        int affected = candidates.Count;
        string? checking = StorageCheckStatus;
        bool cancelable = checking != null && !_cancelingAutomaticStorage && _storageCheck is not { IsCancellationRequested: true };
        string? result = _storageCanceled ? Texts.T("archive.localCheck.canceled")
            : _storageResult is { } last ? StorageResultText(last) : null;
        _diagnosticsPage?.ShowStorageConfirmation(affected > 0, affected > 0 && !WorkspaceCommandBusy && !_confirmingStorage,
            checking ?? result, cancelable);
        PresentConfirmStorageItem(affected, checking, cancelable, result);
        SyncPendingStorageConfirmationBanner(candidates);
    }

    private long StorageConfirmationTargetCount(IReadOnlyDictionary<string, long> candidates)
    {
        if (candidates.Count == 0) return 0;
        if (StorageCandidatesForTests != null) return candidates.Count;
        return _session.GetThreadWorkSnapshots()
            .Where(work => work.Intent != WorkIntent.Suppressed)
            .Sum(work => (long)work.UnconfirmedTargets);
    }

    private static string StorageConfirmationKey(IReadOnlyDictionary<string, long> candidates, long targetCount) =>
        "storage-confirm:" + targetCount + ":" + string.Join("|", candidates
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}#{pair.Value}"));

    internal void ShowPendingStorageConfirmationNotice()
    {
        Dictionary<string, long> candidates = StorageCandidates();
        long targetCount = StorageConfirmationTargetCount(candidates);
        if (targetCount == 0)
        {
            ClearPendingStorageConfirmationBanner();
            return;
        }
        PublishPendingStorageConfirmationBanner(candidates, targetCount);
    }

    private void SyncPendingStorageConfirmationBanner(IReadOnlyDictionary<string, long> candidates)
    {
        if (_storageConfirmationBannerEntry is not { } previous) return;
        long targetCount = StorageConfirmationTargetCount(candidates);
        if (targetCount == 0)
        {
            ClearPendingStorageConfirmationBanner();
            return;
        }
        if (!IsBannerOccurrence(previous)) return;
        string nextKey = StorageConfirmationKey(candidates, targetCount);
        if (string.Equals(_storageConfirmationBannerKey, nextKey, StringComparison.Ordinal)) return;
        PublishPendingStorageConfirmationBanner(candidates, targetCount);
    }

    private void ClearPendingStorageConfirmationBanner()
    {
        SessionFeedback? previous = _storageConfirmationBannerEntry;
        _storageConfirmationBannerEntry = null;
        _storageConfirmationBannerKey = null;
        if (previous != null) WithdrawBannerNotice(previous);
    }

    private void PublishPendingStorageConfirmationBanner(IReadOnlyDictionary<string, long> candidates, long targetCount)
    {
        string key = StorageConfirmationKey(candidates, targetCount);
        if (_storageConfirmationBannerEntry is { } previous
            && !string.Equals(_storageConfirmationBannerKey, key, StringComparison.Ordinal))
            WithdrawBannerNotice(previous);
        Dictionary<string, long> offered = new(candidates, StringComparer.Ordinal);
        string summary = Texts.T("work.confirmLocationSummary", targetCount);
        _storageConfirmationBannerKey = key;
        ShowNotificationCore(Texts.T("work.confirmLocation"), summary, NotificationType.Warning,
            context: null, operation: "downloads.confirmLocation", faultKey: key,
            actions: [new(() => Texts.T("work.adoptStorage"), () => ConfirmStorageAsync(Array.Empty<string>(), boundCandidates: offered))],
            isStillValid: () => StorageConfirmationTargetCount(StorageCandidates()) > 0);
        _storageConfirmationBannerEntry = _bannerNotices.LastOrDefault(notice =>
            notice.Entry.Operation == "downloads.confirmLocation" && notice.Entry.FaultKey == key)?.Entry;
    }

    // With nothing waiting the entry stays in its place, disabled, and says so; while a check runs it is the cancel entry.
    private void PresentConfirmStorageItem(int affected, string? checking, bool cancelable, string? lastResult)
    {
        bool running = checking != null;
        string label = running ? Texts.T("work.storageCancel")
            : affected > 0 ? Texts.T("work.confirmLocation") + " (" + affected + ")" : Texts.T("work.confirmLocation");
        string hint = checking ?? Texts.T(affected > 0 ? "work.adoptStorage" : "work.storageNothing");
        if (!running && lastResult != null) hint += Environment.NewLine + lastResult;
        string icon = running ? CancelStorageIcon : ConfirmStorageIcon;
        if (_confirmStorageItemIcon != icon)
        {
            _confirmStorageItemIcon = icon;
            _confirmStorageItem.Icon = CommandBindings.NamedIcon(icon);
        }
        _confirmStorageItem.Header = label;
        _confirmStorageItem.IsEnabled = running ? cancelable && !_isClosing
            : affected > 0 && _restoreCompleted && !_isClosing && !WorkspaceCommandBusy && !_confirmingStorage;
        ToolTip.SetTip(_confirmStorageItem, hint);
        AutomationProperties.SetName(_confirmStorageItem, label);
        AutomationProperties.SetHelpText(_confirmStorageItem, hint);
    }

    private void OnConfirmStorageMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_storageCheck != null || StorageProgress != null)
        {
            OpenActions.Start(CancelStorageCheckAsync, "downloads.cancelStorageCheck");
            return;
        }
        // Let the menu close and return focus to its owner before the dialog opens.
        Dispatcher.UIThread.Post(() => OpenActions.Start(
            () => ConfirmStorageAsync(SelectedThreads().Select(row => row.Url), preferAll: true), "downloads.confirmLocation"),
            DispatcherPriority.Input);
    }

    private async Task CancelStorageCheckAsync()
    {
        if (_isClosing) return;
        if (_storageCheck is { } check)
        {
            if (check.IsCancellationRequested) return;
            Task canceled = check.CancelAsync();
            RefreshStorageConfirmation();
            await canceled;
            return;
        }
        if (_cancelingAutomaticStorage || StorageProgress == null) return;
        _cancelingAutomaticStorage = true;
        RefreshStorageConfirmation();
        try
        {
            await _session.CancelAutomaticStorageCheckAsync();
            if (_storageCheck == null) _storageCanceled = true;
        }
        finally
        {
            _cancelingAutomaticStorage = false;
            if (!_isClosing)
            {
                RefreshStorageConfirmation();
                RefreshWorkspaceStatusText();
            }
        }
    }

    private void BeginStorageCheck(CancellationTokenSource check)
    {
        _storageCheck = check;
        _storageProgress = null;
        _storageResult = null;
        _storageCanceled = false;
        _storageProgressDelay = DispatcherTimer.RunOnce(ShowStorageProgressToast, StorageProgressToastDelay);
        RefreshStorageConfirmation();
        RefreshWorkspaceStatusText();
    }

    private void EndStorageCheck()
    {
        _storageCheck = null;
        _storageProgress = null;
        _storageProgressDelay?.Dispose();
        _storageProgressDelay = null;
        FeedbackToastContent? toast = _storageProgressToast;
        _storageProgressToast = null;
        if (_isClosing) return;
        if (toast != null) WorkspaceToasts.Close(toast);
        RefreshWorkspaceStatusText();
    }

    private void ShowStorageProgressToast()
    {
        _storageProgressDelay = null;
        if (_isClosing || _storageCheck is not { IsCancellationRequested: false } check) return;
        FeedbackToastContent? content = null;
        content = ShowTransientActionNotification(() => (Texts.T("work.confirmLocation"), StorageCheckStatus ?? Texts.T("work.storageChecking")),
            StorageProgressToastDuration,
            [
                new FeedbackToastAction(() => Texts.T("action.cancel"),
                    () => ReferenceEquals(_storageCheck, check) ? CancelStorageCheckAsync() : Task.CompletedTask, CancelStorageIcon)
            ], () =>
            {
                if (ReferenceEquals(_storageProgressToast, content)) _storageProgressToast = null;
            }, operation: "downloads.confirmLocation.progress");
        _storageProgressToast = content;
    }

    // The Diagnostics segment shows a finished result in its own status line; everywhere else the toast is the result.
    private void ReportStorageCheck(StorageConfirmationResult? result)
    {
        string title = Texts.T("work.confirmLocation");
        if (result != null)
        {
            if (!DiagnosticsSegmentShown)
                ShowNotification(title, StorageResultText(result),
                    result.Unresolved == 0 ? NotificationType.Success : NotificationType.Warning, operation: "downloads.confirmLocation");
            return;
        }
        ShowNotification(title, Texts.T("archive.localCheck.canceled"), NotificationType.Information, operation: "downloads.confirmLocation");
    }

    /// <summary>
    /// Asks for the scope and runs the check. <paramref name="preferAll"/> preselects all waiting threads (the "⋯" entry names
    /// their count); otherwise the selected ones are preselected when there are any.
    /// </summary>
    private async Task ConfirmStorageAsync(IEnumerable<string> selectedUrls, bool preferAll = false,
        IReadOnlyDictionary<string, long>? boundCandidates = null)
    {
        if (_isClosing || !_restoreCompleted || WorkspaceCommandBusy || _confirmingStorage) return;
        Dictionary<string, long> all = StorageCandidates();
        if (boundCandidates != null)
        {
            all = all.Where(pair => boundCandidates.TryGetValue(pair.Key, out long generation) && generation == pair.Value)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            if (all.Count == 0)
            {
                SyncPendingStorageConfirmationBanner(StorageCandidates());
                return;
            }
        }
        if (all.Count == 0) return;
        Dictionary<string, long> selected = selectedUrls.Distinct(StringComparer.Ordinal).Where(all.ContainsKey)
            .ToDictionary(url => url, url => all[url], StringComparer.Ordinal);
        string path = _config.CanonicalDownloadPath;
        bool finished = false;
        _confirmingStorage = true;
        try
        {
            RefreshStorageConfirmation();
            var root = await Task.Run(() => DownloadRootBinding.Capture(path));
            if (root == null) throw new DriveNotFoundException();
            if (_isClosing) return;
            IReadOnlyDictionary<string, long> scope;
            if (ConfirmStorageScopeForTests is { } chooseScope)
            {
                IReadOnlyDictionary<string, long>? chosen = await chooseScope(all, selected);
                if (chosen == null || _isClosing) return;
                scope = chosen;
            }
            else
            {
                var dialog = DialogWindow.Create(Texts.T("work.confirmLocation"), DialogSize.S, modal: true, heightToContent: true);
                var choices = new StackPanel { Spacing = 8 };
                choices.Children.Add(new TextBlock { Text = Texts.T("work.storagePrompt", root.Path), TextWrapping = TextWrapping.Wrap });
                bool selectionFirst = selected.Count > 0 && !preferAll;
                var selection = new RadioButton { Content = Texts.T("work.storageSelected", selected.Count),
                    GroupName = "storageScope", IsEnabled = selected.Count > 0, IsChecked = selectionFirst };
                choices.Children.Add(selection);
                choices.Children.Add(new RadioButton { Content = Texts.T("work.storageAll", all.Count),
                    GroupName = "storageScope", IsChecked = !selectionFirst });
                var confirm = new Button { Content = Texts.T("work.confirmLocation"), Classes = { "primary" } };
                var cancel = new Button { Content = Texts.T("action.cancel") };
                // Without a header the frame already leaves one inset below the title bar: a body margin of its own doubled it to 32.
                DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(choices), DialogFooter.Build(confirm, [cancel])), modal: true);
                confirm.Click += (_, _) => dialog.Close(true);
                cancel.Click += (_, _) => dialog.Close(false);
                // Cancel takes the initial focus, so a stray Enter never starts a check unnoticed.
                dialog.Opened += (_, _) => cancel.Focus();
                DialogEscape.Attach(dialog, close: () => dialog.Close(false));
                if (!await dialog.ShowDialog<bool>(this) || _isClosing) return;
                scope = selection.IsChecked == true ? selected : all;
            }
            using CancellationTokenSource check = new();
            BeginStorageCheck(check);
            try
            {
                var progress = new Progress<(int Done, int Total)>(value =>
                {
                    if (_isClosing || !ReferenceEquals(_storageCheck, check)) return;
                    _storageProgress = value;
                    RefreshStorageConfirmation();
                    RefreshWorkspaceStatusText();
                });
                _storageResult = ConfirmStorageRunForTests is { } runForTests
                    ? await runForTests(root, scope, progress, check.Token)
                    : await _session.ConfirmStorageAsync(root, scope, progress, check.Token);
                finished = true;
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested)
            {
                _storageCanceled = true;
                finished = true;
            }
            finally { EndStorageCheck(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Storage confirmation failed");
            if (!_isClosing) ShowNotification(Texts.T("work.confirmLocation"), Texts.T("work.storageFailed", path), NotificationType.Error, operation: "downloads.confirmLocation");
        }
        finally
        {
            _confirmingStorage = false;
            if (!_isClosing) RefreshStorageConfirmation();
        }
        if (finished && !_isClosing) ReportStorageCheck(_storageResult);
    }
}
