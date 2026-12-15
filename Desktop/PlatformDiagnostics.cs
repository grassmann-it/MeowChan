using System;
using System.Collections.Generic;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop;

/// <summary>
/// Facts about the machine and the platform layer that a tester can read in Diagnostics and paste into a report. The entries
/// are always shown, after any request or problem; they are information, never a problem, and carry no retry or watch action. Texts are English on
/// purpose: they are pasted into reports, and nothing here contains a user name or a path.
/// </summary>
internal static class PlatformDiagnostics
{
    internal const string MotionKey = "platform:motion-signal";
    internal const string SummaryKey = "platform:summary";
    internal const string LogConfigurationKey = "platform:log-configuration";
    internal const string CompositorKey = "platform:linux-compositor";

    internal static IReadOnlyList<DiagnosticEntry> Entries()
    {
        OsMotionStatus motion = OsMotionSignal.Status;
        string summary = "OS reduce-motion signal: " + MotionSummary(motion);
        string effectiveLevel = MotionPolicy.Level switch
        {
            MotionLevel.Off => "OFF",
            MotionLevel.Reduced => "REDUCED",
            _ => "ON"
        };
        string envText = MotionPolicy.LevelFromEnvironment(Environment.GetEnvironmentVariable) is { } env
            ? env.ToString().ToLowerInvariant() : "unset";
        string details = summary + Environment.NewLine
            + "Effective: animations " + effectiveLevel + " (setting " + MotionPolicy.Setting
            + ", environment " + envText
            + ", highContrast " + (MotionPolicy.HighContrast ? "on" : "off")
            + ", batteryOrRdp " + (MotionPolicy.BatteryOrRdpConstrained ? "constrained" : "normal")
            + ", disableOnBatteryOrRdp " + (MotionPolicy.DisableEffectsOnBatteryOrRdp ? "on" : "off") + ")"
            + Environment.NewLine + "Detail: " + motion;
        List<DiagnosticEntry> entries = new();
        if (PlatformSummary.Line is { } line)
            entries.Add(new DiagnosticEntry(SummaryKey, Texts.T("diagnostics.platform"), "MeowChan", "Platform summary (paste into a report)", line, null)
            { Kind = DiagnosticKind.Information });
        entries.Add(
            new DiagnosticEntry(MotionKey, Texts.T("diagnostics.platform"), "MeowChan", summary, details, null)
            { Kind = DiagnosticKind.Information });
        // Level and limits only: the log folder path is deliberately not part of this line.
        DesktopLog.LogRetentionOptions retention = DesktopLog.ActiveRetention;
        string logLine = Texts.T("crashLog.retention.restartHint", DesktopLog.ActiveMinimumLevel,
            retention.FileSizeLimitBytes / (1024 * 1024), retention.RetainedFileCount, (int)retention.RetainedFileAge.TotalDays);
        entries.Add(new DiagnosticEntry(LogConfigurationKey, Texts.T("diagnostics.platform"), "Log", logLine,
            logLine + Environment.NewLine + DesktopLog.LogLevelEnvironmentVariable + ", " + DesktopLog.FileSizeMiBEnvironmentVariable + ", "
            + DesktopLog.RetainedFilesEnvironmentVariable + ", " + DesktopLog.RetainedDaysEnvironmentVariable, null)
        { Kind = DiagnosticKind.Information });
        if (OperatingSystem.IsLinux())
            entries.Add(CompositorEntry(LinuxCompositor.Current));
        return entries;
    }

    internal static DiagnosticEntry CompositorEntry(LinuxCompositorInfo compositor)
    {
        ArgumentNullException.ThrowIfNull(compositor);
        string blur = compositor.BlurSupport switch
        {
            LinuxBlurSupport.NativeBlurBehind => "native blur-behind (_KDE_NET_WM_BLUR_BEHIND_REGION)",
            LinuxBlurSupport.CompositorRule => "Transparent + compositor rule",
            _ when compositor.HasNoBlurWarning => "no blur on X11/XWayland (warning)",
            _ => "no blur detected"
        };
        string summary = $"Linux compositor: {compositor.Name} ({blur})";
        string details = summary + Environment.NewLine
            + $"Detection source: {compositor.DetectionSource}" + Environment.NewLine
            + $"WM_CLASS: {LinuxCompositor.WmClass}" + Environment.NewLine
            + $"Recommended opt-in level: {compositor.RecommendedOptInLevel}; auto-transparency allowed: {(compositor.AllowsAutoTransparency ? "yes" : "no")}" + Environment.NewLine
            + "Media viewer and LibVLC video surfaces always remain opaque.";
        return new DiagnosticEntry(CompositorKey, Texts.T("diagnostics.platform"), "MeowChan", summary, details, null)
        { Kind = DiagnosticKind.Information };
    }

    /// <summary>Short state word: tells "signal not read" apart from "signal says off".</summary>
    internal static string MotionSummary(OsMotionStatus status) => status.State switch
    {
        OsMotionState.DetectedOn => "detected ON",
        OsMotionState.DetectedOff => "detected OFF",
        OsMotionState.Unavailable => "UNAVAILABLE (" + status.Reason + ")",
        _ => "not read"
    };
}
