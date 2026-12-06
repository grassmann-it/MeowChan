using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.FolderSources;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private Button _trashCurrent = null!;
    private Func<GalleryEntry, Func<bool>, Task>? _trashRequested;

    internal Func<GalleryEntry, Func<bool>, Task>? TrashRequested
    {
        set
        {
            _trashRequested = value;
            RefreshTrashAction();
        }
    }

    private bool CanTrash(GalleryEntry entry) => !_terminalRetirement && _trashRequested != null
        && AllowsMedia?.Invoke(entry) != false && MediaRejectStore.KeyOf(entry) != null
        && !FolderSourceIdentity.IsFolderThread(entry.Key.Thread)
        && (entry.Attachment != null && entry.Post != null || BooruMediaIdentity.IsBooruThread(entry.Key.Thread)
            || Import.ManualImportIdentity.IsImportThread(entry.Key.Thread));

    internal void RefreshTrashAction()
    {
        _trashCurrent.IsVisible = _entry is { } entry && CanTrash(entry);
        string label = Texts.T("existingMediaTrash.action");
        AutomationProperties.SetName(_trashCurrent, label);
        ToolTip.SetTip(_trashCurrent, TrashShortcutHelp());
    }

    private static string TrashShortcutHelp() => Texts.T("existingMediaTrash.action") + " (" +
        (OperatingSystem.IsMacOS() ? "⌘⌫" : Texts.T("mediaTrash.deleteKey")) + ")";

    private void StartTrashCurrent()
    {
        if (_entry is not { } entry || !CanTrash(entry) || _trashRequested is not { } request) return;
        PauseSlideshow();
        OpenActions.Start(() => request(entry, () => _entry?.EntryKey == entry.EntryKey && CanTrash(entry)), "gallery.trash.move");
    }

    private bool TryTrashCurrentKey(KeyEventArgs e)
    {
        if (!MediaTrashKeys.Matches(e, OperatingSystem.IsMacOS()) || CommandRouter.IsNativeInput(e.Source, e.Key)
            || _entry is not { } entry || !CanTrash(entry)) return false;
        StartTrashCurrent();
        e.Handled = true;
        return true;
    }

    private void AddMediaTrashMenuItem(List<Control> context, MediaMenuSession session, GalleryEntry entry, Func<Func<Task>, Task> run)
    {
        if (!CanTrash(entry) || _trashRequested is not { } request) return;
        context.Add(MediaMenuBuilder.ContextItem(session, "media.trash.move", Texts.T("existingMediaTrash.action"),
            () =>
            {
                PauseSlideshow();
                return request(entry, () => session.IsCurrent && CanTrash(entry));
            }, () => CanTrash(entry), run, MediaMenuReasons.Unavailable, "trash-2"));
    }
}
