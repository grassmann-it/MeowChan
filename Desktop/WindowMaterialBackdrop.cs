using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace MeowChan.Desktop;

internal interface IWindowMaterialBackdrop
{
    bool TryApplyMicaAlt(Window window, bool dark);
    void ClearMicaAlt(Window window);
}

internal sealed class DwmWindowMaterialBackdrop : IWindowMaterialBackdrop
{
    internal static readonly DwmWindowMaterialBackdrop Instance = new();

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_AUTO = 0;
    private const int DWMSBT_TABBEDWINDOW = 4;

    public bool TryApplyMicaAlt(Window window, bool dark)
    {
        nint hwnd = Hwnd(window);
        if (hwnd == 0) return false;

        // Negative margins extend the DWM frame behind the entire client area.
        var margins = new Margins(-1, -1, -1, -1);
        try
        {
            return SetAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, dark ? 1 : 0) >= 0
                && DwmExtendFrameIntoClientArea(hwnd, in margins) >= 0
                && SetAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_TABBEDWINDOW) >= 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    public void ClearMicaAlt(Window window)
    {
        nint hwnd = Hwnd(window);
        if (hwnd == 0) return;

        try
        {
            SetAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_AUTO);
            // Avalonia defers its margin update while the native window is hidden.
            if (!window.IsVisible)
            {
                Margins margins = default;
                DwmExtendFrameIntoClientArea(hwnd, in margins);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }

        // Let Avalonia recompute its native margins from the current chrome and window state.
        window.PlatformImpl?.SetExtendClientAreaToDecorationsHint(window.ExtendClientAreaToDecorationsHint);
    }

    private static nint Hwnd(Window window) =>
        WindowMaterialSystem.SupportsMicaAlt && window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle
            ? handle.Handle : 0;

    private static int SetAttribute(nint hwnd, int attribute, int value) => DwmSetWindowAttribute(hwnd, attribute, in value, sizeof(int));

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Margins(int left, int right, int top, int bottom)
    {
        public readonly int Left = left, Right = right, Top = top, Bottom = bottom;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, uint size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, in Margins margins);
}
