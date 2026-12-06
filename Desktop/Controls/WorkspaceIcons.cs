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
    internal const string ChevronUp = "chevron-up";
    internal const string ChevronDown = "chevron-down";
    internal const string ChevronRight = "chevron-right";
    internal const int ChevronSize = 12;
    internal const int ChevronGap = 6;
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

    internal static string DataOf(string key) => IconCatalog.Glyph(key).Data;

    internal static Geometry GeometryOf(string key)
    {
        Dictionary<string, Geometry> icons = Built.GetOrCreateValue(Dispatcher.CurrentDispatcher);
        if (!icons.TryGetValue(key, out Geometry? geometry)) icons.Add(key, geometry = Geometry.Parse(DataOf(key)));
        return geometry;
    }

    internal static Path CreateChevron(bool pointsRight = false)
    {
        Path icon = new();
        AttachChevron(icon, pointsRight ? ChevronRight : ChevronDown);
        icon[!Shape.StrokeProperty] = new DynamicResourceExtension("Workspace.Muted");
        return icon;
    }

    internal static void AttachChevron(Path path, string key)
    {
        Attach(path, key, inheritForeground: false);
        path.Width = path.Height = ChevronSize;
        path.HorizontalAlignment = HorizontalAlignment.Center;
        path.VerticalAlignment = VerticalAlignment.Center;
        path.RenderTransformOrigin = RelativePoint.Center;
        path.UseLayoutRounding = false;
        path.Stretch = Stretch.None;
        path.StrokeThickness = 1.5;
        path.StrokeLineCap = PenLineCap.Round;
        path.StrokeJoin = PenLineJoin.Round;
        path.Classes.Add("affordance-chevron");
        if (key == ChevronDown) path.Classes.Add("menu-chevron");
    }

    private static readonly TransformOperations HalfTurn = TransformOperations.Parse("rotate(180deg)");
    private static readonly TransformOperations QuarterTurn = TransformOperations.Parse("rotate(90deg)");

    internal static void SetChevronExpanded(Path chevron, bool expanded) =>
        chevron.RenderTransform = !expanded ? null : KeyOf(chevron) == ChevronRight ? QuarterTurn : HalfTurn;

    /// <summary>
    /// A new icon. Its stroke follows the foreground of the control that holds it (also while that control is disabled), unless
    /// <paramref name="inheritForeground"/> is false and the caller sets Stroke itself. <see cref="Path.Tag"/> carries the key,
    /// so a test or a refresh can tell which icon a button shows without comparing geometry.
    /// </summary>
    internal static Path Create(string key, bool inheritForeground = true)
    {
        Path path = new();
        Attach(path, key, inheritForeground);
        return path;
    }

    /// <summary>Turns an existing <see cref="Path"/> (declared in XAML or built by the caller) into the icon <paramref name="key"/>.</summary>
    internal static void Attach(Path path, string key, bool inheritForeground = true)
    {
        IconCatalog.Definition definition = IconCatalog.Glyph(key);
        path.Tag = key;
        path.IsHitTestVisible = false; // The style says so too; a control that holds the icon owns the input.
        if (!path.Classes.Contains(StyleClass)) path.Classes.Add(StyleClass);
        if (definition.ExtraClass is { } extra && !path.Classes.Contains(extra)) path.Classes.Add(extra);
        AutomationProperties.SetAccessibilityView(path, AccessibilityView.Raw);
        if (inheritForeground)
        {
            path.Bind(Shape.StrokeProperty, path.GetObservable(TextElement.ForegroundProperty));
            if (key is StarFilled or HeartFilled) path.Bind(Shape.FillProperty, path.GetObservable(TextElement.ForegroundProperty));
        }
        // Built once the icon is shown: the geometry needs the render platform, a constructor or static initializer must not.
        IconRole.Follow(path, key, () => GeometryOf(key));
    }

    /// <summary>The key of the icon a button or content shows, or null when it shows something else.</summary>
    internal static string? KeyOf(object? content) => (content as Path)?.Tag as string;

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
