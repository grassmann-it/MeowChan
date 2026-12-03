using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.DesktopTests;

internal sealed class BoardSuggestionPresentation : IDisposable
{
    private readonly Window _window;
    private readonly string _rule;
    private readonly IPlatformRenderSurface[] _surfaces;
    private readonly IFramebufferPlatformSurface _original;

    internal BoardSuggestionPresentation(Window window, string rule)
    {
        _window = window;
        _rule = rule;
        _surfaces = window.PlatformImpl!.Surfaces;
        _original = (IFramebufferPlatformSurface)_surfaces.Single();
        _surfaces[0] = new ObservedSurface(_original, OnPresented);
    }

    internal long? FirstFrameTimestamp { get; private set; }

    private void OnPresented()
    {
        long presentedAt = Stopwatch.GetTimestamp();
        if (FirstFrameTimestamp.HasValue) return;
        Dispatcher.UIThread.VerifyAccess();
        var check = _window.GetVisualDescendants().OfType<CheckBox>()
            .FirstOrDefault(control => AutomationProperties.GetAutomationId(control) == "BoardAdmissionSuggestion." + _rule);
        if (check is not { IsArrangeValid: true, IsEffectivelyVisible: true }
            || check.GetVisualDescendants().OfType<Border>().FirstOrDefault(part => part.Name == "NormalRectangle") is not { } glyph
            || check.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Text == _rule) is not { } label)
            return;

        Rect glyphBounds = VisibleBounds(glyph);
        Rect labelBounds = VisibleBounds(label);
        if (glyphBounds.Width <= 0 || glyphBounds.Height <= 0 || labelBounds.Width <= 0 || labelBounds.Height <= 0)
            return;

        using var bitmap = _window.GetLastRenderedFrame();
        if (bitmap == null) return;
        using var pixels = bitmap.Lock();
        if (ShowsContrast(pixels, glyphBounds) && ShowsContrast(pixels, labelBounds))
            FirstFrameTimestamp = presentedAt;
    }

    private Rect VisibleBounds(Control part)
    {
        if (!part.IsArrangeValid || part.GetTransformedBounds() is not { } placed) return default;
        return placed.Bounds.TransformToAABB(placed.Transform).Intersect(placed.Clip)
            .Intersect(new Rect(_window.ClientSize));
    }

    private static bool ShowsContrast(ILockedFramebuffer pixels, Rect bounds)
    {
        if (pixels.Format != PixelFormat.Bgra8888 && pixels.Format != PixelFormat.Rgba8888) return false;
        double sx = pixels.Dpi.X / 96, sy = pixels.Dpi.Y / 96;
        int left = Math.Clamp((int)Math.Ceiling(bounds.X * sx), 0, pixels.Size.Width);
        int top = Math.Clamp((int)Math.Ceiling(bounds.Y * sy), 0, pixels.Size.Height);
        int right = Math.Clamp((int)Math.Floor(bounds.Right * sx), 0, pixels.Size.Width);
        int bottom = Math.Clamp((int)Math.Floor(bounds.Bottom * sy), 0, pixels.Size.Height);
        if (left >= right || top >= bottom) return false;
        int first = Marshal.ReadInt32(pixels.Address, top * pixels.RowBytes + left * 4);
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                int pixel = Marshal.ReadInt32(pixels.Address, y * pixels.RowBytes + x * 4);
                if (Math.Abs((pixel & 255) - (first & 255)) >= 8
                    || Math.Abs((pixel >> 8 & 255) - (first >> 8 & 255)) >= 8
                    || Math.Abs((pixel >> 16 & 255) - (first >> 16 & 255)) >= 8)
                    return true;
            }
        return false;
    }

    public void Dispose() => _surfaces[0] = _original;

    private sealed class ObservedSurface(IFramebufferPlatformSurface original, Action presented) : IFramebufferPlatformSurface
    {
        public bool IsReady => original.IsReady;
        public IFramebufferRenderTarget CreateFramebufferRenderTarget() => new ObservedTarget(original, presented);
    }

    private sealed class ObservedTarget(IFramebufferPlatformSurface original, Action presented) : IFramebufferRenderTarget
    {
        private readonly IFramebufferRenderTarget _target = original.CreateFramebufferRenderTarget();
        public PlatformRenderTargetState State => _target.State;
        public bool RetainsFrameContents => _target.RetainsFrameContents;
        public ILockedFramebuffer Lock(IRenderTarget.RenderTargetSceneInfo info, out FramebufferLockProperties properties) =>
            new ObservedBuffer(_target, info, out properties, presented);
        public void Dispose() => _target.Dispose();
    }

    private sealed class ObservedBuffer : ILockedFramebuffer
    {
        private readonly ILockedFramebuffer _buffer;
        private readonly Action _presented;
        private bool _disposed;

        internal ObservedBuffer(IFramebufferRenderTarget target, IRenderTarget.RenderTargetSceneInfo info,
            out FramebufferLockProperties properties, Action presented)
        {
            _buffer = target.Lock(info, out properties);
            _presented = presented;
        }

        public IntPtr Address => _buffer.Address;
        public PixelSize Size => _buffer.Size;
        public int RowBytes => _buffer.RowBytes;
        public Vector Dpi => _buffer.Dpi;
        public PixelFormat Format => _buffer.Format;
        public AlphaFormat AlphaFormat => _buffer.AlphaFormat;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // Headless publishes the actual Skia framebuffer when this lock is released.
            _buffer.Dispose();
            _presented();
        }
    }
}
