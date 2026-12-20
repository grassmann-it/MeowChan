using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Which side of the grid the tag list stands on.</summary>
internal enum MediaTagListSide { Left, Right, Top, Bottom }

/// <summary>Which side of the grid the media panel (the large medium beside the grid) stands on.</summary>
internal enum MediaPanelSide { Left, Right }

/// <summary>The size of a tile: preview, cell width and cell height follow it (<see cref="MediaTileMetrics"/>).</summary>
internal enum MediaTileSize { Small, Medium, Large }

/// <summary>The parts of a tile's caption that can be shown or left out (the picture, its type badge, the selection check and the favourite star always stay).</summary>
[Flags]
internal enum MediaTileCaption
{
    None = 0,
    /// <summary>The file name under the picture.</summary>
    Name = 1,
    /// <summary>The number of own tags (the tag mark in the lower left corner of the picture).</summary>
    TagCount = 2,
    /// <summary>The queue mark ("in the tagging queue") in the lower left corner of the picture.</summary>
    QueueMark = 4,
    /// <summary>Where the medium comes from: the thread or post line under the name and the provider badge on the picture.</summary>
    Source = 8,
    /// <summary>The optional extra rows under the name and source: size/duplicates and the own-tag chips.</summary>
    Details = 16,
    /// <summary>The dense default: name, source and the three corner-badge choices, without the extra rows.</summary>
    Default = Name | TagCount | QueueMark | Source,
    All = Default | Details
}

/// <summary>The ready-made layouts of the media page's "Layout" menu.</summary>
internal enum MediaLayoutPreset { Standard, BooruView, GridWithSidebar }

/// <summary>
/// MP5: how the user composed the media page, as plain data (no control): the tag list (on or off, side, width), the rows above the grid
/// (filter chips, status line), the parts of a tile's caption, the tile size and the gap between tiles. The toolbar is not a block: it is the way to
/// change the layout and never goes away. The layout is kept per profile: the tag list switch in its old key
/// (<see cref="MeowChan.Config.MediaBooruMode"/>, so earlier profiles keep their choice), everything else as one short text
/// (<see cref="Format"/> / <see cref="Parse"/>, <see cref="MeowChan.Config.MediaLayout"/>) that reads whatever it can from a damaged value
/// and falls back to the standard for the rest, so a bad entry never costs the profile its other settings.
/// </summary>
internal sealed record MediaPageLayout
{
    /// <summary>The standard layout: today's media page.</summary>
    internal static MediaPageLayout Standard { get; } = new();

    /// <summary>The tag list stands beside the grid.</summary>
    internal bool TagList { get; init; }
    internal MediaTagListSide TagListSide { get; init; } = MediaTagListSide.Left;
    /// <summary>The width of the tag list in dip (<see cref="MeowChan.Config.MediaTagListWidthMinimum"/> to <see cref="MeowChan.Config.MediaTagListWidthMaximum"/>).</summary>
    internal int TagListWidth { get; init; } = MeowChan.Config.MediaTagListWidthDefault;
    internal int TagListHeight { get; init; } = MeowChan.Config.MediaTagListHeightDefault;
    internal int? TagListFixedHeight { get; init; }
    internal bool TagListAtHorizontalEdge => TagListSide is MediaTagListSide.Top or MediaTagListSide.Bottom;
    internal bool HasSideTagList => TagList && !TagListAtHorizontalEdge;
    /// <summary>The row of the active filters (chips, "+ Filter", "Reset all").</summary>
    internal bool FilterChips { get; init; } = true;
    /// <summary>The counts line under the filters.</summary>
    internal bool StatusLine { get; init; } = true;
    internal MediaTileCaption Caption { get; init; } = MediaTileCaption.Default;
    internal MediaTileSize TileSize { get; init; } = MediaTileSize.Medium;
    /// <summary>The visual gap between two media tiles in dip (<see cref="MeowChan.Config.MediaTileGapDefault"/> by default).</summary>
    internal int TileGap { get; init; } = MeowChan.Config.MediaTileGapDefault;

    /// <summary>
    /// The media panel: the selected medium large beside the grid. On by default; it still hides by itself while the page is narrower than
    /// <see cref="MeowChan.Config.MediaPanelMinimumPageWidth"/> (the choice stays, see <see cref="MediaPanelColumns"/>).
    /// </summary>
    internal bool Panel { get; init; } = true;

    // MediaLayout is shared by the profile. Only the wide-window choice belongs to the individual work view.
    internal readonly record struct WideChoices(bool Barebones, bool Simple, bool Advanced)
    {
        internal bool For(WorkView view) => view switch
        {
            WorkView.Barebones => Barebones,
            WorkView.Simple => Simple,
            _ => Advanced
        };

        internal WideChoices Set(WorkView view, bool closed) => view switch
        {
            WorkView.Barebones => this with { Barebones = closed },
            WorkView.Simple => this with { Simple = closed },
            _ => this with { Advanced = closed }
        };
    }

    internal WideChoices PanelClosedWide { get; init; }
    internal MediaPanelSide PanelSide { get; init; } = MediaPanelSide.Right;
    /// <summary>The width of the media panel in dip (<see cref="MeowChan.Config.MediaPanelWidthMinimum"/> to <see cref="MeowChan.Config.MediaPanelWidthMaximum"/>).</summary>
    internal int PanelWidth { get; init; } = MeowChan.Config.MediaPanelWidthDefault;
    internal const string AutoWidthKey = "media.layout.automaticWidth";
    internal bool ManualPanelWidth { get; init; }
    internal bool UsesAutomaticPanelWidth => !ManualPanelWidth && PanelWidth == Config.MediaPanelWidthDefault;

    internal int PanelWidthAt(double pageWidth, int percent)
    {
        if (!UsesAutomaticPanelWidth || !double.IsFinite(pageWidth) || pageWidth <= 0) return PanelWidth;
        return (int)Math.Clamp(Math.Round(pageWidth * percent / 100), 360, 680);
    }

    internal static LayoutMenuRow AutomaticWidthRow(bool active, bool enabled) =>
        new(LayoutMenuRowKind.Toggle, AutoWidthKey, Texts.T(AutoWidthKey))
        {
            Checked = active,
            DisabledReason = enabled ? null : Texts.T("media.layout.lockedReason"),
            IconKey = "panel-right"
        };


    /// <summary>The same layout with the widths brought into their ranges.</summary>
    internal MediaPageLayout Normalized() => this with
    {
        TagListWidth = Math.Clamp(TagListWidth, MeowChan.Config.MediaTagListWidthMinimum, MeowChan.Config.MediaTagListWidthMaximum),
        TagListHeight = Math.Clamp(TagListHeight, MeowChan.Config.MediaTagListHeightMinimum, MeowChan.Config.MediaTagListHeightMaximum),
        TagListFixedHeight = TagListFixedHeight is { } fixedHeight
            ? Math.Clamp(fixedHeight, MeowChan.Config.MediaTagListHeightMinimum, MeowChan.Config.MediaTagListHeightMaximum) : null,
        Caption = Caption & MediaTileCaption.All,
        TagListSide = Enum.IsDefined(TagListSide) ? TagListSide : MediaTagListSide.Left,
        TileSize = Enum.IsDefined(TileSize) ? TileSize : MediaTileSize.Medium,
        TileGap = Math.Clamp(TileGap, MeowChan.Config.MediaTileGapMinimum, MeowChan.Config.MediaTileGapMaximum),
        PanelWidth = Math.Clamp(PanelWidth, MeowChan.Config.MediaPanelWidthMinimum, MeowChan.Config.MediaPanelWidthMaximum),
        PanelSide = Enum.IsDefined(PanelSide) ? PanelSide : MediaPanelSide.Right
    };

    /// <summary>
    /// The layout a preset makes. The width of the tag list and the media panel (shown or not, its side and width) are the user's measures and stay (only "Reset" takes the defaults back).
    /// Standard is today's page; the Booru view puts the tag list on the left with compact tiles that show the tag count (and the queue
    /// mark), the chips and the status line on; the grid-with-sidebar view keeps the toolbar and tiles while showing
    /// the selected medium in the existing media sidebar.
    /// </summary>
    internal static MediaPageLayout For(MediaLayoutPreset preset, MediaPageLayout current)
    {
        MediaPageLayout own = current.Normalized();
        return preset switch
        {
            MediaLayoutPreset.BooruView => new MediaPageLayout
            {
                TagList = true, TagListSide = MediaTagListSide.Left, TagListWidth = own.TagListWidth, TagListHeight = own.TagListHeight, TagListFixedHeight = own.TagListFixedHeight, FilterChips = true, StatusLine = true,
                Caption = MediaTileCaption.TagCount | MediaTileCaption.QueueMark, TileSize = MediaTileSize.Small, TileGap = own.TileGap,
                Panel = own.Panel, PanelClosedWide = own.PanelClosedWide, PanelSide = own.PanelSide, PanelWidth = own.PanelWidth
            },
            MediaLayoutPreset.GridWithSidebar => new MediaPageLayout
            {
                TagList = false, TagListSide = own.TagListSide, TagListWidth = own.TagListWidth, TagListHeight = own.TagListHeight, TagListFixedHeight = own.TagListFixedHeight, FilterChips = false,
                StatusLine = false, Caption = MediaTileCaption.None, TileSize = MediaTileSize.Medium, TileGap = own.TileGap,
                Panel = true, PanelClosedWide = own.PanelClosedWide, PanelSide = own.PanelSide, PanelWidth = own.PanelWidth
            },
            _ => Standard with
            {
                TagListSide = own.TagListSide, TagListWidth = own.TagListWidth, TagListHeight = own.TagListHeight, TagListFixedHeight = own.TagListFixedHeight, TileGap = own.TileGap,
                Panel = own.Panel, PanelClosedWide = own.PanelClosedWide, PanelSide = own.PanelSide, PanelWidth = own.PanelWidth
            }
        };
    }

    /// <summary>"Reset": every block and measure at its default, the width of the tag list included.</summary>
    internal static MediaPageLayout Reset => Standard;

    /// <summary>The preset this layout equals (the tag list's width and side do not count), or null for a layout of the user's own.</summary>
    internal MediaLayoutPreset? MatchingPreset
    {
        get
        {
            MediaPageLayout self = Normalized();
            foreach (MediaLayoutPreset preset in Enum.GetValues<MediaLayoutPreset>())
                if (SameBlocks(self, For(preset, self))) return preset;
            return null;
        }
    }

    private static bool SameBlocks(MediaPageLayout a, MediaPageLayout b) =>
        a.TagList == b.TagList && a.FilterChips == b.FilterChips && a.StatusLine == b.StatusLine
        && a.Panel == b.Panel
        && a.Caption == b.Caption && a.TileSize == b.TileSize && (!a.TagList || a.TagListSide == b.TagListSide);

    // ---- The saved text ----

    private const string SideKey = "side", WidthKey = "width", TagHeightKey = "tagheight", ChipsKey = "chips", StatusKey = "status", CaptionKey = "caption", SizeKey = "size",
        PanelKey = "panel", PanelSideKey = "pside", PanelWidthKey = "pwidth", GapKey = "gap";
    private static readonly (MediaTileCaption Part, string Name)[] CaptionNames =
    [
        (MediaTileCaption.Name, "name"), (MediaTileCaption.TagCount, "tags"), (MediaTileCaption.QueueMark, "queue"),
        (MediaTileCaption.Source, "source"), (MediaTileCaption.Details, "details")
    ];

    /// <summary>
    /// The saved text of everything but the tag list switch (that one lives in <see cref="MeowChan.Config.MediaBooruMode"/>):
    /// <c>side=left;width=256;chips=1;status=1;caption=name,tags,queue,source;size=m</c>. A caption without parts is <c>caption=none</c>.
    /// The media panel's three parts follow only where they differ from their defaults (<c>panel=0;pside=left;pwidth=420</c>), so a profile that never
    /// touched the panel keeps exactly the text it had. The tile gap follows the same rule (<c>gap=12</c>); the dense default omits it.
    /// </summary>
    internal string Format()
    {
        MediaPageLayout self = Normalized();
        string caption = self.Caption == MediaTileCaption.None ? "none" : string.Join(',', CaptionNames.Where(part => self.Caption.HasFlag(part.Part)).Select(part => part.Name));
        List<string> parts = new()
        {
            SideKey + "=" + self.TagListSide.ToString().ToLowerInvariant(),
            WidthKey + "=" + self.TagListWidth.ToString(CultureInfo.InvariantCulture),
            ChipsKey + "=" + Bit(self.FilterChips),
            StatusKey + "=" + Bit(self.StatusLine),
            CaptionKey + "=" + caption,
            SizeKey + "=" + self.TileSize switch { MediaTileSize.Small => "s", MediaTileSize.Large => "l", _ => "m" }
        };
        if (self.TagListHeight != MeowChan.Config.MediaTagListHeightDefault)
            parts.Add("tagmax=" + self.TagListHeight.ToString(CultureInfo.InvariantCulture));
        if (self.TagListFixedHeight is { } fixedHeight)
            parts.Add(TagHeightKey + "=" + fixedHeight.ToString(CultureInfo.InvariantCulture));
        if (!self.Panel) parts.Add(PanelKey + "=0");
        if (self.PanelClosedWide.Barebones) parts.Add("closedwide.barebones=1");
        if (self.PanelClosedWide.Simple) parts.Add("closedwide.simple=1");
        if (self.PanelClosedWide.Advanced) parts.Add("closedwide.advanced=1");
        if (self.PanelSide != MediaPanelSide.Right) parts.Add(PanelSideKey + "=left");
        if (self.PanelWidth != Config.MediaPanelWidthDefault)
            parts.Add(PanelWidthKey + "=" + self.PanelWidth.ToString(CultureInfo.InvariantCulture));
        if (self.ManualPanelWidth && self.PanelWidth == Config.MediaPanelWidthDefault) parts.Add("pmanual=1");
        if (self.TileGap != MeowChan.Config.MediaTileGapDefault) parts.Add(GapKey + "=" + self.TileGap.ToString(CultureInfo.InvariantCulture));
        return string.Join(';', parts);
    }

    private static string Bit(bool value) => value ? "1" : "0";

    /// <summary>
    /// Reads a saved text. Never throws: a missing, empty or damaged text, an unknown key or a value out of range gives the standard for that
    /// part (a width outside its range is brought into it), every other part is read as it stands. <paramref name="tagList"/> is the saved
    /// tag list switch (its own key).
    /// </summary>
    internal static MediaPageLayout Parse(string? text, bool tagList)
    {
        MediaPageLayout layout = Standard with { TagList = tagList };
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaximumTextLength) return layout;
        foreach (string pair in text.Split(';'))
        {
            int equals = pair.IndexOf('=');
            if (equals <= 0) continue;
            string key = pair[..equals].Trim().ToLowerInvariant(), value = pair[(equals + 1)..].Trim().ToLowerInvariant();
            switch (key)
            {
                case SideKey:
                    layout = layout with
                    {
                        TagListSide = value switch
                        {
                            "right" => MediaTagListSide.Right,
                            "top" => MediaTagListSide.Top,
                            "bottom" => MediaTagListSide.Bottom,
                            _ => MediaTagListSide.Left
                        }
                    };
                    break;
                case WidthKey when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int width):
                    layout = layout with { TagListWidth = Math.Clamp(width, MeowChan.Config.MediaTagListWidthMinimum, MeowChan.Config.MediaTagListWidthMaximum) };
                    break;
                case TagHeightKey when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int fixedHeight):
                    layout = layout with { TagListFixedHeight = Math.Clamp(fixedHeight, MeowChan.Config.MediaTagListHeightMinimum, MeowChan.Config.MediaTagListHeightMaximum) };
                    break;
                case "tagmax" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int height):
                    layout = layout with { TagListHeight = Math.Clamp(height, MeowChan.Config.MediaTagListHeightMinimum, MeowChan.Config.MediaTagListHeightMaximum) };
                    break;
                case ChipsKey when TryBit(value, out bool chips): layout = layout with { FilterChips = chips }; break;
                case StatusKey when TryBit(value, out bool status): layout = layout with { StatusLine = status }; break;
                case CaptionKey when TryCaption(value, out MediaTileCaption caption): layout = layout with { Caption = caption }; break;
                case SizeKey when value is "s" or "m" or "l":
                    layout = layout with { TileSize = value == "s" ? MediaTileSize.Small : value == "l" ? MediaTileSize.Large : MediaTileSize.Medium };
                    break;
                case "closedwide.barebones" or "closedwide.simple" or "closedwide.advanced" when TryBit(value, out bool closed):
                    layout = layout with { PanelClosedWide = layout.PanelClosedWide.Set(WorkViewSetting.Parse(key["closedwide.".Length..]), closed) };
                    break;
                case PanelKey when TryBit(value, out bool panel): layout = layout with { Panel = panel }; break;
                case PanelSideKey: layout = layout with { PanelSide = value == "left" ? MediaPanelSide.Left : MediaPanelSide.Right }; break;
                case PanelWidthKey when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int panelWidth):
                    layout = layout with { PanelWidth = Math.Clamp(panelWidth, MeowChan.Config.MediaPanelWidthMinimum, MeowChan.Config.MediaPanelWidthMaximum) };
                    break;
                case "pmanual" when TryBit(value, out bool manualPanel): layout = layout with { ManualPanelWidth = manualPanel }; break;
                case GapKey when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int gap):
                    layout = layout with { TileGap = Math.Clamp(gap, MeowChan.Config.MediaTileGapMinimum, MeowChan.Config.MediaTileGapMaximum) };
                    break;
            }
        }
        return layout;
    }

    /// <summary>A saved text longer than this is not read (a layout text is under 100 characters): a documented ceiling of the format, not a setting.</summary>
    internal const int MaximumTextLength = 512;

    /// <summary>The canonical saved text for any text: parsed and written again.</summary>
    internal static string Canonical(string? text) => Parse(text, tagList: false).Format();

    private static bool TryBit(string value, out bool bit)
    {
        bit = value is "1" or "true" or "on";
        return bit || value is "0" or "false" or "off";
    }

    private static bool TryCaption(string value, out MediaTileCaption caption)
    {
        caption = MediaTileCaption.None;
        if (value == "none") return true;
        foreach (string name in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            (MediaTileCaption part, string known) = CaptionNames.FirstOrDefault(entry => entry.Name == name);
            if (known == null) { caption = MediaTileCaption.None; return false; } // one unknown part: the whole value is damaged
            caption |= part;
        }
        return value.Length > 0;
    }
}

/// <summary>
/// What a tile looks like at a size and with a caption: the measures in dip of its cell and its preview and which caption parts it shows.
/// Media and Tagging share the picture dimensions. Each surface budgets space for its own caption rows.
/// </summary>
internal readonly record struct MediaTileAppearance(double CellWidth, double CellHeight, double PreviewHeight, MediaTileCaption Caption,
    double Gap = MeowChan.Config.MediaTileGapDefault)
{
    /// <summary>The longest side of the picture: the cell minus half of the configured gap on each side.</summary>
    internal double PictureWidth => CellWidth - Gap;
    internal double CaptionHeight => CellHeight - PreviewHeight - Gap;
    internal bool Shows(MediaTileCaption part) => (Caption & part) == part;
}

/// <summary>The measures of the tile sizes (pure).</summary>
internal static class MediaTileMetrics
{
    internal const double SmallCellWidth = 168, MediumCellWidth = 200, LargeCellWidth = 256;
    internal const double SmallPreviewHeight = (SmallCellWidth - 8) * 2d / 3,
        MediumPreviewHeight = (MediumCellWidth - 8) * 2d / 3, LargePreviewHeight = (LargeCellWidth - 8) * 2d / 3;
    internal static double ImageHeight(double width) => Math.Max(0, width) * 2 / 3;
    /// <summary>What the rows under the picture take besides the name, source and optional detail lines: margins, the size line, the tag row and the row gaps.</summary>
    internal const double BaseBelowPreview = NameLine + SourceLine + DetailsLine + MeowChan.Config.MediaTileGapDefault;
    /// <summary>Code mirror of the workspace-selection-bar's reserved 3 dip start edge (WorkspaceStyles.axaml). The tile's inset on the start side
    /// gives it back, so the tile content keeps the designed 8 dip on every side of the selection card.</summary>
    internal const double SelectionBar = DesignTokenBounds.SelectionBarWidthDip;
    /// <summary>The height of the name line and of the source line with the 2 dip row gap in front of it (what a tile without them gives back).</summary>
    internal const double NameLine = 20, SourceLine = 18;
    /// <summary>The size/duplicates row and the own-tag row, including their row gaps.</summary>
    internal const double DetailsLine = 40;

    /// <summary>The medium media tile with the dense default caption; the extra rows are opt-in.</summary>
    internal static MediaTileAppearance Standard { get; } = For(MediaTileSize.Medium, MediaTileCaption.Default);
    internal static MediaTileAppearance StandardTagging { get; } = ForTagging(MediaTileSize.Medium);
    internal static double DefaultTaggingCaptionLineHeight => DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark).Typography.Small.LineHeightDip;

    internal static MediaTileAppearance For(MediaTileSize size, MediaTileCaption caption, int? gap = null)
    {
        (double width, _) = DimensionsFor(size);
        double tileGap = Math.Clamp(gap ?? MeowChan.Config.MediaTileGapDefault, MeowChan.Config.MediaTileGapMinimum, MeowChan.Config.MediaTileGapMaximum);
        MediaTileCaption shown = caption & MediaTileCaption.All;
        double preview = ImageHeight(width - tileGap);
        double height = preview + BaseBelowPreview - MeowChan.Config.MediaTileGapDefault + tileGap
            - (shown.HasFlag(MediaTileCaption.Name) ? 0 : NameLine)
            - (shown.HasFlag(MediaTileCaption.Source) ? 0 : SourceLine)
            - (shown.HasFlag(MediaTileCaption.Details) ? 0 : DetailsLine);
        return new MediaTileAppearance(width, height, preview, shown, tileGap);
    }

    internal static MediaTileAppearance ForTagging(MediaTileSize size, double? captionLineHeight = null)
    {
        (double width, double preview) = DimensionsFor(size);
        double height = preview + WorkspaceMetrics.Space8
            + 2 * (WorkspaceMetrics.Space4 + (captionLineHeight ?? DefaultTaggingCaptionLineHeight));
        return new MediaTileAppearance(width, height, preview, MediaTileCaption.All);
    }

    private static (double Width, double Preview) DimensionsFor(MediaTileSize size) => size switch
    {
        MediaTileSize.Small => (SmallCellWidth, SmallPreviewHeight),
        MediaTileSize.Large => (LargeCellWidth, LargePreviewHeight),
        _ => (MediumCellWidth, MediumPreviewHeight)
    };
}

/// <summary>What the page knows besides the layout that decides which blocks show: the focus mode and whether the status line has something to say that must not be lost.</summary>
internal readonly record struct MediaPageLayoutState(bool FocusMode, bool StatusNeedsAttention);

/// <summary>
/// MP5: the layout turned into what the page shows now (pure, no control): state in, visible blocks out. The focus mode keeps working as
/// before (it takes the page actions, toolbar, chips and status line away and brings them back as chosen); the tag list
/// and the tiles stay as chosen in it. A status line the user left out still shows while it carries a problem (the archive could not be
/// read, threads are missing, the saved index is over its limit) or while there is nothing to count yet, because those sentences are not
/// information the user can do without. Applying a plan only changes visibility, side, width and the tile appearance; it never presents the grid again.
/// </summary>
internal sealed record MediaPageLayoutPlan(bool Toolbar, bool FilterChips, bool StatusLine, bool TagList,
    MediaTagListSide TagListSide, double TagListWidth, bool Panel, MediaPanelSide PanelSide, double PanelWidth, MediaTileAppearance Tiles)
{
    internal static MediaPageLayoutPlan Of(MediaPageLayout layout, MediaPageLayoutState state)
    {
        ArgumentNullException.ThrowIfNull(layout);
        MediaPageLayout self = layout.Normalized();
        bool header = !state.FocusMode;
        return new MediaPageLayoutPlan(
            Toolbar: header,
            FilterChips: header && self.FilterChips,
            StatusLine: header && (self.StatusLine || state.StatusNeedsAttention),
            TagList: self.TagList,
            TagListSide: self.TagListSide,
            TagListWidth: self.TagListWidth,
            Panel: self.Panel,
            PanelSide: self.PanelSide,
            PanelWidth: self.PanelWidth,
            Tiles: MediaTileMetrics.For(self.TileSize, self.Caption, self.TileGap));
    }

    /// <summary>The grid keeps at least this much room beside the tag list (about one tile), however wide the list is saved: a layout measure.</summary>
    internal const double MinimumGridWidth = 200;
    /// <summary>Both toolbar margins plus the tag list's outer margin and splitter.</summary>
    internal const double BodyChrome = 2 * MediaToolbarLayout.HorizontalMargin + MediaPage.SidebarMargin + MediaPage.HandleWidth;

    /// <summary>
    /// The widest the tag list may be in a body row of this width: its range's maximum, less where the grid would fall under
    /// <see cref="MinimumGridWidth"/>; never below the range's minimum. An unknown width (not measured yet) leaves the range as it is.
    /// </summary>
    internal static double EffectiveTagListMaximum(double bodyWidth)
    {
        double maximum = MeowChan.Config.MediaTagListWidthMaximum;
        if (double.IsFinite(bodyWidth) && bodyWidth > 0) maximum = Math.Min(maximum, bodyWidth - MinimumGridWidth - BodyChrome);
        return Math.Max(MeowChan.Config.MediaTagListWidthMinimum, maximum);
    }

    /// <summary>The width the tag list gets in a body row of this width: the saved width within what <see cref="EffectiveTagListMaximum"/> allows.</summary>
    internal static double EffectiveTagListWidth(double savedWidth, double bodyWidth) =>
        Math.Clamp(savedWidth, MeowChan.Config.MediaTagListWidthMinimum, EffectiveTagListMaximum(bodyWidth));
}

/// <summary>
/// The widths of the body row with the media panel (pure, no control): what the tag list and the panel get beside the grid in a body row of
/// this width, and whether the panel shows at all. The panel is chosen in the layout (default on) and hides by itself while the body row is
/// narrower than the minimum page width setting, or when even its smallest width would leave too little room for the center;
/// the choice stays, the panel returns when the page is wide again. The tag list and the panel can both be shown: the panel keeps its smallest width
/// first, then the tag list takes what it needs, and the center keeps room for the grid and the visible toolbar. An unknown width (not laid out yet)
/// counts as wide enough, so opening the page does not lay it out twice.
/// </summary>
internal readonly record struct MediaPanelColumns(bool PanelShown, bool CollapsedByWidth, double TagListWidth, double PanelWidth)
{
    /// <summary>The panel's outer margin and splitter. The actual margin can be smaller when both sidebars share a side.</summary>
    internal const double PanelChrome = MediaPage.SidebarMargin + MediaPage.HandleWidth;
    internal const double MinimumCombinedContentWidth = MediaToolbarLayout.NarrowestRowWidth;

    private static double MinimumContentWidth(bool toolbarShown, bool stackedToolbar = false) => !toolbarShown
        ? MediaPageLayoutPlan.MinimumGridWidth
        : stackedToolbar ? MediaToolbarLayout.NarrowestWindowRowWidth : MinimumCombinedContentWidth;

    private static double PanelFixedWidth(double tagListWidth, bool toolbarShown, bool stackedToolbar = false) => MinimumContentWidth(toolbarShown, stackedToolbar) + PanelChrome
        + (tagListWidth > 0 ? MediaPageLayoutPlan.BodyChrome + tagListWidth : 2 * MediaToolbarLayout.HorizontalMargin);

    internal static bool FitsSavedWidths(MediaPageLayout layout, double bodyWidth, bool toolbarShown, bool stackedToolbar) =>
        bodyWidth >= PanelFixedWidth(layout.TagListWidth, toolbarShown, stackedToolbar) + layout.PanelWidth;

    internal static MediaPanelColumns Of(MediaPageLayout layout, double bodyWidth, int minimumPageWidth, bool toolbarShown = true)
    {
        ArgumentNullException.ThrowIfNull(layout);
        MediaPageLayout self = layout.Normalized();
        bool known = double.IsFinite(bodyWidth) && bodyWidth > 0;
        int minimum = Math.Clamp(minimumPageWidth, MeowChan.Config.MediaPanelMinimumPageWidthMinimum, MeowChan.Config.MediaPanelMinimumPageWidthMaximum);
        bool collapsed = self.Panel && known && bodyWidth < minimum;
        bool wanted = self.Panel && !collapsed;
        // The panel folds first, then the tag list narrows to its minimum before yielding (see TagListShown).
        double TagListFor(bool reservePanel) => !self.HasSideTagList ? 0 : !known ? self.TagListWidth : Math.Clamp(self.TagListWidth, MeowChan.Config.MediaTagListWidthMinimum,
            Math.Max(MeowChan.Config.MediaTagListWidthMinimum, Math.Min(MeowChan.Config.MediaTagListWidthMaximum,
                bodyWidth - MinimumContentWidth(toolbarShown) - MediaPageLayoutPlan.BodyChrome
                - (reservePanel ? MeowChan.Config.MediaPanelWidthMinimum + PanelChrome : 0))));
        double tagList = TagListFor(wanted);
        double panel = self.PanelWidth;
        if (known && wanted)
        {
            double room = bodyWidth - PanelFixedWidth(tagList, toolbarShown);
            if (room < MeowChan.Config.MediaPanelWidthMinimum) { wanted = false; collapsed = true; tagList = TagListFor(false); }
            else panel = Math.Clamp(self.PanelWidth, MeowChan.Config.MediaPanelWidthMinimum, Math.Min(MeowChan.Config.MediaPanelWidthMaximum, room));
        }
        return new MediaPanelColumns(wanted, collapsed, tagList, wanted ? panel : 0);
    }

    internal static bool TagListShown(MediaPageLayout layout, double bodyWidth, MediaPanelColumns columns, bool toolbarShown = true)
    {
        MediaPageLayout self = layout.Normalized();
        if (!self.TagList) return false;
        if (self.TagListAtHorizontalEdge) return true;
        if (!double.IsFinite(bodyWidth) || bodyWidth <= 0) return true;
        double occupied = MediaPageLayoutPlan.BodyChrome + MeowChan.Config.MediaTagListWidthMinimum
            + (columns.PanelShown ? PanelChrome + columns.PanelWidth : 0);
        return bodyWidth + 0.5 >= MinimumContentWidth(toolbarShown) + occupied;
    }

    internal static double HardMinimumBodyWidth(MediaPageLayout layout, bool toolbarShown = true, bool stackedToolbar = false)
    {
        MediaPageLayout self = layout.Normalized();
        return Math.Ceiling(PanelFixedWidth(self.HasSideTagList ? MeowChan.Config.MediaTagListWidthMinimum : 0, toolbarShown, stackedToolbar) + MeowChan.Config.MediaPanelWidthMinimum);
    }

    internal static MediaPanelColumns ForSide(MediaPageLayout layout, double bodyWidth, bool sidePanelShown, bool toolbarShown = true, bool stackedToolbar = false)
    {
        ArgumentNullException.ThrowIfNull(layout);
        MediaPageLayout self = layout.Normalized();
        bool known = double.IsFinite(bodyWidth) && bodyWidth > 0;
        double TagListFor(bool reservePanel) => !self.HasSideTagList ? 0 : !known ? self.TagListWidth : Math.Clamp(self.TagListWidth, MeowChan.Config.MediaTagListWidthMinimum,
            Math.Max(MeowChan.Config.MediaTagListWidthMinimum, Math.Min(MeowChan.Config.MediaTagListWidthMaximum,
                bodyWidth - MinimumContentWidth(toolbarShown, stackedToolbar) - MediaPageLayoutPlan.BodyChrome
                - (reservePanel ? MeowChan.Config.MediaPanelWidthMinimum + PanelChrome : 0))));
        double tagList = TagListFor(sidePanelShown);
        if (!sidePanelShown)
            return new MediaPanelColumns(false, false, tagList, 0);
        // A saved wide sidebar can otherwise leave only the scope prefix of the search box.
        // Reserve the single toolbar row before growing the panel beyond its minimum.
        double panel = !known ? self.PanelWidth : Math.Clamp(self.PanelWidth, MeowChan.Config.MediaPanelWidthMinimum,
            Math.Min(MeowChan.Config.MediaPanelWidthMaximum, Math.Max(MeowChan.Config.MediaPanelWidthMinimum, bodyWidth - PanelFixedWidth(tagList, toolbarShown))));
        return new MediaPanelColumns(true, false, tagList, panel);
    }

    /// <summary>
    /// The body width from which the panel fits at all: the page-width setting, or more where the smallest panel, the smallest tag list (when shown) and the
    /// grid's minimum need more. The Layout menu names it when the choice stays hidden, so the sentence is true both for a narrow page and for no room beside the tag list.
    /// </summary>
    internal static double MinimumBodyWidth(MediaPageLayout layout, int minimumPageWidth, bool toolbarShown = true, bool stackedToolbar = false)
    {
        MediaPageLayout self = layout.Normalized();
        int setting = Math.Clamp(minimumPageWidth, MeowChan.Config.MediaPanelMinimumPageWidthMinimum, MeowChan.Config.MediaPanelMinimumPageWidthMaximum);
        double needed = PanelFixedWidth(self.HasSideTagList ? MeowChan.Config.MediaTagListWidthMinimum : 0, toolbarShown, stackedToolbar) + MeowChan.Config.MediaPanelWidthMinimum;
        return Math.Ceiling(Math.Max(setting, needed));
    }

    /// <summary>
    /// The widest the tag list may be in a body row of this width (the list's drag handle's limit): the list's own limit, less what keeps the center at
    /// its minimum width beside it and, while the panel is shown at <paramref name="panelWidth"/>, what the panel takes; never below
    /// the list's minimum. An unknown width leaves <see cref="MediaPageLayoutPlan.EffectiveTagListMaximum"/>.
    /// </summary>
    internal static double MaximumTagListWidth(double bodyWidth, bool panelShown, double panelWidth, bool toolbarShown = true)
    {
        double maximum = MediaPageLayoutPlan.EffectiveTagListMaximum(bodyWidth);
        if (!double.IsFinite(bodyWidth) || bodyWidth <= 0) return maximum;
        double panel = panelShown ? PanelChrome + panelWidth : 0;
        return Math.Max(MeowChan.Config.MediaTagListWidthMinimum, Math.Min(maximum, bodyWidth - MinimumContentWidth(toolbarShown) - MediaPageLayoutPlan.BodyChrome - panel));
    }

    /// <summary>The widest the panel may be in a body row of this width with this layout (the drag handle's limit); its range's maximum when the width is unknown.</summary>
    internal static double MaximumPanelWidth(double bodyWidth, double tagListWidth, bool toolbarShown = true, bool stackedToolbar = false)
    {
        double maximum = MeowChan.Config.MediaPanelWidthMaximum;
        if (!double.IsFinite(bodyWidth) || bodyWidth <= 0) return maximum;
        double room = bodyWidth - PanelFixedWidth(tagListWidth, toolbarShown, stackedToolbar);
        return Math.Max(MeowChan.Config.MediaPanelWidthMinimum, Math.Min(maximum, room));
    }
}
