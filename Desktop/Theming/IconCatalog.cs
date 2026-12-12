using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Serilog;
using static MeowChan.Desktop.Controls.WorkspaceIcons;

namespace MeowChan.Desktop.Theming;

/// <summary>Stable role IDs from the existing Feather and workspace icon assignments.</summary>
internal static class IconCatalog
{
    internal const int Version = 1;
    private const string HeartPath =
        "M13.89,3.57 A3.67,3.67 0 0 0 8.7,3.57 L8,4.28 L7.29,3.57 A3.67,3.67 0 0 0 2.1,8.76 L2.81,9.47 L8,14.66 L13.19,9.47 L13.9,8.76 A3.67,3.67 0 0 0 13.89,3.57 Z";

    private static readonly FrozenSet<string> FeatherRoles = new string[]
    {
        "activity", "archive", "arrow-down", "arrow-left", "arrow-right", "arrow-up", "book-open", "bookmark", "calendar", "check",
        "check-square", "chevron-down", "chevron-left", "chevron-right", "chevron-up", "chevrons-down", "chevrons-up", "circle",
        "clipboard", "columns", "copy", "corner-up-left", "corner-up-right", "crosshair", "download", "download-cloud",
        "droplet", "edit-2", "external-link", "eye", "eye-off", "file-text", "film", "filter",
        "flip-horizontal", "folder", "folder-check", "globe", "grid", "hard-drive", "heart", "heart-filled",
        "help", "help-circle", "image", "info", "keyboard", "layers", "link", "list", "maximize",
        "maximize-2", "message-square", "minimize", "minus", "monitor", "moon", "more-horizontal", "mouse-pointer",
        "package", "panel-bottom", "panel-left", "panel-right", "panel-top", "pause", "pause-circle", "play", "plus", "plus-circle",
        "power", "refresh-cw", "repeat", "rotate-ccw", "rotate-cw", "save", "search", "settings",
        "shield", "shuffle", "sidebar", "skip-forward", "sliders", "square", "star", "star-filled",
        "star-half", "sun", "tag", "tool", "trash-2", "trending-down", "trending-up", "type",
        "upload", "volume-2", "volume-x", "workspace-expand", "workspace-shrink", "x", "x-circle", "zoom-in",
        "zoom-out",
    }.ToFrozenSet(StringComparer.Ordinal);

    private const string SearchPath = "M 11,6.5 A 4.5,4.5 0 1 1 2,6.5 A 4.5,4.5 0 1 1 11,6.5 Z M 10,10 L 14.5,14.5";

    internal sealed record Definition(string Data, string? ExtraClass = null);

    private static readonly Dictionary<string, Definition> Glyphs = new()
    {
        ["archive"] = new("M2,2.5 L14,2.5 L14,5.5 L2,5.5 Z M3.5,5.5 L3.5,13.5 L12.5,13.5 L12.5,5.5 M6.5,8.5 L9.5,8.5"),
        ["circle"] = new("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z"),
        ["pause"] = new("M5,3 L5,13 M11,3 L11,13"),
        ["square"] = new("M3.5,3.5 L12.5,3.5 L12.5,12.5 L3.5,12.5 Z"),
        ["clock"] = new("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z M8,4.5 L8,8 L10.5,9.5"),
        ["slash-circle"] = new("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z M3.8,12.2 L12.2,3.8"),
        ["lock"] = new("M3.5,7.5 L12.5,7.5 L12.5,14 L3.5,14 Z M5.5,7.5 L5.5,4.5 A2.5,2.5 0 0 1 10.5,4.5 L10.5,7.5"),
        [Close] = new("M4,4 L12,12 M12,4 L4,12"),
        [CloseSmall] = new("M1.5,1.5 L8.5,8.5 M8.5,1.5 L1.5,8.5", SmallClass),
        // Three dots as very short round-capped strokes, so they scale with the stroke weight like every other icon.
        [More] = new("M3.5,8 L3.6,8 M8,8 L8.1,8 M12.4,8 L12.5,8", HeavyClass),
        [Star] = new("M8,1.6 L9.9,5.8 L14.4,6.3 L11.1,9.4 L12,13.8 L8,11.6 L4,13.8 L4.9,9.4 L1.6,6.3 L6.1,5.8 Z"),
        [StarFilled] = new("M8,1.6 L9.9,5.8 L14.4,6.3 L11.1,9.4 L12,13.8 L8,11.6 L4,13.8 L4.9,9.4 L1.6,6.3 L6.1,5.8 Z"),
        // Feather's heart on the 16 DIP grid, lowered by half a DIP to centre its optical weight.
        [Heart] = new(HeartPath),
        [HeartFilled] = new(HeartPath),
        [StarClear] = new("M8,1.6 L9.9,5.8 L14.4,6.3 L11.1,9.4 L12,13.8 L8,11.6 L4,13.8 L4.9,9.4 L1.6,6.3 L6.1,5.8 Z M2.5,2.5 L13.5,13.5"),
        ["eye"] = new("M1,8 C4,2 12,2 15,8 C12,14 4,14 1,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8 Z"),
        ["search"] = new(SearchPath),
        ["list"] = new("M2,4 L3,4 M6,4 L14,4 M2,8 L3,8 M6,8 L14,8 M2,12 L3,12 M6,12 L14,12"),
        ["tag"] = new("M2,2 L8,2 L14,8 L8,14 L2,8 Z M5,5 L5.25,5"),
        ["image"] = new("M2,2 L14,2 L14,14 L2,14 Z M2,12 L6,8 L9,11 L11,9 L14,12 M6,5 A1,1 0 1 0 6,7 A1,1 0 1 0 6,5"),
        ["file-text"] = new("M4,1.5 L9.5,1.5 L13,5 L13,14.5 L4,14.5 Z M9.5,1.5 L9.5,5 L13,5 M6.5,8 L10.5,8 M6.5,11 L10.5,11"),
        [Check] = new("M3,8.5 L6.5,12 L13,4.5"),
        [ChevronLeft] = new("M10.25,3.5 L5.75,8 L10.25,12.5"),
        [ChevronRight] = new("M5.75,3.5 L10.25,8 L5.75,12.5"),
        [ChevronUp] = new("M3.5,10.25 L8,5.75 L12.5,10.25"),
        [ChevronDown] = new("M3.5,5.75 L8,10.25 L12.5,5.75"),
        [ArrowDown] = new("M8,3 L8,13 M3,8 L8,13 L13,8"),
        [ArrowUp] = new("M8,13 L8,3 M3,8 L8,3 L13,8"),
        [Refresh] = new("M13.5,8 A5.5,5.5 0 1 1 11.9,4.1 M11.9,1.5 L11.9,4.1 L9.3,4.1"),
        // A question mark without a circle (the arc, the curl down to the stem, the dot). Curl circle and dot share the axis x = 8 (the
        // middle of the 16 dip grid; it was 7.92); the glyph sits a quarter dip below the geometric middle, because the open curl carries
        // its weight at the top and a geometrically centred "?" looks high in the round button. The dot is a 0.3 dip stroke, a little
        // taller than the stroke weight, so it does not read thinner than the curl. Drawn about 1.2 times its first size (12 of 16 dip high) so the bare mark reads
        // as large as the other icons now that no circle frames it.
        [Help] = new("M4.6,4.66 A3.6,3.6 0 0 1 11.6,5.86 C11.6,8.26 8,9.46 8,9.46 M8,13.96 L8,14.26"),
        // A frame split into a narrow left column with three list lines and a wide right part (the grid).
        [TagList] = new("M2,2.5 L14,2.5 L14,13.5 L2,13.5 Z M7,2.5 L7,13.5 M3.8,5.5 L5.2,5.5 M3.8,8 L5.2,8 M3.8,10.5 L5.2,10.5"),
        // Circle with a cross (error), triangle with a stroke and a dot (warning), circle with an "i" (information), circle with a tick (success).
        [SeverityError] = new("M14.2,8 A6.2,6.2 0 1 1 1.8,8 A6.2,6.2 0 1 1 14.2,8 Z M5.9,5.9 L10.1,10.1 M10.1,5.9 L5.9,10.1"),
        [SeverityWarning] = new("M8,2 L14.6,13.6 L1.4,13.6 Z M8,6.4 L8,9.4 M8,11.5 L8.1,11.5"),
        [SeverityInfo] = new("M14.2,8 A6.2,6.2 0 1 1 1.8,8 A6.2,6.2 0 1 1 14.2,8 Z M8,7.3 L8,11.3 M8,4.9 L8.1,4.9"),
        [SeveritySuccess] = new("M14.2,8 A6.2,6.2 0 1 1 1.8,8 A6.2,6.2 0 1 1 14.2,8 Z M5.1,8.2 L7.1,10.2 L10.9,6")
    };

    // Existing contextual vectors use the same package role while keeping their own built-in proportions.
    private static readonly Dictionary<string, (string Role, string Data)> Inline = new(StringComparer.Ordinal)
    {
        ["pause"] = ("pause", "M 5,3 L 5,13 M 11,3 L 11,13"),
        ["move-up"] = (ArrowUp, "M8,13 L8,3 M4,7 L8,3 L12,7"),
        ["downloads"] = ("download", "M 9,1 L 9,12 M 5,8 L 9,12 L 13,8 M 2,13 L 2,17 L 16,17 L 16,13"),
        ["status"] = ("activity", "M 1,10 L 4,10 L 7,3 L 10,16 L 13,10 L 17,10"),
        ["settings"] = ("sliders", "M 2,4 L 16,4 M 2,9 L 16,9 M 2,14 L 16,14 M 5,2 L 5,6 M 11,7 L 11,11 M 7,12 L 7,16"),
        ["menu-check"] = (Check, "M 2,8 L 6,12 L 14,4"),
        ["video-play"] = ("play", "M 0,0 L 0,18 L 14,9 Z"),
        ["search-field"] = ("search", SearchPath),
        ["search-clear"] = ("x", "M 3,3 L 11,11 M 11,3 L 3,11"),
        ["filter-add"] = ("plus", "M 8,3 L 8,13 M 3,8 L 13,8")
    };

    internal static (string Role, string Data)? FindInlineGlyph(string key)
    {
        if (Inline.TryGetValue(key, out var glyph)) return glyph;
        return FindGlyph(key) is { } definition ? (key, definition.Data) : null;
    }

    internal static (string Role, string Data) InlineGlyph(string key) =>
        FindInlineGlyph(key) ?? throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown icon role.");

    internal static IReadOnlyCollection<string> GlyphRoles => Glyphs.Keys;
    internal static IEnumerable<string> Roles => FeatherRoles.Concat(Glyphs.Keys.Where(role => !FeatherRoles.Contains(role)))
        .Append(ChevronsLeft).Append(ChevronsRight);
    internal static bool Contains(string role) => FeatherRoles.Contains(role) || Glyphs.ContainsKey(role)
        || role is ChevronsLeft or ChevronsRight;
    internal static bool HasFeatherMask(string role) => FeatherRoles.Contains(role);
    internal static Definition? FindGlyph(string role) => Glyphs.GetValueOrDefault(role);
    internal static Definition Glyph(string role) => FindGlyph(role)
        ?? throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown icon role.");

    internal static void WarnUnknownRole(string role, string presentation) =>
        Log.Warning("Unknown icon role {Role} for {Presentation}.", role, presentation);

    internal static string Role(string key) => key switch
    {
        Close => "x",
        Refresh => "refresh-cw",
        More => "more-horizontal",
        _ => key
    };

    internal static string FeatherUri(string role) => "avares://MeowChan/Assets/icons/feather/masks/" + role + ".png";
}
