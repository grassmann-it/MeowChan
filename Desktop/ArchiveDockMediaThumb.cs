using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.Desktop;

/// <summary>
/// BD-05: one picture of the Archive dock's media strip: a small thumbnail over the file name. It decodes only while it is realized and
/// shown (a virtualized strip realizes the few tiles in view), through the shared preview cache, the shared in-flight decodes and the
/// page's decode gate (<see cref="BottomDockThumbnails"/>), and gives its bitmap back when it is recycled, hidden or detached. Nothing
/// is decoded large: the strip is a context, the Saved media tab and the gallery show the medium.
/// </summary>
internal sealed class ArchiveDockMediaThumb : Border
{
    /// <summary>The picture slot and the tile (dip).</summary>
    internal const double Slot = 88, TileWidth = 104;

    private readonly Image _image = new() { Stretch = Stretch.UniformToFill, Width = Slot, Height = Slot };
    private readonly Border _frame;
    // The media canvas: a bound E0 surface, so loading, transparent PNGs and unreadable files show the canvas instead of a hole.
    // The play badge marks videos before they are opened (pictures and videos look alike in the strip); it never takes a tap.
    private readonly Border _videoBadge = new()
    {
        IsVisible = false, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(WorkspaceMetrics.Space4), Padding = new Thickness(WorkspaceMetrics.Space4, 2),
        [!BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaScrim"),
        [!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Media.PlaceholderText"),
        Child = CommandBindings.NamedIcon("play", 12)
    };
    private readonly TextBlock _name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxWidth = TileWidth - 8 }.CaptionText();
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loading;
    private int _request;
    private bool _visible;

    /// <summary>The page's decode gate, so the strip shares the thread list's queue. Null: the shared preview cache alone.</summary>
    internal ThumbnailDecodeGate? Gate { get; set; }

    /// <summary>Tests replace the decoder; the default is the saved-media tile's (image or local video poster).</summary>
    internal Func<ArchiveAssetRow, CancellationToken, Task<Bitmap?>> Decoder { get; set; } =
        static (row, token) => ArchiveMediaTileView.DecodeAsync(row, token, posterCacheDirectory: null);

    internal Func<bool>? Allowed { get; set; }

    internal bool HasThumbnail => _bitmap != null;

    protected override Type StyleKeyOverride => typeof(Border);

    internal ArchiveDockMediaThumb()
    {
        Width = TileWidth;
        Padding = new Thickness(WorkspaceMetrics.Space4);
        Background = Brushes.Transparent;
        Cursor = PointerCursors.Hand;
        Focusable = false;
        _frame = new Border
        {
            Width = Slot, Height = Slot, ClipToBounds = true,
            [!BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
            [!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
            Child = new Grid { Children = { _image, _videoBadge } }
        };
        Child = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, Children = { _frame, _name } };
        DataContextChanged += (_, _) => { Reset(); Refresh(); };
        ThumbnailViewport.TrackWindow(this, visible =>
        {
            if (_visible == visible) return;
            _visible = visible;
            if (visible) Refresh(); else Reset();
        });
    }

    private void Refresh()
    {
        if (DataContext is not ArchiveAssetRow row)
        {
            _name.Text = string.Empty;
            return;
        }
        _name.Text = row.Name;
        _videoBadge.IsVisible = ArchiveMediaTileView.UsesVideoPoster(row);
        string description = row.Name + " · " + row.TileSummary;
        ToolTip.SetTip(this, description);
        AutomationProperties.SetName(this, description);
        if (_visible && IsEffectivelyVisible && Allowed?.Invoke() != false && _bitmap == null && _loading == null) OpenActions.Start(() => LoadAsync(row), "archive.dock.thumbnail");
    }

    private async Task LoadAsync(ArchiveAssetRow row)
    {
        int request = _request;
        // Images share the byte-keyed preview cache; a video poster checks its original inside the decoder and keeps no key here.
        string? key = !ArchiveMediaTileView.UsesVideoPoster(row) ? MediaTileThumbnails.ByteKey(row.Asset) : null;
        using CancellationTokenSource loading = new();
        _loading = loading;
        Bitmap? bitmap = null;
        try
        {
            bitmap = await BottomDockThumbnails.LoadAsync(MediaTileThumbnails.Cache, MediaTileThumbnails.Inflight, Gate,
                visible: true, isOpenPost: false, key, (_, token) => Decoder(row, token), loading.Token);
            if (request != _request || loading.IsCancellationRequested || !_visible || !IsEffectivelyVisible || !ReferenceEquals(DataContext, row) || Allowed?.Invoke() == false)
                return;
            _bitmap = bitmap;
            _image.Source = bitmap;
            bitmap = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* An unreadable file leaves the frame empty. */ }
        finally
        {
            if (bitmap != null) MediaTileThumbnails.Release(bitmap);
            if (ReferenceEquals(_loading, loading)) _loading = null;
        }
    }

    private void Reset()
    {
        ++_request;
        _loading?.Cancel();
        _loading = null;
        _image.Source = null;
        _videoBadge.IsVisible = false;
        if (_bitmap != null) MediaTileThumbnails.Release(_bitmap);
        _bitmap = null;
    }
}
