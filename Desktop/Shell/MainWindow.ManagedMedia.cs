using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Lifecycle;

namespace MeowChan;

public partial class MainWindow
{
    private bool _managedMediaDialogOpen;

    private bool ManagedMediaAvailable => !_isClosing && _profileDialog is null && _selectedPage == WorkspacePage.Media
        && _session.State == DesktopSessionState.Ready;

    private async Task OpenManagedImagesAsync(Guid? selection = null, IReadOnlySet<Guid>? matching = null)
    {
        if (_managedMediaDialogOpen || !ManagedMediaAvailable) return;
        DesktopSessionHost host = _session;
        int navigation = _mediaPageNavigationRevision;
        Control? previous = FocusManager?.GetFocusedElement() as Control;
        _managedMediaDialogOpen = true;
        try { await new ManagedMediaDialog(host, OpenLegacyTrashAsync, selection, matching).ShowDialog(this); }
        finally
        {
            _managedMediaDialogOpen = false;
            if (ReferenceEquals(host, _session) && _mediaPage is { } page) await page.RefreshManagedSourceAsync();
            if (ManagedMediaAvailable && ReferenceEquals(host, _session) && navigation == _mediaPageNavigationRevision
                && !(previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                    && previous.IsAttachedToVisualTree() && previous.Focus(NavigationMethod.Tab))) _mediaPage?.FocusGrid();
        }
    }

    private async Task CopyExistingManagedImageAsync(GalleryEntry original, Func<bool> isCurrent, CancellationToken token)
    {
        DesktopSessionHost host = _session;
        bool Current() => ManagedMediaAvailable && !_managedMediaDialogOpen && ReferenceEquals(host, _session)
            && !token.IsCancellationRequested && isCurrent();
        if (!Current()) return;
        string name = original.Asset.OriginalFileName ?? original.Asset.RequestedFileName;
        if (!await DialogPrompt.ConfirmAsync(this, Texts.T("media.managed.open"), Texts.T("media.managed.copyAsk", name),
            Texts.T("media.managed.copy"), Texts.T("action.cancel"), danger: false, automationId: "ManagedMediaCopyConfirm") || !Current()) return;
        try
        {
            ManagedMediaEntry imported = await host.CopyImportToManagedImageAsync(original, token);
            if (ManagedMediaAvailable && ReferenceEquals(host, _session) && !token.IsCancellationRequested)
                await OpenManagedImagesAsync(imported.Id);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (ManagedMediaDialog.IsOperationFailure(error))
        {
            if (ManagedMediaAvailable && ReferenceEquals(host, _session))
                await DialogPrompt.BuildNotice(Texts.T("media.managed.open"), Texts.T("media.managed.failed", error.Message),
                    Texts.T("action.close"), "ManagedMediaCopyFailure").ShowDialog(this);
        }
    }
}
