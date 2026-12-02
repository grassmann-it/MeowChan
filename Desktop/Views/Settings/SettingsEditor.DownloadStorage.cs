using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private Func<long?, DownloadStorageActions?>? _getDownloadStorage;
    public bool HasDownloadStorage => _getDownloadStorage != null;
    public string ManageDownloadStorageLabel => Texts.T("downloadStorage.manage");

    internal void ConnectDownloadStorage(Func<long?, DownloadStorageActions?> getActions)
    {
        _getDownloadStorage = getActions;
        foreach (string property in new[] { nameof(HasDownloadStorage), nameof(DestinationScopeHint), nameof(PathHint), nameof(DownloadPathHelp) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    private async Task<bool> SaveWithDownloadStorageChoiceAsync(Config candidate)
    {
        if (_getDownloadStorage == null || !DestinationPathChanged(candidate.DownloadPath))
        {
            await ShortcutBindingsCommit.PersistAsync(candidate, _applySettings);
            return true;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        long draftReserveBytes = (long)candidate.MinimumFreeSpaceGiB * 1024 * 1024 * 1024;
        using var dialog = new DownloadStorageWindow(candidate.DownloadPath, _getDownloadStorage(draftReserveBytes), () =>
        {
            if (_isClosed || !IsAvailable) throw new InvalidOperationException("The settings editor is unavailable.");
            return ShortcutBindingsCommit.PersistAsync(candidate, _applySettings);
        });
        await dialog.ShowDialog(owner);
        return dialog.DestinationSaved;
    }

    private async void OnManageDownloadStorageClick(object? sender, RoutedEventArgs e)
    {
        if (!IsEditable || _isClosed || _getDownloadStorage == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        await OpenActions.RunAsync(async () =>
        {
            using var dialog = new DownloadStorageWindow(_config.DownloadPath, _getDownloadStorage(null));
            await dialog.ShowDialog(owner);
        }, "settings.downloadStorage");
    }
}
