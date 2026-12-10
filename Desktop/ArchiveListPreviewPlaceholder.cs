using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop;

internal sealed class ArchiveListPreviewPlaceholder : Border
{
    static ArchiveListPreviewPlaceholder() => AffectsMeasure<ArchiveListPreviewPlaceholder>(ArchiveAttachmentView.ThreadListPreviewSizeProperty);

    protected override Type StyleKeyOverride => typeof(Border);

    protected override Size MeasureOverride(Size availableSize)
    {
        int edge = GetValue(ArchiveAttachmentView.ThreadListPreviewSizeProperty);
        return new Size(edge, edge);
    }
}
