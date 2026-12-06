using System;

namespace MeowChan.Desktop.Effects;

/// <summary>FX-05/FX-07 settings passed into the viewer.</summary>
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

/// <summary>Why the viewer backdrop effect (blurred media or ambient glow) is currently inactive.</summary>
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

/// <summary>Evaluated presentation for the opaque-viewport blurred-media or ambient-glow backdrop layer.</summary>
internal readonly record struct ViewerBackdropDecision(
    bool Active,
    double BackdropOpacity,
    double ScrimOpacity,
    ViewerBackdropSuppression Suppression,
    string Mode = Config.ViewerBackdropModeSolid,
    bool LightThemeDamped = false)
{
    internal bool IsAmbient => Active && string.Equals(Mode, Config.ViewerBackdropModeAmbient, StringComparison.Ordinal);

    internal static ViewerBackdropDecision Inactive(
        ViewerBackdropSuppression reason,
        string mode = Config.ViewerBackdropModeSolid) =>
        new(
            Active: false,
            BackdropOpacity: 0,
            ScrimOpacity: 0,
            Suppression: reason,
            Mode: Config.NormalizeViewerBackdropMode(mode),
            LightThemeDamped: false);
}

/// <summary>
/// Pure fallback policy for FX-05 (blurred media) and FX-07 (ambient glow):
/// Section 5 settings, fallback chain, battery/power-saver/RDP guard, and light-theme damping.
/// When inactive, the viewer performs no downscaling, blurring, glow rendering, poster reads, or caching.
/// </summary>
internal static class ViewerBackdropPolicy
{
    internal const double DarkScrimOpacity = 0.42;
    internal const double LightScrimOpacity = 0.52;

    /// <summary>FX-07: ambient glow opacity multiplier on dark themes.</summary>
    internal const double DarkAmbientOpacityScale = 0.85;

    /// <summary>FX-07: ambient glow opacity multiplier on light themes (damped per Section 5 acceptance).</summary>
    internal const double LightAmbientOpacityScale = 0.42;

    internal static bool IsEffectMode(string? mode)
    {
        string normalized = Config.NormalizeViewerBackdropMode(mode);
        return string.Equals(normalized, Config.ViewerBackdropModeBlurredMedia, StringComparison.Ordinal)
            || string.Equals(normalized, Config.ViewerBackdropModeAmbient, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether the user requested an active viewer backdrop effect at non-zero intensity and the environment permits it.
    /// False means zero backdrop work should be started or retained.
    /// </summary>
    internal static bool WantsBackdrop(ViewerBackdropSettings settings, EffectsEnvironmentSnapshot environment) =>
        Evaluate(settings, environment, isLightTheme: false, mediaEligible: true).Active;

    /// <summary>Whether the configured mode and intensity ask for an effect before inspecting OS power/RDP signals.</summary>
    internal static bool IsConfiguredEnabled(ViewerBackdropSettings settings)
    {
        ViewerBackdropSettings normalized = settings.Normalize();
        return IsEffectMode(normalized.Mode) && normalized.IntensityPercent > 0;
    }

    internal static ViewerBackdropDecision Evaluate(
        ViewerBackdropSettings settings,
        EffectsEnvironmentSnapshot environment,
        bool isLightTheme,
        bool mediaEligible)
    {
        ViewerBackdropSettings normalized = settings.Normalize();
        if (!IsEffectMode(normalized.Mode))
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.ModeSolid, normalized.Mode);
        if (normalized.IntensityPercent <= 0)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.ZeroIntensity, normalized.Mode);
        if (environment.HighContrast)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.HighContrast, normalized.Mode);
        if (normalized.DisableOnBatteryOrRdp && (environment.OnBattery || environment.PowerSaver))
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.BatteryOrPowerSaver, normalized.Mode);
        if (normalized.DisableOnBatteryOrRdp && environment.RemoteSession)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.RemoteDesktop, normalized.Mode);
        if (!mediaEligible)
            return ViewerBackdropDecision.Inactive(ViewerBackdropSuppression.MediaUnsupported, normalized.Mode);

        double intensity = normalized.IntensityPercent / 100.0;
        if (string.Equals(normalized.Mode, Config.ViewerBackdropModeAmbient, StringComparison.Ordinal))
        {
            double ambientOpacity = intensity * (isLightTheme ? LightAmbientOpacityScale : DarkAmbientOpacityScale);
            return new ViewerBackdropDecision(
                Active: true,
                BackdropOpacity: ambientOpacity,
                ScrimOpacity: 0,
                Suppression: ViewerBackdropSuppression.None,
                Mode: Config.ViewerBackdropModeAmbient,
                LightThemeDamped: isLightTheme);
        }

        double scrimOpacity = isLightTheme ? LightScrimOpacity : DarkScrimOpacity;
        return new ViewerBackdropDecision(
            Active: true,
            BackdropOpacity: intensity,
            ScrimOpacity: scrimOpacity,
            Suppression: ViewerBackdropSuppression.None,
            Mode: Config.ViewerBackdropModeBlurredMedia,
            LightThemeDamped: false);
    }
}
