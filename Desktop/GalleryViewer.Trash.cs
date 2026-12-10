using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.FolderSources;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    internal static bool IsTrashable(GalleryEntry entry) => MediaRejectStore.KeyOf(entry) != null
        && !FolderSourceIdentity.IsFolderThread(entry.Key.Thread)
        && (entry.Attachment != null && entry.Post != null || BooruMediaIdentity.IsBooruThread(entry.Key.Thread)
            || Import.ManualImportIdentity.IsImportThread(entry.Key.Thread));

    private void AddMediaTrashMenuItem(List<Control> context, MediaMenuSession session, GalleryEntry entry, Func<Func<Task>, Task> run)
    {
        if (!CanMoveCurrentMediaToTrash(entry) || _moveToTrashAction is not { } request) return;
        context.Add(MediaMenuBuilder.ContextItem(session, CommandCatalog.MoveMediaToTrash, Texts.T("existingMediaTrash.action"),
            () =>
            {
                PauseSlideshow();
                return request(entry, () => session.IsCurrent && CanMoveCurrentMediaToTrash(entry));
            }, () => CanMoveCurrentMediaToTrash(entry), run, MediaMenuReasons.Unavailable, "trash-2"));
    }
}
