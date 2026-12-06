using System;
using System.Threading;

namespace MeowChan;

public partial class Config
{
    internal const int GalleryImageFileMiBDefault = 64, GalleryImageFileMiBMinimum = 1, GalleryImageFileMiBMaximum = 256;
    internal const int GalleryImageMegapixelsDefault = 80, GalleryImageMegapixelsMinimum = 1, GalleryImageMegapixelsMaximum = 120;
    internal const int GalleryAnimationFileMiBDefault = 64, GalleryAnimationFileMiBMinimum = 1, GalleryAnimationFileMiBMaximum = 128;
    internal const int GalleryAnimationMegapixelsDefault = 16, GalleryAnimationMegapixelsMinimum = 1, GalleryAnimationMegapixelsMaximum = 24;
    internal const int GalleryAnimationFramesDefault = 1024, GalleryAnimationFramesMinimum = 1, GalleryAnimationFramesMaximum = 2048;
    internal const int VideoPreviewFileMiBDefault = 512, VideoPreviewFileMiBMinimum = 1, VideoPreviewFileMiBMaximum = 2048;

    public int GalleryImageFileMiB { get; set; } = GalleryImageFileMiBDefault;
    public int GalleryImageMegapixels { get; set; } = GalleryImageMegapixelsDefault;
    public int GalleryAnimationFileMiB { get; set; } = GalleryAnimationFileMiBDefault;
    public int GalleryAnimationMegapixels { get; set; } = GalleryAnimationMegapixelsDefault;
    public int GalleryAnimationFrames { get; set; } = GalleryAnimationFramesDefault;
    public int VideoPreviewFileMiB { get; set; } = VideoPreviewFileMiBDefault;

    internal MediaDecoderOptions GetMediaDecoderOptions() => new(GalleryImageFileMiB, GalleryImageMegapixels,
        GalleryAnimationFileMiB, GalleryAnimationMegapixels, GalleryAnimationFrames, VideoPreviewFileMiB);

    internal void SetMediaDecoderOptions(MediaDecoderOptions options)
    {
        GalleryImageFileMiB = options.ImageMiB;
        GalleryImageMegapixels = options.ImageMP;
        GalleryAnimationFileMiB = options.AnimationMiB;
        GalleryAnimationMegapixels = options.AnimationMP;
        GalleryAnimationFrames = options.AnimationFrames;
        VideoPreviewFileMiB = options.VideoMiB;
    }

    internal sealed record MediaDecoderOptions(int ImageMiB, int ImageMP, int AnimationMiB, int AnimationMP,
        int AnimationFrames, int VideoMiB)
    {
        internal static MediaDecoderOptions Default { get; } = new(GalleryImageFileMiBDefault, GalleryImageMegapixelsDefault,
            GalleryAnimationFileMiBDefault, GalleryAnimationMegapixelsDefault, GalleryAnimationFramesDefault, VideoPreviewFileMiBDefault);
        private static MediaDecoderOptions _current = Default;

        // Publish all bounds together for consumers that run on background workers.
        internal static MediaDecoderOptions Current => Volatile.Read(ref _current);
        internal static void Configure(MediaDecoderOptions options) => Volatile.Write(ref _current, options.Clamped());

        internal MediaDecoderOptions Clamped() => new(
            Math.Clamp(ImageMiB, GalleryImageFileMiBMinimum, GalleryImageFileMiBMaximum),
            Math.Clamp(ImageMP, GalleryImageMegapixelsMinimum, GalleryImageMegapixelsMaximum),
            Math.Clamp(AnimationMiB, GalleryAnimationFileMiBMinimum, GalleryAnimationFileMiBMaximum),
            Math.Clamp(AnimationMP, GalleryAnimationMegapixelsMinimum, GalleryAnimationMegapixelsMaximum),
            Math.Clamp(AnimationFrames, GalleryAnimationFramesMinimum, GalleryAnimationFramesMaximum),
            Math.Clamp(VideoMiB, VideoPreviewFileMiBMinimum, VideoPreviewFileMiBMaximum));

        internal long ImageBytes => ImageMiB * 1048576L;
        internal long ImagePixels => ImageMP * 1_000_000L;
        internal long AnimationBytes => AnimationMiB * 1048576L;
        internal long AnimationPixels => AnimationMP * 1_000_000L;
        internal long VideoBytes => VideoMiB * 1048576L;
    }
}
