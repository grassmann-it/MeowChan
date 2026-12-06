using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// BD-06: one small picture of the Media library's dock (the thread strip's tile and the Post tab's picture). It decodes only while it is
/// realized and shown, through the page's own thumbnail loader (the shared preview cache keyed by the bytes, so a medium the grid already
/// decoded costs nothing) and gives the bitmap back when it is recycled, hidden or detached. Nothing is decoded large: the grid, the
/// side panel and the gallery show the medium.
/// </summary>
internal sealed class MediaDockThumb : Border
{
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private readonly Border _frame;
    private readonly TextBlock? _name;
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loading;
    private int _request;

    /// <summary>The page's loader of a tile's preview (leased; the thumb gives it back). Null: no picture.</summary>
    internal Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? Loader { get; set; }

    /// <summary>The page's rule whether a preview of the tile may be shown at all (the content boundary); null allows it.</summary>
    internal Func<MediaLibraryTile, bool>? Allowed { get; set; }

    internal bool HasThumbnail => _bitmap != null;

    protected override Type StyleKeyOverride => typeof(Border);

    internal MediaDockThumb(double slot, bool withName)
    {
        _image.Width = slot;
        _image.Height = slot;
        Padding = new Thickness(withName ? 4 : 0);
        Background = Brushes.Transparent;
        Focusable = false;
        if (withName) Width = slot + 16;
        _frame = new Border { Width = slot, Height = slot, ClipToBounds = true, CornerRadius = new CornerRadius(4), Child = _image };
        StackPanel stack = new() { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, Children = { _frame } };
        if (withName)
        {
            _name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxWidth = slot + 8 }.CaptionText();
            stack.Children.Add(_name);
        }
        Child = stack;
        DataContextChanged += (_, _) => { Reset(); Refresh(); };
        AttachedToVisualTree += (_, _) => Refresh();
        DetachedFromVisualTree += (_, _) => Reset();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsEffectivelyVisibleProperty) return;
            if (IsEffectivelyVisible) Refresh(); else Reset();
        };
    }

    /// <summary>Shows another medium (the Post tab's picture has no data template to set the context).</summary>
    internal void Show(MediaLibraryEntry? entry) => DataContext = entry;

    private void Refresh()
    {
        if (DataContext is not MediaLibraryEntry entry)
        {
            if (_name != null) _name.Text = string.Empty;
            return;
        }
        string name = entry.Name ?? entry.MediaId ?? string.Empty;
        if (_name != null) _name.Text = name;
        string description = entry.Presence == MediaLibraryPresence.Missing ? name + " · " + Texts.T("media.tile.missing") : name;
        ToolTip.SetTip(this, description);
        AutomationProperties.SetName(this, description);
        if (IsEffectivelyVisible && _bitmap == null && _loading == null) _ = LoadAsync(entry);
    }

    private async Task LoadAsync(MediaLibraryEntry entry)
    {
        if (Loader is not { } loader || entry.Presence != MediaLibraryPresence.Present) return;
        MediaLibraryTile tile = new(entry, [entry]);
        if (Allowed is { } allowed && !allowed(tile)) return;
        int request = _request;
        using CancellationTokenSource loading = new();
        _loading = loading;
        Bitmap? bitmap = null;
        try
        {
            bitmap = await loader(tile, loading.Token);
            if (bitmap == null) return;
            if (request != _request || loading.IsCancellationRequested || !IsEffectivelyVisible || !ReferenceEquals(DataContext, entry))
            {
                MediaTileThumbnails.Release(bitmap);
                return;
            }
            _bitmap = bitmap;
            _image.Source = bitmap;
        }
        catch (OperationCanceledException) { if (bitmap != null && !ReferenceEquals(bitmap, _bitmap)) MediaTileThumbnails.Release(bitmap); }
        catch (Exception) { /* an unreadable file leaves the empty frame; the grid names the reason */ }
        finally { if (ReferenceEquals(_loading, loading)) _loading = null; }
    }

    private void Reset()
    {
        ++_request;
        _loading?.Cancel();
        _loading = null;
        _image.Source = null;
        if (_bitmap != null) MediaTileThumbnails.Release(_bitmap);
        _bitmap = null;
    }
}
