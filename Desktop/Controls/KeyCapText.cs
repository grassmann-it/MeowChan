using System.Collections.Generic;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A gesture as keycaps, with one cap per key and a plus sign between simultaneous keys.
/// The accessible name follows the platform's plain gesture format.
/// </summary>
public sealed class KeyCapText : StackPanel
{
    public const string CapClass = "keycap";
    private TextBlock[] _caps = [];

    public KeyCapText(ShortcutGesture gesture, ShortcutPlatform platform)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        VerticalAlignment = VerticalAlignment.Center;
        Gesture = gesture;
        Platform = platform;
        Refresh();
    }

    public ShortcutGesture Gesture { get; }
    public ShortcutPlatform Platform { get; }

    /// <summary>The texts of the caps (a gesture whose saved key is invalid shows its raw parts).</summary>
    public static IReadOnlyList<string> Parts(ShortcutGesture gesture, ShortcutPlatform platform)
    {
        try { return gesture.DisplayParts(platform); }
        catch (System.FormatException) { return [.. gesture.Modifiers, gesture.Key]; }
    }

    internal static TextBlock Separator(string text) => new()
    {
        Text = text,
        Classes = { "workspace-meta" },
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
        [AutomationProperties.AccessibilityViewProperty] = AccessibilityView.Raw
    };

    /// <summary>Relabels the caps in place (language change: Strg/Ctrl); the caps themselves stay the same controls.</summary>
    public void Refresh()
    {
        IReadOnlyList<string> parts = Parts(Gesture, Platform);
        if (_caps.Length != parts.Count)
        {
            Children.Clear();
            _caps = new TextBlock[parts.Count];
            for (int i = 0; i < _caps.Length; i++)
            {
                if (i > 0) Children.Add(Separator("+"));
                _caps[i] = new TextBlock();
                Children.Add(new Border { Classes = { CapClass }, Child = _caps[i] });
            }
        }
        for (int i = 0; i < _caps.Length; i++) _caps[i].Text = parts[i];
        AutomationProperties.SetName(this, Platform == ShortcutPlatform.MacOS ? string.Concat(parts) : string.Join("+", parts));
    }
}
