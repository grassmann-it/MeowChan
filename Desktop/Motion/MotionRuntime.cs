using System;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Motion;

/// <summary>TS-25: the three groups of decorative motion a user can switch off one by one.</summary>
internal enum MotionCategory
{
    /// <summary>Hover and press colour fades on buttons, toggles and filter chips.</summary>
    Feedback,
    /// <summary>Fades of in-window surfaces: overlays, the reader navigation bar, the media sidebar, filmstrip arrows.</summary>
    Surfaces,
    /// <summary>Entrances of content: images that arrive late, new filter chips, toasts and the reader jump highlight.</summary>
    Content
}

/// <summary>The saved on/off state of each <see cref="MotionCategory"/> (all on by default; immutable value).</summary>
public sealed record MotionCategorySwitches(bool Feedback = true, bool Surfaces = true, bool Content = true)
{
    public static MotionCategorySwitches Default { get; } = new();

    internal bool IsEnabled(MotionCategory category) => category switch
    {
        MotionCategory.Feedback => Feedback,
        MotionCategory.Surfaces => Surfaces,
        MotionCategory.Content => Content,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    };

    internal MotionCategorySwitches With(MotionCategory category, bool enabled) => category switch
    {
        MotionCategory.Feedback => this with { Feedback = enabled },
        MotionCategory.Surfaces => this with { Surfaces = enabled },
        MotionCategory.Content => this with { Content = enabled },
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    };
}

/// <summary>
/// TS-25: what moves, how long and with which curve. The factor and the easing preset are resolved with the other design tokens
/// (<see cref="ThemeTokenResolver"/>: built-in, theme, personal; at most 300 ms), the category switches are a personal choice.
/// Nothing here can override <see cref="MotionPolicy"/>: when the environment (<c>MEOWCHAN_MOTION=off</c>), the setting "Off", the
/// operating system or a factor of 0 % says off, every category is off. Styles ask through the classes <c>motion-off-feedback</c>,
/// <c>-surfaces</c> and <c>-content</c> that <see cref="MotionPolicy.Apply"/> keeps on every TopLevel; C# callers ask <see cref="IsOff"/>.
/// No per-frame work: a change re-publishes classes and token resources once.
/// </summary>
internal static class MotionRuntime
{
    /// <summary>The absolute ceiling for any single transition, whatever the factor, theme or caller says.</summary>
    internal static readonly TimeSpan Ceiling = TimeSpan.FromMilliseconds(DesignTokenBounds.MotionMaxDurationMs);

    private static MotionCategorySwitches _switches = MotionCategorySwitches.Default;

    internal static MotionCategorySwitches Switches => _switches;

    internal static string OffClass(MotionCategory category) => category switch
    {
        MotionCategory.Feedback => "motion-off-feedback",
        MotionCategory.Surfaces => "motion-off-surfaces",
        MotionCategory.Content => "motion-off-content",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    };

    /// <summary>True when <paramref name="category"/> must not move now (policy and factor 0 first, then the category switch).</summary>
    internal static bool IsOff(MotionCategory category) => MotionPolicy.DecorationsOff || !_switches.IsEnabled(category);

    /// <summary>The NormalOpacity transition duration for this control's effective variant and category.</summary>
    internal static TimeSpan NormalDuration(Control control, MotionCategory category)
    {
        if (IsOff(category)) return TimeSpan.Zero;
        if (control.TryFindResource(DesignTokenKeys.MotionNormalDuration, control.ActualThemeVariant, out object? value)
            && value is TimeSpan duration)
            return duration;
        return DesignTokenRuntime.Current(control.ActualThemeVariant).Motion.Normal;
    }

    /// <summary>The pure form of <see cref="IsOff"/>, for tests: policy off, factor 0 or the category switched off.</summary>
    internal static bool IsOff(bool policyOff, MotionCategorySwitches switches, MotionCategory category) =>
        policyOff || !switches.IsEnabled(category);

    /// <summary>Applies the saved switches; a change re-evaluates every open window and popup through <see cref="MotionPolicy.Refresh"/>.</summary>
    internal static void SetCategories(MotionCategorySwitches? switches)
    {
        MotionCategorySwitches next = switches ?? MotionCategorySwitches.Default;
        if (next == _switches) return;
        _switches = next;
        MotionPolicy.Refresh();
    }

    /// <summary>Puts or removes the three category classes on the TopLevel that hosts <paramref name="target"/>. Called by <see cref="MotionPolicy.Apply"/>.</summary>
    internal static void ApplyClasses(StyledElement target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Classes.Set(OffClass(MotionCategory.Feedback), !_switches.Feedback);
        target.Classes.Set(OffClass(MotionCategory.Surfaces), !_switches.Surfaces);
        target.Classes.Set(OffClass(MotionCategory.Content), !_switches.Content);
    }

    /// <summary>The factor currently resolved for the active theme variant (0 when the system asks for reduced motion).</summary>
    internal static double Scale => Application.Current is { } app
        ? DesignTokenRuntime.Current(app.ActualThemeVariant).Motion.Scale
        : DesignTokenBounds.MotionScaleDefault;

    /// <summary>A nominal duration after the factor, never longer than <see cref="Ceiling"/> and never negative.</summary>
    internal static TimeSpan Scaled(TimeSpan nominal) => Scaled(nominal, Scale);

    internal static TimeSpan Scaled(TimeSpan nominal, double scale)
    {
        double ms = nominal.TotalMilliseconds * Math.Clamp(scale, DesignTokenBounds.MotionScaleMin, DesignTokenBounds.MotionScaleMax);
        return TimeSpan.FromMilliseconds(Math.Clamp(Math.Round(ms, MidpointRounding.AwayFromZero), 0, DesignTokenBounds.MotionMaxDurationMs));
    }
}
