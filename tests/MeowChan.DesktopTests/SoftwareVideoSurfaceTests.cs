using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using MeowChan.Desktop;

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

    private static T Callback<T>(SoftwareVideoSurface surface, string name) where T : Delegate =>
        (T)typeof(SoftwareVideoSurface).GetField(name, PrivateInstance)!.GetValue(surface)!;
}
