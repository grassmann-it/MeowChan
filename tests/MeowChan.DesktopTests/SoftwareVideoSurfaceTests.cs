using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using MeowChan.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SoftwareVideoSurfaceTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(0, 480)]
    [InlineData(640, 0)]
    [InlineData(-1, 480)]
    [InlineData(640, -1)]
    [InlineData(double.NaN, 480)]
    [InlineData(640, double.PositiveInfinity)]
    public void InvalidDisplaySizeKeepsTheLastValidSize(double width, double height) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var constructor = typeof(SoftwareVideoSurface).GetConstructor(PrivateInstance, null, [typeof(Image)], null)!;
        using var surface = (SoftwareVideoSurface)constructor.Invoke([new Image()]);
        Size invalid = new(width, height);

        surface.SetDisplaySize(invalid);
        Assert.Null(surface.DisplaySize);
        Size valid = new(640, 480);
        surface.SetDisplaySize(valid);
        surface.SetDisplaySize(invalid);
        Assert.Equal(valid, surface.DisplaySize);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LatestNativeFrameSurvivesAStalledUiUntilPresentationOrDisposal(bool disposeBeforePresentation)
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Image image = new();
            var constructor = typeof(SoftwareVideoSurface).GetConstructor(PrivateInstance, null, [typeof(Image)], null)!;
            using var surface = (SoftwareVideoSurface)constructor.Invoke([image]);
            surface.ResumeCapture();
            var format = Callback<MediaPlayer.LibVLCVideoFormatCb>(surface, "_format");
            var videoLock = Callback<MediaPlayer.LibVLCVideoLockCb>(surface, "_lock");
            var display = Callback<MediaPlayer.LibVLCVideoDisplayCb>(surface, "_display");

            IntPtr scratch = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                IntPtr opaque = IntPtr.Zero;
                uint width = 2, height = 1, pitch = 0, lines = 0;
                Assert.Equal(1u, format(ref opaque, scratch, ref width, ref height, ref pitch, ref lines));
                IntPtr picture = videoLock(opaque, scratch);
                IntPtr pixels = Marshal.ReadIntPtr(scratch);
                byte[] initialPixels = new byte[checked((int)(pitch * height))];
                Marshal.Copy(initialPixels, 0, pixels, initialPixels.Length);
                const byte firstFrame = 0x11;
                const byte pausedFrame = 0x56;
                Marshal.WriteByte(pixels, firstFrame);
                display(opaque, picture);
                Marshal.WriteByte(pixels, pausedFrame);
                display(opaque, picture);
                // The native frame storage can be reused before the dispatcher runs.
                Marshal.WriteByte(pixels, 0xA1);
                Assert.Null(image.Source);

                if (disposeBeforePresentation) surface.Dispose();
                Dispatcher.UIThread.RunJobs();

                if (disposeBeforePresentation)
                    Assert.Null(image.Source);
                else
                {
                    var bitmap = Assert.IsType<WriteableBitmap>(image.Source);
                    using var frame = bitmap.Lock();
                    Assert.Equal(pausedFrame, Marshal.ReadByte(frame.Address));
                }
            }
            finally
            {
                surface.Dispose();
                Dispatcher.UIThread.RunJobs();
                Marshal.FreeHGlobal(scratch);
            }
        });
    }

    [Fact]
    public void PausedRedisplaysDoNotCopyOrInvalidateAndCommandsCanPublishAnotherFrame() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Image image = new();
            FakeTimeProvider clock = new();
            var constructor = typeof(SoftwareVideoSurface).GetConstructor(PrivateInstance, null, [typeof(Image), typeof(TimeProvider)], null)!;
            using var surface = (SoftwareVideoSurface)constructor.Invoke([image, clock]);
            var format = Callback<MediaPlayer.LibVLCVideoFormatCb>(surface, "_format");
            var videoLock = Callback<MediaPlayer.LibVLCVideoLockCb>(surface, "_lock");
            var display = Callback<MediaPlayer.LibVLCVideoDisplayCb>(surface, "_display");
            var cleanup = Callback<NativeVideoRuntime.VideoCleanup>(surface, "_cleanup");
            IntPtr scratch = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                IntPtr opaque = IntPtr.Zero;
                uint width = 2, height = 1, pitch = 0, lines = 0;
                Assert.Equal(1u, format(ref opaque, scratch, ref width, ref height, ref pitch, ref lines));
                IntPtr picture = videoLock(opaque, scratch);
                IntPtr pixels = Marshal.ReadIntPtr(scratch);
                Marshal.Copy(new byte[checked((int)(pitch * height))], 0, pixels, checked((int)(pitch * height)));

                void Display(byte value)
                {
                    Marshal.WriteByte(pixels, value);
                    display(opaque, picture);
                    Dispatcher.UIThread.RunJobs();
                }

                Display(0x10);
                Assert.Null(image.Source);
                Assert.Equal(0, surface.FrameInvalidations);

                surface.ResumeCapture();
                // Queue the last picture just before VLC acknowledges pause.
                Marshal.WriteByte(pixels, 0x11);
                display(opaque, picture);
                surface.PauseCapture();
                Dispatcher.UIThread.RunJobs();
                var bitmap = Assert.IsType<WriteableBitmap>(image.Source);
                AssertPixel(bitmap, 0x11);
                int captured = surface.CapturedFrames, invalidated = surface.FrameInvalidations;
                for (int i = 0; i < 30; i++) Display(0x22);
                Assert.Equal(0, surface.CapturedFrames - captured);
                Assert.Equal(0, surface.FrameInvalidations - invalidated);
                AssertPixel(bitmap, 0x11);

                // A step or seek can be preceded and followed by redisplays of the same pixels.
                surface.RequestPausedRefresh(TimeSpan.FromMinutes(1));
                Display(0x11);
                Display(0x33);
                for (int i = 0; i < 30; i++) Display(0x33);
                Assert.Equal(1, surface.CapturedFrames - captured);
                Assert.Equal(1, surface.FrameInvalidations - invalidated);
                AssertPixel(bitmap, 0x33);

                // A slow paused seek can redisplay the previous picture before delivering its target frame.
                surface.RequestPausedRefresh();
                Display(0x33);
                clock.Advance(TimeSpan.FromSeconds(2));
                Display(0x44);
                Assert.Equal(2, surface.FrameInvalidations - invalidated);
                AssertPixel(bitmap, 0x44);

                clock.Advance(TimeSpan.FromSeconds(4));
                Display(0x55);
                Assert.Equal(2, surface.FrameInvalidations - invalidated);
                AssertPixel(bitmap, 0x44);

                surface.RequestPausedRefresh(TimeSpan.Zero);
                Display(0x55);
                Assert.Equal(2, surface.FrameInvalidations - invalidated);
                surface.ResumeCapture();
                Display(0x55);
                Assert.Equal(3, surface.FrameInvalidations - invalidated);
                AssertPixel(bitmap, 0x55);

                // EOF can tear down the native format before the queued final frame paints.
                Marshal.WriteByte(pixels, 0x66);
                display(opaque, picture);
                surface.StopCapture();
                cleanup(opaque);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(bitmap, image.Source);
                Assert.Equal(4, surface.FrameInvalidations - invalidated);
                AssertPixel(bitmap, 0x66);
            }
            finally { Marshal.FreeHGlobal(scratch); }
        });

    private static void AssertPixel(WriteableBitmap bitmap, byte expected)
    {
        using var frame = bitmap.Lock();
        Assert.Equal(expected, Marshal.ReadByte(frame.Address));
    }

    private static T Callback<T>(SoftwareVideoSurface surface, string name) where T : Delegate =>
        (T)typeof(SoftwareVideoSurface).GetField(name, PrivateInstance)!.GetValue(surface)!;
}
