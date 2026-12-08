using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    internal bool ProtectWatcherPreviews { get; init; }
    private Func<GalleryEntry, BooruPreviewTreatment>? _watcherGalleryPolicy;
    private BooruPreviewTreatment _watcherGalleryTreatment;
    private GalleryEntryKey? _watcherGalleryRevealed;
    private Panel? _watcherGalleryCover;
    private Bitmap? _watcherGalleryBitmap;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "The field tracks the active decode for cancellation. ShowWatcherGalleryPreviewAsync disposes the source in finally.")]
    private CancellationTokenSource? _watcherGalleryRead;
    private ThumbnailDecodeGate? _watcherGalleryDecodeGate;

    private BooruPreviewTreatment WatcherGalleryTreatment(GalleryEntry entry) =>
        _watcherGalleryPolicy?.Invoke(entry) ?? BooruPreviewTreatment.Show;

    internal void SetWatcherPreviewPolicy(Func<GalleryEntry, BooruPreviewTreatment> treatment)
    {
        _watcherGalleryPolicy = treatment;
        if (_entry is not { } entry || treatment(entry) == _watcherGalleryTreatment || _sessionCancellation.IsCancellationRequested)
            return;
        _watcherGalleryRevealed = null;
        if (AllowsMedia?.Invoke(entry) != false)
            OpenActions.Start(() => ShowMediaAsync(entry, _sessionCancellation), "gallery.refresh-content");
    }

    private async Task ShowWatcherGalleryPreviewAsync(GalleryEntry entry, int request, CancellationToken token)
    {
        _image.IsVisible = false;
        _status.IsVisible = false;
        _readPosts.IsVisible = false;
        var picture = new Image { Stretch = Stretch.Uniform };
        // The preview stays masked until the person explicitly opens its verified original.
        var preview = new BooruPreviewPresentation(picture, canReveal: () => false, hint: BooruPreviewHint.Badge)
        {
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(preview, AccessibilityView.Raw);
        bool canReveal = _watcherGalleryTreatment == BooruPreviewTreatment.Blur;
        preview.SetTreatment(_watcherGalleryTreatment);
        var reveal = new Button
        {
            Content = Texts.T("detail.problemOpenFile"), Classes = { "primary" }, IsVisible = canReveal,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12)
        };
        _watcherGalleryCover = new Grid { Children = { preview, reveal } };
        _viewport.Children.Add(_watcherGalleryCover);
        if (!canReveal)
        {
            _status.Text = Texts.T("booru.previewPrivacy.hidden");
            _status.IsVisible = true;
            return;
        }

        bool Current() => request == _request && !token.IsCancellationRequested && _entry?.EntryKey == entry.EntryKey;
        var gate = _watcherGalleryDecodeGate ??= new ThumbnailDecodeGate(ThumbnailDecodeGate.ArchiveSlots);
        var read = CancellationTokenSource.CreateLinkedTokenSource(token);
        _watcherGalleryRead = read;
        CancellationToken previewToken = read.Token;
        reveal.Click += (_, _) =>
        {
            if (previewToken.IsCancellationRequested || !Current() || WatcherGalleryTreatment(entry) != BooruPreviewTreatment.Blur || AllowsMedia?.Invoke(entry) == false)
                return;
            _watcherGalleryRevealed = entry.EntryKey;
            FocusGallerySurface();
            OpenActions.Start(() => ShowMediaAsync(entry, token), "gallery.open");
        };
        Bitmap? bitmap;
        try
        {
            bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(new ArchiveAssetRow(entry.Manifest, entry.Asset),
                PosterCacheDirectory, previewToken, gate, lowPriority: false), previewToken);
        }
        catch (OperationCanceledException) when (previewToken.IsCancellationRequested) { return; }
        catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_watcherGalleryRead, read)) _watcherGalleryRead = null;
            read.Dispose();
        }
        if (bitmap is null) return;
        if (previewToken.IsCancellationRequested || !Current() || WatcherGalleryTreatment(entry) != BooruPreviewTreatment.Blur
            || !PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.GalleryMain, primary: true,
                direct: MediaTileThumbnails.Cache.LeasesOf(bitmap) == 0))
        {
            MediaTileThumbnails.Release(bitmap);
            return;
        }
        _watcherGalleryBitmap = bitmap;
        picture.Source = bitmap;
    }

    private void ClearWatcherGalleryPreview()
    {
        _watcherGalleryRead?.Cancel();
        _watcherGalleryRead = null;
        if (_watcherGalleryCover is { } cover) _viewport.Children.Remove(cover);
        _watcherGalleryCover = null;
        if (_watcherGalleryBitmap is not { } bitmap) return;
        _watcherGalleryBitmap = null;
        PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.GalleryMain, primary: true);
        MediaTileThumbnails.Release(bitmap);
    }
}
