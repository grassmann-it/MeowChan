using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>A two-segment choice that can show icons and labels together.</summary>
internal sealed class TwoWayToggle() : WorkspaceSegments(2)
{
    /// <summary>Sets what the two buttons say and explain (the tooltip is also their help text).</summary>
    internal void SetItems(string first, string second, string? firstHint = null, string? secondHint = null)
    {
        Describe(First, first, firstHint);
        Describe(Second, second, secondHint);
    }

    /// <summary>
    /// As <see cref="SetItems"/> with a catalog icon (<c>list</c>, <c>grid</c>) instead of a word on each button: the name and the hint are
    /// the buttons' accessible name, tooltip and help text, so nothing depends on the picture. The icons are created once the buttons are
    /// shown (they need the platform's asset loader).
    /// </summary>
    internal void SetIconItems(string firstIcon, string first, string? firstHint, string secondIcon, string second, string? secondHint)
    {
        Describe(First, first, firstHint, firstIcon);
        Describe(Second, second, secondHint, secondIcon);
    }

    internal void SetLabeledIconItems(string firstIcon, string first, string firstHint, string secondIcon, string second, string secondHint)
    {
        DescribeLabeledIcon(First, firstIcon, first, firstHint);
        DescribeLabeledIcon(Second, secondIcon, second, secondHint);
    }

    internal bool SetLabelsVisible(bool visible)
    {
        if (First.Content is not StackPanel first || Second.Content is not StackPanel second
            || first.Children[1].IsVisible == visible) return false;
        first.Children[1].IsVisible = second.Children[1].IsVisible = visible;
        return true;
    }

    private static void DescribeLabeledIcon(ToggleButton button, string icon, string text, string hint)
    {
        if (button.Content is not StackPanel content)
        {
            content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                [!StackPanel.SpacingProperty] = new DynamicResourceExtension("Workspace.Layout.Space.IconText"),
                Children =
                {
                    new ContentControl { VerticalAlignment = VerticalAlignment.Center, Focusable = false },
                    new TextBlock { VerticalAlignment = VerticalAlignment.Center }
                }
            };
            AutomationProperties.SetAccessibilityView(content, AccessibilityView.Raw);
            button.Content = content;
        }
        button.Tag = icon;
        ((TextBlock)content.Children[1]).Text = text;
        if (button.IsAttachedToVisualTree()) ShowIcon(button);
        DescribeAccessibility(button, text, hint);
    }
}
