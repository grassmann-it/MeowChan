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
using Avalonia.Threading;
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
    private readonly List<(string? Color, MenuItem Item, TextBlock? Label, Ellipse? Swatch)> _choices = new();
    private readonly TextBlock _caption = new()
    {
        Classes = { "panel-action-label" },
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Ellipse _swatch = CreateSwatch(bindStroke: false);
    private IDisposable? _swatchStrokeBinding;
    private readonly IconLabel _label;
    private Func<bool>? _available;
    private Func<string?, Task>? _write;
    private string? _color;
    private bool _known;
    private bool _dotOnly;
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
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Focusable = IsTabStop = true;
        Padding = new Thickness(WorkspaceMetrics.Space8, 0);
        var chevron = WorkspaceIcons.CreateChevron();
        Content = _label = new IconLabel(_swatch, _caption, trailingIcon: chevron) { SlotThenCenter = true };
        _caption.TextAlignment = TextAlignment.Left;
        SetOverlayInk(false);
        Flyout = _menu;
        _menu.Opened += (_, _) => chevron.Role = WorkspaceIcons.ChevronUp;
        _menu.Closed += (_, _) => chevron.Role = WorkspaceIcons.ChevronDown;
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
            foreach (var (color, item, _, _) in _choices)
            {
                item.IsChecked = color != null && color == _color;
                item.IsEnabled = color != null || _color != null;
            }
        };
        // The swatch colours are resolved once in code: a palette apply looks again while the editor is in the tree, a theme
        // variant change in OnThemeChanged.
        ThemeRuntime.FollowApplied(this, RefreshSwatches);
        IsVisible = false;
    }

    internal void SetOverlayInk(bool overlay)
    {
        _swatchStrokeBinding?.Dispose();
        _swatchStrokeBinding = _swatch.Bind(Shape.StrokeProperty,
            _swatch.GetResourceObservable(overlay ? "Workspace.OnMediaOverlayScrim" : "Workspace.DividerStrong"));
    }

    private static Ellipse CreateSwatch(bool bindStroke = true)
    {
        Ellipse swatch = new()
        {
            Width = WorkspaceMetrics.Space8,
            Height = WorkspaceMetrics.Space8,
            VerticalAlignment = VerticalAlignment.Center,
            StrokeThickness = 1
        };
        if (bindStroke) swatch[!Shape.StrokeProperty] = new DynamicResourceExtension("Workspace.DividerStrong");
        return swatch;
    }

    // Fills the editor's swatch and every menu swatch with its label colour as the resources resolve it now.
    private void RefreshSwatches()
    {
        // A flyout builds its choices before it is attached to the window's theme.
        if (_dockChoices != null)
            for (int i = 0; i < _choices.Count; i++)
                if (_choices[i].Color is { } colorKey && _dockChoices.Children[i] is ContentControl { Content: Ellipse dot })
                    dot.Fill = MediaLabelText.Brush(this, colorKey);
        _swatch.Fill = _color == null ? Brushes.Transparent : MediaLabelText.Brush(this, _color);
        foreach (var (color, _, _, swatch) in _choices)
        {
            if (color != null && swatch != null)
                swatch.Fill = new SolidColorBrush(MediaLabelText.Of(this, color));
        }
    }

    private void AddChoice(string? color, string suffix)
    {
        MenuItem item = new() { Name = Name + suffix };
        if (color == null) item.Icon = CommandBindings.NamedIcon("x");
        TextBlock? label = null;
        Ellipse? swatch = null;
        if (color != null)
        {
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = Name;
            label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            swatch = CreateSwatch();
            AutomationProperties.SetAccessibilityView(swatch, AccessibilityView.Raw);
            item.Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = WorkspaceMetrics.Space8,
                Children = { swatch, label }
            };
        }
        AutomationProperties.SetAutomationId(item, item.Name);
        item.Click += (_, _) =>
        {
            // The open menu keeps the old guard even if the panel is rebound before this click.
            if (_openedAvailable?.Invoke() == true && _openedWrite is { } write && color != _color)
                OpenActions.Start(() => write(color), "media.label");
        };
        _choices.Add((color, item, label, swatch));
        _menu.Items.Add(item);
    }

    internal void UseDotOnly(bool dotOnly = true)
    {
        if (_dotOnly == dotOnly) return;
        _dotOnly = dotOnly;
        Classes.Set("bar-flat", dotOnly);
        Width = dotOnly ? WorkspaceMetrics.InputHeight : double.NaN;
        Padding = dotOnly ? default : new Thickness(WorkspaceMetrics.Space8, 0);
        HorizontalContentAlignment = dotOnly ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        _swatch.Width = _swatch.Height = dotOnly ? 11 : WorkspaceMetrics.Space8;
        if (dotOnly)
        {
            _label.IconSlot.Child = null;
            Content = _swatch;
        }
        else
        {
            Content = _label;
            _label.IconSlot.Child = _swatch;
        }
        Localize();
    }

    internal Control AsSwatchRow()
    {
        Flyout = null;
        Focusable = IsTabStop = false;
        Padding = default;
        Background = Brushes.Transparent;
        BorderThickness = default;
        Content = DockChoices();
        return this;
    }

    private StackPanel? _dockChoices;
    internal Control DockChoices()
    {
        if (_dockChoices != null) return _dockChoices;
        _dockChoices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4 };
        foreach (var (color, item, _, _) in _choices)
        {
            var choice = new Avalonia.Controls.Primitives.ToggleButton
            {
                Classes = { "ghost" }, Width = 32, Height = 32, MinWidth = 0, MinHeight = 0,
                Padding = default, Focusable = true, IsTabStop = true, Name = item.Name + "Choice",
                Content = color == null ? CommandBindings.Icon("media.label.clear") :
                    new Ellipse { Width = 18, Height = 18, Fill = MediaLabelText.Brush(this, color) }
            };
            string label = CommandCatalog.Label(color == null ? "media.label.clear" : MediaLabelText.CommandId(color));
            AutomationProperties.SetName(choice, label);
            ToolTip.SetTip(choice, label);
            choice.Click += (_, _) =>
            {
                choice.IsChecked = color == _color;
                if (choice.IsAttachedToVisualTree() && _available?.Invoke() == true && _write is { } write && color != _color)
                    OpenActions.Start(() => write(color), "media.label");
            };
            _dockChoices.Children.Add(choice);
        }
        Refresh();
        return _dockChoices;
    }

    internal void Configure(Func<bool>? available, bool known, string? color, Func<string?, Task>? write,
        Func<Task<bool>>? verify = null)
    {
        _available = available;
        _write = write == null || verify == null ? write : async value =>
        {
            if (await verify() && available?.Invoke() == true && this.IsAttachedToVisualTree() && IsEffectivelyVisible)
                await write(value);
        };
        _color = color;
        _known = known;
        IsVisible = available != null;
        Refresh();
        Localize();
    }

    internal void InvalidateTarget(bool preserveAppearance = false)
    {
        DismissMenu();
        if (!preserveAppearance) IsEnabled = false;
        if (_dockChoices != null) _dockChoices.IsEnabled = false;
    }

    internal void Refresh()
    {
        IsEnabled = _available?.Invoke() == true && _write != null;
        if (_dockChoices != null)
        {
            _dockChoices.IsEnabled = IsEnabled;
            for (int i = 0; i < _choices.Count; i++)
                ((Avalonia.Controls.Primitives.ToggleButton)_dockChoices.Children[i]).IsChecked = _known && _choices[i].Color == _color;
        }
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
        _label.IconSlot.IsVisible = _dotOnly || _known && _color != null;
        string label = Texts.T("media.rating.accessibleValue", title, value);
        AutomationProperties.SetName(this, label);
        AutomationProperties.SetHelpText(this, TargetName);
        ToolTip.SetTip(this, TargetName == null ? label : label + "\n" + TargetName);
        foreach (var (color, item, caption, _) in _choices)
        {
            if (color != null && caption != null)
            {
                caption.Text = CommandCatalog.Label(MediaLabelText.CommandId(color));
                AutomationProperties.SetName(item, MediaLabelText.Name(color));
            }
            else
            {
                item.Header = CommandCatalog.Label("media.label.clear");
                if (this.IsAttachedToVisualTree()) item.Icon ??= CommandBindings.Icon("media.label.clear");
            }
        }
        RefreshSwatches();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        Texts.Changed += OnLanguageChanged;
        Refresh();
        Localize();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        Texts.Changed -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => RefreshSwatches();

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) Localize();
        else Dispatcher.Post(Localize);
    }
}
