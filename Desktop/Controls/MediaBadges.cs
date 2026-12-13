using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

// Unified media badges (MB1a): the small flags every thumbnail carries in the same place and look on every surface. Three layers, so the
// rules are tested without a display:
//   MediaBadgeModel   state of a medium            -> the badges that apply (corner, priority, icon, label)
//   MediaBadgeLayout  badges + size of the picture -> where each one sits (unit, collapse to dots, per-corner limit, overlap guard)
//   MediaBadgeView    one render-only control per thumbnail that draws such a plan (no child controls, nothing allocated per frame)
// Corners carry a meaning: top left the verdict (favourite, rating), top right the state (file missing, queue / tagging state, booru source),
// bottom left the kind (video duration, GIF), bottom right the tags. The centre belongs to the play mark alone.

/// <summary>What kind of file a medium is, as far as the badges care.</summary>
internal enum MediaBadgeKind { Image, Video, Gif }

/// <summary>The tagging page's own state of a medium (TG1): not part of a surface's badges unless that surface is the tagging page.</summary>
internal enum MediaTaggingState { None, Done, Skipped }

/// <summary>The badges, in the order that breaks a tie of priority.</summary>
internal enum MediaBadgeId { Missing, Favorite, PlayMark, Video, Gif, Queued, Tagging, TagCount, Untagged, Rating, Booru, Label, Preview, Rejected, Finding }

internal enum MediaBadgeCorner { TopLeft, TopRight, BottomLeft, BottomRight, Center }

/// <summary>Normal: the play mark is 45 percent of the shorter side; dense (a filmstrip tile): 32 percent.</summary>
internal enum MediaBadgeDensity { Normal, Dense }

/// <summary>
/// Who draws the play mark of a video. <b>Drawn</b>: the badge view (and the duration chip then has no play glyph). <b>External</b>: the surface
/// keeps its own mark (a play button that is also a control); the chip is the same as with a drawn one. <b>None</b>: no mark at all, so the
/// bottom left chip carries the play glyph.
/// </summary>
internal enum MediaPlayMarkMode { Drawn, External, None }

/// <summary>
/// What the corner badges are measured and placed against. <b>Picture</b>: the shown picture (the badges hug a letterboxed picture, so a portrait
/// and a landscape tile carry them at different heights). <b>Slot</b>: the tile's own slot, independent of the letterbox: every tile of a row
/// carries the same badge at the same place, and a badge may lie outside the picture over the dark slot. The centred play mark stays on the picture.
/// </summary>
internal enum MediaBadgeAnchor { Picture, Slot }

/// <summary>How much a picture of this size can carry: nothing, one dot per corner, or the full badges.</summary>
internal enum MediaBadgeMode { Hidden, Dots, Full }

/// <summary>Everything a thumbnail's badges depend on. The default state has no badge at all.</summary>
/// <param name="Favorite">The medium is a favourite.</param>
/// <param name="Rating">The own rating (1 to 5); null or below 1: not rated.</param>
/// <param name="Kind">Image, video or animated image (GIF).</param>
/// <param name="Duration">The length of a video when it is known.</param>
/// <param name="TagCount">The number of own tags; null: not known, 0: untagged.</param>
/// <param name="Queued">The tagging queue holds the medium (not set on the tagging page itself, where that is implicit).</param>
/// <param name="Tagging">Done or skipped on the tagging page.</param>
/// <param name="Missing">The file is not (or no longer) there.</param>
/// <param name="Booru">The medium comes from a booru.</param>
/// <param name="Label">The colour label (red, yellow, green, blue) or null; drawn as a coloured mark and always named in the sentence.</param>
/// <param name="PreviewOnly">True when the saved file is only a preview thumbnail (original missing in archive).</param>
/// <param name="Rejected">True when the saved original is persistently marked for deletion for later review (Q3).</param>
/// <param name="Finding">The disposition of a watcher finding shown on its inspector tile.</param>
internal readonly record struct MediaBadgeState(
    bool Favorite = false, int? Rating = null, MediaBadgeKind Kind = MediaBadgeKind.Image, TimeSpan? Duration = null,
    int? TagCount = null, bool Queued = false, MediaTaggingState Tagging = MediaTaggingState.None, bool Missing = false, bool Booru = false, string? Label = null,
    bool PreviewOnly = false, bool Rejected = false, MediaBadge? Finding = null);

/// <summary>What a surface shows of the badge set: two badges are opt-in per surface, the play mark and the density depend on the surface's picture.</summary>
/// <param name="ShowUntagged">The "no tags yet" mark (media page and tagging grid only, F7).</param>
/// <param name="ShowBooru">The booru source mark (media page and tagging grid only, F6).</param>
/// <param name="PlayMark">Who draws the play mark.</param>
/// <param name="Density">The size of the play mark.</param>
/// <param name="Anchor">What the corner badges, the unit and the limits follow: the shown picture (default) or the tile's slot.</param>
/// <param name="AlignPictureLeft">Whether the picture starts at the left of the slot.</param>
/// <param name="Tile">Use tile metrics and express picture-relative corners in the full overlay's coordinates.</param>
internal readonly record struct MediaBadgeOptions(
    bool ShowUntagged = false, bool ShowBooru = false, MediaPlayMarkMode PlayMark = MediaPlayMarkMode.Drawn, MediaBadgeDensity Density = MediaBadgeDensity.Normal,
    MediaBadgeAnchor Anchor = MediaBadgeAnchor.Picture, bool AlignPictureLeft = false, bool Tile = false)
{
    internal bool IsTile => Tile || Anchor == MediaBadgeAnchor.Slot || Density == MediaBadgeDensity.Dense;

    /// <summary>No opt-in badge, a drawn mark: the base of every surface.</summary>
    internal static MediaBadgeOptions Default => new();
    /// <summary>The media page's tiles: with the untagged and booru marks on the fitted picture.</summary>
    internal static MediaBadgeOptions MediaPage => new(ShowUntagged: true, ShowBooru: true, Tile: true);
    /// <summary>The tagging page's grid tiles: with the untagged and booru marks on the fitted picture.</summary>
    internal static MediaBadgeOptions TaggingGrid => new(ShowUntagged: true, ShowBooru: true, Tile: true);
    /// <summary>The archive's attachment tiles and the thread list's thumbnails.</summary>
    internal static MediaBadgeOptions Archive => new();
    /// <summary>The archive's saved-media grid tiles only: the archive badges with the corners on the tile's slot, so a row of tiles carries them at one height (rows and reader posts keep <see cref="Archive"/>).</summary>
    internal static MediaBadgeOptions ArchiveTile => new(Tile: true);
    /// <summary>The gallery filmstrip: small tiles, the dense play mark.</summary>
    internal static MediaBadgeOptions Filmstrip => new(Density: MediaBadgeDensity.Dense);
    /// <summary>The gallery filmstrip with the "no tags yet" mark switched on or off (the filmstrip flags, decision 123): the mark shows only where the person asked for it.</summary>
    internal static MediaBadgeOptions FilmstripWith(bool showUntagged) => new(ShowUntagged: showUntagged, Density: MediaBadgeDensity.Dense);
    /// <summary>The reader's media sidebar: the sidebar keeps its own play button.</summary>
    internal static MediaBadgeOptions Sidebar => new(PlayMark: MediaPlayMarkMode.External);
    /// <summary>Every fact, for a description that does not depend on a surface.</summary>
    internal static MediaBadgeOptions Everything => new(ShowUntagged: true, ShowBooru: true);
}

/// <summary>One badge that applies: where it goes, how important it is (1 stays longest), which icon and which short text.</summary>
/// <param name="Id">Which badge.</param>
/// <param name="Corner">The corner it belongs to.</param>
/// <param name="Priority">1 is kept the longest; a corner that is full drops the highest numbers first.</param>
/// <param name="Icon">A mask of Assets/icons/feather/masks (file name without extension), <see cref="MediaBadgeIcons.Untagged"/>, or null (play mark, text chip).</param>
/// <param name="Label">The text of the chip (duration, "GIF", a count, a rating), or null.</param>
internal readonly record struct MediaBadge(MediaBadgeId Id, MediaBadgeCorner Corner, int Priority, string? Icon, string? Label);

/// <summary>The icons the badges use: existing masks of the feather catalog, plus the one drawn mark of the "no tags" badge.</summary>
internal static class MediaBadgeIcons
{
    internal const string Missing = "x-circle", Favorite = "heart-filled", Play = "play", Queued = "clipboard", Done = "check",
        Skipped = "skip-forward", Tag = "tag", Rating = "star-half", Booru = "globe", Rejected = "x";
    /// <summary>Not a mask: the existing drawn mark of the untagged state (<see cref="WorkspaceChips.MarkUntagged"/>).</summary>
    internal const string Untagged = "untagged";
    /// <summary>Not a mask: the colour label's mark, "label:" and the colour; drawn as a filled dot in the label's colour.</summary>
    internal const string LabelPrefix = "label:";
    /// <summary>The masks the badges can use (the lint of the assets in the tests).</summary>
    internal static readonly string[] Masks = [Missing, Favorite, Play, Queued, Done, Skipped, Tag, Rating, Booru, Rejected];
}

/// <summary>
/// The three user limits of the badges (Settings, Advanced; <see cref="Config.MediaBadgeCollapseBelow"/> and the two after it). Immutable; the
/// current values are handed over once with <see cref="Configure(Config)"/> when a profile's limits are applied, and every badge view reads them
/// again on its next <see cref="MediaBadgeView.Apply(in MediaBadgeState, Size)"/>.
/// </summary>
internal sealed record MediaBadgeLimits(int CollapseBelow, int HideBelow, int MaxPerCorner)
{
    private static volatile MediaBadgeLimits _current = new MediaBadgeLimits(
        Config.MediaBadgeCollapseBelowDefault, Config.MediaBadgeHideBelowDefault, Config.MediaBadgeMaxPerCornerDefault).Normalize();

    /// <summary>The limits in force.</summary>
    internal static MediaBadgeLimits Current => _current;

    /// <summary>The limits of a default profile.</summary>
    internal static MediaBadgeLimits Default { get; } = new MediaBadgeLimits(
        Config.MediaBadgeCollapseBelowDefault, Config.MediaBadgeHideBelowDefault, Config.MediaBadgeMaxPerCornerDefault).Normalize();

    internal static void Configure(Config config) => Configure(config.MediaBadgeCollapseBelow, config.MediaBadgeHideBelow, config.MediaBadgeMaxPerCorner);

    /// <summary>
    /// Raised after <see cref="Configure(int, int, int)"/> put other limits in force (never for the same values again). Badge views that are
    /// on screen follow it by themselves, so a settings change reaches the tiles that are already drawn, not only the ones scrolled in later.
    /// </summary>
    internal static event Action? Changed;

    private static int s_generation;

    /// <summary>Counts how often other limits were put in force (tests and smokes); a view that drew an older generation draws again.</summary>
    internal static int Generation => Volatile.Read(ref s_generation);

    internal static void Configure(int collapseBelow, int hideBelow, int maxPerCorner)
    {
        MediaBadgeLimits next = new MediaBadgeLimits(collapseBelow, hideBelow, maxPerCorner).Normalize();
        // The same values keep the instance in force: the views compare by reference, so applying a profile again redraws nothing.
        if (next == _current) return;
        _current = next;
        Interlocked.Increment(ref s_generation);
        Changed?.Invoke();
    }

    /// <summary>Every value inside its range, and the hide limit never above the collapse limit (a picture is hidden only below where it would be dots).</summary>
    internal MediaBadgeLimits Normalize()
    {
        int collapse = Math.Clamp(CollapseBelow, Config.MediaBadgeCollapseBelowMinimum, Config.MediaBadgeCollapseBelowMaximum);
        int hide = Math.Min(Math.Clamp(HideBelow, Config.MediaBadgeHideBelowMinimum, Config.MediaBadgeHideBelowMaximum), collapse);
        int perCorner = Math.Clamp(MaxPerCorner, Config.MediaBadgeMaxPerCornerMinimum, Config.MediaBadgeMaxPerCornerMaximum);
        return collapse == CollapseBelow && hide == HideBelow && perCorner == MaxPerCorner ? this : new MediaBadgeLimits(collapse, hide, perCorner);
    }
}

/// <summary>The rules that turn the state of a medium into the badges that apply to it (pure).</summary>
internal static class MediaBadgeModel
{
    /// <summary>A rating above this is shown as this.</summary>
    internal const int MaximumRating = 5;
    /// <summary>A tag count above this is shown as "99+" (the chip stays small).</summary>
    internal const int MaximumShownTags = 99;

    private static readonly MediaBadge[] None = [];

    /// <summary>
    /// The badges that apply to <paramref name="state"/> on a surface with <paramref name="options"/>, most important first (priority, then the
    /// badge's own order). Not yet limited by a corner's capacity or by the picture's size: that is <see cref="MediaBadgeLayout.Plan"/>.
    /// </summary>
    internal static MediaBadge[] Resolve(in MediaBadgeState state, in MediaBadgeOptions options)
    {
        List<MediaBadge>? list = null;
        void Add(MediaBadge badge) => (list ??= new List<MediaBadge>(6)).Add(badge);

        if (state.Finding is { } finding) Add(finding);
        if (state.Missing) Add(new(MediaBadgeId.Missing, MediaBadgeCorner.TopRight, 1, MediaBadgeIcons.Missing, null));
        if (state.Rejected) Add(new(MediaBadgeId.Rejected, MediaBadgeCorner.TopRight, 2, MediaBadgeIcons.Rejected, null));
        if (state.Favorite) Add(new(MediaBadgeId.Favorite, MediaBadgeCorner.TopLeft, 2, MediaBadgeIcons.Favorite, null));
        if (state.PreviewOnly) Add(new(MediaBadgeId.Preview, MediaBadgeCorner.BottomLeft, 2, null, Texts.T("media.badge.preview")));
        if (state.Kind == MediaBadgeKind.Video)
        {
            if (options.PlayMark == MediaPlayMarkMode.Drawn) Add(new(MediaBadgeId.PlayMark, MediaBadgeCorner.Center, 3, null, null));
            string? length = state.Duration is { } duration && duration >= TimeSpan.Zero ? MediaBadgeLayout.FormatDuration(duration) : null;
            // A mark in the middle says "video"; the chip then only adds the length. Without a mark the chip has to say it itself.
            if (length != null || options.PlayMark == MediaPlayMarkMode.None)
                Add(new(MediaBadgeId.Video, MediaBadgeCorner.BottomLeft, 3, options.PlayMark == MediaPlayMarkMode.None ? MediaBadgeIcons.Play : null, length));
        }
        else if (state.Kind == MediaBadgeKind.Gif) Add(new(MediaBadgeId.Gif, MediaBadgeCorner.BottomLeft, 3, null, "GIF"));
        if (state.Queued) Add(new(MediaBadgeId.Queued, MediaBadgeCorner.TopRight, 4, MediaBadgeIcons.Queued, null));
        if (state.Tagging == MediaTaggingState.Done) Add(new(MediaBadgeId.Tagging, MediaBadgeCorner.TopRight, 4, MediaBadgeIcons.Done, null));
        else if (state.Tagging == MediaTaggingState.Skipped) Add(new(MediaBadgeId.Tagging, MediaBadgeCorner.TopRight, 4, MediaBadgeIcons.Skipped, null));
        if (state.TagCount is > 0 and var tags)
            Add(new(MediaBadgeId.TagCount, MediaBadgeCorner.BottomRight, 5, MediaBadgeIcons.Tag, TagLabel(tags)));
        else if (state.TagCount == 0 && options.ShowUntagged)
            Add(new(MediaBadgeId.Untagged, MediaBadgeCorner.BottomRight, 6, MediaBadgeIcons.Untagged, null));
        if (state.Rating is >= 1 and var rating)
            Add(new(MediaBadgeId.Rating, MediaBadgeCorner.TopLeft, 7, MediaBadgeIcons.Rating, Math.Min(rating, MaximumRating).ToString(CultureInfo.InvariantCulture)));
        if (state.Booru && options.ShowBooru) Add(new(MediaBadgeId.Booru, MediaBadgeCorner.TopRight, 8, MediaBadgeIcons.Booru, null));
        if (state.Label is { } label && MeowChan.Ratings.MediaLabelColors.IsValid(label)) Add(new(MediaBadgeId.Label, MediaBadgeCorner.TopLeft, 7, MediaBadgeIcons.LabelPrefix + label, null));

        if (list == null) return None;
        MediaBadge[] result = list.ToArray();
        Array.Sort(result, static (a, b) => a.Priority != b.Priority ? a.Priority.CompareTo(b.Priority) : a.Id.CompareTo(b.Id));
        return result;
    }

    internal static string TagLabel(int tags) =>
        tags > MaximumShownTags ? MaximumShownTags.ToString(CultureInfo.InvariantCulture) + "+" : tags.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A badge with its place on its area: the picture, or the slot with <see cref="MediaBadgeAnchor.Slot"/> (area coordinates, dip). <paramref name="Dot"/>: only the dot of a collapsed corner.</summary>
internal readonly record struct PlacedBadge(MediaBadge Badge, Rect Bounds, bool Dot);

/// <summary>The plan of one picture's badges: the mode its size allows, the unit and the badges with their places.</summary>
internal sealed record MediaBadgePlan(MediaBadgeMode Mode, double Unit, double FontSize, PlacedBadge[] Badges)
{
    /// <summary>No badge.</summary>
    internal static MediaBadgePlan Empty { get; } = new(MediaBadgeMode.Hidden, 0, 0, []);
}

/// <summary>
/// The geometry of the badges (pure, no control). The unit <c>u</c> follows the picture that is really shown: <c>u = clamp(even(0.2 x shorter
/// side), 12, 20)</c>, so a 64 dip tile gets 12, a 76 dip row 16 and a 160 dip tile 20. A chip is <c>u</c> high with round ends. Below the
/// collapse limit every corner shows only its most important badge as a dot; below the hide limit nothing is shown.
/// </summary>
internal static class MediaBadgeLayout
{
    internal const double UnitRatio = 0.2, UnitMinimum = 12, UnitMaximum = 20;
    /// <summary>The diameter of the dot of a collapsed corner, and the space between two chips of a corner stack (dip).</summary>
    internal const double DotSize = WorkspaceMetrics.Space8, Gap = WorkspaceMetrics.Space2;
    /// <summary>The share of the unit the rating's star has, the room beside an icon that has a text, and the font size's share of the unit.</summary>
    internal const double RatingIconShare = 0.6, IconTextGap = 2, FontShare = 0.75;
    /// <summary>
    /// The share of the unit the favourite's heart has on its round badge. The heart fills its mask from edge to edge, so at "unit less 4" its
    /// lobes touched the ring (Tom, 26.11.2026: too close to the circle's edge); at 65 percent it keeps a sixth of the unit to the ring.
    /// </summary>
    internal const double FavoriteIconShare = 0.65;
    internal const double FontMinimum = 9, FontMaximum = 12;
    private static readonly ResolvedDesignTokens TileTokens = DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark);

    /// <summary>The shorter side of the picture; 0 when there is no usable picture.</summary>
    internal static double ShortSide(Size picture)
    {
        if (!double.IsFinite(picture.Width) || !double.IsFinite(picture.Height)) return 0;
        double shorter = Math.Min(picture.Width, picture.Height);
        return shorter > 0 ? shorter : 0;
    }

    /// <summary>The unit for a picture whose shorter side is <paramref name="shortSide"/>: the nearest even number to 20 percent of it, from 12 to 20.</summary>
    internal static double Unit(double shortSide)
    {
        if (!double.IsFinite(shortSide) || shortSide <= 0) return UnitMinimum;
        return Math.Clamp(Math.Round(UnitRatio * shortSide / 2, MidpointRounding.AwayFromZero) * 2, UnitMinimum, UnitMaximum);
    }

    /// <summary>The font size of a chip's text: 75 percent of the unit, from 9 to 12.</summary>
    internal static double FontSize(double unit) => Math.Clamp(FontShare * unit, FontMinimum, FontMaximum);

    /// <summary>The distance from the picture's edge: a quarter of the unit, at least 3.</summary>
    internal static double Margin(double unit) => Math.Max(3, unit / 4);

    /// <summary>The side of an icon inside a chip: the unit less 4 (the rating's star and the favourite's heart are smaller).</summary>
    internal static double TileIconSize(double unit) => Math.Min(unit - 4, TileTokens.Components.BadgeIconSize);

    internal static double IconSize(MediaBadgeId id, double unit) => id switch
    {
        MediaBadgeId.Rating => RatingIconShare * unit,
        MediaBadgeId.Favorite => FavoriteIconShare * unit,
        _ => unit - 4
    };

    /// <summary>The colour of a badge's icon: the heart red, the rating's star gold, every other icon white like the text beside it.</summary>
    internal static Color IconColor(MediaBadgeId id) => id switch
    {
        MediaBadgeId.Favorite => VideoPlayMark.FavoriteColor,
        MediaBadgeId.Rating => VideoPlayMark.RatingColor,
        _ => VideoPlayMark.GlyphColor
    };

    /// <summary>The colour a badge's icon is drawn in now: heart and star follow the Dark tone of the theme colours in use (preset or own colour).</summary>
    internal static Color CurrentIconColor(MediaBadgeId id) => id switch
    {
        MediaBadgeId.Favorite => VideoPlayMark.CurrentFavoriteColor,
        MediaBadgeId.Rating => VideoPlayMark.CurrentRatingColor,
        _ => VideoPlayMark.GlyphColor
    };

    /// <summary>What a picture of this shorter side can carry under these limits.</summary>
    internal static MediaBadgeMode ModeFor(double shortSide, MediaBadgeLimits limits)
    {
        if (!double.IsFinite(shortSide) || shortSide <= 0) return MediaBadgeMode.Hidden;
        limits = limits.Normalize();
        return shortSide < limits.HideBelow ? MediaBadgeMode.Hidden : shortSide < limits.CollapseBelow ? MediaBadgeMode.Dots : MediaBadgeMode.Full;
    }

    /// <summary>The length of a video as "m:ss", from an hour on "h:mm:ss" (whole seconds, rounded down like a player).</summary>
    internal static string FormatDuration(TimeSpan duration)
    {
        long seconds = (long)Math.Floor(Math.Max(0, duration.TotalSeconds));
        long hours = seconds / 3600, minutes = seconds / 60 % 60, rest = seconds % 60;
        return hours > 0
            ? hours.ToString(CultureInfo.InvariantCulture) + ":" + minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + rest.ToString("00", CultureInfo.InvariantCulture)
            : (seconds / 60).ToString(CultureInfo.InvariantCulture) + ":" + rest.ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The width of a chip's text without a display: digits are tabular, the colon and the plus are narrow, capitals wide. Close enough that the
    /// text, which the view centres on its chip, never touches the ends.
    /// </summary>
    internal static double EstimateTextWidth(string text, double fontSize)
    {
        double em = 0;
        foreach (char c in text) em += char.IsDigit(c) ? 0.62 : c is ':' or '.' ? 0.3 : c == '+' ? 0.6 : c == 'I' ? 0.32 : c >= 0x3000 ? 1.0 : 0.7;
        return em * fontSize;
    }

    /// <summary>The width of a chip: the unit for an icon alone, otherwise padding, icon, space and text, never narrower than the unit.</summary>
    internal static double ChipWidth(in MediaBadge badge, double unit, double fontSize, bool tile = false)
    {
        bool icon = badge.Icon != null, text = badge.Label != null;
        if (icon && !text) return unit;
        double padding = unit / 4;
        double width = 2 * padding + (text ? EstimateTextWidth(badge.Label!, fontSize) : 0)
            + (icon ? (tile ? TileIconSize(unit) : IconSize(badge.Id, unit)) + (text ? IconTextGap : 0) : 0);
        return Math.Max(unit, width);
    }

    /// <summary>The plan with the limits in force.</summary>
    internal static MediaBadgePlan Plan(in MediaBadgeState state, Size picture, in MediaBadgeOptions options) =>
        Plan(state, picture, options, MediaBadgeLimits.Current);

    /// <summary>
    /// The area the badges are measured and placed on: the picture, or with <see cref="MediaBadgeAnchor.Slot"/> the slot when it is usable (a slot
    /// that is not falls back to the picture).
    /// </summary>
    internal static Size Area(Size picture, Size slot, MediaBadgeAnchor anchor) =>
        anchor == MediaBadgeAnchor.Slot && ShortSide(slot) > 0 ? slot : picture;

    /// <summary>
    /// The picture's rectangle in the coordinates of the area: the whole area when the anchor is the picture or the picture is not usable,
    /// otherwise the fitted picture in the slot, with the tile's horizontal alignment.
    /// </summary>
    internal static Rect PictureIn(Size area, Size picture, bool alignLeft = false)
    {
        if (ShortSide(picture) <= 0) return new Rect(default, area);
        double width = Math.Min(picture.Width, area.Width), height = Math.Min(picture.Height, area.Height);
        return new Rect(alignLeft ? 0 : (area.Width - width) / 2, (area.Height - height) / 2, width, height);
    }

    internal static Rect TileFrame(Size slot, Size picture) =>
        ShortSide(slot) <= 0 ? new Rect(picture) :
        picture.Width < 72 ? new Rect(slot) : PictureIn(slot, picture);

    /// <summary>The plan of a picture in a slot with the limits in force.</summary>
    internal static MediaBadgePlan Plan(in MediaBadgeState state, Size picture, Size slot, in MediaBadgeOptions options) =>
        Plan(state, picture, slot, options, MediaBadgeLimits.Current);

    internal static MediaBadgePlan Plan(in MediaBadgeState state, Size picture, in MediaBadgeOptions options, MediaBadgeLimits limits) =>
        Plan(state, picture, picture, options, limits);

    /// <summary>
    /// The badges of a medium on a picture of this size (or in this slot, <see cref="MediaBadgeAnchor.Slot"/>): the badges that apply, the corners' capacity (<see cref="MediaBadgeLimits.MaxPerCorner"/>,
    /// the most important first and next to the corner), the collapse to dots and the hiding of everything below the limits. When two stacks of
    /// one edge would meet, the least important badge of either drops out (an edge keeps at least one badge).
    /// </summary>
    internal static MediaBadgePlan Plan(in MediaBadgeState state, Size picture, Size slotSize, in MediaBadgeOptions options,
        MediaBadgeLimits limits, double? tileCaptionSize = null)
    {
        limits = limits.Normalize();
        // With the slot as anchor the unit, the limits and the corners follow the slot (the same for every picture of a tile row); the centred play mark follows the picture.
        Size area = Area(picture, slotSize, options.Anchor);
        Rect frame = options.Tile ? TileFrame(slotSize, picture) : new Rect(area);
        area = frame.Size;
        double shorter = ShortSide(area);
        MediaBadgeMode mode = ModeFor(shorter, limits);
        if (mode == MediaBadgeMode.Hidden) return MediaBadgePlan.Empty;
        MediaBadge[] badges = MediaBadgeModel.Resolve(state, options);
        if (badges.Length == 0) return MediaBadgePlan.Empty;

        double unit = Unit(shorter), font = FontSize(unit), margin = Margin(unit);
        if (options.IsTile)
        {
            double inset = TileTokens.Components.BadgeInset;
            // Keep the existing adaptive fit for exceptionally small user-configured tiles.
            // A dense filmstrip also needs room for the play mark in the centre.
            double centre = options.Density == MediaBadgeDensity.Dense && state.Kind == MediaBadgeKind.Video
                ? VideoPlayMark.Diameter(picture, VideoPlayMark.DenseRatio) : 0;
            if (shorter >= TileTokens.Components.BadgeSize + 2 * inset
                && (centre == 0 || area.Height >= 2 * (TileTokens.Components.BadgeSize + inset) + centre))
            {
                unit = TileTokens.Components.BadgeSize;
                margin = inset;
                font = tileCaptionSize ?? TileTokens.Typography.Caption.SizeDip;
            }
        }
        double width = area.Width, height = area.Height;
        int capacity = mode == MediaBadgeMode.Dots ? 1 : limits.MaxPerCorner;
        List<PlacedBadge> placed = new(badges.Length);

        foreach (MediaBadge badge in badges)
            if (badge.Corner == MediaBadgeCorner.Center)
            {
                double ratio = options.Density == MediaBadgeDensity.Dense ? VideoPlayMark.DenseRatio : VideoPlayMark.Ratio;
                placed.Add(new(badge, VideoPlayMark.Place(PictureIn(options.Tile && ShortSide(slotSize) > 0 ? slotSize : area, picture, options.AlignPictureLeft), ratio), false));
            }

        // The members of each corner, most important first, up to its capacity.
        Span<int> members = stackalloc int[4 * 3];
        Span<int> counts = stackalloc int[4];
        for (int index = 0; index < badges.Length; index++)
        {
            int corner = (int)badges[index].Corner;
            if (corner > (int)MediaBadgeCorner.BottomRight || counts[corner] >= capacity) continue;
            members[corner * 3 + counts[corner]++] = index;
        }

        if (mode == MediaBadgeMode.Dots)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                if (counts[corner] == 0) continue;
                double x = corner is (int)MediaBadgeCorner.TopLeft or (int)MediaBadgeCorner.BottomLeft ? margin : width - margin - DotSize;
                double y = corner is (int)MediaBadgeCorner.TopLeft or (int)MediaBadgeCorner.TopRight ? margin : height - margin - DotSize;
                placed.Add(new(badges[members[corner * 3]], new Rect(frame.X + x, frame.Y + y, DotSize, DotSize), true));
            }
            return new(mode, unit, font, placed.ToArray());
        }

        Span<double> widths = stackalloc double[4 * 3];
        for (int corner = 0; corner < 4; corner++)
            for (int slot = 0; slot < counts[corner]; slot++)
                widths[corner * 3 + slot] = Math.Min(width - 2 * margin,
                    ChipWidth(badges[members[corner * 3 + slot]], unit, font, options.IsTile));

        // Two stacks of one edge (left and right) must not meet.
        double available = width - 2 * margin - Gap;
        ResolveEdgeOverlap(badges, members, counts, widths, (int)MediaBadgeCorner.TopLeft, (int)MediaBadgeCorner.TopRight, available);
        ResolveEdgeOverlap(badges, members, counts, widths, (int)MediaBadgeCorner.BottomLeft, (int)MediaBadgeCorner.BottomRight, available);

        for (int corner = 0; corner < 4; corner++)
        {
            bool left = corner is (int)MediaBadgeCorner.TopLeft or (int)MediaBadgeCorner.BottomLeft;
            double y = corner is (int)MediaBadgeCorner.TopLeft or (int)MediaBadgeCorner.TopRight ? margin : height - margin - unit;
            double edge = left ? margin : width - margin;
            for (int slot = 0; slot < counts[corner]; slot++)
            {
                double w = widths[corner * 3 + slot];
                double x = left ? edge : edge - w;
                placed.Add(new(badges[members[corner * 3 + slot]], new Rect(frame.X + x, frame.Y + y, w, unit), false));
                edge = left ? x + w + Gap : x - Gap;
            }
        }
        return new(mode, unit, font, placed.ToArray());
    }

    private static void ResolveEdgeOverlap(MediaBadge[] badges, Span<int> members, Span<int> counts, Span<double> widths, int left, int right, double available)
    {
        // While the two stacks of the edge would meet, the least important badge of either gives way (a tie goes to the longer stack, then to
        // the right one). The edge keeps at least one badge: a single chip is never wider than a picture of 48 dip or more.
        while (Extent(widths, counts, left) + Extent(widths, counts, right) > available && counts[left] + counts[right] > 1)
        {
            int lastLeft = counts[left] > 0 ? badges[members[left * 3 + counts[left] - 1]].Priority : -1;
            int lastRight = counts[right] > 0 ? badges[members[right * 3 + counts[right] - 1]].Priority : -1;
            int drop = lastLeft > lastRight || lastLeft == lastRight && counts[left] >= counts[right] ? left : right;
            counts[drop]--;
        }
    }

    private static double Extent(Span<double> widths, Span<int> counts, int corner)
    {
        double sum = 0;
        for (int slot = 0; slot < counts[corner]; slot++) sum += widths[corner * 3 + slot] + (slot > 0 ? Gap : 0);
        return sum;
    }
}

/// <summary>The spoken form of a medium's badges: one sentence for the AutomationName or HelpText of a tile, row or filmstrip item.</summary>
internal static class MediaBadgeText
{
    private const string Separator = " · ";

    /// <summary>Every fact of the state, most important first, for example "File missing · Favorite · Video 0:42 · 3 tags · Rating 4 of 5". Empty when there is none.</summary>
    internal static string Describe(in MediaBadgeState state) => Describe(state, MediaBadgeOptions.Everything);

    /// <summary>
    /// The facts a surface shows: the same sentence, without the opt-in ones (no tags, booru source) that surface leaves out. Collapsed dots
    /// never change it: the sentence is the whole state, not what fits on the picture.
    /// </summary>
    internal static string Describe(in MediaBadgeState state, in MediaBadgeOptions options)
    {
        List<string>? parts = null;
        void Add(string text) => (parts ??= new List<string>(6)).Add(text);

        if (state.Finding is { Label: { Length: > 0 } finding }) Add(finding);
        if (state.Missing) Add(Texts.T("media.badge.missing"));
        if (state.Rejected) Add(Texts.T("mediaTrash.inTrash"));
        if (state.PreviewOnly) Add(Texts.T("media.badge.previewOnly"));
        if (state.Favorite) Add(Texts.T("media.badge.favorite"));
        if (state.Kind == MediaBadgeKind.Video)
            Add(state.Duration is { } duration && duration >= TimeSpan.Zero
                ? Texts.T("media.badge.videoDuration", MediaBadgeLayout.FormatDuration(duration)) : Texts.T("media.badge.video"));
        else if (state.Kind == MediaBadgeKind.Gif) Add(Texts.T("media.badge.gif"));
        if (state.Queued) Add(Texts.T("media.badge.queued"));
        if (state.Tagging == MediaTaggingState.Done) Add(Texts.T("media.badge.tagging.done"));
        else if (state.Tagging == MediaTaggingState.Skipped) Add(Texts.T("media.badge.tagging.skipped"));
        if (state.TagCount is > 0 and var tags) Add(Texts.Count("media.badge.tags", tags));
        else if (state.TagCount == 0 && options.ShowUntagged) Add(Texts.T("media.badge.untagged"));
        if (state.Rating is >= 1 and var rating) Add(Texts.T("media.badge.rating", Math.Min(rating, MediaBadgeModel.MaximumRating)));
        if (state.Label is { } label && MeowChan.Ratings.MediaLabelColors.IsValid(label)) Add(MeowChan.Desktop.MediaLabelText.Name(label));
        if (state.Booru && options.ShowBooru) Add(Texts.T("media.badge.booru"));
        return parts == null ? string.Empty : string.Join(Separator, parts);
    }
}

/// <summary>
/// The one cache of badge sentences every surface shares (media page, archive, tagging grid): the sentence of a state on a surface, built once and
/// handed out again until the language changes. A recycled tile, a tile's container name and its own name all get the same string instance, so
/// binding a tile whose state did not change allocates nothing. The output is exactly <see cref="MediaBadgeText.Describe(in MediaBadgeState, in MediaBadgeOptions)"/>.
/// </summary>
internal static class MediaBadgeSentences
{
    /// <summary>
    /// The most sentences kept at once (an internal ceiling, not a user setting: it only decides how much memory this cache may hold, never what a
    /// sentence says). A video's length is part of the key, so the cache has to be bounded; it starts afresh when it is full, and a few hundred
    /// sentences cover the tiles of a window many times over. 512 sentences are a few tens of KiB.
    /// </summary>
    internal const int CapacityLimit = 512;

    private static readonly Dictionary<(MediaBadgeState, MediaBadgeOptions), string> Entries = new();
    private static string? s_language;
    private static readonly object Gate = new();

    /// <summary>The sentences kept now (tests).</summary>
    internal static int Count { get { lock (Gate) return Entries.Count; } }

    /// <summary>The sentence of <paramref name="state"/> on a surface with <paramref name="options"/> in the language in force; the same instance while it is kept.</summary>
    internal static string Get(in MediaBadgeState state, in MediaBadgeOptions options)
    {
        string language = Texts.Language;
        (MediaBadgeState, MediaBadgeOptions) key = (state, options);
        lock (Gate)
        {
            if (!string.Equals(language, s_language, StringComparison.Ordinal)) { Entries.Clear(); s_language = language; }
            if (Entries.TryGetValue(key, out string? text)) return text;
            text = MediaBadgeText.Describe(state, options);
            if (Entries.Count >= CapacityLimit) Entries.Clear();
            Entries[key] = text;
            return text;
        }
    }
}

/// <summary>
/// The badges of one thumbnail: a single control that draws its <see cref="MediaBadgePlan"/> (a dark disc or pill with a white ring, a white icon
/// and text), so a grid of tens of thousands of virtualized tiles holds no child control per badge. It lies over the shown picture: the owner
/// gives it the picture's size with <see cref="Apply(in MediaBadgeState, Size)"/> and its place with alignment and margin (centred on the slot by
/// default). It is not a hit target and not part of the accessibility tree; the tile carries the words (<see cref="MediaBadgeText.Describe(in MediaBadgeState)"/>).
/// Same look in both themes as the play mark (<see cref="VideoPlayMark"/>): nothing here is a theme token, because the badges lie on arbitrary pictures.
/// </summary>
internal sealed partial class MediaBadgeView : Control
{
    private static readonly Avalonia.Media.Immutable.ImmutablePen Ring = new(VideoPlayMark.RingColor.ToUInt32(), 1);
    // Avalonia pens and geometries belong to the dispatcher that creates them.
    [ThreadStatic] private static Geometry? s_triangle;
    [ThreadStatic] private static Geometry? s_untagged;
    // The strokes of the "no tags" mark are shared by tiles on the same dispatcher.
    [ThreadStatic] private static Dictionary<(double Width, uint Color), Pen>? s_untaggedPens;
    private const int UntaggedPenLimit = 16;

    private MediaBadgeState _state;
    private Size _picture, _slot;
    private MediaBadgeOptions _options;
    private MediaBadgeLimits? _limits;
    private string? _language;
    private bool _applied;
    private MediaBadgePlan _plan = MediaBadgePlan.Empty;
    private TextLayout?[]? _texts;
    private Pen? _untaggedPen;
    private IBrush _scrimBrush = VideoPlayMark.DiscBrush;
    private IPen _borderPen = Ring;
    private uint _borderColor = VideoPlayMark.RingColor.ToUInt32();
    private IBrush _glyphBrush = VideoPlayMark.GlyphBrush;
    private Color _glyphColor = VideoPlayMark.GlyphColor;
    private readonly Action _limitsChanged;
    private bool _following;
    private double _tileBadgeRadius;
    private double? _tileCaptionSize;

    internal MediaBadgeView()
    {
        IsHitTestVisible = false;
        Focusable = false;
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        _limitsChanged = OnLimitsChanged;
        // Heart, star and overlay scrims follow the active theme palette (Light, Dark, custom presets and High Contrast).
        ActualThemeVariantChanged += (_, _) => RefreshOverlayTheme();
        ThemeRuntime.FollowApplied(this, RefreshOverlayTheme);
        IconRuntime.Follow(this, InvalidateVisual);
        InitializeHitZones();
    }

    /// <summary>
    /// Raised after a change of the badge limits made this view draw its badges again (the plan, and with it the corner a selection check keeps
    /// clear of, may be another): the owner places what depends on <see cref="Plan"/> anew.
    /// </summary>
    internal event Action? PlanRefreshed;

    /// <summary>Raised when the plan changes with the state, available space or badge limits.</summary>
    internal event Action? PlanChanged;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_following) { _following = true; MediaBadgeLimits.Changed += _limitsChanged; }
        RefreshOverlayTheme(repaint: false);
        RefreshForLimits(); // limits that changed while this view was off screen
        if (_texts is null) PrepareText();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_following) { _following = false; MediaBadgeLimits.Changed -= _limitsChanged; }
        ReleaseText();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextElement.FontFamilyProperty) return;
        ReleaseText();
        if (_following || IsArrangeValid) PrepareText();
        InvalidateVisual();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_texts is null) PrepareText();
        return base.ArrangeOverride(finalSize);
    }

    // The limits are one process-wide value; the event may come from any thread (a settings apply), the drawing is the UI thread's.
    private void OnLimitsChanged()
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshForLimits(); else Dispatcher.UIThread.Post(RefreshForLimits);
    }

    /// <summary>Draws again when the limits in force are not the ones that were drawn (what the limits event triggers; tests call it directly, a headless view has no tree to attach to).</summary>
    internal void RefreshForLimits()
    {
        if (!_applied || ReferenceEquals(_limits, MediaBadgeLimits.Current)) return;
        Apply(_state, _picture, _slot, _options);
        PlanRefreshed?.Invoke();
    }

    /// <summary>What this surface shows of the badges; used by the next <see cref="Apply(in MediaBadgeState, Size)"/>.</summary>
    internal MediaBadgeOptions Options { get => _options; set => _options = value; }

    /// <summary>The parent gives the overlay the whole preview slot, including when its plan is empty.</summary>
    internal bool FixedSlot
    {
        get;
        init
        {
            field = value;
            if (!value) return;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            IsVisible = true;
        }
    }

    /// <summary>The plan that is drawn (tests and smokes).</summary>
    internal MediaBadgePlan Plan => _plan;

    /// <summary>The state that is drawn.</summary>
    internal MediaBadgeState State => _state;

    internal void Apply(in MediaBadgeState state, Size picture) => Apply(state, picture, picture, _options);

    internal void Apply(in MediaBadgeState state, Size picture, in MediaBadgeOptions options) => Apply(state, picture, picture, options);

    /// <summary>Shows the badges on a picture in a slot with the options of the view (the slot matters only with <see cref="MediaBadgeAnchor.Slot"/>).</summary>
    internal void Apply(in MediaBadgeState state, Size picture, Size slot) => Apply(state, picture, slot, _options);

    /// <summary>
    /// Shows the badges of <paramref name="state"/> on a picture of this size. With <see cref="MediaBadgeAnchor.Slot"/> the corners follow
    /// <paramref name="slot"/> instead, and the view's own size is the slot's: the owner then arranges it on the whole slot, not on the picture.
    /// Nothing happens, and nothing is allocated, when state, sizes, options and the limits in force are the ones that are already drawn. A
    /// picture that carries no badge leaves an empty drawing. A fixed slot keeps its layout size.
    /// </summary>
    internal void Apply(in MediaBadgeState state, Size picture, Size slot, in MediaBadgeOptions options)
    {
        MediaBadgeLimits limits = MediaBadgeLimits.Current;
        string language = Texts.Language;
        if (options.Tile && MediaBadgeLayout.ShortSide(slot) <= 0) slot = picture;
        Size effectiveSlot = options.Tile || options.Anchor == MediaBadgeAnchor.Slot ? slot : picture;
        // Once the slot is known, only an internal video play mark follows
        // the bitmap's geometry. Cache the plan across image lease changes.
        if (options.Anchor == MediaBadgeAnchor.Slot && MediaBadgeLayout.ShortSide(slot) > 0
            && (state.Kind != MediaBadgeKind.Video || options.PlayMark != MediaPlayMarkMode.Drawn))
            picture = slot;
        if (_applied && state.Equals(_state) && picture == _picture && effectiveSlot == _slot && options == _options
            && ReferenceEquals(limits, _limits) && (!state.PreviewOnly || string.Equals(language, _language, StringComparison.Ordinal))) return;
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.BadgePlan);
        _applied = true;
        _state = state;
        _picture = picture;
        _slot = effectiveSlot;
        _options = options;
        _limits = limits;
        _language = language;
        _plan = MediaBadgeLayout.Plan(state, picture, slot, options, limits, _tileCaptionSize);
        ReleaseText();
        if (_following || IsArrangeValid) PrepareText();
        _untaggedPen = null;
        foreach (PlacedBadge placed in _plan.Badges)
        {
            if (placed.Dot || placed.Badge.Id != MediaBadgeId.Untagged) continue;
            _untaggedPen = UntaggedPen(BadgeIconSize(MediaBadgeId.Untagged), _glyphBrush, _glyphColor);
            break;
        }
        if (!FixedSlot)
        {
            Size area = options.Tile ? slot : MediaBadgeLayout.Area(picture, slot, options.Anchor);
            bool usable = double.IsFinite(area.Width) && double.IsFinite(area.Height) && area.Width > 0 && area.Height > 0;
            Width = usable ? area.Width : 0;
            Height = usable ? area.Height : 0;
            IsVisible = _plan.Badges.Length > 0;
        }
        InvalidateVisual();
        PlanChanged?.Invoke();
    }

    /// <summary>Takes the badges off (a recycled tile with no medium).</summary>
    internal void Clear()
    {
        _pressed = null;
        Apply(default, default, default, _options);
    }

    /// <summary>The slot the plan was made for (the picture's size unless the anchor is the slot).</summary>
    internal Size Slot => _slot;
    internal Size Picture => _picture;

    private void RefreshOverlayTheme() => RefreshOverlayTheme(repaint: true);

    private void RefreshOverlayTheme(bool repaint)
    {
        ResolvedDesignTokens tokens = DesignTokenRuntime.Current(ActualThemeVariant);
        _tileBadgeRadius = tokens.Shape.MicroDip;
        if (_tileCaptionSize != tokens.Typography.Caption.SizeDip)
        {
            _tileCaptionSize = tokens.Typography.Caption.SizeDip;
            if (_applied && _options.IsTile)
            {
                _applied = false;
                Apply(_state, _picture, _slot, _options);
            }
        }
        _scrimBrush = VideoPlayMark.ResolveMediaOverlayScrim(this);
        IBrush borderBrush = VideoPlayMark.ResolveMediaOverlayBorder(this);
        if (borderBrush is ISolidColorBrush borderSolid)
        {
            uint encoded = borderSolid.Color.ToUInt32();
            if (encoded != _borderColor)
            {
                _borderColor = encoded;
                _borderPen = encoded == VideoPlayMark.RingColor.ToUInt32()
                    ? Ring
                    : new Avalonia.Media.Immutable.ImmutablePen(encoded, 1);
            }
        }
        else
        {
            _borderColor = 0;
            _borderPen = new Pen(borderBrush, 1);
        }

        IBrush nextGlyph = VideoPlayMark.ResolveOnMediaOverlayScrim(this);
        Color nextColor = nextGlyph is ISolidColorBrush glyphSolid ? glyphSolid.Color : VideoPlayMark.GlyphColor;
        bool glyphChanged = nextColor != _glyphColor || !ReferenceEquals(nextGlyph, _glyphBrush);
        _glyphBrush = nextGlyph;
        _glyphColor = nextColor;
        if (glyphChanged)
        {
            if (_texts is not null)
            {
                ReleaseText();
                if (_following || IsArrangeValid) PrepareText();
            }
            if (_untaggedPen is not null)
                _untaggedPen = UntaggedPen(BadgeIconSize(MediaBadgeId.Untagged), _glyphBrush, _glyphColor);
        }
        if (repaint) InvalidateVisual();
    }

    private void PrepareText()
    {
        PlacedBadge[] badges = _plan.Badges;
        for (int index = 0; index < badges.Length; index++)
        {
            if (badges[index].Dot || badges[index].Badge.Label is not { } label) continue;
            _texts ??= new TextLayout?[badges.Length];
            Typeface typeface = new(TextElement.GetFontFamily(this), FontStyle.Normal, _options.IsTile ? FontWeight.Normal : FontWeight.SemiBold);
            PlacedBadge placed = badges[index];
            double iconRoom = placed.Badge.Icon != null ? BadgeIconSize(placed.Badge.Id) + MediaBadgeLayout.IconTextGap : 0;
            double labelWidth = Math.Max(0, placed.Bounds.Width - _plan.Unit / 2 - iconRoom);
            if (placed.Badge.Id == MediaBadgeId.TagCount || _options.IsTile && placed.Badge.Id == MediaBadgeId.Rating)
            {
                var text = new TextLayout(label, typeface, _plan.FontSize, _glyphBrush);
                if (text.Width > labelWidth && labelWidth > 0)
                {
                    double size = _plan.FontSize * labelWidth / text.Width;
                    text.Dispose();
                    text = new TextLayout(label, typeface, size, _glyphBrush);
                }
                _texts[index] = text;
                continue;
            }
            _texts[index] = _options.IsTile
                ? new TextLayout(label, typeface, _plan.FontSize, _glyphBrush,
                    maxWidth: labelWidth, maxLines: 1, textTrimming: TextTrimming.CharacterEllipsis)
                : new TextLayout(label, typeface, _plan.FontSize, _glyphBrush);
        }
    }

    private void ReleaseText()
    {
        if (_texts is null) return;
        foreach (TextLayout? text in _texts) text?.Dispose();
        _texts = null;
    }

    public override void Render(DrawingContext context)
    {
        PlacedBadge[] badges = _plan.Badges;
        if (badges.Length == 0) return;
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.BadgeRender);
        for (int index = 0; index < badges.Length; index++)
        {
            PlacedBadge placed = badges[index];
            Rect bounds = placed.Bounds;
            if (placed.Badge.Id == MediaBadgeId.PlayMark) { DrawPlayMark(context, bounds); continue; }
            double radius = _options.IsTile && !placed.Dot ? _tileBadgeRadius : bounds.Height / 2;
            context.DrawRectangle(_scrimBrush, _options.IsTile && !placed.Dot ? null : _borderPen, bounds, radius, radius);
            if (placed.Dot) continue;
            DrawContent(context, placed.Badge, bounds, _texts?[index]);
        }
    }

    private double BadgeIconSize(MediaBadgeId id) => _options.IsTile
        ? MediaBadgeLayout.TileIconSize(_plan.Unit)
        : MediaBadgeLayout.IconSize(id, _plan.Unit);

    private void DrawContent(DrawingContext context, in MediaBadge badge, Rect bounds, TextLayout? text)
    {
        double icon = badge.Icon != null ? BadgeIconSize(badge.Id) : 0;
        // Icon and text are centred as one group on the chip, so a text a little wider than the estimate still has equal room on both sides.
        double group = icon + (icon > 0 && text != null ? MediaBadgeLayout.IconTextGap : 0) + (text?.Width ?? 0);
        double x = bounds.X + (bounds.Width - group) / 2;
        if (badge.Icon != null)
        {
            Rect target = new(x, bounds.Y + (bounds.Height - icon) / 2, icon, icon);
            if (badge.Icon == MediaBadgeIcons.Untagged) DrawUntagged(context, target, _untaggedPen);
            else if (badge.Icon.StartsWith(MediaBadgeIcons.LabelPrefix, StringComparison.Ordinal))
                context.DrawEllipse(MeowChan.Desktop.MediaLabelText.Brush(this, badge.Icon[MediaBadgeIcons.LabelPrefix.Length..]), null, target.Center, target.Width / 2, target.Height / 2);
            else
            {
                Color iconColor = badge.Id is MediaBadgeId.Favorite or MediaBadgeId.Rating
                    ? MediaBadgeLayout.CurrentIconColor(badge.Id)
                    : _glyphColor;
                Bitmap mask = IconRuntime.Badge(badge.Icon, iconColor);
                using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
                    context.DrawImage(mask, new Rect(mask.Size), target);
            }
            x += icon + MediaBadgeLayout.IconTextGap;
        }
        text?.Draw(context, new Point(x, bounds.Y + (bounds.Height - text.Height) / 2));
    }

    private void DrawPlayMark(DrawingContext context, Rect circle)
    {
        context.DrawEllipse(_scrimBrush, _borderPen, circle.Center, circle.Width / 2, circle.Height / 2);
        Size glyph = VideoPlayMark.GlyphSize(circle.Width);
        if (IconRuntime.ActivePack?.Masks.ContainsKey(MediaBadgeIcons.Play) == true)
        {
            Bitmap mask = IconRuntime.Badge(MediaBadgeIcons.Play, _glyphColor);
            context.DrawImage(mask, new Rect(mask.Size), new Rect(circle.Center.X - glyph.Height / 2,
                circle.Center.Y - glyph.Height / 2, glyph.Height, glyph.Height));
            return;
        }
        // The triangle is made once, in the unit of the 44 dip mark (14 x 18), and scaled and nudged like VideoPlayMarkView does.
        Geometry triangle = s_triangle ??= IconRole.GeometryFor("video-play");
        double scale = glyph.Width / 14;
        Matrix place = Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(circle.Center.X - glyph.Width / 2 + VideoPlayMark.GlyphOffset(circle.Width), circle.Center.Y - glyph.Height / 2);
        using (context.PushTransform(place)) context.DrawGeometry(_glyphBrush, null, triangle);
    }

    private static Pen UntaggedPen(double iconWidth, IBrush brush, Color color)
    {
        double width = Math.Max(1, 1.5 * (iconWidth / 12));
        if (brush is not ISolidColorBrush)
            return new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        Dictionary<(double Width, uint Color), Pen> pens = s_untaggedPens ??= new();
        (double, uint) key = (width, color.ToUInt32());
        if (!pens.TryGetValue(key, out Pen? pen))
        {
            pen = new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            if (pens.Count < UntaggedPenLimit) pens.Add(key, pen); // an unexpected size is drawn with a pen of its own, not kept
        }
        return pen;
    }

    private static void DrawUntagged(DrawingContext context, Rect target, Pen? pen)
    {
        // The existing drawn mark of an untagged medium (a tag outline with a slash, 12 x 12), stroked in white.
        s_untagged ??= Geometry.Parse(WorkspaceChips.MarkUntagged);
        double scale = target.Width / 12;
        Matrix place = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(target.X, target.Y);
        using (context.PushTransform(place)) context.DrawGeometry(null, pen, s_untagged);
    }
}
