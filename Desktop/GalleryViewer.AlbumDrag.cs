using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private sealed record GalleryAlbumDrag(GalleryViewer Viewer, GalleryEntry Entry);
    private readonly StackPanel _albumDragControls = new() { Orientation = Orientation.Horizontal, Spacing = 4, IsVisible = false };
    internal Func<GalleryEntry, Task>? AddGalleryEntryToAlbum
    {
        get => _addGalleryEntryToAlbum;
        set { _addGalleryEntryToAlbum = value; UpdateAlbumDragControls(); }
    }
    private Func<GalleryEntry, Task>? _addGalleryEntryToAlbum;

    internal static MediaAlbumMemberKey? AlbumDragKey(GalleryEntry? entry) => entry != null
        && !BooruMediaIdentity.IsProviderNamespace(entry.Key.Thread) && !entry.Asset.PreviewOnly && entry.Asset.Variant == "original"
        ? MediaAlbumMemberKey.BytesOf(entry.Asset.Sha256, entry.Asset.Length) : null;

    private void UpdateAlbumDragControls() =>
        _albumDragControls.IsVisible = AddGalleryEntryToAlbum != null && AlbumDragKey(_entry) != null;

    private Control BuildAlbumDragControls()
    {
        Button source = new() { Name = "GalleryAlbumDrag" };
        Button target = new() { Name = "GalleryAlbumDrop", IsVisible = false, Focusable = false, IsTabStop = false };
        _albumDragControls.Children.Add(source);
        _albumDragControls.Children.Add(target);
        void Localize()
        {
            source.Content = Texts.T("media.albums.addToAlbum");
            ToolTip.SetTip(source, Texts.T("drop.album.galleryHint"));
            target.Content = Texts.T("drop.album.target");
        }
        void LanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Localize);
        _albumDragControls.AttachedToVisualTree += (_, _) => { Texts.Changed += LanguageChanged; Localize(); };
        _albumDragControls.DetachedFromVisualTree += (_, _) => Texts.Changed -= LanguageChanged;

        bool Current(GalleryEntry entry) => !_terminalRetirement && !_viewerInteractionStopped && IsEffectivelyVisible
            && ReferenceEquals(_entry, entry) && AddGalleryEntryToAlbum != null && AlbumDragKey(entry) != null;
        void Add(GalleryEntry entry)
        {
            if (Current(entry) && AddGalleryEntryToAlbum is { } add)
            {
                PauseSlideshow();
                OpenActions.Start(() => add(entry), "gallery.albums.add");
            }
        }
        // The same button is the keyboard/click alternative; capture after the drag threshold suppresses its click.
        source.Click += (_, _) => { if (_entry is { } entry) Add(entry); };
        WorkspaceDrag.Source(source, (e, _) => e.KeyModifiers == KeyModifiers.None && _entry is { } entry && Current(entry)
            ? new(new GalleryAlbumDrag(this, entry), () => Current(entry), visible => target.IsVisible = visible) : null);
        WorkspaceDrag.Target(target, (value, _) => value is GalleryAlbumDrag drag && drag.Viewer == this && Current(drag.Entry)
            ? new(target, () => Add(drag.Entry)) : null);
        return _albumDragControls;
    }
}
