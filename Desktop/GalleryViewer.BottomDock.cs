using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    internal const string BottomDockMediaTab = "media", BottomDockPostsTab = "posts";
    private const string ToggleBottomDockCommand = "dock.bottom.toggle";

    internal BottomDockHost? BottomDock { get; private set; }
    internal Func<ResourceId, CancellationToken, Task<IReadOnlyList<CapturedPost>>>? LoadBottomDockPostsAsync { get; set; }
    internal event Action<ArchivePostId>? ReadBottomDockPostRequested;

    private Grid? _bottomDockFilmBand, _bottomDockMediaFilmSlot;
    private TextBlock? _bottomDockMediaEmpty;
    private Button? _bottomDockShowFilmstrip;
    private GalleryBottomDockPosts? _bottomDockPosts;
    private int _bottomDockMinPictureHeight = Config.GalleryMinPictureHeightDefault;
    private double _bottomDockLayoutWidth, _bottomDockFooterHeight;
    private bool _bottomDockSuspended;
    private bool _bottomDockFull;
    private bool _bottomDockLayoutInProgress;
    private bool _bottomDockPlacementQueued;
    private ResourceId? _bottomDockPostsThread;
    private CapturedPost? _bottomDockSelectedPost;
    private long _bottomDockPostsGeneration;

    internal void ConfigureBottomDock(BottomDockLimits limits, int minPictureHeight, BottomDockViewState? state = null)
    {
        if (_terminalRetirement) return;
        _bottomDockMinPictureHeight = minPictureHeight;
        BottomDockHost dock = BottomDock ?? CreateBottomDock();
        dock.Limits = limits;
        if (state.HasValue)
        {
            dock.ApplyState(state.Value);
            UpdateFilmstripPlacement();
        }
        dock.RefreshFit();
    }

    private BottomDockHost CreateBottomDock()
    {
        var dock = new BottomDockHost
        {
            Name = "GalleryBottomDock",
            HandleToggleShortcut = false,
            FitContext = GetBottomDockFitContext,
            KeepOverlayOnUnpin = () => BottomDock?.IsFocusWithinDock == true && !_contextPanel.IsKeyboardFocusWithin,
            FocusMainFallback = FocusBottomDockPicture,
            TryDismissOpenPost = DismissBottomDockPost
        };
        BottomDock = dock;
        dock.TabStrip.ShowRailActions = true;
        dock.TabStrip.ShortcutContext = "gallery";
        _bottomDockFilmBand = new Grid { Name = "GalleryBottomDockFilmBand" };
        _body.Children.Remove(_viewport);
        Grid pictureAndFilm = new() { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _viewport, _bottomDockFilmBand } };
        Grid.SetRow(_bottomDockFilmBand, 1);
        dock.MainContent = pictureAndFilm;
        _body.Children.Insert(0, dock);
        dock.SetTabs(
        [
            new(BottomDockMediaTab, CreateBottomDockMedia, titleKey: "bottomDock.tab.media"),
            new(BottomDockPostsTab, CreateBottomDockPosts, titleKey: "bottomDock.tab.posts",
                onActivatedAsync: ReadBottomDockPostsAsync, onDeactivated: ClearBottomDockPosts)
        ]);
        dock.OverlayOpening += CloseRightOverlayForBottomDock;
        dock.PlanChanged += ApplyBottomDockPlacement;
        dock.ActiveTabChanged += _ => UpdateFilmstripPlacement();
        ApplyOverlayPlacement();
        RefreshBottomDockThread();
        return dock;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _bottomDockLayoutWidth = availableSize.Width;
        _bottomDockLayoutInProgress = true;
        try { return base.MeasureOverride(availableSize); }
        finally { _bottomDockLayoutInProgress = false; }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _bottomDockLayoutWidth = finalSize.Width;
        _bottomDockLayoutInProgress = true;
        try { return base.ArrangeOverride(finalSize); }
        finally { _bottomDockLayoutInProgress = false; }
    }

    private BottomDockFitContext GetBottomDockFitContext(Size viewport, string? tabId)
    {
        GalleryChromePlan chrome = BuildChromePlan();
        bool topBand = tabId != BottomDockMediaTab && chrome.FilmstripDock == GalleryFilmstripDock.Top
            && FilmstripEffectiveFor(chrome);
        double top = topBand ? TopRowClearance + GalleryFilmstripPlan.BandHeight(EffectiveFilmstripTileHeight) + 2 : 0;
        double footer = OverlayControlsEffective ? Math.Max(0, _bottomDockFooterHeight - (BottomDock?.BottomInset ?? 0)) : 0;
        double transport = _entry?.Kind == SavedMediaKind.Video && TransportHostKind == GalleryTransportHostKind.Player
            && _video is { IsVisible: true } video ? video.TransportControl.Bounds.Height : 0;
        double width = double.IsFinite(_bottomDockLayoutWidth) && _bottomDockLayoutWidth > 0
            ? _bottomDockLayoutWidth : Math.Max(Bounds.Width, viewport.Width);
        return GalleryBottomDockLayout.Resolve(width, _bottomDockMinPictureHeight, footer, top, transport,
            nativeVideo: OperatingSystem.IsWindows() && _entry?.Kind == SavedMediaKind.Video && _video?.IsVisible == true);
    }

    private void ApplyBottomDockPlacement()
    {
        if (_terminalRetirement || BottomDock is not { } dock) return;
        bool full = dock.Plan.IsFull && !IsPictureOnlySlideshow;
        _bottomDockFull = full;
        _video?.SetNativeSurfaceCovered(full);
        if (_bottomDockLayoutInProgress)
        {
            QueueBottomDockPlacement();
            return;
        }
        CompleteBottomDockPlacement();
    }

    private void QueueBottomDockPlacement()
    {
        if (_bottomDockPlacementQueued) return;
        _bottomDockPlacementQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _bottomDockPlacementQueued = false;
            CompleteBottomDockPlacement();
        }, DispatcherPriority.Loaded);
    }

    private void CompleteBottomDockPlacement()
    {
        if (_terminalRetirement || BottomDock is not { } dock) return;
        if (dock.Plan.IsOverlay || dock.Plan.IsFull) CloseRightOverlayForBottomDock();
        if (_contextOpen && !_nativeOverlayActive && ContextOverPicture) LayoutContextPlacement();
        else UpdateFilmstripPlacement();
    }

    private void UpdateBottomDockFooterInset()
    {
        if (BottomDock is not { } dock) return;
        double inset = !_nativeOverlayActive && OverlayControlsEffective && _overlayFooter.IsVisible
            ? _bottomDockFooterHeight : 0;
        dock.BottomInset = inset;
    }

    private void FocusBottomDockPicture()
    {
        Control target = _nativeOverlayActive && _nativeVideoOverlay.IsEffectivelyVisible ? _nativeVideoOverlay : this;
        if (TopLevel.GetTopLevel(target) is Window { IsEnabled: true } window)
        {
            if (!window.IsActive) window.Activate();
            target.Focus(NavigationMethod.Tab);
        }
    }

    private void CloseRightOverlayForBottomDock()
    {
        if (_bottomDockLayoutInProgress)
        {
            QueueBottomDockPlacement();
            return;
        }
        if (_contextOpen && ContextOverPicture)
            ApplyContextOpen(false, notify: false, hover: false, restoreFocus: false);
    }

    private bool PrepareRightOverlayForOpen(bool hover)
    {
        if (BottomDock is not { } dock || !ContextOverPicture) return true;
        if (hover && (dock.Plan.IsOverlay || dock.Plan.IsFull || dock.IsFocusWithinDock)) return false;
        if (dock.Plan.IsFull) dock.ToggleFull();
        dock.DismissOverlay(restoreFocus: false);
        return true;
    }

    private bool RouteBottomDockKey(Control routingOwner, KeyEventArgs e)
    {
        if (BottomDock is not { } dock || _helpOpen || IsFavoriteConfirmOpen) return false;
        if (CommandBindings.Matches(e, ToggleBottomDockCommand))
        {
            if (ReferenceEquals(routingOwner, _nativeVideoOverlay) && TopLevel.GetTopLevel(this) is Window window && !window.IsActive)
                window.Activate();
            dock.ToggleFocusOrCollapse();
            e.Handled = true;
            return true;
        }
        if (CommandBindings.Matches(e, "dock.bottom.toggle-full"))
        {
            if (ReferenceEquals(routingOwner, _nativeVideoOverlay) && TopLevel.GetTopLevel(this) is Window window && !window.IsActive)
                window.Activate();
            dock.ToggleFull();
            e.Handled = true;
            return true;
        }
        if (!dock.IsFocusWithinDock || ReferenceEquals(routingOwner, _nativeVideoOverlay)) return false;

        // The dock receives Ctrl+Tab, Escape, activation, and list/resize navigation through its own route.
        if (CommandBindings.Matches(e, "media.tags.edit")) { RequestTagsByKey(); e.Handled = true; }
        else if (CommandBindings.Matches(e, "gallery.show-in-thread") && _bottomDockSelectedPost is { } post && _entry is { } entry)
        { RequestBottomDockPostInThread(entry, post); e.Handled = true; }
        else if (CommandBindings.Matches(e, "gallery.filmstrip-toggle")) { ToggleFilmstrip(); e.Handled = true; }
        else if (e.Key != Key.Escape && _filmstrip.HandleKey(e)) e.Handled = true;
        return true;
    }

    private Control CreateBottomDockMedia()
    {
        _bottomDockMediaFilmSlot = new Grid();
        _bottomDockMediaEmpty = new TextBlock { Classes = { "workspace-meta" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        _bottomDockShowFilmstrip = new Button { Name = "GalleryBottomDockShowFilmstrip", Classes = { "bar-flat" } };
        _bottomDockShowFilmstrip.Click += (_, _) =>
        {
            ToggleFilmstrip();
            if (_filmstrip.IsEffectivelyVisible) _filmstrip.Focus();
        };
        StackPanel empty = new() { Margin = new Thickness(WorkspaceMetrics.Space8), Spacing = WorkspaceMetrics.Space4,
            Children = { _bottomDockMediaEmpty, _bottomDockShowFilmstrip } };
        Grid media = new() { Name = "GalleryBottomDockMedia", Children = { _bottomDockMediaFilmSlot, empty } };
        LocalizeBottomDock();
        return media;
    }

    private Control CreateBottomDockPosts()
    {
        var posts = new GalleryBottomDockPosts();
        _bottomDockPosts = posts;
        posts.PostRequested += ShowBottomDockPost;
        return posts;
    }

    private void LocalizeBottomDock()
    {
        _bottomDockPosts?.Localize();
        if (_bottomDockMediaEmpty != null) _bottomDockMediaEmpty.Text = Texts.T("bottomDock.gallery.media.empty");
        if (_bottomDockShowFilmstrip != null) CommandBindings.Apply(_bottomDockShowFilmstrip, "gallery.filmstrip-toggle", iconOnly: false);
    }

    private void RefreshBottomDockThread()
    {
        if (BottomDock is not { } dock) return;
        ResourceId? thread = _entry?.Key.Thread;
        if (_bottomDockPostsThread == thread) return;
        _bottomDockPostsThread = thread;
        ClearBottomDockPosts();
        if (dock.ActiveTabId == BottomDockPostsTab) dock.RefreshActiveTab();
    }

    private void ClearBottomDockPosts()
    {
        ++_bottomDockPostsGeneration;
        _bottomDockPosts?.ShowStatus(null);
    }

    private async Task ReadBottomDockPostsAsync(CancellationToken token)
    {
        long generation = ++_bottomDockPostsGeneration;
        if (_bottomDockPosts is not { } view) return;
        if (_entry is not { } entry || !GalleryBottomDockPosts.CanReadThread(entry.Key.Thread)
            || AllowsMedia?.Invoke(entry) == false || LoadBottomDockPostsAsync is not { } load)
        {
            view.ShowStatus("bottomDock.gallery.posts.empty");
            return;
        }

        ResourceId thread = entry.Key.Thread;
        view.ShowStatus("bottomDock.gallery.posts.loading");
        try
        {
            IReadOnlyList<CapturedPost> posts = await load(thread, token);
            if (!Current() || _entry is not { } current) return;
            if (AllowsMedia?.Invoke(current) == false) view.ShowStatus("bottomDock.gallery.posts.empty");
            else view.ShowPosts(posts);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Serilog.Log.Debug("Gallery dock post load failed ({FailureType}).", error.GetType().Name);
            if (Current()) view.ShowStatus("bottomDock.gallery.posts.failed");
        }

        bool Current() => !token.IsCancellationRequested && !_terminalRetirement && !_bottomDockSuspended
            && generation == _bottomDockPostsGeneration && _entry?.Key.Thread == thread
            && BottomDock is { Plan.IsBodyOpen: true, ActiveTabId: BottomDockPostsTab };
    }

    private void ShowBottomDockPost(CapturedPost post)
    {
        if (_entry is not { } entry || !GalleryBottomDockPosts.CanReadThread(entry.Key.Thread)
            || AllowsMedia?.Invoke(entry) == false || BottomDock is not { Plan.IsBodyOpen: true, ActiveTabId: BottomDockPostsTab }) return;
        PrepareRightOverlayForOpen(hover: false);
        // Keep the displayed medium and its association. The right pane owns this post until navigation or dismissal.
        _bottomDockSelectedPost = post;
        _postFactsVisible = true;
        ++_contextGeneration;
        _contextDirty = true;
        if (!_contextOpen) SetContextOpen(true);
        else ShowPostSegment();
        if (ContextOverPicture) FocusRightOverlayAfterPlacement(_contextPanel, () => FocusRevealedPanel(_contextPanel));
    }

    private bool DismissBottomDockPost()
    {
        if (_bottomDockSelectedPost == null || !PostContextVisible) return false;
        ApplyContextOpen(false, notify: true, hover: false, restoreFocus: BottomDock?.IsFocusWithinDock != true);
        return true;
    }

    private void FocusRightOverlayAfterPlacement(Control target, Action focus)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_terminalRetirement || !_contextOpen || !target.IsEffectivelyVisible) return;
            if (TopLevel.GetTopLevel(target) is not Window { IsEnabled: true } host || !IsGalleryWindowActive) return;
            if (!host.IsActive) host.Activate();
            focus();
        }, DispatcherPriority.Background);
    }

    private void SuspendBottomDock(bool suspended)
    {
        _bottomDockSuspended = suspended;
        BottomDock?.SetTabLoadingSuspended(suspended);
        if (suspended) BottomDock?.DismissOverlay();
    }
}
