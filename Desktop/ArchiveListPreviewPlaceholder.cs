using System;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

internal sealed class ArchiveListPreviewPlaceholder : Border
{
    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<ArchiveListPreviewPlaceholder, bool>(nameof(IsLoading));

    static ArchiveListPreviewPlaceholder() => AffectsMeasure<ArchiveListPreviewPlaceholder>(ArchiveAttachmentView.ThreadListPreviewSizeProperty);

    protected override Type StyleKeyOverride => typeof(Border);

    public bool IsLoading
    {
        get => GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsLoadingProperty) return;
        if (IsLoading)
            Child = new TileLoadingSkeleton { IsLoading = true };
        else
            Child = null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int edge = GetValue(ArchiveAttachmentView.ThreadListPreviewSizeProperty);
        Size slot = new(edge, edge);
        if (Child != null) base.MeasureOverride(slot);
        return slot;
    }
}
