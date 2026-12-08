using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;

namespace MeowChan;

public partial class SettingsEditor
{
    private Func<long?, DownloadRootBinding?, DownloadStorageActions?>? _getDownloadStorage;
    private bool _downloadStorageReady = true;
    public bool HasDownloadStorage => _getDownloadStorage != null;
    public string ManageDownloadStorageLabel => Texts.T("downloadStorage.manage");

    internal void ConnectDownloadStorage(Func<long?, DownloadRootBinding?, DownloadStorageActions?> getActions)
    {
        _getDownloadStorage = getActions;
        foreach (string property in new[] { nameof(HasDownloadStorage), nameof(DestinationScopeHint), nameof(PathHint), nameof(DownloadPathHelp) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        UpdateDownloadStorageAvailability();
    }

    private void UpdateDownloadStorageAvailability()
    {
        if (_isClosed) return;
        bool blocked = !CanCommit || !_downloadStorageReady;
        string? tooltip = null;
        if (blocked && CanEditDraft)
        {
            tooltip = !_downloadStorageReady
                ? SettingsStatusEarlyCatalog.T("settings.early.downloadStorageLoading")
                : SettingsStatusEarlyCatalog.T("settings.early.actionPending");
        }
        SetControlCommitGate(ManageDownloadStorageButton, blocked, tooltip);
    }

    private async Task<bool> SaveWithDownloadStorageChoiceAsync(Config candidate)
    {
        if (_getDownloadStorage == null || !DestinationPathChanged(candidate.DownloadPath))
        {
            await ShortcutBindingsCommit.PersistAsync(candidate, _applySettings);
            return true;
        }
        if (!CanApplySettings || TopLevel.GetTopLevel(this) is not Window owner) return false;
        long draftReserveBytes = (long)candidate.MinimumFreeSpaceGiB * 1024 * 1024 * 1024;
        var actions = _getDownloadStorage(draftReserveBytes, candidate.PendingDownloadRootBinding);
        using var dialog = new DownloadStorageWindow(candidate.DownloadPath, actions, () =>
        {
            if (_isClosed || !CanApplySettings) throw new InvalidOperationException("The settings editor is unavailable.");
            return ShortcutBindingsCommit.PersistAsync(candidate, _applySettings);
        });
        await dialog.ShowDialog(owner);
        return dialog.DestinationSaved;
    }

    private async void OnManageDownloadStorageClick(object? sender, RoutedEventArgs e)
    {
        if (!CanCommit || !_downloadStorageReady || _isClosed || _getDownloadStorage == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        await OpenActions.RunAsync(async () =>
        {
            DownloadStorageActions? actions = _getDownloadStorage(null, null);
            if (actions == null || _isClosed || !CanCommit) return;
            using var dialog = new DownloadStorageWindow(_config.DownloadPath, actions,
                confirmedRoot: _config.ConfirmedDownloadRoot);
            await dialog.ShowDialog(owner);
        }, "settings.downloadStorage");
    }
}
