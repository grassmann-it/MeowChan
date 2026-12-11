using System;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private const double ArchiveSplitGap = 6;
    private Grid? _largeReaderLayout;
    private PanelDockDrag? _threadListDockDrag;
    private bool _threadListRight;

    internal bool ArchiveThreadListRightPreference
    {
        get => _threadListRight;
        set
        {
            if (_threadListRight == value) return;
            _threadListRight = value;
            UpdateLayoutMode();
        }
    }

    private Grid ThreadListHost => _largeReader && _largeReaderLayout is { } large ? large : ArchiveSplit;
    private int ThreadListColumn => _threadListRight ? 2 : 0;
    private int ThreadReaderColumn => 2 - ThreadListColumn;
    private double ThreadListViewportWidth => !_largeReader ? Bounds.Width
        : _largeReaderLayout is { Bounds.Width: > 0 } large ? large.Bounds.Width
        : TopLevel.GetTopLevel(this)?.ClientSize.Width ?? Bounds.Width;

    private void InitializeThreadListDock()
    {
        bool Visible() => !_ended && !_obscuredByGallery && !IsReaderDialogOpen
            && ArchiveListPane.IsEffectivelyVisible && ArchiveSplitter.IsVisible;
        _threadListDockDrag = new PanelDockDrag(ArchiveThreadListHeader, ArchiveListPane, () => ThreadListHost,
            () => Visible() && !ReaderMedia.SidebarLayoutLocked, () => new(true, 0, false, 0),
            id => MoveThreadList(id == MediaPanelKeys.PlacementRightCommandId),
            includeLeft: true, namePrefix: "ArchiveThreadListDrag",
            locked: () => Visible() && ReaderMedia.SidebarLayoutLocked, title: () => Texts.T("archive.threadList.compact"));
        ArchiveThreadListHeader.AttachedToVisualTree += (_, _) => DescribeThreadListHeader();
    }

    internal bool TryCancelReaderDockDrag() =>
        _threadListDockDrag?.TryCancel() == true || TryCancelMediaSidebarDrag();

    private void DescribeThreadListHeader()
    {
        bool enabled = ArchiveSplitter.IsVisible && !ReaderMedia.SidebarLayoutLocked;
        ArchiveSplitter.IsEnabled = !ReaderMedia.SidebarLayoutLocked;
        if (!enabled) _threadListDockDrag?.TryCancel();
        PanelDockDrag.DescribeHeader(ArchiveThreadListHeader, enabled, "archive.threadList.dragHint");
    }

    private void AddThreadListSideMenu(ContextMenuBuilder menu)
    {
        bool unlocked = !ReaderMedia.SidebarLayoutLocked;
        string? reason = unlocked ? null : Texts.T("media.layout.lockedReason");
        const string group = "archive.threadList.side";
        menu.Section().GroupHeading(group, Texts.T("archive.threadList.compact"))
            .Radio(group, group + ".left", Texts.T("archive.threadList.left"), !_threadListRight,
                () => MoveThreadList(false), unlocked, reason, icon: "panel-left", showChoiceIcon: true)
            .Radio(group, group + ".right", Texts.T("archive.threadList.right"), _threadListRight,
                () => MoveThreadList(true), unlocked, reason, icon: "panel-right", showChoiceIcon: true);
    }

    private void MoveThreadList(bool right)
    {
        ReaderMediaPreferences media = ReaderMedia;
        if (_ended || _threadListRight == right || media.SidebarLayoutLocked) return;
        double gap = ReaderMediaSidebarRules.Gaps(_largeReader) + ReaderMediaSidebarRules.SplitterWidth;
        double fullWidth = ThreadListHost.Bounds.Width;
        bool swap = ArchiveSplitter.IsVisible && _mediaSidebarShown && !_mediaSidebarAtBottom && media.SidebarRight == right
            && fullWidth < ArchiveListPaneWidth + 3 * ArchiveSplitGap + media.SidebarWidth + media.ContentMinimumWidth + gap;
        _threadListRight = right;
        if (swap)
        {
            ActiveMediaSidebarDockState.ClearDrag();
            _readerDisplayPreferences.Media = media with { SidebarRight = !right };
        }
        LayoutThreadList(CanShowArchivePreviewBesideList, IsThreadListHiddenBySwitch);
        if (swap) LayoutMediaSidebar();
        if (SaveReaderMediaSwitches is { } save)
            OpenActions.Start(() => SaveMediaSwitchAsync(save(config =>
            {
                config.ArchiveThreadListRight = right;
                if (swap) config.ReaderMediaSidebarSide = right ? Config.ReaderMediaSidebarSideLeft : Config.ReaderMediaSidebarSideRight;
            }, swap ? [SettingsFieldId.ReaderMediaSidebarSide] : [])), "archive.threadList.side");
    }

    private void LayoutThreadList(bool beside, bool listOff)
    {
        Grid host = ThreadListHost;
        bool split = beside && !listOff;
        Thickness inset = _largeReader ? default : ArchiveRoot.Margin;
        ColumnDefinition list = host.ColumnDefinitions[ThreadListColumn];
        ColumnDefinition reader = host.ColumnDefinitions[ThreadReaderColumn];
        reader.MinWidth = 0;
        reader.MaxWidth = double.PositiveInfinity;
        reader.Width = GridLength.Star;
        list.MaxWidth = split
            ? Math.Clamp(ThreadListViewportWidth - inset.Left - inset.Right - 3 * ArchiveSplitGap - ReaderMediaSidebarRules.PostsMinimumWidth,
                Config.ArchiveSplitWidthMinimum, Config.ArchiveSplitWidthMaximum)
            : double.PositiveInfinity;
        list.Width = new GridLength(split ? Math.Min(ArchiveListPaneWidth, list.MaxWidth) : 0);
        host.ColumnDefinitions[1].Width = new GridLength(split ? ArchiveSplitGap : 0);
        host.ColumnSpacing = split ? ArchiveSplitGap : 0;
        Grid.SetIsSharedSizeScope(host, split);
        Grid.SetColumn(ArchiveListPane, beside ? ThreadListColumn : ThreadReaderColumn);
        if (_largeReaderFrame is { } frame && _largeReader)
            Grid.SetColumn(frame, ThreadReaderColumn);
        else
        {
            Grid.SetColumn(ArchiveReaderPane, ThreadReaderColumn);
            Grid.SetColumn(ArchiveStatusOverlay, ThreadReaderColumn);
        }
        ArchiveSplitter.IsVisible = split;
        ArchiveListPane.IsVisible = _largeReader ? split : (beside || !_showReader) && !listOff;
    }

    private Grid MountLargeReaderThreadList(Grid frame)
    {
        if (_largeReaderLayout == null)
        {
            Grid layout = new() { Name = "ReaderLargeLayout", ColumnDefinitions = new("0,0,*") };
            DeferredLayoutUpdate fit = new(() =>
            {
                if (_largeReader && !_ended) UpdateLayoutMode();
            });
            layout.SizeChanged += (_, e) => { if (e.WidthChanged) fit.Request(); };
            _largeReaderLayout = layout;
        }
        Reparent(frame, _largeReaderLayout, 0);
        _threadListDockDrag?.ReleaseOverlay();
        Reparent(ArchiveListPane, _largeReaderLayout);
        Reparent(ArchiveSplitter, _largeReaderLayout);
        UpdateLayoutMode();
        return _largeReaderLayout;
    }

    private void ReturnThreadListToArchive()
    {
        if (_largeReaderLayout is not { } layout) return;
        _threadListDockDrag?.ReleaseOverlay();
        if (ReferenceEquals(ArchiveListPane.Parent, layout)) Reparent(ArchiveListPane, ArchiveSplit, 0);
        if (ReferenceEquals(ArchiveSplitter.Parent, layout)) Reparent(ArchiveSplitter, ArchiveSplit, 1);
    }
}
