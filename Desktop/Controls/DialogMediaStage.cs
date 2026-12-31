using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>The Downloads media stage hosted above a virtualized dialog result surface.</summary>
internal sealed class DialogMediaStage : Grid, IDisposable
{
    private readonly InspectorMediaGrid _list;
    private readonly ReaderMediaSidebar _picture;
    private readonly MediaStageBar _bar;
    private readonly Button _more;
    private readonly ThumbnailDecodeGate _gate;
    private readonly InspectorVideoPosters _posters;
    private readonly GalleryFitPreferences _fit;
    private readonly ReaderInlineVideoController? _videoController;
    private readonly ReaderInlineVideoSlot? _video;
    private readonly bool _openPicture;
    private readonly DispatcherTimer _resize = new() { Interval = TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds) };
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "The running picture load owns and disposes its request, including cancellation.")]
    private CancellationTokenSource? _load;
    private InspectorDialogMediaItem? _dismissed;
    private GalleryEntry? _entry;
    private readonly string _shortcutContext;
    private ArchiveFavoriteButton? _favorite;
    private WindowState? _beforeFullscreen;
    private readonly HeldKeyLatch _decisionKeys = new();
    internal Func<GalleryEntry, bool>? IsFavorite { get; set; }
    internal Func<GalleryEntry, Task>? ToggleFavoriteAsync { get; set; }
    internal Func<GalleryEntry, bool, Task>? SetFavoriteAsync { get; set; }
    internal Func<GalleryEntry, int?>? ReadRating { get; set; }
    internal Func<GalleryEntry, int?, Task>? WriteRatingAsync { get; set; }

    internal DialogMediaStage(string name, InspectorMediaGrid list, ThumbnailDecodeGate gate,
        GalleryFitPreferences fit, string shortcutContext, ReaderInlineVideoController? videoController = null,
        bool openPicture = false)
    {
        Name = name;
        _list = list;
        _gate = gate;
        _fit = fit;
        _videoController = videoController;
        _openPicture = openPicture;
        _shortcutContext = shortcutContext;
        _posters = new(gate);
        IsVisible = false;
        ClipToBounds = true;
        RowDefinitions = new("*,Auto");
        // r93: the same stage as Downloads (ⓘ at the picture corner) with the shared bar under it.
        _picture = InspectorStagePicture.Create(name + "Picture", docked: true);
        _picture.Open.IsVisible = false;
        _picture.SingleClickActs = true;
        _picture.PictureActivated += (_, _) =>
        {
            if (_openPicture) _list.DialogActivate?.Invoke();
            else if (_video is { IsOffered: true } video)
                OpenActions.Start(video.ToggleAsync, "dialog.stage-video");
        };
        if (openPicture) _picture.GalleryRequested += (_, _) => _list.DialogActivate?.Invoke();
        if (videoController != null)
        {
            _video = new(_picture.FrameArea, activatorWhenIdle: false)
            {
                ShortcutContext = shortcutContext, ContainVideoFrame = true, ForceSoftwareVideo = true, StageTransportOverlay = true,
                PointerPlayFocus = () => _picture.Focus(NavigationMethod.Pointer),
                PictureActivated = openPicture ? () => _list.DialogActivate?.Invoke() : null
            };
            _picture.VideoRow.Children.Add(_video.Below);
        }
        _picture.Frame.SizeChanged += (_, _) => QueuePicture();
        _bar = new MediaStageBar(name + "Bar", name) { Step = Step };
        _bar.BindPositionJump(this, number => Step(number - 1 - _list.SelectedIndex));
        _more = MediaStageBar.MoreButton(name + "More", BuildMenu);
        _bar.Attach(MediaStageSlot.More, _more);
        _picture.LocalPictureExposureChanged = RefreshDecisions;
        SetRow(_bar, 1);
        Children.Add(_picture);
        Children.Add(_bar);
        _resize.Tick += (_, _) => { _resize.Stop(); LoadPicture(); };
        _list.SelectionChanged += OnSelection;
        _list.DialogToggleStage = Toggle;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Localize();
    }

    internal void EnableDecisions()
    {
        if (_favorite != null) return;
        _favorite = new ArchiveFavoriteButton { Name = Name + "Favorite", KeyContext = _shortcutContext };
        AutomationProperties.SetAutomationId(_favorite, _favorite.Name);
        _bar.Attach(MediaStageSlot.Favorite, _favorite);
        _bar.EnableRating();
        RefreshDecisions();
    }

    private void RefreshDecisions()
    {
        _bar.SetPositionExposed(_picture.IsLocalPictureExposed && !_picture.IsShowingStalePicture);
        if (_favorite == null) return;
        GalleryEntry? entry = _entry;
        bool CurrentEntry() => entry != null && Current(entry) && _picture.IsLocalPictureExposed && !_picture.IsShowingStalePicture;
        _favorite.Configure(() => CurrentEntry() && _picture.CanUseMediaActions && ToggleFavoriteAsync != null,
            () => CurrentEntry() && IsFavorite?.Invoke(entry!) == true,
            async () =>
            {
                if (!CurrentEntry() || ToggleFavoriteAsync is not { } toggle) return;
                // Keep the requested state across asynchronous file verification.
                bool? marked = IsFavorite?.Invoke(entry!);
                if (await _picture.VerifyImageActionAsync() && CurrentEntry())
                {
                    if (marked.HasValue && SetFavoriteAsync is { } set) await set(entry!, !marked.Value);
                    else if (IsFavorite?.Invoke(entry!) == marked) await toggle(entry!);
                }
                RefreshDecisions();
            });
        int? rating = null;
        bool known = false;
        if (CurrentEntry() && ReadRating is { } read)
        {
            try { rating = read(entry!); known = true; }
            catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException or ArgumentException) { }
        }
        _bar.PresentRating(rating, known && entry is { Asset.PreviewOnly: false } && _picture.CanUseMediaActions
            && WriteRatingAsync is { } write
            ? async value =>
            {
                if (!CurrentEntry() || !await _picture.VerifyImageActionAsync() || !CurrentEntry()) return;
                await write(entry, value);
                RefreshDecisions();
            }
            : null, entry?.EntryKey);
    }

    internal void HostAbove(Grid layout, int row, double stageWeight = 1)
    {
        SetRow(this, row);
        layout.RowDefinitions[row].Height = new GridLength(0);
        layout.Children.Insert(Math.Min(row, layout.Children.Count), this);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
                layout.RowDefinitions[row].Height = IsVisible ? new GridLength(stageWeight, GridUnitType.Star) : new GridLength(0);
        };
    }

    private InspectorDialogMediaItem? Selection => _list.SelectedItem as InspectorDialogMediaItem;

    private ContextMenu BuildMenu(Control origin)
    {
        MenuItem close = new()
        {
            Header = Texts.T("detail.stageClose"), Icon = CommandBindings.NamedIcon("x"), InputGesture = new KeyGesture(Key.Escape)
        };
        AutomationProperties.SetAutomationId(close, Name + "Close");
        close.Click += (_, _) => DismissStage();
        GalleryEntry? entry = _entry;
        ContextMenu menu = new();
        if (_openPicture)
        {
            MenuItem open = new() { Header = CommandCatalog.Label("gallery.open"), Icon = CommandBindings.Icon("gallery.open") };
            open.Click += (_, _) => { if (entry != null && Current(entry)) _list.DialogActivate?.Invoke(); };
            menu.Items.Add(open);
        }
        menu.Items.Add(close);
        return _bar.PrependOverflow(menu, () => entry != null && Current(entry));
    }

    internal void Localize()
    {
        if (_openPicture) AutomationProperties.SetHelpText(_picture, Texts.T("detail.stageKeys"));
        PresentPosition();
    }

    private void OnSelection(object? sender, SelectionChangedEventArgs e)
    {
        _dismissed = null;
        Refresh();
    }

    internal void Refresh()
    {
        GalleryEntry? entry = ReferenceEquals(Selection, _dismissed) ? null : Selection?.PreviewSource;
        if (entry is not { Kind: SavedMediaKind.Image or SavedMediaKind.Video }
            || _list.PreviewAllowed?.Invoke(entry) == false) entry = null;
        if (ReferenceEquals(_entry, entry)) return;
        bool openingStage = entry != null && !IsVisible;
        bool returnFocus = IsKeyboardFocusWithin && entry == null;
        ClearPicture();
        _entry = entry;
        IsVisible = entry != null;
        if (entry != null)
        {
            _picture.ShowPlaceholder(Texts.T("reader.sidebar.loading"));
            _picture.Describe(string.Empty, Selection!.FileName, string.Empty, canOpen: _openPicture, mediumKey: entry.Asset.Path);
            _picture.SetImageVerification(entry.Kind == SavedMediaKind.Image ? null : true, entry);
            _picture.SetVideoFrameAspect(entry.Kind == SavedMediaKind.Video
                ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
                : null, reservedTransportHeight: CanOfferVideo(entry) ? ReaderInlineVideoSlot.ReservedTransportHeight : 0);
            _picture.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show, () => Current(entry)), _video);
            _video?.OfferSavedPreview(_videoController, entry, () => Current(entry), () => _list.DialogActivate?.Invoke());
            PresentPosition();
            if (openingStage)
            {
                // Opening the stage reduces the results viewport. Reveal the selection in the new viewport.
                Dispatcher.UIThread.Post(() =>
                {
                    if (Current(entry)) _list.SelectAndReveal(_list.SelectedIndex);
                }, DispatcherPriority.Loaded);
            }
            else _list.SelectAndReveal(_list.SelectedIndex);
            QueuePicture();
        }
        RefreshDecisions();
        if (returnFocus) _list.FocusCursorContainer(NavigationMethod.Tab);
    }

    private bool LeaveFullscreen()
    {
        if (_beforeFullscreen is not { } previous || TopLevel.GetTopLevel(this) is not Window dialog) return false;
        _beforeFullscreen = null;
        if (dialog.WindowState != WindowState.FullScreen) return false;
        dialog.WindowState = previous;
        return true;
    }

    internal bool Dismiss() => LeaveFullscreen() || DismissStage();

    private bool DismissStage()
    {
        LeaveFullscreen();
        if (!IsVisible) return false;
        _dismissed = Selection;
        Refresh();
        return true;
    }

    private void Toggle()
    {
        if (DismissStage()) return;
        _dismissed = null;
        Refresh();
    }

    private void PresentPosition()
    {
        if (_entry == null || Selection is not { } item) return;
        int index = _list.SelectedIndex + 1;
        int count = _list.ItemCount;
        string description = Texts.T("reader.sidebar.position", index, count);
        _bar.SetPosition(index, count, description, _entry);
        AutomationProperties.SetName(_picture, Texts.T("detail.stage") + " · " + item.FileName);
        _picture.Announce(description + " · " + item.FileName);
    }

    // The stage's own commands take a key before the default speed command (a person's binding of one of them to X or C).
    internal bool OwnerClaims(Func<string, bool> matches)
    {
        if (_favorite is { IsEffectivelyEnabled: true })
        {
            using var context = EffectiveShortcutBindings.EnterKeyContext(_shortcutContext);
            if (FavoriteKeys.Classify(matches) != FavoriteKeyAction.None) return true;
        }
        if (_bar[MediaStageSlot.Rating] == null) return false;
        using var rating = EffectiveShortcutBindings.EnterKeyContext("gallery");
        for (int value = 0; value <= 5; value++)
            if (matches(value == 0 ? "media.rating.clear" : "media.rating.set-" + value)) return true;
        return false;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_bar.RoutePositionKey(e)) return;
        if (e.Handled || ShortcutService.IsCapturing || e.Source is not GalleryTransportSlider && CommandRouter.IsNativeInput(e.Source, e.Key)) return;
        if (_favorite != null && e.Key == Key.F && e.KeyModifiers == KeyModifiers.None
            && ShortcutService.Current.Matches(e, "window.fullscreen", _shortcutContext)
            && TopLevel.GetTopLevel(this) is Window dialog && !CommandRouter.HasOpenPopup(dialog))
        {
            e.Handled = true;
            _decisionKeys.Observe(this);
            if (_decisionKeys.IsRepeat(e.Key) || LeaveFullscreen()) return;
            if (dialog.WindowState == WindowState.FullScreen)
            {
                dialog.WindowState = WindowState.Normal;
                return;
            }
            _beforeFullscreen = dialog.WindowState;
            dialog.WindowState = WindowState.FullScreen;
            return;
        }
        if (_bar.RouteRatingKey(e)) { e.Handled = true; return; }
        if (StageVideoKeys.TryRoute(e, _video, OwnerClaims)) return;
        if (_favorite is { IsEffectivelyEnabled: true } favorite)
        {
            var action = FavoriteKeys.Classify(id => ShortcutService.Current.Matches(e, id, _shortcutContext));
            if (action != FavoriteKeyAction.None)
            {
                e.Handled = true;
                _decisionKeys.Observe(this);
                if (!_decisionKeys.IsRepeat(e.Key) && _entry != null
                    && (action == FavoriteKeyAction.Toggle || IsFavorite?.Invoke(_entry) == (action == FavoriteKeyAction.Remove)))
                    favorite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
        }
        if (_bar[MediaStageSlot.Rating] != null)
        {
            for (int value = 0; value <= 5; value++)
            {
                string command = value == 0 ? "media.rating.clear" : "media.rating.set-" + value;
                if (!ShortcutService.Current.Matches(e, command, "gallery")) continue;
                e.Handled = _bar.RequestRating(value == 0 ? null : value);
                return;
            }
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key is Key.Left or Key.Right)
        {
            if (e.Source is GalleryTransportSlider && _video?.Player is { } player)
                player.SeekByStep(forward: e.Key == Key.Right);
            else Step(e.Key == Key.Right ? 1 : -1);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && (ReferenceEquals(e.Source, _picture) || e.Source is GalleryTransportSlider)
            && _entry?.Kind == SavedMediaKind.Video)
        {
            if (_video is { IsOffered: true } video)
                OpenActions.Start(video.ToggleAsync, "dialog.stage-video");
            e.Handled = true;
        }
        else if (ReferenceEquals(e.Source, _picture) && (e.Key == Key.Enter))
        {
            _list.DialogActivate?.Invoke();
            e.Handled = true;
        }
    }

    private void Step(int delta)
    {
        int next = _list.SelectedIndex + delta;
        Button? focusedArrow = _bar.Previous.IsFocused ? _bar.Previous : _bar.Next.IsFocused ? _bar.Next : null;
        if (_list.SelectAndReveal(next) && focusedArrow is { IsEnabled: false } && IsVisible)
            _picture.Focus(NavigationMethod.Directional);
    }

    private bool Current(GalleryEntry entry) => IsEffectivelyVisible && ReferenceEquals(_entry, entry)
        && _list.PreviewAllowed?.Invoke(entry) != false;

    private bool CanOfferVideo(GalleryEntry entry) => _videoController?.Options.Enabled == true
        && entry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false };

    private void QueuePicture()
    {
        if (_entry == null) return;
        _resize.Stop();
        _resize.Start();
    }

    private void LoadPicture()
    {
        if (_entry is not { } entry || !Current(entry)) return;
        Size box = _picture.Frame.Bounds.Size;
        if (box.Width < 1 || box.Height < 1) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        string key = entry.Asset.Path;
        ReaderMediaLoadTicket ticket = _picture.Load.Begin(key, ReaderMediaSidebarRules.PhysicalTarget(box, scale));
        if (ticket.UpToDate) return;
        _load?.Cancel();
        _load = new CancellationTokenSource();
        CancellationTokenSource request = _load;
        OpenActions.Start(async () =>
        {
            try
            {
                await InspectorStagePicture.LoadAsync(_picture, entry, key, box, scale, ticket, _fit,
                    () => ReferenceEquals(_load, request) && Current(entry), request.Token, _gate, _posters, videoPlayable: CanOfferVideo(entry));
                if (Current(entry)) RefreshDecisions();
            }
            finally
            {
                if (ReferenceEquals(_load, request)) _load = null;
                request.Dispose();
            }
        }, "dialog.media-stage");
    }

    internal void Clear()
    {
        ClearPicture();
        IsVisible = false;
        _bar.SetPosition(0, 0, null);
        RefreshDecisions();
    }

    private void ClearPicture()
    {
        _resize.Stop();
        _video?.WithdrawPreview();
        _load?.Cancel();
        _load = null;
        if (_entry != null)
        {
            _entry = null;
            _picture.Load.Cancel();
            _picture.ShowEmpty();
            _picture.BindLocalPicture(null);
        }
    }

    public void Dispose()
    {
        _list.SelectionChanged -= OnSelection;
        _list.DialogToggleStage = null;
        Clear();
    }
}
