using System;
using System.Threading;
using MeowChan.Desktop;

namespace MeowChan;

public partial class Config
{
    internal const int GalleryImageFileMiBDefault = 64, GalleryImageFileMiBMinimum = 1, GalleryImageFileMiBMaximum = 256;
    internal const int GalleryImageMegapixelsDefault = 80, GalleryImageMegapixelsMinimum = 1, GalleryImageMegapixelsMaximum = 120;
    internal const int GalleryAnimationFileMiBDefault = 64, GalleryAnimationFileMiBMinimum = 1, GalleryAnimationFileMiBMaximum = 128;
    internal const int GalleryAnimationMegapixelsDefault = 16, GalleryAnimationMegapixelsMinimum = 1, GalleryAnimationMegapixelsMaximum = 24;
    internal const int GalleryAnimationFramesDefault = 1024, GalleryAnimationFramesMinimum = 1, GalleryAnimationFramesMaximum = 2048;
    internal const int VideoPreviewFileMiBDefault = 512, VideoPreviewFileMiBMinimum = 1, VideoPreviewFileMiBMaximum = 2048;

    internal const int BackgroundOriginalMiBDefault = 16, BackgroundOriginalMiBMinimum = 0, BackgroundOriginalMiBMaximum = 64;
    internal const int BackgroundDecodeMiBDefault = 64, BackgroundDecodeMiBMinimum = 8, BackgroundDecodeMiBMaximum = 256;
    internal const int ThumbnailCacheMiBDefault = 64, ThumbnailCacheMiBMinimum = 8, ThumbnailCacheMiBMaximum = 256;
    internal const int InspectorPosterCacheMiBDefault = 32, InspectorPosterCacheMiBMinimum = 8, InspectorPosterCacheMiBMaximum = 256;
    internal const int ActivePreviewMiBDefault = 32, ActivePreviewMiBMinimum = 8, ActivePreviewMiBMaximum = 128;
    internal const int PosterPreviewInputMiBDefault = 8, PosterPreviewInputMiBMinimum = 4, PosterPreviewInputMiBMaximum = 32;

    public int BackgroundOriginalMiB { get; set; } = BackgroundOriginalMiBDefault;
    public int BackgroundDecodeMiB { get; set; } = BackgroundDecodeMiBDefault;
    public int ThumbnailCacheMiB { get; set; } = ThumbnailCacheMiBDefault;
    public int InspectorPosterCacheMiB { get; set; } = InspectorPosterCacheMiBDefault;
    public int ActivePreviewMiB { get; set; } = ActivePreviewMiBDefault;
    public int PosterPreviewInputMiB { get; set; } = PosterPreviewInputMiBDefault;

    public int GalleryImageFileMiB { get; set; } = GalleryImageFileMiBDefault;
    public int GalleryImageMegapixels { get; set; } = GalleryImageMegapixelsDefault;
    public int GalleryAnimationFileMiB { get; set; } = GalleryAnimationFileMiBDefault;
    public int GalleryAnimationMegapixels { get; set; } = GalleryAnimationMegapixelsDefault;
    public int GalleryAnimationFrames { get; set; } = GalleryAnimationFramesDefault;
    public int VideoPreviewFileMiB { get; set; } = VideoPreviewFileMiBDefault;

    internal MediaDecoderOptions GetMediaDecoderOptions() => new(GalleryImageFileMiB, GalleryImageMegapixels,
        GalleryAnimationFileMiB, GalleryAnimationMegapixels, GalleryAnimationFrames, VideoPreviewFileMiB,
        BackgroundOriginalMiB, BackgroundDecodeMiB, ThumbnailCacheMiB, InspectorPosterCacheMiB, ActivePreviewMiB, PosterPreviewInputMiB);

    internal void SetMediaDecoderOptions(MediaDecoderOptions options)
    {
        GalleryImageFileMiB = options.ImageMiB;
        GalleryImageMegapixels = options.ImageMP;
        GalleryAnimationFileMiB = options.AnimationMiB;
        GalleryAnimationMegapixels = options.AnimationMP;
        GalleryAnimationFrames = options.AnimationFrames;
        VideoPreviewFileMiB = options.VideoMiB;
        BackgroundOriginalMiB = options.BackgroundOriginalMiB;
        BackgroundDecodeMiB = options.BackgroundDecodeMiB;
        ThumbnailCacheMiB = options.ThumbnailCacheMiB;
        InspectorPosterCacheMiB = options.InspectorPosterCacheMiB;
        ActivePreviewMiB = options.ActivePreviewMiB;
        PosterPreviewInputMiB = options.PosterPreviewInputMiB;
    }

    internal sealed record MediaDecoderOptions(int ImageMiB, int ImageMP, int AnimationMiB, int AnimationMP,
        int AnimationFrames, int VideoMiB,
        int BackgroundOriginalMiB = BackgroundOriginalMiBDefault, int BackgroundDecodeMiB = BackgroundDecodeMiBDefault,
        int ThumbnailCacheMiB = ThumbnailCacheMiBDefault, int InspectorPosterCacheMiB = InspectorPosterCacheMiBDefault,
        int ActivePreviewMiB = ActivePreviewMiBDefault, int PosterPreviewInputMiB = PosterPreviewInputMiBDefault)
    {
        internal static MediaDecoderOptions Default { get; } = new(GalleryImageFileMiBDefault, GalleryImageMegapixelsDefault,
            GalleryAnimationFileMiBDefault, GalleryAnimationMegapixelsDefault, GalleryAnimationFramesDefault, VideoPreviewFileMiBDefault);
        private static MediaDecoderOptions _current = Default;

        // Publish all bounds together for consumers that run on background workers.
        internal static MediaDecoderOptions Current => Volatile.Read(ref _current);
        internal static void Configure(MediaDecoderOptions options)
        {
            options = options.Clamped();
            GalleryImageDecoder.BackgroundOriginals.BudgetBytes = options.BackgroundOriginalMiB * 1048576L;
            PixelDecodeAdmission.Shared.BudgetBytes = options.BackgroundDecodeMiB * 1048576L;
            VideoPosterCache.PreviewInputs.BudgetBytes = options.PosterPreviewInputMiB * 1048576L;
            Volatile.Write(ref _current, options);
        }

        internal MediaDecoderOptions Clamped() => new(
            Math.Clamp(ImageMiB, GalleryImageFileMiBMinimum, GalleryImageFileMiBMaximum),
            Math.Clamp(ImageMP, GalleryImageMegapixelsMinimum, GalleryImageMegapixelsMaximum),
            Math.Clamp(AnimationMiB, GalleryAnimationFileMiBMinimum, GalleryAnimationFileMiBMaximum),
            Math.Clamp(AnimationMP, GalleryAnimationMegapixelsMinimum, GalleryAnimationMegapixelsMaximum),
            Math.Clamp(AnimationFrames, GalleryAnimationFramesMinimum, GalleryAnimationFramesMaximum),
            Math.Clamp(VideoMiB, VideoPreviewFileMiBMinimum, VideoPreviewFileMiBMaximum),
            Math.Clamp(BackgroundOriginalMiB, BackgroundOriginalMiBMinimum, BackgroundOriginalMiBMaximum),
            Math.Clamp(BackgroundDecodeMiB, BackgroundDecodeMiBMinimum, BackgroundDecodeMiBMaximum),
            Math.Clamp(ThumbnailCacheMiB, ThumbnailCacheMiBMinimum, ThumbnailCacheMiBMaximum),
            Math.Clamp(InspectorPosterCacheMiB, InspectorPosterCacheMiBMinimum, InspectorPosterCacheMiBMaximum),
            Math.Clamp(ActivePreviewMiB, ActivePreviewMiBMinimum, ActivePreviewMiBMaximum),
            Math.Clamp(PosterPreviewInputMiB, PosterPreviewInputMiBMinimum, PosterPreviewInputMiBMaximum));

        internal long ImageBytes => ImageMiB * 1048576L;
        internal long ImagePixels => ImageMP * 1_000_000L;
        internal long AnimationBytes => AnimationMiB * 1048576L;
        internal long AnimationPixels => AnimationMP * 1_000_000L;
        internal long VideoBytes => VideoMiB * 1048576L;
    }
}
