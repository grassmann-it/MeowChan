using System;
using Avalonia.Controls.Notifications;

namespace MeowChan.Desktop.Feedback;

/// <summary>
/// How long a shell toast stays: confirmations leave quickly, warnings stay longer and errors keep the
/// toast open (they also persist in the shell banner and the diagnostics history). A toast that
/// offers an action stays long enough to use it. Longer texts get proportionally more reading time.
/// </summary>
internal static class ToastDuration
{
    internal static readonly TimeSpan Action = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan Warning = TimeSpan.FromSeconds(6);
    internal static readonly TimeSpan Minimum = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan Maximum = TimeSpan.FromSeconds(8);
    private const int ShortTextLength = 40;
    private const int CharactersPerExtraSecond = 25;

    /// <summary>Null leaves expiry to explicit dismissal. Errors stay open even when they carry an action.</summary>
    internal static TimeSpan? For(NotificationType type, int textLength, bool hasAction, bool persistAction = false)
    {
        if (type == NotificationType.Error) return null;
        if (hasAction) return persistAction ? null : Action;
        return type switch
        {
            NotificationType.Warning => Warning,
            _ => Reading(textLength)
        };
    }

    /// <summary>Same decision with the profile's feedback limits (f-H3); null leaves expiry to explicit dismissal.</summary>
    internal static TimeSpan? For(NotificationType type, int textLength, bool hasAction, Config.FeedbackLimitOptions options,
        bool persistAction = false)
    {
        Config.FeedbackLimitOptions clamped = options.Clamped();
        if (type == NotificationType.Error) return null;
        if (hasAction) return persistAction ? null : TimeSpan.FromSeconds(clamped.ToastActionSeconds);
        return type switch
        {
            NotificationType.Warning => TimeSpan.FromSeconds(clamped.ToastWarningSeconds),
            // The maximum follows the minimum so the reading time below never clamps with min > max.
            _ => Reading(textLength, clamped.ToastMinimumSeconds, Math.Max(clamped.ToastMinimumSeconds, clamped.ToastMaximumSeconds))
        };
    }

    private static TimeSpan Reading(int textLength)
    {
        double extra = Math.Max(0, textLength - ShortTextLength) / (double)CharactersPerExtraSecond;
        TimeSpan value = Minimum + TimeSpan.FromSeconds(extra);
        return value > Maximum ? Maximum : value;
    }

    private static TimeSpan Reading(int textLength, int minimumSeconds, int maximumSeconds)
    {
        double extra = Math.Max(0, textLength - ShortTextLength) / (double)CharactersPerExtraSecond;
        return TimeSpan.FromSeconds(Math.Clamp(minimumSeconds + extra, minimumSeconds, maximumSeconds));
    }
}
