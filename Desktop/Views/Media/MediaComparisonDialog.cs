using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

internal sealed class MediaComparisonDialog : Window, IDisposable
{
    private sealed class Pane
    {
        internal readonly Canvas Viewport = new()
        {
            ClipToBounds = true, Focusable = true,
            [!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
            [!Control.FocusAdornerProperty] = new DynamicResourceExtension("Workspace.InsetViewportFocusAdorner")
        };
        internal readonly Image Image = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
        internal readonly TextBlock Caption = new() { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "workspace-meta", "tnum" } };
        internal Size OrientedSize;
        internal MediaComparisonPane Dimensions => new(Viewport.Bounds.Size, OrientedSize);
        // P-088: the verified entry for sharper decodes while zooming, and the one running (at most one per pane).
        internal GalleryEntry? Entry;
        internal CancellationTokenSource? Detail;
        internal Size DetailTarget;
    }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<bool> _current;

    private readonly Pane _left = new();
    private readonly Pane _right = new();
    private readonly TextBlock _status = new()
    {
        Text = Texts.T("media.compare.loading"), TextWrapping = TextWrapping.Wrap, Name = "MediaCompareStatus"
    };
    private readonly WorkspaceEmptyState _stageState = WorkspaceEmptyState.Create("MediaComparisonState",
        Texts.T("media.compare.loading"), iconRole: "clock");
    private readonly Button _fit = IconButtons.WithText(Action("MediaCompareFit", "command.gallery.fit"), "maximize-2");
    private readonly Button _zoomIn = IconButtons.WithText(Action("MediaCompareZoomIn", "command.gallery.zoom-in"), "zoom-in");
    private readonly Button _zoomOut = IconButtons.WithText(Action("MediaCompareZoomOut", "command.gallery.zoom-out"), "zoom-out");
    private readonly Button _close = Action("MediaCompareClose", "action.close");
    private bool _languageSubscribed;
    private MediaComparisonView _view = MediaComparisonView.Fit;
    private IPointer? _drag;
    private Point _lastPosition;
    private string? _failure;
    private bool Ready => _left.Image.Source is not null && _right.Image.Source is not null;

    internal MediaComparisonDialog(IReadOnlyList<MediaLibraryEntry> selected,
        Func<CancellationToken, Task<IReadOnlyList<GalleryEntry>>> resolve, Func<bool> current)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        Title = Texts.T("media.compare.title");
        AutomationProperties.SetAutomationId(this, "MediaComparisonDialog");
        AutomationProperties.SetName(this, Title);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        DialogWindow.Configure(this, DialogSize.XL, modal: true);

        Grid panes = new() { ColumnDefinitions = new("*,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        AddPane(panes, _left, 0);
        AddPane(panes, _right, 1);
        Grid.SetColumnSpan(_stageState, 2);
        panes.Children.Add(_stageState);
        Button close = _close;
        close.IsEnabled = true;
        close.Click += (_, _) => Close();
        _fit.Click += (_, _) => SetView(MediaComparisonView.Fit);
        _zoomIn.Click += (_, _) => SetView(_view.ZoomBy(1.25, _left.Dimensions, default));
        _zoomOut.Click += (_, _) => SetView(_view.ZoomBy(.8, _left.Dimensions, default));
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(panes), DialogFooter.Build(close, status: _status, leading: [_zoomOut, _zoomIn, _fit]), fillBody: true),
            modal: true);
        DialogEscape.Attach(this);
        Opened += async (_, _) =>
        {
            close.Focus();
            await LoadAsync(selected, resolve, current);
        };
        Texts.Changed += OnLanguageChanged;
        _languageSubscribed = true;
        Closed += (_, _) =>
        {
            if (_languageSubscribed) { Texts.Changed -= OnLanguageChanged; _languageSubscribed = false; }
            Dispose();
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_lifetime.IsCancellationRequested) return;
        Title = Texts.T("media.compare.title");
        AutomationProperties.SetName(this, Title);
        Relabel(_fit, "command.gallery.fit");
        Relabel(_zoomIn, "command.gallery.zoom-in");
        Relabel(_zoomOut, "command.gallery.zoom-out");
        Relabel(_close, "action.close");
        if (!Ready && string.IsNullOrEmpty(_failure)) _status.Text = Texts.T("media.compare.loading");
        else if (!string.IsNullOrEmpty(_failure)) _failure = _status.Text = Texts.T("media.compare.failed");
        if (_stageState.IsVisible) _stageState.Sentence!.Text = _status.Text;
    });

    private static void Relabel(Button button, string key)
    {
        string label = Texts.T(key);
        button.Content = label;
        AutomationProperties.SetName(button, label);
    }

    public void Dispose()
    {
        if (_lifetime.IsCancellationRequested) return;
        try { _lifetime.Cancel(); }
        finally
        {
            _lifetime.Dispose();
            ReleasePane(_left);
            ReleasePane(_right);
        }
    }

    private static Button Action(string name, string key)
    {
        Button button = new() { Name = name, Content = Texts.T(key), IsEnabled = false };
        AutomationProperties.SetAutomationId(button, name);
        AutomationProperties.SetName(button, Texts.T(key));
        return button;
    }

    private void AddPane(Grid body, Pane pane, int column)
    {
        string viewportId = column == 0 ? "MediaCompareLeft" : "MediaCompareRight";
        AutomationProperties.SetAutomationId(pane.Viewport, viewportId);
        AutomationProperties.SetAutomationId(pane.Caption, viewportId + "Caption");
        pane.Viewport.Children.Add(pane.Image);
        pane.Viewport.SizeChanged += (_, _) => SetView(_view);
        pane.Viewport.PointerWheelChanged += (_, e) =>
        {
            if (!Ready || e.Delta.Y == 0) return;
            Point point = e.GetPosition(pane.Viewport);
            Size bounds = pane.Viewport.Bounds.Size;
            Point anchor = new(point.X - bounds.Width / 2, point.Y - bounds.Height / 2);
            SetView(_view.ZoomBy(Math.Pow(1.25, e.Delta.Y), pane.Dimensions, anchor));
            e.Handled = true;
        };
        pane.Viewport.PointerPressed += (_, e) =>
        {
            if (!Ready || _drag != null || !e.GetCurrentPoint(pane.Viewport).Properties.IsLeftButtonPressed) return;
            pane.Viewport.Focus();
            _drag = e.Pointer;
            _lastPosition = e.GetPosition(pane.Viewport);
            e.Pointer.Capture(pane.Viewport);
            e.Handled = true;
        };
        pane.Viewport.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _drag) return;
            Point position = e.GetPosition(pane.Viewport);
            SetView(_view.Pan(pane.Dimensions, position - _lastPosition), checkSharpness: false);
            _lastPosition = position;
            e.Handled = true;
        };
        pane.Viewport.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _drag) return;
            _drag = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        pane.Viewport.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _drag) _drag = null;
        };
        pane.Viewport.KeyDown += (_, e) => PanByKey(pane, e);
        Grid stack = new() { RowDefinitions = new("Auto,*"), RowSpacing = WorkspaceMetrics.Space8 };
        Grid.SetRow(pane.Viewport, 1);
        stack.Children.AddRange([pane.Caption, pane.Viewport]);
        // Each image gets a quiet surface of its own, so the two canvases do not run into each other.
        Border card = new() { Child = stack };
        card.Classes.Add("workspace-card");
        Grid.SetColumn(card, column);
        body.Children.Add(card);
    }

    private void PanByKey(Pane pane, KeyEventArgs e)
    {
        if (!Ready || e.KeyModifiers != KeyModifiers.None) return;
        Vector delta = e.Key switch
        {
            Key.Left => new(40, 0),
            Key.Right => new(-40, 0),
            Key.Up => new(0, 40),
            Key.Down => new(0, -40),
            _ => default
        };
        if (delta == default) return;
        SetView(_view.Pan(pane.Dimensions, delta), checkSharpness: false);
        e.Handled = true;
    }

    private async Task LoadAsync(IReadOnlyList<MediaLibraryEntry> selected,
        Func<CancellationToken, Task<IReadOnlyList<GalleryEntry>>> resolve, Func<bool> current)
    {
        if (_lifetime.IsCancellationRequested) return;
        Bitmap? left = null, right = null;
        CancellationToken token = _lifetime.Token;
        try
        {
            if (!current()) { Close(); return; }
            IReadOnlyList<GalleryEntry> entries = await resolve(token);
            token.ThrowIfCancellationRequested();
            if (!current()) { Close(); return; }
            if (entries.Count != 2)
            {
                _failure = _status.Text = Texts.T("media.compare.failed");
                _status.Classes.Set("workspace-error", true);
                _stageState.IsError = true;
                _stageState.Sentence!.Text = _failure;
                return;
            }
            // P-088: each pane is decoded at its physical size; zooming in decodes a sharper one when needed (EnsureSharpness).
            double scaling = RenderScaling;
            Size leftTarget = MediaComparisonDecode.Initial(_left.Viewport.Bounds.Size, scaling);
            Size rightTarget = MediaComparisonDecode.Initial(_right.Viewport.Bounds.Size, scaling);
            GalleryImageInfo leftInfo, rightInfo;
            (left, leftInfo) = await GalleryImageDecoder.DecodeAsync(entries[0], new GalleryDecodeRequest.Fit(leftTarget.Width, leftTarget.Height), token);
            token.ThrowIfCancellationRequested();
            if (!current()) { Close(); return; }
            (right, rightInfo) = await GalleryImageDecoder.DecodeAsync(entries[1], new GalleryDecodeRequest.Fit(rightTarget.Width, rightTarget.Height), token);
            token.ThrowIfCancellationRequested();
            if (!current()) { Close(); return; }
            SetCaption(_left, selected[0].Name ?? selected[0].AssetId);
            SetCaption(_right, selected[1].Name ?? selected[1].AssetId);
            _left.OrientedSize = new Size(leftInfo.Width, leftInfo.Height);
            _right.OrientedSize = new Size(rightInfo.Width, rightInfo.Height);
            _left.Image.Source = left;
            _right.Image.Source = right;
            _left.Entry = entries[0];
            _right.Entry = entries[1];
            left = right = null;
            _stageState.IsVisible = false;
            SetView(MediaComparisonView.Fit);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!token.IsCancellationRequested)
            {
                _failure = _status.Text = Texts.T("media.compare.failed");
                _status.Classes.Set("workspace-error", true);
                _stageState.IsError = true;
                _stageState.Sentence!.Text = _failure;
            }
        }
        finally
        {
            left?.Dispose();
            right?.Dispose();
        }
    }

    private void UpdateZoomStatus()
    {
        _status.Classes.Set("workspace-error", false);
        string text = MediaComparisonView.FormatZoomStatus(_view.Zoom);
        if (!string.Equals(_status.Text, text, StringComparison.Ordinal))
            _status.Text = text; // Pan and resize keep the zoom, so the live region stays quiet.
    }

    private void SetView(MediaComparisonView requested, bool checkSharpness = true)
    {
        if (!Ready) return;
        _view = requested.Clamp(_left.Dimensions, _right.Dimensions);
        Place(_left);
        Place(_right);
        _fit.IsEnabled = _zoomOut.IsEnabled = !MediaComparisonView.IsFitZoom(_view.Zoom);
        _zoomIn.IsEnabled = _view.Zoom < MediaComparisonView.MaximumZoom;
        UpdateZoomStatus();
        if (!checkSharpness) return;
        EnsureSharpness(_left);
        EnsureSharpness(_right);
    }

    private double RenderScaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    // P-088: a pane drawn larger than its decoded pixels gets one sharper decode (debounced while zooming, a newer one replaces a
    // running one); the shown bitmap is swapped only when the sharper one is ready, then the old one is disposed.
    private void EnsureSharpness(Pane pane)
    {
        if (pane.Entry is not { } entry || pane.Image.Source is not Bitmap shown) return;
        Size needed = MediaComparisonDecode.Needed(pane.Dimensions, _view.Zoom, RenderScaling);
        if (!MediaComparisonDecode.NeedsSharper(shown.PixelSize, pane.OrientedSize, needed)) return;
        PixelSize target = MediaComparisonDecode.Target(pane.OrientedSize, needed);
        Size capped = new(target.Width, target.Height);
        if (pane.Detail != null && pane.DetailTarget.Width >= capped.Width && pane.DetailTarget.Height >= capped.Height) return;
        pane.Detail?.Cancel();
        CancellationTokenSource detail = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        pane.Detail = detail;
        pane.DetailTarget = capped;
        OpenActions.Start(() => LoadSharperAsync(pane, entry, capped, detail), "media.comparison.sharpen");
    }

    private async Task LoadSharperAsync(Pane pane, GalleryEntry entry, Size needed, CancellationTokenSource detail)
    {
        Bitmap? sharper = null;
        try
        {
            await Task.Delay(150, detail.Token); // zoom steps in quick succession decode once
            (sharper, _) = await GalleryImageDecoder.DecodeAsync(entry, new GalleryDecodeRequest.Fit(needed.Width, needed.Height), detail.Token);
            if (detail.IsCancellationRequested || !ReferenceEquals(pane.Entry, entry)) return;
            if (!_current()) { Close(); return; }
            Bitmap? previous = pane.Image.Source as Bitmap;
            pane.Image.Source = sharper;
            sharper = null;
            previous?.Dispose(); // Source is switched first, then the old pixels go.
        }
        catch (OperationCanceledException) when (detail.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The pane keeps its current pixels; only the extra sharpness is missing.
        }
        finally
        {
            sharper?.Dispose();
            if (ReferenceEquals(pane.Detail, detail)) { pane.Detail = null; pane.DetailTarget = default; }
            detail.Dispose();
        }
    }

    private void Place(Pane pane)
    {
        Rect rect = _view.Place(pane.Dimensions);
        Canvas.SetLeft(pane.Image, rect.X);
        Canvas.SetTop(pane.Image, rect.Y);
        pane.Image.Width = rect.Width;
        pane.Image.Height = rect.Height;
    }

    private static void SetCaption(Pane pane, string? name)
    {
        pane.Caption.Text = name;
        ToolTip.SetTip(pane.Caption, name);
        AutomationProperties.SetName(pane.Viewport, name ?? string.Empty);
    }

    private static void ReleasePane(Pane pane)
    {
        pane.Entry = null;
        pane.Detail?.Cancel();
        SetCaption(pane, null);
        Bitmap? image = pane.Image.Source as Bitmap;
        pane.Image.Source = null;
        image?.Dispose();
    }
}
