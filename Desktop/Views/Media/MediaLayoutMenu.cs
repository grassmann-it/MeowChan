using System;
using System.Collections.Generic;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// Whether the current Media page dimensions fit the media sidebar on the side and at the bottom, together with the DIP thresholds
/// shown when a fixed placement does not fit right now. Unconstrained by default when the page has not been measured yet.
/// </summary>
internal readonly record struct MediaPanelPlacementRoom(
    bool SideFits,
    double MinimumSideWidthDip,
    bool BottomFits,
    double MinimumBottomHeightDip)
{
    internal static MediaPanelPlacementRoom Unconstrained => new(true, 0, true, 0);

    internal static MediaPanelPlacementRoom Measure(
        double hostWidth,
        double nominalSideWidth,
        double hardMinimumSideWidth,
        double availableHeight,
        double contentMinimumHeight = AdaptiveMediaDockRules.ContentMinimumHeight,
        bool? currentlyOnSide = null,
        bool? currentlyAtBottom = null)
    {
        bool sideFits = AdaptiveMediaDockRules.FitsOnSide(hostWidth, nominalSideWidth, hardMinimumSideWidth, currentlyOnSide);
        double minWidth = Math.Ceiling(AdaptiveMediaDockRules.SideWidthThreshold(nominalSideWidth, hardMinimumSideWidth, currentlyOnSide));
        bool bottomFits = AdaptiveMediaDockRules.FitsAtBottom(availableHeight, contentMinimumHeight, currentlyAtBottom);
        double minHeight = Math.Ceiling(AdaptiveMediaDockRules.BottomHeightThreshold(contentMinimumHeight, currentlyAtBottom));
        return new(sideFits, minWidth, bottomFits, minHeight);
    }
}

/// <summary>
/// The complete Media page layout choice edited by <see cref="MediaLayoutMenu"/>: the page blocks and side widths (<see cref="MediaPageLayout"/>),
/// the media sidebar's dock placement and saved bottom height, and whether the layout is locked against splitter resizing, position changes and reset.
/// </summary>
internal readonly record struct MediaPageLayoutChoice(
    MediaPageLayout Layout,
    MediaSidebarPlacement PanelPlacement = MediaSidebarPlacement.Auto,
    int PanelDockHeight = AdaptiveMediaDockRules.BottomHeightDefault,
    bool LayoutLocked = false,
    bool ManualDockHeight = false)
{
    internal static MediaPageLayoutChoice Reset => new(
        MediaPageLayout.Reset,
        MediaSidebarPlacement.Auto,
        AdaptiveMediaDockRules.BottomHeightDefault,
        LayoutLocked: false);

    internal MediaPageLayoutChoice Normalized() => new(
        (Layout ?? MediaPageLayout.Standard).Normalized(),
        Enum.IsDefined(PanelPlacement) ? PanelPlacement : MediaSidebarPlacement.Auto,
        AdaptiveMediaDockRules.ClampBottomHeight(PanelDockHeight),
        LayoutLocked, ManualDockHeight);
}

/// <summary>
/// MP5 on GL3's shared layout menu (C15): the media page's half of the "Layout" menu, pure and without a control, like <c>GalleryLayoutMenu</c>.
/// <see cref="Rows"/> describes the menu for a layout as a <see cref="LayoutMenuModel"/>; <see cref="Apply(string, MediaPageLayoutChoice)"/> says which layout and dock placement a row asks for.
/// The "Layout" button's flyout (<see cref="LayoutMenuPanel"/>), its submenu under More (Barebones, narrow pages) and the right-click on empty
/// grid space (<see cref="LayoutMenuBuilder.ToContextMenu"/>) are all made from the rows, so they cannot disagree, and a test can read what the
/// menu offers and what each row would change without a window. Every row computes the whole next layout from the current one; the page applies
/// it (visibility, placement and sizes only) and saves it.
/// Sections: the tag list (switch and side; the width is the drag handle on its edge), the media sidebar (switch and unified Left / Right / Bottom / Automatic placement), the rows above the grid, the parts of a tile's caption,
/// the tile size, the ready-made layouts (the one that matches is checked) and "Reset layout".
/// </summary>
internal static class MediaLayoutMenu
{
    internal const string IdPrefix = "media.layout.";
    internal const string TagListId = IdPrefix + "tagList", SideLeftId = IdPrefix + "side.left", SideRightId = IdPrefix + "side.right",
        SideTopId = IdPrefix + "side.top", SideBottomId = IdPrefix + "side.bottom",
        PanelId = IdPrefix + "panel", PanelSideLeftId = IdPrefix + "panelSide.left", PanelSideRightId = IdPrefix + "panelSide.right",
        PanelPlacementBottomId = IdPrefix + "panelPlacement.bottom", PanelPlacementTopId = IdPrefix + "panelPlacement.top", PanelPlacementAutoId = IdPrefix + "panelPlacement.auto",
        ChipsId = IdPrefix + "chips", StatusId = IdPrefix + "status",
        CaptionNameId = IdPrefix + "caption.name", CaptionTagsId = IdPrefix + "caption.tags", CaptionQueueId = IdPrefix + "caption.queue",
        CaptionSourceId = IdPrefix + "caption.source", CaptionDetailsId = IdPrefix + "caption.details",
        SizeSmallId = IdPrefix + "size.small", SizeMediumId = IdPrefix + "size.medium",
        SizeLargeId = IdPrefix + "size.large", PresetStandardId = IdPrefix + "preset.standard", PresetBooruId = IdPrefix + "preset.booru",
        PresetGridSidebarId = IdPrefix + "preset.gridSidebar", LockId = IdPrefix + "lock", ResetId = IdPrefix + "reset";

    /// <summary>The exclusive groups of the tag list's side, the media panel's placement, the size and the presets.</summary>
    internal const string SideGroup = "side", PanelSideGroup = "panelSide", SizeGroup = "size", PresetGroup = "preset";

    internal static IReadOnlyList<string> PanelPlacementRowIds { get; } =
    [
        PanelSideLeftId,
        PanelSideRightId,
        PanelPlacementTopId,
        PanelPlacementBottomId,
        PanelPlacementAutoId
    ];

    internal static string? CommandIdForRow(string rowId) => rowId switch
    {
        PanelId => MediaPanelKeys.ToggleCommandId,
        PanelSideLeftId => MediaPanelKeys.PlacementLeftCommandId,
        PanelSideRightId => MediaPanelKeys.PlacementRightCommandId,
        PanelPlacementBottomId => MediaPanelKeys.PlacementBottomCommandId,
        PanelPlacementTopId => MediaPanelKeys.PlacementTopCommandId,
        PanelPlacementAutoId => MediaPanelKeys.PlacementAutoCommandId,
        _ => null
    };

    internal static string? RowIdForCommand(string commandId) => commandId switch
    {
        MediaPanelKeys.PlacementLeftCommandId => PanelSideLeftId,
        MediaPanelKeys.PlacementRightCommandId => PanelSideRightId,
        MediaPanelKeys.PlacementBottomCommandId => PanelPlacementBottomId,
        MediaPanelKeys.PlacementTopCommandId => PanelPlacementTopId,
        MediaPanelKeys.PlacementAutoCommandId => PanelPlacementAutoId,
        _ => null
    };

    /// <summary>
    /// Why a media sidebar placement choice cannot be chosen right now, or null when it is available.
    /// Accepts either the menu row ID or the corresponding placement command ID.
    /// </summary>
    internal static string? PlacementDisabledReason(
        string rowOrCommandId,
        MediaPageLayout current,
        MediaPanelPlacementRoom? panelRoom = null,
        bool layoutLocked = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        string rowId = RowIdForCommand(rowOrCommandId) ?? rowOrCommandId;
        if (rowId is not (PanelSideLeftId or PanelSideRightId or PanelPlacementBottomId or PanelPlacementTopId or PanelPlacementAutoId))
            return null;
        if (layoutLocked)
            return Texts.T("media.layout.lockedReason");
        if (!current.Normalized().Panel)
            return Texts.T("media.layout.panelPlacement.needsPanel");
        return PlacementRoomDisabledReason(rowId, panelRoom ?? MediaPanelPlacementRoom.Unconstrained);
    }

    internal static string? PlacementRoomDisabledReason(string rowId, MediaPanelPlacementRoom room)
    {
        if (rowId is PanelSideLeftId or PanelSideRightId && !room.SideFits)
            return Texts.T("media.layout.panelPlacement.needsWidth", room.MinimumSideWidthDip);
        if (rowId is PanelPlacementBottomId or PanelPlacementTopId && !room.BottomFits)
            return Texts.T("media.layout.panelPlacement.needsHeight", room.MinimumBottomHeightDip);
        return null;
    }

    internal static IEnumerable<LayoutMenuRow> PlacementRows(MediaSidebarPlacement placement, MediaPanelSide side,
        Func<string, string?> disabledReason, bool includeLeft = true)
    {
        LayoutMenuRow Choice(string id, string labelKey, string icon, bool selected) =>
            new(LayoutMenuRowKind.Choice, id, Texts.T(labelKey))
            {
                Checked = selected,
                Group = PanelSideGroup,
                IconKey = icon,
                ShowChoiceIcon = true,
                CommandId = CommandIdForRow(id),
                DisabledReason = disabledReason(id)
            };

        if (includeLeft && PanelDockAvailability.Allows(PanelDragEdge.Left))
            yield return EdgeChoice(PanelDragEdge.Left, PanelSideLeftId, placement == MediaSidebarPlacement.Right && side == MediaPanelSide.Left);
        if (PanelDockAvailability.Allows(PanelDragEdge.Right))
            yield return EdgeChoice(PanelDragEdge.Right, PanelSideRightId, placement == MediaSidebarPlacement.Right && side == MediaPanelSide.Right);
        if (PanelDockAvailability.Allows(PanelDragEdge.Top))
            yield return EdgeChoice(PanelDragEdge.Top, PanelPlacementTopId, placement == MediaSidebarPlacement.Top);
        if (PanelDockAvailability.Allows(PanelDragEdge.Bottom))
            yield return EdgeChoice(PanelDragEdge.Bottom, PanelPlacementBottomId, placement == MediaSidebarPlacement.Bottom);
        yield return Choice(PanelPlacementAutoId, "detail.previewPlacementAuto", "columns", placement == MediaSidebarPlacement.Auto);

        LayoutMenuRow EdgeChoice(PanelDragEdge edge, string id, bool selected) =>
            Choice(id, PanelDragZones.LabelKey(edge), PanelDragZones.Icon(edge), selected);
    }

    internal static LayoutMenuRow LockRow(bool locked) => new(LayoutMenuRowKind.Toggle, LockId, Texts.T(LockId))
    {
        Checked = locked,
        Hint = Texts.T("media.layout.lockHelp"),
        IconKey = "lock",
        ShowChoiceIcon = true
    };

    internal static LayoutMenuRow ResetRow(bool locked) => new(LayoutMenuRowKind.Action, ResetId, Texts.T(ResetId))
    {
        Hint = Texts.T("media.layout.resetHelp"),
        DisabledReason = locked ? Texts.T("media.layout.reset.locked") : null,
        IconKey = "rotate-ccw"
    };

    private static readonly (string Id, MediaTileCaption Part, string Icon)[] Captions =
    [
        (CaptionNameId, MediaTileCaption.Name, "type"),
        (CaptionTagsId, MediaTileCaption.TagCount, "tag"),
        (CaptionQueueId, MediaTileCaption.QueueMark, MediaBadgeIcons.Queued),
        (CaptionSourceId, MediaTileCaption.Source, "globe"),
        (CaptionDetailsId, MediaTileCaption.Details, "list")
    ];

    private static readonly (string Id, string Key, MediaTileSize Size)[] Sizes =
    [
        (SizeSmallId, "media.layout.size.small", MediaTileSize.Small),
        (SizeMediumId, "media.layout.size.medium", MediaTileSize.Medium),
        (SizeLargeId, "media.layout.size.large", MediaTileSize.Large)
    ];

    private static readonly (string Id, string Key, MediaLayoutPreset Preset)[] Presets =
    [
        (PresetStandardId, "media.layout.preset.standard", MediaLayoutPreset.Standard),
        (PresetBooruId, "media.layout.preset.booru", MediaLayoutPreset.BooruView),
        (PresetGridSidebarId, "media.layout.preset.gridSidebar", MediaLayoutPreset.GridWithSidebar)
    ];

    /// <summary>The accessible name of the menu in its context-menu form.</summary>
    internal static string MenuName => Texts.T("media.layout.menuName");

    /// <summary>
    /// The menu for the layout as it is now. Its title is the menu's name; the groups (sidebars, sidebar position, rows above the grid, cards, grid, ready-made layouts) carry headings. <paramref name="panelHint"/> is what
    /// the media panel's row says while the panel is chosen but hidden by the page dimensions (the tooltip of the row).
    /// </summary>
    internal static LayoutMenuModel Rows(
        MediaPageLayout current,
        string? panelHint = null,
        MediaSidebarPlacement panelPlacement = MediaSidebarPlacement.Auto,
        MediaPanelPlacementRoom? panelRoom = null,
        bool layoutLocked = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        MediaPageLayout now = current.Normalized();
        MediaSidebarPlacement placement = Enum.IsDefined(panelPlacement) ? panelPlacement : MediaSidebarPlacement.Auto;
        List<LayoutMenuRow> rows = [];
        void Toggle(string id, string label, bool on, string icon) =>
            rows.Add(new(LayoutMenuRowKind.Toggle, id, label) { Checked = on, IconKey = icon });
        void Choice(string group, string id, string label, bool on) => rows.Add(new(LayoutMenuRowKind.Choice, id, label) { Checked = on, Group = group });
        void Separator() => rows.Add(new(LayoutMenuRowKind.Separator, IdPrefix + "separator." + rows.Count, string.Empty));
        // A section names itself (like the gallery's menu): a heading line at the top of each group of rows.
        void Heading(string key) => rows.Add(new(LayoutMenuRowKind.Note, IdPrefix + "heading." + rows.Count, Texts.T(key)));
        // The placement of a side bar means nothing while its bar is off or locked: the radios say so instead of silently doing nothing.
        void Side(string group, string id, string label, bool on, bool barShown, string reasonKey) =>
            rows.Add(new(LayoutMenuRowKind.Choice, id, label)
            {
                Checked = on,
                Group = group,
                DisabledReason = layoutLocked ? Texts.T("media.layout.lockedReason") : barShown ? null : Texts.T(reasonKey)
            });
        Heading("media.layout.group.sidebars");
        Toggle(TagListId, Texts.T("media.tagList"), now.TagList, "tag");
        Side(SideGroup, SideLeftId, Texts.T("media.layout.side.left"), now.TagListSide == MediaTagListSide.Left, now.TagList, "media.layout.side.needsTagList");
        Side(SideGroup, SideRightId, Texts.T("media.layout.side.right"), now.TagListSide == MediaTagListSide.Right, now.TagList, "media.layout.side.needsTagList");
        Side(SideGroup, SideTopId, Texts.T(SideTopId), now.TagListSide == MediaTagListSide.Top, now.TagList, "media.layout.side.needsTagList");
        Side(SideGroup, SideBottomId, Texts.T(SideBottomId), now.TagListSide == MediaTagListSide.Bottom, now.TagList, "media.layout.side.needsTagList");
        Separator();
        Heading("media.sidebar.placement");
        rows.Add(new(LayoutMenuRowKind.Toggle, PanelId, Texts.T("media.layout.panel"))
        {
            Checked = now.Panel, Hint = now.Panel ? panelHint : null, CommandId = MediaPanelKeys.ToggleCommandId,
            IconKey = placement switch
            {
                MediaSidebarPlacement.Bottom => PanelDragZones.Icon(PanelDragEdge.Bottom),
                MediaSidebarPlacement.Top => PanelDragZones.Icon(PanelDragEdge.Top),
                _ => now.PanelSide == MediaPanelSide.Left ? "panel-left" : "panel-right"
            }
        });
        rows.AddRange(PlacementRows(placement, now.PanelSide, id => PlacementDisabledReason(id, now, panelRoom, layoutLocked)));
        Separator();
        Heading("media.layout.group.meta");
        Toggle(ChipsId, Texts.T(ChipsId), now.FilterChips, "filter");
        Toggle(StatusId, Texts.T(StatusId), now.StatusLine, "info");
        Separator();
        Heading("media.layout.group.cards");
        foreach ((string id, MediaTileCaption part, string icon) in Captions) Toggle(id, Texts.T(id), now.Caption.HasFlag(part), icon);
        Separator();
        Heading("media.layout.group.grid");
        foreach ((string id, string key, MediaTileSize size) in Sizes) Choice(SizeGroup, id, Texts.T(key), now.TileSize == size);
        Separator();
        Heading("media.layout.group.presets");
        MediaLayoutPreset? matching = now.MatchingPreset;
        foreach ((string id, string key, MediaLayoutPreset preset) in Presets) Choice(PresetGroup, id, Texts.T(key), matching == preset);
        Separator();
        rows.Add(LockRow(layoutLocked));
        rows.Add(ResetRow(layoutLocked));
        return new LayoutMenuModel(MenuName, rows);
    }

    /// <summary>The layout and panel dock state the row <paramref name="rowId"/> asks for, computed from <paramref name="current"/>; null for an unknown row.</summary>
    internal static MediaPageLayoutChoice? Apply(string rowId, MediaPageLayoutChoice current)
    {
        ArgumentNullException.ThrowIfNull(current.Layout);
        MediaPageLayoutChoice state = current.Normalized();
        MediaPageLayout now = state.Layout;
        switch (rowId)
        {
            case TagListId: return state with { Layout = now with { TagList = !now.TagList } };
            case SideLeftId: return state.LayoutLocked ? state : state with { Layout = now with { TagListSide = MediaTagListSide.Left } };
            case SideRightId: return state.LayoutLocked ? state : state with { Layout = now with { TagListSide = MediaTagListSide.Right } };
            case SideTopId: return state.LayoutLocked ? state : state with { Layout = now with { TagListSide = MediaTagListSide.Top } };
            case SideBottomId: return state.LayoutLocked ? state : state with { Layout = now with { TagListSide = MediaTagListSide.Bottom } };
            case PanelId: return state with { Layout = now with { Panel = !now.Panel } };
            case PanelSideLeftId: return state.LayoutLocked ? state : state with { Layout = now with { PanelSide = MediaPanelSide.Left }, PanelPlacement = MediaSidebarPlacement.Right };
            case PanelSideRightId: return state.LayoutLocked ? state : state with { Layout = now with { PanelSide = MediaPanelSide.Right }, PanelPlacement = MediaSidebarPlacement.Right };
            case PanelPlacementBottomId: return state.LayoutLocked ? state : state with { PanelPlacement = MediaSidebarPlacement.Bottom };
            case PanelPlacementTopId: return state.LayoutLocked ? state : state with { PanelPlacement = MediaSidebarPlacement.Top };
            case PanelPlacementAutoId: return state.LayoutLocked ? state : state with { Layout = now with { PanelSide = MediaPanelSide.Right }, PanelPlacement = MediaSidebarPlacement.Auto };
            case ChipsId: return state with { Layout = now with { FilterChips = !now.FilterChips } };
            case StatusId: return state with { Layout = now with { StatusLine = !now.StatusLine } };
            case LockId: return state with { LayoutLocked = !state.LayoutLocked };
            case ResetId: return state.LayoutLocked ? state : MediaPageLayoutChoice.Reset;
        }
        foreach ((string id, MediaTileCaption part, _) in Captions)
            if (id == rowId) return state with { Layout = now with { Caption = now.Caption ^ part } };
        foreach ((string id, _, MediaTileSize size) in Sizes)
            if (id == rowId) return state with { Layout = now with { TileSize = size } };
        foreach ((string id, _, MediaLayoutPreset preset) in Presets)
        {
            if (id != rowId) continue;
            MediaPageLayout nextLayout = MediaPageLayout.For(preset, now);
            if (state.LayoutLocked)
                nextLayout = nextLayout with { TagListSide = now.TagListSide, PanelSide = now.PanelSide, TagListWidth = now.TagListWidth, TagListHeight = now.TagListHeight, PanelWidth = now.PanelWidth };
            return state with { Layout = nextLayout };
        }
        return null;
    }

    /// <summary>The layout the row <paramref name="rowId"/> asks for, computed from <paramref name="current"/>; null for an unknown row.</summary>
    internal static MediaPageLayout? Apply(string rowId, MediaPageLayout current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return Apply(rowId, new MediaPageLayoutChoice(current))?.Layout;
    }
}
