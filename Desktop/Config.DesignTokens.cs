using System;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class Config
{
    internal const int UiTextPercentDefault = (int)(DesignTokenBounds.TypePersonalScaleDefault * 100),
        UiTextPercentMinimum = (int)(DesignTokenBounds.TypePersonalScaleMin * 100),
        UiTextPercentMaximum = (int)(DesignTokenBounds.TypePersonalScaleMax * 100);
    internal const int MotionDurationPercentDefault = (int)(DesignTokenBounds.MotionScaleDefault * 100),
        MotionDurationPercentMinimum = (int)(DesignTokenBounds.MotionScaleMin * 100),
        MotionDurationPercentMaximum = (int)(DesignTokenBounds.MotionScaleMax * 100);
    internal const int OverlayDepthDefault = (int)ElevationProfile.Standard,
        OverlayDepthMinimum = (int)ElevationProfile.Flat, OverlayDepthMaximum = (int)ElevationProfile.Standard;

    private int _uiTextPercent = UiTextPercentDefault;
    private int _motionDurationPercent = MotionDurationPercentDefault;
    private int _overlayDepth = OverlayDepthDefault;

    public int UiTextPercent
    {
        get => _uiTextPercent;
        set => _uiTextPercent = Math.Clamp(value, UiTextPercentMinimum, UiTextPercentMaximum);
    }

    public int MotionDurationPercent
    {
        get => _motionDurationPercent;
        set => _motionDurationPercent = Math.Clamp(value, MotionDurationPercentMinimum, MotionDurationPercentMaximum);
    }

    public int OverlayDepth
    {
        get => _overlayDepth;
        set => _overlayDepth = Math.Clamp(value, OverlayDepthMinimum, OverlayDepthMaximum);
    }

    [JsonIgnore]
    internal PersonalDesignOverrides PersonalDesignTokens => new(
        ElevationProfile: OverlayDepth == OverlayDepthDefault ? null : (ElevationProfile)OverlayDepth,
        TypePersonalScale: UiTextPercent == UiTextPercentDefault ? null : UiTextPercent / 100d,
        MotionScale: MotionDurationPercent == MotionDurationPercentDefault ? null : MotionDurationPercent / 100d,
        DensityPreset: CompactDensity ? DensityPreset.Compact : null);
}
