using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>Creates workspace glyph controls with their existing layout, foreground and accessibility behavior.</summary>
internal static class WorkspaceIcons
{
    internal const string Close = "close";
    internal const string CloseSmall = "close-small";
    internal const string More = "more";
    // The rating star (outline: not reached, filled: up to the rating). Since 25.11.2026 the favourite is the heart below, never a star.
    internal const string Star = "star";
    internal const string StarFilled = "star-filled";
    // The favourite mark (Tom, 25.11.2026): an outline heart when not marked, a filled heart when marked, wherever a favourite is shown.
    internal const string Heart = "heart";
    internal const string HeartFilled = "heart-filled";
    // A rated star with a diagonal strike: clearer than a generic close icon for removing a rating.
    internal const string StarClear = "star-clear";
    internal const string Check = "check";
    internal const string ChevronLeft = "chevron-left";
    internal const string ChevronRight = "chevron-right";
    internal const string ChevronUp = "chevron-up";
    internal const string ChevronDown = "chevron-down";
    internal const string ChevronsLeft = "chevrons-left";
    internal const string ChevronsRight = "chevrons-right";
    internal const string ChevronsUp = "chevrons-up";
    internal const string ChevronsDown = "chevrons-down";
    internal const string ArrowDown = "arrow-down";
    internal const string ArrowUp = "arrow-up";
    internal const string Refresh = "refresh";
    // The plain question mark of the help button: no ring, the button is a flat square (a circled mark was dropped in the UX review).
    internal const string Help = "help";
    // MP4: the Booru mode of the media page (a list of tags in a column beside a grid).
    internal const string TagList = "tag-list";
    // The four message severities of a banner: four different shapes, so the severity is not carried by colour alone.
    internal const string SeverityError = "severity-error";
    internal const string SeverityWarning = "severity-warning";
    internal const string SeverityInfo = "severity-info";
    internal const string SeveritySuccess = "severity-success";

    /// <summary>The style class every icon carries (size, round caps, no hit testing; see WorkspaceStyles.axaml).</summary>
    internal const string StyleClass = "glyph-icon";
    internal const string SmallClass = "glyph-small";
    internal const string ThinClass = "glyph-thin";
    internal const string HeavyClass = "glyph-heavy";

    /// <summary>Stroke weights an icon may have; the style classes above are the only way to choose one.</summary>
    internal static readonly IReadOnlyList<double> StrokeWeights = [1.0, 1.5, 2.0];

    private static readonly ConditionalWeakTable<Dispatcher, Dictionary<string, Geometry>> Built = new();

    /// <summary>The icon keys, for tests and the lint of the style file.</summary>
    internal static IReadOnlyCollection<string> Keys => IconCatalog.GlyphRoles;

    internal static string DataOf(string key) => IconCatalog.Glyph(SingleChevron(key)).Data;
    internal static bool HasGlyph(string key) => IconCatalog.FindGlyph(SingleChevron(key)) != null;

    internal static Geometry GeometryOf(string key)
    {
        Dictionary<string, Geometry> icons = Built.GetOrCreateValue(Dispatcher.CurrentDispatcher);
        if (icons.TryGetValue(key, out Geometry? geometry)) return geometry;
        string single = SingleChevron(key);
        if (IconCatalog.FindGlyph(single) is not { } definition)
        {
            IconCatalog.WarnUnknownRole(key, "workspace vector");
            return new StreamGeometry();
        }
        geometry = key == single ? Geometry.Parse(definition.Data) : RepeatChevron(GeometryOf(single), key);
        icons.Add(key, geometry);
        return geometry;
    }

    internal static Geometry SharedGeometry(string pathData)
    {
        Dictionary<string, Geometry> icons = Built.GetOrCreateValue(Dispatcher.CurrentDispatcher);
        if (!icons.TryGetValue(pathData, out Geometry? geometry))
            icons.Add(pathData, geometry = Geometry.Parse(pathData));
        return geometry;
    }

    internal static bool IsChevron(string? key) => key is ChevronDown or ChevronUp or ChevronLeft or ChevronRight
        or ChevronsDown or ChevronsUp or ChevronsLeft or ChevronsRight;

    private static string SingleChevron(string key) => key switch
    {
        ChevronsLeft => ChevronLeft,
        ChevronsRight => ChevronRight,
        ChevronsUp => ChevronUp,
        ChevronsDown => ChevronDown,
        _ => key
    };

    private static GeometryGroup RepeatChevron(Geometry direction, string key)
    {
        // The two strokes of a fast-navigation glyph are spaced equally about the same raster centre.
        bool horizontal = key is ChevronsLeft or ChevronsRight;
        double x = horizontal ? 3 : 0;
        double y = horizontal ? 0 : 3;
        Geometry leading = direction.Clone(), trailing = direction.Clone();
        leading.Transform = new TranslateTransform(-x, -y);
        trailing.Transform = new TranslateTransform(x, y);
        return new GeometryGroup { Children = { leading, trailing } };
    }

    internal static IconGlyph CreateChevron(string key = ChevronDown, bool compact = false) =>
        new() { Role = key, SlotSize = compact ? WorkspaceMetrics.ChevronCompact : WorkspaceMetrics.ChevronNormal };

    internal static IconGlyph CreateMenuChevron(TextBlock label)
    {
        IconGlyph chevron = CreateChevron(compact: !label.IsVisible);
        label.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty)
                chevron.SlotSize = label.IsVisible ? WorkspaceMetrics.ChevronNormal : WorkspaceMetrics.ChevronCompact;
        };
        return chevron;
    }

    internal static StackPanel WithMenuChevron(Control leading) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = WorkspaceMetrics.Space4,
        VerticalAlignment = VerticalAlignment.Center,
        Children = { leading, CreateChevron(compact: true) }
    };

    internal static Control WithFlyoutChevron(Control face, bool compact = false)
    {
        IconGlyph chevron = CreateChevron(compact: compact);
        Grid.SetColumn(chevron, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = compact ? WorkspaceMetrics.IconTextGapCompact : WorkspaceMetrics.IconTextGap,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { face, chevron }
        };
    }

    internal static IconGlyph Create(string key) => IsChevron(key) ? CreateChevron(key) : new()
    {
        Role = key,
        SlotSize = key == CloseSmall ? WorkspaceMetrics.IconSmall : WorkspaceMetrics.IconNormal
    };

    /// <summary>
    /// A new icon. Its stroke follows the foreground of the control that holds it (also while that control is disabled), unless
    /// <paramref name="inheritForeground"/> is false and the caller sets Stroke itself. <see cref="Path.Tag"/> carries the key,
    /// so a test or a refresh can tell which icon a button shows without comparing geometry.
    /// </summary>
    internal static Path CreatePath(string key, bool inheritForeground = true)
    {
        Path path = new();
        Attach(path, key, inheritForeground);
        return path;
    }

    /// <summary>Turns an existing <see cref="Path"/> (declared in XAML or built by the caller) into the icon <paramref name="key"/>.</summary>
    internal static void Attach(Path path, string key, bool inheritForeground = true)
    {
        path.Tag = key;
        path.IsHitTestVisible = false; // The style says so too; a control that holds the icon owns the input.
        if (!path.Classes.Contains(StyleClass)) path.Classes.Add(StyleClass);
        AutomationProperties.SetAccessibilityView(path, AccessibilityView.Raw);
        if (IconCatalog.FindGlyph(SingleChevron(key)) is not { } definition)
        {
            IconCatalog.WarnUnknownRole(key, "workspace vector");
            return;
        }
        if (definition.ExtraClass is { } extra && !path.Classes.Contains(extra)) path.Classes.Add(extra);
        if (inheritForeground)
        {
            path.Bind(Shape.StrokeProperty, path.GetObservable(TextElement.ForegroundProperty));
            if (key is StarFilled or HeartFilled) path.Bind(Shape.FillProperty, path.GetObservable(TextElement.ForegroundProperty));
        }
        // Built once the icon is shown: the geometry needs the render platform, a constructor or static initializer must not.
        IconRole.Follow(path, key, () => GeometryOf(key));
    }

    /// <summary>The key of the icon a button or content shows, or null when it shows something else.</summary>
    internal static string? KeyOf(object? content) => content switch
    {
        IconGlyph icon => icon.Tag as string,
        Path path => path.Tag as string,
        _ => null
    };

    internal static string? FeatherKeyOf(object? content) => KeyOf(content) switch
    {
        TagList => "panel-left",
        _ => null
    };

    /// <summary>
    /// Turns <paramref name="button"/> into an icon-only button of the square family: <see cref="SquareClass"/> (input-height square, no
    /// text), the icon as content, and the tooltip and accessible name the caller gives. The icon is never the only name.
    /// </summary>
    internal static void MakeSquare(Button button, string key, string name, string? tip = null, bool subtle = true)
    {
        // Calling it again (a language change) renames the button and keeps its icon.
        if (KeyOf(button.Content) != key) button.Content = Create(key);
        if (!button.Classes.Contains(SquareClass)) button.Classes.Add(SquareClass);
        if (subtle && !button.Classes.Contains("bar-flat") && !button.Classes.Contains("subtle")) button.Classes.Add("subtle");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, tip ?? name);
    }

    /// <summary>The icon-only square button class (WorkspaceStyles.axaml): the input height in both directions, centred icon.</summary>
    internal const string SquareClass = "icon-square";
}
