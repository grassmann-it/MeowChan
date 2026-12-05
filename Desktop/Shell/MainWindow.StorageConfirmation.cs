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
    // Set only while the check itself runs (after the dialog): the token the menu entry and the progress toast cancel.
    private CancellationTokenSource? _storageCheck;
    private int _storageChecked;
    private int _storageCheckTotal;
    private IDisposable? _storageProgressDelay;
    private FeedbackToastContent? _storageProgressToast;

    /// <summary>Test seam: the threads that wait for a confirmed download folder (URL and generation) instead of the session's.</summary>
    internal Func<IReadOnlyDictionary<string, long>>? StorageCandidatesForTests { get; set; }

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

    /// <summary>The footer's state text while a check runs ("Checking storage… 12/87"); null otherwise.</summary>
    private string? StorageCheckStatus => _storageCheck == null ? null
        : _storageChecked > 0 && _storageCheckTotal > 0
            ? Texts.T("work.storageChecking") + " " + _storageChecked + "/" + _storageCheckTotal
            : Texts.T("work.storageChecking");

    private void InitializeStorageConfirmation()
    {
        AutomationProperties.SetAutomationId(_confirmStorageItem, "DownloadsConfirmStorage");
        ToolTip.SetShowOnDisabled(_confirmStorageItem, true);
        _confirmStorageItem.Click += OnConfirmStorageMenuClick;
    }

    private void RefreshStorageConfirmation()
    {
        int affected = StorageCandidates().Count;
        string? result = _storageResult is { } last ? StorageResultText(last) : null;
        _diagnosticsPage?.ShowStorageConfirmation(affected > 0, affected > 0 && !WorkspaceCommandBusy && !_confirmingStorage,
            _confirmingStorage ? Texts.T("work.storageChecking") : result);
        PresentConfirmStorageItem(affected, result);
    }

    // With nothing waiting the entry stays in its place, disabled, and says so; while a check runs it is the cancel entry.
    private void PresentConfirmStorageItem(int affected, string? lastResult)
    {
        bool running = _storageCheck != null;
        string label = running ? Texts.T("work.storageCancel")
            : affected > 0 ? Texts.T("work.confirmLocation") + " (" + affected + ")" : Texts.T("work.confirmLocation");
        string hint = running ? StorageCheckStatus ?? Texts.T("work.storageChecking")
            : Texts.T(affected > 0 ? "work.adoptStorage" : "work.storageNothing");
        if (!running && lastResult != null) hint += Environment.NewLine + lastResult;
        string icon = running ? CancelStorageIcon : ConfirmStorageIcon;
        if (_confirmStorageItemIcon != icon)
        {
            _confirmStorageItemIcon = icon;
            _confirmStorageItem.Icon = CommandBindings.NamedIcon(icon);
        }
        _confirmStorageItem.Header = label;
        _confirmStorageItem.IsEnabled = running ? _storageCheck is { IsCancellationRequested: false }
            : affected > 0 && _restoreCompleted && !_isClosing && !WorkspaceCommandBusy && !_confirmingStorage;
        ToolTip.SetTip(_confirmStorageItem, hint);
        AutomationProperties.SetName(_confirmStorageItem, label);
        AutomationProperties.SetHelpText(_confirmStorageItem, hint);
    }

    private void OnConfirmStorageMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_storageCheck != null) { CancelStorageCheck(); return; }
        // Let the menu close and return focus to its owner before the dialog opens.
        Dispatcher.UIThread.Post(() => OpenActions.Start(
            () => ConfirmStorageAsync(SelectedThreads().Select(row => row.Url), preferAll: true), "downloads.confirmLocation"),
            DispatcherPriority.Input);
    }

    private void CancelStorageCheck()
    {
        if (_storageCheck is not { IsCancellationRequested: false } check) return;
        check.Cancel();
        if (!_isClosing) RefreshStorageConfirmation();
    }

    private void BeginStorageCheck(CancellationTokenSource check, int total)
    {
        _storageCheck = check;
        _storageChecked = 0;
        _storageCheckTotal = total;
        _storageProgressDelay = DispatcherTimer.RunOnce(ShowStorageProgressToast, StorageProgressToastDelay);
        RefreshStorageConfirmation();
        RefreshWorkspaceStatusText();
    }

    private void EndStorageCheck()
    {
        _storageCheck = null;
        _storageProgressDelay?.Dispose();
        _storageProgressDelay = null;
        FeedbackToastContent? toast = _storageProgressToast;
        _storageProgressToast = null;
        if (_isClosing) return;
        if (toast != null) _notificationManager.Close(toast);
        RefreshWorkspaceStatusText();
    }

    private void ShowStorageProgressToast()
    {
        _storageProgressDelay = null;
        if (_isClosing || _storageCheck is not { IsCancellationRequested: false } check) return;
        FeedbackToastContent? content = null;
        content = ShowTransientActionNotification(Texts.T("work.confirmLocation"), Texts.T("work.storageChecking"),
            StorageProgressToastDuration,
            [
                new FeedbackToastAction(Texts.T("action.cancel"), () =>
                {
                    if (ReferenceEquals(_storageCheck, check)) CancelStorageCheck();
                    return Task.CompletedTask;
                }, CancelStorageIcon)
            ], () =>
            {
                if (ReferenceEquals(_storageProgressToast, content)) _storageProgressToast = null;
            });
        _storageProgressToast = content;
    }

    // The Diagnostics segment shows a finished result in its own status line; everywhere else the toast is the result.
    private void ReportStorageCheck(StorageConfirmationResult? result, int total)
    {
        string title = Texts.T("work.confirmLocation");
        if (result is { Canceled: false })
        {
            if (!DiagnosticsSegmentShown)
                ShowNotification(title, StorageResultText(result),
                    result.Unresolved == 0 ? NotificationType.Success : NotificationType.Information, operation: "downloads.confirmLocation");
            return;
        }
        string message = Texts.T("work.storageCanceled", result?.CheckedThreads ?? 0, total);
        if (result is { CheckedThreads: > 0 }) message += Environment.NewLine + StorageResultText(result);
        ShowNotification(title, message, NotificationType.Information, operation: "downloads.confirmLocation");
    }

    /// <summary>
    /// Asks for the scope and runs the check. <paramref name="preferAll"/> preselects all waiting threads (the "⋯" entry names
    /// their count); otherwise the selected ones are preselected when there are any.
    /// </summary>
    private async Task ConfirmStorageAsync(IEnumerable<string> selectedUrls, bool preferAll = false)
    {
        if (_isClosing || !_restoreCompleted || WorkspaceCommandBusy || _confirmingStorage) return;
        Dictionary<string, long> all = StorageCandidates();
        if (all.Count == 0) return;
        Dictionary<string, long> selected = selectedUrls.Distinct(StringComparer.Ordinal).Where(all.ContainsKey)
            .ToDictionary(url => url, url => all[url], StringComparer.Ordinal);
        string path = _config.CanonicalDownloadPath;
        StorageConfirmationResult? result = null;
        bool finished = false;
        int total = 0;
        _confirmingStorage = true;
        try
        {
            RefreshStorageConfirmation();
            var root = await Task.Run(() => DownloadRootBinding.Capture(path));
            if (root == null) throw new DriveNotFoundException();
            if (_isClosing) return;
            var dialog = DialogWindow.Create(Texts.T("work.confirmLocation"), DialogSize.S, modal: true, heightToContent: true);
            var choices = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            choices.Children.Add(new TextBlock { Text = Texts.T("work.storagePrompt", root.Path), TextWrapping = TextWrapping.Wrap });
            bool selectionFirst = selected.Count > 0 && !preferAll;
            var selection = new RadioButton { Content = Texts.T("work.storageSelected", selected.Count),
                GroupName = "storageScope", IsEnabled = selected.Count > 0, IsChecked = selectionFirst };
            choices.Children.Add(selection);
            choices.Children.Add(new RadioButton { Content = Texts.T("work.storageAll", all.Count),
                GroupName = "storageScope", IsChecked = !selectionFirst });
            var confirm = new Button { Content = Texts.T("work.confirmLocation"), Classes = { "primary" } };
            var cancel = new Button { Content = Texts.T("action.cancel") };
            DialogWindow.Frame(dialog, DialogFrame.Build(null, choices, DialogFooter.Build(confirm, [cancel])), modal: true);
            confirm.Click += (_, _) => dialog.Close(true);
            cancel.Click += (_, _) => dialog.Close(false);
            DialogEscape.Attach(dialog, close: () => dialog.Close(false));
            if (!await dialog.ShowDialog<bool>(this) || _isClosing) return;
            Dictionary<string, long> scope = selection.IsChecked == true ? selected : all;
            total = scope.Count;
            using CancellationTokenSource check = new();
            BeginStorageCheck(check, total);
            try
            {
                result = await _session.ConfirmStorageAsync(root, scope, check.Token, new Progress<int>(done =>
                {
                    if (_isClosing || !ReferenceEquals(_storageCheck, check)) return;
                    _storageChecked = done;
                    RefreshWorkspaceStatusText();
                }));
                _storageResult = result;
                finished = true;
            }
            // The user canceled while the command still waited for its turn: nothing was checked.
            catch (OperationCanceledException) when (check.IsCancellationRequested) { finished = true; }
            finally { EndStorageCheck(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Storage confirmation failed");
            if (!_isClosing) ShowNotification(Texts.T("work.confirmLocation"), Texts.T("work.storageFailed", path), NotificationType.Error);
        }
        finally
        {
            _confirmingStorage = false;
            if (!_isClosing) RefreshStorageConfirmation();
        }
        if (finished && !_isClosing) ReportStorageCheck(result, total);
    }
}
