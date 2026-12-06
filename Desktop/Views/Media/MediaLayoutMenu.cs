using System;
using System.Collections.Generic;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// MP5 on GL3's shared layout menu (C15): the media page's half of the "Layout" menu, pure and without a control, like <c>GalleryLayoutMenu</c>.
/// <see cref="Rows"/> describes the menu for a layout as a <see cref="LayoutMenuModel"/>; <see cref="Apply"/> says which layout a row asks for.
/// The "Layout" button's flyout (<see cref="LayoutMenuPanel"/>), its submenu under More (Barebones, narrow pages) and the right-click on empty
/// grid space (<see cref="LayoutMenuBuilder.ToContextMenu"/>) are all made from the rows, so they cannot disagree, and a test can read what the
/// menu offers and what each row would change without a window. Every row computes the whole next layout from the current one; the page applies
/// it (visibility and sizes only) and saves it.
/// Sections: the tag list (switch and side; the width is the drag handle on its edge), the media panel (switch and side, likewise), the rows above the grid, the parts of a tile's caption,
/// the tile size, the ready-made layouts (the one that matches is checked) and "Reset layout".
/// </summary>
internal static class MediaLayoutMenu
{
    internal const string IdPrefix = "media.layout.";
    internal const string TagListId = IdPrefix + "tagList", SideLeftId = IdPrefix + "side.left", SideRightId = IdPrefix + "side.right",
        PanelId = IdPrefix + "panel", PanelSideLeftId = IdPrefix + "panelSide.left", PanelSideRightId = IdPrefix + "panelSide.right",
        ChipsId = IdPrefix + "chips", StatusId = IdPrefix + "status", SubtitleId = IdPrefix + "subtitle",
        CaptionNameId = IdPrefix + "caption.name", CaptionTagsId = IdPrefix + "caption.tags", CaptionQueueId = IdPrefix + "caption.queue",
        CaptionSourceId = IdPrefix + "caption.source", CaptionDetailsId = IdPrefix + "caption.details",
        SizeSmallId = IdPrefix + "size.small", SizeMediumId = IdPrefix + "size.medium",
        SizeLargeId = IdPrefix + "size.large", PresetStandardId = IdPrefix + "preset.standard", PresetBooruId = IdPrefix + "preset.booru",
        PresetGridSidebarId = IdPrefix + "preset.gridSidebar", ResetId = IdPrefix + "reset";

    /// <summary>The exclusive groups of the tag list's side, the media panel's side, the size and the presets.</summary>
    internal const string SideGroup = "side", PanelSideGroup = "panelSide", SizeGroup = "size", PresetGroup = "preset";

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
    /// The menu for the layout as it is now. Its title is the menu's name; the groups (sidebars, rows above the grid, cards, grid, ready-made layouts) carry headings. <paramref name="panelHint"/> is what
    /// the media panel's row says while the panel is chosen but hidden by the page width (the tooltip of the row).
    /// </summary>
    internal static LayoutMenuModel Rows(MediaPageLayout current, string? panelHint = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        MediaPageLayout now = current.Normalized();
        List<LayoutMenuRow> rows = [];
        void Toggle(string id, string label, bool on, string icon) =>
            rows.Add(new(LayoutMenuRowKind.Toggle, id, label) { Checked = on, IconKey = icon });
        void Choice(string group, string id, string label, bool on) => rows.Add(new(LayoutMenuRowKind.Choice, id, label) { Checked = on, Group = group });
        void Separator() => rows.Add(new(LayoutMenuRowKind.Separator, IdPrefix + "separator." + rows.Count, string.Empty));
        // A section names itself (like the gallery's menu): a heading line at the top of each group of rows.
        void Heading(string key) => rows.Add(new(LayoutMenuRowKind.Note, IdPrefix + "heading." + rows.Count, Texts.T(key)));
        // The placement of a side bar means nothing while its bar is off: the radios say so instead of silently doing nothing.
        void Side(string group, string id, string label, bool on, bool barShown, string reasonKey) =>
            rows.Add(new(LayoutMenuRowKind.Choice, id, label) { Checked = on, Group = group, DisabledReason = barShown ? null : Texts.T(reasonKey) });

        Heading("media.layout.group.sidebars");
        Toggle(TagListId, Texts.T("media.tagList"), now.TagList, "tag");
        Side(SideGroup, SideLeftId, Texts.T("media.layout.side.left"), now.TagListSide == MediaTagListSide.Left, now.TagList, "media.layout.side.needsTagList");
        Side(SideGroup, SideRightId, Texts.T("media.layout.side.right"), now.TagListSide == MediaTagListSide.Right, now.TagList, "media.layout.side.needsTagList");
        Separator();
        rows.Add(new(LayoutMenuRowKind.Toggle, PanelId, Texts.T("media.layout.panel"))
        {
            Checked = now.Panel, Hint = now.Panel ? panelHint : null, CommandId = MediaPanelKeys.ToggleCommandId,
            IconKey = now.PanelSide == MediaPanelSide.Left ? "panel-left" : "panel-right"
        });
        Side(PanelSideGroup, PanelSideLeftId, Texts.T("media.layout.panelSide.left"), now.PanelSide == MediaPanelSide.Left, now.Panel, "media.layout.panelSide.needsPanel");
        Side(PanelSideGroup, PanelSideRightId, Texts.T("media.layout.panelSide.right"), now.PanelSide == MediaPanelSide.Right, now.Panel, "media.layout.panelSide.needsPanel");
        Separator();
        Heading("media.layout.group.meta");
        Toggle(ChipsId, Texts.T(ChipsId), now.FilterChips, "filter");
        Toggle(StatusId, Texts.T(StatusId), now.StatusLine, "info");
        Toggle(SubtitleId, Texts.T(SubtitleId), now.Subtitle, "file-text");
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
        rows.Add(new(LayoutMenuRowKind.Action, ResetId, Texts.T(ResetId)) { Hint = Texts.T("media.layout.resetHelp"), IconKey = "rotate-ccw" });
        return new LayoutMenuModel(MenuName, rows);
    }

    /// <summary>The layout the row <paramref name="rowId"/> asks for, computed from <paramref name="current"/>; null for an unknown row.</summary>
    internal static MediaPageLayout? Apply(string rowId, MediaPageLayout current)
    {
        ArgumentNullException.ThrowIfNull(current);
        MediaPageLayout now = current.Normalized();
        switch (rowId)
        {
            case TagListId: return now with { TagList = !now.TagList };
            case SideLeftId: return now with { TagListSide = MediaTagListSide.Left };
            case SideRightId: return now with { TagListSide = MediaTagListSide.Right };
            case PanelId: return now with { Panel = !now.Panel };
            case PanelSideLeftId: return now with { PanelSide = MediaPanelSide.Left };
            case PanelSideRightId: return now with { PanelSide = MediaPanelSide.Right };
            case ChipsId: return now with { FilterChips = !now.FilterChips };
            case StatusId: return now with { StatusLine = !now.StatusLine };
            case SubtitleId: return now with { Subtitle = !now.Subtitle };
            case ResetId: return MediaPageLayout.Reset;
        }
        foreach ((string id, MediaTileCaption part, _) in Captions)
            if (id == rowId) return now with { Caption = now.Caption ^ part };
        foreach ((string id, _, MediaTileSize size) in Sizes)
            if (id == rowId) return now with { TileSize = size };
        foreach ((string id, _, MediaLayoutPreset preset) in Presets)
            if (id == rowId) return MediaPageLayout.For(preset, now);
        return null;
    }
}
