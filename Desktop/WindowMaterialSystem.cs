using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;

namespace MeowChan.Desktop;

// Queried for manual effect choices. The X11 probe
// reads the compositor selection and KWin's Blur effect announcement from the
// root (not an environment hint that can remain set after a WM change).
internal static class WindowMaterialSystem
{
    internal static bool SupportsMicaAlt => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    internal static WindowMaterialWindowsMonitor WindowsMonitor { get; } = new(WindowsReduceTransparency);

    internal static WindowMaterialCapabilities Capabilities()
    {
        var platform = WindowMaterialPolicy.Platform;
        if (OperatingSystem.IsWindows())
            return new(platform, Windows11: OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
                WindowsAcrylic: OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134), WindowsMicaAlt: SupportsMicaAlt);
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return new(platform);
        try
        {
            nint display = XOpenDisplay(null);
            if (display == 0) return new(platform);
            try
            {
                nint cm = XInternAtom(display, "_NET_WM_CM_S" + XDefaultScreen(display), 1);
                bool composited = cm != 0 && XGetSelectionOwner(display, cm) != 0;
                nint blur = composited ? XInternAtom(display, "_KDE_NET_WM_BLUR_BEHIND_REGION", 1) : 0;
                return new(platform, KWinBlur: blur != 0 && HasRootProperty(display, blur), X11Composited: composited);
            }
            finally { XCloseDisplay(display); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return new(platform); }
    }

    private static bool HasRootProperty(nint display, nint atom)
    {
        int result = XGetWindowProperty(display, XDefaultRootWindow(display), atom, 0, 1, 0, atom,
            out nint type, out int format, out nuint count, out _, out nint data);
        try { return result == 0 && type == atom && format == 8 && count != 0; }
        finally { if (data != 0) XFree(data); }
    }

    // The OS "reduce transparency" preference: Windows "Transparency effects" off, macOS "Reduce transparency".
    // GNOME/KDE expose no equivalent switch, so Linux reports false. Best effort, never throws.
    internal static bool ReadReducedTransparency()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("EnableTransparency") is int enabled && enabled == 0;
            }
            if (OperatingSystem.IsMacOS())
                return SendBool(SendObject(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace")),
                    sel_registerName("accessibilityDisplayShouldReduceTransparency")) != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException
            or DllNotFoundException or EntryPointNotFoundException) { }
        return false;
    }

    internal static WindowMaterialEnvironment ReadEnvironment(bool checkBatteryAndRemote)
    {
        bool reducedTransparency = !OperatingSystem.IsWindows() && ReadReducedTransparency();
        bool highContrast = Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        if (OperatingSystem.IsWindows())
        {
            bool hasPower = GetSystemPowerStatus(out var power);
            return new(highContrast, hasPower && power.SystemStatusFlag == 1,
                checkBatteryAndRemote && hasPower && power.AcLineStatus == 0,
                checkBatteryAndRemote && GetSystemMetrics(0x1000) != 0, // SM_REMOTESESSION
                ReducedTransparency: WindowsMonitor.ReduceTransparency);
        }
        if (OperatingSystem.IsMacOS())
        {
            nint workspace = SendObject(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
            nint process = SendObject(objc_getClass("NSProcessInfo"), sel_registerName("processInfo"));
            return new(highContrast || SendBool(workspace, sel_registerName("accessibilityDisplayShouldIncreaseContrast")) != 0,
                OperatingSystem.IsMacOSVersionAtLeast(12) && SendBool(process, sel_registerName("isLowPowerModeEnabled")) != 0,
                checkBatteryAndRemote && MacOnBattery(), false, reducedTransparency);
        }
        if (OperatingSystem.IsLinux())
            return new(highContrast || LinuxHighContrast(), false, checkBatteryAndRemote && LinuxOnBattery(),
                checkBatteryAndRemote && Environment.GetEnvironmentVariable("XRDP_SESSION") == "1", reducedTransparency);
        return new(highContrast, false, false, false, reducedTransparency);
    }

    private static bool MacOnBattery()
    {
        nint sources = IOPSCopyPowerSourcesInfo();
        if (sources == 0) return false;
        try
        {
            nint type = IOPSGetProvidingPowerSourceType(sources);
            return type != 0 && CFStringGetLength(type) == "Battery Power".Length
                && CFStringGetCharacterAtIndex(type, 0) == 'B'; // IOKit: AC Power, Battery Power, UPS Power
        }
        finally { CFRelease(sources); }
    }

    private static bool LinuxOnBattery()
    {
        try
        {
            foreach (string supply in Directory.EnumerateDirectories("/sys/class/power_supply"))
            {
                // Exclude controller, keyboard and other peripheral batteries.
                if (ReadSysfs(supply, "type") == "Battery" && ReadSysfs(supply, "scope") != "Device"
                    && ReadSysfs(supply, "status") == "Discharging") return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static string? ReadSysfs(string supply, string attribute)
    {
        try { return File.ReadAllText(Path.Combine(supply, attribute)).Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool LinuxHighContrast()
    {
        if (Environment.GetEnvironmentVariable("GTK_THEME") is string theme && theme.Contains("HighContrast", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            // GNOME's accessibility option is not exposed by every Avalonia portal backend.
            nint source = g_settings_schema_source_get_default();
            if (source == 0) return false;
            nint schema = g_settings_schema_source_lookup(source, "org.gnome.desktop.a11y.interface", 1);
            if (schema == 0) return false;
            try
            {
                if (g_settings_schema_has_key(schema, "high-contrast") == 0) return false;
                nint settings = g_settings_new_full(schema, 0, 0);
                if (settings == 0) return false;
                try { return g_settings_get_boolean(settings, "high-contrast") != 0; }
                finally { g_object_unref(settings); }
            }
            finally { g_settings_schema_unref(schema); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private static bool WindowsReduceTransparency()
    {
        try
        {
            uint size = sizeof(uint);
            int status = RegGetValueW(HkeyCurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", RrfRtRegDword, out _, out uint enabled, ref size);
            return status == 0 && enabled == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private const uint RrfRtRegDword = 0x00000010;
    // Win32 HKEY_CURRENT_USER = ((HKEY)(ULONG_PTR)((LONG)0x80000001)), sign-extended on 64-bit Windows.
    private static readonly nint HkeyCurrentUser = unchecked((nint)(int)0x80000001);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(nint hkey, string subKey, string value, uint flags, out uint type, out uint data, ref uint size);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_getClass(string name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint sel_registerName(string name);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] private static extern nint SendObject(nint receiver, nint selector);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] private static extern byte SendBool(nint receiver, nint selector);
    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")] private static extern nint IOPSCopyPowerSourcesInfo();
    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")] private static extern nint IOPSGetProvidingPowerSourceType(nint sources);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern nint CFStringGetLength(nint value);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern ushort CFStringGetCharacterAtIndex(nint value, nint index);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(nint value);

    [DllImport("libgio-2.0.so.0")] private static extern nint g_settings_schema_source_get_default();
    [DllImport("libgio-2.0.so.0")] private static extern nint g_settings_schema_source_lookup(nint source, string id, int recursive);
    [DllImport("libgio-2.0.so.0")] private static extern int g_settings_schema_has_key(nint schema, string key);
    [DllImport("libgio-2.0.so.0")] private static extern nint g_settings_new_full(nint schema, nint backend, nint path);
    [DllImport("libgio-2.0.so.0")] private static extern int g_settings_get_boolean(nint settings, string key);
    [DllImport("libgio-2.0.so.0")] private static extern void g_settings_schema_unref(nint schema);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(nint obj);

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
