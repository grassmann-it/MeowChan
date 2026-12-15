using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;

namespace MeowChan;

internal static class MediaToolbarLabels
{
    internal sealed class SidebarContent : IconLabel
    {
        internal SidebarContent() : base(new Border(), new TextBlock()) =>
            AutomationProperties.SetAccessibilityView(Label, AccessibilityView.Raw);

        internal void SetIcon(Control icon) => Icon = icon;

        internal void Apply(string text) => Text = text;
    }
}
