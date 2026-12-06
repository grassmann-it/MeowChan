using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace MeowChan.Desktop.Controls;

/// <summary>Scales the complete icon raster, including the stroke, into a centred square slot.</summary>
internal sealed class IconGlyph : Viewbox
{
    public static readonly StyledProperty<string?> RoleProperty =
        AvaloniaProperty.Register<IconGlyph, string?>(nameof(Role));
    public static readonly StyledProperty<double> SlotSizeProperty =
        AvaloniaProperty.Register<IconGlyph, double>(nameof(SlotSize), WorkspaceMetrics.IconNormal);
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<IconGlyph>();

    public IconGlyph()
    {
        Width = Height = SlotSize;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Stretch = Stretch.Uniform;
        UseLayoutRounding = false;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    public string? Role { get => GetValue(RoleProperty); set => SetValue(RoleProperty, value); }
    public double SlotSize { get => GetValue(SlotSizeProperty); set => SetValue(SlotSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlotSizeProperty) Width = Height = SlotSize;
        if (change.Property != RoleProperty) return;

        Tag = Role;
        Classes.Set("chevron", WorkspaceIcons.IsChevron(Role));
        if (Role is not { } role)
        {
            Child = null;
            return;
        }

        var path = WorkspaceIcons.CreatePath(role);
        double rasterSize = path.Classes.Contains(WorkspaceIcons.SmallClass) ? WorkspaceMetrics.IconSmall : WorkspaceMetrics.IconNormal;
        path.Width = path.Height = rasterSize;
        path.Stretch = Stretch.None;
        path.StrokeThickness = path.Classes.Contains(WorkspaceIcons.HeavyClass) ? 2 : 1.5;
        path.StrokeLineCap = PenLineCap.Round;
        path.StrokeJoin = PenLineJoin.Round;
        path.UseLayoutRounding = false;
        path.Bind(TextElement.ForegroundProperty, this.GetObservable(ForegroundProperty));
        Child = path;
    }
}
