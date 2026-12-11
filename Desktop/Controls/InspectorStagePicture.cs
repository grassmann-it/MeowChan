using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>The Downloads stage's media view and verified picture pipeline.</summary>
internal static class InspectorStagePicture
{
    internal static ReaderMediaSidebar Create(string name, bool docked = false, string emptyTitleKey = "detail.stage")
    {
        var picture = new ReaderMediaSidebar(keyboardActions: true, fitVideoFrame: true, frameOnly: true, stageFacts: docked)
        {
            Name = name, TitleKey = "detail.stage", PixelOwner = PreviewOwner.DownloadsSplit,
            EmptyKey = "detail.previewEmpty", EmptyTitleKey = emptyTitleKey, Focusable = true, FitDockFrame = docked
        };
        picture.UseDockStage();
        // r93: the Downloads and dialog stages use the Media page's quiet empty state (the reader's and Tagging's keep the
        // typography they share with their pages).
        picture.UseQuietEmptyState();
        return picture;
    }

    internal static Task LoadAsync(ReaderMediaSidebar view, GalleryEntry entry, string key, Size box, double scale,
        ReaderMediaLoadTicket ticket, GalleryFitPreferences fit, Func<bool> current, CancellationToken token,
        ThumbnailDecodeGate gate, InspectorVideoPosters videoPosters, Func<InspectorPostMediaPreload?>? takePreloaded = null,
        bool videoPlayable = true)
    {
        ReaderMediaSidebarImageLoad load = new(view, key, ticket, fit, current, token);
        return load.RunAsync(ReadAsync, picture =>
        {
            if (entry.Kind == SavedMediaKind.Video) view.SetImageVerification(true, entry);
            view.SetDetail(picture.Source is { } size ? MediaFactGrid.FormatDimensions(size.Width, size.Height) : string.Empty);
        }, authorizePicture: _ => Task.FromResult(current()));

        async Task<ReaderMediaSidebarContent> ReadAsync(CancellationToken ct)
        {
            if (!current()) return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
            if (entry.Kind == SavedMediaKind.Image)
            {
                if (takePreloaded?.Invoke() is { } preload)
                {
                    if (preload.Info.Pixels > fit.PreviewMaximumPixels)
                    {
                        GalleryImageCache.Shared.Release(preload.Bitmap);
                        throw new GalleryPreviewTooLargeException();
                    }
                    view.SetImageVerification(true, entry);
                    bool gif = string.Equals(preload.Info.Format, "GIF", StringComparison.OrdinalIgnoreCase);
                    return new ReaderMediaSidebarContent.Picture(preload.Bitmap, GalleryImageCache.Shared.Release,
                        preload.Info.StillFrame && !gif, new PixelSize(preload.Info.Width, preload.Info.Height), gif ? entry : null);
                }
                var target = ReaderMediaSidebarRules.PhysicalTarget(box, scale);
                return await load.ReadImageAsync(entry, new(target.Width, target.Height), ct, gate: gate);
            }
            InspectorVideoPoster poster = await videoPosters.LoadAsync(entry,
                InspectorVideoPosters.Target(box, scale), ThumbnailDecodePriority.Image, ct);
            if (current() && !ct.IsCancellationRequested) view.SetBottomVideoEntry(key, entry, poster.Duration);
            return poster.Bitmap is { } bitmap
                ? new ReaderMediaSidebarContent.Picture(bitmap, InspectorVideoPosters.Release, Playable: videoPlayable)
                : new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable", InspectorVideoPoster.PlaceholderText(entry, poster.Duration));
        }
    }
}
