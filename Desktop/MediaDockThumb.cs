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
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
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
    private readonly BooruPreviewPresentation _picture;
    private readonly TextBlock? _name;
    private Bitmap? _bitmap;
    private CancellationTokenSource? _loading;
    private int _request;
    private bool _visible;

    /// <summary>The page's loader of a tile's preview (leased; the thumb gives it back). Null: no picture.</summary>
    internal Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? Loader { get; set; }

    internal Func<MediaLibraryTile, bool, bool?>? Allowed { get; set; }
    internal Func<MediaLibraryTile, BooruPreviewTreatment>? Treatment { get; set; }
    internal Func<MediaLibraryEntry, MediaLibraryTile>? ResolveTile { get; set; }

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
        _picture = new BooruPreviewPresentation(_image, CanReveal);
        Border frame = new()
        {
            Width = slot, Height = slot, ClipToBounds = true, Child = _picture,
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
        };
        StackPanel stack = new() { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, Children = { frame } };
        if (withName)
        {
            _name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxWidth = slot + 8 }.CaptionText();
            stack.Children.Add(_name);
        }
        Child = stack;
        DataContextChanged += (_, _) => { Reset(); Refresh(); };
        ThumbnailViewport.TrackWindow(this, visible =>
        {
            if (_visible == visible) return;
            _visible = visible;
            if (visible) Refresh(); else Reset();
        });
    }

    /// <summary>Shows another medium (the Post tab's picture has no data template to set the context).</summary>
    internal void Show(MediaLibraryEntry? entry) => DataContext = entry;

    internal void RefreshPolicy()
    {
        Reset();
        Refresh();
    }

    private MediaLibraryTile TileFor(MediaLibraryEntry entry) => ResolveTile?.Invoke(entry) ?? new(entry, [entry]);

    private bool CanReveal() => _visible && DataContext is MediaLibraryEntry entry
        && AllowsReveal(TileFor(entry));

    private bool AllowsReveal(MediaLibraryTile tile) =>
        Allowed?.Invoke(tile, false) == true && Treatment?.Invoke(tile) == BooruPreviewTreatment.Blur;

    private void Refresh()
    {
        if (DataContext is not MediaLibraryEntry entry)
        {
            if (_name != null) _name.Text = string.Empty;
            ToolTip.SetTip(this, null);
            AutomationProperties.SetName(this, null);
            return;
        }
        string name = entry.Name ?? entry.MediaId ?? string.Empty;
        if (_name != null) _name.Text = name;
        string description = entry.Presence == MediaLibraryPresence.Missing ? name + " · " + Texts.T("media.tile.missing") : name;
        ToolTip.SetTip(this, description);
        AutomationProperties.SetName(this, description);
        if (_visible && IsEffectivelyVisible && _bitmap == null && _loading == null) OpenActions.Start(() => LoadAsync(entry), "media.dock.thumbnail");
    }

    private async Task LoadAsync(MediaLibraryEntry entry)
    {
        if (Loader is not { } loader || entry.Presence != MediaLibraryPresence.Present) return;
        MediaLibraryTile tile = TileFor(entry);
        int request = _request;
        using CancellationTokenSource loading = new();
        _loading = loading;
        Bitmap? bitmap = null;
        try
        {
            bool? allowed = Allowed?.Invoke(tile, false);
            if (allowed == false || Treatment?.Invoke(tile) == BooruPreviewTreatment.Hide) return;
            if (allowed != true && !await AwaitPermissionAsync()) return;
            if (!Current()) return;
            bitmap = await loader(tile, loading.Token);
            while (bitmap != null && Current())
            {
                allowed = Allowed?.Invoke(tile, false);
                if (allowed == false) return;
                if (allowed == true)
                {
                    BooruPreviewTreatment treatment = Treatment?.Invoke(tile) ?? BooruPreviewTreatment.Hide;
                    _picture.SetTreatment(treatment, resetReveal: true);
                    if (treatment == BooruPreviewTreatment.Hide) return;
                    _bitmap = bitmap;
                    _image.Source = bitmap;
                    bitmap = null;
                    return;
                }
                if (!await AwaitPermissionAsync()) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* An unreadable file leaves the frame empty. */ }
        finally
        {
            if (bitmap != null) MediaTileThumbnails.Release(bitmap);
            if (ReferenceEquals(_loading, loading)) _loading = null;
        }

        bool Current() => request == _request && !loading.IsCancellationRequested && _visible
            && IsEffectivelyVisible && ReferenceEquals(DataContext, entry);
        Task<bool> AwaitPermissionAsync() =>
            Task.Run(() => Allowed?.Invoke(tile, true) == true, loading.Token);
    }

    private void Reset()
    {
        ++_request;
        _loading?.Cancel();
        _loading = null;
        _image.Source = null;
        _picture.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        if (_bitmap != null) MediaTileThumbnails.Release(_bitmap);
        _bitmap = null;
    }
}
