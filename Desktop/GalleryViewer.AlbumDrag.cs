using System;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private sealed record GalleryMediaDrag(Button Source, GalleryEntry Entry);
    private readonly Button _albumDragSource = new() { Name = "GalleryAlbumDrag", Classes = { "gallery-toolbar-action" }, IsVisible = false };
    private readonly Button _collectionDragSource = new() { Name = "GalleryCollectionDrag", Classes = { "gallery-toolbar-action" }, IsVisible = false };
    private readonly Button _collectionMenuSource = new() { Name = "GalleryCollectionMenu", IsVisible = false };
    private readonly Button _albumDrop = DropButton("GalleryAlbumDrop");
    private readonly Button _collectionDrop = DropButton("GalleryCollectionDrop");
    private readonly Button _collectionMenuDrop = DropButton("GalleryCollectionMenuDrop");
    private bool _collectionAvailable;

    internal Func<GalleryEntry, Task>? AddGalleryEntryToAlbum
    {
        get => _addGalleryEntryToAlbum;
        set { _addGalleryEntryToAlbum = value; ApplyChrome(); }
    }
    private Func<GalleryEntry, Task>? _addGalleryEntryToAlbum;

    internal Func<GalleryEntry, Task>? CheckGalleryEntryInCollection
    {
        get => _checkGalleryEntryInCollection;
        set { _checkGalleryEntryInCollection = value; ApplyChrome(); }
    }
    private Func<GalleryEntry, Task>? _checkGalleryEntryInCollection;

    internal static MediaAlbumMemberKey? AlbumDragKey(GalleryEntry? entry) => entry != null
        && !BooruMediaIdentity.IsProviderNamespace(entry.Key.Thread) && !entry.Asset.PreviewOnly && entry.Asset.Variant == "original"
        ? MediaAlbumMemberKey.BytesOf(entry.Asset.Sha256, entry.Asset.Length) : null;

    private bool HasGalleryDestinations => AlbumDragKey(_entry) != null
        && (AddGalleryEntryToAlbum != null || CheckGalleryEntryInCollection != null);

    private void UpdateAlbumDragControls()
    {
        bool eligible = !_terminalRetirement && AlbumDragKey(_entry) != null;
        _albumDragSource.IsVisible = eligible && AddGalleryEntryToAlbum != null;
        _collectionAvailable = eligible && CheckGalleryEntryInCollection != null;
        _toolbar.OfferOptionalAction(_collectionAvailable && BuildChromePlan().CollectionOffered);
        _collectionMenuSource.IsVisible = _collectionAvailable && !_collectionDragSource.IsVisible;
    }

    private void InitializeAlbumDragControls(Panel actions)
    {
        IconButtons.WithText(_albumDragSource, "plus");
        IconButtons.WithText(_collectionDragSource, "search");
        actions.Children.Add(_albumDragSource);
        actions.Children.Add(_albumDrop);
        actions.Children.Add(_collectionDragSource);
        actions.Children.Add(_collectionDrop);
        AddOverflowItem(_collectionMenuSource, "gallery.collections.check",
            label: () => Texts.T("drop.collection.check"), iconKey: "search");
        // Keep the drag pair in the visible part of the scrollable popup when More opens.
        _overflowPanel.Children.Move(_overflowPanel.Children.IndexOf(_collectionMenuSource), 0);
        _overflowPanel.Children.Insert(1, _collectionMenuDrop);
        _overflowFlyout.Opening += (_, _) =>
        {
            if (_collectionMenuSource.IsVisible && _overflowFlyout.Content is ScrollViewer scroll)
                scroll.Offset = default;
        };
        _overflowFlyout.Closed += (_, _) =>
        {
            if (_collectionAvailable) _toolbar.InvalidateMeasure();
        };
        // Keep the open popup's source in place while the toolbar is measured again.
        _toolbar.ConfigureOptionalAction(_collectionDragSource, visible =>
        {
            bool hadFocus = _collectionDragSource.IsKeyboardFocusWithin;
            _collectionDragSource.IsVisible = visible;
            _collectionMenuSource.IsVisible = _collectionAvailable && !visible;
            if (hadFocus && !visible) Dispatcher.Post(FocusGallerySurface);
        }, () => _collectionDrop.IsVisible || _overflowFlyout.IsOpen && _collectionMenuSource.IsVisible);

        WireDestination(_albumDragSource, _albumDrop, "gallery.albums.add", () => AddGalleryEntryToAlbum);
        WireDestination(_collectionDragSource, _collectionDrop, "gallery.collections.check", () => CheckGalleryEntryInCollection);
        WireDestination(_collectionMenuSource, _collectionMenuDrop, "gallery.collections.check", () => CheckGalleryEntryInCollection, inMenu: true);
        LocalizeAlbumDragControls();
    }

    private static Button DropButton(string name) =>
        new() { Name = name, IsVisible = false, Focusable = false, IsTabStop = false };

    private void LocalizeAlbumDragControls()
    {
        _albumDragSource.Content = Texts.T("gallery.toolbar.album");
        _collectionDragSource.Content = Texts.T("gallery.toolbar.collection");
        _albumDrop.Content = Texts.T("drop.album.target");
        _collectionDrop.Content = _collectionMenuDrop.Content = Texts.T("drop.collection.target");
        Describe(_albumDragSource, "media.albums.addToAlbum", "drop.album.galleryHint");
        Describe(_collectionDragSource, "drop.collection.check", "drop.collection.galleryHint");
        Describe(_collectionMenuSource, "drop.collection.check", "drop.collection.galleryHint");
        _toolbar.InvalidateOptionalActionWidth();

        static void Describe(Button source, string action, string help)
        {
            string label = Texts.T(action);
            string hint = Texts.T(help);
            AutomationProperties.SetName(source, label);
            AutomationProperties.SetHelpText(source, hint);
            ToolTip.SetTip(source, label + "\n" + hint);
        }
    }

    private void WireDestination(Button source, Button target, string operation, Func<Func<GalleryEntry, Task>?> action, bool inMenu = false)
    {
        bool Current(GalleryEntry entry) => !_terminalRetirement && !_viewerInteractionStopped && !_navigationPending
            && IsEffectivelyVisible && source.IsEffectivelyVisible && (!inMenu || _overflowFlyout.IsOpen)
            && ReferenceEquals(_entry, entry) && action() != null && AlbumDragKey(entry) != null;

        void Open(GalleryEntry entry)
        {
            if (!Current(entry) || action() is not { } open) return;
            if (inMenu) _overflowFlyout.Hide();
            PauseSlideshow();
            OpenActions.Start(() => open(entry), operation);
        }

        source.Click += (_, _) => { if (_entry is { } entry) Open(entry); };
        WorkspaceDrag.Source(source, (e, _) => e.KeyModifiers == KeyModifiers.None && _entry is { } entry && Current(entry)
            ? new(new GalleryMediaDrag(source, entry), () => Current(entry), visible =>
            {
                target.IsVisible = visible;
                if (!visible || !inMenu) return;
                // A just-revealed row has no arranged bounds for the scroll viewer yet.
                Dispatcher.UIThread.Post(() =>
                {
                    if (target.IsEffectivelyVisible && Current(entry)) target.BringIntoView();
                }, DispatcherPriority.Loaded);
            }) : null);
        WorkspaceDrag.Target(target, (value, _) => value is GalleryMediaDrag drag && drag.Source == source && Current(drag.Entry)
            ? new(target, () => Open(drag.Entry)) : null);
    }
}
