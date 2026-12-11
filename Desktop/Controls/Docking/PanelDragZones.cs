using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

internal enum PanelDragEdge { Left, Right, Bottom }

/// <summary>Dock feedback has no effect on the workspace's desired size or pointer routing.</summary>
internal sealed class PanelDragZones : Panel
{
    private static readonly PanelDragEdge[] Edges = Enum.GetValues<PanelDragEdge>();
    private const double SideShare = .28, SideMaximum = 440, BottomShare = .36, BottomMaximum = 380;
    private const double Inset = WorkspaceMetrics.Space8;
    private readonly bool _includeLeft;
    private readonly Border[] _targets = new Border[Edges.Length];
    private readonly Border _scrim = new() { Classes = { "workspace-scrim" } };
    private readonly Border _label = new() { Classes = { "panel-drag-label" } };
    private readonly Border _notice = new() { Name = "LockedLayoutNotice", Classes = { "panel-drag-notice" } };
    private readonly TextBlock _title = new() { Classes = { "panel-drag-title" }, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _noticeText = new()
    {
        Classes = { "workspace-body-text" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center
    };
    private Point _pointer;
    private bool _bottomFits;

    internal PanelDragZones(bool includeLeft, string namePrefix)
    {
        _includeLeft = includeLeft;
        Name = namePrefix + "Zones";
        IsVisible = false;
        IsHitTestVisible = false;
        ClipToBounds = true;
        ZIndex = 100;
        Children.Add(_scrim);
        foreach (PanelDragEdge edge in Edges)
        {
            TextBlock caption = new()
            {
                Classes = { "panel-drag-caption" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold
            };
            var target = _targets[(int)edge] = new Border
            {
                Name = namePrefix + edge,
                Classes = { "panel-drag-zone" },
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Spacing = WorkspaceMetrics.Space4,
                    Children =
                    {
                        new Border
                        {
                            Classes = { "panel-drag-symbol" }, HorizontalAlignment = HorizontalAlignment.Center,
                            Child = CommandBindings.NamedIcon(Icon(edge))
                        },
                        caption
                    }
                }
            };
            Children.Add(target);
        }

        _label.Child = new IconLabel(CommandBindings.NamedIcon("columns"), _title) { LabelGap = WorkspaceMetrics.IconTextGapCompact };
        _notice.Child = _noticeText;
        AutomationProperties.SetLiveSetting(_noticeText, AutomationLiveSetting.Polite);
        Children.Add(_label);
        Children.Add(_notice);
    }

    internal static string Icon(PanelDragEdge edge) => edge switch
    {
        PanelDragEdge.Left => "panel-left",
        PanelDragEdge.Right => "panel-right",
        _ => "panel-bottom"
    };

    internal static string LabelKey(PanelDragEdge edge) => edge switch
    {
        PanelDragEdge.Left => "media.layout.dockLeft",
        PanelDragEdge.Right => "media.layout.dockRight",
        _ => "media.layout.dockBottom"
    };

    internal bool IsDragging => IsVisible && _scrim.IsVisible;

    internal static Rect ZoneBounds(Size area, PanelDragEdge edge, bool bottomFits = true)
    {
        if (area.Width <= 2 * Inset || area.Height <= 2 * Inset
            || !double.IsFinite(area.Width) || !double.IsFinite(area.Height)) return default;

        double bottomHeight = bottomFits ? Math.Min(Math.Min(BottomMaximum, area.Height * BottomShare), area.Height - 2 * Inset) : 0;
        if (edge == PanelDragEdge.Bottom)
            return new Rect(Inset, area.Height - Inset - bottomHeight, area.Width - 2 * Inset, bottomHeight);

        double width = Math.Min(Math.Min(SideMaximum, area.Width * SideShare), area.Width - 2 * Inset);
        double height = Math.Max(0, area.Height - bottomHeight - WorkspaceMetrics.Space24);
        double x = edge == PanelDragEdge.Left ? Inset : area.Width - Inset - width;
        return new Rect(x, Inset, width, height);
    }

    internal static PanelDragEdge? HitTest(Size area, Point point, bool sideFits, bool bottomFits, bool includeLeft = true)
    {
        foreach (PanelDragEdge edge in Edges)
        {
            if (!CanShow(edge, sideFits, bottomFits, includeLeft)) continue;
            Rect bounds = ZoneBounds(area, edge, bottomFits);
            if (bounds.Width > 0 && bounds.Height > 0 && bounds.Contains(point)) return edge;
        }
        return null;
    }

    private static bool CanShow(PanelDragEdge edge, bool sideFits, bool bottomFits, bool includeLeft) =>
        PanelDockAvailability.Allows(edge) && (edge == PanelDragEdge.Bottom ? bottomFits
            : sideFits && (edge != PanelDragEdge.Left || includeLeft));

    internal Border Zone(PanelDragEdge edge) => _targets[(int)edge];

    internal void Show(bool sideFits, bool bottomFits, string title)
    {
        _bottomFits = bottomFits;
        _notice.IsVisible = false;
        _scrim.IsVisible = _label.IsVisible = true;
        _title.Text = title;
        foreach (PanelDragEdge edge in Edges)
        {
            Border zone = Zone(edge);
            zone.IsVisible = CanShow(edge, sideFits, bottomFits, _includeLeft);
            ((TextBlock)((StackPanel)zone.Child!).Children[1]).Text = Texts.T(LabelKey(edge));
        }
        IsVisible = true;
    }

    internal void ShowLocked()
    {
        _scrim.IsVisible = _label.IsVisible = false;
        foreach (Border target in _targets) target.IsVisible = false;
        _noticeText.Text = Texts.T("media.layout.lockedDrag");
        _notice.IsVisible = IsVisible = true;
    }

    internal void Move(Point pointer)
    {
        _pointer = pointer;
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _scrim.Measure(availableSize);
        foreach (PanelDragEdge edge in Edges) Zone(edge).Measure(ZoneBounds(availableSize, edge, _bottomFits).Size);
        Size labelRoom = new(Math.Min(BottomMaximum, Math.Max(0, availableSize.Width - 2 * Inset)), availableSize.Height);
        _label.Measure(labelRoom);
        _notice.Measure(labelRoom);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _scrim.Arrange(new Rect(finalSize));
        foreach (PanelDragEdge edge in Edges) Zone(edge).Arrange(ZoneBounds(finalSize, edge, _bottomFits));

        Size label = _label.DesiredSize;
        double x = Math.Clamp(_pointer.X + Inset, 0, Math.Max(0, finalSize.Width - label.Width));
        double y = Math.Clamp(_pointer.Y + Inset, 0, Math.Max(0, finalSize.Height - label.Height));
        _label.Arrange(new Rect(new Point(x, y), label));
        Size notice = _notice.DesiredSize;
        _notice.Arrange(new Rect(new Point(Math.Max(0, (finalSize.Width - notice.Width) / 2),
            Math.Max(0, finalSize.Height - notice.Height - Inset)), notice));
        return finalSize;
    }
}
