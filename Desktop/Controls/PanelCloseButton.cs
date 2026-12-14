using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal sealed class PanelCloseButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    internal const int Size = 28;

    public PanelCloseButton()
    {
        Width = Height = Size;
        MinWidth = MinHeight = 0;
        Padding = BorderThickness = default;
        Path icon = WorkspaceIcons.CreatePath(WorkspaceIcons.Close, inheritForeground: false);
        icon[!Shape.StrokeProperty] = new DynamicResourceExtension("Workspace.Muted");
        Content = icon;
        WorkspaceIcons.MakeSquare(this, WorkspaceIcons.Close, "", subtle: false);
        Classes.Add("panel-close");
    }

    internal PanelCloseButton(string name) : this() => Name = name;

    internal void SetOverlayInk(bool overlay)
    {
        if (Content is Path icon)
            icon[!Shape.StrokeProperty] = new DynamicResourceExtension(overlay ? "Workspace.OnMediaOverlayScrim" : "Workspace.Muted");
    }

    internal void LocalizeWithEscape(string label) => Localize(label,
        label + " · " + new ShortcutGesture("Escape", []).Display(EffectiveShortcutBindings.CurrentPlatform));

    internal void Localize(string label, string? tip = null)
    {
        tip ??= Texts.T("viewer.closeLayer", label);
        AutomationProperties.SetName(this, label);
        AutomationProperties.SetHelpText(this, tip);
        ToolTip.SetTip(this, tip);
    }
}
