using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;

namespace MeowChan;

internal static class MediaToolbarLabels
{
    internal const double FilterLabelWidth = 760;
    internal const double SidebarLabelsWidth = 1280;

    internal static bool ShowsFilterLabel(double rowWidth) => !double.IsFinite(rowWidth) || rowWidth <= 0 || rowWidth >= FilterLabelWidth;
    internal static bool ShowsSidebarLabels(double rowWidth) => double.IsFinite(rowWidth) && rowWidth >= SidebarLabelsWidth;

    internal sealed class SidebarContent : IconLabel
    {
        internal SidebarContent() : base(new Border(), new TextBlock()) =>
            AutomationProperties.SetAccessibilityView(Label, AccessibilityView.Raw);

        internal void SetIcon(Control icon) => Icon = icon;

        internal void Apply(string text, bool textFirst)
        {
            TextFirst = textFirst;
            Text = text;
        }
    }
}
