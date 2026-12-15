using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>A native submenu row in a popup that also hosts toolbar actions or setting fields.</summary>
internal sealed class CascadingMenu : MenuFlyoutPresenter
{
    public static readonly AttachedProperty<string?> CurrentValueProperty =
        AvaloniaProperty.RegisterAttached<CascadingMenu, MenuItem, string?>("CurrentValue");

    private readonly string _radioGroup = Guid.NewGuid().ToString();
    private string[] _labels = [];
    private int _selectedChoice = -1;

    internal MenuItem Row { get; } = new();
    internal string[] ChoiceLabels => _labels;
    internal int SelectedChoice => _selectedChoice;
    internal Action? Prepare { get; set; }
    internal event Action<int>? ChoiceSelected;
    internal event Action<bool>? SubmenuStateChanged;

    internal CascadingMenu()
    {
        Focusable = false;
        IsTabStop = false;
        Template = new FuncControlTemplate<CascadingMenu>((_, scope) =>
        {
            var presenter = new ItemsPresenter { Name = "PART_ItemsPresenter" };
            scope.Register(presenter.Name, presenter);
            return presenter;
        });
        MenuLayout.SetIsManaged(this, false);
        MenuLayout.SetIsSubmenuManaged(Row, true);
        Row.Bind(ToolTip.TipProperty, this.GetObservable(ToolTip.TipProperty));
        Row.Bind(AutomationProperties.HelpTextProperty, this.GetObservable(AutomationProperties.HelpTextProperty));
        Row.Bind(AutomationProperties.AutomationIdProperty, this.GetObservable(AutomationProperties.AutomationIdProperty));
        Row.PropertyChanged += (_, change) =>
        {
            if (change.Property == MenuItem.IsSubMenuOpenProperty)
                SubmenuStateChanged?.Invoke(Row.IsSubMenuOpen);
        };
        Items.Add(Row);
        Row.AddHandler(KeyDownEvent, OnRowKeyDown);
        Row.PointerPressed += (_, e) =>
        {
            if (!IsInsideSubmenu(e.Source) && e.GetCurrentPoint(Row).Properties.IsLeftButtonPressed)
                Row.Focus(NavigationMethod.Pointer);
        };
    }

    internal void Present(string title, string? icon = null)
    {
        if (icon != null && MenuIcons.KeyOf(Row) != icon)
            Row.Icon = Commands.CommandBindings.IconFromKey(icon, deferMask: true);
        if (Equals(Row.Header, title)) return;
        Row.Header = title;
        PresentValue();
    }

    internal void SetChoices(string[] labels, int selected)
    {
        bool textChanged = !_labels.SequenceEqual(labels, StringComparer.Ordinal);
        if (!textChanged && selected == _selectedChoice) return;
        if (textChanged)
        {
            _labels = labels;
            Row.ItemsSource = labels.Select((label, index) => new MenuItem
            {
                Header = label,
                ToggleType = MenuItemToggleType.Radio,
                GroupName = _radioGroup,
                Command = new Commands.DelegateCommand(() =>
                {
                    if (index != _selectedChoice) ChoiceSelected?.Invoke(index);
                })
            }).ToArray();
        }
        _selectedChoice = selected;
        foreach (var (item, index) in Row.Items.OfType<MenuItem>().Select((item, index) => (item, index)))
            item.IsChecked = index == selected;
        PresentValue();
    }

    private void PresentValue()
    {
        string? value = _selectedChoice >= 0 && _selectedChoice < _labels.Length ? _labels[_selectedChoice] : null;
        Row.SetValue(CurrentValueProperty, value);
        string? title = Row.Header as string;
        AutomationProperties.SetName(Row, value == null ? title : title + " · " + value);
    }

    internal static bool IsInsideSubmenu(object? source) =>
        source is Control control && control.GetSelfAndLogicalAncestors().OfType<MenuItem>()
            .Any(item => item.Parent is MenuItem { Parent: CascadingMenu });

    internal static bool IsMenuSource(object? source) =>
        source is MenuItem item && item.FindLogicalAncestorOfType<CascadingMenu>() != null;

    internal static bool OwnsKey(KeyEventArgs e) => e.Source is MenuItem item && (IsInsideSubmenu(item)
        || item is { Parent: CascadingMenu, IsSubMenuOpen: true } && e.Key is Key.Escape or Key.Left);

    // Keep the popup that hosts this row in charge of dismissal and focus outside the submenu.
    public override void Open() => Row.Open();

    public override void Close()
    {
        bool restore = Row.IsSubMenuOpen && IsKeyboardFocusWithin;
        Reset();
        if (restore && Row.IsEffectivelyVisible) Row.Focus(NavigationMethod.Directional);
    }

    private void Reset()
    {
        Row.Close();
        SelectedIndex = -1;
        IsOpen = false;
        RaiseEvent(new RoutedEventArgs(ClosedEvent));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Prepare?.Invoke();
        base.OnAttachedToVisualTree(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Reset();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Row) || !Row.HasSubMenu) return;
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Left && Row.IsSubMenuOpen)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Space or Key.F4
            || e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down)
        {
            e.Handled = true;
            Row.Open();
            Row.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEffectivelyEnabled)?.Focus(NavigationMethod.Directional);
        }
    }
}
