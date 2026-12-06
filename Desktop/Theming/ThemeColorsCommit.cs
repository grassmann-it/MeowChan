using System;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Persists a single profile candidate for the theme studio. The window's settings path owns publication when available.
/// The caller checks <see cref="ThemeConfiguratorModel.CanApply"/> before committing colours.
/// </summary>
internal static class ThemeColorsCommit
{
    internal static async Task CommitAsync(Config committed, ThemeColorOverrides? draft, Func<Config, Task>? apply,
        bool applyPublishesConfig = false, ThemeStudioDimensions? dimensions = null)
    {
        ArgumentNullException.ThrowIfNull(committed);
        Config candidate = committed.Clone();
        if (draft != null) candidate.ThemeOverrides = draft;
        await CommitCandidateAsync(committed, candidate, apply, applyPublishesConfig, dimensions, colorsChanged: draft != null);
        if (apply == null) ThemeRuntime.TryApplyConfiguration(committed, out _);
    }

    internal static async Task CommitCandidateAsync(Config committed, Config candidate, Func<Config, Task>? apply,
        bool applyPublishesConfig, ThemeStudioDimensions? dimensions, bool colorsChanged = false, bool userThemeChanged = false)
    {
        dimensions?.Normalized().WriteTo(candidate);
        if (apply != null)
        {
            await apply(candidate);
            if (applyPublishesConfig) return;
        }
        else candidate.SaveConfig();

        if (colorsChanged) committed.ThemeOverrides = candidate.ThemeOverrides;
        if (userThemeChanged)
        {
            committed.UserThemes = candidate.UserThemes;
            committed.Theme = candidate.Theme;
        }
        if (dimensions != null) ThemeStudioDimensions.From(candidate).WriteTo(committed);
    }
}
