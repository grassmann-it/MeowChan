using System;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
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
    private const double MinimumMetadataWidth = 64;
    private readonly ItemStepper _position;
    private readonly PanelCloseButton _close;
    private readonly TextBlock _metadata = new()
    {
        Name = "InspectorStageMetadata", Classes = { "workspace-meta", "tnum" },
        TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, ClipToBounds = true, IsVisible = false
    };
    private double _preferredActionsWidth;

    internal ActionToolBar Actions { get; }
    internal ArchiveFavoriteButton Favorite { get; } = new()
    {
        Name = "InspectorStageFavorite", KeyContext = "media", UseStarGlyph = true, Focusable = true, IsTabStop = true,
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, Padding = default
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
        Children.AddRange([position, Actions, _metadata, close]);

        Button Create(string name, InspectorPreviewAction action)
        {
            Button button = InspectorPreviewActions.Button(name, action, origin => invoke(action, origin), toolbar: true);
            WorkViewElement.SetId(button, name);
            ToolBar.SetOverflowMode(button, OverflowMode.AsNeeded);
            return button;
        }
    }

    internal bool OnRow(Control action) => action.IsVisible && Actions.DirectHost?.Children.Contains(action) == true;

    internal void Present(GalleryEntry? entry, string? fileName, bool detailed = false)
    {
        Favorite.IsVisible = Gallery.IsVisible = !detailed;
        Reader.IsVisible = !detailed && entry?.Post != null;
        string? blocked = entry == null ? null : TagQueueActions.BlockedReason(entry);
        Queue.IsEnabled = entry != null && blocked == null;
        InspectorPreviewActions.Localize(Reader, InspectorPreviewAction.Reader, shortText: Texts.T("workview.overview.page.reader"));
        InspectorPreviewActions.Localize(Gallery, InspectorPreviewAction.Gallery, shortText: Texts.T("workview.overview.page.gallery"));
        InspectorPreviewActions.Localize(Queue, InspectorPreviewAction.Queue, blocked);
        Actions.RefreshOverflowLabel();
        Favorite.Refresh();

        string? size = entry is { Asset.Length: > 0 } ? SizeText.Format(entry.Asset.Length)
            : entry?.Attachment is { Width: int width, Height: int height } && width > 0 && height > 0
                ? MediaFactGrid.FormatDimensions(width, height) : null;
        string? text = fileName;
        if (size != null)
        {
            string extension = Path.GetExtension(fileName)?.TrimStart('.').ToUpperInvariant() ?? string.Empty;
            text = extension.Length == 0 ? $"{fileName} · {size}" : $"{fileName} · {extension} · {size}";
        }
        _metadata.Text = detailed ? null : text;
        ToolTip.SetTip(_metadata, _metadata.Text);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _position.Measure(Size.Infinity);
        _close.Measure(Size.Infinity);
        // The current projection must not shrink the slot used to decide which actions fit.
        // Leave the return margin when allocating space for the fully labelled row.
        _preferredActionsWidth = Actions.MeasurePreferredInlineWidth() + ToolbarLabelTiers.LabelReturnRoom;
        double chromeWidth = _position.DesiredSize.Width + _close.DesiredSize.Width + 2 * Gap;
        double remaining = Math.Max(0, availableSize.Width - chromeWidth);
        double actionsWidth = Math.Min(remaining, _preferredActionsWidth);
        Actions.Measure(new Size(actionsWidth, Height));

        double metadataWidth = remaining - actionsWidth - Gap;
        _metadata.IsVisible = metadataWidth >= MinimumMetadataWidth && !string.IsNullOrEmpty(_metadata.Text);
        _metadata.Measure(new Size(Math.Max(0, metadataWidth), Height));
        return new Size(chromeWidth + actionsWidth + (_metadata.IsVisible ? Gap + _metadata.DesiredSize.Width : 0), Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double closeLeft = finalSize.Width - _close.DesiredSize.Width;
        double actionsLeft = _position.DesiredSize.Width + Gap;
        double actionsWidth = Math.Min(_preferredActionsWidth, Math.Max(0, closeLeft - Gap - actionsLeft));
        _position.Arrange(new Rect(0, 0, _position.DesiredSize.Width, finalSize.Height));
        Actions.Arrange(new Rect(actionsLeft, 0, actionsWidth, finalSize.Height));
        if (_metadata.IsVisible)
        {
            double left = actionsLeft + actionsWidth + Gap;
            _metadata.Arrange(new Rect(left, 0, Math.Max(0, closeLeft - Gap - left), finalSize.Height));
        }
        _close.Arrange(new Rect(closeLeft, 0, _close.DesiredSize.Width, finalSize.Height));
        return finalSize;
    }
}
