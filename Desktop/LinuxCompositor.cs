using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Linux compositor or window-manager families relevant for window transparency and blur.</summary>
internal enum LinuxCompositorKind
{
    Unknown,
    KWin,
    Hyprland,
    Sway,
    Niri,
    Wayfire,
    Picom,
    Gnome
}

/// <summary>How a detected Linux compositor blurs behind transparent window chrome.</summary>
internal enum LinuxBlurSupport
{
    None,
    /// <summary>KWin honors <c>_KDE_NET_WM_BLUR_BEHIND_REGION</c> requested by Avalonia's <c>Blur</c> level.</summary>
    NativeBlurBehind,
    /// <summary>Requires <c>Transparent</c> plus user compositor rules matching <see cref="LinuxCompositor.WmClass"/>.</summary>
    CompositorRule
}

/// <summary>Names read from the active X11 display when environment variables alone do not identify the compositor.</summary>
internal sealed record X11CompositorProbe(string? WindowManagerName, string? CompositeManagerName);

/// <summary>Result of Linux compositor detection together with its blur capabilities and guidance keys.</summary>
internal sealed record LinuxCompositorInfo(
    LinuxCompositorKind Kind,
    string Name,
    LinuxBlurSupport BlurSupport,
    bool HasNoBlurWarning,
    string DetectionSource)
{
    /// <summary>Only KWin supports automatic <c>Blur</c> under Linux X11/XWayland without compositor config edits.</summary>
    internal bool SupportsNativeBlur => BlurSupport == LinuxBlurSupport.NativeBlurBehind;

    /// <summary>Compositors that blur <c>Transparent</c> windows via user config/rules using <see cref="LinuxCompositor.WmClass"/>.</summary>
    internal bool SupportsCompositorRuleBlur => BlurSupport == LinuxBlurSupport.CompositorRule;

    /// <summary><c>Transparent</c> without native blur must never be selected automatically.</summary>
    internal bool AllowsAutoTransparency => SupportsNativeBlur;

    internal WindowTransparencyLevel RecommendedOptInLevel => BlurSupport switch
    {
        LinuxBlurSupport.NativeBlurBehind => WindowTransparencyLevel.Blur,
        LinuxBlurSupport.CompositorRule => WindowTransparencyLevel.Transparent,
        _ => WindowTransparencyLevel.None
    };

    internal string NameKey => Kind switch
    {
        LinuxCompositorKind.KWin => "effects.linux.compositor.kwin",
        LinuxCompositorKind.Hyprland => "effects.linux.compositor.hyprland",
        LinuxCompositorKind.Sway => "effects.linux.compositor.sway",
        LinuxCompositorKind.Niri => "effects.linux.compositor.niri",
        LinuxCompositorKind.Wayfire => "effects.linux.compositor.wayfire",
        LinuxCompositorKind.Picom => "effects.linux.compositor.picom",
        LinuxCompositorKind.Gnome => "effects.linux.compositor.gnome",
        _ => "effects.linux.compositor.unknown"
    };

    internal string GuidanceKey => Kind switch
    {
        LinuxCompositorKind.KWin => "effects.linux.guidance.kwin",
        LinuxCompositorKind.Hyprland or LinuxCompositorKind.Sway or LinuxCompositorKind.Niri
            or LinuxCompositorKind.Wayfire or LinuxCompositorKind.Picom => "effects.linux.guidance.rule",
        LinuxCompositorKind.Gnome => "effects.linux.guidance.gnome",
        _ => "effects.linux.guidance.unknown"
    };

    internal string RecipeKey => Kind switch
    {
        LinuxCompositorKind.KWin => "effects.linux.recipe.kwin",
        LinuxCompositorKind.Hyprland => "effects.linux.recipe.hyprland",
        LinuxCompositorKind.Sway => "effects.linux.recipe.sway",
        LinuxCompositorKind.Niri => "effects.linux.recipe.niri",
        LinuxCompositorKind.Wayfire => "effects.linux.recipe.wayfire",
        LinuxCompositorKind.Picom => "effects.linux.recipe.picom",
        LinuxCompositorKind.Gnome => "effects.linux.recipe.gnome",
        _ => "effects.linux.recipe.unknown"
    };

    internal string LocalizedName() => Texts.T(NameKey);

    internal string LocalizedGuidance() => BlurSupport == LinuxBlurSupport.CompositorRule
        ? Texts.T(GuidanceKey, LocalizedName(), LinuxCompositor.WmClass)
        : Texts.T(GuidanceKey);

    internal string LocalizedRecipe() => Kind is LinuxCompositorKind.KWin or LinuxCompositorKind.Gnome
        ? Texts.T(RecipeKey)
        : Texts.T(RecipeKey, LinuxCompositor.WmClass);
}

/// <summary>
/// Best-effort Linux compositor detection (KWin, Hyprland, Sway/SwayFX, niri, Wayfire, picom, GNOME).
/// Pure environment evaluation is separated from the optional X11 display probe so tests and isolated Xvfb runs
/// remain deterministic and never inherit a host compositor from outside the active display.
/// </summary>
internal static class LinuxCompositor
{
    /// <summary>Explicit X11/XWayland <c>WM_CLASS</c> configured on <c>X11PlatformOptions.WmClass</c> and used in Help recipes.</summary>
    internal const string WmClass = "MeowChan";

    private static readonly Lazy<LinuxCompositorInfo> CachedCurrent = new(DetectCurrent);

    internal static LinuxCompositorInfo Current => CachedCurrent.Value;

    internal static LinuxCompositorInfo DetectCurrent() => OperatingSystem.IsLinux()
        ? DetectLinux(Environment.GetEnvironmentVariable, ProbeX11)
        : Info(LinuxCompositorKind.Unknown, "non-linux");

    internal static LinuxCompositorInfo DetectLinux(Func<string, string?> environment, Func<X11CompositorProbe?>? x11Probe = null)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (HasValue(environment("HYPRLAND_INSTANCE_SIGNATURE")))
            return Info(LinuxCompositorKind.Hyprland, "env:HYPRLAND_INSTANCE_SIGNATURE");
        if (HasValue(environment("NIRI_SOCKET")))
            return Info(LinuxCompositorKind.Niri, "env:NIRI_SOCKET");
        if (HasValue(environment("WAYFIRE_SOCKET")))
            return Info(LinuxCompositorKind.Wayfire, "env:WAYFIRE_SOCKET");
        if (HasValue(environment("SWAYSOCK")))
            return Info(LinuxCompositorKind.Sway, "env:SWAYSOCK");

        // Prioritize active X11 display evidence over inherited desktop session variables.
        // An isolated Xvfb or Openbox session can inherit a KDE env from the login manager
        // while only displaying on :99; probing the live display resolves the real compositor.
        if (x11Probe != null && HasValue(environment("DISPLAY")))
        {
            X11CompositorProbe? probe = SafeProbe(x11Probe);
            if (probe != null)
            {
                if (MatchName(probe.CompositeManagerName) is { } cmKind)
                    return Info(cmKind, "x11:cm");
                if (MatchName(probe.WindowManagerName) is { } wmKind)
                    return Info(wmKind, "x11:wm");
            }
        }

        foreach (string variable in new[] { "XDG_CURRENT_DESKTOP", "XDG_SESSION_DESKTOP", "DESKTOP_SESSION" })
        {
            if (ParseDesktopValue(environment(variable)) is { } desktopKind)
                return Info(desktopKind, "env:" + variable);
        }

        if (IsTruthy(environment("KDE_FULL_SESSION")) || HasValue(environment("KDE_SESSION_VERSION")))
            return Info(LinuxCompositorKind.KWin, "env:KDE_SESSION");

        return Info(LinuxCompositorKind.Unknown, "none");
    }

    internal static LinuxCompositorInfo Info(LinuxCompositorKind kind, string detectionSource) => kind switch
    {
        LinuxCompositorKind.KWin => new(kind, "KWin", LinuxBlurSupport.NativeBlurBehind, HasNoBlurWarning: false, detectionSource),
        LinuxCompositorKind.Hyprland => new(kind, "Hyprland", LinuxBlurSupport.CompositorRule, HasNoBlurWarning: false, detectionSource),
        LinuxCompositorKind.Sway => new(kind, "Sway / SwayFX", LinuxBlurSupport.CompositorRule, HasNoBlurWarning: false, detectionSource),
        LinuxCompositorKind.Niri => new(kind, "niri", LinuxBlurSupport.CompositorRule, HasNoBlurWarning: false, detectionSource),
        LinuxCompositorKind.Wayfire => new(kind, "Wayfire", LinuxBlurSupport.CompositorRule, HasNoBlurWarning: false, detectionSource),
        LinuxCompositorKind.Picom => new(kind, "picom", LinuxBlurSupport.CompositorRule, HasNoBlurWarning: false, detectionSource),
        LinuxCompositorKind.Gnome => new(kind, "GNOME", LinuxBlurSupport.None, HasNoBlurWarning: true, detectionSource),
        _ => new(LinuxCompositorKind.Unknown, "Unknown", LinuxBlurSupport.None, HasNoBlurWarning: false, detectionSource)
    };

    internal static LinuxCompositorKind? ParseDesktopValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string[] tokens = value.Split(new[] { ':', ';', ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in tokens)
        {
            string lower = token.ToLowerInvariant();
            switch (lower)
            {
                case "hyprland": return LinuxCompositorKind.Hyprland;
                case "niri": return LinuxCompositorKind.Niri;
                case "sway":
                case "swayfx": return LinuxCompositorKind.Sway;
                case "wayfire": return LinuxCompositorKind.Wayfire;
                case "kde":
                case "plasma":
                case "kwin": return LinuxCompositorKind.KWin;
                case "gnome":
                case "gnome-classic":
                case "gnome-flashback":
                case "gnome-xorg": return LinuxCompositorKind.Gnome;
                case "picom": return LinuxCompositorKind.Picom;
            }
        }
        return null;
    }

    internal static LinuxCompositorKind? MatchName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Contains("picom", StringComparison.OrdinalIgnoreCase)
            || name.Contains("compton", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.Picom;
        if (name.Contains("kwin", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.KWin;
        if (name.Contains("hyprland", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.Hyprland;
        if (name.Contains("sway", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.Sway;
        if (name.Contains("niri", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.Niri;
        if (name.Contains("wayfire", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.Wayfire;
        if (name.Contains("gnome", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mutter", StringComparison.OrdinalIgnoreCase))
            return LinuxCompositorKind.Gnome;
        return null;
    }

    private static bool HasValue(string? value) => !string.IsNullOrWhiteSpace(value);

    private static bool IsTruthy(string? value) => value?.Trim().ToLowerInvariant() is "1" or "true" or "yes";

    private static X11CompositorProbe? SafeProbe(Func<X11CompositorProbe?> probe)
    {
        try { return probe(); }
        catch (Exception) { return null; }
    }

    private static X11CompositorProbe? ProbeX11()
    {
        if (!OperatingSystem.IsLinux()) return null;
        nint display = XOpenDisplay(null);
        if (display == 0) return null;
        try
        {
            nint root = XDefaultRootWindow(display);
            nint netWmName = XInternAtom(display, "_NET_WM_NAME", 1);
            nint wmName = XInternAtom(display, "WM_NAME", 1);
            nint netWmPid = XInternAtom(display, "_NET_WM_PID", 1);
            nint supportingWmCheck = XInternAtom(display, "_NET_SUPPORTING_WM_CHECK", 1);

            string? wmDisplayName = null;
            if (supportingWmCheck != 0 && ReadWindowProperty(display, root, supportingWmCheck) is { } wmWindow && wmWindow != 0)
                wmDisplayName = ReadWindowName(display, wmWindow, netWmName, wmName, netWmPid);

            int screen = XDefaultScreen(display);
            nint cmAtom = XInternAtom(display, $"_NET_WM_CM_S{screen}", 1);
            string? cmDisplayName = null;
            if (cmAtom != 0)
            {
                nint cmOwner = XGetSelectionOwner(display, cmAtom);
                if (cmOwner != 0)
                    cmDisplayName = ReadWindowName(display, cmOwner, netWmName, wmName, netWmPid);
            }

            return new X11CompositorProbe(wmDisplayName, cmDisplayName);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    private static string? ReadWindowName(nint display, nint window, nint netWmName, nint wmName, nint netWmPid)
    {
        if (netWmName != 0 && ReadTextProperty(display, window, netWmName) is { Length: > 0 } utf8Name)
            return utf8Name;
        if (wmName != 0 && ReadTextProperty(display, window, wmName) is { Length: > 0 } legacyName)
            return legacyName;
        if (netWmPid != 0 && ReadCardinalProperty(display, window, netWmPid) is > 0 and int pid)
            return ReadProcComm(pid);
        return null;
    }

    private static nint? ReadWindowProperty(nint display, nint window, nint atom)
    {
        int result = XGetWindowProperty(display, window, atom, 0, 1, 0, 33 /* XA_WINDOW */,
            out nint type, out int format, out nuint count, out _, out nint data);
        try
        {
            return result == 0 && type == 33 && format == 32 && count == 1 && data != 0
                ? Marshal.ReadIntPtr(data)
                : null;
        }
        finally
        {
            if (data != 0) XFree(data);
        }
    }

    private static int? ReadCardinalProperty(nint display, nint window, nint atom)
    {
        int result = XGetWindowProperty(display, window, atom, 0, 1, 0, 6 /* XA_CARDINAL */,
            out nint type, out int format, out nuint count, out _, out nint data);
        try
        {
            return result == 0 && type == 6 && format == 32 && count == 1 && data != 0
                ? (int)((long)Marshal.ReadIntPtr(data) & 0x7FFFFFFF)
                : null;
        }
        finally
        {
            if (data != 0) XFree(data);
        }
    }

    private static string? ReadTextProperty(nint display, nint window, nint atom)
    {
        int result = XGetWindowProperty(display, window, atom, 0, 64, 0, 0 /* AnyPropertyType */,
            out _, out int format, out nuint count, out _, out nint data);
        try
        {
            if (result != 0 || format != 8 || count == 0 || data == 0) return null;
            int length = (int)Math.Min(count, 256);
            byte[] buffer = new byte[length];
            Marshal.Copy(data, buffer, 0, length);
            return Encoding.UTF8.GetString(buffer).TrimEnd('\0');
        }
        finally
        {
            if (data != 0) XFree(data);
        }
    }

    private static string? ReadProcComm(int pid)
    {
        try
        {
            string path = $"/proc/{pid}/comm";
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern int XDefaultScreen(nint display);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] private static extern nint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport("libX11.so.6")] private static extern nint XGetSelectionOwner(nint display, nint selection);
    [DllImport("libX11.so.6")] private static extern int XGetWindowProperty(nint display, nint window, nint property,
        nint offset, nint length, int delete, nint requestedType, out nint actualType, out int actualFormat,
        out nuint itemCount, out nuint bytesAfter, out nint data);
    [DllImport("libX11.so.6")] private static extern int XFree(nint data);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
}
