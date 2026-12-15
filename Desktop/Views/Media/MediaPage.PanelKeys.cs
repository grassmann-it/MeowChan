using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan;

// Page commands with panel focus target the displayed medium, not the grid selection.
// The existing panel tunnel owns this forwarding; video and favourite keys retain
// their separate routes in TryRoutePanelKey. Native activation keys stay local.
public sealed partial class MediaPage
{
    /// <summary>The Media page's own keys while the panel has the focus: true when the key was one (handled, even when the medium cannot take the action).</summary>
    private bool TryRoutePanelPageKey(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || _lifetime.IsCancellationRequested || !_panelShown || _panel is not { } panel || _panelRow is not { } row
            || CommandRouter.IsNativeInput(e.Source, e.Key)) return false;
        bool Matches(string id) => ShortcutService.Current.Matches(e, id, "media");
        if (Matches("gallery.open"))
        {
            e.Handled = true;
            StartOpenPanelMedia();
            return true;
        }
        if (e.Key is Key.Enter or Key.Space or Key.Escape or Key.Tab) return false;
        MediaLibraryEntry entry = PanelEntry(row);
        bool onlyThread = Matches("thread.show-in-media");
        if (onlyThread || Matches("gallery.show-in-thread"))
        {
            e.Handled = panel.TryRunStageHeaderCommand(onlyThread);
            return e.Handled;
        }
        if (Matches("rules.edit-scope"))
        {
            e.Handled = true;
            if (!IndexActionsBlocked && HasThreadRules(entry)) EditThreadRules?.Invoke(entry);
            return true;
        }
        if (Matches(PhotoSimilarityMenu.CommandId))
        {
            e.Handled = true;
            TryFindSimilarOnEntry(entry, several: false, explain: true);
            return true;
        }
        if (Matches("media.queue.add"))
        {
            e.Handled = true;
            OpenActions.Start(() => AddPanelEntryToQueueAsync(panel, row), "media.panel.queue");
            return true;
        }
        if (Matches("media.tags.edit"))
        {
            e.Handled = true;
            OpenActions.Start(panel.EditTagsFromShortcutAsync, "media.panel.tags");
            return true;
        }
        foreach (string id in MediaShortcutCommands)
        {
            if (!Matches(id)) continue;
            e.Handled = true;
            if (id == "media.rating.edit") OpenActions.Start(panel.EditTagsFromShortcutAsync, "media.panel.tags");
            else OpenActions.Start(() => RunMediaCommandOnPanelAsync(id, panel, row), "media.panel.key");
            return true;
        }
        return false;
    }

    // Tiles coalesce equal bytes. A private tag belongs to the visible occurrence and revision.
    private static bool SamePanelTagTarget(MediaLibraryEntry? left, MediaLibraryEntry? right) =>
        ReferenceEquals(left, right) || left is not null && right is not null && left.ThreadRevision == right.ThreadRevision
        && SamePanelMediumOccurrence(left, right);

    // Same medium occurrence in the sidebar, independent of later thread replies bumping ThreadRevision.
    private static bool SamePanelMediumOccurrence(MediaLibraryEntry? left, MediaLibraryEntry? right) =>
        ReferenceEquals(left, right) || left is not null && right is not null && left.Thread == right.Thread
        && left.PostId == right.PostId && left.Position == right.Position
        && left.AttachmentRevisionKey == right.AttachmentRevisionKey
        && left.Directory == right.Directory && left.AssetId == right.AssetId && left.MediaId == right.MediaId && left.Variant == right.Variant
        && left.Sha256 == right.Sha256 && left.Length == right.Length && left.LocalSlot == right.LocalSlot && left.Presence == right.Presence
        && left.Historical == right.Historical && left.Unassigned == right.Unassigned && left.BooruPostId == right.BooruPostId
        && left.IsDifferentSavedVersion == right.IsDifferentSavedVersion && left.HasSavedVersionChoices == right.HasSavedVersionChoices
        && left.ImportItemId == right.ImportItemId && left.FolderItemId == right.FolderItemId
        && left.ManagedImageId == right.ManagedImageId && left.Kind == right.Kind;

    private bool PanelOccurrenceIsCurrent(MediaLibraryTileRow row) =>
        CanRunPanel && !_panelObscured && _panelRow is { } shown && !PanelShowsAlternateVersion(shown)
        && SamePanelMediumOccurrence(row.Entry, shown.Entry)
        && SamePanelMediumOccurrence(row.Entry, (PendingPanelSelection ?? _panelWanted)?.Entry);

    internal bool IsInlinePanelTagSource(object? source) => _panel?.IsInlineTagSource(source) == true;

    private Task OpenPanelTagsAsync(MediaLibraryTileRow row, Avalonia.Controls.Control anchor, CancellationToken token)
    {
        if (_selectionBusy || _panel?.CanExposeStageSections != true || !PanelOccurrenceIsCurrent(row))
            return Task.CompletedTask;
        if (IndexActionsBlocked) { ShowSelectionNote(Texts.T("media.selection.reason.building")); return Task.CompletedTask; }
        if (row.Entry.Presence != MediaLibraryPresence.Present) { ShowSelectionNote(MediaMenuReasons.NotSaved); return Task.CompletedTask; }
        // While a different filtered representative is loading, the preview is not a tag target of the new view.
        MediaLibraryTileRow? shown = row.Index < 0 ? row : RowOfTile(MediaLibraryTileKey.Of(row.Tile), row.Index);
        if (shown == null || !SamePanelMediumOccurrence(shown.Entry, row.Entry))
            return Task.CompletedTask;
        long query = _queryVersion, boundary = _stampBoundaryVersion;
        bool Current() => !token.IsCancellationRequested && SingleTagScopeIsCurrent(query, boundary)
            && anchor.IsEffectivelyVisible && PanelOccurrenceIsCurrent(row);
        // The sidebar shows one verified file, even when its tile groups several occurrences.
        MediaLibraryTileRow target = shown.Tile.IsGroup ? shown with { Tile = shown.Tile with { Occurrences = [shown.Entry] } } : shown;
        return OpenRateAndTagAsync(target.Entry, target, anchor, Current, QuickTagInitialFocus.TagInput, sidebarToken: token);
    }

    private MediaLibraryEntry LatestPanelCommandEntry(MediaLibraryEntry captured) =>
        _panelRow?.Entry is { } latest && !PanelShowsAlternateVersion(_panelRow) && SamePanelMediumOccurrence(latest, captured)
            ? latest : captured;

    private async Task AddPanelEntryToQueueAsync(ReaderMediaSidebar panel, MediaLibraryTileRow row)
    {
        if (AddToTagQueue == null || TagQueueActions.BlockedReason(row.Entry) != null) return;
        Func<bool> current = CapturePanelCommandTarget(panel, row);
        if (current() && await panel.VerifyImageActionAsync(_lifetime) && current())
            await AddEntryToQueueAsync(LatestPanelCommandEntry(row.Entry));
    }

    private async Task RunMediaCommandOnPanelAsync(string id, ReaderMediaSidebar panel, MediaLibraryTileRow row)
    {
        if (id == "media.next-untagged") { SelectNextUntagged(); return; }
        Func<bool> current = CapturePanelCommandTarget(panel, row);
        if (ExecuteMediaMenuActionAsync == null || !current()) return;

        bool rating = id.StartsWith("media.rating.", StringComparison.Ordinal);
        bool label = id.StartsWith("media.label.", StringComparison.Ordinal);
        if (rating && row.State?.RatingKnown != true || label && row.State?.LabelKnown != true) return;
        if ((rating || label) && (!await panel.VerifyImageActionAsync(_lifetime) || !current())) return;
        await ExecuteMediaActionAsync(id, LatestPanelCommandEntry(row.Entry), current);
    }

    private Func<bool> CapturePanelCommandTarget(ReaderMediaSidebar panel, MediaLibraryTileRow row)
    {
        long query = _queryVersion, boundary = _stampBoundaryVersion;
        int revision = panel.DecisionTargetRevision;
        return () => !_selectionBusy && row.Entry.Presence == MediaLibraryPresence.Present
            && SingleTagScopeIsCurrent(query, boundary) && ReferenceEquals(panel, _panel)
            && revision == panel.DecisionTargetRevision && !panel.IsShowingStalePicture && PanelOccurrenceIsCurrent(row);
    }
}
