using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Import;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly HeaderBar _mediaTitleBar = new() { Name = "MediaTitleBar", Classes = { PageHeader.ToolbarHeaderClass } };
    private readonly Button _managedImages = new()
    {
        Name = "MediaManagedImages", IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center
    };
    private Func<Task>? _openManagedImages;
    private Func<GalleryEntry, Func<bool>, CancellationToken, Task>? _copyManagedImage;
    private Func<MediaLibraryEntry, Func<bool>, CancellationToken, Task>? _trashExistingMedia;

    private Control BuildMediaTitleBar()
    {
        HeaderBar.SetIsEnd(_managedImages, true);
        _mediaTitleBar.Children.Add(_title);
        _mediaTitleBar.Children.Add(_managedImages);
        AutomationProperties.SetAutomationId(_managedImages, _managedImages.Name);
        _managedImages.Click += (_, _) =>
        {
            if (_available && !_lifetime.IsCancellationRequested && _openManagedImages is { } open)
                OpenActions.Start(open, "media.managed.open");
        };
        return _mediaTitleBar;
    }

    internal void AttachManagedImages(Func<Task> open, Func<GalleryEntry, Func<bool>, CancellationToken, Task> copy,
        Func<MediaLibraryEntry, Func<bool>, CancellationToken, Task>? trashExisting = null)
    {
        _openManagedImages = open;
        _copyManagedImage = copy;
        _trashExistingMedia = trashExisting;
        _managedImages.IsVisible = true;
        _managedImages.IsEnabled = _available;
    }

    private void LocalizeManagedImages()
    {
        string name = Texts.T("media.managed.open") + "…";
        _managedImages.Content = name;
        CommandBindings.EnsureIconBeforeText(_managedImages, "folder"); // "image" already means "Open in gallery" (rule 2.3)
        AutomationProperties.SetName(_managedImages, name);
    }

    private void AddOwnedMediaMenuItems(List<Control> items, MediaMenuSession session, MediaLibraryEntry entry,
        bool several, Func<Func<Task>, Task> run)
    {
        if (several) return;
        if (_trashExistingMedia is { } park && LegacyTrashSelection.CanOffer(entry))
        {
            MenuItem parkItem = MediaMenuBuilder.ContextItem(session, "media.managed.legacyPark",
                () => RunOwnedMediaMenuActionAsync(session, token => park(entry, () => session.IsCurrent, token)),
                () => _available, run, MediaMenuReasons.Unavailable, MenuIcon("archive.delete-permanently"));
            AutomationProperties.SetAutomationId(parkItem, "MediaTrashExistingFile");
            items.Add(parkItem);
        }
        if (_copyManagedImage is not { } copy || !CanCopyManagedImage(entry)) return;

        MenuItem item = MediaMenuBuilder.ContextItem(session, "media.managed.copy", () => RunOwnedMediaMenuActionAsync(session, async token =>
        {
            GalleryEntry? original = await ResolvePanelEntryAsync(entry, token);
            if (!session.IsCurrent) return;
            if (original is null)
            {
                ShowSelectionNote(Texts.T("archive.notSaved"));
                return;
            }
            await copy(original, () => session.IsCurrent, token);
        }), () => _available, run, MediaMenuReasons.Unavailable, MenuIcon("import.open"));
        AutomationProperties.SetAutomationId(item, "MediaCopyToManagedImages");
        items.Add(item);
    }

    private async Task RunOwnedMediaMenuActionAsync(MediaMenuSession session, Func<CancellationToken, Task> action)
    {
        if (!session.IsCurrent) return;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        session.Invalidated += cancellation.Cancel;
        try { await action(cancellation.Token); }
        finally { session.Invalidated -= cancellation.Cancel; }
    }

    internal static bool CanCopyManagedImage(MediaLibraryEntry entry) => entry is
    {
        ImportItemId: { } id, FolderItemId: null, Directory: not null, AssetId: not null, Sha256: not null, Length: > 0,
        Kind: SavedMediaKind.Image, Presence: MediaLibraryPresence.Present
    } && ManualImportIdentity.IsImportThread(entry.Thread) && ManualImportIdentity.TryParseId(id, out _);
}
