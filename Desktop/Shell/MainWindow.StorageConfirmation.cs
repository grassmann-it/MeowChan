using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private StorageConfirmationResult? _storageResult;

    private void OnConfirmStorageClick(object? sender, RoutedEventArgs e)
        => OpenActions.Start(() => ConfirmStorageAsync(SelectedThreads().Select(row => row.Url)), "downloads.storageConfirmation");

    private void RefreshStorageConfirmation()
    {
        bool affected = _restoreCompleted && _session.GetThreadWorkSnapshots()
            .Any(work => work.Intent != WorkIntent.Suppressed && work.HasStorageCandidates);
        string? status = _confirmingStorage ? Texts.T("work.storageChecking") : _storageResult is { } result
            ? Texts.T("work.storageResult", result.Adopted, result.Missing, result.Scheduled, result.Downloaded, result.Unresolved) : null;
        bool enabled = affected && !WorkspaceCommandBusy && !_confirmingStorage;
        StorageConfirmationBar.IsVisible = DownloadsTabs.SelectedIndex == 0 && (affected || status != null);
        ConfirmStorageButton.IsVisible = affected;
        ConfirmStorageButton.IsEnabled = enabled;
        StorageConfirmationStatus.Text = status;
        StorageConfirmationStatus.IsVisible = status != null;
        _diagnosticsPage?.ShowStorageConfirmation(affected, enabled, status);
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
            _storageResult = await _session.ConfirmStorageAsync(root, selection.IsChecked == true ? selected : all);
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
    }
}
