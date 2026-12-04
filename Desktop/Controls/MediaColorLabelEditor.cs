using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Ratings;

namespace MeowChan.Desktop.Controls;

/// <summary>A color label for the medium shown by the Media page's preview.</summary>
internal sealed class MediaColorLabelEditor : Button
{
    private readonly MenuFlyout _menu = new();
    private readonly List<(string? Color, MenuItem Item)> _choices = new();
    private readonly TextBlock _caption = new()
    {
        Classes = { "panel-action-label" },
        MaxWidth = 144,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Avalonia.Controls.Shapes.Ellipse _swatch = new() { Width = 8, Height = 8 };
    private Func<bool>? _available;
    private Func<string?, Task>? _write;
    private string? _color;
    private bool _known;
    private Func<bool>? _openedAvailable;
    private Func<string?, Task>? _openedWrite;

    protected override Type StyleKeyOverride => typeof(Button);

    internal string? TargetName { get; init; }

    internal MediaColorLabelEditor(string name = "MediaPanelColorLabel")
    {
        Name = name;
        AutomationProperties.SetAutomationId(this, Name);
        Classes.Add("panel-action");
        Height = 32;
        MaxWidth = 200;
        HorizontalAlignment = HorizontalAlignment.Left;
        Focusable = IsTabStop = true;
        Padding = new Thickness(8, 0);
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _swatch, _caption, CommandBindings.IconFromKey("chevron-down", 12) }
        };
        Flyout = _menu;
        ToolTip.SetShowOnDisabled(this, true);
        foreach (string color in MediaLabelColors.All) AddChoice(color, char.ToUpperInvariant(color[0]) + color[1..]);
        AddChoice(null, "Clear");
        _menu.Opening += (_, e) =>
        {
            _openedAvailable = _available;
            _openedWrite = _write;
            if (_openedAvailable?.Invoke() != true || _openedWrite == null)
            {
                if (e is CancelEventArgs opening) opening.Cancel = true;
                return;
            }
            foreach (var (color, item) in _choices)
            {
                item.IsChecked = color != null && color == _color;
                item.IsEnabled = color != null || _color != null;
            }
        };
        AttachedToVisualTree += (_, _) => { Refresh(); Localize(); };
        IsVisible = false;
    }

    private void AddChoice(string? color, string suffix)
    {
        MenuItem item = new() { Name = Name + suffix };
        if (color != null)
        {
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = Name;
        }
        AutomationProperties.SetAutomationId(item, item.Name);
        item.Click += (_, _) =>
        {
            // The open menu keeps the old guard even if the panel is rebound before this click.
            if (_openedAvailable?.Invoke() == true && _openedWrite is { } write && color != _color)
                OpenActions.Start(() => write(color), "media.label");
        };
        _choices.Add((color, item));
        _menu.Items.Add(item);
    }

    internal void Configure(Func<bool>? available, bool known, string? color, Func<string?, Task>? write)
    {
        _available = available;
        _write = write;
        _color = color;
        _known = known;
        IsVisible = available != null;
        Refresh();
        Localize();
    }

    internal void InvalidateTarget()
    {
        DismissMenu();
        IsEnabled = false;
    }

    internal void Refresh()
    {
        IsEnabled = _available?.Invoke() == true && _write != null;
        if (!IsEnabled || _menu.IsOpen && _openedAvailable?.Invoke() != true) DismissMenu();
    }

    private void DismissMenu()
    {
        _openedAvailable = null;
        _openedWrite = null;
        _menu.Hide();
    }

    private void Localize()
    {
        string title = Texts.T("media.filter.label");
        string value = !_known ? MediaRatingText.LocalizedUnavailable
            : _color == null ? Texts.T("media.label.none") : MediaLabelText.Name(_color);
        _caption.Text = value;
        _swatch.IsVisible = _known && _color != null;
        if (_color != null) _swatch.Fill = new SolidColorBrush(MediaLabelText.Of(this, _color));
        string label = Texts.T("media.rating.accessibleValue", title, value);
        AutomationProperties.SetName(this, label);
        AutomationProperties.SetHelpText(this, TargetName);
        ToolTip.SetTip(this, TargetName == null ? label : label + "\n" + TargetName);
        foreach (var (color, item) in _choices)
        {
            item.Header = CommandCatalog.Label(color == null ? "media.label.clear" : MediaLabelText.CommandId(color));
            if (item.Icon == null && this.IsAttachedToVisualTree())
            {
                item.Icon = color != null
                    ? new Avalonia.Controls.Shapes.Ellipse
                    {
                        Width = 8, Height = 8, Fill = new SolidColorBrush(MediaLabelText.Of(this, color))
                    }
                    : CommandBindings.Icon("media.label.clear");
            }
        }
    }
}
