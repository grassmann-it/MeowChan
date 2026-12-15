using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MeowChan.Desktop.Effects;

/// <summary>The gallery's backdrop image and theme scrim, also used underneath the dock's picture.</summary>
internal sealed class ViewerBackdropLayer : Grid
{
    internal Image Picture { get; } = new() { Name = "GalleryBlurredBackdropImage", IsHitTestVisible = false };
    internal Border Scrim { get; } = new()
    {
        Name = "GalleryBlurredBackdropScrim", IsHitTestVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.ViewerBackdrop.Scrim")
    };

    internal ViewerBackdropLayer()
    {
        Name = "GalleryBlurredBackdrop";
        IsHitTestVisible = false;
        ClipToBounds = true;
        IsVisible = false;
        RenderOptions.SetBitmapInterpolationMode(Picture, BitmapInterpolationMode.LowQuality);
        foreach (Control control in new Control[] { this, Picture, Scrim })
            AutomationProperties.SetAccessibilityView(control, AccessibilityView.Raw);
        Children.AddRange([Picture, Scrim]);
    }

    internal void Apply(ViewerBackdropDecision decision)
    {
        Picture.Stretch = decision.IsAmbient ? Stretch.Fill : Stretch.UniformToFill;
        Opacity = decision.BackdropOpacity;
        Scrim.Opacity = decision.ScrimOpacity;
        Scrim.IsVisible = decision.ScrimOpacity > 0;
    }

    internal static Bitmap? RenderPixels(string mode, GalleryFramePixels pixels, int rotation = 0, bool flipped = false) =>
        mode == Config.ViewerBackdropModeAmbient
            ? ViewerAmbientGlowRenderer.RenderPixels(pixels, rotation, flipped)
            : ViewerBlurredBackdropRenderer.BlurPixels(pixels, rotation, flipped);
}
