using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;

namespace MeowChan.Desktop.Commands;

internal sealed class MenuShortcutText : AvaloniaObject, IMultiValueConverter
{
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<MenuShortcutText, MenuItem, string?>("Text");

    public static string? GetText(MenuItem item) => item.GetValue(TextProperty);
    public static void SetText(MenuItem item, string? value) => item.SetValue(TextProperty, value);

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values[0] as string ?? (values[1] is KeyGesture gesture
            ? Format(gesture, EffectiveShortcutBindings.CurrentPlatform) : null);

    internal static string Format(KeyGesture gesture, ShortcutPlatform platform)
    {
        var modifiers = new List<string>(4);
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers.Add("Control");
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers.Add("Alt");
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers.Add("Shift");
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers.Add("Meta");
        return new ShortcutGesture(gesture.Key.ToString(), modifiers).Display(platform);
    }
}
