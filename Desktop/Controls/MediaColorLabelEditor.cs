using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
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
    private readonly Ellipse _swatch = CreateSwatch();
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
        Height = WorkspaceMetrics.InputHeight;
        MaxWidth = 200;
        HorizontalAlignment = HorizontalAlignment.Left;
        Focusable = IsTabStop = true;
        Padding = new Thickness(WorkspaceMetrics.Space8, 0);
        var chevron = WorkspaceIcons.CreateChevron();
        chevron.Margin = new Thickness(WorkspaceIcons.ChevronGap, 0, 0, 0);
        _swatch.Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0);
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _swatch, _caption, chevron }
        };
        Flyout = _menu;
        _menu.Opened += (_, _) => WorkspaceIcons.SetChevronExpanded(chevron, true);
        _menu.Closed += (_, _) => WorkspaceIcons.SetChevronExpanded(chevron, false);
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
        // The swatch colours are resolved once in code: a palette apply looks again while the editor is in the tree, a theme
        // variant change in OnThemeChanged.
        ThemeRuntime.FollowApplied(this, RefreshSwatches);
        IsVisible = false;
    }

    private static Ellipse CreateSwatch() => new()
    {
        Width = WorkspaceMetrics.Space8,
        Height = WorkspaceMetrics.Space8,
        VerticalAlignment = VerticalAlignment.Center,
        StrokeThickness = 1,
        [!Shape.StrokeProperty] = new DynamicResourceExtension("Workspace.ControlBorder")
    };

    // Fills the editor's swatch and every menu swatch with its label colour as the resources resolve it now.
    private void RefreshSwatches()
    {
        if (_color != null) _swatch.Fill = new SolidColorBrush(MediaLabelText.Of(this, _color));
        foreach (var (color, item) in _choices)
        {
            if (color != null && item.Icon is Ellipse ellipse)
                ellipse.Fill = new SolidColorBrush(MediaLabelText.Of(this, color));
        }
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
        string label = Texts.T("media.rating.accessibleValue", title, value);
        AutomationProperties.SetName(this, label);
        AutomationProperties.SetHelpText(this, TargetName);
        ToolTip.SetTip(this, TargetName == null ? label : label + "\n" + TargetName);
        foreach (var (color, item) in _choices)
        {
            item.Header = CommandCatalog.Label(color == null ? "media.label.clear" : MediaLabelText.CommandId(color));
            // The swatch gets its colour from RefreshSwatches below; clearing the label keeps the catalog icon.
            if (item.Icon == null && this.IsAttachedToVisualTree())
                item.Icon = color != null ? CreateSwatch() : CommandBindings.Icon("media.label.clear");
        }
        RefreshSwatches();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => RefreshSwatches();
}
