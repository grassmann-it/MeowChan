using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;

namespace MeowChan;

public partial class ArchivePage
{
    private DesktopSessionHost? _cleanupHost;
    private Func<IReadOnlyCollection<ResourceId>>? _cleanupGalleryThreads;
    private Func<bool>? _cleanupShellAvailable;
    private Func<Task>? _releaseCleanupReaders;
    private Func<Task>? _openCleanupTrash;
    private Action<ArchiveCleanupTrashResult>? _onCleanupMove;
    private ArchiveCleanupDialog? _cleanupDialog;
    private CommandRouter? _cleanupRouter;

    internal bool IsArchiveCleanupOpen => _cleanupDialog != null;
    internal void AttachArchiveCleanup(DesktopSessionHost host, Func<IReadOnlyCollection<ResourceId>>? galleryThreads = null,
        Func<bool>? shellAvailable = null, Func<Task>? releaseReaders = null,
        Action<ArchiveCleanupTrashResult>? onMove = null, Func<Task>? openTrash = null)
    {
        _cleanupHost = host; _cleanupGalleryThreads = galleryThreads; _cleanupShellAvailable = shellAvailable;
        _releaseCleanupReaders = releaseReaders; _onCleanupMove = onMove; _openCleanupTrash = openTrash;
        if (_cleanupRouter == null)
        {
            _cleanupRouter = new(this);
            _cleanupRouter.RegisterOwned(new("archive.cleanup", this,
                // The page, not the button: a view may keep the button under the header's More, and the shortcut must still work.
                () => !_ended && IsEffectivelyVisible,
                CanOpenArchiveCleanup, () => OpenActions.Start(OpenArchiveCleanupAsync, "archive.cleanup.open"), Priority: 100));
            AddHandler(KeyDownEvent, RouteArchiveCleanupCommand, RoutingStrategies.Bubble);
        }
        UpdateArchiveCleanupAction();
    }
    private void RouteArchiveCleanupCommand(object? sender, KeyEventArgs e) => _cleanupRouter?.Route(e);
    private bool CanOpenArchiveCleanup() => !_ended && _available && !_busy && _cleanupDialog == null && !_urlTextExportBusy
        && _cleanupHost?.State == DesktopSessionState.Ready && !IsReaderDialogOpen && !_exportRunning && !IsTransferExportOpen
        && (_cleanupShellAvailable?.Invoke() ?? true);
    private void UpdateArchiveCleanupAction()
    {
        if (this.FindControl<Button>("ArchiveCleanupOpen") is not Button button) return;
        CommandBindings.Apply(button, "archive.cleanup", iconWithLabel: true);
        button.IsEnabled = CanOpenArchiveCleanup();
    }
    private IReadOnlyCollection<ResourceId> OpenArchiveCleanupThreads()
    {
        HashSet<ResourceId> ids = new(_cleanupGalleryThreads?.Invoke() ?? Array.Empty<ResourceId>());
        // Even a retained detail pane can hold decoded media or a pending read.
        if (_thread != null) ids.Add(_thread.Summary.Id);
        if (_exportThread != null && (_exportRunning || _exportLoading || _exportPicking
            || ArchiveExportDialog.IsVisible))
        {
            ids.Add(_exportThread);
            if (_exportMembers != null) ids.UnionWith(_exportMembers);
        }
        return ids.ToArray();
    }
    private async void OnArchiveCleanupClick(object? sender, RoutedEventArgs e) => await OpenArchiveCleanupAsync();
    internal async Task OpenArchiveCleanupAsync()
    {
        if (!CanOpenArchiveCleanup() || _cleanupHost == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        Control origin = ArchiveCleanupOpen;
        var dialog = new ArchiveCleanupDialog(_cleanupHost, OpenArchiveCleanupThreads, _openFolder, _lifetime.Token, _releaseCleanupReaders)
        {
            Width = Math.Max(360, Math.Min(820, owner.ClientSize.Width - 32)),
            Height = Math.Max(380, Math.Min(700, owner.ClientSize.Height - 32))
        };
        _cleanupDialog = dialog; UpdateArchiveCleanupAction();
        RefreshMediaSidebarToggle();
        _mediaSidebar?.InvalidateTagEditor();
        try
        {
            await dialog.ShowDialog(owner);
        }
        catch (Exception error) { if (!_ended) Message(error.Message, true); }
        finally
        {
            _cleanupDialog = null;
            RefreshMediaSidebarToggle();
            if (!_ended)
            {
                UpdateArchiveCleanupAction();
                // A view may keep the button under the header's More: focus returns to that More.
                if (ActionOriginFocusTarget(origin) is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } target
                    || !target.Focus()) ArchiveSelectionList.Focus();
            }
        }
        if (_ended) return;
        if (dialog.MoveResult is { } result) _onCleanupMove?.Invoke(result);
        if (dialog.ShowInTrashRequested && _openCleanupTrash != null) await _openCleanupTrash();
    }
    /// <summary>
    /// Cancel running inventory or move work before the session stops. The dialog closes with the page.
    /// </summary>
    internal void CancelLongOperations() => _cleanupDialog?.CancelForShutdown();

    private void EndArchiveCleanupLifetime()
    {
        _cleanupDialog?.RequestClose();
        _cleanupRouter?.Dispose(); _cleanupRouter = null;
        RemoveHandler(KeyDownEvent, RouteArchiveCleanupCommand);
    }
}
