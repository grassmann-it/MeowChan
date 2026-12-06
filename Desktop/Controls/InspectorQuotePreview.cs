using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// MR-05: the small card that shows a quoted post while the pointer rests on a <c>&gt;&gt;N</c> in an opened details post. It only reads (it never takes
/// the pointer), so leaving the reference closes it. Text only: the compact quoted post inside the reply is where media is shown.
/// </summary>
internal sealed class InspectorQuotePreview
{
    private const double MaxCardWidth = 320;
    private readonly TextBlock _header = new() { Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _body = new() { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };

    internal InspectorQuotePreview()
    {
        _header.Classes.Add("tnum");
        Border card = new()
        {
            Classes = { "workspace-overlay" }, MaxWidth = MaxCardWidth,
            Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8), IsHitTestVisible = false,
            Child = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _header, _body } }
        };
        card[!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Elevation.E4.Shadow");
        Popup = new Popup
        {
            Placement = PlacementMode.Top,
            VerticalOffset = -WorkspaceMetrics.Space4,
            IsLightDismissEnabled = false,
            Child = card
        };
    }

    /// <summary>The popup; its owner adds it to its own tree so styles and theme resources reach the card.</summary>
    internal Popup Popup { get; }

    internal bool IsOpen => Popup.IsOpen;

    /// <summary>Shows the card above <paramref name="area"/> (the reference's rectangle inside <paramref name="target"/>).</summary>
    internal void Show(Control target, Rect area, string header, string body)
    {
        _header.Text = header;
        _body.Text = body;
        _body.IsVisible = body.Length > 0;
        AutomationProperties.SetName(Popup, body.Length > 0 ? header + ": " + body : header);
        Popup.PlacementTarget = target;
        Popup.PlacementRect = area.Width > 0 ? area : null;
        Popup.IsOpen = true;
    }

    internal void Hide()
    {
        if (Popup.IsOpen) Popup.IsOpen = false;
    }
}
