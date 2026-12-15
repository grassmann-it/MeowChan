using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Testing;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

internal static partial class GalleryPlaybackFeatureChecks
{
    internal static async Task RunApngNativeAsync(MainWindow owner)
    {
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-apng-native-");
        try
        {
            const string name = "separate-default.apng";
            byte[] bytes = await File.ReadAllBytesAsync(GifFixturePath("tests/Fixtures/apng-playback/" + name));
            GalleryEntry animation = await AssetAsync(directory, "apng-native", name, bytes);
            GalleryEntry still = await ImageAsync(directory, "apng-successor", SKColors.Purple);
            await using Fixture fixture = new(owner);
            await fixture.ReadyAsync();
            GalleryViewer viewer = fixture.Viewer;
            viewer.ConfigurePlayback(new(GalleryPlaybackMode.Manual));
            await fixture.ShowAsync(animation);
            Require(GifState(viewer).FrameCount == 5 && GifOwner(viewer).Info.Format == "APNG",
                "The saved APNG did not use the gallery animation player.");
            await GifChangingPixelsAsync(viewer, "APNG with separate default frame", solidColors: false);
            GifNoAudioOrSeek(viewer);

            using MediaNativeInput native = new(fixture.Window);
            viewer.FocusGallerySurface();
            await native.KeyAsync(MediaNativeInput.Space);
            await UntilAsync(() => GifState(viewer).UserPaused, "Native Space did not pause the APNG.");
            await GifStablePixelsAsync(viewer, "paused APNG");
            Program.CaptureWindow(fixture.Window, "smoke-apng-paused.png");
            await native.KeyAsync(MediaNativeInput.Space);
            await GifChangingPixelsAsync(viewer, "resumed APNG", solidColors: false);

            GalleryGifPlayback old = GifOwner(viewer);
            await GifNextAsync(fixture, native, still);
            Require(old.Evidence.Disposed && viewer.GifPlayback == null, "Next retained the APNG player.");
            long presented = old.Evidence.FramesPresented;
            await GifStablePixelsAsync(viewer, "still PNG after APNG");
            Require(old.Evidence.FramesPresented == presented, "The retired APNG presented another frame.");
            Program.CaptureWindow(fixture.Window, "smoke-apng-still-successor.png");
            Console.WriteLine("SMOKE APNG: visible animation pixels, native pause/resume, and native navigation to a stable still image.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
