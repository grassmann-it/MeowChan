using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>
/// The thumbnails of the tagging page (TG1): the same verified, local preview path as the media page tiles
/// (<see cref="MediaTileThumbnails"/>: the decoded preview is kept by the bytes' hash, so a tile that the media page already showed
/// appears at once, EXIF orientation is applied by the one decoder, a video shows its local poster). Nothing is fetched from the network.
/// </summary>
internal sealed class TaggingThumbnails
{
    private readonly MediaManifestCache _manifests;

    internal TaggingThumbnails(CancellationToken lifetime = default, string? profileDirectory = null) =>
        _manifests = new MediaManifestCache(null, lifetime, profileDirectory: profileDirectory);

    internal Func<MediaLibraryEntry, BooruPreviewTreatment>? PreviewTreatment { get; set; }
    internal event Action? PreviewPresentationChanged;
    internal void RefreshPreviewPresentation() => PreviewPresentationChanged?.Invoke();

    internal BooruPreviewTreatment TreatmentFor(TagQueueItem item) => PreviewTreatment?.Invoke(item.ToLibraryEntry()) ?? BooruPreviewTreatment.Show;

    /// <summary>Where the derived video posters are kept (the same folder every surface uses).</summary>
    internal string? PosterCacheDirectory { get; set; }

    internal static MediaLibraryTile TileOf(TagQueueItem item)
    {
        MediaLibraryEntry entry = item.ToLibraryEntry();
        return new MediaLibraryTile(entry, new[] { entry });
    }

    /// <summary>A kept image preview leased to the caller (give it back with <see cref="MediaTileThumbnails.Release"/>), or null.</summary>
    internal Bitmap? Cached(TagQueueItem item) => MediaTileThumbnails.TryGetCached(item.Kind, item.Sha256, item.Length);

    /// <summary>Loads and leases a verified preview or a video poster; null when none can be shown. The caller releases it once.</summary>
    internal Task<Bitmap?> LoadAsync(TagQueueItem item, CancellationToken token) =>
        MediaTileThumbnails.LoadAsync(TileOf(item), _manifests.OpenAsync, PosterCacheDirectory, token);

    /// <summary>Files may have changed: earlier manifest views must prove their identity again.</summary>
    internal void Invalidate() => _manifests.Invalidate();

    /// <summary>Drops retained manifest views while the main window is hidden in the tray or minimized.</summary>
    internal void Clear() => _manifests.Clear();
}

/// <summary>
/// One preview picture of a queue entry: loads only while it is visible, at most four loads at a time over every preview of the page,
/// and gives the leased bitmap back when it is reused or leaves the screen. Used by the list rows (small) and the grid tiles (large).
/// </summary>
internal sealed class TaggingThumbnail : Border
{
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private readonly TileLoadingSkeleton _loadingSkeleton = new();
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _placeholder = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, IsVisible = false }.CaptionText();
    private readonly BooruPreviewPresentation _presentation;
    private readonly Action _resetViewport;
    private TaggingThumbnails? _source;
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loading;
    private TagQueueItem? _item;
    private int _request;
    private bool _visible, _showText;

    internal TaggingThumbnail(bool showText)
    {
        _showText = showText;
        Classes.Add("tagging-thumbnail");
        this[!CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Micro");
        _presentation = new(_image, () => CurrentTreatment == BooruPreviewTreatment.Blur, shortcutContext: "tagging");
        var pictureMask = new Border
        {
            ClipToBounds = true,
            [!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Micro"),
            Child = _presentation
        };
        Child = new Panel { Children = { _loadingSkeleton, pictureMask, _placeholder } };
        AttachedToVisualTree += (_, _) =>
        {
            if (_source is { } source) source.PreviewPresentationChanged += OnPreviewPresentationChanged;
            OnPreviewPresentationChanged();
        };
        _resetViewport = ThumbnailViewport.Track(this, visible =>
        {
            if (visible == _visible) return;
            _visible = visible;
            if (visible) _ = LoadAsync(); else Reset();
        });
        DetachedFromVisualTree += (_, _) =>
        {
            if (_source is { } source) source.PreviewPresentationChanged -= OnPreviewPresentationChanged;
            _presentation.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        };
    }

    /// <summary>The page's loader; without one (a harness) the preview stays a placeholder.</summary>
    internal TaggingThumbnails? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(value, _source)) return;
            bool attached = this.IsAttachedToVisualTree();
            if (attached && _source is { } previous) previous.PreviewPresentationChanged -= OnPreviewPresentationChanged;
            Reset();
            _source = value;
            if (attached && value is not null) value.PreviewPresentationChanged += OnPreviewPresentationChanged;
            OnPreviewPresentationChanged();
        }
    }

    private BooruPreviewTreatment CurrentTreatment =>
        _item is { } item && _source is { } source ? source.TreatmentFor(item) : BooruPreviewTreatment.Show;

    private void OnPreviewPresentationChanged()
    {
        BooruPreviewTreatment treatment = CurrentTreatment;
        _presentation.SetTreatment(treatment, resetReveal: true);
        if (treatment == BooruPreviewTreatment.Hide) Reset();
        else if (_visible) _ = LoadAsync();
    }

    /// <summary>True while a verified preview or poster is shown.</summary>
    internal bool HasPicture => _image.Source != null;
    internal TileLoadingSkeleton LoadingSkeleton => _loadingSkeleton;

    /// <summary>Raised when the shown picture or the thumbnail's size changed: the badges over it follow <see cref="PictureSize"/>.</summary>
    internal event Action? PictureChanged;

    /// <summary>
    /// The size of the picture as it is drawn (letterboxed in the thumbnail, scaled uniformly); the thumbnail's whole size while no picture
    /// is shown (a placeholder), so the badges still have a face to sit on.
    /// </summary>
    internal Size PictureSize => FittedSize(_image.Source?.Size, Bounds.Size);

    /// <summary>The size a picture of <paramref name="source"/> takes in a slot, uniformly scaled; the slot itself when the picture is unknown.</summary>
    internal static Size FittedSize(Size? source, Size slot)
    {
        if (source is not { Width: > 0, Height: > 0 } picture || !(slot.Width > 0) || !(slot.Height > 0)) return slot;
        double scale = Math.Min(slot.Width / picture.Width, slot.Height / picture.Height);
        return new Size(picture.Width * scale, picture.Height * scale);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) PictureChanged?.Invoke();
    }

    /// <summary>The entry shown now (null clears the picture).</summary>
    internal TagQueueItem? Item
    {
        get => _item;
        set
        {
            if (ReferenceEquals(_item, value)) return;
            // A mounted slot can keep its old bounds while changing rows.
            // Retire that viewport before the replacement can lease pixels.
            bool wasVisible = _visible;
            _resetViewport();
            _item = value;
            if (!wasVisible) Reset();
            OnPreviewPresentationChanged();
        }
    }

    private async Task LoadAsync()
    {
        if (_item is not { } item || Source is not { } source || _loading != null || _bitmap != null) return;
        BooruPreviewTreatment treatment = CurrentTreatment;
        if (treatment == BooruPreviewTreatment.Hide) return;
        _presentation.SetTreatment(treatment);
        int request = _request;
        if (source.Cached(item) is { } cached)
        {
            treatment = CurrentTreatment;
            _presentation.SetTreatment(treatment);
            if (treatment == BooruPreviewTreatment.Hide || !PreviewPixelBudget.Shared.TryShow(cached, PreviewOwner.TaggingGrid))
            {
                MediaTileThumbnails.Release(cached);
                return;
            }
            ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
            _bitmap = cached;
            _image.Source = cached;
            _placeholder.IsVisible = false;
            PictureChanged?.Invoke();
            return;
        }
        using CancellationTokenSource loading = BeginThumbnailRequest();
        try
        {
            await Gate.WaitAsync(loading.Token);
            Bitmap? bitmap;
            try { bitmap = await Task.Run(() => source.LoadAsync(item, loading.Token), loading.Token); }
            finally { Gate.Release(); }
            if (request != _request || !_visible || !ReferenceEquals(_item, item)) { if (bitmap != null) MediaTileThumbnails.Release(bitmap); return; }
            treatment = CurrentTreatment;
            _presentation.SetTreatment(treatment);
            if (treatment == BooruPreviewTreatment.Hide)
            {
                if (bitmap != null) MediaTileThumbnails.Release(bitmap);
                _placeholder.IsVisible = false;
                return;
            }
            if (bitmap != null && !PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.TaggingGrid,
                direct: PreviewPixelBudget.IsDirect(bitmap)))
            {
                MediaTileThumbnails.Release(bitmap);
                bitmap = null;
            }
            _bitmap = bitmap;
            _image.Source = bitmap;
            _placeholder.Text = bitmap == null && _showText ? Texts.T("archive.previewUnavailable") : string.Empty;
            _placeholder.IsVisible = bitmap == null && _showText;
            PictureChanged?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (request == _request && _showText) { _placeholder.Text = Texts.T("archive.previewUnavailable"); _placeholder.IsVisible = true; } }
        finally
        {
            if (ReferenceEquals(_loading, loading))
            {
                _loading = null;
                _loadingSkeleton.IsLoading = false;
            }
        }
    }

    private CancellationTokenSource BeginThumbnailRequest()
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailRequest);
        CancellationTokenSource loading = new();
        _loading = loading;
        _loadingSkeleton.IsLoading = true;
        if (_showText) { _placeholder.Text = Texts.T("archive.loadingThumbnail"); _placeholder.IsVisible = true; }
        return loading;
    }

    private void Reset()
    {
        ++_request;
        _loading?.Cancel();
        _loading = null;
        _loadingSkeleton.IsLoading = false;
        _image.Source = null;
        if (_bitmap != null)
        {
            PreviewPixelBudget.Shared.Withdraw(_bitmap, PreviewOwner.TaggingGrid);
            MediaTileThumbnails.Release(_bitmap);
        }
        _bitmap = null;
        _placeholder.IsVisible = false;
        PictureChanged?.Invoke();
    }
}
