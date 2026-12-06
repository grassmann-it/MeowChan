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
    private sealed record GalleryMediaDrag(Button Source, GalleryEntry Entry);
    private readonly WrapPanel _albumDragControls = new() { Orientation = Orientation.Horizontal, IsVisible = false };
    private readonly Button _albumDragSource = new() { Name = "GalleryAlbumDrag" };
    private readonly Button _collectionDragSource = new() { Name = "GalleryCollectionDrag" };
    internal Func<GalleryEntry, Task>? AddGalleryEntryToAlbum
    {
        get => _addGalleryEntryToAlbum;
        set { _addGalleryEntryToAlbum = value; UpdateAlbumDragControls(); }
    }
    private Func<GalleryEntry, Task>? _addGalleryEntryToAlbum;
    internal Func<GalleryEntry, Task>? CheckGalleryEntryInCollection
    {
        get => _checkGalleryEntryInCollection;
        set { _checkGalleryEntryInCollection = value; UpdateAlbumDragControls(); }
    }
    private Func<GalleryEntry, Task>? _checkGalleryEntryInCollection;

    internal static MediaAlbumMemberKey? AlbumDragKey(GalleryEntry? entry) => entry != null
        && !BooruMediaIdentity.IsProviderNamespace(entry.Key.Thread) && !entry.Asset.PreviewOnly && entry.Asset.Variant == "original"
        ? MediaAlbumMemberKey.BytesOf(entry.Asset.Sha256, entry.Asset.Length) : null;

    private void UpdateAlbumDragControls()
    {
        _albumDragSource.IsVisible = AddGalleryEntryToAlbum != null;
        _collectionDragSource.IsVisible = CheckGalleryEntryInCollection != null;
        _albumDragControls.IsVisible = (_albumDragSource.IsVisible || _collectionDragSource.IsVisible) && AlbumDragKey(_entry) != null;
    }

    private Control BuildAlbumDragControls()
    {
        BuildDestination(_albumDragSource, "GalleryAlbumDrop", "media.albums.addToAlbum", "drop.album.target", "drop.album.galleryHint",
            "gallery.albums.add", () => AddGalleryEntryToAlbum);
        BuildDestination(_collectionDragSource, "GalleryCollectionDrop", "drop.collection.check", "drop.collection.target", "drop.collection.galleryHint",
            "gallery.collections.check", () => CheckGalleryEntryInCollection);
        return _albumDragControls;

        void BuildDestination(Button source, string targetName, string label, string dropLabel, string hint, string operation,
            Func<Func<GalleryEntry, Task>?> action)
        {
            Button target = new() { Name = targetName, IsVisible = false, Focusable = false, IsTabStop = false };
            _albumDragControls.Children.Add(source);
            _albumDragControls.Children.Add(target);
            void Localize()
            {
                source.Content = Texts.T(label);
                ToolTip.SetTip(source, Texts.T(hint));
                target.Content = Texts.T(dropLabel);
            }
            void LanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Localize);
            _albumDragControls.AttachedToVisualTree += (_, _) => { Texts.Changed += LanguageChanged; Localize(); };
            _albumDragControls.DetachedFromVisualTree += (_, _) => Texts.Changed -= LanguageChanged;

            bool Current(GalleryEntry entry) => !_terminalRetirement && !_viewerInteractionStopped && IsEffectivelyVisible
                && ReferenceEquals(_entry, entry) && action() != null && AlbumDragKey(entry) != null;
            void Open(GalleryEntry entry)
            {
                if (Current(entry) && action() is { } open)
                {
                    PauseSlideshow();
                    OpenActions.Start(() => open(entry), operation);
                }
            }
            // The same button is the keyboard/click alternative. Capture after the threshold suppresses its click.
            source.Click += (_, _) => { if (_entry is { } entry) Open(entry); };
            WorkspaceDrag.Source(source, (e, _) => e.KeyModifiers == KeyModifiers.None && _entry is { } entry && Current(entry)
                ? new(new GalleryMediaDrag(source, entry), () => Current(entry), visible => target.IsVisible = visible) : null);
            WorkspaceDrag.Target(target, (value, _) => value is GalleryMediaDrag drag && drag.Source == source && Current(drag.Entry)
                ? new(target, () => Open(drag.Entry)) : null);
        }
    }
}
