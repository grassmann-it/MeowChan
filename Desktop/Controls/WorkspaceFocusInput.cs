using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace MeowChan.Desktop.Controls;

/// <summary>Input that caused a focus handoff across controls or popup roots on the desktop UI thread.</summary>
internal static class WorkspaceFocusInput
{
    private static bool _installed;
    internal static NavigationMethod Current { get; private set; }

    internal static bool IsKeyboard(NavigationMethod method) =>
        method is NavigationMethod.Tab or NavigationMethod.Directional;

    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        // See the input before a button, popup or shortcut consumes it. Programmatic
        // Focus calls do not change the modality of the gesture that caused them.
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, _) => Current = NavigationMethod.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, _) => Current = NavigationMethod.Tab,
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    internal static NavigationMethod ForTransfer(Control? focused) =>
        Current == NavigationMethod.Unspecified && focused?.Classes.Contains(":focus-visible") == true
            ? NavigationMethod.Tab : Current;
}
