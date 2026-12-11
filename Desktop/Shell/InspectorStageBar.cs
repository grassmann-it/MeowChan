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
    private readonly ItemStepper _position;
    private double _preferredActionsWidth;

    internal ActionToolBar Actions { get; }
    internal ArchiveFavoriteButton Favorite { get; } = new()
    {
        Name = "InspectorStageFavorite", KeyContext = "media", Focusable = true, IsTabStop = true,
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, Padding = default
    };
    internal Button RateAndTag { get; } = new()
    {
        Name = "InspectorStageRateAndTag", Classes = { "ghost", WorkspaceIcons.SquareClass },
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, MinWidth = 0, Padding = default
    };
    internal Button Reader { get; }
    internal Button Gallery { get; }
    internal Button Queue { get; }

    internal InspectorStageBar(ItemStepper position, Action<InspectorPreviewAction, Control> invoke,
        Func<ContextMenu?> more)
    {
        Name = "InspectorStageBar";
        Height = DockStageMetrics.BandHeight;
        _position = position;
        position.Classes.Add("dock-stage-stepper");
        position.Height = WorkspaceMetrics.InputHeight;
        DockStageMetrics.SizeAction(position.Previous);
        DockStageMetrics.SizeAction(position.Next);
        AutomationProperties.SetAutomationId(RateAndTag, RateAndTag.Name);
        Reader = Create("InspectorStageRead", InspectorPreviewAction.Reader);
        Gallery = Create("InspectorStageGallery", InspectorPreviewAction.Gallery);
        Queue = Create("InspectorStageQueue", InspectorPreviewAction.Queue);
        ToolBar.SetOverflowMode(Queue, OverflowMode.Always);
        DockStageMetrics.SizeAction(Gallery);
        Gallery.Classes.Add("dock-stage-button");
        ((IconLabel)Gallery.Content!).Label.IsVisible = false;
        ((IconLabel)Reader.Content!).Label.IsVisible = false;
        ((IconLabel)Queue.Content!).Label.IsVisible = false;
        DockStageMetrics.SizeAction(Favorite);
        DockStageMetrics.SizeAction(RateAndTag);
        Favorite.Classes.Add("dock-stage-button");
        RateAndTag.Classes.Add("dock-stage-button");
        AutomationProperties.SetAutomationId(Favorite, Favorite.Name);
        WorkViewElement.SetId(Favorite, Favorite.Name!);
        ToolBar.SetOverflowMode(Favorite, OverflowMode.AsNeeded);
        Actions = new ActionToolBar
        {
            Name = "InspectorStageActions", Padding = default, BorderThickness = default, OverflowContextMenu = more,
            FillAvailableWidth = true, FitToArrangedWidth = true,
            Items = { Reader, Queue }
        };
        KeyboardNavigation.SetTabNavigation(Actions, KeyboardNavigationMode.Continue);
        Actions.UseLabelPlan(new("downloads.stage", [], [], [],
            CoreIcons: [Reader.Name!, Queue.Name!], AllowBackfill: false));
        Children.AddRange([position, RateAndTag, Favorite, Actions, Gallery]);

        Button Create(string name, InspectorPreviewAction action)
        {
            Button button = InspectorPreviewActions.Button(name, action, origin => invoke(action, origin), toolbar: true);
            WorkViewElement.SetId(button, name);
            ToolBar.SetOverflowMode(button, OverflowMode.AsNeeded);
            return button;
        }
    }

    internal bool OnRow(Control action) => action.IsVisible
        && (action == Gallery || action == Favorite || Actions.DirectHost?.Children.Contains(action) == true);

    internal void Present(GalleryEntry? entry)
    {
        Reader.IsVisible = entry?.Post != null;
        string? blocked = entry == null ? null : TagQueueActions.BlockedReason(entry);
        Queue.IsEnabled = entry != null && blocked == null;
        InspectorPreviewActions.Localize(Reader, InspectorPreviewAction.Reader, labelOverride: Texts.T("media.fact.goToPost"));
        InspectorPreviewActions.Localize(Gallery, InspectorPreviewAction.Gallery, shortText: Texts.T("workview.overview.page.gallery"));
        InspectorPreviewActions.Localize(Queue, InspectorPreviewAction.Queue, blocked);
        Actions.RefreshOverflowLabel();
        Favorite.Refresh();

        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double fixedWidth = 2 * WorkspaceMetrics.Space4 + WorkspaceMetrics.Space12 + 5 * WorkspaceMetrics.InputHeight;
        _position.CenterWidth = Math.Clamp(availableSize.Width - fixedWidth - WorkspaceMetrics.InputHeight,
            0, Math.Max(DockStageMetrics.PositionWidth, _position.NaturalCenter()));
        _position.Measure(Size.Infinity);
        foreach (Button button in new Button[] { RateAndTag, Favorite, Gallery }) button.Measure(Size.Infinity);
        _preferredActionsWidth = Actions.MeasurePreferredInlineWidth();
        double chromeWidth = fixedWidth + _position.CenterWidth;
        double actionsWidth = Math.Clamp(availableSize.Width - chromeWidth, 0, _preferredActionsWidth);
        Actions.Measure(new Size(actionsWidth, Height));
        return new Size(chromeWidth + actionsWidth, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double controlSize = WorkspaceMetrics.InputHeight;
        double inset = WorkspaceMetrics.Space4;
        double middle = (finalSize.Height - controlSize) / 2;
        double rateLeft = inset + _position.DesiredSize.Width + WorkspaceMetrics.Space12;
        double favoriteLeft = rateLeft + controlSize;
        double actionsLeft = favoriteLeft + controlSize;
        double galleryLeft = finalSize.Width - inset - controlSize;
        double actionsWidth = Math.Clamp(galleryLeft - actionsLeft, 0, _preferredActionsWidth);
        _position.Arrange(new Rect(inset, middle, _position.DesiredSize.Width, controlSize));
        RateAndTag.Arrange(new Rect(rateLeft, middle, controlSize, controlSize));
        Favorite.Arrange(new Rect(favoriteLeft, middle, controlSize, controlSize));
        Actions.Arrange(new Rect(actionsLeft, middle, actionsWidth, controlSize));
        Gallery.Arrange(new Rect(galleryLeft, middle, controlSize, controlSize));
        return finalSize;
    }
}
