using System;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>The Downloads media stage hosted above a virtualized dialog result surface.</summary>
internal sealed class DialogMediaStage : Grid, IDisposable
{
    private readonly InspectorMediaGrid _list;
    private readonly ReaderMediaSidebar _picture;
    private readonly ItemStepper _position;
    private readonly PanelCloseButton _close;
    private readonly ThumbnailDecodeGate _gate;
    private readonly InspectorVideoPosters _posters;
    private readonly GalleryFitPreferences _fit;
    private readonly ReaderInlineVideoController? _videoController;
    private readonly ReaderInlineVideoSlot? _video;
    private readonly bool _openPicture;
    private readonly string _shortcutContext;
    private readonly DispatcherTimer _resize = new() { Interval = TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds) };
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "The running picture load owns and disposes its request, including cancellation.")]
    private CancellationTokenSource? _load;
    private InspectorDialogMediaItem? _dismissed;
    private GalleryEntry? _entry;

    internal DialogMediaStage(string name, InspectorMediaGrid list, ThumbnailDecodeGate gate,
        GalleryFitPreferences fit, string shortcutContext, ReaderInlineVideoController? videoController = null,
        bool openPicture = false)
    {
        Name = name;
        _list = list;
        _gate = gate;
        _fit = fit;
        _shortcutContext = shortcutContext;
        _videoController = videoController;
        _openPicture = openPicture;
        _posters = new(gate);
        IsVisible = false;
        ClipToBounds = true;
        RowDefinitions = new("*,Auto");
        _picture = InspectorStagePicture.Create(name + "Picture");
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
        _position = new(name + "Position", name + "Previous", name + "Next")
        {
            ShowGroupIcon = false, HorizontalAlignment = HorizontalAlignment.Center
        };
        _position.Step += Step;
        _close = new(name + "Close") { HorizontalAlignment = HorizontalAlignment.Right };
        _close.Click += (_, _) => Dismiss();
        _position.Classes.Add("dock-stage-stepper");
        Grid footer = new()
        {
            Height = DockStageMetrics.BandHeight,
            Margin = new Thickness(WorkspaceMetrics.Space4, 0), Children = { _position, _close }
        };
        _close.VerticalAlignment = VerticalAlignment.Center;
        SetRow(footer, 1);
        Children.Add(_picture);
        Children.Add(footer);
        _resize.Tick += (_, _) => { _resize.Stop(); LoadPicture(); };
        _list.SelectionChanged += OnSelection;
        _list.DialogToggleStage = Toggle;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Localize();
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

    internal void Localize()
    {
        _close.LocalizeWithEscape(Texts.T("detail.stageClose"));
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
        else if (returnFocus) _list.FocusCursorContainer(NavigationMethod.Tab);
    }

    internal bool Dismiss()
    {
        if (!IsVisible) return false;
        _dismissed = Selection;
        Refresh();
        return true;
    }

    private void Toggle()
    {
        if (Dismiss()) return;
        _dismissed = null;
        Refresh();
    }

    private void PresentPosition()
    {
        if (_entry == null || Selection is not { } item) return;
        int index = _list.SelectedIndex + 1;
        int count = _list.ItemCount;
        string description = Texts.T("reader.sidebar.position", index, count);
        _position.Reserve(FormattableString.CurrentCulture($"{count} / {count}"));
        _position.CenterWidth = Math.Max(DockStageMetrics.PositionWidth, _position.NaturalCenter());
        _position.Present(index, count, description, marked: false, spaced: true);
        NavStepper.PresentArrow(_position.Previous, index > 1, "gallery.previous", _shortcutContext);
        NavStepper.PresentArrow(_position.Next, index < count, "gallery.next", _shortcutContext);
        AutomationProperties.SetName(_picture, Texts.T("detail.stage") + " · " + item.FileName);
        _picture.Announce(description + " · " + item.FileName);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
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
        Button? focusedArrow = _position.Previous.IsFocused ? _position.Previous : _position.Next.IsFocused ? _position.Next : null;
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
