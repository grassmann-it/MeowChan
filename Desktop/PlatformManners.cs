using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Avalonia.Input;

namespace MeowChan.Desktop;

/// <summary>The desktop environment profile that governs platform manners (UIX-16).</summary>
internal enum PlatformDesktop
{
    Windows,
    MacOS,
    LinuxGnome,
    LinuxKde,
    LinuxOther,
}

/// <summary>Left-to-right placement of a dialog's primary action relative to Cancel/Close.</summary>
internal enum DialogButtonOrder
{
    /// <summary>Primary action left of Cancel/Close (Windows, Linux KDE).</summary>
    PrimaryLeft,
    /// <summary>Primary action right-most, right of Cancel/Close (macOS, Linux GNOME and other Linux desktops).</summary>
    PrimaryRight,
}

/// <summary>Outer window corner and title-bar chrome policy per platform.</summary>
internal enum PlatformWindowCorners
{
    /// <summary>Square corners via Windows 11 DWM DoNotRound, DWM border colour, snap layouts.</summary>
    SquareDwm,
    /// <summary>macOS documented exception: native traffic lights and native rounded corners.</summary>
    NativeMacException,
    /// <summary>Linux: square client content with own decoration and system title-bar fallback.</summary>
    SquareCustom,
}

/// <summary>Preferred translucent backdrop material on E2 chrome surfaces and its opaque fallback.</summary>
internal enum PlatformMaterialSurface
{
    /// <summary>Windows 11 Mica, otherwise opaque E2 surface.</summary>
    MicaOrOpaque,
    /// <summary>macOS Avalonia Vibrancy blur, otherwise opaque E2 surface.</summary>
    AvaloniaBlur,
    /// <summary>Linux KWin blur, otherwise opaque E2 surface with grain.</summary>
    KWinBlurOrOpaqueWithGrain,
}

/// <summary>Where the opt-in system accent color comes from on each platform.</summary>
internal enum SystemAccentSource
{
    WindowsSystemAccent,
    MacControlAccentColor,
    LinuxPortalAccentColor,
}

/// <summary>How keyboard shortcuts are formatted in menus, tooltips and help surfaces.</summary>
internal enum ShortcutDisplayStyle
{
    /// <summary>Localized text modifiers joined with "+" (Ctrl+…, Strg+…).</summary>
    TextWithPlus,
    /// <summary>Apple modifier glyphs in Apple order without "+" (⌃⌥⇧⌘).</summary>
    AppleGlyphs,
}

/// <summary>One row of the code-only platform manners table (design direction §4; never stored in a theme).</summary>
internal sealed record PlatformManner(
    PlatformDesktop Desktop,
    PlatformWindowCorners WindowCorners,
    PlatformMaterialSurface MaterialOnE2,
    DialogButtonOrder DialogButtons,
    SystemAccentSource SystemAccent,
    ShortcutDisplayStyle ShortcutDisplay,
    KeyModifiers PrimaryKeyModifier,
    bool HairlineOnePhysicalPixel)
{
    internal bool PrimaryActionLeft => DialogButtons == DialogButtonOrder.PrimaryLeft;
    internal bool SquareOuterWindow => WindowCorners != PlatformWindowCorners.NativeMacException;
    internal bool UsesAppleShortcutGlyphs => ShortcutDisplay == ShortcutDisplayStyle.AppleGlyphs;
}

/// <summary>
/// UIX-16: the one code-only table of platform manners (design direction §4). One token set across every OS, paired with
/// this small static table in code (never in a theme file) for outer window corners, E2 material fallback, dialog button
/// ordering, opt-in system accent source, shortcut glyph formatting and physical-pixel hairlines.
/// </summary>
internal static class PlatformManners
{
    private static readonly AsyncLocal<PlatformDesktop?> TestOverride = new();
    private static DialogButtonOrder? s_dialogOrder;

    internal static DialogButtonOrder CurrentDialogButtonOrder =>
        TestOverride.Value is { } desktop ? For(desktop).DialogButtons : s_dialogOrder ?? Current.DialogButtons;

    internal static DialogButtonOrder ResolveDialogButtonOrder(bool isWindows, bool isMacOS, string? desktop) =>
        For(DetectDesktop(isWindows, isMacOS, isLinux: !isWindows && !isMacOS,
            variable => variable == "XDG_CURRENT_DESKTOP" ? desktop : null)).DialogButtons;

    internal static void PinForTests(DialogButtonOrder order) => s_dialogOrder = order;

    internal static IDisposable Override(DialogButtonOrder order)
    {
        var scope = new DialogOrderScope(s_dialogOrder);
        s_dialogOrder = order;
        return scope;
    }

    private sealed class DialogOrderScope(DialogButtonOrder? previous) : IDisposable
    {
        public void Dispose() => s_dialogOrder = previous;
    }

    /// <summary>Immutable lookup table of all supported desktop profiles; allocated once per process.</summary>
    internal static IReadOnlyDictionary<PlatformDesktop, PlatformManner> Table { get; } = new Dictionary<PlatformDesktop, PlatformManner>
    {
        [PlatformDesktop.Windows] = new(
            PlatformDesktop.Windows,
            PlatformWindowCorners.SquareDwm,
            PlatformMaterialSurface.MicaOrOpaque,
            DialogButtonOrder.PrimaryLeft,
            SystemAccentSource.WindowsSystemAccent,
            ShortcutDisplayStyle.TextWithPlus,
            KeyModifiers.Control,
            HairlineOnePhysicalPixel: true),
        [PlatformDesktop.MacOS] = new(
            PlatformDesktop.MacOS,
            PlatformWindowCorners.NativeMacException,
            PlatformMaterialSurface.AvaloniaBlur,
            DialogButtonOrder.PrimaryRight,
            SystemAccentSource.MacControlAccentColor,
            ShortcutDisplayStyle.AppleGlyphs,
            KeyModifiers.Meta,
            HairlineOnePhysicalPixel: true),
        [PlatformDesktop.LinuxGnome] = new(
            PlatformDesktop.LinuxGnome,
            PlatformWindowCorners.SquareCustom,
            PlatformMaterialSurface.KWinBlurOrOpaqueWithGrain,
            DialogButtonOrder.PrimaryRight,
            SystemAccentSource.LinuxPortalAccentColor,
            ShortcutDisplayStyle.TextWithPlus,
            KeyModifiers.Control,
            HairlineOnePhysicalPixel: true),
        [PlatformDesktop.LinuxKde] = new(
            PlatformDesktop.LinuxKde,
            PlatformWindowCorners.SquareCustom,
            PlatformMaterialSurface.KWinBlurOrOpaqueWithGrain,
            DialogButtonOrder.PrimaryLeft,
            SystemAccentSource.LinuxPortalAccentColor,
            ShortcutDisplayStyle.TextWithPlus,
            KeyModifiers.Control,
            HairlineOnePhysicalPixel: true),
        [PlatformDesktop.LinuxOther] = new(
            PlatformDesktop.LinuxOther,
            PlatformWindowCorners.SquareCustom,
            PlatformMaterialSurface.KWinBlurOrOpaqueWithGrain,
            DialogButtonOrder.PrimaryRight,
            SystemAccentSource.LinuxPortalAccentColor,
            ShortcutDisplayStyle.TextWithPlus,
            KeyModifiers.Control,
            HairlineOnePhysicalPixel: true),
    }.ToFrozenDictionary();

    private static readonly PlatformDesktop DetectedDesktop = DetectDesktop(
        OperatingSystem.IsWindows(),
        OperatingSystem.IsMacOS(),
        OperatingSystem.IsLinux(),
        Environment.GetEnvironmentVariable);

    /// <summary>The running desktop profile (detected once at startup; tests may override per async flow).</summary>
    internal static PlatformDesktop CurrentDesktop => TestOverride.Value ?? DetectedDesktop;

    /// <summary>The active platform manners entry for the running desktop.</summary>
    internal static PlatformManner Current => For(CurrentDesktop);

    /// <summary>Looks up a desktop profile in the code-only table.</summary>
    internal static PlatformManner For(PlatformDesktop desktop) =>
        Table.TryGetValue(desktop, out PlatformManner? manner)
            ? manner
            : throw new ArgumentOutOfRangeException(nameof(desktop), desktop, "Unknown platform desktop.");

    /// <summary>
    /// Detects the desktop profile from OS flags and standard freedesktop environment variables without spawning subprocesses.
    /// On Linux, KDE/Plasma follows Windows dialog order (<see cref="DialogButtonOrder.PrimaryLeft"/>), while GNOME and other
    /// desktops keep the primary action right-most (<see cref="DialogButtonOrder.PrimaryRight"/>).
    /// </summary>
    internal static PlatformDesktop DetectDesktop(bool isWindows, bool isMacOS, bool isLinux, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (isWindows) return PlatformDesktop.Windows;
        if (isMacOS) return PlatformDesktop.MacOS;
        if (!isLinux) return PlatformDesktop.LinuxOther;

        string? currentDesktop = environment("XDG_CURRENT_DESKTOP");
        if (!string.IsNullOrWhiteSpace(currentDesktop))
        {
            foreach (string rawToken in currentDesktop.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (IsKdeName(rawToken)) return PlatformDesktop.LinuxKde;
                if (IsGnomeName(rawToken)) return PlatformDesktop.LinuxGnome;
            }
        }

        foreach (string variable in new[] { "XDG_SESSION_DESKTOP", "DESKTOP_SESSION" })
        {
            string? session = environment(variable)?.Trim();
            if (string.IsNullOrEmpty(session)) continue;
            if (IsKdeSession(session)) return PlatformDesktop.LinuxKde;
            if (IsGnomeSession(session)) return PlatformDesktop.LinuxGnome;
        }

        string? kdeFull = environment("KDE_FULL_SESSION")?.Trim();
        if (!string.IsNullOrEmpty(kdeFull)
            && !string.Equals(kdeFull, "0", StringComparison.Ordinal)
            && !string.Equals(kdeFull, "false", StringComparison.OrdinalIgnoreCase))
            return PlatformDesktop.LinuxKde;

        if (!string.IsNullOrWhiteSpace(environment("GNOME_DESKTOP_SESSION_ID")))
            return PlatformDesktop.LinuxGnome;

        return PlatformDesktop.LinuxOther;
    }

    private static bool IsKdeName(string token) =>
        token.Equals("KDE", StringComparison.OrdinalIgnoreCase)
        || token.Equals("PLASMA", StringComparison.OrdinalIgnoreCase)
        || token.StartsWith("KDE-", StringComparison.OrdinalIgnoreCase)
        || token.StartsWith("PLASMA-", StringComparison.OrdinalIgnoreCase);

    private static bool IsGnomeName(string token) =>
        token.Equals("GNOME", StringComparison.OrdinalIgnoreCase)
        || token.StartsWith("GNOME-", StringComparison.OrdinalIgnoreCase);

    private static bool IsKdeSession(string session) =>
        session.Contains("kde", StringComparison.OrdinalIgnoreCase)
        || session.Contains("plasma", StringComparison.OrdinalIgnoreCase);

    private static bool IsGnomeSession(string session) =>
        session.Contains("gnome", StringComparison.OrdinalIgnoreCase);

    /// <summary>DIP thickness that draws one physical pixel at <paramref name="renderScaling"/> (e.g. 0.8 at 125 %, 0.667 at 150 %).</summary>
    internal static double HairlineThickness(double renderScaling) =>
        double.IsFinite(renderScaling) && renderScaling > 0 ? 1.0 / renderScaling : 1.0;

    /// <summary>One-line diagnostic summary of a manner entry; contains no user names or file paths.</summary>
    internal static string Describe(PlatformManner manner)
    {
        ArgumentNullException.ThrowIfNull(manner);
        return string.Create(CultureInfo.InvariantCulture,
            $"desktop={manner.Desktop} | corners={manner.WindowCorners} | material={manner.MaterialOnE2} | dialogButtons={manner.DialogButtons} | accentSource={manner.SystemAccent} | shortcuts={manner.ShortcutDisplay}");
    }

    internal static IDisposable OverrideForTests(PlatformDesktop desktop)
    {
        var scope = new TestScope(TestOverride.Value);
        TestOverride.Value = desktop;
        return scope;
    }

    private sealed class TestScope(PlatformDesktop? previous) : IDisposable
    {
        public void Dispose() => TestOverride.Value = previous;
    }
}
