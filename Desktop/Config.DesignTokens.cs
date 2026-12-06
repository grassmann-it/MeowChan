using System;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Motion;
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
    private string _motionEasing = MotionEasingTheme;
    private MotionCategorySwitches _motionCategories = MotionCategorySwitches.Default;

    /// <summary>"theme": the theme (or the built-in standard curve) decides; otherwise one of the allowlisted presets, which beats the theme.</summary>
    internal const string MotionEasingTheme = "theme";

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

    /// <summary>TS-25: the personal easing preset (<c>theme</c>, <c>standard</c>, <c>cubicOut</c>, <c>linear</c>); unknown values mean <c>theme</c>.</summary>
    public string MotionEasing
    {
        get => _motionEasing;
        set => _motionEasing = NormalizeMotionEasing(value);
    }

    /// <summary>TS-25: which groups of decorative motion run (all on by default). The system, the environment and a factor of 0 % still win.</summary>
    public MotionCategorySwitches MotionCategories
    {
        get => _motionCategories;
        set => _motionCategories = value ?? MotionCategorySwitches.Default;
    }

    internal static string NormalizeMotionEasing(string? value) =>
        MotionEasingCurve.TryParsePreset(value, out MotionEasingPreset preset)
            ? MotionEasingCurve.For(preset).Name
            : MotionEasingTheme;

    public int OverlayDepth
    {
        get => _overlayDepth;
        set => _overlayDepth = Math.Clamp(value, OverlayDepthMinimum, OverlayDepthMaximum);
    }

    [JsonIgnore]
    internal PersonalDesignOverrides PersonalDesignTokens => ThemeCustomization.WithAppearance(new(
        ElevationProfile: OverlayDepth == OverlayDepthDefault ? null : (ElevationProfile)OverlayDepth,
        TypePersonalScale: UiTextPercent == UiTextPercentDefault ? null : UiTextPercent / 100d,
        MotionScale: MotionDurationPercent == MotionDurationPercentDefault ? null : MotionDurationPercent / 100d,
        MotionEasing: MotionEasing != MotionEasingTheme && MotionEasingCurve.TryParsePreset(MotionEasing, out MotionEasingPreset easing) ? easing : null,
        SystemFontConfigKiB: SystemFontConfigKiB,
        DensityPreset: CompactDensity ? DensityPreset.Compact : null), PersonalAppearance);

    private PersonalAppearance _personalAppearance = PersonalAppearance.Default;

    /// <summary>TS-11: personal shape, density, font and reader choices; stored apart from every theme, so a theme switch never resets them.</summary>
    public PersonalAppearance PersonalAppearance
    {
        get => _personalAppearance;
        set => _personalAppearance = value?.Normalize() ?? PersonalAppearance.Default;
    }

    /// <summary>The reader text size in DIP: the personal size when set, else the legacy Small/Normal/Large choice (13/15/18) unchanged.</summary>
    [JsonIgnore]
    internal double EffectiveReaderFontDip => ThemeCustomization.EffectiveReaderFontDip(ReadingFontSize, PersonalAppearance.ReaderFontDip);

    [JsonIgnore]
    internal int EffectiveReaderLineHeightPercent => PersonalAppearance.ReaderLineHeightPercent ?? PersonalAppearance.ReaderLineHeightPercentDefault;

    internal PersonalAppearance? SettingsBaselineAppearance { get; set; }

    internal void ChooseReaderFontPreset(string preset)
    {
        ReadingFontSize = preset;
        if (PersonalAppearance.ReaderFontDip != null)
            PersonalAppearance = PersonalAppearance with { ReaderFontDip = null };
    }

    /// <summary>Resets one area to "the theme decides". The legacy settings of the area (compact flag, Small/Normal/Large, reader palette) go with it.</summary>
    internal void ResetPersonalAppearance(PersonalAppearanceArea area)
    {
        PersonalAppearance = PersonalAppearance.Reset(area);
        if (area == PersonalAppearanceArea.Density) CompactDensity = false;
        else if (area == PersonalAppearanceArea.Reader)
        {
            ReadingFontSize = ThemeCustomization.DefaultReadingFontSize;
            ReaderColorScheme = ReaderPalette.AppTheme;
        }
    }
}
