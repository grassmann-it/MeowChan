using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// The inline gallery (third result view) and the cursor of the list and the grid. The cursor is the hit the person is on: the one with the
/// keyboard focus, or the one last clicked, drawn with an accent edge (<c>booru-cursor</c>) that stays while the focus is elsewhere on the page.
/// Arrow keys move it (Left/Right and Up/Down by a row in the grid, Up/Down in the list: BooruWorkbenchView.Hits.cs), Space marks the hit, Enter opens the
/// gallery on it (or shows a saved original in Media, decision 95). Keys act only while the focus is on a hit; nothing here is a global shortcut.
/// </summary>
internal sealed partial class BooruWorkbenchView
{
    private readonly BooruGalleryPanel _gallery = new(inline: true);
    private readonly ScrollViewer _resultScroll = new()
    {
        Name = "BooruResultScroll", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false,
        Classes = { ToastHost.ContentViewportClass }
    };
    private string? _cursorPostId;
    private BooruResultView _galleryReturn = BooruResultView.List;
    // A page change backwards from the gallery shows the new page's last post (forwards: its first).
    private (BooruResultRevision Revision, int Page, bool FromEnd)? _galleryPageEntry;
    private bool _galleryShown;
    private (BooruResultRevision Revision, BooruPostKey Post)? _galleryPreviewTarget;

    /// <summary>The setting "largest gallery image" in MiB (read at each load); the default without a host.</summary>
    internal Func<int>? GallerySampleMiB { get; set; }
    /// <summary>The setting "gallery image memory" in MiB (read at each load); the default without a host.</summary>
    internal Func<int>? GalleryCacheMiB { get; set; }
    internal Func<int>? GalleryMaximumPixels { get; set; }
    internal Func<int>? GalleryMaximumWidth { get; set; }
    internal Func<int>? GalleryTimeoutSeconds { get; set; }

    /// <summary>The hit the cursor is on (null before the person moved or clicked, or when it is not on this page).</summary>
    internal string? CursorPostId => _cursorPostId;
    internal BooruGalleryPanel Gallery => _gallery;

    /// <summary>Called once from <see cref="InitializeHitList"/>: wires the panel to this page's selection, links, original and popup.</summary>
    private void InitializeGallery()
    {
        Control stage = _gallery.Stage;
        bool OpenStageMedia()
        {
            return _gallery.CurrentPostId is { } id && CurrentGalleryTarget(id) is { } target
                && CanOpenResultMedia(new ResultActions(this, target)) && OpenResultViewer(target);
        }
        ContextMenuHost.InstallForMedia(stage, () =>
        {
            if (_gallery.CurrentPostId is not { } id || _gallery.TargetFor(id) is not { } target) return null;
            ResultActions result = new(this, target);
            return BuildResultMediaMenu(result, stage, () => _gallery.CurrentPostId == id && CurrentGalleryTarget(id) != null,
                () => CanOpenResultMedia(result) && OpenResultViewer(target));
        }, acceptSource: source => !ItemActivation.IsOwnedByInteractivePart(source, stage));
        stage.DoubleTapped += (_, e) =>
        {
            if (!ItemActivation.IsOwnedByInteractivePart(e.Source, stage)) e.Handled = OpenStageMedia();
        };
        stage.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (ReferenceEquals(e.Source, stage) && ItemActivation.IsPrimaryKey(e)) e.Handled = OpenStageMedia();
        }, RoutingStrategies.Tunnel);
        _gallery.AllowsMedia = _model.Search.IsMediaAllowed;
        _gallery.Treatment = PreviewTreatment;
        _gallery.BlurReason = PreviewBlurReason;
        _gallery.OpenContentRules = () =>
        {
            if (!_closed && _contentRules.IsEffectivelyVisible && _contentRules.IsEffectivelyEnabled
                && _model.Services.Content is not null) EditContent?.Invoke();
        };
        _gallery.ConfigurePlayback(_model.Search, ReadPlaybackOptions, () => PlaybackGate?.VideoDecoding,
            target => CanPlayResults && _resultView == BooruResultView.Gallery
                && _gallery.CurrentPostId == target.Post.PostId);
        _gallery.Samples = () => _model.Search.Samples;
        _gallery.SampleSettings = ReadGallerySampleSettings;
        _gallery.IsSelected = postId => _selectedResults.Contains(postId);
        _gallery.SelectionToggled = postId =>
        {
            if (CurrentGalleryTarget(postId) is null) return;
            if (!_selectedResults.Add(postId)) _selectedResults.Remove(postId);
            Render(force: true);
        };
        _gallery.Moved = postId =>
        {
            if (CurrentGalleryTarget(postId) is null) return;
            SetCursor(postId);
            ShowInGallery(_model.Search.View, requestSample: true);
            if (_mediaSidebar.IsVisible)
            {
                _sidebarPostMenu?.Close();
                QueueSidebarRefresh();
            }
            _galleryHitsDock.FollowCurrent();
        };
        _galleryHitsDock.AllowsMedia = _model.Search.IsMediaAllowed;
        _galleryHitsDock.Treatment = PreviewTreatment;
        _galleryHitsDock.IsSelected = _gallery.IsSelected;
        _galleryHitsDock.ToggleSelection = _gallery.SelectionToggled;
        _galleryHitsDock.ActivatePost = MoveFromGalleryDock;
        _galleryHitsDock.FocusStage = FocusGalleryStage;
        _galleryHitsDock.PostMenu = BuildGalleryDockMenu;
        _model.Search.ContentChanged += OnGalleryDockContentChanged;
        _gallery.DownloadRequested = postId =>
        {
            if (CurrentGalleryTarget(postId) is { } target)
                OpenActions.Start(() => DownloadOriginalAsync(target), "booru.gallery.download");
        };
        _gallery.OpenPostRequested = () =>
        {
            if (_gallery.CurrentPostId is { } postId && CurrentGalleryTarget(postId) is { } target
                && BooruPostLinks.TryCanonical(target.Post, out string url))
                OpenActions.Start(() => OpenLinkAsync(url, target), "booru.gallery.openPost");
        };
        _gallery.OpenWindowRequested = postId =>
        {
            if (CurrentGalleryTarget(postId) is { } target) OpenResultViewer(target);
        };
        // The stage reports its picture and sample through the panel's refresh (the "Shown" fact of the Details panel).
        _gallery.StageChanged = () =>
        {
            RequestGalleryPreview();
            _mediaSidebar.FactsRefreshRequested?.Invoke();
        };
        _gallery.PreviewDecodeFailed = _model.Search.ReportPreviewDecodeFailure;
        ThumbnailViewport.TrackWindow(_gallery, shown =>
        {
            _galleryShown = shown;
            if (shown) RequestGalleryPreview();
            else _galleryPreviewTarget = null;
        }, resumeAfterInput: true);
        _gallery.PageBoundary = GalleryPageBoundary;
        _gallery.PageBoundaryConfirmed = direction =>
            OpenActions.Start(() => GoToPageAsync(_model.Search.View.Page + direction), "booru.page.step");
        _gallery.LeaveRequested = LeaveGallery;
        _resultScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty) UpdateGalleryStageHeight();
        };
        _gallery.SizeChanged += (_, _) => UpdateGalleryStageHeight();
    }

    private BooruGalleryPageBoundary? GalleryPageBoundary(int direction)
    {
        BooruSearchView view = _model.Search.View;
        if (!CanPage(view) || _gallery.CurrentPostId is not { } id || CurrentGalleryTarget(id) is null
            || direction < 0 && view.Page == 1) return null;
        if (direction > 0 && view.PageLimitReached) return new(PageLimitText(view), null);
        if (direction > 0 && AtLastPage(view)) return new(Texts.T("booru.gallery.endCard.last"), null);
        bool forward = direction > 0;
        string title = Texts.T(forward ? "booru.gallery.endCard.end" : "booru.gallery.endCard.start", view.Page);
        string? action = CanGoToPage(view, direction)
            ? Texts.T(forward ? "booru.gallery.endCard.next" : "booru.gallery.endCard.previous", view.Page + direction)
            : null;
        return new(title, action);
    }

    private void RequestGalleryPreview()
    {
        if (!_galleryShown || _bitmapsHidden || !IsCurrentSearchSurface() || _resultView != BooruResultView.Gallery
            || _gallery.CurrentPostId is not { } id || _gallery.TargetFor(id) is not { } result
            || _model.Search.ResultRow(result) is not { } row)
        {
            _galleryPreviewTarget = null;
            return;
        }
        RecordSavedTabVisibility(row, _gallery.Picture == BooruGalleryPicture.Preview);
        RequestPanelPreview(ref _galleryPreviewTarget, result.Revision, row);
    }

    private void RequestPanelPreview(ref (BooruResultRevision Revision, BooruPostKey Post)? attempted,
        BooruResultRevision revision, BooruResultRowView row)
    {
        var target = (revision, row.Post.Identity);
        if (PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide)
        {
            attempted = null;
            return;
        }
        if (attempted == target) return;
        attempted = null;
        if (AcceptVisiblePreview(revision, row)) attempted = target;
    }

    private void MoveFromGalleryDock(string postId)
    {
        if (postId != _gallery.CurrentPostId) _gallery.Moved?.Invoke(postId);
    }

    private ContextMenu? BuildGalleryDockMenu(Control cell, string postId)
    {
        if (CurrentGalleryTarget(postId) is not { } target) return null;
        ResultActions result = new(this, target);
        bool Current() => cell.IsAttachedToVisualTree() && cell.IsEffectivelyVisible && _galleryHitsDock.IsBound(cell, postId);
        return BuildResultMediaMenu(result, cell, Current, () =>
        {
            if (!Current() || !CanOpenResultMedia(result)) return false;
            MoveFromGalleryDock(postId);
            return true;
        }, otherSources: true);
    }

    private void OnGalleryDockContentChanged(BooruContentFilter _)
    {
        void Revoke()
        {
            if (_closed) return;
            _galleryHitsDock.Clear();
            RenderMediaSidebar(_model.Search.View);
        }

        if (Dispatcher.UIThread.CheckAccess()) Revoke();
        else Dispatcher.UIThread.Post(Revoke, DispatcherPriority.Send);
    }

    private BooruGallerySampleLimits ReadGallerySampleSettings() => BooruGallerySampleLimits.FromSettings(
        GallerySampleMiB?.Invoke(), GalleryCacheMiB?.Invoke(), GalleryMaximumPixels?.Invoke(), GalleryMaximumWidth?.Invoke(),
        GalleryTimeoutSeconds?.Invoke());

    private BooruResultTarget? CurrentGalleryTarget(string postId) =>
        IsCurrentSearchSurface() && _resultView == BooruResultView.Gallery
            && _gallery.TargetFor(postId) is { } target
            && _model.Search.ResultRow(target) is not null ? target : null;

    private async Task DownloadOriginalAsync(BooruResultTarget target)
    {
        if (_closed || _model.Search.ResultRow(target) is not { } row) return;
        if (row.CanRetry) await _model.Search.RetryOriginalAsync(row.Post.PostId, target);
        else if (row.CanLoad) await _model.Search.LoadOriginalAsync(row.Post.PostId, target);
    }

    /// <summary>Use the measured room after the gallery controls and pager, including any wrapped translations.</summary>
    private void UpdateGalleryStageHeight()
    {
        if (_resultView != BooruResultView.Gallery || !ReferenceEquals(_gallery.Parent, _results)) return;
        _gallery.StageHeight = _resultScroll.Viewport.Height - _gallery.StageChromeHeight;
    }

    // ---- cursor ---------------------------------------------------------------------------------------------

    /// <summary>Moves the cursor. Only a person moving or clicking a hit can request its sidebar sample.</summary>
    internal void SetCursor(string? postId, bool requestSidebarSample = false)
    {
        if (_closed) return;
        if (_cursorPostId != postId)
        {
            _cursorPostId = postId;
            ApplyCursor();
            BooruSearchView view = _model.Search.View;
            if (_resultView != BooruResultView.Gallery) RenderItemStepper(view);
            RenderSearchNotice(view, view.VisibleRows);
        }
        else if (!requestSidebarSample) return;
        RenderMediaSidebar(_model.Search.View, requestSidebarSample);
    }

    private void ApplyCursor()
    {
        foreach (Control child in ResultCards)
            if (child is Border card && card.Name?.StartsWith("BooruResult:", StringComparison.Ordinal) == true)
                card.Classes.Set("booru-cursor", _cursorPostId is not null && card.Name == "BooruResult:" + _cursorPostId);
    }

    /// <summary>A card or tile is a stop of the cursor: focus and a click put the cursor on it, Space marks the hit while the card itself holds the focus.</summary>
    private void ConfigureHitCursor(Border card, ResultActions result)
    {
        string postId = result.PostId;
        card.GotFocus += (_, _) =>
        {
            if (result.IsCurrent() && _cursorPostId != postId)
                SetCursor(postId, requestSidebarSample: true);
        };
        card.AddHandler(InputElement.PointerPressedEvent, (object? _, PointerPressedEventArgs e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed && result.IsCurrent())
                SetCursor(postId, requestSidebarSample: true);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        card.Classes.Set("booru-cursor", _cursorPostId == postId);
    }

    /// <summary>The hit and its preview share selection. Buttons, links and text inside the card keep their own keys.</summary>
    private bool TryToggleSelectionKey(KeyEventArgs e, Border card, string postId)
    {
        if (e.Handled || ShortcutServiceCapturing()
            || !ReferenceEquals(e.Source, card) && e.Source is not BooruPreviewPresentation
            || !ShortcutService.Current.Matches(e, CommandCatalog.BooruSelectResult, "booru")) return false;
        ToggleHitSelection(postId);
        return true;
    }

    // ---- gallery ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Opens the gallery on <paramref name="postId"/> (Enter or a double click on a hit, "Open in gallery"). The view is not saved as the person's
    /// choice (only the switch saves it); Esc returns to the view the person came from.
    /// </summary>
    internal bool OpenGallery(string postId)
    {
        if (_closed || !_model.Search.View.VisibleRows.Any(row => row.Post.PostId == postId && !row.Post.IsDeleted
            && !row.Post.IsBanned && _model.Search.IsMediaAllowed(row.Post))) return false;
        if (_resultView == BooruResultView.Gallery && _gallery.CurrentPostId == postId) return true;
        _cursorPostId = postId;
        SetResultView(BooruResultView.Gallery, save: false);
        ShowInGallery(_model.Search.View, requestSample: true);
        if (_mediaSidebar.IsVisible) QueueSidebarRefresh();
        _galleryHitsDock.FollowCurrent();
        return true;
    }

    private void LeaveGallery()
    {
        if (_closed || _resultView != BooruResultView.Gallery) return;
        bool focusWasInResults = _results.IsKeyboardFocusWithin;
        SetResultView(_galleryReturn, save: false);
        if (!focusWasInResults && _cursorPostId is { } id) FocusHit(id);
    }

    /// <summary>The post the gallery shows: the cursor when it is on this page, else the first hit (the cursor follows).</summary>
    private string? ResolveGalleryPost(BooruSearchView view)
    {
        if (!view.Rows.IsEmpty && _galleryPageEntry is { } entry && entry.Revision == view.ResultRevision
            && entry.Page == view.Page)
        {
            _galleryPageEntry = null;
            return _cursorPostId = (entry.FromEnd ? view.Rows[^1] : view.Rows[0]).Post.PostId;
        }
        if (_cursorPostId is { } id && view.Rows.Any(row => row.Post.PostId == id)) return id;
        _cursorPostId = view.Rows.IsEmpty ? null : view.Rows[0].Post.PostId;
        return _cursorPostId;
    }

    private void ShowInGallery(BooruSearchView view, bool requestSample = false)
    {
        if (_bitmapsHidden) return;
        BooruSearchView visible = view with { Rows = view.VisibleRows };
        _gallery.Show(visible, ResolveGalleryPost(visible), requestSample);
        if (_galleryHitsDock.IsVisible)
            _galleryHitsDock.Present(visible, _gallery.CurrentPostId);
        if (!_applying)
        {
            RenderItemStepper(view);
            RenderGalleryActions(view);
            RenderSearchNotice(view, visible.Rows);
        }
    }

    /// <summary>Builds the gallery view of <paramref name="view"/>: the one persistent panel, put under the results host once and then only updated.</summary>
    private void RebuildGallery(BooruSearchView view)
    {
        _tiles = null;
        if (!ReferenceEquals(_gallery.Parent, _results) || _results.Children.Count != 1)
            RebuildPanel(_results, () => new List<Control> { _gallery }, preserveFocus: false);
        UpdateGalleryStageHeight();
        ShowInGallery(view);
    }

    /// <summary>Another view than the gallery is shown: the gallery lets go of its pictures and cancels a sample that is still loading.</summary>
    private void ReleaseGallery()
    {
        _galleryHitsDock.Clear();
        _gallery.Release();
    }

    private void FocusGalleryStage()
    {
        if (!_closed && _resultView == BooruResultView.Gallery && _gallery.CurrentPostId is not null
            && IsSearchItem(_tabs.SelectedItem) && _gallery.IsEffectivelyVisible) _gallery.FocusStage(WorkspaceFocusInput.Current);
    }

    private async Task ChangePageAsync(int delta, bool fromPagerButton = false, BooruResultRevision? expected = null,
        bool fromSidebar = false)
    {
        BooruSearchModel search = _model.Search;
        BooruSearchView before = search.View;
        if (expected is { } current && current != before.ResultRevision || !CanGoToPage(before, delta)) return;
        int page = before.Page + delta;
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        IFocusManager? focus = topLevel?.FocusManager;
        IInputElement? origin = focus?.GetFocusedElement();
        bool fromStage = _gallery.Stage.IsKeyboardFocusWithin;
        bool focusMoved = false;
        topLevel?.AddHandler(GotFocusEvent, TrackFocus, handledEventsToo: true);
        var entry = (Revision: before.ResultRevision with { Generation = before.ResultRevision.Generation + 1 }, Page: page, FromEnd: delta < 0);
        if (_resultView == BooruResultView.Gallery) _galleryPageEntry = entry;
        else if (fromSidebar) _sidebarPageEntry = entry;
        try
        {
            await search.GoToPageAsync(page, before.ResultRevision);
            BooruSearchView after = search.View;
            if (_closed || after.ResultRevision != entry.Revision || after.Page != page || after.VisibleRows.IsEmpty) return;
            if (fromSidebar && _resultView != BooruResultView.Gallery)
            {
                Render(force: false);
                if (_cursorPostId is { } postId)
                    ResultCards.FirstOrDefault(card => card.Name == "BooruResult:" + postId)?.BringIntoView();
                if (!focusMoved && origin is Button arrow && arrow.IsEffectivelyVisible && arrow.IsEffectivelyEnabled
                    && (focus?.GetFocusedElement() is null || ReferenceEquals(focus.GetFocusedElement(), topLevel)))
                    arrow.Focus(WorkspaceFocusInput.Current);
                return;
            }
            if (_resultView != BooruResultView.Gallery) return;
            // The queued render must see the direction before it picks a cursor on the new page.
            Render(force: false);
            _galleryHitsDock.FollowCurrent();
            // Restore the stage after a pager click or stage shortcut while the user is still there.
            if (focusMoved || !fromPagerButton && !fromStage || topLevel is Window { IsActive: false }) return;
            IInputElement? focused = focus?.GetFocusedElement();
            if (focused == null || ReferenceEquals(focused, topLevel) || ReferenceEquals(focused, origin)) FocusGalleryStage();
        }
        finally
        {
            if (_galleryPageEntry == entry) _galleryPageEntry = null;
            if (_sidebarPageEntry == entry) _sidebarPageEntry = null;
            topLevel?.RemoveHandler(GotFocusEvent, TrackFocus);
        }

        void TrackFocus(object? sender, FocusChangedEventArgs e)
        {
            if (e.Source is IInputElement target && !ReferenceEquals(target, origin) && !ReferenceEquals(target, topLevel))
                focusMoved = true;
        }
    }
}
