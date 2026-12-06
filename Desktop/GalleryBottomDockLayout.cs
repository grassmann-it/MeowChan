using System;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.Desktop;

internal static class GalleryBottomDockLayout
{
    internal static BottomDockFitContext Resolve(double galleryWidth, int minPictureHeight,
        double overlayFooterHeight, double topFilmstripHeight, double inlineTransportHeight, bool nativeVideo)
    {
        double reserve = Height(overlayFooterHeight) + Height(topFilmstripHeight) + Height(inlineTransportHeight);
        return new(galleryWidth,
            Math.Clamp(minPictureHeight, Config.GalleryMinPictureHeightMinimum, Config.GalleryMinPictureHeightMaximum),
            reserve, nativeVideo);
    }

    private static double Height(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
