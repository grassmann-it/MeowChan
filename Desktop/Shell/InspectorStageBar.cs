using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using Ursa.Controls;

namespace MeowChan;

internal sealed class InspectorStageBar : Panel
{
    private const double Gap = WorkspaceMetrics.Space4;
    private readonly ItemStepper _position;
    private readonly PanelCloseButton _close;
    private double _preferredActionsWidth;

    internal ActionToolBar Actions { get; }
    internal ArchiveFavoriteButton Favorite { get; } = new()
    {
        Name = "InspectorStageFavorite", KeyContext = "media", Focusable = true, IsTabStop = true,
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, Padding = default
    };
    internal Button RateAndTag { get; } = new()
    {
        Name = "InspectorStageRateAndTag", Classes = { "media-header-action", WorkspaceIcons.SquareClass },
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, MinWidth = 0, Padding = default
    };
    internal Button Reader { get; }
    internal Button Gallery { get; }
    internal Button Queue { get; }

    internal InspectorStageBar(ItemStepper position, PanelCloseButton close, Action<InspectorPreviewAction, Control> invoke,
        Func<ContextMenu?> more)
    {
        Name = "InspectorStageBar";
        Height = WorkspaceMetrics.InputHeight;
        _position = position;
        _close = close;
        AutomationProperties.SetAutomationId(RateAndTag, RateAndTag.Name);
        Reader = Create("InspectorStageRead", InspectorPreviewAction.Reader);
        Gallery = Create("InspectorStageGallery", InspectorPreviewAction.Gallery);
        Queue = Create("InspectorStageQueue", InspectorPreviewAction.Queue);
        AutomationProperties.SetAutomationId(Favorite, Favorite.Name);
        WorkViewElement.SetId(Favorite, Favorite.Name!);
        ToolBar.SetOverflowMode(Favorite, OverflowMode.AsNeeded);
        Actions = new ActionToolBar
        {
            Name = "InspectorStageActions", Padding = default, BorderThickness = default, OverflowContextMenu = more,
            FillAvailableWidth = true, FitToArrangedWidth = true,
            Items = { Favorite, Reader, Gallery, Queue }
        };
        KeyboardNavigation.SetTabNavigation(Actions, KeyboardNavigationMode.Continue);
        Actions.UseLabelPlan(new("downloads.stage", [], [Reader.Name!, Gallery.Name!, Queue.Name!], [],
            CoreIcons: [Favorite.Name!], AllowBackfill: false));
        Children.AddRange([position, RateAndTag, Actions, close]);

        Button Create(string name, InspectorPreviewAction action)
        {
            Button button = InspectorPreviewActions.Button(name, action, origin => invoke(action, origin), toolbar: true);
            WorkViewElement.SetId(button, name);
            ToolBar.SetOverflowMode(button, OverflowMode.AsNeeded);
            return button;
        }
    }

    internal bool OnRow(Control action) => action.IsVisible && Actions.DirectHost?.Children.Contains(action) == true;

    internal void Present(GalleryEntry? entry)
    {
        Reader.IsVisible = entry?.Post != null;
        string? blocked = entry == null ? null : TagQueueActions.BlockedReason(entry);
        Queue.IsEnabled = entry != null && blocked == null;
        InspectorPreviewActions.Localize(Reader, InspectorPreviewAction.Reader, shortText: Texts.T("workview.overview.page.reader"));
        InspectorPreviewActions.Localize(Gallery, InspectorPreviewAction.Gallery, shortText: Texts.T("workview.overview.page.gallery"));
        InspectorPreviewActions.Localize(Queue, InspectorPreviewAction.Queue, blocked);
        Actions.RefreshOverflowLabel();
        Favorite.Refresh();

        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        RateAndTag.Measure(Size.Infinity);
        _close.Measure(Size.Infinity);
        double fixedWidth = RateAndTag.DesiredSize.Width + _close.DesiredSize.Width + 3 * Gap;
        double centerRoom = availableSize.Width - fixedWidth - 3 * WorkspaceMetrics.InputHeight;
        _position.CenterWidth = Math.Min(_position.NaturalCenter(), Math.Max(0, centerRoom));
        _position.Measure(Size.Infinity);
        _preferredActionsWidth = Actions.MeasurePreferredInlineWidth() + ToolbarLabelTiers.LabelReturnRoom;
        double chromeWidth = _position.DesiredSize.Width + fixedWidth;
        double actionsWidth = Math.Min(Math.Max(0, availableSize.Width - chromeWidth), _preferredActionsWidth);
        Actions.Measure(new Size(actionsWidth, Height));
        return new Size(chromeWidth + actionsWidth, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double rateLeft = _position.DesiredSize.Width + Gap;
        double actionsLeft = rateLeft + RateAndTag.DesiredSize.Width + Gap;
        double closeLeft = finalSize.Width - _close.DesiredSize.Width;
        double actionsWidth = Math.Min(_preferredActionsWidth, Math.Max(0, closeLeft - Gap - actionsLeft));
        _position.Arrange(new Rect(0, 0, _position.DesiredSize.Width, finalSize.Height));
        RateAndTag.Arrange(new Rect(rateLeft, 0, RateAndTag.DesiredSize.Width, finalSize.Height));
        Actions.Arrange(new Rect(actionsLeft, 0, actionsWidth, finalSize.Height));
        _close.Arrange(new Rect(closeLeft, 0, _close.DesiredSize.Width, finalSize.Height));
        return finalSize;
    }
}
