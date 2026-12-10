using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Optional footer note shown once at the bottom of a ComboBox popup.</summary>
internal sealed class ComboBoxPopup : AvaloniaObject
{
    public static readonly AttachedProperty<string?> FooterTextProperty =
        AvaloniaProperty.RegisterAttached<ComboBoxPopup, ComboBox, string?>("FooterText");

    public static string? GetFooterText(ComboBox control) => control.GetValue(FooterTextProperty);
    public static void SetFooterText(ComboBox control, string? value) => control.SetValue(FooterTextProperty, value);
}
