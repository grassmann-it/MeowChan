using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace MeowChan.Desktop;

// Avalonia's X11 window keeps its visual when transparency hints change. Tell the WM where
// the canvas really is opaque, including while the rest of the window exposes a backdrop.
internal sealed class WindowMaterialX11OpaqueRegion : IDisposable
{
    private const uint Cardinal = 6;
    private const int InternAtomReplyAtomOffset = 8;
    private readonly Window _window;
    private readonly Grid _root;
    private readonly Border _canvas;
    private readonly nint _connection;
    private readonly uint _xid;
    private readonly uint _atom;
    private PixelRect _region;

    private WindowMaterialX11OpaqueRegion(Window window, Grid root, Border canvas, nint connection, uint xid, uint atom)
    {
        _window = window;
        _root = root;
        _canvas = canvas;
        _connection = connection;
        _xid = xid;
        _atom = atom;
        _root.PropertyChanged += OnGeometryChanged;
        _canvas.PropertyChanged += OnGeometryChanged;
        _window.PropertyChanged += OnGeometryChanged;
        _window.ScalingChanged += OnWindowGeometryChanged;
        _window.Opened += OnWindowGeometryChanged;
        Refresh();
    }

    internal static WindowMaterialX11OpaqueRegion? TryCreate(Window window, Grid root, Border canvas)
    {
        if (!OperatingSystem.IsLinux() || window.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } handle
            || handle.Handle == 0) return null;

        nint connection = 0;
        try
        {
            connection = xcb_connect(0, 0);
            if (connection == 0 || xcb_connection_has_error(connection) != 0) return null;
            const string property = "_NET_WM_OPAQUE_REGION";
            var cookie = xcb_intern_atom(connection, 0, (ushort)property.Length, property);
            nint reply = xcb_intern_atom_reply(connection, cookie, 0);
            if (reply == 0) return null;
            uint atom;
            try { atom = unchecked((uint)Marshal.ReadInt32(reply, InternAtomReplyAtomOffset)); }
            finally { free(reply); }
            if (atom == 0) return null;
            var hint = new WindowMaterialX11OpaqueRegion(window, root, canvas, connection, unchecked((uint)handle.Handle), atom);
            connection = 0;
            return hint;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { if (connection != 0) xcb_disconnect(connection); }
    }

    private void OnGeometryChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.BoundsProperty || e.Property == Border.BackgroundProperty
            || e.Property == Visual.IsVisibleProperty || e.Property == TopLevel.ClientSizeProperty) Refresh();
    }

    private void OnWindowGeometryChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        PixelRect region = default;
        if (_canvas.IsEffectivelyVisible && _canvas.Background is ISolidColorBrush { Opacity: 1, Color.A: byte.MaxValue }
            && _window.PlatformImpl is { } platform && _window.GetVisualParent() is { } frame
            && _canvas.TranslatePoint(default, frame) is { } origin)
        {
            // The visual parent includes Avalonia's client-drawn decoration inset.
            var bounds = new Rect(origin, _canvas.Bounds.Size).Intersect(new Rect(platform.ClientSize));
            double scale = _window.RenderScaling;
            // Round towards the inside so a fractional edge never claims a partially painted pixel.
            int left = (int)Math.Ceiling(bounds.X * scale);
            int top = (int)Math.Ceiling(bounds.Y * scale);
            int right = (int)Math.Floor(bounds.Right * scale);
            int bottom = (int)Math.Floor(bounds.Bottom * scale);
            if (right > left && bottom > top) region = new PixelRect(left, top, right - left, bottom - top);
        }
        SetRegion(region);
    }

    private void SetRegion(PixelRect region)
    {
        if (_region == region) return;
        _region = region;
        // Asynchronous requests on our own connection. A window disappearing during close
        // cannot turn a BadWindow reply into an application-wide Xlib error.
        if (region == default) xcb_delete_property(_connection, _xid, _atom);
        else xcb_change_property(_connection, 0, _xid, _atom, Cardinal, 32, 4,
            [region.X, region.Y, region.Width, region.Height]);
        xcb_flush(_connection);
    }

    public void Dispose()
    {
        _root.PropertyChanged -= OnGeometryChanged;
        _canvas.PropertyChanged -= OnGeometryChanged;
        _window.PropertyChanged -= OnGeometryChanged;
        _window.ScalingChanged -= OnWindowGeometryChanged;
        _window.Opened -= OnWindowGeometryChanged;
        SetRegion(default);
        xcb_disconnect(_connection);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Cookie { public uint Sequence; }

    [DllImport("libxcb.so.1")] private static extern nint xcb_connect(nint displayName, nint screen);
    [DllImport("libxcb.so.1")] private static extern int xcb_connection_has_error(nint connection);
    [DllImport("libxcb.so.1")] private static extern void xcb_disconnect(nint connection);
    [DllImport("libxcb.so.1")] private static extern Cookie xcb_intern_atom(nint connection, byte onlyIfExists, ushort length, string name);
    [DllImport("libxcb.so.1")] private static extern nint xcb_intern_atom_reply(nint connection, Cookie cookie, nint error);
    [DllImport("libxcb.so.1")] private static extern Cookie xcb_change_property(nint connection, byte mode, uint window, uint property,
        uint type, byte format, uint length, int[] data);
    [DllImport("libxcb.so.1")] private static extern Cookie xcb_delete_property(nint connection, uint window, uint property);
    [DllImport("libxcb.so.1")] private static extern int xcb_flush(nint connection);
    [DllImport("libc")] private static extern void free(nint memory);
}
