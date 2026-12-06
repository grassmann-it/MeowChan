using System;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// TH3: the one commit path of the colour dialog, the twin of <c>ShortcutBindingsCommit</c>: put the draft into a copy of the
/// committed profile, persist it through the window's settings path (which saves and applies it live, <c>ApplyAppearance</c>) or,
/// without one, save the profile and apply the colours here. When the callback publishes the committed profile, it owns the
/// final value. The caller checks <see cref="ThemeConfiguratorModel.CanApply"/> before committing the colours. The runtime
/// checks contrast again and keeps a refused variant on its built-in palette.
/// </summary>
internal static class ThemeColorsCommit
{
    internal static async Task CommitAsync(Config committed, ThemeColorOverrides draft, Func<Config, Task>? apply,
        bool applyPublishesConfig = false)
    {
        ArgumentNullException.ThrowIfNull(committed);
        ArgumentNullException.ThrowIfNull(draft);
        Config candidate = committed.Clone();
        candidate.ThemeOverrides = draft;
        if (apply != null)
        {
            await apply(candidate);
            if (applyPublishesConfig) return;
        }
        else
        {
            candidate.SaveConfig();
            ThemeRuntime.TryApplyConfiguration(candidate, out _);
        }
        committed.ThemeOverrides = candidate.ThemeOverrides;
    }

    /// <summary>
    /// TS-40: the commit path of the studio's non-colour values (text size, density preset, depth, motion, reader scheme): the same route as
    /// <see cref="CommitAsync"/> (a candidate copy, the window's settings path or a plain save). The caller commits only a changed set.
    /// </summary>
    internal static async Task CommitDimensionsAsync(Config committed, ThemeStudioDimensions dimensions, Func<Config, Task>? apply,
        bool applyPublishesConfig = false)
    {
        ArgumentNullException.ThrowIfNull(committed);
        ArgumentNullException.ThrowIfNull(dimensions);
        Config candidate = committed.Clone();
        dimensions.Normalized().WriteTo(candidate);
        if (apply != null)
        {
            await apply(candidate);
            if (applyPublishesConfig) return;
        }
        else
        {
            candidate.SaveConfig();
            ThemeRuntime.TryApplyConfiguration(candidate, out _);
        }
        ThemeStudioDimensions.From(candidate).WriteTo(committed);
    }
}
