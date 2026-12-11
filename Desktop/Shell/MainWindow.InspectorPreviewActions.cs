using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    private ActionLabelRow _inspectorSplitActions = null!;
    private Button _inspectorSplitRead = null!, _inspectorSplitGallery = null!, _inspectorSplitQueue = null!, _inspectorSplitMore = null!;
    private GalleryEntry? _inspectorSplitActionEntry;

    private void InitializeInspectorSplitActions()
    {
        _inspectorSplitRead = InspectorPreviewActions.Button("InspectorSplitRead", InspectorPreviewAction.Reader,
            () => InvokeInspectorSplitAction(InspectorPreviewAction.Reader));
        _inspectorSplitGallery = InspectorPreviewActions.Button("InspectorSplitGallery", InspectorPreviewAction.Gallery,
            () => InvokeInspectorSplitAction(InspectorPreviewAction.Gallery));
        _inspectorSplitQueue = InspectorPreviewActions.Button("InspectorSplitQueue", InspectorPreviewAction.Queue,
            () => InvokeInspectorSplitAction(InspectorPreviewAction.Queue));
        _inspectorSplitMore = new Button { Name = "InspectorSplitMore", Classes = { "panel-action" } };
        ContextMenuHost? menu = null;
        _inspectorSplitMore.AttachedToVisualTree += (_, _) =>
            menu = ContextMenuHost.Install(_inspectorSplitMore, BuildInspectorSplitMoreMenu, toggle: true);
        _inspectorSplitMore.Click += (_, e) =>
        {
            e.Handled = true;
            if (_inspectorSplitActionEntry is not { Post: { } post } entry || !InspectorSplitActionIsCurrent(entry)) return;
            if (InspectorPostLink(post.PostId) != null) menu?.Activate();
            else InvokeInspectorSplitAction(InspectorPreviewAction.ShowFile);
        };
        // Label priority follows child order (K1 Reader, K2 Gallery, K3 Queue, More icon only). See minireader-actions-opus-2026-12-07.md §1.3.
        _inspectorSplitActions = new ActionLabelRow
        {
            Name = "InspectorSplitActions", IsVisible = false,
            Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0),
            Children = { _inspectorSplitRead, _inspectorSplitGallery, _inspectorSplitQueue, _inspectorSplitMore }
        };
        _inspectorSplitActions.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Tab) return;
            if (e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, _inspectorSplitMore.IsVisible ? _inspectorSplitMore : _inspectorSplitRead))
                e.Handled = FocusInspectorPreviewTabs();
            else if (e.KeyModifiers == KeyModifiers.Shift && ReferenceEquals(e.Source, _inspectorSplitRead))
                e.Handled = InspectorSplitMedia.Focus(NavigationMethod.Tab);
        };
        InspectorSplitPane.RowDefinitions = new RowDefinitions("*,Auto");
        Grid.SetRow(_inspectorSplitActions, 1);
        InspectorSplitPane.Children.Add(_inspectorSplitActions);
    }

    private void DescribeInspectorSplitActions(GalleryEntry? entry)
    {
        bool hasReply = _inspectorSplitPostId is { } postId && !InspectorRecentList.IsOpeningPost(postId);
        if (!hasReply || entry?.Post?.PostId != _inspectorSplitPostId) entry = null;
        if (!ReferenceEquals(entry, _inspectorSplitActionEntry)) _inspectorSplitMore.ContextMenu?.Close();
        _inspectorSplitActionEntry = entry;
        _inspectorSplitActions.IsVisible = hasReply;
        _inspectorSplitGallery.IsVisible = _inspectorSplitQueue.IsVisible = _inspectorSplitMore.IsVisible = entry != null;
        InspectorSplitMedia.Open.IsVisible = entry == null;
        InspectorPreviewActions.Localize(_inspectorSplitRead, InspectorPreviewAction.Reader);
        if (entry?.Post is not { } currentPost) return;
        string? blocked = TagQueueActions.BlockedReason(entry);
        _inspectorSplitQueue.IsEnabled = blocked == null;
        InspectorPreviewActions.Localize(_inspectorSplitGallery, InspectorPreviewAction.Gallery);
        InspectorPreviewActions.Localize(_inspectorSplitQueue, InspectorPreviewAction.Queue, blocked);
        bool canCopy = InspectorPostLink(currentPost.PostId) != null;
        if (!canCopy) _inspectorSplitMore.ContextMenu?.Close();
        InspectorPreviewActions.PresentSecondary(_inspectorSplitMore, InspectorPreviewActions.SingleSecondary(canCopy, hasFile: true));
    }

    private bool InspectorSplitActionIsCurrent(GalleryEntry entry) => ReferenceEquals(entry, _inspectorSplitActionEntry)
        && ReferenceEquals(entry, InspectorSplitCurrent) && _inspectorSplitPostId == entry.Post?.PostId && AllowsInspectorSplitMedia(entry);

    private ContextMenuBuilder? BuildInspectorSplitMoreMenu()
    {
        if (_inspectorSplitActionEntry is not { Post: { } post } entry || !InspectorSplitActionIsCurrent(entry)) return null;
        if (InspectorPostLink(post.PostId) == null) return null;
        return InspectorPreviewActions.Menu(primary: false, hasPost: true, canCopy: true,
            entry, InvokeInspectorSplitAction, () => InspectorSplitActionIsCurrent(entry));
    }

    private void InvokeInspectorSplitAction(InspectorPreviewAction action)
    {
        if (action == InspectorPreviewAction.Reader && InspectorRecentList.SplitMode
            && InspectorRecentList.SelectedItem is InspectorRecentPost selected && selected.Id == _inspectorSplitPostId)
            OpenActions.Start(() => RunInspectorPostActionAsync(action, selected.Id, null, InspectorSplitMedia), "inspector.split-action");
        else if (_inspectorSplitActionEntry is { Post: { } post } entry && InspectorSplitActionIsCurrent(entry))
            OpenActions.Start(() => RunInspectorPostActionAsync(action, post.PostId, entry, InspectorSplitMedia), "inspector.split-action");
    }

    private string? InspectorPostLink(string postId) => LeadThread is { } lead
        ? PostMenuText.Link(lead.Snapshot.Id, lead.Snapshot.Url, postId) : null;

    private Task RunInspectorPostActionAsync(InspectorPreviewAction action, string postId, GalleryEntry? entry, Control origin)
    {
        if (_inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp) || !InspectorRecentList.IsPostExpanded(postId))
            return Task.CompletedTask;
        if (action == InspectorPreviewAction.Reader) return OpenInspectorPostAsync(postId, origin);
        if (action == InspectorPreviewAction.CopyLink) return CopyInspectorPostLinkAsync(postId);
        if (entry == null || entry.Post?.PostId != postId || entry.Key.Thread != stamp.Capture.Thread
            || InspectorHidesMedia || !AllowsInspectorPixels(stamp.Capture.Thread)) return Task.CompletedTask;
        return action == InspectorPreviewAction.Gallery
            ? OpenInspectorGalleryAsync(entry, origin)
            : RunInspectorFileActionAsync(action, entry);
    }

    private ContextMenu BuildInspectorMediaMenu(GalleryEntry entry, Control origin, Func<bool> current,
        Action openGallery, Action? showInThread, Func<MediaMenuAction, bool>? exclude = null, Func<Task>? rateAndTag = null)
    {
        bool Current() => !_isClosing && current() && _session.AllowsLocalMediaThread(entry.Key.Thread);
        Dictionary<MediaMenuAction, Func<Task>> handlers = new()
        {
            [MediaMenuAction.Open] = MediaSurfaceMenu.Action(openGallery)
        };
        if (showInThread != null) handlers[MediaMenuAction.ShowInThread] = MediaSurfaceMenu.Action(showInThread);
        AddResolvedMediaActions(handlers, entry, origin, Current);
        if (rateAndTag != null) handlers[MediaMenuAction.RateAndTag] = rateAndTag;
        return MediaSurfaceMenu.Build(MediaMenuSurface.Inspector, MediaMenuTarget.Of(entry), Current, handlers,
            present: MediaFileActions.IsPresent(entry), hasPost: entry.Post != null,
            hasProviderPost: GalleryProviderPostUrl(entry) != null, exclude: exclude,
            configure: facts => ResolvedMediaMenuFacts(facts, entry));
    }

    internal void AddResolvedMediaActions(IDictionary<MediaMenuAction, Func<Task>> handlers,
        GalleryEntry entry, Control origin, Func<bool> current)
    {
        void AddFileAction(MediaMenuAction action, Func<Task> run) =>
            handlers[action] = () => current() && MediaFileActions.IsPresent(entry) ? run() : Task.CompletedTask;

        AddFileAction(MediaMenuAction.Favorite, () => WriteInspectorMediaFavoriteAsync(entry, FavoriteKeyAction.Toggle, current));
        AddFileAction(MediaMenuAction.RateAndTag, () => OpenArchiveMediaTagPopoverAsync(entry, origin,
            QuickTagPopoverContext.ContextOf(entry, [entry], null), current, new RateAndTagRequest()));
        AddFileAction(MediaMenuAction.Queue, () => AddGalleryEntryToTagQueueAsync(entry));
        AddFileAction(MediaMenuAction.Export, () => ExportResolvedMediaAsync(entry, origin));
        AddFileAction(MediaMenuAction.CopyFile, () => CopyMediaFileAsync(entry));
        AddFileAction(MediaMenuAction.CopyPath, () => CopyMediaPathAsync(entry));
        if (MediaFileActions.FileName(entry.Asset.OriginalFileName, entry.Asset.Path) is { Length: > 0 } name)
            AddFileAction(MediaMenuAction.CopyFileName, () => CopyMediaFileNameAsync(origin, name));
        AddFileAction(MediaMenuAction.ShowInFolder, MediaSurfaceMenu.Action(() => ShowMediaFolder(entry)));
        AddFileAction(MediaMenuAction.OpenExternal, () => OpenMediaFileExternallyAsync(entry));
        AddFileAction(MediaMenuAction.Details, () => ShowGalleryDetailsAsync(entry));
        handlers[MediaMenuAction.OpenProviderPost] = () => OpenGalleryProviderPostAsync(entry);
        handlers[MediaMenuAction.CopyProviderPost] = () => CopyGalleryProviderPostAsync(entry);
    }

    private Task ExportResolvedMediaAsync(GalleryEntry entry, Control? origin) => ArchivePage.OpenOriginalExportAsync(
        [FavoriteExportAsset.From(entry.Key.Thread, entry.Manifest, entry.Asset)], origin,
        scopeLabel: CommandCatalog.Label("media.export-original"));

    private async Task CopyMediaFileNameAsync(Control origin, string name)
    {
        if (CopyTextForTests is { } copy) await copy(name);
        else await MenuClipboard.CopyAsync(origin, name);
    }

    internal MediaMenuFacts ResolvedMediaMenuFacts(MediaMenuFacts facts, GalleryEntry entry)
    {
        bool unreadable = _session.FavoritesUnreadable;
        string? tagsBlocked = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason) == null
            ? MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(entry.Key.Thread))
            : _session.GetPublishedPrivateTagSnapshot().Snapshot == null ? MediaMenuReasons.TagsUnknown : null;
        return facts with
        {
            FavoriteWired = true,
            Favorite = unreadable ? MediaMenuFavorite.Unknown : EffectiveArchiveFavorite(entry) ? MediaMenuFavorite.On : MediaMenuFavorite.Off,
            FavoriteBlocked = unreadable ? Texts.T("archive.favoritesUnreadable") : null,
            TagsWired = true,
            TagsBlocked = tagsBlocked,
            QueueBlocked = TagQueueActions.BlockedReason(entry),
            OpenExternalBlocked = MediaFileActions.DefaultProgramBlockedReason(entry.Asset.Path)
        };
    }

    private async Task RunInspectorTileActionAsync(InspectorPreviewAction action, GalleryEntry entry, Control origin,
        Func<bool>? stillRequested = null)
    {
        if (_inspectorMediaStamp is not { } stamp || entry.Key.Thread != stamp.Thread) return;
        GalleryEntry[] entries = _inspectorMediaEntries;
        int visit = _inspectorMediaVisit;
        CompiledPostFilters filters = InspectorPostFilters;
        bool mediaOnly = InspectorMediaOnly;
        bool FiltersCurrent() => InspectorPostFiltersReady && filters == InspectorPostFilters && mediaOnly == InspectorMediaOnly;
        bool Current() => stillRequested?.Invoke() != false && visit == _inspectorMediaVisit && stamp == _inspectorMediaStamp && FiltersCurrent()
            && !InspectorHidesMedia && AllowsInspectorPixels(stamp.Thread) && InspectorMediaBody.IsVisible
            && ReferenceEquals(entries, _inspectorMediaEntries) && CanActivateInspectorThread(stamp);
        if (!Current() || !entries.Any(item => item.EntryKey == entry.EntryKey && item.Asset == entry.Asset)) return;

        switch (action)
        {
            case InspectorPreviewAction.Reader when entry.Post is { } post:
                long generation = InspectorReads.Select(stamp);
                ArchivedThreadView? thread = await InspectorReads.ReadThreadAsync(generation, CancellationToken.None);
                if (thread != null && InspectorReads.Accept(generation) && Current())
                    await OpenInspectorReaderAtAsync(thread, post.PostId, origin,
                        stillRequested == null ? FiltersCurrent : () => FiltersCurrent() && stillRequested());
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
        if (action == InspectorPreviewAction.OpenExternal) return OpenMediaFileExternallyAsync(entry);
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
