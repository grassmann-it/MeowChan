using System;

namespace MeowChan.Desktop.Effects;

/// <summary>FX-05 settings passed into the viewer.</summary>
internal readonly record struct ViewerBackdropSettings(
    string Mode,
    int IntensityPercent,
    bool DisableOnBatteryOrRdp)
{
    internal static readonly ViewerBackdropSettings Default = new(
        Config.ViewerBackdropModeSolid,
        Config.ViewerBackdropIntensityPercentDefault,
        DisableOnBatteryOrRdp: Config.DisableEffectsOnBatteryOrRdpDefault);

    internal ViewerBackdropSettings Normalize() => new(
        Config.NormalizeViewerBackdropMode(Mode),
        Math.Clamp(IntensityPercent, Config.ViewerBackdropIntensityPercentMinimum, Config.ViewerBackdropIntensityPercentMaximum),
        DisableOnBatteryOrRdp);

    internal static ViewerBackdropSettings FromConfig(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new ViewerBackdropSettings(
            config.ViewerBackdropMode,
            config.ViewerBackdropIntensityPercent,
            config.DisableEffectsOnBatteryOrRdp).Normalize();
    }
}

/// <summary>Why the blurred viewer backdrop is currently inactive (for fallback verification and tests).</summary>
internal enum ViewerBackdropSuppression
{
    None,
    ModeSolid,
    ZeroIntensity,
    HighContrast,
    BatteryOrPowerSaver,
    RemoteDesktop,
    MediaUnsupported
}

/// <summary>Evaluated presentation for the opaque blurred-media backdrop layer.</summary>
internal readonly record struct ViewerBackdropDecision(
    bool Active,
    double BackdropOpacity,
    double ScrimOpacity,
    ViewerBackdropSuppression Suppression)
{
    internal static ViewerBackdropDecision Inactive(ViewerBackdropSuppression reason) =>
        new(Active: false, BackdropOpacity: 0, ScrimOpacity: 0, Suppression: reason);
}

/// <summary>
/// Pure fallback policy for FX-05 (Section 5: Einstellungen, Fallback-Kette, Effekte im Akkubetrieb/RDP aus).
/// When inactive, the viewer performs no downscaling, blurring, poster reads, or caching.
/// </summary>
internal static class ViewerBackdropPolicy
{
    internal const double DarkScrimOpacity = 0.42;
    internal const double LightScrimOpacity = 0.52;

    /// <summary>
    /// Whether the user requested the blurred backdrop at non-zero intensity and the environment permits it.
    /// False means zero backdrop work should be started or retained.
    /// </summary>
    internal static bool WantsBackdrop(ViewerBackdropSettings settings, EffectsEnvironmentSnapshot environment) =>
        Evaluate(settings, environment, isLightTheme: false, mediaEligible: true).Active;

    /// <summary>Whether the configured mode and intensity ask for the effect before inspecting OS power/RDP signals.</summary>
    internal static bool IsConfiguredEnabled(ViewerBackdropSettings settings)
    {
        ViewerBackdropSettings normalized = settings.Normalize();
        return string.Equals(normalized.Mode, Config.ViewerBackdropModeBlurredMedia, StringComparison.Ordinal)
            && normalized.IntensityPercent > 0;
    }

    internal static ViewerBackdropDecision Evaluate(
        ViewerBackdropSettings settings,
        EffectsEnvironmentSnapshot environment,
        bool isLightTheme,
        bool mediaEligible)
    {
        ViewerBackdropSettings normalized = settings.Normalize();
        if (!string.Equals(normalized.Mode, Config.ViewerBackdropModeBlurredMedia, StringComparison.Ordinal))
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.ModeSolid);
        if (normalized.IntensityPercent <= 0)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.ZeroIntensity);
        if (environment.HighContrast)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.HighContrast);
        if (normalized.DisableOnBatteryOrRdp && (environment.OnBattery || environment.PowerSaver))
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.BatteryOrPowerSaver);
        if (normalized.DisableOnBatteryOrRdp && environment.RemoteSession)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.RemoteDesktop);
        if (!mediaEligible)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.MediaUnsupported);

        double backdropOpacity = normalized.IntensityPercent / 100.0;
        double scrimOpacity = isLightTheme ? LightScrimOpacity : DarkScrimOpacity;
        return new ViewerBackdropDecision(Active: true, BackdropOpacity: backdropOpacity, ScrimOpacity: scrimOpacity, Suppression: ViewerBackdropSuppression.None);
    }
}
