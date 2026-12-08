using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

internal static class VisualClipGuard
{
    // Layout rounding may land neighboring edges on different device pixels.
    private const double Tolerance = 1;

    internal readonly record struct Finding(string Path, string Kind, double? Excess);

    internal static void Inspect(TopLevel window, Action<Finding> report)
    {
        Visit(window, new Rect(window.ClientSize), insideScrollContent: false);

        void Visit(Visual visual, Rect visibleArea, bool insideScrollContent)
        {
            if (!Shown(visual)) return;

            bool scrollViewport = visual is ScrollContentPresenter;
            if (visual is Control button && ToolbarMinimumWidth(button) is > 0 and var minimumWidth)
            {
                double deficit = Math.Max(minimumWidth - button.Bounds.Width, WorkspaceMetrics.InputHeight - button.Bounds.Height);
                if (deficit > Tolerance) report(new(Path(button), "Werkzeugleistenbutton unter Mindestmaß", deficit));
            }
            if (visual is Control control && IsSubject(control) && InWindow(control) is { } bounds)
            {
                if (!insideScrollContent) CheckBounds(control, bounds, visibleArea);
                if (control is TextBlock text && bounds.Intersects(visibleArea)
                    && text.TextLayout.TextLines.Any(line => line.HasCollapsed) && !HasToolTip(text))
                    report(new(Path(text), "Ellipsis ohne Tooltip", null));
            }

            Rect childArea = visibleArea;
            if ((visual.ClipToBounds || scrollViewport || visual is ActionToolBar) && InWindow(visual) is { } clipBounds)
                childArea = visibleArea.Intersect(clipBounds);
            if (visual.Clip is { } geometry && visual.TransformToVisual(window) is { } transform)
                childArea = childArea.Intersect(geometry.Bounds.TransformToAABB(transform));

            if (insideScrollContent && (childArea.Width == 0 || childArea.Height == 0)) return;
            if (visual is ActionToolBar { DirectHost: { } direct, More: { } more })
                CheckSiblings(direct.Children.Append(more), childArea, insideScrollContent);
            else if (IsStrip(visual) && visual is not ActionToolBarPanel)
                CheckSiblings(visual.GetVisualChildren().OfType<Control>(), childArea, insideScrollContent);
            foreach (Visual child in visual.GetVisualChildren())
                Visit(child, childArea, insideScrollContent || scrollViewport);
        }

        Rect? InWindow(Visual visual) => visual.TransformToVisual(window) is { } transform
            ? new Rect(visual.Bounds.Size).TransformToAABB(transform) : null;

        void CheckBounds(Control control, Rect bounds, Rect clip)
        {
            double excess = Math.Max(Math.Max(clip.Left - bounds.Left, bounds.Right - clip.Right),
                Math.Max(clip.Top - bounds.Top, bounds.Bottom - clip.Bottom));
            if (excess > Tolerance) report(new(Path(control), "Clip", excess));
        }

        void CheckSiblings(IEnumerable<Control> children, Rect visibleArea, bool insideScrollContent)
        {
            List<(Control Item, Rect Bounds)> previous = [];
            foreach (Control child in children)
            {
                if (!Shown(child) || (!IsSubject(child) && child is not (Panel or Decorator or HeaderBar or ItemsControl))
                    || InWindow(child) is not { } bounds) continue;
                if (insideScrollContent) bounds = bounds.Intersect(visibleArea);
                if (bounds.Width <= Tolerance || bounds.Height <= Tolerance) continue;
                foreach (var (other, otherBounds) in previous)
                {
                    Rect overlap = bounds.Intersect(otherBounds);
                    if (overlap.Width <= Tolerance || overlap.Height <= Tolerance) continue;
                    report(new(Path(child) + " ↔ " + Part(other), "Überlappung", Math.Min(overlap.Width, overlap.Height)));
                }
                previous.Add((child, bounds));
            }
        }
    }

    private static bool Shown(Visual visual) => visual.IsVisible && visual.Opacity > 0;

    private static double ToolbarMinimumWidth(Control control)
    {
        if (control.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass)) return 0;
        if (control is SplitButton split)
            return WorkspaceMetrics.InputHeight + (split.Flyout == null ? 0 : WorkspaceMetrics.SplitMenuWidth);
        if (control is not Button button) return 0;
        // The text field measures its own clear affordance. It still goes through the clipping checks.
        if (button.Name == "SearchBoxClear" && button.GetVisualAncestors().OfType<SearchBox>().Any()) return 0;
        if (button.TemplatedParent is SplitButton owner)
            return owner.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass) ? 0
                : button.Name == "PART_SecondaryButton" ? WorkspaceMetrics.SplitMenuWidth : WorkspaceMetrics.InputHeight;

        bool toolbar = button.GetVisualParent() is ActionToolBarPanel or SidebarToggleGroup
            || button.TemplatedParent is ActionToolBar
            || button.Classes.Contains("gallery-toolbar-action") || button.Classes.Contains("split-main") || button.Classes.Contains("split-menu")
            || button.Classes.Contains("bar-icons-only") || button.Classes.Contains("bar-label-compact")
            || button is DropDownButton
            || button.GetVisualAncestors().Any(ancestor => ancestor is TaggingControlRow or TaggingHeader
                || ancestor.Name is "MediaSelectionRow" or "BooruPageToolbar");
        if (!toolbar) return 0;
        bool compactMenu = button.GetVisualDescendants().Any(visual =>
            visual is IconGlyph { Name: "PART_FlyoutChevron", IsVisible: true, SlotSize: WorkspaceMetrics.ChevronCompact }
            || visual is IconLabel { ReserveCompactMenuSlots: true } label && label.Children.Count > 2 && !label.Label.IsVisible
                && label.Children[2] is IconGlyph { IsVisible: true, Role: WorkspaceIcons.ChevronDown or WorkspaceIcons.ChevronUp });
        return WorkspaceMetrics.InputHeight + (compactMenu ? WorkspaceMetrics.ChevronCompact : 0);
    }

    private static bool IsSubject(Control control) => control.Bounds.Width > 0 && control.Bounds.Height > 0
        && (control is TextBlock text ? !string.IsNullOrEmpty(text.Text) || text.Inlines?.Count > 0
            : control is Button or MenuItem or TabItem or Label || control.Focusable);

    // Grids and overlays use intersecting cells intentionally. These panels lay out adjacent siblings.
    private static bool IsStrip(Visual visual) => visual is PageHeader or HeaderBar or WrapPanel or ILabelFitHost or ShrinkRowPanel
        or TaggingHeader or TaggingControlRow or ReaderHeaderDetails
        or StackPanel { Orientation: Orientation.Horizontal };

    private static bool HasToolTip(TextBlock text)
    {
        for (Visual? visual = text; visual != null; visual = visual.GetVisualParent())
        {
            if (visual is Control control && ToolTip.GetTip(control) is { } tip
                && (tip is not string value || !string.IsNullOrWhiteSpace(value))) return true;
            if (visual is Button or Label or TabItem or MenuItem or ScrollContentPresenter) break;
            if (visual != text && IsStrip(visual) && visual.TemplatedParent is not Button) break;
        }
        return false;
    }

    private static string Path(Visual visual) => string.Join("/", visual.GetSelfAndVisualAncestors().Reverse().Select(Part));

    private static string Part(Visual visual)
    {
        string? name = visual.Name ?? AutomationProperties.GetAutomationId(visual);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        string? label = visual switch { TextBlock text => text.Text, ContentControl { Content: string value } => value, _ => null };
        if (string.IsNullOrWhiteSpace(label)) return visual.GetType().Name;
        label = label.Replace('\r', ' ').Replace('\n', ' ').Replace("|", "\\|");
        return visual.GetType().Name + "[" + (label.Length > 60 ? label[..60] + "…" : label) + "]";
    }

    internal static string TableRow(string page, string state, int width, string language, Finding finding) =>
        $"| {page} | {state} | {width} | {language} | {finding.Path} | {finding.Kind} | {finding.Excess?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—"} |";
}
