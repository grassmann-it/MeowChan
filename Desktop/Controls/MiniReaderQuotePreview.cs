using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop.Controls;

internal sealed record MiniReaderQuoteContent(string Header, string Body, ArchiveAttachmentRow? Medium = null, int MediaCount = 0)
{
    internal static MiniReaderQuoteContent Note(ArchiveQuoteRow quote, string key) =>
        new(quote.Label, Texts.T(key));

    internal static MiniReaderQuoteContent FromPost(ArchivedThreadView thread, CapturedPost post, int lines,
        ReaderDateStyle dateStyle, ReaderSpoilerMode spoilers, ArchiveAttachmentRow? medium)
    {
        (string header, string body) = ArchivePresentation.PostExcerpt(post, lines, ReaderDisplayLimits.PreviewCharacters(lines),
            dateStyle, ArchivePage.ExcerptOpeningPostAt(thread, thread.Summary.Id), DateTimeOffset.Now, spoilers);
        return new(header, body, medium, post.Attachments?.Count ?? 0);
    }

    internal static ArchiveAttachmentRow SavedMedium(ArchivedThreadView thread, CapturedPost post, CapturedAttachment attachment,
        ThumbnailDecodeGate gate, Func<CancellationToken, Task<InspectorManifestSet>> readManifests, bool allowSavedVersions)
        => SavedMedium(thread.Summary.Id, post, attachment, gate, readManifests, allowSavedVersions);

    internal static ArchiveAttachmentRow SavedMedium(ResourceId thread, CapturedPost post, CapturedAttachment attachment,
        ThumbnailDecodeGate gate, Func<CancellationToken, Task<InspectorManifestSet>> readManifests, bool allowSavedVersions)
    {
        ArchiveAttachmentRow row = new(attachment);
        row = row with
        {
            LoadSized = (width, height, token) => LoadSavedMediumAsync(thread, post, attachment, gate, readManifests,
                allowSavedVersions, width, height, row.SetDisplayEntry, token)
        };
        return row;
    }

    private static async Task<Bitmap?> LoadSavedMediumAsync(ResourceId thread, CapturedPost post, CapturedAttachment attachment,
        ThumbnailDecodeGate gate, Func<CancellationToken, Task<InspectorManifestSet>> readManifests, bool allowSavedVersions,
        int width, int height, Action<GalleryEntry?> show, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        InspectorManifestSet set = await readManifests(token);
        ResolvedMediaAttachment? match = await Task.Run(() =>
        {
            if (set.Failure != null && attachment.AttachmentRevisionKey == null) return null;
            var resolver = new MediaAttachmentResolver.SnapshotSet(set.Manifests, token);
            return allowSavedVersions
                ? resolver.ResolveForDisplay(thread, post.PostId, attachment, indexVersions: false)
                : resolver.Resolve(thread, post.PostId, attachment) ?? resolver.ResolvePreviewFallback(thread, post.PostId, attachment);
        }, token);
        token.ThrowIfCancellationRequested();
        if (match == null) { show(null); return null; }
        show(new GalleryEntry(new(thread, match.Snapshot.Directory, match.Asset.AssetId), match.Snapshot, match.Asset,
            post, attachment, !match.Asset.IsCurrent, false) { AttachmentResolution = match });
        ArchiveAssetRow row = new(match.Snapshot, match.Asset);
        if (!row.Asset.PreviewOnly && SavedMediaTypes.Classify(row.Asset.OriginalFileName ?? row.Asset.Path) == SavedMediaKind.Video)
            return await MediaTileThumbnails.LoadPosterAsync(row.Manifest, row.Asset, null, width, height, null, token, gate);
        return await MediaTileThumbnails.KeepGatedAsync(gate, ThumbnailDecodePriority.Image, key: null,
            decodeToken => Task.Run(() => ArchivePage.DecodeThumbnailAsync(row, decodeToken, width, height,
                MediaTileThumbnails.Verified), decodeToken), token);
    }
}

/// <summary>One quote card per Mini-Reader. It uses the Reader's sized media view with still frames.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The popup cancels its request on close and detach. ShowAsync disposes the source.")]
internal sealed class MiniReaderQuotePreview : Popup
{
    private const double MaxCardWidth = 320;
    private const double MaxThumbnailHeight = 144;
    private readonly TextBlock _header = new()
    {
        Name = "MiniReaderQuoteHeader", Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap,
        MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _body = new()
    {
        Name = "MiniReaderQuoteBody", TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly QuotePreviewMedia _media = new() { Autoplay = false };
    private readonly Border _card;
    private IDisposable? _privacyRoot;
    private long _pointerTransferUntil;
    private Control? _anchor;
    private int _revision;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "ShowAsync disposes the source after the request finishes.")]
    private CancellationTokenSource? _pending;

    public MiniReaderQuotePreview()
    {
        Grid.SetRow(_media.View, 1);
        Grid.SetRow(_body, 2);
        _card = new Border
        {
            Classes = { "workspace-overlay" }, ClipToBounds = true,
            Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8),
            Child = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = WorkspaceMetrics.Space4,
                Children = { _header, _media.View, _body }
            }
        };
        _card[!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Elevation.E4.Shadow");
        ShouldUseOverlayLayer = true;
        IsHitTestVisible = false;
        IsLightDismissEnabled = false;
        Placement = PlacementMode.Custom;
        CustomPopupPlacementCallback = placement =>
        {
            int revision = _revision;
            void CloseCurrent() { if (revision == _revision) Hide(); }
            if (PlacementSurface == null)
                ViewportToolTip.PlacePassivePopup(placement, CloseCurrent);
            else if (TopLevel.GetTopLevel(PlacementSurface) is { } top
                && !QuotePreviewMediaRules.Place(placement, QuotePreviewMediaRules.SurfaceBounds(PlacementSurface, top),
                    ViewportToolTip.OverlayArea(top)))
                Dispatcher.UIThread.Post(CloseCurrent, DispatcherPriority.Render);
        };
        Child = _card;
        Opened += (_, _) =>
        {
            if (_card.FindAncestorOfType<OverlayPopupHost>() is { } host)
                host.IsHitTestVisible = IsHitTestVisible;
        };
        _card.PointerExited += (_, _) => _pointerTransferUntil = Environment.TickCount64 + QuotePreviewHoverState.CloseGraceMs;
        Closed += (_, _) => Hide();
        DetachedFromVisualTree += (_, _) => Hide();
    }

    internal bool IsPending => _pending != null;
    internal LocalPreviewPolicy? PrivacyPolicy { get; set; }
    internal QuotePreviewMedia Media => _media;
    internal Control? PlacementSurface { get; set; }
    internal bool ShowsMedia => IsOpen && _media.View.IsVisible;

    internal void Request(Control anchor, Rect area, TimeSpan delay, int maxLines,
        Func<CancellationToken, Task<MiniReaderQuoteContent?>> load)
    {
        Hide();
        _anchor = anchor;
        anchor.PointerExited += OnAnchorExited;
        TransientHover.Replace(this, anchor, hovered => { if (!hovered) Hide(); },
            extraPointer: () => IsOpen && (_card.IsPointerOver || Environment.TickCount64 <= _pointerTransferUntil),
            interactivePreview: _card, keepWhilePopup: () => _media.IsMediaMenuOpen);
        if (TransientHover.Current(this)?.IsCurrent != true)
        {
            Hide();
            return;
        }
        CancellationTokenSource request = _pending = new();
        OpenActions.Start(() => ShowAsync(anchor, area, delay, maxLines, load, request), "reader.mini-quote-preview");
    }

    private async Task ShowAsync(Control anchor, Rect area, TimeSpan delay, int maxLines,
        Func<CancellationToken, Task<MiniReaderQuoteContent?>> load, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
            if (token.IsCancellationRequested || TransientHover.Current(this)?.IsCurrent != true) return;
            MiniReaderQuoteContent? content = await load(token);
            if (content != null && !token.IsCancellationRequested && TransientHover.Current(this)?.IsCurrent == true)
                Show(anchor, area, maxLines, content);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_pending, request))
            {
                _pending = null;
                if (!IsOpen) Hide();
            }
            request.Dispose();
        }
    }

    private void Show(Control anchor, Rect area, int maxLines, MiniReaderQuoteContent content)
    {
        Rect local = area.Width > 0 ? area : new Rect(anchor.Bounds.Size);
        if (TopLevel.GetTopLevel(anchor) is not { } top || anchor.TransformToVisual(top) is not { } transform) return;
        Rect bounds = ViewportToolTip.OverlayArea(top), reference = local.TransformToAABB(transform);
        double height = PlacementSurface == null
            ? Math.Max(reference.Top - bounds.Top, bounds.Bottom - reference.Bottom) - ViewportToolTip.Gap
            : QuotePreviewMediaRules.Room(QuotePreviewMediaRules.SurfaceBounds(PlacementSurface, top), reference).Height;
        double width = PlacementSurface == null ? bounds.Width : bounds.Width - 2 * QuotePreviewMediaRules.WindowMargin;
        if (height < 32 || width < 32) return;

        _card.MaxWidth = Math.Min(MaxCardWidth, width);
        _card.MaxHeight = Math.Min(QuotePreviewMediaRules.TextOnlyMaxHeight, Math.Floor(height));
        _header.Text = content.Header;
        _body.Text = content.Body;
        _body.MaxLines = maxLines;
        _body.IsVisible = content.Body.Length > 0;
        AutomationProperties.SetName(this, _body.IsVisible ? content.Header + " · " + content.Body : content.Header);

        double mediaWidth = _card.MaxWidth - _card.Padding.Left - _card.Padding.Right - 2;
        double mediaHeight = Math.Min(MaxThumbnailHeight, Math.Floor(_card.MaxHeight * 0.45));
        bool showMedia = content.Medium != null && mediaWidth >= QuotePreviewMediaRules.MinimumSide
            && mediaHeight >= QuotePreviewMediaRules.MinimumSide;
        IsHitTestVisible = showMedia;
        _media.View.IsVisible = showMedia;
        _privacyRoot = (PrivacyPolicy ?? LocalPreviewPolicy.Get(anchor))?.AttachTo(_media.View);
        PlacementTarget = anchor;
        PlacementRect = area.Width > 0 ? area : null;
        IsOpen = true;
        if (showMedia && IsOpen)
            _media.Show(content.Medium!, content.MediaCount, new Size(mediaWidth, mediaHeight), top.RenderScaling, ReaderInlineVideoOptions.Default);
    }

    private void OnAnchorExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control anchor) Leave(anchor);
    }

    internal void Leave(Control anchor)
    {
        if (!ReferenceEquals(anchor, _anchor)) return;
        if (ShowsMedia) _pointerTransferUntil = Environment.TickCount64 + QuotePreviewHoverState.CloseGraceMs;
        else Hide();
    }

    internal void Hide()
    {
        if (_anchor == null && !IsOpen && _pending == null) return;
        ++_revision;
        _pending?.Cancel();
        _pending = null;
        if (_anchor != null) _anchor.PointerExited -= OnAnchorExited;
        _anchor = null;
        _pointerTransferUntil = 0;
        TransientHover.Release(this);
        _media.Clear();
        _privacyRoot?.Dispose();
        _privacyRoot = null;
        if (IsOpen) IsOpen = false;
        PlacementTarget = null;
    }
}
