using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan;

public partial class MainWindow
{
    private bool _confirmingStorage;
    private CancellationTokenSource? _storageCheckCancellation;
    private (int Done, int Total)? _storageProgress;
    private bool _storageCanceled;
    private StorageConfirmationResult? _storageResult;

    private async void OnConfirmStorageClick(object? sender, RoutedEventArgs e)
        => await ConfirmStorageAsync(SelectedThreads().Select(row => row.Url));

    private async void OnCancelStorageClick(object? sender, RoutedEventArgs e) => await CancelStorageCheckAsync();

    private async Task CancelStorageCheckAsync()
    {
        if (_storageCheckCancellation is { } manual) await manual.CancelAsync();
        else await _session.CancelAutomaticStorageCheckAsync();
        _storageCanceled = true;
        if (!_isClosing) RefreshStorageConfirmation();
    }

    private void RefreshStorageConfirmation()
    {
        bool affected = _restoreCompleted && _session.GetThreadWorkSnapshots()
            .Any(work => work.Intent != WorkIntent.Suppressed && work.HasStorageCandidates);
        var progress = _storageCheckCancellation != null ? _storageProgress
            : _restoreCompleted ? _session.AutomaticStorageProgress : null;
        bool cancelable = _storageCheckCancellation != null || progress != null;
        string? status = progress is { } count ? $"{Texts.T("work.storageChecking")} {count.Done:N0}/{count.Total:N0}"
            : _storageCheckCancellation != null ? Texts.T("work.storageChecking")
            : _storageCanceled ? Texts.T("archive.localCheck.canceled") : _storageResult is { } result
            ? Texts.T("work.storageResult", result.Adopted, result.Missing, result.Scheduled, result.Downloaded, result.Unresolved) : null;
        bool enabled = affected && !WorkspaceCommandBusy && !_confirmingStorage;
        StorageConfirmationBar.IsVisible = DownloadsTabs.SelectedIndex == 0 && (affected || status != null);
        ConfirmStorageButton.IsVisible = affected;
        ConfirmStorageButton.IsEnabled = enabled;
        CancelStorageButton.IsVisible = cancelable;
        StorageConfirmationStatus.Text = status;
        StorageConfirmationStatus.IsVisible = status != null;
        _diagnosticsPage?.ShowStorageConfirmation(affected, enabled, status, cancelable);
    }

    private async Task ConfirmStorageAsync(IEnumerable<string> selectedUrls)
    {
        if (_isClosing || !_restoreCompleted || WorkspaceCommandBusy || _confirmingStorage) return;
        var all = _session.GetThreadWorkSnapshots().Where(work => work.Intent != WorkIntent.Suppressed && work.HasStorageCandidates)
            .ToDictionary(work => work.Url, work => work.Media[0].Generation, StringComparer.Ordinal);
        if (all.Count == 0) return;
        var selected = selectedUrls.Distinct(StringComparer.Ordinal).Where(all.ContainsKey).ToDictionary(url => url, url => all[url]);
        string path = _config.CanonicalDownloadPath;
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
            var selection = new RadioButton { Content = Texts.T("work.storageSelected", selected.Count),
                GroupName = "storageScope", IsEnabled = selected.Count > 0, IsChecked = selected.Count > 0 };
            choices.Children.Add(selection);
            choices.Children.Add(new RadioButton { Content = Texts.T("work.storageAll", all.Count),
                GroupName = "storageScope", IsChecked = selected.Count == 0 });
            var confirm = new Button { Content = Texts.T("work.confirmLocation"), Classes = { "primary" } };
            var cancel = new Button { Content = Texts.T("action.cancel") };
            DialogWindow.Frame(dialog, DialogFrame.Build(null, choices, DialogFooter.Build(confirm, [cancel])), modal: true);
            confirm.Click += (_, _) => dialog.Close(true);
            cancel.Click += (_, _) => dialog.Close(false);
            DialogEscape.Attach(dialog, close: () => dialog.Close(false));
            if (!await dialog.ShowDialog<bool>(this) || _isClosing) return;
            using CancellationTokenSource cancellation = new();
            _storageCheckCancellation = cancellation;
            _storageResult = null;
            _storageCanceled = false;
            _storageProgress = null;
            var progress = new Progress<(int Done, int Total)>(value =>
            {
                if (_isClosing || _storageCheckCancellation != cancellation) return;
                _storageProgress = value;
                RefreshStorageConfirmation();
            });
            RefreshStorageConfirmation();
            _storageResult = await _session.ConfirmStorageAsync(root, selection.IsChecked == true ? selected : all,
                progress, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Storage confirmation failed");
            if (!_isClosing) ShowNotification(Texts.T("work.confirmLocation"), Texts.T("work.storageFailed", path), NotificationType.Error);
        }
        finally
        {
            _storageCheckCancellation = null;
            _storageProgress = null;
            _confirmingStorage = false;
            if (!_isClosing) RefreshStorageConfirmation();
        }
    }
}
