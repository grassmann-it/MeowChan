using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Styling;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop;

/// <summary>Read-only visual preferences peeked from <c>settings.json</c> before opening the profile.</summary>
internal sealed record StartupAppearance(
    string? Language,
    string? Theme,
    ThemeColorOverrides ThemeOverrides,
    bool FollowSystemAccent,
    string MascotMode)
{
    internal static StartupAppearance Empty { get; } =
        new(null, null, ThemeColorOverrides.Empty, false, Config.MascotModeBuiltin);
}

/// <summary>Pure selection and formatting rules for the 1.2.0 startup splash dialog.</summary>
internal static class StartupSplashPresentation
{
    internal static readonly IReadOnlyList<string> HintKeys = Array.AsReadOnly(new[]
    {
        "startup.splash.hint.toolbars",
        "startup.splash.hint.themes",
        "startup.splash.hint.dragDrop",
        "startup.splash.hint.markDelete",
        "startup.splash.hint.whatsNew",
        "startup.splash.hint.notifications"
    });

    internal static string AppVersion(Assembly? assembly = null)
    {
        Assembly target = assembly ?? typeof(StartupSplashPresentation).Assembly;
        string? informational = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            string trimmed = informational.Split('+', 2)[0].Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return target.GetName().Version?.ToString(3) ?? "1.2.0";
    }

    internal static TaglineEntry? PickTagline(IReadOnlyList<TaglineEntry> pool, DateOnly today, Random random, string? preferredId = null)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(random);
        if (pool.Count == 0) return null;
        if (!string.IsNullOrEmpty(preferredId))
        {
            TaglineEntry? existing = pool.FirstOrDefault(entry => string.Equals(entry.Id, preferredId, StringComparison.Ordinal));
            if (existing != null) return existing;
        }
        TaglineEntry[] eligible = pool
            .Where(entry => entry.Category != TaglineCategory.Seasonal || (entry.Season is { } season && season.Includes(today)))
            .ToArray();
        if (eligible.Length == 0) return pool[random.Next(pool.Count)];
        return eligible[random.Next(eligible.Length)];
    }

    internal static string PickHintKey(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        return HintKeys[random.Next(HintKeys.Count)];
    }

    /// <summary>
    /// The primary app logo is always shown. The companion cat appears only when mascots are enabled and not replaced
    /// by a stored custom mascot package.
    /// </summary>
    internal static bool ShowsCompanionCat(string? mascotMode, bool hasOwnMascot) => Config.NormalizeMascotMode(mascotMode) switch
    {
        Config.MascotModeHidden => false,
        Config.MascotModeCustom => !hasOwnMascot,
        _ => true
    };

    internal static ThemeVariant ComplementaryBuiltInVariant(ThemeVariant? variant) =>
        ThemePreference.IsDark(variant) ? ThemeVariant.Light : ThemeVariant.Dark;

    /// <summary>Clamps a known determinate ratio to [0, 1]; returns null for unknown or non-finite values.</summary>
    internal static double? NormalizeProgress(double? fraction)
    {
        if (fraction is not { } value || double.IsNaN(value) || double.IsInfinity(value)) return null;
        return Math.Clamp(value, 0d, 1d);
    }

    /// <summary>
    /// Pre-applying contrast-checked overrides lets the startup dialog use the saved accent immediately without
    /// consuming MainWindow's startup contrast-fallback notification for rejected overrides.
    /// </summary>
    internal static bool CanPreApplyThemeOverrides(ThemeColorOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        if (overrides.IsEmpty) return false;
        ThemePreview? dark = ThemeRuntime.Preview(ThemeVariant.Dark, overrides.ColorsFor(ThemeTokenTheme.Dark));
        ThemePreview? light = ThemeRuntime.Preview(ThemeVariant.Light, overrides.ColorsFor(ThemeTokenTheme.Light));
        return dark?.Accepted == true && light?.Accepted == true;
    }
}
