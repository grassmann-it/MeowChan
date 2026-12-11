using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Selectable catalog or file details for the current dialog result.</summary>
internal sealed class DialogMediaDetails : Expander
{
    private readonly SelectableTextBlock _text;

    protected override System.Type StyleKeyOverride => typeof(Expander);

    internal DialogMediaDetails(string name)
    {
        Name = name + "Toggle";
        _text = new()
        {
            Name = name, Focusable = true, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta", "tnum" }
        };
        AutomationProperties.SetLabeledBy(_text, this);
        ScrollViewer content = new()
        {
            Content = _text, MaxHeight = 100, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        content[!IsVisibleProperty] = this[!IsExpandedProperty];
        Content = content;
        IsVisible = false;
    }

    internal void Present(string? details, string? fileName)
    {
        string label = Texts.T("action.details");
        Header = label;
        AutomationProperties.SetName(this, fileName == null ? label : label + " · " + fileName);
        if (details == null) IsExpanded = false;
        _text.Text = details;
        IsVisible = details != null;
    }
}
