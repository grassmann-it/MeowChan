using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private const double ArchiveSplitGap = PanelResizeGrip.Gutter;
    private Grid? _largeReaderLayout;
    private PanelDockDrag? _threadListDockDrag;
    private bool _threadListRight;
    private double _topThreadListRoom;

    internal bool ArchiveThreadListRightPreference
    {
        get => _threadListRight;
        set => ArchiveThreadListEdgePreference = value ? ThreadListEdge.Right : ThreadListEdge.Left;
    }

    /// <summary>The saved place of the list: a side, or a strip at the top or bottom (ArchivePage.ThreadStrip.cs).</summary>
    internal ThreadListEdge ArchiveThreadListEdgePreference
    {
        get => _threadListStrip ?? (_threadListRight ? ThreadListEdge.Right : ThreadListEdge.Left);
        set
        {
            ThreadListEdge? strip = value is ThreadListEdge.Top or ThreadListEdge.Bottom ? value : null;
            bool right = strip == null ? value == ThreadListEdge.Right : _threadListRight;
            if (_threadListStrip == strip && _threadListRight == right) return;
            _threadListStrip = strip;
            _threadListRight = right;
            UpdateLayoutMode();
        }
    }

    private Grid ThreadListHost => _largeReader && _largeReaderLayout is { } large ? large : ArchiveSplit;
    private int ThreadListColumn => _threadListRight ? 2 : 0;
    private int ThreadReaderColumn => 2 - ThreadListColumn;
    private double ThreadListViewportWidth => !_largeReader ? Bounds.Width
        : _largeReaderLayout is { Bounds.Width: > 0 } large ? large.Bounds.Width
        : TopLevel.GetTopLevel(this)?.ClientSize.Width ?? Bounds.Width;
    private double LargeReaderSideListInset => !_largeReader ? 0
        : _threadListRight ? ArchiveRoot.Margin.Right : ArchiveRoot.Margin.Left;

    private void InitializeThreadListDock()
    {
        bool Visible() => !_ended && !_obscuredByGallery && !IsReaderDialogOpen
            && ArchiveListPane.IsEffectivelyVisible && (ArchiveSplitter.IsVisible || _threadStripApplied);
        _threadListDockDrag = new PanelDockDrag(ArchiveThreadListHeader, ArchiveListPane, () => ThreadListHost,
            () => Visible() && !ReaderMedia.SidebarLayoutLocked, () => new(true, 0, ThreadStripOffered, 0),
            id => MoveThreadList(id switch
            {
                MediaPanelKeys.PlacementRightCommandId => ThreadListEdge.Right,
                MediaPanelKeys.PlacementTopCommandId => ThreadListEdge.Top,
                MediaPanelKeys.PlacementBottomCommandId => ThreadListEdge.Bottom,
                _ => ThreadListEdge.Left
            }),
            includeLeft: true, namePrefix: "ArchiveThreadListDrag",
            locked: () => Visible() && ReaderMedia.SidebarLayoutLocked, title: () => Texts.T("archive.threadList.compact"),
            dragThrough: IsThreadListDragThrough);
        ArchiveThreadListHeader.AttachedToVisualTree += (_, _) => DescribeThreadListHeader();
        ArchiveListPane.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && _mediaSidebarAtTop) ArrangeThreadListBelowTopDock();
        };
        InitializeThreadStrip();
    }

    // A media dock at the top spans the whole page: its host covers the thread list's columns, keeps an empty column where
    // the list stands and the list itself starts below the dock and its splitter. Nothing is re-parented, so video keeps playing.
    private void ArrangeThreadListBelowTopDock()
    {
        if (_ended) return;
        Grid outer = ThreadListHost;
        Control? readerSide = _largeReader ? _largeReaderFrame : ArchiveReaderPane;
        if (readerSide == null || !ReferenceEquals(readerSide.Parent, outer)) return;
        Grid? host = _mediaSidebarHost;
        bool top = _mediaSidebarAtTop && host != null
            && (ReferenceEquals(host, readerSide) || !_largeReader && ReferenceEquals(host, ArchiveReaderPane));
        // A strip already spans the page: the reader takes every column and the list needs no room beside the dock.
        bool strip = _threadStripApplied;
        bool beside = top && !strip && ArchiveSplitter.IsVisible && ArchiveListPane.IsVisible
            && Grid.GetColumn(ArchiveListPane) == ThreadListColumn;
        ColumnDefinition listTrack = outer.ColumnDefinitions[ThreadListColumn];
        double listWidth = listTrack.ActualWidth > 0 ? listTrack.ActualWidth : listTrack.Width.IsAbsolute ? listTrack.Width.Value : 0;
        double room = beside ? listWidth + 3 * ArchiveSplitGap : 0;
        Grid.SetColumn(readerSide, top || strip ? 0 : ThreadReaderColumn);
        Grid.SetColumnSpan(readerSide, top || strip ? 3 : 1);
        double offset = 0;
        if (top && !strip && host!.RowDefinitions.Count > 1)
            offset = host.RowDefinitions[0].Height.Value + host.RowDefinitions[1].Height.Value;
        Thickness below = new(0, offset, 0, 0);
        if (ReferenceEquals(ArchiveListPane.Parent, outer))
        {
            Thickness inset = ArchiveRoot.Margin;
            Thickness listMargin = !_largeReader ? below : strip
                ? new Thickness(inset.Left, 0, inset.Right, IsThreadListStripAtTop ? 0 : inset.Bottom)
                : new Thickness(_threadListRight ? 0 : inset.Left, offset, _threadListRight ? inset.Right : 0, inset.Bottom);
            if (ArchiveListPane.Margin != listMargin) ArchiveListPane.Margin = listMargin;
        }
        Thickness splitterMargin = new(0, offset, 0, _largeReader ? ArchiveRoot.Margin.Bottom : 0);
        if (ArchiveSplitter.Margin != splitterMargin) ArchiveSplitter.Margin = splitterMargin;
        _topThreadListRoom = room;
        if (!top) return;
        ColumnDefinitions columns = host!.ColumnDefinitions;
        int empty = ThreadListColumn, posts = ThreadReaderColumn;
        foreach (ColumnDefinition column in columns) { column.MinWidth = 0; column.MaxWidth = double.PositiveInfinity; }
        columns[empty].Width = new GridLength(room);
        columns[1].Width = new GridLength(0);
        columns[posts].Width = GridLength.Star;
        if (_largeReader) Grid.SetColumn(ArchiveReaderPane, posts);
        else
        {
            Grid.SetColumn(ArchiveReaderContent, posts);
            Grid.SetColumn(ArchiveReaderEmptyStates, posts);
            if (ReaderHeaderRows is { } header) Grid.SetColumn(header, posts);
        }
    }

    // The full-width filter button, the scope chip and the magnifier of the search field start a drag once moved; a click stays theirs.
    private bool IsThreadListDragThrough(Visual hit) =>
        WorkspaceDrag.Part<FilterToggleButton>(hit, ArchiveThreadListHeader) != null
        || WorkspaceDrag.Part<SearchScopeChip>(hit, ArchiveThreadListHeader) != null
        || WorkspaceDrag.Part<SearchBox>(hit, ArchiveThreadListHeader) is { } box && ReferenceEquals(hit, box.InnerLeftContent);

    internal bool TryCancelReaderDockDrag() =>
        _threadListDockDrag?.TryCancel() == true || TryCancelMediaSidebarDrag();

    private void DescribeThreadListHeader()
    {
        bool enabled = ArchiveSplitter.IsVisible && !ReaderMedia.SidebarLayoutLocked;
        ArchiveSplitter.IsEnabled = enabled;
        if (!enabled) _threadListDockDrag?.TryCancel();
        PanelDockDrag.DescribeHeader(ArchiveThreadListHeader, enabled, "archive.threadList.dragHint");
    }

    private void AddThreadListSideMenu(ContextMenuBuilder menu)
    {
        bool unlocked = !ReaderMedia.SidebarLayoutLocked;
        string? reason = unlocked ? null : Texts.T("media.layout.lockedReason");
        const string group = "archive.threadList.side";
        menu.Section();
        if (CanToggleThreadList)
            menu.Command(ThreadListCommandId, () => ClosePageMenuAnd(ToggleThreadList),
                label: Texts.T(ThreadListHiddenNow ? "archive.threadList.show" : "archive.threadList.hide"));
        menu.GroupHeading(group, Texts.T("archive.threadList.compact"))
            .Radio(group, group + ".left", Texts.T("archive.threadList.left"), _threadListStrip == null && !_threadListRight,
                () => MoveThreadList(ThreadListEdge.Left), unlocked, reason, icon: "panel-left", showChoiceIcon: true)
            .Radio(group, group + ".right", Texts.T("archive.threadList.right"), _threadListStrip == null && _threadListRight,
                () => MoveThreadList(ThreadListEdge.Right), unlocked, reason, icon: "panel-right", showChoiceIcon: true);
        if (ThreadStripOffered)
            menu.Radio(group, group + ".top", Texts.T("archive.threadList.top"), _threadListStrip == ThreadListEdge.Top,
                    () => MoveThreadList(ThreadListEdge.Top), unlocked, reason, icon: PanelDragZones.Icon(PanelDragEdge.Top), showChoiceIcon: true)
                .Radio(group, group + ".bottom", Texts.T("archive.threadList.bottom"), _threadListStrip == ThreadListEdge.Bottom,
                    () => MoveThreadList(ThreadListEdge.Bottom), unlocked, reason, icon: PanelDragZones.Icon(PanelDragEdge.Bottom), showChoiceIcon: true);
    }

    private void MoveThreadList(ThreadListEdge edge)
    {
        ReaderMediaPreferences media = ReaderMedia;
        if (_ended || media.SidebarLayoutLocked || edge == ArchiveThreadListEdgePreference) return;
        ThreadListEdge? strip = edge is ThreadListEdge.Top or ThreadListEdge.Bottom ? edge : null;
        bool right = strip == null ? edge == ThreadListEdge.Right : _threadListRight;
        double gap = ReaderMediaSidebarRules.Gaps(_largeReader) + ReaderMediaSidebarRules.SplitterWidth;
        double fullWidth = ThreadListHost.Bounds.Width;
        // Beside a media dock on the same side: swap when both saved widths and the posts do not fit.
        bool swap = strip == null && ArchiveSplitter.IsVisible && _mediaSidebarShown && !_mediaSidebarAtBottom && media.SidebarRight == right
            && fullWidth < ArchiveListPaneWidth + LargeReaderSideListInset + 3 * ArchiveSplitGap + media.SidebarWidth + media.ContentMinimumWidth + gap;
        _threadListRight = right;
        _threadListStrip = strip;
        if (swap)
        {
            ActiveMediaSidebarDockState.ClearDrag();
            _readerDisplayPreferences.Media = media with { SidebarRight = !right };
        }
        UpdateLayoutMode();
        LayoutMediaSidebar(force: true);
        if (SaveReaderMediaSwitches is { } save)
            OpenActions.Start(() => SaveMediaSwitchAsync(save(config =>
            {
                config.ArchiveThreadListEdge = edge;
                if (swap) config.ReaderMediaSidebarSide = right ? Config.ReaderMediaSidebarSideLeft : Config.ReaderMediaSidebarSideRight;
            }, swap ? [SettingsFieldId.ReaderMediaSidebarSide] : [])), "archive.threadList.side");
    }

    private void LayoutThreadList(bool beside, bool listOff)
    {
        Grid host = ThreadListHost;
        if (ApplyThreadStrip(host, ThreadStripWanted && beside && !listOff))
        {
            ArrangeThreadListBelowTopDock();
            return;
        }
        bool split = beside && !listOff;
        double inset = LargeReaderSideListInset;
        double outside = _largeReader ? inset : ArchiveRoot.Margin.Left + ArchiveRoot.Margin.Right;
        ColumnDefinition list = host.ColumnDefinitions[ThreadListColumn];
        ColumnDefinition reader = host.ColumnDefinitions[ThreadReaderColumn];
        reader.MinWidth = 0;
        reader.MaxWidth = double.PositiveInfinity;
        reader.Width = GridLength.Star;
        list.MaxWidth = split
            ? inset + Math.Clamp(ThreadListViewportWidth - outside - 3 * ArchiveSplitGap - ReaderMediaSidebarRules.PostsMinimumWidth,
                Config.ArchiveSplitWidthMinimum, Config.ArchiveSplitWidthMaximum)
            : double.PositiveInfinity;
        list.Width = new GridLength(split ? Math.Min(ArchiveListPaneWidth + inset, list.MaxWidth) : 0);
        host.ColumnDefinitions[1].Width = new GridLength(split ? ArchiveSplitGap : 0);
        host.ColumnSpacing = split ? ArchiveSplitGap : 0;
        Grid.SetIsSharedSizeScope(host, split);
        bool hasList = !_largeReader || ReferenceEquals(ArchiveListPane.Parent, host);
        if (hasList)
        {
            Grid.SetRow(ArchiveListPane, 0);
            Grid.SetColumn(ArchiveListPane, beside ? ThreadListColumn : ThreadReaderColumn);
            Grid.SetColumnSpan(ArchiveListPane, 1);
            Grid.SetRow(ArchiveSplitter, 0);
            Grid.SetColumn(ArchiveSplitter, 1);
            Grid.SetColumnSpan(ArchiveSplitter, 1);
        }
        if (_largeReaderFrame is { } frame && _largeReader)
        {
            Grid.SetRow(frame, 0);
            Grid.SetColumn(frame, ThreadReaderColumn);
            Grid.SetColumnSpan(frame, 1);
        }
        else
        {
            Grid.SetRow(ArchiveReaderPane, 0);
            Grid.SetColumn(ArchiveReaderPane, ThreadReaderColumn);
            Grid.SetColumnSpan(ArchiveReaderPane, 1);
            Grid.SetRow(ArchiveStatusOverlay, 0);
            Grid.SetColumn(ArchiveStatusOverlay, ThreadReaderColumn);
            Grid.SetColumnSpan(ArchiveStatusOverlay, 1);
        }
        ArchiveSplitter.IsVisible = split;
        ArchiveListPane.IsVisible = _largeReader ? split : (beside || !_showReader) && !listOff;
        ArrangeThreadListBelowTopDock();
    }

    private DeferredLayoutUpdate? _largeReaderFit;
    private Size _largeReaderClientSize;

    // During measure the old side track still takes space. Keep the last toolbar projection
    // until the host has arranged both the thread list and the media frame at the new size.
    private bool AwaitLargeReaderDockLayout()
    {
        if (!_largeReader || _largeReaderFit == null || TopLevel.GetTopLevel(_largeReaderLayout!) is not { } root
            || root.ClientSize == _largeReaderClientSize) return false;
        _largeReaderFit.Request();
        return true;
    }

    private Grid MountLargeReaderThreadList(Grid frame)
    {
        if (_largeReaderLayout == null)
        {
            Grid layout = new()
            {
                Name = "ReaderLargeLayout", ColumnDefinitions = new("0,0,*"),
                [!MarginProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(WorkspaceTokens.InsetPageTop)
            };
            DeferredLayoutUpdate fit = _largeReaderFit = new(() =>
            {
                if (!_largeReader || _ended || TopLevel.GetTopLevel(layout) is not { } root) return;
                _largeReaderClientSize = root.ClientSize;
                UpdateLayoutMode();
                LayoutMediaSidebar();
                ReaderToolbar.DirectHost?.InvalidateMeasure();
            });
            layout.SizeChanged += (_, e) => { if (e.WidthChanged || e.HeightChanged) fit.Request(); };
            _largeReaderLayout = layout;
            _readerWideSidebar = TrackSidebarWidth(layout, large: true);
        }
        Reparent(frame, _largeReaderLayout, 0);
        UpdateLayoutMode();
        return _largeReaderLayout;
    }

    private bool UpdateLargeReaderThreadList()
    {
        bool wanted = LargeReaderListWanted;
        bool mounted = ReferenceEquals(ArchiveListPane.Parent, _largeReaderLayout);
        if (!wanted)
        {
            ArchiveAttachmentView.SetLoadingSuspended(ArchiveListPane, true);
            ArchiveListPane.IsVisible = ArchiveSplitter.IsVisible = false;
            _archiveListCancellation?.Cancel();
            if (mounted) ReturnThreadListToArchive();
            else if (_threadStripHost is { } stripHost) LeaveThreadStrip(stripHost);
            if (_archiveMediaCounts?.IsRunning == true) CancelArchiveMediaCounts();
            return false;
        }
        if (mounted) return false;
        _threadListDockDrag?.ReleaseOverlay();
        _largeListKeyContext = KeyContextHost.Install(ArchiveListPane, _ => "archive");
        _largeListPreviewRoot = _archiveLocalPreview?.AttachTo(ArchiveListPane);
        Reparent(ArchiveListPane, _largeReaderLayout!);
        Reparent(ArchiveSplitter, _largeReaderLayout!);
        Grid.SetRow(ArchiveSplitter, 0);
        Grid.SetColumn(ArchiveSplitter, 1);
        Grid.SetColumnSpan(ArchiveSplitter, 1);
        ArchiveAttachmentView.SetLoadingSuspended(ArchiveListPane, _obscuredByGallery);
        return true;
    }

    private void ReturnThreadListToArchive()
    {
        if (_largeReaderLayout is not { } layout) return;
        CancelLargeReaderListReveal();
        if (ReferenceEquals(_threadStripHost, layout)) LeaveThreadStrip(layout);
        _threadListDockDrag?.ReleaseOverlay();
        if (ReferenceEquals(ArchiveListPane.Parent, layout))
        {
            _archiveListCancellation?.Cancel();
            CloseFilterSurface(restoreFocus: false);
            Reparent(ArchiveListPane, ArchiveSplit, 0);
        }
        if (ReferenceEquals(ArchiveSplitter.Parent, layout))
        {
            Reparent(ArchiveSplitter, ArchiveSplit, 1);
            Grid.SetRow(ArchiveSplitter, 0);
            Grid.SetColumn(ArchiveSplitter, 1);
            Grid.SetColumnSpan(ArchiveSplitter, 1);
        }
        ReleaseLargeReaderListRoots();
    }
}
