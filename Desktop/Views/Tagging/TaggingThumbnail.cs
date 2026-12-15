using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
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
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private readonly MediaManifestCache _manifests;

    internal TaggingThumbnails(CancellationToken lifetime = default, string? profileDirectory = null) =>
        _manifests = new MediaManifestCache(null, lifetime, profileDirectory: profileDirectory);

    internal Func<TagQueueItem, BooruPreviewTreatment>? PreviewTreatment { get; set; }
    internal event Action? PreviewPresentationChanged;
    internal void RefreshPreviewPresentation() => PreviewPresentationChanged?.Invoke();

    internal BooruPreviewTreatment TreatmentFor(TagQueueItem item) => PreviewTreatment?.Invoke(item) ?? BooruPreviewTreatment.Show;

    /// <summary>Where the derived video posters are kept (the same folder every surface uses).</summary>
    internal string? PosterCacheDirectory { get; set; }

    internal static MediaLibraryTile TileOf(TagQueueItem item)
    {
        MediaLibraryEntry entry = item.ToLibraryEntry();
        return new MediaLibraryTile(entry, new[] { entry });
    }

    /// <summary>A kept image preview leased to the caller (give it back with <see cref="MediaTileThumbnails.Release"/>), or null.</summary>
    internal Bitmap? Cached(TagQueueItem item) => MediaTileThumbnails.TryGetCached(item.Kind, item.Sha256, item.Length);

    // LoadAsync would use this same manifest view. The warm bitmap lookup still takes precedence.
    // A video's poster path always goes through original verification.
    internal bool IsKnownUnavailable(TagQueueItem item) => item.Kind != SavedMediaKind.Video
        && !string.IsNullOrEmpty(item.Directory) && _manifests.TryGetCurrent(item.Directory) is { } manifest
        && (string.IsNullOrWhiteSpace(item.AssetId) || manifest.FindById(item.AssetId) is null);

    /// <summary>Loads and leases a verified preview or a video poster; null when none can be shown. The caller releases it once.</summary>
    internal async Task<Bitmap?> LoadAsync(TagQueueItem item, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => MediaTileThumbnails.LoadAsync(TileOf(item), _manifests.OpenAsync, PosterCacheDirectory, token),
                token).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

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
    private readonly TileLoadingSkeleton _loadingSkeleton;
    private readonly Image _image;
    private readonly Border _pictureMask;
    private readonly TextBlock? _loadingText, _unavailableText;
    private BooruPreviewPresentation? _presentation;
    private LocalPreviewPresentation? _localPreview;
    private Grid? _localPictureContainer;
    private string? _statusLanguage;
    private readonly Action _resetViewport;
    private TaggingThumbnails? _source;
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loading;
    private TagQueueItem? _item;
    private int _request;
    private bool _visible;

    internal TaggingThumbnail(bool showText)
    {
        Classes.Add("tagging-thumbnail");
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Elevation.E1");
        this[!CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Micro");
        _image = showText ? new SlotImage() : new Image { Stretch = Stretch.Uniform };
        _pictureMask = new Border
        {
            ClipToBounds = true,
            [!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Micro"),
            Child = _image
        };
        _loadingSkeleton = new TileLoadingSkeleton(keepLayout: showText);
        Grid picture = new() { Children = { _loadingSkeleton, _pictureMask } };
        if (showText)
        {
            // The grid has a fixed slot. Measure the two status labels with it
            // so changing status or swapping a bitmap only repaints the slot.
            _loadingText = CreateStatusText();
            _unavailableText = CreateStatusText();
            RefreshStatusText();
            picture.Children.Add(_loadingText);
            picture.Children.Add(_unavailableText);
        }
        Child = picture;
        AttachedToVisualTree += (_, _) =>
        {
            if (_source is { } source) source.PreviewPresentationChanged += OnPreviewPresentationChanged;
            OnPreviewPresentationChanged();
        };
        _resetViewport = ThumbnailViewport.Track(this, visible =>
        {
            if (visible == _visible) return;
            using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailViewport);
            _visible = visible;
            if (visible) _ = LoadAsync(); else Reset();
        });
        DetachedFromVisualTree += (_, _) =>
        {
            if (_source is { } source) source.PreviewPresentationChanged -= OnPreviewPresentationChanged;
            ResetLocalPreview();
            _presentation?.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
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
        ApplyTreatment(treatment, resetReveal: true);
        if (treatment == BooruPreviewTreatment.Hide) Reset();
        else if (_visible) _ = LoadAsync();
    }

    private void ApplyTreatment(BooruPreviewTreatment treatment, bool resetReveal = false)
    {
        if (treatment != BooruPreviewTreatment.Show) ResetLocalPreview();
        if (_presentation is null && treatment != BooruPreviewTreatment.Show)
        {
            _pictureMask.Child = null;
            _presentation = new BooruPreviewPresentation(_image,
                () => CurrentTreatment == BooruPreviewTreatment.Blur, shortcutContext: "tagging");
            _presentation.SetTreatment(treatment);
            _presentation.PictureExposureChanged += OnPreviewExposureChanged;
            _pictureMask.Child = _presentation;
            OnPreviewExposureChanged();
            return;
        }
        _presentation?.SetTreatment(treatment, resetReveal);
        if (treatment == BooruPreviewTreatment.Show) BindLocalPreviewPrivacy(treatment);
        PreviewExposureChanged?.Invoke();
    }

    internal void RefreshLocalPreviewPrivacy()
    {
        BooruPreviewTreatment treatment = CurrentTreatment;
        if (_localPreview is not null && treatment != BooruPreviewTreatment.Show)
            OnPreviewPresentationChanged();
        else BindLocalPreviewPrivacy(treatment);
        OnPreviewExposureChanged();
    }

    private void BindLocalPreviewPrivacy(BooruPreviewTreatment treatment)
    {
        if (_item is not { } item || !_visible || LocalPreviewPolicy.Get(this) is not { IsActive: true } policy
            || treatment != BooruPreviewTreatment.Show || this.FindAncestorOfType<ListBoxItem>() is not { } focusHost)
        {
            ResetLocalPreview();
            return;
        }
        if (_localPreview is not null) return;
        Control picture = _pictureMask.Child!;
        _pictureMask.Child = null;
        Grid pictureContainer = new() { Children = { picture } };
        _localPictureContainer = pictureContainer;
        GalleryAssetKey? key = string.IsNullOrEmpty(item.Directory) || string.IsNullOrEmpty(item.AssetId)
            ? null : new GalleryAssetKey(item.Thread, item.Directory, item.AssetId);
        LocalPreviewBinding binding = new(new(key, new LocalPreviewVersion(item.Sha256, item.Length)), BooruPreviewTreatment.Show,
            () => _visible && _bitmap != null && ReferenceEquals(_item, item) && CurrentTreatment == BooruPreviewTreatment.Show);
        _localPreview = LocalPreviewPresentation.Bind(null, policy, binding, pictureContainer, picture, this, focusHost,
            hint: BooruPreviewHint.Badge);
        if (_localPreview != null) _localPreview.PictureExposureChanged += OnPreviewExposureChanged;
        _pictureMask.Child = pictureContainer;
    }

    private void ResetLocalPreview()
    {
        if (_localPictureContainer is not { } container) return;
        if (_localPreview != null) _localPreview.PictureExposureChanged -= OnPreviewExposureChanged;
        _localPreview?.Dispose();
        _localPreview = null;
        _localPictureContainer = null;
        Control picture = container.Children[0];
        container.Children.Clear();
        _pictureMask.Child = picture;
    }

    private void OnPreviewExposureChanged() => PreviewExposureChanged?.Invoke();

    internal event Action? PreviewExposureChanged;
    internal bool MetadataExposed => (_presentation?.IsPictureExposed != false)
        && (LocalPreviewPolicy.Get(this)?.IsActive != true || _localPreview?.IsPictureExposed == true);

    /// <summary>True while a verified preview or poster is shown.</summary>
    internal bool HasPicture => _bitmap != null;
    internal TileLoadingSkeleton LoadingSkeleton => _loadingSkeleton;

    /// <summary>Raised when the shown picture or the thumbnail's size changed: the badges over it follow <see cref="PictureSize"/>.</summary>
    internal event Action? PictureChanged;

    /// <summary>
    /// The size of the picture as it is drawn (letterboxed in the thumbnail, scaled uniformly); the thumbnail's whole size while no picture
    /// is shown (a placeholder), so the badges still have a face to sit on.
    /// </summary>
    internal Size PictureSize => GetValue(SlotImage.CropProperty) ? Bounds.Size : FittedSize(_bitmap?.Size, Bounds.Size);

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
        if (change.Property == SlotImage.CropProperty)
        {
            if (_image is not SlotImage) _image.Stretch = GetValue(SlotImage.CropProperty) ? Stretch.UniformToFill : Stretch.Uniform;
            PictureChanged?.Invoke();
        }
        if (change.Property == BoundsProperty && change.GetOldValue<Rect>().Size != change.GetNewValue<Rect>().Size)
            PictureChanged?.Invoke();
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
        ApplyTreatment(treatment);
        int request = _request;
        if (source.Cached(item) is { } cached)
        {
            treatment = CurrentTreatment;
            ApplyTreatment(treatment);
            if (treatment == BooruPreviewTreatment.Hide || !PreviewPixelBudget.Shared.TryShow(cached, PreviewOwner.TaggingGrid))
            {
                MediaTileThumbnails.Release(cached);
                return;
            }
            ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
            Present(cached);
            return;
        }
        if (source.IsKnownUnavailable(item))
        {
            ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailUnavailable);
            Present(null);
            return;
        }
        using CancellationTokenSource loading = BeginThumbnailRequest();
        try
        {
            Bitmap? bitmap = await source.LoadAsync(item, loading.Token);
            if (request != _request || !_visible || !ReferenceEquals(_item, item)) { if (bitmap != null) MediaTileThumbnails.Release(bitmap); return; }
            treatment = CurrentTreatment;
            ApplyTreatment(treatment);
            if (treatment == BooruPreviewTreatment.Hide)
            {
                if (bitmap != null) MediaTileThumbnails.Release(bitmap);
                SetStatus(loading: false, unavailable: false);
                return;
            }
            if (bitmap != null && !PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.TaggingGrid,
                direct: PreviewPixelBudget.IsDirect(bitmap)))
            {
                MediaTileThumbnails.Release(bitmap);
                bitmap = null;
            }
            Present(bitmap);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (request == _request) SetStatus(loading: false, unavailable: true); }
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
        SetStatus(loading: true, unavailable: false);
        return loading;
    }

    private void Reset()
    {
        ++_request;
        _loading?.Cancel();
        _loading = null;
        _loadingSkeleton.IsLoading = false;
        SetStatus(loading: false, unavailable: false);
        if (_bitmap is { } previous)
        {
            SetPicture(null);
            PreviewPixelBudget.Shared.Withdraw(previous, PreviewOwner.TaggingGrid);
            MediaTileThumbnails.Release(previous);
        }
        ResetLocalPreview();
    }

    private void Present(Bitmap? bitmap)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailPresent);
        SetStatus(loading: false, unavailable: bitmap is null);
        SetPicture(bitmap);
    }

    private void SetPicture(Bitmap? bitmap)
    {
        if (ReferenceEquals(_bitmap, bitmap)) return;
        _bitmap = bitmap;
        if (_image is SlotImage slot) slot.Bitmap = bitmap;
        else _image.Source = bitmap;
        PictureChanged?.Invoke();
    }

    private static TextBlock CreateStatusText()
    {
        TextBlock label = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Opacity = 0, IsHitTestVisible = false,
            [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.EmptyStateText")
        }.CaptionText();
        AutomationProperties.SetAccessibilityView(label, AccessibilityView.Raw);
        return label;
    }

    private void RefreshStatusText()
    {
        if (_loadingText is null || _unavailableText is null || _statusLanguage == Texts.Language) return;
        _statusLanguage = Texts.Language;
        _loadingText.Text = Texts.T("archive.loadingThumbnail");
        _unavailableText.Text = Texts.T("archive.previewUnavailable");
    }

    private void SetStatus(bool loading, bool unavailable)
    {
        if (_loadingText is null || _unavailableText is null) return;
        RefreshStatusText();
        ShowStatusText(_loadingText, loading);
        ShowStatusText(_unavailableText, unavailable);
    }

    private static void ShowStatusText(TextBlock label, bool shown)
    {
        double opacity = shown ? 1 : 0;
        if (label.Opacity == opacity) return;
        label.Opacity = opacity;
        AutomationProperties.SetAccessibilityView(label, shown ? AccessibilityView.Content : AccessibilityView.Raw);
    }
}
