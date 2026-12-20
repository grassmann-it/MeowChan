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
    internal const int SettingsContentMaxWidthDefault = 1088, SettingsContentMaxWidthMinimum = 960, SettingsContentMaxWidthMaximum = 1600;
    private int _settingsContentMaxWidth = SettingsContentMaxWidthDefault;
    public int SettingsContentMaxWidth
    {
        get => _settingsContentMaxWidth;
        set => _settingsContentMaxWidth = Math.Clamp(value, SettingsContentMaxWidthMinimum, SettingsContentMaxWidthMaximum);
    }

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
        DensityPreset: CompactDensity ? DensityPreset.Compact : null,
        ReaderFontDip: string.Equals(ReadingFontSize, ThemeCustomization.DefaultReadingFontSize, StringComparison.Ordinal)
            ? null : ThemeCustomization.LegacyReaderFontDip(ReadingFontSize),
        SystemFontConfigKiB: SystemFontConfigKiB), PersonalAppearance);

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

    /// <summary>The Small/Normal/Large step matching the effective reader size, or null for a custom personal DIP outside 13/15/18.</summary>
    [JsonIgnore]
    internal string? EffectiveReadingFontSizeChoice =>
        ThemeCustomization.EffectiveReadingFontSizeChoice(ReadingFontSize, PersonalAppearance.ReaderFontDip);

    /// <summary>The reader body line-height factor (1.15–1.85): the personal percentage when set, else the built-in 1.45.</summary>
    [JsonIgnore]
    internal double EffectiveReaderLineHeightFactor =>
        ThemeCustomization.EffectiveReaderLineHeightFactor(PersonalAppearance.ReaderLineHeightPercent);

    /// <summary>Draft-only merge baseline captured by the settings editor so unrelated saves keep concurrent reader edits.</summary>
    [JsonIgnore]
    internal PersonalAppearance? SettingsBaselinePersonalAppearance { get; set; }

    /// <summary>
    /// Applies a Small/Normal/Large reader size choice through the same personal state as a direct DIP override:
    /// updates <see cref="ReadingFontSize"/> and clears any personal <see cref="PersonalAppearance.ReaderFontDip"/>
    /// so the chosen step takes effect immediately.
    /// </summary>
    internal void ChooseReadingFontSize(string value)
    {
        ReadingFontSize = value;
        if (PersonalAppearance.ReaderFontDip != null)
            PersonalAppearance = PersonalAppearance with { ReaderFontDip = null };
    }

    /// <summary>
    /// Applies the legacy compact-density toggle through the same personal state as a personal density scale:
    /// updates <see cref="CompactDensity"/> and clears any personal <see cref="PersonalAppearance.DensityPercent"/>
    /// so the toggle takes effect immediately.
    /// </summary>
    internal void ChooseCompactDensity(bool compact)
    {
        CompactDensity = compact;
        if (PersonalAppearance.DensityPercent != null)
            PersonalAppearance = PersonalAppearance with { DensityPercent = null };
    }

    /// <summary>Whether an area holds any personal override or non-default legacy setting belonging to it.</summary>
    internal bool HasPersonalChoice(PersonalAppearanceArea area) => PersonalAppearance.Has(area) || area switch
    {
        PersonalAppearanceArea.Density => CompactDensity,
        PersonalAppearanceArea.Reader => !string.Equals(ReadingFontSize, ThemeCustomization.DefaultReadingFontSize, StringComparison.Ordinal)
            || !string.Equals(ReaderPalette.Normalize(ReaderColorScheme), ReaderPalette.AppTheme, StringComparison.Ordinal),
        _ => false,
    };

    [JsonIgnore]
    internal int EffectiveReaderLineHeightPercent => PersonalAppearance.ReaderLineHeightPercent ?? PersonalAppearance.ReaderLineHeightPercentDefault;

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
