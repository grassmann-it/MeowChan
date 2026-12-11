using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private LegacyTrashWindow? _legacyTrashDialog;
    private bool _legacyMediaRebuildPending;

    private bool CanOpenTrash(Window owner) =>
        _legacyTrashDialog == null && !_existingMediaTrashOpen && !_isClosing && _restoreCompleted && owner.IsVisible
        && !WorkspaceCommandBusy && _session.State == DesktopSessionState.Ready;

    private void OpenTrashFromShell() => OpenActions.Start(() => OpenLegacyTrashAsync(), CommandCatalog.OpenTrash);

    private MenuItem CreateTrashMenuItem()
    {
        MenuItem item = CommandBindings.CreateMenuItem(CommandCatalog.OpenTrash,
            () => Dispatcher.UIThread.Post(OpenTrashFromShell), () => CanOpenTrash(this));
        item.Name = "WorkspaceTrashMenuItem";
        WorkspaceMenuItem.SubmenuOpened += (_, e) =>
        {
            if (ReferenceEquals(e.Source, WorkspaceMenuItem)) CommandBindings.Refresh(item);
        };
        return item;
    }

    internal async Task OpenLegacyTrashAsync(Window? owner = null)
    {
        Window dialogOwner = owner ?? this;
        if (!CanOpenTrash(dialogOwner)) return;

        await OpenActions.RunAsync(async () =>
        {
            using var dialog = new LegacyTrashWindow(new LegacyTrashWindow.Actions(
                _session.ReadLegacyTrashAsync, _session.RecoverLegacyTrashAsync,
                (entry, token) => RefreshAfterTrashMutationAsync(_session.RestoreLegacyTrashAsync(entry, token), entry),
                (entry, consent, token) => RefreshAfterTrashMutationAsync(_session.PurgeLegacyTrashAsync(entry, token, consent: consent), entry),
                _session.PrepareLegacyTrashReturnAsync, _session.ReturnLegacyTrashConflictAsync,
                _session.PrepareLegacyTrashReleaseOriginalAsync,
                ReleaseOriginalAndRefreshAsync,
                _session.CanPurgeLegacyTrash, _session.InspectLegacyTrashConflictAsync,
                _session.FilterVisibleLegacyTrashAsync, new(
                    _session.ReadPendingMediaTrashAsync, _session.RemovePendingMediaTrashAsync,
                    async (key, token) =>
                    {
                        await ReleaseTrashOriginalReadersAsync();
                        return await _session.PreparePendingMediaTrashAsync(key, token);
                    }, async (preview, key, token) =>
                    {
                        await ReleaseTrashOriginalReadersAsync();
                        var moved = await _session.ParkLegacyTrashAsync(preview, token, key);
                        if (!_isClosing) RefreshTrashMediaViews([moved]);
                    }, (preview, token) => _session.ReadTrashMoveWarningsAsync([preview], token)), () => _session.Config.TrashPolicy, SavedPhotoPoster.CacheDirectory(_session.ProfileDirectory),
                LocalMediaPreviewPrivacy.For(LocalPreviewArea.Media), _session.AllowsLegacyTrashPreview,
                _session.VerifyParkedTrashForPurgeAsync, ReadMediaDialogThreadTitleAsync));
            _legacyTrashDialog = dialog;
            try { await dialog.ShowDialog(dialogOwner); }
            finally
            {
                _legacyTrashDialog = null;
                RebuildMediaAfterLegacyReturn();
            }
        }, "legacy-trash.open");
    }

    private async Task RefreshAfterTrashMutationAsync(Task mutation, LegacyTrashEntry entry)
    {
        await mutation;
        if (!_isClosing) RefreshTrashMediaViews([entry]);
    }

    private async Task ReleaseOriginalAndRefreshAsync(LegacyTrashReleasePreview preview, CancellationToken token)
    {
        var entry = (await _session.ReadLegacyTrashAsync(token)).FirstOrDefault(row => row.Id == preview.Id);
        await _session.ReleaseLegacyTrashOriginalAsync(preview, token);
        if (_isClosing) return;
        RefreshTrashMediaViews(entry == null ? [] : [entry]);
    }

    private void RebuildMediaAfterLegacyReturn()
    {
        // Batch returns while the bin is open. Also try on completion if the owner closed first.
        if (_legacyTrashDialog == null && _selectedPage == WorkspacePage.Media && _mediaPage is { } page
            && TakePendingLegacyMediaRebuild())
            OpenActions.Start(page.RebuildAsync, "legacy-trash.media-refresh");
    }

    private bool TakePendingLegacyMediaRebuild()
    {
        if (!_legacyMediaRebuildPending || _isClosing || _session.State != DesktopSessionState.Ready) return false;
        _legacyMediaRebuildPending = false;
        return true;
    }
}
