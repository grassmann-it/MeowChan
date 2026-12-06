using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MeowChan;

internal static class MediaToolbarLabels
{
    internal sealed class SidebarContent : Grid
    {
        private readonly ContentControl _icon = new();
        private readonly TextBlock _label = new()
        {
            VerticalAlignment = VerticalAlignment.Center
        };

        internal SidebarContent()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto");
            VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(_label, AccessibilityView.Raw);
            Children.Add(_icon);
            Children.Add(_label);
        }

        internal void SetIcon(Control icon) => _icon.Content = icon;

        internal Control? Icon => _icon.Content as Control;

        internal void Apply(string text, bool textFirst)
        {
            SetColumn(_icon, textFirst ? 1 : 0);
            SetColumn(_label, textFirst ? 0 : 1);
            _label.Margin = textFirst ? new Thickness(0, 0, 8, 0) : new Thickness(8, 0, 0, 0);
            _label.Text = text;

        }
    }
}
