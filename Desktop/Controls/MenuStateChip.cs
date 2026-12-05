using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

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

    private static readonly StyledProperty<IBrush?> TextBrushProperty = AvaloniaProperty.Register<MenuStateChip, IBrush?>("TextBrush");
    private static readonly StyledProperty<IBrush?> MutedProperty = AvaloniaProperty.Register<MenuStateChip, IBrush?>("Muted");
    private IDisposable? _maskTint;

    public MenuStateChip()
    {
        Width = Height = MenuLayout.ChipColumn;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        IsVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        this[!TextBrushProperty] = new DynamicResourceExtension("Workspace.Text");
        this[!MutedProperty] = new DynamicResourceExtension("Workspace.Muted");
    }

    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public MenuItemToggleType ToggleType { get => GetValue(ToggleTypeProperty); set => SetValue(ToggleTypeProperty, value); }
    public bool IsChecked { get => GetValue(IsCheckedProperty); set => SetValue(IsCheckedProperty, value); }
    public bool ShowIcon => GetValue(ShowIconProperty);
    public bool ShowCheck => GetValue(ShowCheckProperty);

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
            || change.Property == IsEffectivelyEnabledProperty || change.Property == TextBrushProperty || change.Property == MutedProperty)
            UpdateAppearance();
    }

    private void UpdateAppearance()
    {
        bool isToggle = ToggleType != MenuItemToggleType.None;
        bool showIcon = !isToggle && Content != null;
        IsVisible = showIcon || isToggle;
        SetValue(ShowIconProperty, showIcon);
        SetValue(ShowCheckProperty, isToggle && IsChecked);
        Foreground = GetValue(IsEffectivelyEnabled ? TextBrushProperty : MutedProperty);
    }
}
