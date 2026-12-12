using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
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
    private MediaStageBar _inspectorSplitBar = null!;
    private ArchiveFavoriteButton _inspectorSplitFavorite = null!;
    private Button _inspectorSplitGallery = null!, _inspectorSplitMore = null!;
    private GalleryEntry? _inspectorSplitActionEntry;

    /// <summary>
    /// Downloads › Posts uses the same stage bar as Downloads › Media under the same borderless stage (r87): ‹ attachment › · ★ ♡ · … ⤢.
    /// 💬 is absent here because the post stands beside the stage; Reader, Queue and the file actions are in "…".
    /// </summary>
    private void InitializeInspectorSplitActions()
    {
        _inspectorSplitBar = new MediaStageBar("InspectorSplitBar") { Step = delta => StepInspectorSplitStage(delta) };
        _inspectorSplitBar.BindPositionJump(InspectorSplitPane, number => { SelectInspectorSplitMedia(number - 1); });
        _inspectorSplitFavorite = new ArchiveFavoriteButton { Name = "InspectorSplitFavorite", KeyContext = "media" };
        AutomationProperties.SetAutomationId(_inspectorSplitFavorite, _inspectorSplitFavorite.Name);
        _inspectorSplitFavorite.Configure(
            () => InspectorSplitCurrent is { } entry && InspectorSplitIsCurrent(entry)
                && InspectorSplitMedia.IsLocalPictureExposed && !InspectorSplitMedia.IsShowingStalePicture && !_session.FavoritesUnreadable,
            () => InspectorSplitCurrent is { } entry && InspectorSplitMedia.IsLocalPictureExposed
                && !InspectorSplitMedia.IsShowingStalePicture && EffectiveArchiveFavorite(entry),
            () => InspectorSplitCurrent is { } entry
                ? WriteInspectorMediaFavoriteAsync(entry, FavoriteKeyAction.Toggle, () => InspectorSplitIsCurrent(entry)
                    && InspectorSplitMedia.IsLocalPictureExposed && !InspectorSplitMedia.IsShowingStalePicture) : Task.CompletedTask,
            hold: () => !_isClosing && _session.FavoritesUnreadable ? FavoriteStarHold.Unreadable : FavoriteStarHold.None);
        _inspectorSplitGallery = InspectorPreviewActions.Button("InspectorSplitGallery", InspectorPreviewAction.Gallery,
            _ => OpenCurrentInspectorSplitGallery(), toolbar: true);
        _inspectorSplitMore = MediaStageBar.MoreButton("InspectorSplitMore", origin =>
        {
            FlushInspectorSplitFollow();
            if (InspectorSplitCurrent is not { } entry || !InspectorSplitIsCurrent(entry)) return BuildInspectorSplitPostMenu();
            return InspectorSplitMediaMenu(entry, origin, () => InspectorSplitIsCurrent(entry));
        });
        _inspectorSplitBar.Attach(MediaStageSlot.Rate, _inspectorSplitRateAndTag);
        _inspectorSplitBar.Attach(MediaStageSlot.Favorite, _inspectorSplitFavorite);
        _inspectorSplitBar.EnableRating();
        _inspectorSplitBar.Attach(MediaStageSlot.More, _inspectorSplitMore);
        _inspectorSplitBar.Attach(MediaStageSlot.Enlarge, _inspectorSplitGallery);
        _inspectorSplitBar.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Tab) return;
            if (e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, _inspectorSplitGallery)
                && !InspectorSplitMedia.CanExposeStageSections)
                e.Handled = FocusInspectorPreviewTabs();
        };
        InspectorSplitPane.Children.Add(InspectorSplitMedia.PlaceStageSections(InspectorSplitMedia, _inspectorSplitBar));
        ConfigureInspectorSections(InspectorSplitMedia, posts: true);
    }

    private void PresentInspectorInlineStageDecisions(MediaStageBar bar, GalleryEntry? entry, Func<bool> current)
    {
        bool Current() => !_isClosing && entry != null && current() && AllowsInspectorPixels(entry.Key.Thread);
        if (bar.Favorite is ArchiveFavoriteButton favorite)
            favorite.Configure(() => Current() && !_session.FavoritesUnreadable,
                () => Current() && EffectiveArchiveFavorite(entry!),
                () => Current() ? WriteInspectorMediaFavoriteAsync(entry!, FavoriteKeyAction.Toggle, Current) : Task.CompletedTask);
        if (entry == null || !Current())
        {
            bar.PresentRating(null, null);
            return;
        }

        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        try
        {
            int? rating = _session.GetMediaRating(key);
            bar.PresentRating(rating, _ratingChanges.Contains(key) || entry.Asset.PreviewOnly ? null : WriteRating, entry.EntryKey);
        }
        catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException or ArgumentException)
        {
            bar.PresentRating(null, null);
        }

        async Task WriteRating(int? value)
        {
            if (!Current()) return;
            try
            {
                await using var original = await GallerySidebarOriginal.OpenAsync(entry, CancellationToken.None);
                if (Current()) await RateMediaPageEntryAsync(entry, value);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (Current()) ShowNotification(Texts.T("notification.error"), error.Message,
                    NotificationType.Error, operation: "media.rating");
            }
            finally
            {
                if (Current()) PresentInspectorInlineStageDecisions(bar, entry, current);
            }
        }
    }

    private void DescribeInspectorSplitActions(GalleryEntry? entry)
    {
        // r86: a reply without media still gets its actions on the stage (the row height stays put); r87: through the shared bar.
        bool hasReply = _inspectorSplitPostId is { } postId && !InspectorRecentList.IsOpeningPost(postId);
        if (entry?.Post?.PostId != _inspectorSplitPostId) entry = null;
        if (!ReferenceEquals(entry, _inspectorSplitActionEntry)) _inspectorSplitMore.ContextMenu?.Close();
        _inspectorSplitActionEntry = entry;
        _inspectorSplitBar.IsVisible = entry != null || hasReply;
        _inspectorSplitGallery.IsVisible = _inspectorSplitFavorite.IsVisible = entry != null;
        InspectorPreviewActions.Localize(_inspectorSplitGallery, InspectorPreviewAction.Gallery);
        if (_inspectorSplitGallery.Content is IconLabel label) label.Label.IsVisible = false;
        _inspectorSplitFavorite.Refresh();
        RefreshInspectorSplitRateAndTag();
        PresentInspectorSplitPosition();
    }

    /// <summary>Position of the shown attachment within its post; ‹ › go on to the neighbouring post with media at either end.</summary>
    private void PresentInspectorSplitPosition()
    {
        int index = InspectorSplitPosition, count = InspectorSplitMediaCount;
        _inspectorSplitBar.SetPosition(index, count, count > 0 ? Texts.T("reader.sidebar.position", index, count) : null, InspectorSplitCurrent);
        if (count > 0)
        {
            _inspectorSplitBar.Previous.IsEnabled = index > 1 || InspectorRecentList.HasMediaPost(-1);
            _inspectorSplitBar.Next.IsEnabled = index < count || InspectorRecentList.HasMediaPost(1);
        }
    }

    /// <summary>‹ › and the arrow keys: the next attachment, then the next post with media; list and stage stay in step.</summary>
    private bool StepInspectorSplitStage(int delta)
    {
        FlushInspectorSplitFollow();
        int count = InspectorSplitMediaCount;
        int target = _inspectorSplitIndex + Math.Sign(delta);
        if (count > 0 && target >= 0 && target < count) return SelectInspectorSplitMedia(target);
        if (InspectorRecentList.MediaPostEntries(Math.Sign(delta), out string? postId) is not { } entries || postId == null) return false;
        _inspectorMediaJump = (delta < 0 ? entries[^1] : entries[0]).EntryKey;
        if (!InspectorRecentList.TryRevealPost(postId, _inspectorMediaJump)) return false;
        FlushInspectorSplitFollow();
        return true;
    }

    private bool InspectorSplitActionIsCurrent(GalleryEntry entry) => ReferenceEquals(entry, _inspectorSplitActionEntry)
        && ReferenceEquals(entry, InspectorSplitCurrent) && _inspectorSplitPostId == entry.Post?.PostId && AllowsInspectorSplitMedia(entry);

    /// <summary>"…" of a reply without media: its post actions (reader, copy link), as r86 kept them on the stage.</summary>
    private ContextMenu? BuildInspectorSplitPostMenu()
    {
        if (_inspectorSplitPostId is not { } postId || InspectorRecentList.IsOpeningPost(postId)) return null;
        string expected = postId;
        return InspectorPreviewActions.Menu(primary: true, hasPost: true, canCopy: InspectorPostLink(postId) != null, entry: null,
            InvokeInspectorSplitAction, () => _inspectorSplitPostId == expected && _inspectorSplitActionEntry == null).Build();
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
        Action openGallery, Action? showInThread, Func<MediaMenuAction, bool>? exclude = null, Func<Task>? rateAndTag = null,
        IReadOnlyList<Control>? extraItems = null, IReadOnlyList<Control>? leadingItems = null)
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
            hasProviderPost: GalleryProviderPostUrl(entry) != null, exclude: exclude, extraItems: extraItems,
            configure: facts => ResolvedMediaMenuFacts(facts, entry), leadingItems: leadingItems,
            variant: leadingItems != null ? MediaMenuVariant.Stage : MediaMenuVariant.Standard);
    }

    internal void AddResolvedMediaActions(IDictionary<MediaMenuAction, Func<Task>> handlers,
        GalleryEntry entry, Control origin, Func<bool> current)
    {
        void AddFileAction(MediaMenuAction action, Func<Task> run) =>
            handlers[action] = () => current() && MediaFileActions.IsPresent(entry) ? run() : Task.CompletedTask;

        AddFileAction(MediaMenuAction.Favorite, () => WriteInspectorMediaFavoriteAsync(entry, FavoriteKeyAction.Toggle, current));
        AddFileAction(MediaMenuAction.RateAndTag, () => OpenResolvedMediaRateAndTagAsync(entry, origin, current));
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

    internal Task OpenResolvedMediaRateAndTagAsync(GalleryEntry entry, Control origin, Func<bool> current) =>
        OpenArchiveMediaTagPopoverAsync(entry, origin, QuickTagPopoverContext.ContextOf(entry, [entry], null), current, new RateAndTagRequest());

    internal Task ExportResolvedMediaAsync(GalleryEntry entry, Control? origin) => ArchivePage.OpenOriginalExportAsync(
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
