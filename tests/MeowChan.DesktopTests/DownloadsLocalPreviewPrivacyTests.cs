using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsLocalPreviewPrivacyTests
{
    [Fact]
    public void TheFocusedGridTileRevealsItsStageCopyAndRecyclingRevokesTheHeldKey() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var first = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        using var second = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        GalleryEntry one = Entry(first), two = Entry(second);
        using LocalPreviewScope privacy = new();
        InspectorMediaGrid grid = new() { Height = 185 };
        grid.UseDecodeGate(new ThumbnailDecodeGate(2));
        grid.SetTileSize(90);
        grid.SetEntries([one, two], 2);
        grid.SetDecodePaused(false);
        ReaderMediaSidebar stage = new(frameOnly: true) { Height = 160, Focusable = true };
        Grid strip = new() { Background = Brushes.Transparent, Children = { grid } };
        StackPanel root = new() { Children = { strip, stage } };
        using IDisposable privacyRoot = privacy.For(LocalPreviewArea.Downloads).AttachTo(root);
        Window window = new() { Content = root, Width = 480, Height = 440 };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        try
        {
            stage.SetImageVerification(true, one);
            stage.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(one), BooruPreviewTreatment.Show, () => true));
            stage.ShowPicture(Picture(first), bitmap => bitmap.Dispose(), false, 200, 140);
            Image FirstTile() => TilePicture(grid, 0)!;
            Image SecondTile() => TilePicture(grid, 1)!;
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return FirstTile()?.Source is Bitmap && SecondTile()?.Source is Bitmap;
            }, "both downloads thumbnail leases");
            Assert.False(Masked(FirstTile()));
            var firstContainer = Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(0));
            string originalName = Assert.IsType<string>(AutomationProperties.GetName(firstContainer));
            Assert.IsAssignableFrom<Bitmap>(stage.Picture.Source);
            Assert.False(Masked(stage.Picture));

            privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            Assert.True(Masked(FirstTile()));
            Assert.NotEqual(originalName, AutomationProperties.GetName(firstContainer));
            Assert.True(Masked(SecondTile()));
            Assert.True(Masked(stage.Picture));
            Assert.True(((ListBoxItem)grid.ContainerFromIndex(0)!).Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(Masked(FirstTile()));
            Assert.Equal(originalName, AutomationProperties.GetName(firstContainer));
            Assert.False(Masked(stage.Picture));
            Assert.True(Masked(SecondTile()));
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.True(Masked(FirstTile()));
            Assert.NotEqual(originalName, AutomationProperties.GetName(firstContainer));
            Assert.True(Masked(stage.Picture));

            Assert.True(((ListBoxItem)grid.ContainerFromIndex(0)!).Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(Masked(stage.Picture));
            grid.SetEntries([two], 1);
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return FirstTile()?.Source is Bitmap;
            }, "the replacement thumbnail from the warmed cache");
            Assert.True(Masked(stage.Picture));
            var replacement = Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(0));
            Assert.True(replacement.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.True(Masked(FirstTile()));
            string kind = TaggingQueueView.KindText(two.Kind);
            Assert.Equal(Texts.T("detail.imageTile", 1, 1, kind), AutomationProperties.GetName(replacement));
            Assert.Equal(kind, ToolTip.GetTip(replacement));
            Assert.Null(AutomationProperties.GetHelpText(replacement));
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);

            stage.SetImageVerification(true, two);
            stage.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(two), BooruPreviewTreatment.Show, () => false));
            stage.ShowPicture(Picture(second), bitmap => bitmap.Dispose(), false, 200, 140);
            Assert.True(((ListBoxItem)grid.ContainerFromIndex(0)!).Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(Masked(FirstTile()));
            Assert.NotEqual(originalName, AutomationProperties.GetName(Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(0))));
            Assert.True(Masked(stage.Picture));
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
        }
        finally
        {
            stage.ReleasePicture();
            window.Close();
        }
    });

    internal static GalleryEntry Entry(ArchiveAttachmentMatchingTests.Fixture source) =>
        new(new GalleryAssetKey(new ResourceId("4chan", "g", "43"), source.Directory, source.Asset.AssetId),
            source.Snapshot, source.Asset, null, source.Attachment, false, false);

    internal static Bitmap Picture(ArchiveAttachmentMatchingTests.Fixture source)
    {
        using FileStream file = File.OpenRead(source.Asset.Path);
        return new Bitmap(file);
    }

    internal static bool Masked(Visual picture) =>
        picture.GetSelfAndVisualAncestors().Any(visual => visual.Effect is BlurEffect);

    private static Image? TilePicture(InspectorMediaGrid grid, int index) =>
        grid.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Image>().SingleOrDefault(image => image.Source is Bitmap);
}
