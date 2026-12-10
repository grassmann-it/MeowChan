using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

internal readonly record struct ControlTextFitFinding(string HostKind, string HostName, string Text, string Reason);

// Layout check for P11: no visible TextBlock inside a button, tab or choice field (ComboBox) — and optionally
// empty search field placeholders — may collapse, trim or overflow its host bounds.
internal static class ControlTextFitCheck
{
    private const double Tolerance = 1;

    internal static IReadOnlyList<ControlTextFitFinding> Inspect(Visual root, bool includeSearchPlaceholders = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        List<ControlTextFitFinding> findings = [];
        Size rootSize = root is TopLevel top && top.ClientSize.Width > 0 && top.ClientSize.Height > 0
            ? top.ClientSize
            : root.Bounds.Size;
        Rect initialArea = new(rootSize);

        Visit(root, initialArea, insideScroll: false);
        return findings;

        void Visit(Visual visual, Rect visibleArea, bool insideScroll)
        {
            if (!visual.IsVisible || visual.Opacity <= 0) return;
            if (visual is Control styled && styled.Classes.Contains("visually-hidden")) return;

            if (visual is TextBlock text && !string.IsNullOrEmpty(text.Text)
                && text.Bounds.Width > 0 && text.Bounds.Height > 0
                && FindHost(text, root, includeSearchPlaceholders) is { } match)
            {
                CheckText(text, match.Kind, match.Host, match.Container, visibleArea, insideScroll);
            }

            Rect childArea = visibleArea;
            if ((visual.ClipToBounds || visual is ScrollContentPresenter) && InRoot(visual) is { } clipBounds)
                childArea = visibleArea.Intersect(clipBounds);
            if (visual.Clip is { } geometry && visual.TransformToVisual(root) is { } transform)
                childArea = childArea.Intersect(geometry.Bounds.TransformToAABB(transform));

            bool childScroll = insideScroll || visual is ScrollContentPresenter;
            if (childScroll && (childArea.Width <= 0 || childArea.Height <= 0)) return;
            foreach (Visual child in visual.GetVisualChildren())
                Visit(child, childArea, childScroll);
        }

        Rect? InRoot(Visual visual)
        {
            if (ReferenceEquals(visual, root)) return new Rect(visual.Bounds.Size);
            return visual.TransformToVisual(root) is { } transform
                ? new Rect(visual.Bounds.Size).TransformToAABB(transform)
                : null;
        }

        void CheckText(TextBlock text, string hostKind, Control host, Control container, Rect visibleArea, bool insideScroll)
        {
            if (InRoot(text) is not { } textRect || InRoot(host) is not { } hostRect || InRoot(container) is not { } containerRect)
                return;
            if (hostRect.Width <= 0 || hostRect.Height <= 0) return;
            if (insideScroll && !hostRect.Intersects(visibleArea)) return;

            TextLayout layout = text.TextLayout;
            string sample = NormalizeText(text.Text);
            if (layout.TextLines.Any(line => line.HasCollapsed))
            {
                findings.Add(new(hostKind, DescribeHost(host), sample, "Text collapsed/trimmed"));
                return;
            }

            double innerWidth = Math.Max(0, text.Bounds.Width - text.Padding.Left - text.Padding.Right);
            double innerHeight = Math.Max(0, text.Bounds.Height - text.Padding.Top - text.Padding.Bottom);
            double layoutWidth = layout.WidthIncludingTrailingWhitespace;
            if (layout.TextLines.Count > 0)
                layoutWidth = Math.Max(layoutWidth, layout.TextLines.Max(line => line.Width));
            double layoutHeight = layout.Height;

            if (layoutWidth > innerWidth + Tolerance)
            {
                findings.Add(new(hostKind, DescribeHost(host), sample,
                    string.Create(CultureInfo.InvariantCulture, $"Layout width {layoutWidth:0.#} exceeds TextBlock width {innerWidth:0.#}")));
                return;
            }

            if (layoutHeight > innerHeight + Tolerance)
            {
                findings.Add(new(hostKind, DescribeHost(host), sample,
                    string.Create(CultureInfo.InvariantCulture, $"Layout height {layoutHeight:0.#} exceeds TextBlock height {innerHeight:0.#}")));
                return;
            }

            double contentLeft = textRect.Left + text.Padding.Left;
            double contentRight = textRect.Right - text.Padding.Right;
            double contentWidth = Math.Max(0, contentRight - contentLeft);
            double paintedLeft;
            double paintedRight;
            if (text.TextAlignment == TextAlignment.Center)
            {
                double offset = Math.Max(0, (contentWidth - layoutWidth) / 2);
                paintedLeft = contentLeft + offset;
                paintedRight = paintedLeft + layoutWidth;
            }
            else if (text.TextAlignment == TextAlignment.Right)
            {
                paintedRight = contentRight;
                paintedLeft = paintedRight - layoutWidth;
            }
            else
            {
                paintedLeft = contentLeft;
                paintedRight = paintedLeft + layoutWidth;
            }

            double allowedLeft = Math.Max(Math.Max(containerRect.Left, hostRect.Left), visibleArea.Left);
            double allowedRight = Math.Min(Math.Min(containerRect.Right, hostRect.Right), visibleArea.Right);
            if (paintedLeft < allowedLeft - Tolerance || paintedRight > allowedRight + Tolerance)
            {
                findings.Add(new(hostKind, DescribeHost(host), sample,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Text [{paintedLeft:0.#}, {paintedRight:0.#}] clipped horizontally by [{allowedLeft:0.#}, {allowedRight:0.#}]")));
                return;
            }

            double paintedTop = textRect.Top + text.Padding.Top;
            double paintedBottom = paintedTop + layoutHeight;
            if (paintedTop < hostRect.Top - Tolerance || paintedBottom > hostRect.Bottom + Tolerance)
            {
                findings.Add(new(hostKind, DescribeHost(host), sample,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Text [{paintedTop:0.#}, {paintedBottom:0.#}] clipped vertically by [{hostRect.Top:0.#}, {hostRect.Bottom:0.#}]")));
            }
        }
    }

    private static (string Kind, Control Host, Control Container)? FindHost(TextBlock text, Visual root, bool includeSearchPlaceholders)
    {
        ContentPresenter? contentPresenter = null;
        ScrollContentPresenter? scrollPresenter = null;
        for (Visual? current = text.GetVisualParent(); current != null; current = current.GetVisualParent())
        {
            if (current is ContentPresenter cp) contentPresenter ??= cp;
            else if (current is ScrollContentPresenter scp) scrollPresenter ??= scp;
            else if (current is ComboBox combo)
                return ("ComboBox", combo, (Control?)contentPresenter ?? combo);
            else if (current is TabItem tab)
                return ("Tab", tab, (Control?)contentPresenter ?? tab);
            else if (current is ToggleButton toggle)
            {
                if (toggle is CheckBox or RadioButton) return null;
                if (IsTemplateChromeButton(toggle)) { if (ReferenceEquals(current, root)) break; continue; }
                if (IsSkippedButton(toggle)) return null;
                bool isTab = toggle.Classes.Contains("segment")
                    || toggle.Classes.Contains("bottom-dock-tab")
                    || AutomationProperties.GetControlTypeOverride(toggle) == AutomationControlType.TabItem;
                return (isTab ? "Tab" : "Button", toggle, (Control?)contentPresenter ?? toggle);
            }
            else if (current is Button button)
            {
                if (IsTemplateChromeButton(button)) { if (ReferenceEquals(current, root)) break; continue; }
                if (IsSkippedButton(button)) return null;
                return ("Button", button, (Control?)contentPresenter ?? button);
            }
            else if (includeSearchPlaceholders && current is SearchBox search)
            {
                if (string.IsNullOrEmpty(search.Text) && !string.IsNullOrEmpty(search.PlaceholderText)
                    && string.Equals(text.Text, search.PlaceholderText, StringComparison.Ordinal))
                    return ("SearchPlaceholder", search, (Control?)scrollPresenter ?? search);
                return null;
            }

            if (ReferenceEquals(current, root)) break;
        }
        return null;
    }

    private static bool IsTemplateChromeButton(Button button) =>
        button.TemplatedParent is ComboBox or ButtonSpinner or NumericUpDown;

    private static bool IsSkippedButton(Button button) =>
        button.Name == "SearchBoxClear"
        || button.Classes.Contains("icon-only")
        || button.Classes.Contains("icon-square")
        || button.Classes.Contains("command-icon")
        || button.Classes.Contains("rating-star")
        || button.Classes.Contains("favorite-star")
        || button.Classes.Contains("tile-favorite")
        || button.Classes.Contains("reader-reply-card");

    private static string DescribeHost(Control host)
    {
        string? name = host.Name ?? AutomationProperties.GetAutomationId(host);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        string? accessible = AutomationProperties.GetName(host);
        if (!string.IsNullOrWhiteSpace(accessible)) return host.GetType().Name + "[" + accessible + "]";
        return host.GetType().Name;
    }

    private static string NormalizeText(string? value) =>
        (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
}
