using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace MeowChan.Desktop;

/// <summary>Opt-in native border for shell windows only. Does not change their client composition or corners.</summary>
internal sealed class WindowsShellBorderColor
{
    private const uint DwmwaBorderColor = 34;
    private const uint WmDestroy = 0x0002, WmPowerBroadcast = 0x0218, WmWtsSessionChange = 0x02B1;
    private const int SmRemoteSession = 0x1000;
    private static readonly Guid PowerSavingStatus = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
    private static ConditionalWeakTable<Window, WindowsShellBorderColor>? _running;

    internal static bool IsSupported { get; } = WindowBorderColorPreference.IsSupported(
        OperatingSystem.IsWindows(), Environment.OSVersion.Version.Build);

    internal static void Apply(Window window, Config config)
    {
        if (!IsSupported) return;
        if (config.WindowBorderColor == WindowBorderColorPreference.Standard)
        {
            // An untouched Standard window never calls DWM or subscribes to anything.
            if (_running != null && _running.TryGetValue(window, out WindowsShellBorderColor? running)) running.Stop(restore: true);
            return;
        }
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: not 0 } handle) return;
        (_running ??= new()).GetValue(window, shell => new WindowsShellBorderColor(shell, handle.Handle))
            .Update(config.WindowBorderColor, config.DisableEffectsOnBatteryOrRemoteDesktop);
    }

    private readonly Window _window;
    private readonly nint _hwnd; // borrowed from Avalonia; valid up to WM_DESTROY
    private readonly IPlatformSettings? _platform;
    private string _preference = WindowBorderColorPreference.Standard;
    private bool _suppressOnBatteryOrRemote, _sessionNotifications, _refreshQueued, _stopped;
    private nint _powerNotification;
    private uint _applied = WindowBorderColorPreference.DwmDefault;

    private WindowsShellBorderColor(Window window, nint hwnd)
    {
        _window = window;
        _hwnd = hwnd;
        _platform = Application.Current?.PlatformSettings;
        window.Opened += OnActivation;
        window.Activated += OnActivation;
        window.Deactivated += OnActivation;
        window.Closed += OnClosed;
        window.PropertyChanged += OnWindowPropertyChanged;
        if (_platform != null) _platform.ColorValuesChanged += OnColorsChanged;
        Win32Properties.AddWndProcHookCallback(window, OnMessage);
    }

    private void Update(string preference, bool suppressOnBatteryOrRemote)
    {
        _preference = preference;
        _suppressOnBatteryOrRemote = suppressOnBatteryOrRemote;
        if (suppressOnBatteryOrRemote)
        {
            if (!_sessionNotifications)
                _sessionNotifications = WTSRegisterSessionNotification(_hwnd, 0) != 0; // current session only
            if (_powerNotification == 0)
                _powerNotification = RegisterPowerSettingNotification(_hwnd, in PowerSavingStatus, 0); // HWND recipient
        }
        else UnregisterNotifications();
        Refresh();
    }

    private void OnActivation(object? sender, EventArgs e) => Refresh();

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) Refresh();
    }

    private void OnColorsChanged(object? sender, PlatformColorValues values)
    {
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmDestroy) Stop(restore: false);
        else if (_suppressOnBatteryOrRemote && !_refreshQueued && message is (WmPowerBroadcast or WmWtsSessionChange))
        {
            // Observe the new system state outside the native window callback. Never handle the message.
            _refreshQueued = true;
            Dispatcher.UIThread.Post(() => { _refreshQueued = false; Refresh(); });
        }
        return 0;
    }

    private void Refresh()
    {
        if (_stopped) return;
        PlatformColorValues colors = _platform?.GetColorValues() ?? new PlatformColorValues();
        bool saverOrBattery = _suppressOnBatteryOrRemote && GetSystemPowerStatus(out SystemPowerStatus power) != 0
            && (power.AcLineStatus == 0 || power.SystemStatusFlag == 1);
        bool remote = _suppressOnBatteryOrRemote && GetSystemMetrics(SmRemoteSession) != 0;
        SetBorder(WindowBorderColorPreference.Resolve(_preference, _window.IsActive, colors.AccentColor1,
            _window.WindowState == WindowState.FullScreen, colors.ContrastPreference == ColorContrastPreference.High,
            _suppressOnBatteryOrRemote, saverOrBattery, remote));
    }

    private void SetBorder(uint color)
    {
        // A rejected/unsupported attribute leaves the native border alone. Only cache successful writes.
        if (color != _applied && DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, in color, sizeof(uint)) >= 0)
            _applied = color;
    }

    private void OnClosed(object? sender, EventArgs e) => Stop(restore: false);

    private void Stop(bool restore)
    {
        if (_stopped) return;
        _stopped = true;
        _running?.Remove(_window);
        UnregisterNotifications();
        Win32Properties.RemoveWndProcHookCallback(_window, OnMessage);
        _window.Opened -= OnActivation;
        _window.Activated -= OnActivation;
        _window.Deactivated -= OnActivation;
        _window.Closed -= OnClosed;
        _window.PropertyChanged -= OnWindowPropertyChanged;
        if (_platform != null) _platform.ColorValuesChanged -= OnColorsChanged;
        if (restore) SetBorder(WindowBorderColorPreference.DwmDefault);
    }

    private void UnregisterNotifications()
    {
        if (_sessionNotifications)
        {
            _sessionNotifications = false;
            _ = WTSUnRegisterSessionNotification(_hwnd);
        }
        if (_powerNotification != 0)
        {
            _ = UnregisterPowerSettingNotification(_powerNotification);
            _powerNotification = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, in uint value, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, in Guid setting, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int UnregisterPowerSettingNotification(nint handle);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern int WTSRegisterSessionNotification(nint hwnd, uint flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern int WTSUnRegisterSessionNotification(nint hwnd);
}
