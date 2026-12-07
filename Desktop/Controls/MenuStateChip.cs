using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;

namespace MeowChan.Desktop.Controls;

/// <summary>The leading cell shared by a menu's icon and its checked state. The row owns the input and automation.</summary>
internal sealed class MenuStateChip : TemplatedControl
{
    public static readonly StyledProperty<object?> ContentProperty = ContentControl.ContentProperty.AddOwner<MenuStateChip>();
    public static readonly StyledProperty<MenuItemToggleType> ToggleTypeProperty =
        AvaloniaProperty.Register<MenuStateChip, MenuItemToggleType>(nameof(ToggleType));
    public static readonly StyledProperty<bool> IsCheckedProperty =
        AvaloniaProperty.Register<MenuStateChip, bool>(nameof(IsChecked));
    public static readonly StyledProperty<bool> ShowIconProperty =
        AvaloniaProperty.Register<MenuStateChip, bool>(nameof(ShowIcon));
    public static readonly StyledProperty<bool> ShowCheckProperty =
        AvaloniaProperty.Register<MenuStateChip, bool>(nameof(ShowCheck));
    public static readonly StyledProperty<bool> ShowChoiceIconProperty =
        AvaloniaProperty.Register<MenuStateChip, bool>(nameof(ShowChoiceIcon));

    private IDisposable? _maskTint;

    public MenuStateChip()
    {
        Width = Height = MenuLayout.ChipColumn;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        IsVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public MenuItemToggleType ToggleType { get => GetValue(ToggleTypeProperty); set => SetValue(ToggleTypeProperty, value); }
    public bool IsChecked { get => GetValue(IsCheckedProperty); set => SetValue(IsCheckedProperty, value); }
    public bool ShowIcon => GetValue(ShowIconProperty);
    public bool ShowCheck => GetValue(ShowCheckProperty);
    public bool ShowChoiceIcon { get => GetValue(ShowChoiceIconProperty); set => SetValue(ShowChoiceIconProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty)
        {
            _maskTint?.Dispose();
            _maskTint = Content is Border mask && MenuIcons.KeyOf(mask) != null
                ? mask.Bind(Border.BackgroundProperty, this.GetObservable(ForegroundProperty), BindingPriority.Animation)
                : null;
        }
        if (change.Property == ContentProperty || change.Property == ToggleTypeProperty || change.Property == IsCheckedProperty
            || change.Property == ShowChoiceIconProperty)
            UpdateAppearance();
    }

    private void UpdateAppearance()
    {
        bool isToggle = ToggleType != MenuItemToggleType.None;
        bool showBoth = isToggle && ShowChoiceIcon && Content != null;
        bool showIcon = (!isToggle || showBoth) && Content != null;
        Width = showBoth ? MenuLayout.ChipColumn * 2 : MenuLayout.ChipColumn;
        PseudoClasses.Set(":choice-icon", showBoth);
        IsVisible = showIcon || isToggle;
        SetValue(ShowIconProperty, showIcon);
        SetValue(ShowCheckProperty, isToggle && IsChecked);
    }
}
