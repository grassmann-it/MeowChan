using System;

namespace MeowChan;

/// <summary>The three video operating steps next to <see cref="GalleryVideoSeekStepSeconds"/>: short and long jump (seconds) and the volume wheel step (percent).</summary>
public readonly record struct VideoStepLimitOptions(int SeekShortSeconds, int SeekFarSeconds, int VolumeWheelStep)
{
    /// <summary>The options with every value clamped to its supported range.</summary>
    public VideoStepLimitOptions Clamped() => new(
        Math.Clamp(SeekShortSeconds, Config.GalleryVideoSeekShortSecondsMinimum, Config.GalleryVideoSeekShortSecondsMaximum),
        Math.Clamp(SeekFarSeconds, Config.GalleryVideoSeekFarSecondsMinimum, Config.GalleryVideoSeekFarSecondsMaximum),
        Math.Clamp(VolumeWheelStep, Config.GalleryVideoVolumeWheelStepMinimum, Config.GalleryVideoVolumeWheelStepMaximum));
}

public partial class Config
{
    internal const int GalleryVideoSeekShortSecondsDefault = 5, GalleryVideoSeekShortSecondsMinimum = 1, GalleryVideoSeekShortSecondsMaximum = 60;
    internal const int GalleryVideoSeekFarSecondsDefault = 30, GalleryVideoSeekFarSecondsMinimum = 5, GalleryVideoSeekFarSecondsMaximum = 300;
    internal const int GalleryVideoVolumeWheelStepDefault = 5, GalleryVideoVolumeWheelStepMinimum = 1, GalleryVideoVolumeWheelStepMaximum = 25;

    /// <summary>Seconds of the short video jump (the "video.seek-back"/"video.seek-forward" commands).</summary>
    public int GalleryVideoSeekShortSeconds { get; set; } = GalleryVideoSeekShortSecondsDefault;

    /// <summary>Seconds of the long video jump (the "video.seek-back-far"/"video.seek-forward-far" commands).</summary>
    public int GalleryVideoSeekFarSeconds { get; set; } = GalleryVideoSeekFarSecondsDefault;

    /// <summary>Percent of one volume mouse-wheel notch over a video.</summary>
    public int GalleryVideoVolumeWheelStep { get; set; } = GalleryVideoVolumeWheelStepDefault;

    internal VideoStepLimitOptions GetVideoStepLimitOptions() =>
        new VideoStepLimitOptions(GalleryVideoSeekShortSeconds, GalleryVideoSeekFarSeconds, GalleryVideoVolumeWheelStep).Clamped();

    internal void SetVideoStepLimitOptions(VideoStepLimitOptions options)
    {
        VideoStepLimitOptions clamped = options.Clamped();
        GalleryVideoSeekShortSeconds = clamped.SeekShortSeconds;
        GalleryVideoSeekFarSeconds = clamped.SeekFarSeconds;
        GalleryVideoVolumeWheelStep = clamped.VolumeWheelStep;
    }

    private void ClampVideoStepLimits() => SetVideoStepLimitOptions(GetVideoStepLimitOptions());

    private void ValidateVideoStepLimits()
    {
        if (GalleryVideoSeekShortSeconds is < GalleryVideoSeekShortSecondsMinimum or > GalleryVideoSeekShortSecondsMaximum)
            throw new ArgumentOutOfRangeException(nameof(GalleryVideoSeekShortSeconds), "GalleryVideoSeekShortSeconds is outside its supported range (" + GalleryVideoSeekShortSecondsMinimum + " to " + GalleryVideoSeekShortSecondsMaximum + ").");
        if (GalleryVideoSeekFarSeconds is < GalleryVideoSeekFarSecondsMinimum or > GalleryVideoSeekFarSecondsMaximum)
            throw new ArgumentOutOfRangeException(nameof(GalleryVideoSeekFarSeconds), "GalleryVideoSeekFarSeconds is outside its supported range (" + GalleryVideoSeekFarSecondsMinimum + " to " + GalleryVideoSeekFarSecondsMaximum + ").");
        if (GalleryVideoVolumeWheelStep is < GalleryVideoVolumeWheelStepMinimum or > GalleryVideoVolumeWheelStepMaximum)
            throw new ArgumentOutOfRangeException(nameof(GalleryVideoVolumeWheelStep), "GalleryVideoVolumeWheelStep is outside its supported range (" + GalleryVideoVolumeWheelStepMinimum + " to " + GalleryVideoVolumeWheelStepMaximum + ").");
    }

    private void CopyVideoStepLimitsFrom(Config source)
    {
        GalleryVideoSeekShortSeconds = source.GalleryVideoSeekShortSeconds;
        GalleryVideoSeekFarSeconds = source.GalleryVideoSeekFarSeconds;
        GalleryVideoVolumeWheelStep = source.GalleryVideoVolumeWheelStep;
    }
}
