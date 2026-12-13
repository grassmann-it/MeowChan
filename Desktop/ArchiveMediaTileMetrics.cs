namespace MeowChan.Desktop;

internal readonly record struct ArchiveTileAppearance(double CellWidth, double CellHeight, double PreviewHeight)
{
    internal double PictureWidth => CellWidth - WorkspaceMetrics.Space8;
}

internal static class ArchiveTileMetrics
{
    internal const double SmallPreviewHeight = MediaTileMetrics.SmallPreviewHeight,
        MediumPreviewHeight = MediaTileMetrics.MediumPreviewHeight, LargePreviewHeight = MediaTileMetrics.LargePreviewHeight;
    internal const double CaptionHeight = 68;
    internal const double BelowPreview = CaptionHeight + WorkspaceMetrics.Space8;
    internal static ArchiveTileAppearance Standard { get; } = For(MediaTileSize.Medium);

    internal static ArchiveTileAppearance For(MediaTileSize size)
    {
        (double width, double preview) = size switch
        {
            MediaTileSize.Small => (MediaTileMetrics.SmallCellWidth, SmallPreviewHeight),
            MediaTileSize.Large => (MediaTileMetrics.LargeCellWidth, LargePreviewHeight),
            _ => (MediaTileMetrics.MediumCellWidth, MediumPreviewHeight)
        };
        return new ArchiveTileAppearance(width, preview + BelowPreview, preview);
    }
}
