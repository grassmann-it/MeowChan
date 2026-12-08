using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace MeowChan.DesktopTests;

internal static class PopupContentAssertions
{
    internal static Control Opened<T>(TopLevel window, Control anchor) where T : Control
    {
        ContextGestures.Settle(window);
        Popup popup = Assert.Single(Popups(window.OpenedPopups),
            popup => popup.IsOpen && ReferenceEquals(popup.PlacementTarget, anchor) && popup.Child is T
                && (typeof(T) == typeof(ToolTip) || popup.Child is not ToolTip));
        return Rendered(popup, AutomationProperties.GetAutomationId(anchor) ?? anchor.Name ?? anchor.GetType().Name);
    }

    internal static Control Rendered(Popup popup, string name)
    {
        Assert.True(popup.IsOpen, $"Expected an open popup for {name}.");
        return Rendered(Assert.IsAssignableFrom<Control>(popup.Child), name);
    }

    internal static Control Rendered(Control content, string name)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(content));
        ContextGestures.Settle(root);
        Assert.True(content.DesiredSize.Width > 16 && content.DesiredSize.Height > 16,
            $"{name} measured {content.DesiredSize}.");
        Assert.True(Visible(content, root, minimum: 16), $"{name} was arranged at {content.Bounds}.");
        Assert.True(content.GetSelfAndVisualDescendants().OfType<Control>().Any(control =>
            (control is TextBlock { Text: { } text } && !string.IsNullOrWhiteSpace(text)
                || (control is Button or MenuItem or ComboBoxItem or ListBoxItem or TextBox or RangeBase)
                    && control.Focusable && control.IsEffectivelyEnabled && control.IsHitTestVisible)
            && Visible(control, root, minimum: 4)), $"{name} has no visible text or interactive content.");
        return content;
    }

    internal static void ContainsText(Control content, string text)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(content));
        Assert.Contains(content.GetSelfAndVisualDescendants().OfType<TextBlock>(),
            label => label.Text == text && Visible(label, root, minimum: 4));
    }

    private static bool Visible(Visual visual, TopLevel root, double minimum)
    {
        Rect bounds = VisibleBounds(visual, root);
        return bounds.Width > minimum && bounds.Height > minimum;
    }

    internal static Rect VisibleBounds(Visual visual, TopLevel root)
    {
        if (!visual.IsEffectivelyVisible || visual.TranslatePoint(default, root) is not { } origin) return default;
        Rect bounds = new Rect(origin, visual.Bounds.Size).Intersect(new Rect(root.ClientSize));
        foreach (Visual ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor.Opacity == 0) return default;
            if ((ancestor.ClipToBounds || ancestor is ScrollContentPresenter) && ancestor.TranslatePoint(default, root) is { } clip)
                bounds = bounds.Intersect(new Rect(clip, ancestor.Bounds.Size));
        }
        return bounds;
    }

    private static IEnumerable<Popup> Popups(IEnumerable<Popup> popups)
    {
        foreach (Popup popup in popups)
        {
            yield return popup;
            foreach (Popup nested in Popups(popup.OpenedPopups)) yield return nested;
        }
    }
}
