using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private string? InspectorPostLink(string postId) => LeadThread is { } lead
        ? PostMenuText.Link(lead.Snapshot.Id, lead.Snapshot.Url, postId) : null;

    private Task RunInspectorPostActionAsync(InspectorPreviewAction action, string postId, GalleryEntry? entry, Control origin)
    {
        if (_inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp) || !InspectorRecentList.IsPostExpanded(postId))
            return Task.CompletedTask;
        if (action == InspectorPreviewAction.CopyLink) return CopyInspectorPostLinkAsync(postId);
        if (entry == null || entry.Post?.PostId != postId || entry.Key.Thread != stamp.Capture.Thread
            || InspectorHidesMedia || !AllowsInspectorPixels(stamp.Capture.Thread)) return Task.CompletedTask;
        return action == InspectorPreviewAction.Gallery
            ? OpenInspectorGalleryAsync(entry, origin)
            : RunInspectorFileActionAsync(action, entry);
    }

    private async Task RunInspectorTileActionAsync(InspectorPreviewAction action, GalleryEntry entry, Control origin)
    {
        if (_inspectorMediaStamp is not { } stamp || entry.Key.Thread != stamp.Thread) return;
        GalleryEntry[] entries = _inspectorMediaEntries;
        int visit = _inspectorMediaVisit;
        CompiledPostFilters filters = InspectorPostFilters;
        bool mediaOnly = InspectorMediaOnly;
        bool FiltersCurrent() => InspectorPostFiltersReady && filters == InspectorPostFilters && mediaOnly == InspectorMediaOnly;
        bool Current() => visit == _inspectorMediaVisit && stamp == _inspectorMediaStamp && FiltersCurrent()
            && !InspectorHidesMedia && AllowsInspectorPixels(stamp.Thread) && InspectorMediaBody.IsVisible
            && ReferenceEquals(entries, _inspectorMediaEntries) && CanActivateInspectorThread(stamp);
        if (!Current() || !entries.Any(item => item.EntryKey == entry.EntryKey && item.Asset == entry.Asset)) return;

        switch (action)
        {
            case InspectorPreviewAction.Reader when entry.Post is { } post:
                long generation = InspectorReads.Select(stamp);
                ArchivedThreadView? thread = await InspectorReads.ReadThreadAsync(generation, CancellationToken.None);
                if (thread != null && InspectorReads.Accept(generation) && Current())
                    await OpenInspectorReaderAtAsync(thread, post.PostId, origin, FiltersCurrent);
                break;
            case InspectorPreviewAction.Gallery:
                await OpenMediaGalleryAsync(entries, entry.EntryKey, origin, stillRequested: Current);
                break;
            case InspectorPreviewAction.CopyLink when entry.Post is { } linked:
                await CopyInspectorPostLinkAsync(linked.PostId);
                break;
            default:
                await RunInspectorFileActionAsync(action, entry);
                break;
        }
    }

    private Task RunInspectorFileActionAsync(InspectorPreviewAction action, GalleryEntry entry)
    {
        if (action == InspectorPreviewAction.Queue && TagQueueActions.BlockedReason(entry) == null)
            return AddGalleryEntryToTagQueueAsync(entry);
        if (action == InspectorPreviewAction.ShowFile) ShowMediaFolder(entry);
        return Task.CompletedTask;
    }

    private async Task CopyInspectorPostLinkAsync(string postId)
    {
        if (InspectorPostLink(postId) is not { } link) return;
        bool copied;
        if (CopyTextForTests is { } seam)
        {
            await seam(link);
            copied = true;
        }
        else copied = await MenuClipboard.CopyAsync(this, link);
        if (!_isClosing)
            ShowNotification(Texts.T(copied ? "notification.session" : "notification.error"),
                Texts.T(copied ? "post.copy.linkDone" : "post.copy.failed"),
                copied ? NotificationType.Success : NotificationType.Warning, operation: "inspector.copy-post-link");
    }
}
