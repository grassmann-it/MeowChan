using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan;

internal sealed record MediaAlbumOpenRequest(SavedMediaAlbum Album, MediaAlbumMemberKey? StartMember, bool FilterInMedia = false);

[SuppressMessage("Design", "CA1001", Justification = "Each member read disposes its own cancellation source. Closing the window cancels the last read.")]
internal sealed class MediaAlbumsDialog : Window
{
    private readonly DialogContentSize _contentSize = new();
    private readonly MediaTileAppearance _tileAppearance;
    private enum Edit { None, Create, Rename, Delete }

    private readonly MediaAlbumStore _store;
    private readonly IReadOnlyList<MediaAlbumMemberKey> _selection;
    private readonly Func<SavedMediaAlbum, CancellationToken, Task<IReadOnlyList<MediaAlbumResolvedMember>>> _resolve;
    private readonly CancellationToken _lifetime;
    private readonly bool _membershipOnly;
    private readonly ListBox _albums = new();
    private readonly MountedListBox _members = new();
    private readonly TextBlock _status = Label(null);
    private readonly WorkspaceEmptyState _albumsEmpty = WorkspaceEmptyState.Create("MediaAlbumsEmpty", Texts.T("media.albums.empty"),
        sentenceName: "MediaAlbumsEmptyText");
    private readonly TextBlock _prompt = Label(null);
    private readonly TextBlock _memberStatus = Label(null);
    private readonly TextBox _name = new() { MaxLength = 240 };
    private readonly StackPanel _editor = new() { Spacing = WorkspaceMetrics.Space8 };
    private readonly Border _editorCard = new() { IsVisible = false, Classes = { "dialog-section-card" } };
    private readonly Border _footer = new() { Classes = { "workspace-dialog-footer" } };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Name = "MediaAlbumsError" };
    private readonly TextBlock _albumsHeading = new() { Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _membersHeading = new() { Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap };
    private readonly Grid _listPanes = new() { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = WorkspaceMetrics.Space12 };
    private readonly WrapPanel _albumActions;
    private bool _languageSubscribed;
    private readonly Button _create = IconButtons.WithText(Action("Create", "media.albums.create"), "plus");
    private readonly Button _add = IconButtons.WithText(Action("Add", "media.albums.addSelection"), "plus-circle");
    private readonly Button _albumMore = new() { Name = "MediaAlbumsMore" };
    private readonly ContextMenuHost _albumRowMenu;
    private readonly Button _up = IconButtons.WithText(Action("Up", "command.tagging.move-up"), "arrow-up");
    private readonly Button _down = IconButtons.WithText(Action("Down", "command.tagging.move-down"), "arrow-down");
    private readonly Button _remove = IconButtons.WithText(Action("Remove", "media.albums.remove"), "minus");
    private readonly Button _open = IconButtons.WithText(Action("Open", "media.albums.open"), "image");
    private readonly Button _filterInMedia = IconButtons.WithText(Action("FilterInMedia", "media.albums.filterInMedia"), "filter");
    private readonly Button _reload = IconButtons.WithText(Action("Reload", "media.albums.reload"), "refresh-cw");
    private readonly Button _close = Action("Close", "action.close");
    private readonly Button _cancel = Action("Cancel", "action.cancel");
    private readonly Button _confirm = Action("Confirm", "settings.save");
    private MediaAlbumSnapshot? _snapshot;
    private SavedMediaAlbum? _editAlbum;
    private CancellationTokenSource? _resolution;
    private IReadOnlyList<MediaAlbumResolvedMember> _shown = [];
    private bool _canOpen;
    private IReadOnlyList<MediaAlbumMemberKey> _appendMembers = [];
    private Edit _edit;
    private bool? _footerBrowsing;
    private bool _busy;
    private bool _readFailed;
    private bool _updatingAlbums;
    private bool _closed;

    internal IReadOnlyList<SavedMediaAlbum>? LoadedAlbums => _snapshot?.Albums;
    internal bool HasOnlyLocalDraft { get; private set; }
    internal Func<CancellationToken, Task<MediaAlbumSnapshot>>? ReadAlbumsOverride { get; set; }

    internal MediaAlbumsDialog(MediaAlbumStore store, IReadOnlyList<MediaAlbumMemberKey> selection,
        Func<SavedMediaAlbum, CancellationToken, Task<IReadOnlyList<MediaAlbumResolvedMember>>> resolve,
        CancellationToken lifetime, bool membershipOnly = false,
        Func<MediaLibraryEntry, CancellationToken, Task<string?>>? readThreadTitle = null,
        MediaTileAppearance? tileAppearance = null,
        Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? thumbnail = null)
    {
        (_store, _selection, _resolve, _lifetime) = (store, selection.ToArray(), resolve, lifetime);
        _membershipOnly = membershipOnly;
        MediaTileAppearance appearance = tileAppearance ?? MediaTileMetrics.Standard;
        _tileAppearance = appearance;
        _albums.ItemTemplate = new FuncDataTemplate<SavedMediaAlbum>((album, _) =>
        {
            if (album == null) return Label(null);
            Grid row = new() { ColumnDefinitions = new("64,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
            row.Children.Add(new AlbumThumbnail(48, async token =>
            {
                if (thumbnail == null || album.Members.Count == 0) return null;
                var first = (await _resolve(album with { Members = [album.Members[0]] }, token)).FirstOrDefault();
                return first is { Tile: { } tile } && CanPlay(first) ? await thumbnail(tile, token) : null;
            }, _lifetime));
            TextBlock count = new() { Text = album.Members.Count.ToString("N0", Texts.Culture), Classes = { "workspace-meta", "tnum" } };
            StackPanel caption = new()
            {
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Children = { Label(album.Name), count }
            };
            Grid.SetColumn(caption, 1);
            row.Children.Add(caption);
            return row;
        });
        _members.ItemsPanel = new FuncTemplate<Panel?>(() => new MediaTilePanel
        {
            ItemHeight = appearance.PreviewHeight + MediaTileMetrics.NameLine + appearance.Gap,
            ColumnWidth = appearance.CellWidth, FillColumns = true, CacheLength = .125, NavigateAcrossRowEdges = true
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(_members, ScrollBarVisibility.Disabled);
        _members.ItemTemplate = new FuncDataTemplate<MediaAlbumResolvedMember>((item, _) =>
        {
            bool available = item != null && CanPlay(item);
            TextBlock label = new TrimTipTextBlock
            {
                Text = item?.Tile?.Entry.Name ?? Texts.T("media.albums.unavailable"), MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            StackPanel tile = new() { Margin = new Thickness(appearance.Gap / 2) };
            tile.Children.Add(new AlbumThumbnail(appearance.PreviewHeight,
                available && thumbnail != null ? token => thumbnail(item!.Tile!, token) : null, _lifetime,
                unavailable: !available));
            tile.Children.Add(label);
            if (item?.Tile?.Entry is { SourceKind: MediaSourceKind.Imageboard } entry)
            {
                var title = new ThreadTitleSlot(label, loaded =>
                {
                    string description = label.Text + " · " + ThreadTitlePresentation.MediaHeader(entry, loaded);
                    ToolTip.SetTip(label, description);
                    AutomationProperties.SetName(label, description);
                });
                title.Bind(readThreadTitle == null ? null : token => readThreadTitle(entry, token));
            }
            return tile;
        });
        _albumActions = Actions(_create, _add, _albumMore);
        Title = Texts.T("media.albums.title");
        Identify(this, "Dialog", Title);
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        Identify(_albums, "List", Texts.T("media.albums.list"));
        Identify(_members, "Members", Texts.T("media.albums.members"));
        Identify(_status, "Status", string.Empty);
        Identify(_memberStatus, "MemberStatus", string.Empty);
        Identify(_name, "Name", Texts.T("media.albums.name"));
        _name.Watermark = Texts.T("media.albums.name");
        _open.Classes.Add("primary");
        _close.Classes.Set("subtle", !_membershipOnly);
        _cancel.Classes.Add("subtle");
        _reload.Classes.Add("subtle");
        WorkspaceIcons.MakeSquare(_albumMore, WorkspaceIcons.More, Texts.T("workview.more"), Texts.T("workview.more"));
        AutomationProperties.SetAutomationId(_albumMore, _albumMore.Name);
        PopupToggle.Prepare(_albumMore);
        ToolTip.SetShowOnDisabled(_albumMore, true);
        ToolTip.SetShowOnDisabled(_add, true);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_memberStatus, AutomationLiveSetting.Polite);

        AutomationProperties.SetAutomationId(_error, _error.Name!);
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(BuildBody()), _footer,
            errorStrip: DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);
        DialogEscape.Attach(this, () =>
        {
            if (_edit == Edit.None || _busy) return false;
            EndEdit();
            return true;
        }, isBusy: () => _busy);
        _create.Click += (_, _) => BeginEdit(Edit.Create);
        _albumMore.Click += (_, _) => OpenAlbumMenu();
        _albumRowMenu = ListRowActions.AttachMenu(_albums, ComposeAlbumMenu);
        _cancel.Click += (_, _) => EndEdit();
        _close.Click += (_, _) => Close();
        _reload.Click += async (_, _) => await ReadAsync();
        _open.Click += (_, _) => OpenGallery();
        _filterInMedia.Click += (_, _) =>
        {
            if (_filterInMedia.IsEnabled && SelectedAlbum is { } album)
                Close(new MediaAlbumOpenRequest(album, null, FilterInMedia: true));
        };
        _confirm.Click += async (_, _) => await CommitEditAsync();
        _add.Click += async (_, _) => await AppendAsync();
        _up.Click += async (_, _) => await MoveAsync(-1);
        _down.Click += async (_, _) => await MoveAsync(1);
        _remove.Click += async (_, _) => await RemoveAsync();
        _albums.SelectionChanged += async (_, _) =>
        {
            if (!_updatingAlbums) await ResolveMembersAsync();
        };
        _members.SelectionChanged += (_, _) => RefreshActions();
        InitializeMemberDrag();
        _members.AddHandler(InputElement.KeyDownEvent, OnOpenMemberKeyDown, RoutingStrategies.Tunnel);
        _name.TextChanged += (_, _) => RefreshActions();
        Opened += async (_, _) => await ReadAsync();
        Texts.Changed += OnLanguageChanged;
        _languageSubscribed = true;
        Closed += (_, _) =>
        {
            if (_languageSubscribed) { Texts.Changed -= OnLanguageChanged; _languageSubscribed = false; }
            _closed = true;
            _resolution?.Cancel();
            _albumRowMenu.Dispose();
        };
        SetStatus(Texts.T("savedSearch.working"));
        RefreshActions();
    }

    [SuppressMessage("Design", "CA1001", Justification = "Each asynchronous thumbnail read disposes its own cancellation source. Detaching cancels it and releases the shared bitmap lease.")]
    private sealed class AlbumThumbnail : Grid
    {
        private static readonly ThumbnailDecodeGate DecodeGate = new(4);
        private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = Avalonia.Media.StretchDirection.DownOnly };
        private readonly Func<CancellationToken, Task<Bitmap?>>? _read;
        private readonly CancellationToken _lifetime;
        private CancellationTokenSource? _request;
        private LocalPreviewPolicy? _privacy;
        private Bitmap? _bitmap;

        internal AlbumThumbnail(double height, Func<CancellationToken, Task<Bitmap?>>? read, CancellationToken lifetime,
            bool unavailable = false)
        {
            Height = height;
            _read = read;
            _lifetime = lifetime;
            var placeholder = new IconGlyph { Role = "image", IsHitTestVisible = false };
            if (unavailable)
            {
                string reason = Texts.T("media.albums.unavailable");
                ToolTip.SetTip(this, reason);
                AutomationProperties.SetHelpText(this, reason);
                Children.Add(new StackPanel
                {
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Children = { placeholder, Label(reason) }
                });
            }
            else Children.Add(placeholder);
            Children.Add(_image);
            AttachedToVisualTree += (_, _) =>
            {
                _privacy = LocalPreviewPolicy.Get(this);
                if (_privacy != null) _privacy.Scope.Changed += Refresh;
                Refresh();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                if (_privacy != null) _privacy.Scope.Changed -= Refresh;
                _privacy = null;
                Release();
            };
        }

        private void Release()
        {
            _request?.Cancel();
            _request = null;
            _image.Source = null;
            Children[0].IsVisible = true;
            if (_bitmap != null) MediaTileThumbnails.Release(_bitmap);
            _bitmap = null;
        }

        private void Refresh()
        {
            Release();
            if (_read == null || _lifetime.IsCancellationRequested || _privacy?.IsActive == true) return;
            OpenActions.Start(LoadAsync, "media.albums.thumbnail");
        }

        private async Task LoadAsync()
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
            _request = request;
            try
            {
                Bitmap? bitmap = await DecodeGate.RunAsync(ThumbnailDecodePriority.Image, () => _read!(request.Token), request.Token);
                if (bitmap == null) return;
                if (request.IsCancellationRequested || !ReferenceEquals(_request, request) || _privacy?.IsActive == true)
                {
                    MediaTileThumbnails.Release(bitmap);
                    return;
                }
                _image.Source = _bitmap = bitmap;
                Children[0].IsVisible = false;
            }
            catch (Exception error) when (IsAlbumError(error))
            {
                if (!request.IsCancellationRequested)
                    Serilog.Log.Debug(error, "Could not load an album thumbnail");
            }
            finally
            {
                if (ReferenceEquals(_request, request)) _request = null;
            }
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Localize();
    });

    private void Localize()
    {
        Title = Texts.T("media.albums.title");
        AutomationProperties.SetName(this, Title);
        _albumsHeading.Text = Texts.T("media.albums.list");
        _membersHeading.Text = Texts.T("media.albums.members");
        AutomationProperties.SetName(_albums, _albumsHeading.Text);
        AutomationProperties.SetName(_members, _membersHeading.Text);
        _name.Watermark = Texts.T("media.albums.name");
        AutomationProperties.SetName(_name, _name.Watermark);
        _albumsEmpty.Show(Texts.T("media.albums.empty"), _albumsEmpty.Action);
        Relabel(_create, "media.albums.create");
        Relabel(_add, "media.albums.addSelection");
        Relabel(_up, "command.tagging.move-up");
        Relabel(_down, "command.tagging.move-down");
        Relabel(_remove, "media.albums.remove");
        Relabel(_open, "media.albums.open");
        Relabel(_filterInMedia, "media.albums.filterInMedia");
        Relabel(_close, "action.close");
        Relabel(_cancel, "action.cancel");
        WorkspaceIcons.MakeSquare(_albumMore, WorkspaceIcons.More, Texts.T("workview.more"), Texts.T("workview.more"));
        if (_edit == Edit.None) Relabel(_confirm, "settings.save");
        RefreshActions();
    }

    private static void Relabel(Button button, string key)
    {
        string label = Texts.T(key);
        button.Content = label;
        AutomationProperties.SetName(button, label);
    }

    private void OnOpenMemberKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !_open.IsEnabled) return;
        e.Handled = true;
        MediaAlbumResolvedMember? member = (e.Source as Control)?.DataContext as MediaAlbumResolvedMember;
        if (member is not null && CanPlay(member)) OpenGallery(member.Key);
    }

    private Control BuildBody()
    {
        _editor.Children.Add(_prompt);
        _editor.Children.Add(_name);
        _editorCard.Child = _editor;
        _albumsHeading.Text = Texts.T("media.albums.list");
        _membersHeading.Text = Texts.T("media.albums.members");
        Border albumPane = Card(Pane(_albumsHeading, _albums, _albumActions));
        Border memberPane = Card(Pane(_membersHeading, _members, Actions(_up, _down, _remove), _memberStatus));
        _listPanes.Children.Add(albumPane);
        Grid.SetColumn(memberPane, 1);
        _listPanes.Children.Add(memberPane);
        _albumsEmpty.IsVisible = false;
        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = WorkspaceMetrics.Space8,
            Children = { _listPanes, _albumsEmpty }
        };
        Grid.SetRow(_editorCard, 1);
        body.Children.Add(_editorCard);
        return body;
    }

    private static Border Card(Control content)
    {
        Border card = new() { Child = content };
        card.Classes.Add("dialog-section-card");
        return card;
    }

    private static Grid Pane(TextBlock heading, ListBox list, Control actions, TextBlock? status = null)
    {
        Grid pane = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        AutomationProperties.SetHeadingLevel(heading, 2);
        pane.Children.Add(heading);
        Grid.SetRow(list, 1);
        pane.Children.Add(list);
        Grid.SetRow(actions, 3);
        pane.Children.Add(actions);
        if (status is not null)
        {
            Grid.SetRow(status, 2);
            pane.Children.Add(status);
        }
        return pane;
    }

    private static WrapPanel Actions(params Button[] buttons)
    {
        WrapPanel panel = new() { Classes = { "workspace-tool-group" } };
        foreach (Button button in buttons) panel.Children.Add(button);
        return panel;
    }

    private bool CanManageSelectedAlbum => !_closed && !_busy && !_lifetime.IsCancellationRequested
        && _snapshot is not null && _edit == Edit.None && SelectedAlbum is not null;

    internal ContextMenuBuilder? ComposeAlbumMenu()
    {
        if (!CanManageSelectedAlbum) return null;
        return new ContextMenuBuilder()
            .Named(Texts.T("media.albums.list"))
            .Item("media.albums.rename", Texts.T("media.collections.rename"), () => BeginEdit(Edit.Rename),
                available: CanManageSelectedAlbum, icon: "edit-2")
            .Section()
            .Item("media.albums.delete", Texts.T("media.collections.delete"), () => BeginEdit(Edit.Delete),
                available: CanManageSelectedAlbum, icon: "x-circle", dangerous: true);
    }

    private void OpenAlbumMenu()
    {
        if (PopupToggle.ConsumeActivation(_albumMore)) return;
        if (ComposeAlbumMenu()?.Build() is not { } menu) return;
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        PopupToggle.Track(_albumMore, menu);
        menu.Open(_albumMore);
    }

    private static TextBlock Label(string? text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Button Action(string suffix, string key)
    {
        string label = Texts.T(key);
        Button button = new() { Content = label };
        Identify(button, suffix, label);
        return button;
    }

    private static void Identify(Control control, string suffix, string label)
    {
        control.Name = "MediaAlbums" + suffix;
        AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetName(control, label);
    }

    private SavedMediaAlbum? SelectedAlbum => _albums.SelectedItem as SavedMediaAlbum;
    private MediaAlbumResolvedMember? SelectedMember => _members.SelectedItem as MediaAlbumResolvedMember;

    private async Task ReadAsync()
    {
        if (_busy || _closed || _lifetime.IsCancellationRequested || _snapshot is not null) return;
        _busy = true;
        SetStatus(Texts.T("savedSearch.working"));
        RefreshActions();
        try
        {
            MediaAlbumSnapshot snapshot = await (ReadAlbumsOverride is { } read ? read(_lifetime) : _store.ReadAsync(_lifetime));
            if (_closed) return;
            _readFailed = false;
            SetStatus(null);
            await ShowSnapshotAsync(snapshot, null);
        }
        catch (Exception error) when (IsAlbumError(error))
        {
            if (!_lifetime.IsCancellationRequested) _readFailed = true;
            if (!_closed) SetError(Texts.T("media.albums.failed"));
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                RefreshActions();
                FocusAlbums();
            }
        }
    }

    private async Task ShowSnapshotAsync(MediaAlbumSnapshot snapshot, Guid? id, MediaAlbumMemberKey? member = null, int fallback = 0)
    {
        _snapshot = snapshot;
        SavedMediaAlbum[] albums = snapshot.Albums.OrderBy(album => album.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _updatingAlbums = true;
        try
        {
            _albums.ItemsSource = albums;
            _albums.SelectedItem = albums.FirstOrDefault(album => album.Id == id) ?? albums.FirstOrDefault();
        }
        finally { _updatingAlbums = false; }
        Avalonia.Threading.Dispatcher.UIThread.Post(() => FitAlbumLists(snapshot), Avalonia.Threading.DispatcherPriority.Loaded);
        await ResolveMembersAsync(member, fallback);
    }

    private void FitAlbumLists(MediaAlbumSnapshot snapshot)
    {
        if (_closed || !ReferenceEquals(snapshot, _snapshot)) return;
        // Allow room for the largest album so selection changes never resize the dialog.
        double columns = Math.Max(1, Math.Floor(_members.Bounds.Width / _tileAppearance.CellWidth));
        double rows = snapshot.Albums.Count == 0 ? 0 : Math.Ceiling(snapshot.Albums.Max(a => a.Members.Count) / columns);
        double membersHeight = rows * (_tileAppearance.PreviewHeight + MediaTileMetrics.NameLine + _tileAppearance.Gap);
        double listHeight = snapshot.Albums.Count * (48 + WorkspaceMetrics.Space12);
        double shortHeight = WorkspaceMetrics.DialogPreferredSize(DialogSize.M).Height;
        double chrome = ClientSize.Height - Math.Min(_albums.Bounds.Height, _members.Bounds.Height);
        double target = snapshot.Albums.Count == 0 ? shortHeight : Math.Max(shortHeight, chrome + Math.Max(listHeight, membersHeight));
        _contentSize.Update(this, target < WorkspaceMetrics.DialogPreferredSize(DialogSize.L).Height, new Size(ClientSize.Width, target));
    }

    private async Task ResolveMembersAsync(MediaAlbumMemberKey? member = null, int fallback = 0)
    {
        _resolution?.Cancel();
        _resolution = null;
        _shown = [];
        HasOnlyLocalDraft = false;
        _canOpen = false;
        _appendMembers = [];
        _members.ItemsSource = _shown;
        SetMemberStatus(null);
        if (SelectedAlbum is not { } album || _closed || _lifetime.IsCancellationRequested)
        {
            RefreshActions();
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _resolution = request;
        SetMemberStatus(Texts.T("savedSearch.working"));
        RefreshActions();
        try
        {
            IReadOnlyList<MediaAlbumResolvedMember> resolved = await _resolve(album, request.Token);
            if (_closed || request.IsCancellationRequested || !ReferenceEquals(_resolution, request)) return;
            ShowMembers(resolved, member, fallback);
            SetMemberStatus(resolved.Count == 0 ? Texts.T("media.albums.emptyAlbum") : null);
        }
        catch (Exception error) when (IsAlbumError(error))
        {
            if (!_closed && !request.IsCancellationRequested)
            {
                ShowMembers(album.Members.Select(key => new MediaAlbumResolvedMember(key, null)).ToArray(), member, fallback);
                SetMemberStatus(Texts.T("media.albums.failed"));
            }
        }
        finally
        {
            if (ReferenceEquals(_resolution, request))
            {
                _resolution = null;
                if (!_closed) RefreshActions();
            }
        }
    }

    private void ShowMembers(IReadOnlyList<MediaAlbumResolvedMember> members, MediaAlbumMemberKey? member, int fallback)
    {
        _shown = members;
        _canOpen = members.Any(CanPlay);
        // A linked folder file can acquire a digest after it was added. Both forms still represent its same saved version.
        HashSet<MediaAlbumMemberKey> alreadyInAlbum = members.Select(item => item.Key).ToHashSet();
        if (_selection.Count > 0)
        {
            foreach (MediaLibraryEntry occurrence in members.Where(item => item.Tile is not null).SelectMany(item => item.Tile!.Occurrences))
            {
                if (MediaAlbumMemberKey.BytesOf(occurrence) is { } bytes) alreadyInAlbum.Add(bytes);
                if (MediaAlbumMemberKey.FolderVersionOf(occurrence) is { } folder) alreadyInAlbum.Add(folder);
            }
        }
        _appendMembers = _selection.Where(key => !alreadyInAlbum.Contains(key)).ToArray();
        HasOnlyLocalDraft = members.Count > 0 && _selection.All(alreadyInAlbum.Contains)
            && members.All(item => item.Tile is { } tile && tile.Occurrences.Count > 0
                && tile.Occurrences.All(entry => entry.BooruPostId == null));
        _members.ItemsSource = members;
        if (members.Count > 0)
        {
            _members.SelectedItem = members.FirstOrDefault(item => item.Key == member)
                ?? members[Math.Clamp(fallback, 0, members.Count - 1)];
            _members.ScrollIntoView(_members.SelectedItem!);
        }
    }

    private static bool CanPlay(MediaAlbumResolvedMember member) =>
        member.Tile?.Entry.Presence == MediaLibraryPresence.Present;

    private void OpenGallery(MediaAlbumMemberKey? requestedStart = null)
    {
        if (!_open.IsEnabled || SelectedAlbum is not { } album) return;
        MediaAlbumMemberKey? start = requestedStart ?? (SelectedMember is { } member && CanPlay(member) ? member.Key : null);
        Close(new MediaAlbumOpenRequest(album, start));
    }

    private void BeginEdit(Edit edit)
    {
        if (_snapshot is null || _busy || _edit != Edit.None || _lifetime.IsCancellationRequested) return;
        _editAlbum = SelectedAlbum;
        if (edit != Edit.Create && _editAlbum is null) return;
        _edit = edit;
        _name.Text = edit == Edit.Rename ? _editAlbum?.Name : string.Empty;
        _prompt.Text = edit == Edit.Delete ? Texts.T("media.albums.deletePrompt", _editAlbum!.Name) : null;
        _prompt.IsVisible = edit == Edit.Delete;
        string confirm = Texts.T(edit switch
        {
            Edit.Delete => "media.albums.deleteConfirm",
            Edit.Create when _selection.Count > 0 => "media.albums.createWithSelection",
            _ => "settings.save"
        });
        _confirm.Content = confirm;
        AutomationProperties.SetName(_confirm, confirm);
        _confirm.Classes.Set("danger", edit == Edit.Delete);
        _confirm.Classes.Set("primary", edit != Edit.Delete);
        SetStatus(null);
        RefreshActions();
        if (edit == Edit.Delete) _cancel.Focus();
        else { _name.Focus(); _name.SelectAll(); }
    }

    private void EndEdit()
    {
        _edit = Edit.None;
        _editAlbum = null;
        SetStatus(null);
        RefreshActions();
        FocusAlbums();
    }

    private Task CommitEditAsync()
    {
        if (!_confirm.IsEnabled) return Task.CompletedTask;
        string name = _name.Text ?? string.Empty;
        Guid? id = _editAlbum?.Id;
        MediaAlbumMemberKey? member = SelectedMember?.Key;
        return ChangeAsync((expected, token) => _edit switch
        {
            Edit.Create => _store.CreateAsync(expected, name, _selection, token),
            Edit.Rename => _store.RenameAsync(expected, id!.Value, name, token),
            Edit.Delete => _store.DeleteAsync(expected, id!.Value, token),
            _ => throw new InvalidOperationException("No album edit is active.")
        }, id, member, selectCreated: _edit == Edit.Create);
    }

    private Task AppendAsync()
    {
        if (!_add.IsEnabled || SelectedAlbum is not { } album) return Task.CompletedTask;
        IReadOnlyList<MediaAlbumMemberKey> additions = _appendMembers;
        return ChangeAsync((expected, token) => _store.AppendAsync(expected, album.Id, additions, token),
            album.Id, SelectedMember?.Key);
    }

    private Task RemoveAsync()
    {
        if (!_remove.IsEnabled || SelectedAlbum is not { } album || SelectedMember is not { } member)
            return Task.CompletedTask;
        return ChangeAsync((expected, token) => _store.RemoveAsync(expected, album.Id, [member.Key], token),
            album.Id, null, _members.SelectedIndex, focusMembers: true);
    }

    private Task MoveAsync(int direction)
    {
        if (!(direction < 0 ? _up : _down).IsEnabled || SelectedAlbum is not { } album || SelectedMember is not { } member)
            return Task.CompletedTask;
        return ChangeAsync((expected, token) => _store.MoveAsync(expected, album.Id, member.Key, direction, token),
            album.Id, member.Key, _members.SelectedIndex + direction, focusMembers: true);
    }

    private sealed record MemberDrag(MediaAlbumSnapshot Snapshot, SavedMediaAlbum Album, MediaAlbumMemberKey Key);

    private bool CanDragMember => !_closed && !_busy && !_lifetime.IsCancellationRequested && _resolution is null && _edit == Edit.None;

    private void InitializeMemberDrag()
    {
        WorkspaceDrag.Source(_members, (e, hit) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || !CanDragMember || _snapshot is not { } snapshot
                || SelectedAlbum is not { } album || MemberAt(hit) is not { DataContext: MediaAlbumResolvedMember { Tile: { } tile } row }
                || !MediaPage.LocalDragTile(tile)) return null;
            return new(new MemberDrag(snapshot, album, row.Key), () => CanDragMember
                && ReferenceEquals(_snapshot, snapshot) && ReferenceEquals(SelectedAlbum, album));
        });
        WorkspaceDrag.Target(_members, (value, hit) =>
        {
            if (!CanDragMember || value is not MemberDrag source || !ReferenceEquals(source.Snapshot, _snapshot)
                || !ReferenceEquals(source.Album, SelectedAlbum)
                || MemberAt(hit) is not { DataContext: MediaAlbumResolvedMember { Tile: { } tile } target } item
                || source.Key == target.Key || !MediaPage.LocalDragTile(tile)) return null;
            return new(item, () => OpenActions.Start(() => ChangeAsync((expected, token) =>
                _store.MovePastAsync(expected, source.Album.Id, source.Key, target.Key, token),
                source.Album.Id, source.Key, focusMembers: true), "media.albums.reorder"));
        });
        ListBoxItem? MemberAt(Visual hit) => WorkspaceDrag.Part<ListBoxItem>(hit, _members);
    }

    private async Task ChangeAsync(Func<MediaAlbumSnapshot, CancellationToken, Task<MediaAlbumSnapshot>> change,
        Guid? album, MediaAlbumMemberKey? member, int fallback = 0, bool selectCreated = false, bool focusMembers = false)
    {
        if (_snapshot is not { } expected || _busy || _closed || _lifetime.IsCancellationRequested) return;
        _busy = true;
        SetStatus(Texts.T("savedSearch.working"));
        RefreshActions();
        try
        {
            MediaAlbumSnapshot committed = await change(expected, _lifetime);
            if (_closed) return;
            if (selectCreated) album = committed.Albums.First(item => expected.Albums.All(old => old.Id != item.Id)).Id;
            await ShowSnapshotAsync(committed, album, member, fallback);
            if (_closed) return;
            EndEdit();
            SetStatus(Texts.T("savedSearch.saved"));
        }
        catch (MediaAlbumRevisionException conflict)
        {
            if (_closed) return;
            await ShowSnapshotAsync(conflict.Snapshot, album, member, fallback);
            if (!_closed) SetError(Texts.T("media.albums.conflict"));
        }
        catch (Exception error) when (IsAlbumError(error))
        {
            if (!_closed) SetError(Texts.T("media.albums.failed"));
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                RefreshActions();
                if (_edit is Edit.Create or Edit.Rename) _name.Focus();
                else if (_edit == Edit.Delete) _cancel.Focus();
                else if (focusMembers && SelectedMember is { } selected)
                {
                    // Reordering replaces the member rows. The selected item's container owns keyboard navigation.
                    _members.ScrollIntoView(selected);
                    _members.UpdateLayout();
                    if (_members.ContainerFromItem(selected)?.Focus(NavigationMethod.Tab) != true) FocusAlbums();
                }
                else FocusAlbums();
            }
        }
    }

    private static bool IsAlbumError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or ArgumentException or InvalidOperationException or OperationCanceledException or OverflowException
        or Microsoft.Data.Sqlite.SqliteException;

    private void RefreshActions()
    {
        bool browsing = _edit == Edit.None;
        bool ready = !_busy && !_lifetime.IsCancellationRequested && _snapshot is not null;
        bool album = ready && browsing && SelectedAlbum is not null;
        bool member = album && _resolution is null && SelectedMember is not null;
        bool empty = _snapshot is not null && _snapshot.Albums.Count == 0;
        bool showReload = browsing && _readFailed && _snapshot is null && !_lifetime.IsCancellationRequested;
        if (_albumsEmpty.IsVisible != empty)
        {
            _albumsEmpty.Show(Texts.T("media.albums.empty"), empty ? _create : null);
            if (!empty) _albumActions.Children.Insert(0, _create);
            _create.HorizontalAlignment = empty ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Stretch;
            _create.Classes.Set("primary", empty);
            _albumsEmpty.IsVisible = empty;
            _listPanes.IsVisible = !empty;
        }
        _albums.IsVisible = !empty;
        _albums.IsEnabled = ready && browsing;
        _members.IsEnabled = album && _resolution is null;
        _editorCard.IsVisible = !browsing;
        _name.IsVisible = _edit is Edit.Create or Edit.Rename;
        _name.IsEnabled = ready;
        _create.IsEnabled = ready && browsing;
        _create.IsVisible = !empty || browsing;
        _add.IsVisible = _selection.Count > 0;
        _add.IsEnabled = album && _resolution is null && _appendMembers.Count > 0;
        string? addReason = !_add.IsVisible || _add.IsEnabled ? null
            : SelectedAlbum is null ? Texts.T("media.albums.addNoAlbum")
            : _resolution is not null ? Texts.T("savedSearch.working")
            : _appendMembers.Count == 0 ? Texts.T("media.albums.addAlreadyInAlbum")
            : null;
        ToolTip.SetTip(_add, addReason);
        AutomationProperties.SetHelpText(_add, addReason);
        _albumMore.IsEnabled = album;
        // The "select an album" reason only when none is selected; while one is being edited or loaded "More" keeps its name.
        string moreTip = !album && SelectedAlbum is null ? Texts.T("media.albums.addNoAlbum") : Texts.T("workview.more");
        ToolTip.SetTip(_albumMore, moreTip);
        AutomationProperties.SetHelpText(_albumMore, moreTip);
        _up.IsEnabled = member && _members.SelectedIndex > 0;
        _down.IsEnabled = member && _members.SelectedIndex < _shown.Count - 1;
        _remove.IsEnabled = member;
        _close.IsVisible = browsing;
        _open.IsVisible = _filterInMedia.IsVisible = browsing && !empty && !_membershipOnly;
        _filterInMedia.IsEnabled = album && !_membershipOnly;
        _open.IsEnabled = album && _resolution is null && _canOpen && !_membershipOnly;
        _reload.IsVisible = showReload;
        _reload.IsEnabled = showReload && !_busy && !_closed;
        _close.IsEnabled = !_busy;
        _cancel.IsVisible = _confirm.IsVisible = !browsing;
        _cancel.IsEnabled = !_busy;
        _confirm.IsEnabled = ready && !browsing && (_edit == Edit.Delete || ValidName())
            && (_edit == Edit.Create || _snapshot!.Albums.Any(item => item.Id == _editAlbum?.Id));
        _confirm.IsDefault = _name.IsVisible;

        if (_footerBrowsing != browsing)
        {
            if (browsing)
                DialogFooter.Fill(_footer, primary: _membershipOnly ? _close : _open, secondary: _membershipOnly ? null : [_close],
                    status: _status, leading: [_filterInMedia, _reload]);
            else
                DialogFooter.Fill(_footer, primary: _confirm, secondary: [_cancel], status: _status);
            _footerBrowsing = browsing;
        }
    }

    private bool ValidName()
    {
        try { _ = SavedArchiveSearchStore.ValidateName(_name.Text ?? string.Empty); return true; }
        catch (ArgumentException) { return false; }
    }

    private void FocusAlbums()
    {
        if (_albums.IsEffectivelyEnabled && _albums.IsEffectivelyVisible && SelectedAlbum is { } album)
        {
            _albums.ScrollIntoView(album);
            _albums.UpdateLayout();
            FocusAlbumRow(album);
            // FitAlbumLists can resize the dialog after the row has already taken focus.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && IsActive && ReferenceEquals(SelectedAlbum, album)
                    && _albums.IsEffectivelyEnabled && _albums.IsEffectivelyVisible
                    && FocusManager?.GetFocusedElement() == null)
                    FocusAlbumRow(album);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
            return;
        }
        if (_reload.IsVisible && _reload.IsEnabled) _reload.Focus();
        else if (_create.IsEnabled)
        {
            // Moving Create from the list toolbar can precede the empty state's first layout.
            if (!_create.Focus() && _albumsEmpty.IsVisible)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && IsActive && _albumsEmpty.IsVisible && _create.IsEffectivelyEnabled
                        && _create.IsEffectivelyVisible && FocusManager?.GetFocusedElement() == null)
                        _create.Focus();
                }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else if (_close.IsEnabled) _close.Focus();
    }

    private void FocusAlbumRow(SavedMediaAlbum album)
    {
        if (_albums.ContainerFromItem(album)?.Focus(NavigationMethod.Tab) != true)
            _albums.Focus(NavigationMethod.Tab);
    }

    private void SetError(string text)
    {
        _status.Text = null;
        _status.IsVisible = false;
        _error.Text = text;
    }

    private void SetStatus(string? text)
    {
        _error.Text = null;
        _status.Text = text;
        AutomationProperties.SetName(_status, text);
        _status.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void SetMemberStatus(string? text)
    {
        _memberStatus.Text = text;
        AutomationProperties.SetName(_memberStatus, text);
        _memberStatus.IsVisible = !string.IsNullOrEmpty(text);
    }
}
