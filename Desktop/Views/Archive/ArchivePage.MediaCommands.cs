using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public partial class ArchivePage
{
    internal ContextMenu? ArchiveMediaMenu => _mediaMenuPresenter.Menu;
    internal MediaMenuSession? ArchiveMediaMenuSession => _mediaMenuPresenter.Session;
    internal Func<GalleryEntry, bool>? IsArchiveFavorite { get; set; }
    /// <summary>
    /// True when the favorites file could not be read: every star of the page is then off (disabled, its tooltip says why) and the favorite keys refuse.
    /// Null (nothing wired) counts as readable. Never throws.
    /// </summary>
    internal Func<bool>? ArchiveFavoritesUnreadable { get; set; }
    internal Func<GalleryEntry, Task>? ToggleArchiveFavoriteAsync { get; set; }
    internal Func<GalleryEntry, Task>? EditArchiveMediaTagsAsync { get; set; }
    /// <summary>
    /// Opens the "Rate and tag" popover (the shell owns the tag session and the favourite and rating writes) for one file: the exact entry, the
    /// tile or attachment it opened on, the context of the suggestions, the page guard and how it was asked for (stars focused, why it cannot be tagged). Completes when the popover closed. Null opens the tag dialog of
    /// <see cref="EditArchiveMediaTagsAsync"/> instead.
    /// </summary>
    internal Func<GalleryEntry, Control, TagContext, Func<bool>, RateAndTagRequest, Task>? TagPopoverAsync { get; set; }
    /// <summary>
    /// The favourite and rating row of a "Rate and tag" popover over these files (one decision session the popover disposes); the shell supplies it. Null
    /// leaves the selection popover without the row.
    /// </summary>
    internal Func<IReadOnlyList<GalleryEntry>, QuickTagInitialFocus, QuickTagPopoverDecision?>? DecisionFor { get; set; }
    /// <summary>Limits and suggestions of the selection's tag popover (the shell binds the saved settings); unset uses the defaults.</summary>
    internal Func<TagContext, QuickTagPopoverOptions>? TagPopoverOptions { get; set; }
    /// <summary>Copies a saved file's path to the clipboard and says so; supplied by the shell.</summary>
    internal Func<string, Task>? CopyFilePathAsync { get; set; }
    internal Func<GalleryEntry, Task>? CopyOriginalFileAsync { get; set; }
    internal Func<GalleryEntry, Task>? OpenMediaPostSourceAsync { get; set; }
    internal Func<GalleryEntry, Task>? CopyMediaPostSourceAsync { get; set; }
    internal Func<GalleryEntry, Task>? OpenMediaExternallyAsync { get; set; }
    /// <summary>Opens the local similarity results for the chosen archive/reader medium (supplied by the shell).</summary>
    internal Action<GalleryEntry>? FindSimilarMediaRequested { get; set; }
    private readonly Dictionary<FavoriteAssetKey, string> _favoriteErrors = new();
    internal void ClearFavoriteError(FavoriteAssetKey key)
    {
        if (_favoriteErrors.Remove(key)) RefreshArchiveFavoriteControls();
    }

    private void ConfigureArchiveMediaFavorites()
    {
        if (_thread == null) return;
        // Normal reads initialize the delegates before publishing the rows.
        if (_assets is not ArchiveAssetInventory) InitializeArchiveMediaFavorites(_thread.Summary, _assets, CancellationToken.None);
        RefreshRealizedArchiveFavorites();
        RefreshMediaSidebarDecisions();
    }

    private void InitializeArchiveMediaFavorites(ArchiveThreadSummary summary, IReadOnlyList<ArchiveAssetRow> rows, CancellationToken token)
    {
        Func<bool> available = () => _available && !_ended && ToggleArchiveFavoriteAsync != null && ArchiveFavoritesUnreadable?.Invoke() != true;
        Func<FavoriteStarHold> hold = () => ArchiveFavoritesUnreadable?.Invoke() == true ? FavoriteStarHold.Unreadable : FavoriteStarHold.None;
        foreach (ArchiveAssetRow row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.FavoriteEntry != null) continue;
            GalleryEntry entry = ArchiveFavoriteEntry(summary, row);
            row.FavoriteEntry = entry;
            row.FavoriteAvailable = available;
            row.FavoriteHold = hold;
            row.IsFavorite = () => IsArchiveFavorite?.Invoke(entry) == true;
            row.ToggleFavoriteAsync = () => ToggleArchiveMediaFavoriteAsync(entry);
            row.FavoriteError = () => _favoriteErrors.GetValueOrDefault(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset));
        }
    }

    private static GalleryEntry ArchiveFavoriteEntry(ArchiveThreadSummary summary, ArchiveAssetRow row) =>
        new(new GalleryAssetKey(summary.Id, row.Manifest.Directory, row.Asset.AssetId),
            row.Manifest, row.Asset, null, null, !row.Asset.IsCurrent, true) { ThreadUrl = summary.Url };

    private void ConfigureReaderAttachmentFavorite(ArchiveThreadSummary summary, MediaRead read, string postId, ArchiveAttachmentRow row)
    {
        MediaReadAttempt? resolvedAttempt = null;
        GalleryEntry? entry = null;
        GalleryEntry? SavedEntry()
        {
            if (_ended || !ReferenceEquals(read, _mediaRead)) return null;
            MediaReadAttempt attempt = read.Attempt;
            Task<IReadOnlyList<ArchiveAssetRow>> ready = attempt.Ready.Task;
            if (!ready.IsCompletedSuccessfully) return null;
            if (row.DisplayEntry is { IsDifferentSavedVersion: true } displayed) return displayed;
            if (!ReferenceEquals(attempt, resolvedAttempt))
            {
                entry = FindMatchingAsset(summary.Id, postId, row.Attachment, ready.Result) is { } match
                    ? ArchiveFavoriteEntry(summary, match) : null;
                resolvedAttempt = attempt;
            }
            return entry;
        }

        row.FavoriteAvailable = () => _available && ToggleArchiveFavoriteAsync != null
            && ArchiveFavoritesUnreadable?.Invoke() != true && SavedEntry() != null;
        row.FavoriteHold = () => ArchiveFavoritesUnreadable?.Invoke() == true ? FavoriteStarHold.Unreadable
            : _mediaLoading && ReferenceEquals(read, _mediaRead) && SavedEntry() == null ? FavoriteStarHold.Loading : FavoriteStarHold.None;
        row.IsFavorite = () => SavedEntry() is { } saved && IsArchiveFavorite?.Invoke(saved) == true;
        row.ToggleFavoriteAsync = () => SavedEntry() is { } saved ? ToggleArchiveMediaFavoriteAsync(saved) : Task.CompletedTask;
        row.FavoriteError = () => SavedEntry() is { } saved
            ? _favoriteErrors.GetValueOrDefault(FavoriteAssetKey.From(saved.Key.Thread, saved.Asset)) : null;
    }

    // <paramref name="selected"/> null: the toggle of the stars and menus; a value (the favourite keys): that explicit target (the toggle only when the host wired no setter).
    private async Task ToggleArchiveMediaFavoriteAsync(GalleryEntry entry, bool? selected = null)
    {
        if (ToggleArchiveFavoriteAsync == null) return;
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        _favoriteErrors.Remove(key);
        RefreshRealizedArchiveFavorites();
        try { await (selected is { } target && SetArchiveFavoriteAsync is { } set ? set(entry, target) : ToggleArchiveFavoriteAsync(entry)); }
        catch (Exception error)
        {
            _favoriteErrors[key] = error.Message;
            RefreshRealizedArchiveFavorites();
            throw;
        }
        RefreshArchiveFavoriteControls();
    }

    internal void RefreshArchiveFavoriteControls()
    {
        RefreshRealizedArchiveFavorites();
        if (_archiveFavoritesOnly) RenderMedia();
    }

    private void RefreshRealizedArchiveFavorites()
    {
        List<ArchiveAttachmentView> attachments = new();
        List<ArchiveMediaTileView> tiles = new();
        PerformanceDiagnostics.Record("archive.reader.favorite.controls", "scan");
        foreach (Visual control in ArchiveReaderPane.GetVisualDescendants())
        {
            if (control is ArchiveAttachmentView attachment) attachments.Add(attachment);
            else if (control is ArchiveMediaTileView tile) tiles.Add(tile);
        }
        // Refresh can update the visuals of a row. Finish traversing before invoking either callback.
        foreach (ArchiveAttachmentView attachment in attachments) attachment.RefreshFavorite();
        foreach (ArchiveMediaTileView tile in tiles) tile.RefreshFavorite();
        _mediaSidebar?.RefreshFavorite();
    }

    private void InitializeArchiveMediaCommands()
    {
        AddHandler(ContextRequestedEvent, OnArchiveMediaContextRequested, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnArchiveMediaControlPress, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnArchiveMediaContextKey, RoutingStrategies.Tunnel);
        AddHandler(ArchiveMediaTileView.RateAndTagRequestedEvent, OnTileRateAndTagRequested);
    }

    private void OnArchiveMediaControlPress(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control surface || e.Source is not Control source || !ContextClick.IsMacControlPress(e, surface)) return;
        Control[] path = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (path.Any(control => control is ArchiveAttachmentView || control.Name is "ArchiveMediaGrid" or "ArchiveMediaTiles")
            || IsSidebarStripSource(path))
            ContextClick.RequestOnMacControlPress(e, surface);
    }

    // The rating caption of a tile (dead-affordance audit 15.11.) opens "Rate and tag" on that tile.
    private void OnTileRateAndTagRequested(object? sender, RoutedEventArgs e)
    {
        if (_ended || !_available || _thread == null || e.Source is not ArchiveMediaTileView { DataContext: ArchiveAssetRow row } tile) return;
        e.Handled = true;
        ArchiveMediaSubject subject = ResolveArchiveMediaSubject(row, null, null);
        ArchiveAssetRow[]? selection = SeveralSelectedWith(row, null);
        Action<string> report = CaptureActionErrorReporter();
        OpenActions.Start(OpenAsync, "archive.media.rateAndTag");
        async Task OpenAsync()
        {
            try { await OpenRateAndTagAsync(subject, tile, selection, initialFocus: QuickTagInitialFocus.TagInput); }
            catch (Exception error) { report(error.Message); }
        }
    }

    // The Menu key and Shift+F10 open the same media menu as a right-click, for the focused row or attachment.
    private void OnArchiveMediaContextKey(object? sender, KeyEventArgs e)
    {
        _sidebarPointerContext.Reset(); // a key ends a pointer gesture whose release never came
        if (_ended || !_available || IsReaderDialogOpen || e.Source is not Control source || !MediaMenuPresenter.IsContextKey(e)) return;
        Control[] path = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (_mediaSidebar is { } sidebar && IsMediaSidebarSource(source))
        {
            if (SidebarChildOwnsContext(source, sidebar)) return;
            if (sidebar.IsShowingStalePicture && !path.Contains(sidebar.Strip)) { ContextClick.RejectKeyPress(sidebar, e); return; }
        }
        if (!path.Any(control => control is ArchiveAttachmentView || control.Name is "ArchiveMediaGrid" or "ArchiveMediaTiles")
            && SidebarMediaContext(path) == null && !IsSidebarStripSource(path)
            && (SavedMediaSidebarRow == null || !IsMediaSidebarSource(source))) return;
        ContextRequestedEventArgs request = new() { RoutedEvent = ContextRequestedEvent };
        source.RaiseEvent(request);
        e.Handled = request.Handled;
        if (e.Handled) ContextClick.ConsumeOpeningKeyRelease(_mediaMenuPresenter.Menu, e.Key);
    }

    // The sidebar's right click, anywhere in it (picture, video row, header line, the card's edge; a thumbnail of the strip keeps its own request, which
    // selects it first): the press itself opens the menu (nothing the player does with the pointer can swallow it), and the ContextRequested that Avalonia
    // sends while it processes the release of that click is consumed once. The flag lives from the press until that release is through: Avalonia 12 sends the
    // request on the release (a click lasts far longer than a Background tick), so a flag that was dropped right after the press let the release re-open the menu
    // in place of the first one. The shared gate (PressOpenedContextGate) is the one the media page's grid and panel use.
    private readonly PressOpenedContextGate _sidebarPointerContext = new();

    private void OnSidebarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _sidebarPointerContext.BeginPress(); // each press starts its own gesture
        if (e.Handled || _ended || !_available || !_mediaSidebarShown || _mediaSidebar is not { } sidebar || e.Source is not Control source
            || !ContextClick.IsPress(e, sidebar) || SidebarChildOwnsContext(source, sidebar)) return;
        Control[] ancestors = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (IsSidebarStripSource(ancestors))
        {
            ContextClick.RequestOnMacControlPress(e, sidebar);
            return;
        }
        if (!sidebar.IsShowingStalePicture)
        {
            ContextRequestedEventArgs request = new(e) { RoutedEvent = ContextRequestedEvent };
            source.RaiseEvent(request);
            if (!request.Handled) return;
        }
        e.Handled = true;
        _sidebarPointerContext.MenuOpenedByPress(ContextClick.Button(e, sidebar));
    }

    // The release of that right click: the request Avalonia sends with it comes through the handlers after this one, so the gate ends after it
    // (only the right button: e.InitialPressMouseButton != MouseButton.Right leaves it open).
    private void OnSidebarPointerReleased(object? sender, PointerReleasedEventArgs e) => _sidebarPointerContext.Released(e.InitialPressMouseButton);

    private bool SidebarChildOwnsContext(Control source, ReaderMediaSidebar sidebar) =>
        MediaMenuPresenter.IsNativeTextSource(source) || sidebar.IsInfoMenuSource(source)
        || ItemActivation.IsOwnedByInteractivePart(source, sidebar) && !sidebar.IsMediaSurfaceSource(source, _sidebarVideo);

    private void InvalidateSidebarMediaMenu()
    {
        if (_mediaSidebar is { } sidebar && ReferenceEquals(_mediaMenuPresenter.Origin, sidebar.FrameArea))
            _mediaMenuPresenter.Invalidate();
    }

    private async Task OpenThreadListMediumAsync(ArchiveAttachmentRow row, Control origin)
    {
        if (row.DisplayEntry is not { } entry || OpenMediaGallery is not { } open) return;
        bool Current() => ArchiveListAcceptsQuickInput() && !_obscuredByGallery
            && origin.IsAttachedToVisualTree() && origin.IsEffectivelyVisible
            && (origin is not ArchiveAttachmentView view || ReferenceEquals(view.DataContext, row))
            && ReferenceEquals(row.DisplayEntry, entry);
        if (!Current()) return;
        Func<bool> guard = Current;
        GallerySelectionGuard = guard;
        try { await open([entry], entry.EntryKey, origin); }
        finally { if (ReferenceEquals(GallerySelectionGuard, guard)) GallerySelectionGuard = null; }
    }

    private void ShowThreadListMediumMenu(ArchiveAttachmentView view, ArchiveAttachmentRow row, bool keyboard)
    {
        GalleryEntry? entry = row.DisplayEntry;
        bool Current() => ArchiveListAcceptsQuickInput() && view.IsAttachedToVisualTree() && view.IsEffectivelyVisible
            && ReferenceEquals(view.DataContext, row) && ReferenceEquals(row.DisplayEntry, entry);
        Dictionary<MediaMenuAction, Func<Task>> handlers = new();
        if (entry != null)
        {
            if (OpenMediaGallery != null) handlers[MediaMenuAction.Open] = () => OpenThreadListMediumAsync(row, view);
            MediaSurfaceMenu.AddFileName(handlers, view, entry);
            if (CopyFilePathAsync != null) handlers[MediaMenuAction.CopyPath] = () => CopyFilePathAsync(entry.Asset.Path);
            if (OpenMediaExternallyAsync != null && MediaFileActions.DefaultProgramBlockedReason(entry.Asset.Path) == null)
                handlers[MediaMenuAction.OpenExternal] = () => OpenMediaExternallyAsync(entry);
            if (_openFolder != null && Path.GetDirectoryName(entry.Asset.Path) != null)
                handlers[MediaMenuAction.ShowInFolder] = MediaSurfaceMenu.Action(() => TryShowMediaInFolder(entry.Asset));
        }
        ContextMenu menu = MediaSurfaceMenu.Build(MediaMenuSurface.ArchiveThreadPreview,
            entry == null ? null : MediaMenuTarget.Of(entry), Current, handlers,
            out MediaMenuSession session, present: entry != null);
        if (keyboard) menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        _mediaMenuPresenter.Show(menu, session, view, attachToOrigin: true);
    }

    private void OnArchiveMediaContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _ended || !_available || e.Source is not Control source) return;
        // Text inputs and selectable text keep their own native menu.
        if (MediaMenuPresenter.IsNativeTextSource(source)) return;
        // The speed button of a player in a post has its own menu of 0.25× to 4×: the medium menu of the attachment must not claim its right click.
        if (StageVideoKeys.IsSpeedControl(source)) return;
        Control[] ancestors = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (_mediaSidebar is { } sidebar && IsMediaSidebarSource(source))
        {
            if (SidebarChildOwnsContext(source, sidebar)) return;
            if (_sidebarPointerContext.TryConsume() || sidebar.IsShowingStalePicture && !ancestors.Contains(sidebar.Strip))
            {
                e.Handled = true;
                return;
            }
        }
        ArchiveAttachmentView? attachmentView = ancestors.OfType<ArchiveAttachmentView>().FirstOrDefault();
        ArchiveAttachmentRow? attachment = attachmentView?.DataContext as ArchiveAttachmentRow;
        if (attachmentView != null && attachment is { Compact: true } && ancestors.Contains(ArchiveThreads))
        {
            e.Handled = true;
            ShowThreadListMediumMenu(attachmentView, attachment, keyboard: !e.TryGetPosition(source, out _));
            return;
        }
        ArchiveAssetRow? asset = ancestors.Select(control => control.DataContext).OfType<ArchiveAssetRow>().FirstOrDefault();
        Control? origin = attachmentView;
        if (asset != null) origin = ancestors.First(control => control.DataContext is ArchiveAssetRow);
        bool keyboard = !e.TryGetPosition(source, out _);
        if (asset == null && attachment == null && keyboard)
        {
            Control? list = ancestors.FirstOrDefault(control => control.Name is "ArchiveMediaGrid" or "ArchiveMediaTiles");
            // No pointer: the menu is for the focused file of the list (the Menu key or Shift+F10), which may be one of several selected.
            asset = list == null ? null : SelectedMediaRow();
            origin = list;
        }
        string? postId = ancestors.Select(control => control.DataContext).OfType<ArchivePostRow>().FirstOrDefault()?.Id;
        // The medium of the media sidebar: the same menu as the attachment it shows in its post (right-click, Menu key, Shift+F10).
        ReaderInlineVideoSlot? playback = attachmentView?.InlineVideoForKeys();
        if (attachment == null && asset == null && ActionableSavedMediaSidebarRow is { } saved && IsMediaSidebarSource(source))
        {
            asset = saved; origin = _mediaSidebar?.FrameArea; playback = _sidebarVideo;
        }
        // A thumbnail of the sidebar's strip: the menu of that file, not of the one shown (right-click, Menu key, Shift+F10).
        else if (attachment == null && asset == null && IsSidebarStripSource(ancestors))
        {
            if (SidebarStripContext(ancestors, keyboard) is not { } thumbnail) { e.Handled = true; return; }
            attachment = thumbnail.Attachment; postId = thumbnail.PostId; origin = thumbnail.Origin; playback = thumbnail.Shown ? _sidebarVideo : null;
        }
        else if (attachment == null && asset == null && SidebarMediaContext(ancestors, keyboard) is { } shown)
        {
            attachment = shown.Attachment; postId = shown.PostId; origin = shown.Origin; playback = _sidebarVideo;
        }
        if (attachment != null) asset = _selectedThread == null || postId == null ? null : FindMatchingAsset(_selectedThread, postId, attachment.Attachment, _assets);
        if (asset == null && attachment == null) return;
        if (_selectedThread == null || _thread == null || origin == null) return;
        e.Handled = true;
        // Pointer menus in the Media tab own their target before menu facts are
        // frozen. Inline reader activation and keyboard selection stay untouched.
        if (!keyboard && attachment == null && asset != null
            && ancestors.Any(control => ReferenceEquals(control, VisibleMediaList)))
        {
            if (!SelectedMediaRows().Contains(asset)) SetMediaSelection(new[] { asset });
            _mediaLead = asset;
            Control? item = ancestors.FirstOrDefault(control => control is ListBoxItem or DataGridRow);
            DataGridCell? cell = ancestors.OfType<DataGridCell>().FirstOrDefault()
                ?? item?.GetVisualDescendants().OfType<DataGridCell>().FirstOrDefault(candidate => candidate.IsEffectivelyVisible);
            if (cell != null) cell.Focusable = true;
            if (cell?.Focus(NavigationMethod.Pointer) != true) item?.Focus();
            UpdateActions();
            FollowSavedMediaSelection();
        }
        (ContextMenu menu, MediaMenuSession session) = BuildArchiveMediaMenu(asset, attachment, origin, postId, ArchiveMenuSurface(ancestors, attachment),
            IsMediaSidebarSource(source) ? null : SeveralSelectedWith(asset, attachment), playback);
        if (keyboard) menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        _mediaMenuPresenter.Show(menu, session, origin);
    }

    private readonly MediaMenuPresenter _mediaMenuPresenter = new();

    // The selection the menu also offers its selection actions for: only when the file it opens on is one of several selected files.
    private ArchiveAssetRow[]? SeveralSelectedWith(ArchiveAssetRow? asset, ArchiveAttachmentRow? attachment)
    {
        if (attachment != null || asset == null) return null;
        IReadOnlyList<ArchiveAssetRow> selected = SelectedMediaRows();
        return ArchiveMediaSelection.IsSeveral(selected, asset) ? selected.ToArray() : null;
    }

    private static MediaMenuSurface ArchiveMenuSurface(Control[] ancestors, ArchiveAttachmentRow? attachment) =>
        attachment != null ? MediaMenuSurface.ArchiveInline
        : ancestors.Any(control => control.Name == "ArchiveMediaTiles") ? MediaMenuSurface.ArchiveTiles
        : MediaMenuSurface.ArchiveTable;

    private bool TryRouteArchiveMediaShortcut(Control owner, KeyEventArgs e)
    {
        if (e.Handled || CommandRouter.IsNativeInput(e.Source, e.Key) || IsReaderDialogOpen) return false;
        string[] ids = { "favorites.toggle", "media.tags.edit", "media.queue.add", PhotoSimilarityMenu.CommandId, "media.export-original", "media.show-in-folder", "media.copy-path", "media.details", "gallery.show-in-thread" };
        if (!ids.Any(id => CommandBindings.Matches(e, id))) return false;
        Control[] ancestors = (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<Control>().ToArray() ?? Array.Empty<Control>();
        if (CommandBindings.Matches(e, "media.tags.edit") && IsMediaSidebarSource(e.Source) && _mediaSidebar is { } sidebar
            && !ancestors.Contains(sidebar.Strip))
        {
            e.Handled = true;
            OpenActions.Start(sidebar.EditTagsAsync, "media.tags.edit");
            return true;
        }
        // The same medium R and M / U / F act on (ReaderMediumAt). With the post card focused, only the tag key, Q and Find similar reach the post's medium: the other
        // gestures are the post's own there (copy link, export, folder, T, I).
        bool queue = CommandBindings.Matches(e, "media.queue.add");
        bool similar = CommandBindings.Matches(e, PhotoSimilarityMenu.CommandId);
        if (e.Source is not Control source
            || ReaderMediumAt(ancestors, source, selectedPost: queue || similar || CommandBindings.Matches(e, "media.tags.edit")) is not { } medium) return false;
        // A medium is there but the page is loading: the key is the medium's and waits for nothing (a key without a medium is left to the post).
        if (_busy) { e.Handled = true; return true; }
        (ArchiveAssetRow? asset, ArchiveAttachmentRow? attachment, string? postId, Control origin) = medium;
        // Ctrl+Shift+T: the same combined popover as "Rate and tag…", with the tag field focused instead of the stars.
        if (CommandBindings.Matches(e, "media.tags.edit"))
        {
            e.Handled = true;
            ArchiveMediaSubject subject = ResolveArchiveMediaSubject(asset, attachment, postId);
            Action<string> reportTagError = CaptureActionErrorReporter();
            _ = RunTagShortcutAsync();
            return true;
            async Task RunTagShortcutAsync()
            {
                try { await OpenRateAndTagAsync(subject, origin, SeveralSelectedWith(asset, attachment), initialFocus: QuickTagInitialFocus.TagInput, attachment?.Label); }
                catch (Exception error) { reportTagError(error.Message); }
            }
        }
        // Q (KB-04): the Media page's and the gallery's key, on the medium the focus stands for. Several selected files of the Media tab go together
        // (the selection bar's "Add to tagging queue"), as on the Media page; otherwise the menu's own entry runs under its gates.
        Control mediaList = _mediaTiles ? ArchiveMediaTiles : ArchiveMediaGrid;
        ArchiveAssetRow[]? several = !(queue || similar) || mediaList.IsEffectivelyVisible && ancestors.Contains(mediaList)
            ? SeveralSelectedWith(asset, attachment) : null;
        if (queue && several != null)
        {
            e.Handled = true;
            QueueSelectionByKey();
            return true;
        }
        MediaMenuSurface surface = attachment != null ? MediaMenuSurface.ArchiveInline
            : ancestors.Any(control => control.Name == "ArchiveMediaTiles") ? MediaMenuSurface.ArchiveTiles : MediaMenuSurface.ArchiveTable;
        ContextMenu menu = BuildArchiveMediaMenu(asset, attachment, origin, postId, surface, several).Menu;
        bool routed = CommandBindings.RouteMenuAction(menu, e, queue
            ? _ => Message(TagQueueActions.BlockedReason(saved: true, BooruMediaIdentity.IsBooruThread(_selectedThread!)) ?? MediaMenuReasons.Unavailable)
            : reason => Message(reason));
        return routed;
    }

    // The sidebar stands for the medium it shows. The strip resolves each thumbnail through its own binding.
    private (ArchiveAttachmentRow Attachment, string PostId, Control Origin)? SidebarMediaContext(Control[] ancestors, bool keyboard = true)
    {
        if (ArchiveMediaTab.IsSelected) return null;
        if (_mediaSidebar == null || !_mediaSidebarShown || !ancestors.Contains(_mediaSidebar)) return null;
        if (ancestors.Contains(_mediaSidebar.Strip))
            return keyboard && SidebarStripContext(ancestors) is { } thumbnail ? (thumbnail.Attachment, thumbnail.PostId, thumbnail.Origin) : null;
        return _displayedSidebarMedium is { } shown && ReferenceEquals(_thread, shown.Thread)
            ? (shown.Attachment, shown.Post.Id, _mediaSidebar.FrameArea) : null;
    }

    private Task OpenSidebarTagsAsync(Control anchor, CancellationToken token)
    {
        bool SidebarCurrent() => !token.IsCancellationRequested && _mediaSidebarShown && anchor.IsEffectivelyVisible
            && !_obscuredByGallery && !IsReaderDialogOpen;
        if (!SidebarCurrent()) return Task.CompletedTask;
        if (ArchiveMediaTab.IsSelected)
        {
            if (ActionableSavedMediaSidebarRow is not { } saved || _thread is not { } thread) return Task.CompletedTask;
            return OpenRateAndTagAsync(ResolveArchiveMediaSubject(saved, null, null), anchor, null, QuickTagInitialFocus.TagInput,
                current: () => SidebarCurrent() && ReferenceEquals(_thread, thread) && ReferenceEquals(ActionableSavedMediaSidebarRow, saved),
                sidebarToken: token);
        }
        TabItem? tab = ArchiveContentTabs.SelectedItem as TabItem;
        if ((tab != ArchivePostsTab && tab != ArchiveReferencesTab) || _displayedSidebarMedium is not { } shown)
            return Task.CompletedTask;
        bool Current() => SidebarCurrent() && ReferenceEquals(ArchiveContentTabs.SelectedItem, tab)
            && _selectedThread == shown.Thread.Summary.Id && IsSelectedSidebarMedium(shown);
        if (!Current()) return Task.CompletedTask;
        string postId = shown.Post.Id;
        ArchiveAssetRow? asset = FindMatchingAsset(shown.Thread.Summary.Id, postId, shown.Attachment.Attachment, _assets);
        ArchiveMediaSubject subject = ResolveArchiveMediaSubject(asset, shown.Attachment, postId);
        return OpenRateAndTagAsync(subject, anchor, null, QuickTagInitialFocus.TagInput, shown.Attachment.Label, Current, sidebarToken: token);
    }

    private bool IsSidebarStripSource(Control[] ancestors) => _mediaSidebar is { } sidebar && ancestors.Contains(sidebar.Strip);

    private ListBoxItem? SidebarStripItem(Control[] ancestors, bool keyboard)
    {
        if (_mediaSidebar is not { } sidebar || !ancestors.Contains(sidebar.Strip)) return null;
        return ItemActivation.ContainerAt(ancestors[0], sidebar.Strip) as ListBoxItem
            ?? (keyboard ? sidebar.Strip.SelectedItem as ListBoxItem : null);
    }

    private (ArchiveAttachmentRow Attachment, string PostId, Control Origin, bool Shown)? SidebarStripContext(Control[] ancestors, bool keyboard = true)
    {
        if (SidebarStripItem(ancestors, keyboard) is not { Tag: ReaderMediaSidebar.StripTarget target } item
            || CurrentSidebarStripPost(target) is not { } post) return null;
        return (post.Attachments[target.Index], post.Id, item, target.Index == _sidebarIndex);
    }

    private Func<CancellationToken, Task<bool>>? CaptureSidebarTargetGuard(Control origin, GalleryEntry target)
    {
        if (_mediaSidebar is not { } sidebar || !IsMediaSidebarSource(origin)) return null;
        Control[] path = origin.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        bool displayed = !path.Contains(sidebar.Strip) || SidebarStripContext(path) is { Shown: true };
        var verify = sidebar.CaptureImageActionGuard(target, displayed);
        if (!displayed || ArchiveMediaTab.IsSelected) return verify;

        var shown = _displayedSidebarMedium;
        // The picture can remain on the old post until the selection-follow interval elapses.
        return async token => shown is { } current && IsSelectedSidebarMedium(current)
            && await verify(token) && IsSelectedSidebarMedium(current);
    }

    // The playback group of a video that plays in the reader: Play / Pause, Mute / Unmute, Repeat on / off, with the bindings' shortcuts.
    private static List<Control>? PlaybackMenuItems(ReaderInlineVideoSlot? slot, MediaMenuSession session, Func<Func<Task>, Task> run) =>
        ReaderPlaybackMenu.MenuItems(slot, session, run);

    /// <summary>What a media menu, R and the "Rate and tag" button freeze about the file they open on.</summary>
    private sealed record ArchiveMediaSubject(ArchivedThreadView Thread, ResourceId ThreadId, GalleryEntry[] GalleryEntries, GalleryEntry[] Entries,
        GalleryEntry? Target, GalleryEntry? GalleryTarget, GalleryEntry? TagEntry, bool AmbiguousTag, string[] PostIds, GalleryMediaTagUnavailable TagReason)
    {
        /// <summary>Null when the file can be tagged; otherwise the reason (a shared file is never tagged under one of its posts).</summary>
        internal string? TagsBlocked => TagEntry != null ? null : MediaMenuReasons.Tags(TagReason, ambiguous: AmbiguousTag);
    }

    private ArchiveMediaSubject ResolveArchiveMediaSubject(ArchiveAssetRow? asset, ArchiveAttachmentRow? attachment, string? postId)
    {
        var thread = _thread!;
        ResourceId threadId = thread.Summary.Id;
        ArchiveAssetRow[] assets = _assets.ToArray();
        ArchiveAssetRow[] visible = VisibleAssets().ToArray();
        GalleryEntry[] galleryEntries = BuildVisibleGalleryEntries(thread, assets, visible);
        GalleryEntry[] entries = GallerySelection.Build(thread, assets.Select(row => row.Manifest).DistinctBy(manifest => manifest.Directory),
            true, includeOtherMedia: true).Entries.ToArray();
        GalleryEntry[] candidates = attachment?.DisplayEntry is { IsDifferentSavedVersion: true } display ? [display]
            : asset == null ? Array.Empty<GalleryEntry>() : entries.Where(item => item.Key == new GalleryAssetKey(threadId, asset.Manifest.Directory, asset.Asset.AssetId)
            && (postId == null || item.Post?.PostId == postId)
            && (attachment == null || item.Attachment?.Position == attachment.Attachment.Position)).ToArray();
        GalleryEntry? entry = candidates.FirstOrDefault();
        if (entry?.IsDifferentSavedVersion == true) entry = entry with { ThreadUrl = thread.Summary.Url };
        // A saved file shared by several post bindings has several tag targets and several posts: never pick one silently.
        MediaTagSubject[] tagSubjects = candidates.Select(item => MediaTagSubjects.Of(item)).OfType<MediaTagSubject>().Distinct().ToArray();
        bool ambiguousTagTarget = tagSubjects.Length > 1;
        GalleryEntry? tagEntry = tagSubjects.Length == 1 ? candidates.First(item => Equals(MediaTagSubjects.Of(item), tagSubjects[0])) : null;
        string[] postIds = candidates.Select(item => item.Post?.PostId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (entry == null && asset != null)
            entry = new GalleryEntry(new GalleryAssetKey(threadId, asset.Manifest.Directory, asset.Asset.AssetId), asset.Manifest, asset.Asset,
                null, null, !asset.Asset.IsCurrent, true) { ThreadUrl = thread.Summary.Url };
        GalleryEntry? target = entry;
        // Keep the chosen post/position and its provenance when the visible sequence shares the same bytes.
        if (attachment != null && target != null)
            galleryEntries = galleryEntries.Select(item => item.Key == target.Key ? target : item).ToArray();
        GalleryEntry? galleryTarget = target == null ? null : galleryEntries.FirstOrDefault(item => item.EntryKey == target.EntryKey);
        MediaTagSubjects.Of(target, out GalleryMediaTagUnavailable tagReason);
        return new ArchiveMediaSubject(thread, threadId, galleryEntries, entries, target, galleryTarget, tagEntry, ambiguousTagTarget, postIds, tagReason);
    }

    /// <summary>
    /// "Rate and tag…" (menu entry, R, the toolbar button, the tile's rating caption and Ctrl+Shift+T): the quick tag popover on <paramref name="origin"/>
    /// with the favourite and stars row on top, then the tag field. Several selected files (the file it opened on is one of them) are rated and tagged
    /// together. R, menus and captions focus the tag field; <paramref name="initialFocus"/> is an explicit star-focus opt-in.
    /// A file that cannot be tagged gets the stars and the reason as text, with focus on its stars.
    /// </summary>
    private async Task OpenRateAndTagAsync(ArchiveMediaSubject subject, Control origin, ArchiveAssetRow[]? selection, QuickTagInitialFocus initialFocus,
        string? label = null, Func<bool>? current = null,
        Func<CancellationToken, Task<bool>>? verifyTarget = null, CancellationToken sidebarToken = default)
    {
        var thread = subject.Thread;
        ResourceId threadId = subject.ThreadId;
        bool PopoverCurrent() => !_ended && _available && ReferenceEquals(_thread, thread) && _selectedThread == threadId
            && (current?.Invoke() ?? true);
        if (!PopoverCurrent()) return;
        if (selection is { Length: > 1 })
        {
            await TagMediaSelectionAsync(thread, selection, subject.Entries, origin, initialFocus, token: sidebarToken);
            return;
        }
        GalleryEntry? target = subject.Target;
        if (target == null)
        {
            QuickTagPopover.OpenBlocked(origin, label ?? string.Empty, subject.TagsBlocked ?? MediaMenuReasons.Unavailable,
                new QuickTagPopoverOptions { IsCurrent = PopoverCurrent, FocusFallback = FocusAfterRateAndTag });
            return;
        }
        GalleryEntry editTarget = subject.TagEntry ?? target;
        var verify = verifyTarget ?? CaptureSidebarTargetGuard(origin, editTarget);
        // A sidebar editor has verified its displayed entry before calling the host.
        if (!sidebarToken.CanBeCanceled && verify != null && (!await verify(sidebarToken) || !PopoverCurrent())) return;
        if (TagPopoverAsync is { } openPopover)
        {
            using CancellationTokenSource? popoverWrites = sidebarToken.CanBeCanceled ? new() : null;
            Task editing = openPopover(editTarget, origin, QuickTagPopoverContext.ContextOf(editTarget, subject.GalleryEntries, ReaderTitleOf(thread)),
                PopoverCurrent, new RateAndTagRequest(initialFocus, subject.TagsBlocked, FocusAfterRateAndTag, sidebarToken,
                    ColorLabelCurrent: sidebarToken.CanBeCanceled ? PopoverCurrent : null));
            // The host shows the popover before awaiting its result. Its writes end at Closed, while Advanced still uses the sidebar target's lifetime.
            if (QuickTagPopover.Current is { } popover && ReferenceEquals(popover.Anchor, origin))
            {
                if (verify != null) popover.SetSidebarWriteGuard(verify);
                if (popoverWrites != null && popover.Surface is { } surface)
                {
                    surface.WriteToken = popoverWrites.Token;
                    popover.WhenClosed(popoverWrites.Cancel);
                }
            }
            await editing;
        }
        else if (subject.TagEntry != null && EditArchiveMediaTagsAsync != null) await EditArchiveMediaTagsAsync(subject.TagEntry);
        else QuickTagPopover.OpenBlocked(origin, target.Asset.OriginalFileName ?? string.Empty, subject.TagsBlocked ?? MediaMenuReasons.Unavailable,
            new QuickTagPopoverOptions { IsCurrent = PopoverCurrent, FocusFallback = FocusAfterRateAndTag });
    }

    /// <summary>
    /// Where the keyboard goes after "Rate and tag" closed when the control it was opened from is gone (the tile was rebuilt by the rating, the menu entry
    /// it came from closed): the Media tab's selected tile or its list while that tab is shown, else the selected post's card or the posts list. Then ↑/↓
    /// move through the posts and R opens the popover again at once (Tom, 16.11.2026: after closing it the arrows did nothing).
    /// </summary>
    internal bool FocusAfterRateAndTag(NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (_ended || !ArchiveReaderPane.IsEffectivelyVisible) return false;
        if (ArchiveMediaTab.IsSelected) return FocusSelectedMedia(method);
        ListBox posts = ArchivePosts;
        if (!posts.IsEffectivelyVisible) return false;
        if (posts.SelectedItem is { } item && posts.ContainerFromItem(item) is Control card && card.Focus(method)) return true;
        return posts.Focus(method);
    }

    /// <summary>
    /// R in the reader (audit 16.11.2026, "Rate and tag sometimes does not open on R"): the medium the focus stands for (<see cref="FocusedMediaForRateAndTag"/>);
    /// with the focus on another control of the reader (a toolbar or paging button, the posts list, a text selection, the find bar's buttons) the selected
    /// post's medium, or the Media tab's selection while that tab is shown. While the media scan runs after a thread was opened (a quote jump, a page
    /// turned) the key waits for it, as a click on a thumbnail does. With no medium the reason is said in the page's message line, never silence.
    /// </summary>
    internal async Task RateAndTagByKeyAsync()
    {
        if (_ended || !_available || _thread is not { } thread) return;
        if (_mediaSidebar is { IsKeyboardFocusWithin: true } sidebar && !sidebar.Strip.IsKeyboardFocusWithin)
        {
            await sidebar.EditTagsAsync();
            return;
        }
        SelectPostOfFocusedText();
        if (!HasRateAndTagKeyTarget() && !_mediaReady.Task.IsCompleted)
        {
            try { await _mediaReady.Task; }
            catch (OperationCanceledException) { return; } // another thread was opened: the key was for the old one
            catch (Exception error) when (error is not OutOfMemoryException) { /* the scan's own error is shown by the page; the refusal below says the rest */ }
            if (_ended || !_available || !ReferenceEquals(_thread, thread)) return;
        }
        // Preserve the key's normal target. Only use the dock when it has verified that same attachment.
        var focusedMedium = FocusedMediaForRateAndTag();
        var target = focusedMedium?.Attachment ?? (focusedMedium == null ? SelectedPostRateAndTagMedium()?.Attachment : null);
        if (_mediaSidebarShown && _mediaSidebar is { CanExposeStageSections: true } dock
            && _displayedSidebarMedium is { } shown && ReferenceEquals(shown.Thread, thread)
            && ReferenceEquals(shown.Attachment, target))
        {
            await dock.EditTagsFromShortcutAsync();
            return;
        }
        if (focusedMedium != null || ReaderPostsInBackground && SelectedMediaRow() != null)
        {
            await OpenRateAndTagForFocusAsync(initialFocus: QuickTagInitialFocus.TagInput, ArchiveEditRatingButton);
            return;
        }
        if (SelectedPostRateAndTagMedium() is { } medium)
        {
            ArchiveMediaSubject subject = ResolveArchiveMediaSubject(medium.Asset, medium.Attachment, medium.PostId);
            (Control anchor, Func<bool>? current) = RateAndTagKeyAnchor(medium.Origin);
            Action<string> report = CaptureActionErrorReporter();
            try { await OpenRateAndTagAsync(subject, anchor, null, QuickTagInitialFocus.TagInput, medium.Attachment.Label, current); }
            catch (Exception error) { report(error.Message); }
            return;
        }
        Message(RateAndTagRefusal());
    }

    // A press that starts a text selection in a post is the text's (SelectableTextBlock handles it), so the post card was not selected: R stands for the
    // post the person is reading and selecting in, as a click on that card would have made it the selected one. Only a realized card of the posts list.
    private void SelectPostOfFocusedText()
    {
        ListBox posts = ArchivePosts;
        if (TopLevel.GetTopLevel(posts)?.FocusManager?.GetFocusedElement() is not SelectableTextBlock text) return;
        Control[] parents = text.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (!parents.Contains(posts) || parents.Select(control => control.DataContext).OfType<ArchivePostRow>().FirstOrDefault() is not { } post
            || ReferenceEquals(posts.SelectedItem, post) || posts.ContainerFromItem(post) is not Control card || !parents.Contains(card)) return;
        posts.SelectedItem = post;
    }

    // R has a target now, without waiting for the media scan.
    private bool HasRateAndTagKeyTarget() => FocusedMediaForRateAndTag() != null
        || ReaderPostsInBackground && SelectedMediaRow() != null || SelectedPostRateAndTagMedium() != null;

    /// <summary>The selected post's medium by the shared resolver, as R takes it with the focus outside the post card (null without a saved one).</summary>
    private (ArchiveAssetRow Asset, ArchiveAttachmentRow Attachment, string PostId, Control Origin)? SelectedPostRateAndTagMedium()
    {
        if (_ended || !_available || _thread == null || _selectedThread is not { } threadId || ReaderPostsInBackground) return null;
        ListBox posts = ArchivePosts;
        if (posts.SelectedItem is not ArchivePostRow post) return null;
        Control source = posts.ContainerFromItem(post) as Control ?? posts;
        Control[] parents = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (SelectedPostMedium(parents, source) is not { } medium
            || FindMatchingAsset(threadId, medium.PostId, medium.Attachment.Attachment, _assets) is not { } asset) return null;
        return (asset, medium.Attachment, medium.PostId, medium.Origin);
    }

    // Why R found nothing: a post whose media are not saved says so, anything else is "not available here".
    private string RateAndTagRefusal() =>
        !ReaderPostsInBackground && ArchivePosts.SelectedItem is ArchivePostRow { Attachments.Count: > 0 } ? MediaMenuReasons.NotSaved : MediaMenuReasons.Unavailable;

    // R and the rating keys: the medium of the focused control of the reader (its pane, or the media sidebar, which sits beside the pane in the large reader).
    private (ArchiveAssetRow? Asset, ArchiveAttachmentRow? Attachment, string? PostId, Control Origin)? FocusedMediaForRateAndTag()
    {
        if (_ended || !_available || _thread == null || _selectedThread == null) return null;
        Control pane = ArchiveReaderPane;
        if (TopLevel.GetTopLevel(pane)?.FocusManager?.GetFocusedElement() is not Control focus) return null;
        Control[] parents = focus.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (!parents.Contains(pane) && (_mediaSidebar == null || !parents.Contains(_mediaSidebar))) return null;
        return ReaderMediumAt(parents, focus);
    }

    /// <summary>
    /// The one medium a reader key acts on (audit 16.11.2026: R, the rating keys and the media menu's keys asked for a focused thumbnail only, so with the
    /// post card focused, the usual case, R was swallowed and the other keys did nothing): a thumbnail of a post (that file), a row or tile of the Media tab
    /// (it, or the list's selection), a thumbnail of the sidebar's strip (that file), the sidebar (the medium it shows), else the selected post's medium by
    /// the shared resolver (<see cref="SelectedPostMedium"/>, the one Space, Enter and M / U / F act on). Null while nothing saved is there.
    /// </summary>
    /// <param name="selectedPost">False for a key whose gesture also means something for the post itself (Primary+Shift+C copies the post's link, Primary+E
    /// exports the thread, Primary+O opens its folder, T and I): it acts on a medium only when a medium itself has the focus.</param>
    private (ArchiveAssetRow? Asset, ArchiveAttachmentRow? Attachment, string? PostId, Control Origin)? ReaderMediumAt(Control[] parents, Control source,
        bool selectedPost = true)
    {
        if (_ended || !_available || _thread == null || _selectedThread is not { } threadId) return null;
        ArchiveAttachmentView? attachmentView = parents.OfType<ArchiveAttachmentView>().FirstOrDefault();
        ArchiveAttachmentRow? attachment = attachmentView?.DataContext as ArchiveAttachmentRow;
        ArchiveAssetRow? asset = parents.Select(control => control.DataContext).OfType<ArchiveAssetRow>().FirstOrDefault();
        string? postId = parents.Select(control => control.DataContext).OfType<ArchivePostRow>().FirstOrDefault()?.Id;
        Control? origin = attachmentView;
        if (asset != null) origin = parents.First(control => control.DataContext is ArchiveAssetRow);
        if (attachment != null) asset = postId == null ? null : FindMatchingAsset(threadId, postId, attachment.Attachment, _assets);
        else if (asset == null && parents.FirstOrDefault(control => control.Name is "ArchiveMediaGrid" or "ArchiveMediaTiles") is { } list)
        {
            asset = SelectedMediaRow();
            origin = list;
        }
        else if (asset == null && SavedMediaSidebarRow is { } saved && IsMediaSidebarSource(source))
        {
            asset = saved;
            origin = _mediaSidebar?.FrameArea;
        }
        else if (asset == null && (SidebarMediaContext(parents) ?? (selectedPost ? SelectedPostMedium(parents, source) : null)) is { } medium)
        {
            (attachment, postId, origin) = medium;
            asset = FindMatchingAsset(threadId, medium.PostId, medium.Attachment.Attachment, _assets);
        }
        if (asset == null || origin == null) return null;
        return (asset, attachment, postId, origin);
    }

    /// <summary>
    /// The medium of the selected post that a key with the focus in the posts list acts on: the shared resolver's choice (ReaderMediaActivation.Choose: a live
    /// player, else the sidebar's medium, else the focused thumbnail, else the first saved one), with its thumbnail (or the post's card) as the origin.
    /// A stale realized row never acts for the selected one. Null outside the posts list or without a medium.
    /// </summary>
    private (ArchiveAttachmentRow Attachment, string PostId, Control Origin)? SelectedPostMedium(Control[] parents, Control source)
    {
        ListBox posts = ArchivePosts;
        if (!parents.Contains(posts) || posts.SelectedItem is not ArchivePostRow post) return null;
        ArchivePostRow? sourcePost = parents.Select(control => control.DataContext).OfType<ArchivePostRow>().FirstOrDefault();
        if (sourcePost != null && !ReferenceEquals(sourcePost, post)) return null;
        PostMediaSnapshot? snapshot = SnapshotPostMedia(post, source, videosOnly: false);
        if (snapshot == null || ReaderMediaActivation.Choose(snapshot.Media, snapshot.SidebarIndex, snapshot.SidebarLive, snapshot.SidebarPlaying, snapshot.FocusedIndex) is not { } choice)
            return null;
        Control origin = snapshot.Views[choice.Index] ?? posts.ContainerFromItem(post) as Control ?? source;
        return (snapshot.Rows[choice.Index], post.Id, origin);
    }

    /// <summary>
    /// R, and the toolbar's "Rate and tag" button: the popover for the focused file of the reader or the media list (its origin is the focused control; the
    /// toolbar's own button, or a control the toolbar reduced under "More", gives way to <see cref="RatingMenuAnchor"/>).
    /// </summary>
    internal async Task OpenRateAndTagForFocusAsync(QuickTagInitialFocus initialFocus, Control? buttonAnchor = null)
    {
        if (FocusedMediaForRateAndTag() is not { } focused)
        {
            // The toolbar button took the focus: the file is the list's selection.
            if (buttonAnchor == null || _thread == null || _selectedThread == null || SelectedMediaRow() is not { } row) return;
            ArchiveMediaSubject chosen = ResolveArchiveMediaSubject(row, null, null);
            Action<string> report = CaptureActionErrorReporter();
            try { await OpenRateAndTagAsync(chosen, RatingMenuAnchor(buttonAnchor), SeveralSelectedWith(row, null), initialFocus); }
            catch (Exception error) { report(error.Message); }
            return;
        }
        ArchiveMediaSubject subject = ResolveArchiveMediaSubject(focused.Asset, focused.Attachment, focused.PostId);
        (Control origin, Func<bool>? current) = RateAndTagKeyAnchor(focused.Origin);
        if (buttonAnchor != null && ReferenceEquals(origin, buttonAnchor)) origin = RatingMenuAnchor(buttonAnchor);
        Action<string> reportError = CaptureActionErrorReporter();
        try { await OpenRateAndTagAsync(subject, origin, SeveralSelectedWith(focused.Asset, focused.Attachment), initialFocus, current: current); }
        catch (Exception error) { reportError(error.Message); }
    }

    // Post-level shortcuts open on the list, outside its scrolling content. A pending
    // layout pass of a post card must not light-dismiss the editor on opening.
    // The resolved attachment and the focused card still own the action and focus return.
    private (Control Anchor, Func<bool>? Current) RateAndTagKeyAnchor(Control origin)
    {
        ListBox posts = ArchivePosts;
        if (origin is ArchiveAttachmentView && posts.SelectedItem is ArchivePostRow post
            && posts.ContainerFromItem(post) is Control card
            && TopLevel.GetTopLevel(card)?.FocusManager?.GetFocusedElement() is Visual focus
            && (ReferenceEquals(card, focus) || card.IsVisualAncestorOf(focus))
            && !ReferenceEquals(origin, focus) && !origin.IsVisualAncestorOf(focus))
            return (posts, () => ReferenceEquals(posts.SelectedItem, post));
        return (origin, null);
    }

    private (ContextMenu Menu, MediaMenuSession Session) BuildArchiveMediaMenu(ArchiveAssetRow? asset, ArchiveAttachmentRow? attachment,
        Control origin, string? postId, MediaMenuSurface surface, ArchiveAssetRow[]? selection = null, ReaderInlineVideoSlot? playback = null)
    {
        Action<string> reportError = CaptureActionErrorReporter();
        // Freeze the current manifest references and post association together. Neither
        // a later page refresh nor a different lead may retarget an open media menu.
        ArchiveMediaSubject subject = ResolveArchiveMediaSubject(asset, attachment, postId);
        var thread = subject.Thread;
        ResourceId threadId = subject.ThreadId;
        GalleryEntry[] galleryEntries = subject.GalleryEntries;
        GalleryEntry[] entries = subject.Entries;
        GalleryEntry? tagEntry = subject.TagEntry;
        bool ambiguousTagTarget = subject.AmbiguousTag;
        string[] postIds = subject.PostIds;
        bool severalPosts = postIds.Length > 1;
        GalleryEntry? target = subject.Target;
        string?[] fileNames = selection is { Length: > 1 }
            ? selection.Select(row => MediaFileActions.FileName(row.Asset.OriginalFileName, row.Asset.Path)).ToArray()
            : [MediaFileActions.FileName(target?.Asset.OriginalFileName, target?.Asset.Path)];
        GalleryEntry? galleryTarget = subject.GalleryTarget;
        GalleryMediaTagUnavailable tagReason = subject.TagReason;
        bool taggable = tagEntry != null;
        bool? favorite = target == null || IsArchiveFavorite == null ? null : IsArchiveFavorite(target);
        string? tagsBlocked = taggable ? null : MediaMenuReasons.Tags(tagReason, ambiguous: ambiguousTagTarget);
        // A post's medium (a thumbnail in a post, the media sidebar, a thumbnail of its strip) that the Media tab does not list (its "Favorites only", rating
        // filter or "Latest versions" scope hides it) opens where a click on it opens: the thread's gallery at exactly that medium (audit 16.11.2026: the entry
        // was refused as "not in the gallery sequence" for a file the post shows, and a click on the same file opened it).
        GalleryEntryKey? readerKey = attachment != null && target != null && postId != null
            ? new GalleryEntryKey(target.Key, postId, attachment.Attachment.Position) : null;
        // Every precondition is stated once: the facts are made from it and its handler runs under it (MediaMenuHandlers.When), so no entry is an enabled no-op.
        bool CanOpenInSequence() => galleryTarget != null && OpenMediaGallery != null;
        bool CanOpenInThread() => galleryTarget == null && readerKey != null && OpenGallery != null;
        bool CanOpen() => CanOpenInSequence() || CanOpenInThread();
        ReaderMediaSidebar? menuSidebar = IsMediaSidebarSource(origin) ? _mediaSidebar : null;
        bool frameMenu = menuSidebar != null && ReferenceEquals(origin, menuSidebar.FrameArea);
        var verify = target == null ? null : CaptureSidebarTargetGuard(origin, target);
        bool CanFavorite() => target != null && ToggleArchiveFavoriteAsync != null && (!frameMenu || menuSidebar!.CanUseMediaActions);
        bool CanQueue() => target != null && AddToTagQueue != null;
        bool CanShowInFolder() => target != null && _openFolder != null && Path.GetDirectoryName(target.Asset.Path) != null;
        bool CanCopyPath() => target != null && CopyFilePathAsync != null;
        bool CanShowInThread() => target?.Post != null && !severalPosts;
        MediaMenuFacts facts = new(surface, target == null ? null : severalPosts ? MediaMenuTarget.OfFile(target) : MediaMenuTarget.Of(target))
        {
            Present = MediaFileActions.IsPresent(target),
            GalleryWired = galleryTarget != null ? OpenMediaGallery != null : readerKey == null || OpenGallery != null,
            InGallerySequence = galleryTarget != null || readerKey != null,
            FavoriteBlocked = CanFavorite() ? null : MediaMenuReasons.Unavailable,
            Favorite = favorite == null ? MediaMenuFavorite.Unknown : favorite == true ? MediaMenuFavorite.On : MediaMenuFavorite.Off,
            FavoriteWired = ToggleArchiveFavoriteAsync != null,
            RatingWired = SetMediaRatingAsync != null && target != null && CanChangeMediaRating?.Invoke(FavoriteAssetKey.From(threadId, target.Asset)) != false,
            RatingBlocked = _mediaRatingError,
            TagsWired = EditArchiveMediaTagsAsync != null || TagPopoverAsync != null,
            TagsBlocked = tagsBlocked,
            TagsBlockedExplained = true,
            QueueWired = AddToTagQueue != null,
            QueueBlocked = TagQueueActions.BlockedReason(target != null, BooruMediaIdentity.IsBooruThread(threadId)),
            // Q resolves the medium of the focused control (ReaderMediumAt); an attachment without a saved file has none, so the entry shows no hint.
            QueueKeyReachesTarget = target != null,
            FolderWired = target == null ? _openFolder != null : CanShowInFolder(),
            CopyPathWired = CopyFilePathAsync != null,
            CopyFileWired = CopyOriginalFileAsync != null,
            HasFileNames = fileNames.All(name => !string.IsNullOrWhiteSpace(name)),
            OpenExternalWired = OpenMediaExternallyAsync != null,
            OpenExternalBlocked = selection is { Length: > 1 } ? MediaMenuReasons.SeveralSelected : MediaFileActions.DefaultProgramBlockedReason(target?.Asset.Path),
            Posts = severalPosts ? MediaMenuPostScope.Several : postIds.Length == 1 ? MediaMenuPostScope.Single : MediaMenuPostScope.None,
            ProviderMedia = !severalPosts && PostMenuText.HasKnownAnchor(threadId) && postId != null,
            ProviderPostKnown = target != null && PostMenuText.Link(target) != null,
            ProviderWired = OpenMediaPostSourceAsync != null,
            ProviderCopyWired = CopyMediaPostSourceAsync != null,
            ShowInThreadWired = postIds.Length != 1 || CanShowInThread() // one post: the entry is on exactly when its handler can run
        };
        MediaMenuModel model = MediaMenuComposition.Compose(facts);
        // The guard is the page state the menu was opened on. A different thread, a reloaded thread, a closed page or an
        // open filename search retires it; a mere filter change keeps the frozen visible sequence it was built from.
        var shownSidebar = _displayedSidebarMedium;
        ArchiveAssetRow? shownSaved = SavedMediaSidebarRow;
        MediaMenuSession session = new(surface, model.Target, () => !_ended && _available && !IsFilenameSearchOpen
            && ReferenceEquals(_thread, thread) && _selectedThread == threadId
            && (attachment == null || origin is not ArchiveAttachmentView view || ReferenceEquals(view.DataContext, attachment))
            && (menuSidebar == null || _mediaSidebarShown && _displayedSidebarMedium == shownSidebar && ReferenceEquals(SavedMediaSidebarRow, shownSaved)));
        // The popover has its own lifetime. The sidebar editor also tracks the displayed medium.
        Task Run(Func<Task> action) => RunArchiveMenuActionAsync(action, session, reportError);
        Func<Task> When(MediaMenuAction action, Func<bool> ready, Func<Task> run) => MediaMenuHandlers.When(surface, action, ready, run);
        Dictionary<MediaMenuAction, Func<Task>> handlers = new()
        {
            [MediaMenuAction.Open] = When(MediaMenuAction.Open, CanOpen, () => CanOpenInSequence()
                ? OpenMediaGallery!(galleryEntries, galleryTarget!.EntryKey, origin)
                // The click's own call (ArchiveAttachmentRow.OpenPreview), not OpenThreadGalleryAsync: its activation guard ends with any focus change,
                // and closing this menu gives the focus back, so in the large reader it would cancel the opening it had just started.
                : OpenGallery!(threadId, readerKey, origin)),
            [MediaMenuAction.Favorite] = When(MediaMenuAction.Favorite, CanFavorite, async () =>
            {
                if ((verify == null || await verify(default)) && session.IsCurrent)
                    await ToggleArchiveMediaFavoriteAsync(target!);
            }),
            // "Rate and tag…": the popover on the tile or attachment the menu opened on (frozen with the menu), the tag field focused. A file that cannot be
            // rated or tagged gets the popover with the reason as text, so the entry has no precondition of its own.
            [MediaMenuAction.RateAndTag] = frameMenu ? menuSidebar!.EditTagsAsync
                : () => OpenRateAndTagAsync(subject, origin, selection, initialFocus: QuickTagInitialFocus.TagInput, attachment?.Label, verifyTarget: verify),
            [MediaMenuAction.Queue] = When(MediaMenuAction.Queue, CanQueue, async () =>
            {
                if (verify != null && (!await verify(default) || !session.IsCurrent)) return;
                string message = await AddToTagQueue!(new[] { target! });
                if (!_ended) Message(message);
            }),
            [MediaMenuAction.Export] = When(MediaMenuAction.Export, () => target != null,
                () => OpenOriginalExportAsync(new[] { FavoriteExportAsset.From(threadId, target!.Manifest, target.Asset) }, origin)),
            [MediaMenuAction.ShowInFolder] = When(MediaMenuAction.ShowInFolder, CanShowInFolder, () =>
            {
                TryShowMediaInFolder(target!.Asset);
                return Task.CompletedTask;
            }),
            [MediaMenuAction.CopyFile] = () => CopyOriginalFileAsync!(target!),
            [MediaMenuAction.OpenProviderPost] = () => OpenMediaPostSourceAsync!(target!),
            [MediaMenuAction.CopyProviderPost] = () => CopyMediaPostSourceAsync!(target!),
            [MediaMenuAction.CopyPath] = When(MediaMenuAction.CopyPath, CanCopyPath, () => CopyFilePathAsync!(target!.Asset.Path)),
            [MediaMenuAction.CopyFileName] = () => MenuClipboard.CopyAsync(origin, string.Join(Environment.NewLine, fileNames), reportError),
            [MediaMenuAction.OpenExternal] = When(MediaMenuAction.OpenExternal, () => target != null && OpenMediaExternallyAsync != null,
                () => OpenMediaExternallyAsync!(target!)),
            [MediaMenuAction.Details] = () => ShowArchiveMetadataAsync(
                CommandCatalog.Label("media.details"),
                MediaDetailsGroups(threadId, target?.Asset, severalPosts ? null : target?.AttachmentResolution?.Binding,
                    target?.Post?.PostId, severalPosts ? postIds : null, attachment?.Label, includePath: true)),
            [MediaMenuAction.ShowInThread] = When(MediaMenuAction.ShowInThread, CanShowInThread, async () =>
            {
                if (_thread?.Summary.Id != threadId) await LoadThreadAsync(threadId);
                ArchiveContentTabs.SelectedIndex = 0;
                await FocusPostAsync(target!.Post!.PostId);
            })
        };
        List<Control> context = new();
        (bool similarAvailable, string? similarReason) = PhotoSimilarityMenu.Evaluate(target, selection is { Length: > 1 }, FindSimilarMediaRequested != null);
        context.Add(MediaMenuBuilder.ContextCommandItem(session, PhotoSimilarityMenu.CommandId, async () =>
        {
            if (verify != null && (!await verify(default) || !session.IsCurrent)) return;
            if (target != null) FindSimilarMediaRequested?.Invoke(target);
        }, () => similarAvailable && FindSimilarMediaRequested != null && (!frameMenu || menuSidebar!.CanUseMediaActions), Run,
            similarReason ?? MediaMenuReasons.Unavailable, CommandCatalog.Label(PhotoSimilarityMenu.CommandId)));
        if (_mediaSidebar is { } sidebar && ReferenceEquals(origin, sidebar.FrameArea)
            && sidebar.ExpandedTagsMenuItem(session, Run) is { } tags) context.Add(tags);
        if (surface is MediaMenuSurface.ArchiveTiles or MediaMenuSurface.ArchiveTable && asset?.Asset.Sha256 is { Length: 64 } hash)
            context.Add(MediaMenuBuilder.ContextItem(session, "archive.media.copySha256",
                () => MenuClipboard.CopyAsync(origin, hash, reportError), () => true, Run, icon: "copy"));
        if (postId != null && EditPostBookmark != null)
            context.Add(CreatePostBookmarkMenuItem(new MeowChan.Persistence.PostBookmarkKey(threadId, postId), origin));
        if (selection is { Length: > 1 })
        {
            // The common section above acts on the file the menu opened on (and "open in gallery" starts at it); everything below
            // acts on the whole selection, frozen now, exactly like the media page.
            MenuItem count = MediaMenuBuilder.Note(Texts.T("media.menu.note.selection", selection.Length));
            count.Tag = "media.selection.heading";
            count.Classes.Add("menu-group-label");
            context.Add(count);
            string unavailable = Texts.T("media.selection.reason.unavailable");
            // The tag action uses the same
            // frozen rows/entries and opens the same quick-tag session as the visible button; it must not fall back
            // to the single file's Rate-and-tag action.
            static string Icon(string commandId) => CommandCatalog.Get(commandId).Icon;
            context.Add(MediaMenuBuilder.ContextItem(session, "media.selection.tag", () => TagMediaSelectionAsync(thread, selection, entries, origin),
                () => MediaTagServices != null && !_mediaSelectionBusy, Run, unavailable, Icon("media.rating.edit")));
            context.Add(MediaMenuBuilder.ContextItem(session, "media.selection.queue", () => AddMediaSelectionToQueueAsync(thread, selection, entries),
                () => AddToTagQueue != null && !_mediaSelectionBusy, Run, unavailable, Icon("media.queue.add")));
            context.Add(MediaMenuBuilder.ContextItem(session, "media.selection.gallery", () => OpenMediaSelectionGalleryAsync(thread, selection, entries, origin),
                () => OpenMediaGallery != null, Run, unavailable, Icon("gallery.open")));
            context.Add(MediaMenuBuilder.ContextItem(session, "media.selection.export", Texts.T("selection.export"),
                () => ExportMediaSelectionAsync(thread, selection, origin), () => true, Run, icon: Icon("media.export-original")));
            context.Add(MediaMenuBuilder.ContextItem(session, "media.selection.clear", () => { ClearMediaSelection(); return Task.CompletedTask; },
                () => true, Run, icon: "x"));
        }
        var sourceAsset = target?.Asset ?? asset?.Asset;
        var sourceAttachment = attachment?.Attachment ?? (severalPosts ? null : target?.Attachment);
        string? original = MediaSourceMenu.Original(sourceAsset) ?? MediaSourceMenu.Original(sourceAttachment);
        MediaSourceMenuData source = new(original, MediaSourceMenu.OwnTags(_privateTags, tagEntry == null ? null : MediaTagSubjects.Of(tagEntry)),
            MediaSourceMenu.Md5(sourceAsset, sourceAttachment));
        List<Control>? leading;
        if (_mediaSidebar?.StageBar is { } stageBar && IsMediaSidebarSource(origin))
        {
            leading = stageBar.OverflowItems(() => session.IsCurrent);
            ReaderPlaybackMenu.AddStageVideoMenu(leading, playback, _mediaSidebar.SidebarVideoSettings, () => session.IsCurrent);
        }
        else leading = PlaybackMenuItems(playback, session, Run);
        ContextMenu menu = MediaMenuBuilder.Build(session, model, handlers, Run, context, text => Message(text), leading,
            sourceItems: MediaSourceMenu.Build(source, () => session.IsCurrent, origin, reportError,
                blocked: selection is { Length: > 1 } ? MediaMenuReasons.SeveralSelected : null),
            variant: frameMenu ? MediaMenuVariant.Stage : MediaMenuVariant.Standard);
        return (menu, session);
    }

    // The archive's own error reporting: a late failure is shown on the thread it belongs to, never after the page ended.
    private async Task RunArchiveMenuActionAsync(Func<Task> action, MediaMenuSession session, Action<string> reportError)
    {
        try { if (!IsFilenameSearchOpen && session.IsCurrent) await action(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { reportError(error.Message); }
    }

    private (bool Available, string? Reason) EvaluateArchiveSelectionSimilar(int count)
    {
        if (_ended || !_available || _busy || IsReaderDialogOpen || IsFilenameSearchOpen || _thread == null || _selectedThread == null)
            return (false, MediaMenuReasons.Unavailable);
        if (SelectedMediaRow() is not { } row) return (false, MediaMenuReasons.Unavailable);
        return PhotoSimilarityMenu.Evaluate(ArchiveFavoriteEntry(_thread.Summary, row), count > 1, FindSimilarMediaRequested != null);
    }

    private (GalleryEntry? Target, bool Available, string? Reason) ResolveCurrentArchiveFindSimilar()
    {
        if (_ended || !_available || _busy || IsReaderDialogOpen || IsFilenameSearchOpen || _thread == null || _selectedThread is not { } threadId)
            return (null, false, MediaMenuReasons.Unavailable);
        if (ArchiveMediaTab.IsSelected)
        {
            if (SelectedMediaRow() is not { } row) return (null, false, MediaMenuReasons.Unavailable);
            ArchiveMediaSubject subject = ResolveArchiveMediaSubject(row, null, null);
            (bool available, string? reason) = PhotoSimilarityMenu.Evaluate(subject.Target, SelectedMediaCount > 1, FindSimilarMediaRequested != null);
            return (subject.Target, available, reason);
        }
        if (_mediaSidebarShown && _displayedSidebarMedium is { } shown && ReferenceEquals(_thread, shown.Thread))
        {
            ArchiveAssetRow? asset = FindMatchingAsset(threadId, shown.Post.Id, shown.Attachment.Attachment, _assets);
            ArchiveMediaSubject subject = ResolveArchiveMediaSubject(asset, shown.Attachment, shown.Post.Id);
            (bool available, string? reason) = PhotoSimilarityMenu.Evaluate(subject.Target, several: false, FindSimilarMediaRequested != null);
            return (subject.Target, available && (_mediaSidebar?.CanUseMediaActions != false), reason ?? MediaMenuReasons.Unavailable);
        }
        if (SelectedPostRateAndTagMedium() is { } medium)
        {
            ArchiveMediaSubject subject = ResolveArchiveMediaSubject(medium.Asset, medium.Attachment, medium.PostId);
            (bool available, string? reason) = PhotoSimilarityMenu.Evaluate(subject.Target, several: false, FindSimilarMediaRequested != null);
            return (subject.Target, available, reason);
        }
        return (null, false, RateAndTagRefusal());
    }

    internal bool CanFindSimilarCurrentMedium()
    {
        if (_ended || !_available || _busy || IsReaderDialogOpen || IsFilenameSearchOpen || _thread == null || _selectedThread is not { } threadId
            || FindSimilarMediaRequested == null) return false;
        if (ArchiveMediaTab.IsSelected) return EvaluateArchiveSelectionSimilar(SelectedMediaCount).Available;
        if (_mediaSidebarShown && _displayedSidebarMedium is { } shown && ReferenceEquals(_thread, shown.Thread))
        {
            if (_mediaSidebar?.CanUseMediaActions == false) return false;
            ArchiveAssetRow? asset = FindMatchingAsset(threadId, shown.Post.Id, shown.Attachment.Attachment, _assets);
            return asset != null && PhotoSimilarityMenu.Evaluate(ArchiveFavoriteEntry(_thread.Summary, asset), several: false, wired: true).Available;
        }
        if (SelectedPostRateAndTagMedium() is { } postMedium)
            return PhotoSimilarityMenu.Evaluate(ArchiveFavoriteEntry(_thread.Summary, postMedium.Asset), several: false, wired: true).Available;
        return false;
    }

    internal void FindSimilarCurrentMedium()
    {
        (GalleryEntry? target, bool available, string? reason) = ResolveCurrentArchiveFindSimilar();
        if (available && target != null) FindSimilarMediaRequested?.Invoke(target);
        else if (!string.IsNullOrWhiteSpace(reason)) Message(reason);
    }

    private void OnFindSimilarMediaClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || !_available || _busy || IsReaderDialogOpen || _thread == null || _selectedThread == null) return;
        if (SelectedMediaRow() is not { } row) return;
        ArchiveMediaSubject subject = ResolveArchiveMediaSubject(row, null, null);
        (bool available, string? reason) = PhotoSimilarityMenu.Evaluate(subject.Target, SelectedMediaCount > 1, FindSimilarMediaRequested != null);
        if (available && subject.Target != null) FindSimilarMediaRequested?.Invoke(subject.Target);
        else if (!string.IsNullOrWhiteSpace(reason)) Message(reason);
    }
}
