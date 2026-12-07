using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Import;

namespace MeowChan.Desktop;

// The gallery's media menu: the same composed common actions as the archive and the media page (including "Rate and tag…"),
// opened on the shown medium for the viewport, the native video overlay and the keyboard's Menu key / Shift+F10.
// The target is frozen when the menu opens; navigating to another medium invalidates the menu.
internal sealed partial class GalleryViewer
{
    private readonly MediaMenuPresenter _mediaMenuPresenter = new();

    /// <summary>The medium shown now; the menu is opened for exactly this one.</summary>
    internal GalleryEntry? CurrentEntry => _entry;
    internal ContextMenu? MediaMenu => _mediaMenuPresenter.Menu;
    internal MediaMenuSession? MediaMenuSession => _mediaMenuPresenter.Session;
    /// <summary>The post address of a downloaded provider medium, or null when it has none; supplied by the shell.</summary>
    internal Func<GalleryEntry, Uri?>? ProviderPostUrl { get; set; }
    internal Func<BooruCatalogSnapshot?>? ReadMediaMenuBooruCatalog { get; init; }
    internal Func<GalleryEntry, IEnumerable<string>?>? ReadMediaMenuOwnTags { get; init; }
    internal event Action<GalleryEntry>? ProviderPostOpenRequested;
    internal event Action<GalleryEntry>? ProviderPostCopyRequested;
    internal event Action<GalleryEntry>? CopyFileRequested;
    /// <summary>The summary of actions the menu could not offer, shown by the shell when the menu's summary item is chosen.</summary>
    internal event Action<string>? MenuExplanationRequested;
    /// <summary>The post bookmark entry of the menu (and its key): the shell opens the add / edit dialog for the post the medium belongs to.</summary>
    internal event Action<GalleryEntry>? PostBookmarkRequested;
    /// <summary>Opens the local photo similarity results for the chosen gallery entry (supplied by the shell).</summary>
    internal event Action<GalleryEntry, Action>? FindSimilarPhotosRequested;

    private void OnMediaContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _entry == null || MediaMenuPresenter.IsNativeTextSource(e.Source)) return;
        if (IsPictureOnlySlideshow) { e.Handled = true; return; }
        // Capture the gallery surface, not an unrelated toolbar control, as the menu's return focus.
        bool keyboard = !e.TryGetPosition(this, out _);
        if (keyboard) FocusGallerySurface();
        else ReclaimGallerySurface();
        ShowMediaMenu(keyboard: keyboard);
        e.Handled = true;
    }

    // Menu key and Shift+F10 carry no pointer position and come from the focused control, which may be the viewer itself.
    private void OnKeyboardContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _entry == null || e.TryGetPosition(this, out _) || MediaMenuPresenter.IsNativeTextSource(e.Source)) return;
        if (IsPictureOnlySlideshow) { e.Handled = true; return; }
        ShowMediaMenu(keyboard: true);
        e.Handled = true;
    }

    internal void InvalidateMediaMenu() => _mediaMenuPresenter.Invalidate();

    internal MediaMenuFacts MediaMenuFactsFor(GalleryEntry entry)
    {
        bool provider = BooruMediaIdentity.IsBooruThread(entry.Key.Thread);
        return new MediaMenuFacts(_nativeOverlayActive ? MediaMenuSurface.NativeVideoOverlay : MediaMenuSurface.Gallery,
            MediaMenuTarget.Of(entry))
        {
            Present = true,
            Favorite = _favoriteSelected ? MediaMenuFavorite.On : MediaMenuFavorite.Off,
            FavoriteWired = FavoriteToggleRequested != null && !_terminalRetirement,
            RatingWired = RatingSetRequested != null && !_detailsPending,
            RatingKnown = _ratingAvailable,
            TagsWired = TagsRequested != null && !_detailsPending,
            TagsBlocked = _tagNames == null ? _tagsUnavailableReason ?? MediaMenuReasons.TagsUnknown
                : CanRequestFavorite ? null : MediaMenuReasons.Unavailable,
            ExportWired = ExportOriginalRequested != null,
            QueueWired = QueueRequested != null,
            QueueBlocked = TagQueueActions.BlockedReason(entry),
            FolderWired = ShowInFolderRequested != null,
            CopyPathWired = CopyPathRequested != null,
            CopyFileWired = CopyFileRequested != null,
            HasFileNames = !string.IsNullOrWhiteSpace(MediaFileActions.FileName(entry.Asset.OriginalFileName, entry.Asset.Path)),
            OpenExternalWired = OpenExternalRequested != null,
            OpenExternalBlocked = MediaFileActions.DefaultProgramBlockedReason(entry.Asset.Path),
            DetailsWired = DetailsRequested != null,
            Posts = entry.Post != null ? MediaMenuPostScope.Single : MediaMenuPostScope.None,
            ShowInThreadWired = ReadPostRequested != null,
            ProviderMedia = provider,
            ProviderPostKnown = provider && ProviderPostUrl?.Invoke(entry) != null,
            ProviderWired = ProviderPostOpenRequested != null,
            ProviderCopyWired = ProviderPostCopyRequested != null
        };
    }

    /// <summary>Opens the shared menu for the viewport or a frozen filmstrip entry.</summary>
    private void ShowMediaMenu(GalleryEntry? tile = null, Control? anchor = null, bool keyboard = false, int? stripIndex = null)
    {
        HoldSlideshowAdvance();
        RevealOverlayControls();
        if ((tile ?? _entry) is not { } entry) return;
        bool shown = tile == null || ReferenceEquals(entry, _entry);
        long navigation = _navigationId;
        Control owner = anchor ?? (_nativeOverlayActive ? _nativeVideoOverlay : _viewport);
        bool Allowed() => AllowsMedia?.Invoke(entry) != false && entry.Attachment?.IsDeleted != true;
        if (!Allowed())
        {
            MediaMenuSurface surface = stripIndex != null ? MediaMenuSurface.GalleryFilmstrip
                : _nativeOverlayActive ? MediaMenuSurface.NativeVideoOverlay : MediaMenuSurface.Gallery;
            ContextMenu blocked = MediaSurfaceMenu.Build(surface, null, () => owner.IsAttachedToVisualTree(), blocked: true,
                new Dictionary<MediaMenuAction, Func<Task>>(), out MediaMenuSession blockedSession);
            if (keyboard) blocked.Placement = PlacementMode.BottomEdgeAlignedLeft;
            _mediaMenuPresenter.Show(blocked, blockedSession, owner, attachToOrigin: true, fallbackFocus: FocusGallerySurface);
            return;
        }
        MediaMenuFacts facts = MediaMenuFactsFor(entry);
        bool Current() => !_terminalRetirement && navigation == _navigationId && Allowed()
            && (stripIndex is int index ? _filmstrip.IsEffectivelyVisible && ReferenceEquals(_filmstrip.EntryAt(index), entry)
                : _entry is { } current && MediaMenuTarget.Of(current) == facts.Target);
        if (stripIndex is int tileIndex)
            facts = facts with
            {
                Surface = MediaMenuSurface.GalleryFilmstrip,
                GalleryWired = tileIndex == _filmstrip.CurrentIndex
                    || (tileIndex < _filmstrip.CurrentIndex ? _galleryPreviousAvailable : _galleryNextAvailable),
                FavoriteWired = shown && facts.FavoriteWired,
                Favorite = shown ? facts.Favorite : MediaMenuFavorite.Unknown,
                RatingWired = shown ? facts.RatingWired : RateAndTagTileRequested != null,
                RatingKnown = !shown || facts.RatingKnown,
                TagsWired = shown && facts.TagsWired
            };
        MediaMenuModel model = MediaMenuComposition.Compose(facts);
        MediaMenuSession session = new(model.Surface, model.Target, Current);
        string? fileName = MediaFileActions.FileName(entry.Asset.OriginalFileName, entry.Asset.Path);
        Dictionary<MediaMenuAction, Func<Task>> handlers = new()
        {
            [MediaMenuAction.Open] = Sync(() => { if (stripIndex is int index) OnFilmstripTileActivated(index); }),
            [MediaMenuAction.Favorite] = Sync(() => FavoriteToggleRequested?.Invoke(entry)),
            [MediaMenuAction.RateAndTag] = shown ? Sync(RequestRateAndTag) : Sync(() => RateAndTagTileRequested?.Invoke(entry, _filmstrip)),
            [MediaMenuAction.Queue] = Sync(() => QueueRequested?.Invoke(entry)),
            [MediaMenuAction.Export] = Sync(() => ExportOriginalRequested?.Invoke(entry)),
            [MediaMenuAction.ShowInFolder] = Sync(() => ShowInFolderRequested?.Invoke(entry)),
            [MediaMenuAction.CopyFile] = Sync(() => CopyFileRequested?.Invoke(entry)),
            [MediaMenuAction.CopyPath] = Sync(() => CopyPathRequested?.Invoke(entry)),
            [MediaMenuAction.CopyFileName] = () => MenuClipboard.CopyAsync(owner, fileName!, MenuExplanationRequested),
            [MediaMenuAction.OpenExternal] = Sync(() => OpenExternalRequested?.Invoke(entry)),
            [MediaMenuAction.Details] = Sync(() => DetailsRequested?.Invoke(entry)),
            [MediaMenuAction.ShowInThread] = Sync(() => { PauseSlideshow(); ReadPostRequested?.Invoke(entry); }),
            [MediaMenuAction.OpenProviderPost] = Sync(() => ProviderPostOpenRequested?.Invoke(entry)),
            [MediaMenuAction.CopyProviderPost] = Sync(() => ProviderPostCopyRequested?.Invoke(entry))
        };
        Func<Func<Task>, Task> run = action => action();
        // The same groups as the reader's menu: the playback group of a shown video on top, the post bookmark entry below the common section.
        GalleryVideoPlayer? video = shown && _entry?.Kind == SavedMediaKind.Video ? _video : null;
        IReadOnlyList<Control>? playback = video == null ? null : MediaMenuBuilder.PlaybackGroup(session,
            ReaderPlaybackMenu.GalleryExtras.Playback(true, CanUseVideoTransport, video.IsPlaybackRequested, video.Muted, video.LoopEnabled,
                video.HasAudio, video.CanToggleLoopNow),
            action => ExecuteVideoMenuAction(video, action), run);
        List<Control> context = new();
        (bool similarAvailable, string? similarReason) = PhotoSimilarityMenu.Evaluate(entry, !_terminalRetirement && FindSimilarPhotosRequested != null);
        context.Add(MediaMenuBuilder.ContextCommandItem(session, PhotoSimilarityMenu.CommandId,
            Sync(() => OpenFindSimilar(entry, fromFilmstrip: ReferenceEquals(anchor, _filmstrip), keyboard: keyboard)),
            () => similarAvailable && !_terminalRetirement && FindSimilarPhotosRequested != null, run,
            similarReason, CommandCatalog.Label(PhotoSimilarityMenu.CommandId)));
        AddMediaTrashMenuItem(context, session, entry, run);
        if (ReaderPlaybackMenu.GalleryExtras.OffersPostBookmark(entry.Post != null))
            context.Add(MediaMenuBuilder.PostBookmarkItem(session, Sync(() => RequestPostBookmark(entry)),
                () => !_terminalRetirement && PostBookmarkRequested != null, run));
        if (shown && _overflowButton.IsEffectivelyVisible)
        {
            MenuItem more = MediaMenuBuilder.ContextItem(session, "gallery.overflow.label", Sync(OpenMore),
                () => _overflowButton.IsEffectivelyVisible, run, icon: "more-horizontal");
            AutomationProperties.SetAutomationId(more, "gallery.overflow.label");
            context.Add(more);
        }
        string? original = MediaSourceMenu.Original(entry.Asset) ?? MediaSourceMenu.Original(entry.Attachment);
        if (ManualImportIdentity.IsImportThread(entry.Key.Thread) && YtDlpVideoUrl.Parse(original) is { } videoSource)
            context.Add(MediaMenuBuilder.ContextItem(session, "ytdlp.openSource",
                () => OpenActions.RunAsync(() => ExternalLauncher.OpenAsync(videoSource.AbsoluteUri), "gallery.video-import-source"),
                () => true, run, icon: "external-link"));
        MediaSourceMenuData source = BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out BooruPostKey provider)
            ? MediaSourceMenuData.ForProvider(provider, MediaSourceMenu.ReadProvider(provider, ReadMediaMenuBooruCatalog), original)
            : new(original, shown ? _tagNames : ReadMediaMenuOwnTags?.Invoke(entry));
        source = source with { Md5 = MediaSourceMenu.Md5(entry.Asset, entry.Attachment) };
        ContextMenu menu = MediaMenuBuilder.Build(session, model, handlers, run, context,
            text => MenuExplanationRequested?.Invoke(text), playback,
            sourceItems: MediaSourceMenu.Build(source, () => session.IsCurrent, owner, text => MenuExplanationRequested?.Invoke(text)));
        if (keyboard) menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Opened += (_, _) => RefreshPlaybackControls();
        menu.Closed += (_, _) => RefreshPlaybackControls();
        _mediaMenuPresenter.Show(menu, session, owner, attachToOrigin: true, fallbackFocus: FocusGallerySurface);

        void OpenMore()
        {
            if (!ReferenceEquals(MediaMenuSession, session)) return;
            MediaMenu?.Close();
            // Let the context menu finish returning focus before the first overflow row takes it.
            Dispatcher.UIThread.Post(() =>
            {
                if (session.IsCurrent && ReferenceEquals(MediaMenuSession, session) && !_viewerInteractionStopped
                    && IsGalleryWindowActive && !HasGalleryDialog && !HasGalleryPopup && _overflowButton.IsEffectivelyVisible)
                    SetOverflowOpen(true);
            }, DispatcherPriority.Background);
        }
    }

    private void RequestPostBookmark(GalleryEntry entry)
    {
        if (entry.Post == null) return;
        PauseSlideshow();
        PostBookmarkRequested?.Invoke(entry);
    }

    private (bool Available, string? Reason) EvaluateCurrentFindSimilar()
    {
        if (_terminalRetirement || _viewerInteractionStopped || _mediaFailed || _entry is not { } entry)
            return (false, MediaMenuReasons.Unavailable);
        if (AllowsMedia?.Invoke(entry) == false) return (false, MediaMenuReasons.Unavailable);
        return PhotoSimilarityMenu.Evaluate(entry, FindSimilarPhotosRequested != null);
    }

    private void UpdateFindSimilarButton()
    {
        (bool available, string? reason) = EvaluateCurrentFindSimilar();
        _findSimilarButton.IsEnabled = available;
        string tip = CommandBindings.Tooltip(PhotoSimilarityMenu.CommandId, available ? null : reason, keyContext: "gallery");
        ToolTip.SetTip(_findSimilarButton, tip);
        AutomationProperties.SetHelpText(_findSimilarButton, tip);
    }

    private void RequestFindSimilar(bool explain)
    {
        if (_entry is not { } entry) return;
        (bool available, string? reason) = EvaluateCurrentFindSimilar();
        if (!available)
        {
            if (explain && !string.IsNullOrWhiteSpace(reason)) ExplainBlocked(reason);
            return;
        }
        OpenFindSimilar(entry, fromFilmstrip: _filmstrip.IsKeyboardFocusWithin, keyboard: explain);
    }

    private void OpenFindSimilar(GalleryEntry entry, bool fromFilmstrip, bool keyboard)
    {
        PauseSlideshow();
        long navigation = _navigationId;
        FindSimilarPhotosRequested?.Invoke(entry, () =>
        {
            if (_terminalRetirement || _viewerInteractionStopped || navigation != _navigationId) return;
            var method = keyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
            if (fromFilmstrip && _filmstrip.FocusCurrentTile(method)) return;
            if (keyboard) FocusGallerySurface();
            else ReclaimGallerySurface();
        });
    }

    // The playback group acts on the video that was shown when the menu opened, through the gallery's own commands (the same as its keys).
    private Task ExecuteVideoMenuAction(GalleryVideoPlayer video, ReaderVideoAction action)
    {
        if (!ReferenceEquals(video, _video) || !CanUseVideoTransport) return Task.CompletedTask;
        switch (action)
        {
            case ReaderVideoAction.PlayPause: return video.TogglePlaybackAsync();
            case ReaderVideoAction.Mute: return video.ToggleMuteAsync();
            case ReaderVideoAction.Loop: ToggleVideoLoopByKey(); break;
        }
        return Task.CompletedTask;
    }

    private static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
}
