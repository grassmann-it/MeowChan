using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MeowChan;

internal static class MediaToolbarLabels
{
    internal sealed class SidebarContent : Grid
    {
        private readonly ContentControl _icon = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _label = new()
        {
            VerticalAlignment = VerticalAlignment.Center
        };

        internal SidebarContent()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto");
            VerticalAlignment = VerticalAlignment.Center;
            this[!ColumnSpacingProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Layout.Space.IconText");
            SetColumn(_label, 1);
            AutomationProperties.SetAccessibilityView(_label, AccessibilityView.Raw);
            Children.Add(_icon);
            Children.Add(_label);
        }

        internal void SetIcon(Control icon) => _icon.Content = icon;

        internal Control? Icon => _icon.Content as Control;

        internal void Apply(string text) => _label.Text = text;
    }
}
