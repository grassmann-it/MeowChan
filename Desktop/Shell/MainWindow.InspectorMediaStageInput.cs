using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private readonly HeldKeyLatch _inspectorStageHeldKeys = new();
    private GalleryEntry? _inspectorStageTrashEntry;

    private void OnInspectorStageWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Delta.Y == 0
            || InspectorMediaStage?.InStageChrome(e.Source) == true
            || _inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry)
            || _inspectorStageMenu?.OpenMenu != null || _inspectorStageMore?.ContextMenu is { IsOpen: true }) return;
        e.Handled = true;
        StepInspectorStage(-_inspectorStageWheel.Add(e.Delta.Y, DateTime.UtcNow));
    }

    private void OnInspectorStageMiddlePressed(object? sender, PointerPressedEventArgs e)
    {
        _inspectorStageMiddleClick.Pressed(sender is Control frame && !e.Handled
            && InspectorMediaStage?.InStageChrome(e.Source) != true && MiddleClickTracker.IsPress(e, frame) && _inspectorStagedEntry is { } entry
            && InspectorStageIsCurrent(entry) ? entry : null);
    }

    private void OnInspectorStageMiddleReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control frame || e.Handled || !MiddleClickTracker.IsRelease(e)) return;
        GalleryEntry? entry = new Rect(frame.Bounds.Size).Contains(e.GetPosition(frame)) ? _inspectorStagedEntry : null;
        if (!_inspectorStageMiddleClick.Released(entry) || entry == null || !InspectorStageIsCurrent(entry)) return;
        e.Handled = true;
        OpenActions.Start(() => RunInspectorTileActionAsync(InspectorPreviewAction.OpenExternal, entry, frame),
            "inspector.media-stage-middle-click");
    }

    private bool TryRouteInspectorStageMediaCommand(KeyEventArgs e, GalleryEntry entry, Control stage) =>
        TryRouteInspectorMediaCommand(e, entry, stage, () => InspectorStageIsCurrent(entry), fromStage: true);

    private bool TryRouteInspectorMediaCommand(KeyEventArgs e, GalleryEntry entry, Control origin, Func<bool> current,
        bool fromStage = false, Func<QuickTagInitialFocus, Task>? rateAndTag = null)
    {
        if (ShortcutService.IsCapturing || CommandRouter.IsNativeInput(e.Source, e.Key)) return false;
        using var context = EffectiveShortcutBindings.EnterKeyContext("media");
        if (current() && TryMediaFullscreen(e)) return true;
        FavoriteKeyAction favorite = FavoriteKeys.Classify(id => CommandBindings.Matches(e, id));
        if (favorite != FavoriteKeyAction.None)
            return Run(() => WriteInspectorMediaFavoriteAsync(entry, favorite, current), "inspector.media-favorite", once: true);
        foreach (string command in new[] { "media.rating.edit", "media.tags.edit" })
        {
            if (!CommandBindings.Matches(e, command)) continue;
            return Run(() => rateAndTag != null ? rateAndTag(QuickTagInitialFocus.TagInput)
                : OpenInspectorMediaRateAndTagAsync(entry, fromStage && _inspectorStageRate is { } rate ? rate : origin, current), command);
        }
        if (CommandBindings.Matches(e, "media.rating.clear"))
            return Run(() => RateMediaPageEntryAsync(entry, null), "media.rating.clear");
        for (int stars = 1; stars <= 5; stars++)
        {
            string id = "media.rating.set-" + stars;
            if (!CommandBindings.Matches(e, id)) continue;
            int value = stars;
            return Run(() => RateMediaPageEntryAsync(entry, value), id);
        }
        if (rateAndTag != null) return false;
        if (fromStage && CommandBindings.Matches(e, CommandCatalog.MoveMediaToTrash))
            return Run(() => TrashInspectorStageMediaAsync(entry), CommandCatalog.MoveMediaToTrash, once: true);
        if (CommandBindings.Matches(e, "media.show-in-folder"))
            return Run(() => RunInspectorTileActionAsync(InspectorPreviewAction.ShowFile, entry, origin, current), "media.show-in-folder");
        if (CommandBindings.Matches(e, "media.copy-path"))
            return Run(() => CopyMediaPathAsync(entry), "media.copy-path");
        if (CommandBindings.Matches(e, "media.export-original"))
            return Run(() => ExportResolvedMediaAsync(entry, origin), "media.export-original");
        if (CommandBindings.Matches(e, "media.details"))
            return Run(() => ShowGalleryDetailsAsync(entry), "media.details");
        if (CommandBindings.Matches(e, "media.queue.add") && TagQueueActions.BlockedReason(entry) == null)
            return Run(() => AddGalleryEntryToTagQueueAsync(entry), "media.queue.add");
        if (CommandBindings.Matches(e, "gallery.show-in-thread") && entry.Post != null)
            return Run(() => TryInspectMediaPost(entry, fromStage) ? Task.CompletedTask
                : RunInspectorTileActionAsync(InspectorPreviewAction.Reader, entry, origin, current), "gallery.show-in-thread");
        return false;

        bool Run(Func<Task> action, string operation, bool once = false)
        {
            if (!MediaFileActions.IsPresent(entry) || !_session.AllowsLocalMediaThread(entry.Key.Thread)) return false;
            e.Handled = true;
            if (once)
            {
                _inspectorStageHeldKeys.Observe(origin);
                if (_inspectorStageHeldKeys.IsRepeat(e.Key)) return true;
            }
            OpenActions.Start(() => current() ? action() : Task.CompletedTask, operation);
            return true;
        }
    }

    private async Task OpenInspectorMediaRateAndTagAsync(GalleryEntry entry, Control anchor, Func<bool> current)
    {
        bool fromStage = InspectorMediaStage is { IsEffectivelyVisible: true } stage
            && (ReferenceEquals(anchor, stage) || InspectorMediaStageHost.IsVisualAncestorOf(anchor));
        if (_inspectorMediaStamp is not { } stamp || !CanActivateInspectorThread(stamp) || !current()) return;

        bool Current()
        {
            if (_inspectorMediaStamp != stamp || !CanPresentInspectorMedia(entry)
                || !MediaFileActions.IsPresent(entry) || !_session.AllowsLocalMediaThread(entry.Key.Thread)) return false;
            if (fromStage && InspectorMediaStage is not { IsLocalPictureExposed: true, IsShowingStalePicture: false }) return false;
            if (!fromStage || !_sessionRowsApplying) return current() && CanActivateInspectorThread(stamp);

            // A rating republishes the session. While rows reconcile, SelectedThreads() is empty
            // for new commands. Keep only the existing editor on the same visible selection.
            return !WorkspaceCommandBusy && !_selectionCommandRunning && InspectorMediaStageHost.IsEffectivelyVisible
                && ReferenceEquals(entry, _inspectorStagedEntry) && ReferenceEquals(entry, InspectorMediaGrid.PreviewSelection)
                && DownloadList(false).SelectedItems is [ThreadRow row] && row.WatchId == stamp.Watch && row.Snapshot.Id == stamp.Thread
                && _threadRows.TryGetValue(stamp.Watch, out var live) && ReferenceEquals(row, live);
        }
        void Step(int delta)
        {
            if (!Current()) return;
            int index = Array.IndexOf(_inspectorMediaEntries, entry);
            int next = index + delta;
            if (index >= 0 && (uint)next < (uint)_inspectorMediaEntries.Length)
                InspectorMediaGrid.SelectAndReveal(next);
        }
        Control target = fromStage && ReferenceEquals(anchor, InspectorMediaStage) && _inspectorStageRate is { } stageRate
            ? stageRate : anchor;
        if (fromStage && ReferenceEquals(target, _inspectorStageRate))
            target = _inspectorStageBar?.ActionAnchor(MediaStageSlot.Rate, target) ?? target;
        try
        {
            target.Classes.Set("dock-stage-active", fromStage);
            await OpenArchiveMediaTagPopoverAsync(entry, target, QuickTagPopoverContext.ContextOf(entry, _inspectorMediaEntries, null),
                Current, new RateAndTagRequest(FocusFallback: method => InspectorMediaStage?.Focus(method) == true
                    || InspectorMediaGrid.FocusCursorContainer(method), ColorLabelCurrent: Current,
                    Step: Step, DockHeader: InspectorHeader, DockArea: InspectorMediaContent));
            if (fromStage && QuickTagPopover.Current is { } popover && ReferenceEquals(popover.Anchor, target))
                await popover.Result;
        }
        finally { target.Classes.Remove("dock-stage-active"); }
    }

    private Task WriteInspectorStageFavoriteAsync(GalleryEntry entry, FavoriteKeyAction action) =>
        WriteInspectorMediaFavoriteAsync(entry, action, () => InspectorStageIsCurrent(entry)
            && InspectorMediaStage is { IsLocalPictureExposed: true, IsShowingStalePicture: false });

    private async Task WriteInspectorMediaFavoriteAsync(GalleryEntry entry, FavoriteKeyAction action, Func<bool> current)
    {
        await _session.WaitForPassiveMetadataAsync(CancellationToken.None);
        if (!current() || !MediaFileActions.IsPresent(entry)) return;
        if (_session.FavoritesUnreadable)
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("archive.favoritesUnreadable"),
                NotificationType.Warning, operation: "inspector.media-stage-favorite");
            return;
        }
        foreach (var (_, selected) in FavoriteKeys.Writes(action, [EffectiveArchiveFavorite(entry)]))
            await SetGalleryFavoriteAsync(entry, selected);
    }

    private async Task TrashInspectorStageMediaAsync(GalleryEntry entry)
    {
        if (_inspectorStageTrashEntry != null || !GalleryViewer.IsTrashable(entry) || !InspectorStageIsCurrent(entry)) return;
        _inspectorStageTrashEntry = entry;
        bool resumeVideo = entry.Kind == SavedMediaKind.Video && InspectorMediaStageVideo?.Player?.IsPlaybackRequested == true;
        bool moved = false;
        try
        {
            bool Current() => InspectorStageIsCurrent(entry);
            moved = await MoveMediaToTrashAsync(async (token, preparing) =>
            {
                if (!Current()) return [];
                preparing(entry.Asset.OriginalFileName ?? System.IO.Path.GetFileName(entry.Asset.Path));
                var occurrence = await _session.ResolveGalleryTrashOccurrenceAsync(entry, token);
                return [await _session.PrepareLegacyTrashAsync(occurrence, token)];
            }, Current, CancellationToken.None);
        }
        finally
        {
            _inspectorStageTrashEntry = null;
            if (resumeVideo && !moved && InspectorStageIsCurrent(entry)
                && !LegacyTrashMediaAccess.IsReserved(_session.ProfileDirectory, entry.Asset.Path)) PlayInspectorStageVideo();
        }
    }
}
