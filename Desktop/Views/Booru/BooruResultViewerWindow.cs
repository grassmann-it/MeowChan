using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// A Booru-only composition of the existing gallery image surface. It starts with the preview
/// already fetched by Search and loads a bounded sample for the active post.
/// The synthetic entries below are display identities, never published assets or library entries.
/// </summary>
internal sealed class BooruResultViewerWindow : Window, IAsyncDisposable
{
    private readonly BooruSearchModel _search;
    private BooruResultTarget _target;
    private readonly HashSet<string> _selected;
    private readonly Action _selectionChanged;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "DisposeViewerAsync disposes the gallery after the slot drains its playback.")]
    private readonly GalleryViewer _viewer;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "DisposeAsync disposes the slot before awaiting its native resource cleanup.")]
    private readonly BooruPlaybackSlot _playback;
    private readonly Func<BooruPlaybackOptions> _playbackOptions;
    private GalleryEntry? _playingEntry;
    private BooruResultTarget? _playingTarget;
    private readonly BooruPreviewPresentation _presentation;
    private readonly BooruGallerySampleLoader _sample = new();
    private readonly Func<BooruGallerySampleLimits>? _sampleSettings;
    private readonly BooruGalleryToolbar _toolbar;
    private readonly BooruGalleryTags _tags = new();
    private readonly ToggleButton _tagsToggle = new()
    {
        Name = "BooruViewerTagsToggle", Classes = { "bar-flat", "toolbar-toggle", "icon-square" }
    };
    private bool _tagsOpen = true;
    private readonly BooruAttribution _attribution = new();
    private readonly TextBlock _caption = new() { Name = "BooruViewerCaption", Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
    private BooruGallerySampleLimits _appliedLimits;
    private byte[]? _shownBytes;
    private GalleryEntry? _shownEntry;
    private BooruPreviewState? _shownPreview;
    private BooruPreviewState? _previewDisplayState;
    private bool _previewDecoded;
    private string? _shownId;
    private bool _ended;
    private bool _playbackSuspended;

    internal (Size Size, PixelPoint Position)? NormalBounds { get; private set; }
    internal BooruPostKey CurrentPost => _target.Post.Identity;
    internal string CurrentPostId => CurrentPost.PostId;
    internal Task Cleanup { get; private set; } = Task.CompletedTask;
    private BooruResultRowView? Row => _ended ? null : _search.ResultRow(_target);

    internal BooruResultViewerWindow(BooruSearchModel search, BooruResultTarget target, HashSet<string> selected, Action selectionChanged,
        BooruPreviewDecoder? decoder = null, Action<string, BooruResultTarget>? openPost = null, Func<BooruGallerySampleLimits>? sampleSettings = null, Func<BooruPlaybackOptions>? playbackOptions = null,
        VideoDecodingSession? videoDecoding = null, BooruPreviewRevealScope? revealScope = null)
    {
        _search = search;
        _sampleSettings = sampleSettings;
        _playbackOptions = playbackOptions ?? (() => BooruPlaybackOptions.From(null));
        _target = target;
        _selected = selected;
        _selectionChanged = selectionChanged;
        Name = "BooruResultViewer";
        DialogWindow.Configure(this, DialogSize.XL, modal: false);
        _viewer = new(externalChrome: true, shortcutContext: CommandCatalog.BooruViewer, booruPlayback: true)
        {
            AllowsMedia = AllowsEntry,
            VideoDecoding = videoDecoding
        };
        _viewer.Configure(false, false, false, true, 0);
        _viewer.SetViewportBackgroundResource(BooruGalleryPanel.StageBackground);
        decoder ??= new BooruPreviewDecoder();
        _viewer.DecodeImageAsync = async (entry, request, token) =>
        {
            token.ThrowIfCancellationRequested();
            // Capture this entry's immutable preview on the dispatcher, never query mutable rows
            // from a worker. Gallery owns cancellation, UI adoption and stale-bitmap disposal.
            if (!ReferenceEquals(_shownEntry, entry) || _shownBytes is not { } bytes)
                throw new InvalidOperationException("The current Booru preview is unavailable.");
            BooruResultTarget target = _target;
            try
            {
                var decoded = await decoder.DecodeAsync(bytes, request, _appliedLimits, token);
                if (!token.IsCancellationRequested && ReferenceEquals(_shownEntry, entry) && !_previewDecoded)
                {
                    _previewDecoded = true;
                    OnChanged();
                }
                return decoded;
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                if (!token.IsCancellationRequested && ReferenceEquals(_shownEntry, entry)
                    && _search.ResultRow(target) is { } current && ReferenceEquals(current.PreviewBytes, bytes)
                    && PreviewTreatment(current.Post) != BooruPreviewTreatment.Hide)
                {
                    _previewDecoded = false;
                    bool pixelLimit = GalleryImageDecoder.IsLimitError(error);
                    _previewDisplayState = pixelLimit ? BooruPreviewState.PixelLimit : BooruPreviewState.Unavailable;
                    if (pixelLimit) OnChanged();
                    else _search.ReportPreviewDecodeFailure(target.Revision, target.Post.Identity, bytes);
                }
                throw;
            }
        };
        _toolbar = new("BooruViewer", popout: true, panelToggle: _tagsToggle);
        _tagsToggle.Content = CommandBindings.ButtonIcon("panel-right", 16, byKey: true);
        IconButtons.Record(_tagsToggle, "panel-right");
        AutomationProperties.SetAutomationId(_tagsToggle, _tagsToggle.Name);
        _tagsToggle.Click += (_, _) =>
        {
            if (Row is not { Post.Tags.IsEmpty: false } row) return;
            _tagsOpen = !_tagsOpen;
            RenderTags(row.Post);
        };
        _viewer.CloseRequested += Close;
        _viewer.FullscreenRequested += _toolbar.ToggleFullscreen;
        _viewer.MoveRequested += Move;
        _viewer.BoundaryMoveRequested += last => Move(last ? 1 : -1, toBoundary: true);

        _toolbar.Move = Move;
        _toolbar.MoveToBoundary = last => Move(last ? 1 : -1, toBoundary: true);
        _toolbar.ToggleSelection = ToggleSelection;
        _toolbar.Load = () => OpenActions.Start(DownloadAsync, "booru.viewer.download");
        _toolbar.OpenPost = () =>
        {
            if (Row is { } current && BooruPostLinks.TryCanonical(current.Post, out string url)) openPost?.Invoke(url, _target);
        };
        _attribution.OpenSource = url =>
        {
            if (Row is not null) openPost?.Invoke(url, _target);
        };
        _toolbar.Close = Close;

        _playback = new(_viewer, BooruPlaybackPriority.Window, search.LoadPlaybackAsync,
            target => !_ended && _target == target && search.IsPlaybackCurrent(target),
            _playbackOptions, PlayEntryAsync, ConcealPlayback, ReleasePlaybackAsync);
        _viewer.RetireExternalPlayback = _playback.Retire;
        _viewer.ExternalPlaybackFailed += _playback.Fail;
        Panel picture = new() { Children = { _viewer, _playback.PlayButton! } };
        _presentation = new(picture, () => Row is { } row && PreviewTreatment(row.Post) != BooruPreviewTreatment.Hide,
            shortcutContext: CommandCatalog.BooruViewer) { RevealScope = revealScope };
        _presentation.PictureExposureChanged += RefreshPlayback;
        _viewer.LostFocus += (_, _) => _presentation.EndKeyboardReveal();
        Grid stage = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _presentation, _tags } };
        Grid.SetColumn(_tags, 1);
        _tags.StackWhenNarrow(stage, _tags, 1, inline: false);
        StackPanel caption = new() { Classes = { "workspace-field" }, Children = { _toolbar.Select, _attribution, _caption } };
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = WorkspaceTokens.Space(8),
            [!MarginProperty] = new DynamicResourceExtension("Workspace.Inset.Page"),
            Children = { _toolbar, stage, caption }
        };
        Grid.SetRow(stage, 1);
        Grid.SetRow(caption, 2);
        DialogWindow.Frame(this, root, modal: false);
        AutomationProperties.SetLiveSetting(_caption, AutomationLiveSetting.Polite);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => _presentation.RevealKeyUp(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        PositionChanged += (_, _) => CaptureNormalBounds();
        Resized += (_, _) => CaptureNormalBounds();
        Closing += (_, _) => CaptureNormalBounds();
        Opened += (_, _) =>
        {
            _viewer.ApplyTemplate();
            CaptureNormalBounds();
            Refresh();
            _viewer.Focus();
        };
        _sample.AllowsMedia = post => PreviewTreatment(post) != BooruPreviewTreatment.Hide;
        _search.Changed += OnChanged;
        if (_search.PreviewContent is { } content) content.PreviewPresentationChanged += OnPreviewPrivacyChanged;
        Texts.Changed += OnLanguageChanged;
        ShortcutService.Changed += OnChanged;
        Closed += (_, _) => OpenActions.Start(() => DisposeAsync().AsTask(), "booru.viewer.dispose");
    }

    public ValueTask DisposeAsync()
    {
        if (!_ended)
        {
            _ended = true;
            _sample.Pause();
            _search.Changed -= OnChanged;
            if (_search.PreviewContent is { } content) content.PreviewPresentationChanged -= OnPreviewPrivacyChanged;
            Texts.Changed -= OnLanguageChanged;
            ShortcutService.Changed -= OnChanged;
            _presentation.PictureExposureChanged -= RefreshPlayback;
            _playback.Dispose();
            Cleanup = DisposeViewerAsync();
        }
        return new(Cleanup);
    }

    private async Task DisposeViewerAsync()
    {
        await _playback.Cleanup;
        _viewer.ExternalPlaybackFailed -= _playback.Fail;
        _viewer.RetireExternalPlayback = null;
        await _viewer.DisposeAsync();
    }

    private bool AllowsEntry(GalleryEntry entry)
    {
        if (Row is not { } row || PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide) return false;
        if (ReferenceEquals(_playingEntry, entry))
            return _playingTarget == _target && _playback.IsCurrent() && _presentation.IsPictureExposed;
        return ReferenceEquals(_shownEntry, entry) && _playingEntry is null;
    }

    private async Task<bool> PlayEntryAsync(GalleryEntry entry, CancellationToken token)
    {
        _playingEntry = entry;
        _playingTarget = _target;
        _sample.Pause();
        ReaderInlineVideoOptions options = _playbackOptions().Video;
        _viewer.Configure(false, false, true, true, options.Volume);
        _viewer.ConfigurePlayback(new GalleryPlaybackPreferences { VideoRepeat = true });
        _viewer.VideoSeekStepSeconds = options.SeekStepSeconds;
        _viewer.VideoVolumeWheelStep = options.VolumeWheelStep;
        await _viewer.ShowAsync(entry, token);
        bool ready = !token.IsCancellationRequested && _viewer.IsBooruPlaybackReady;
        if (ready && Row is { } current) RenderCaption(current);
        return ready;
    }

    private void ConcealPlayback()
    {
        if (_playingEntry is not null) _viewer.ConcealBooruPlayback();
    }

    private async Task ReleasePlaybackAsync()
    {
        await _viewer.ReleaseBooruPlaybackAsync();
        _playingEntry = null;
        _playingTarget = null;
        _shownId = null;
        if (Row is not { } row) return;
        if (PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide) WithdrawPicture(afterPlayback: true);
        else
        {
            // Playback replaced the displayed sample along with the preview.
            if (_sample.State == BooruGallerySampleState.Shown) _sample.Reset(offered: true);
            ShowPreview(row);
            StartSample(row);
        }
        RenderCaption(row);
    }

    internal void SuspendPlayback(bool suspended)
    {
        _playbackSuspended = suspended;
        if (!suspended && !_ended) Refresh();
        else RefreshPlayback();
    }

    internal void RefreshPlayback() =>
        _playback.Present(_playbackSuspended || Row is null ? null : _target, _presentation.IsPictureExposed);

    private void RenderTags(BooruPostView post)
    {
        bool hasTags = !post.Tags.IsEmpty;
        if ((!hasTags || !_tagsOpen) && (_tags.IsKeyboardFocusWithin || !hasTags && _tagsToggle.IsFocused))
            _viewer.Focus();
        _tags.Present(post, _tagsOpen);
        _tagsToggle.IsVisible = hasTags;
        _tagsToggle.IsChecked = hasTags && _tagsOpen;
        string title = Texts.T(_tagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
        AutomationProperties.SetName(_tagsToggle, title);
        AutomationProperties.SetHelpText(_tagsToggle, title);
        ToolTip.SetTip(_tagsToggle, title);
    }

    private void OnChanged() => Dispatcher.Post(() => { if (!_ended) Refresh(); }, DispatcherPriority.Send);
    private void OnLanguageChanged(object? sender, EventArgs e) => OnChanged();

    internal void RefreshSampleSettings()
    {
        if (!_ended && IsVisible && _appliedLimits.DisplayLimits != PreviewLimits().DisplayLimits) Refresh();
    }

    internal void RestoreNormalBounds(Window owner, (Size Size, PixelPoint Position) bounds)
    {
        var screen = owner.Screens.ScreenFromPoint(bounds.Position) ?? owner.Screens.ScreenFromWindow(owner);
        if (screen is null) return;
        WindowStartupFit fit = DialogFit.Compute(bounds.Size, null, new Size(MinWidth, MinHeight),
            screen.WorkingArea, screen.Scaling, bounds.Position);
        WindowStartupLocation = WindowStartupLocation.Manual;
        MinWidth = fit.Minimum.Width;
        MinHeight = fit.Minimum.Height;
        Width = fit.Client.Width;
        Height = fit.Client.Height;
        Position = fit.Position;
    }

    private void CaptureNormalBounds()
    {
        if (IsVisible && WindowState == WindowState.Normal && ClientSize.Width > 0 && ClientSize.Height > 0)
            NormalBounds = (ClientSize, Position);
    }

    private void Move(int offset) => Move(offset, toBoundary: false);

    private void Move(int offset, bool toBoundary)
    {
        BooruSearchView view = _search.View;
        ImmutableArray<BooruResultRowView> rows = view.VisibleRows;
        int index = CurrentIndex(view.ResultRevision, rows);
        if (index < 0 || Row is null) { Close(); return; }
        int next = toBoundary ? (offset > 0 ? rows.Length - 1 : 0) : Math.Clamp(index + offset, 0, rows.Length - 1);
        if (index == next) return;
        BooruResultTarget target = BooruResultTarget.From(view, rows[next]);
        if (_search.ResultRow(target) is null) return;
        _target = target;
        Refresh();
    }

    private int CurrentIndex(BooruResultRevision revision, ImmutableArray<BooruResultRowView> rows) =>
        revision == _target.Revision ? rows.IndexWhere(row => ReferenceEquals(row.Post, _target.Post)) : -1;

    private void ToggleSelection()
    {
        if (Row is null) return;
        if (!_selected.Add(CurrentPostId)) _selected.Remove(CurrentPostId);
        _selectionChanged();
        Refresh();
    }

    private async Task DownloadAsync()
    {
        // Resolve the current row again; never let an old button closure target a previous image.
        if (Row is not { } row) return;
        string id = row.Post.PostId;
        if (row.CanRetry) await _search.RetryOriginalAsync(id, _target);
        else if (row.CanLoad) await _search.LoadOriginalAsync(id, _target);
        if (!_ended) Refresh();
    }

    private static readonly string[] ImageCommands =
    [
        "gallery.fit", "gallery.fit-width", "gallery.fit-height", "gallery.actual-size",
        "gallery.zoom-in", "gallery.zoom-out", "gallery.rotate", "gallery.flip-horizontal"
    ];

    // The speed of a result video: the composed viewer acts on these (its own video keys), so the window lets them through.
    private static readonly string[] SpeedCommands = ["video.speed-down", "video.speed-up", "video.speed-reset", "video.speed-choose"];

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing) return;
        // Handle the window commands before filtering keys for the image viewer.
        WindowChromeBar.RouteWindowShortcuts(this, WindowChromeKind.Window, e);
        if (e.Handled) return;
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None
            && _viewer.IsKeyboardFocusWithin && !ItemActivation.IsOwnedByInteractivePart(e.Source, _viewer)
            && (_viewer.TryToggleBooruPlayback() || _playback.TryPlayManually()))
        {
            e.Handled = true;
            return;
        }
        _toolbar.RouteKey(e, _viewer, _presentation);
        if (e.Handled || BooruGalleryToolbar.ChildOwnsKeys(e)
            || e.KeyModifiers == KeyModifiers.None && e.Key is Key.Space or Key.Enter) return;
        using var context = EffectiveShortcutBindings.EnterKeyContext(CommandCatalog.BooruViewer);
        // Permit only image-view commands through to the composed viewer; local-media commands,
        // slideshow, rating and tagging do not apply to a result that has not been downloaded.
        if (e.Key == Key.Tab || ImageCommands
            .Any(id => CommandBindings.Matches(e, id)) || SpeedCommands.Any(id => !CommandRouter.IsNativeInput(e.Source, e.Key) && ShortcutService.Current.Matches(e, id, "gallery"))) return;
        e.Handled = true;
    }

    private void Refresh()
    {
        BooruSearchView view = _search.View;
        ImmutableArray<BooruResultRowView> rows = view.VisibleRows;
        int index = CurrentIndex(view.ResultRevision, rows);
        if (index < 0 || Row is not { } row)
        {
            _presentation.SetTreatment(BooruPreviewTreatment.Hide, resetReveal: true);
            _playback.Present(null, false);
            WithdrawPicture();
            Close();
            return;
        }
        Title = Texts.T("booru.ui.post.title", CurrentPostId);
        Button? focusedArrow = _toolbar.Items is { } items
            ? items.Previous.IsFocused ? items.Previous : items.Next.IsFocused ? items.Next : null
            : null;
        _toolbar.Present(row, index, rows.Length, _selected.Contains(CurrentPostId), directPost: view.IsPostResult);
        RenderTags(row.Post);
        _attribution.Present(row.Post);
        if (focusedArrow is { IsEnabled: false }) _viewer.Focus();

        BooruGallerySampleLimits limits = PreviewLimits();
        bool postChanged = _shownId != CurrentPostId;
        bool limitsChanged = _appliedLimits.DisplayLimits != limits.DisplayLimits;
        bool wasHidden = _presentation.Treatment == BooruPreviewTreatment.Hide;
        _appliedLimits = limits;
        _presentation.SetResultTreatment(_target.Revision, row.Post.Identity, PreviewTreatment(row.Post),
            resetReveal: postChanged || limitsChanged);
        bool hidden = _presentation.Treatment == BooruPreviewTreatment.Hide;
        if (hidden) WithdrawPicture();
        else if (postChanged || limitsChanged || wasHidden)
        {
            _sample.Reset(_search.Samples is not null && row.Post.SampleUrl is not null);
            ShowPreview(row);
        }
        else if (_sample.State != BooruGallerySampleState.Shown
            && (_shownPreview != row.Preview || !ReferenceEquals(_shownBytes, row.PreviewBytes)))
            ShowPreview(row);

        if (IsVisible && !hidden && (postChanged || wasHidden))
            _search.RequestVisiblePreview(view.ResultRevision, row.Post.Identity);
        RefreshPlayback();
        if (!hidden) StartSample(row);
        RenderCaption(row);
    }

    private void StartSample(BooruResultRowView row)
    {
        if (!IsVisible || _playingEntry is not null) return;
        _sample.Start(_search.Samples, row.Post, _sampleSettings, BooruGallerySampleLoader.DefaultDelay,
            (bytes, width, pixels) => BooruGalleryPanel.DecodeBitmap(bytes, width, pixels), image => ApplySample(row, image),
            () => { if (Row is { } current) RenderCaption(current); });
    }

    private BooruPreviewTreatment PreviewTreatment(BooruPostView post) => _search.PreviewTreatment(post);

    private void OnPreviewPrivacyChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnPreviewPrivacyChanged, DispatcherPriority.Send);
            return;
        }
        if (_ended) return;
        bool returnFocus = _presentation.IsFocused;
        _presentation.SetTreatment(_presentation.Treatment, resetReveal: true);
        Refresh();
        if (returnFocus && !_presentation.Focusable) _viewer.Focus(NavigationMethod.Tab);
    }

    private void WithdrawPicture(bool afterPlayback = false)
    {
        _sample.Reset(offered: false);
        _previewDecoded = false;
        _previewDisplayState = null;
        _shownBytes = null;
        _shownEntry = null;
        if (_playingEntry is not null || _shownId is null && !afterPlayback) return;
        _shownId = null;
        OpenActions.Start(() => _viewer.SetEmpty(Texts.T("booru.previewPrivacy.hidden"), false), "booru.viewer.empty");
    }

    private BooruGallerySampleLimits PreviewLimits() => _sampleSettings?.Invoke() ?? BooruGallerySampleLimits.FromSettings();

    private void ShowPreview(BooruResultRowView row)
    {
        if (_playingEntry is not null) return;
        _shownPreview = row.Preview;
        _previewDecoded = false;
        _previewDisplayState = null;
        _shownId = row.Post.PostId;
        _shownBytes = _presentation.Treatment == BooruPreviewTreatment.Hide ? null : row.PreviewBytes;
        if (row.Preview != BooruPreviewState.Ready || _shownBytes is not { Length: > 0 } bytes || bytes.Length > _appliedLimits.Bytes)
        {
            _shownEntry = null;
            if (row.Preview == BooruPreviewState.Ready)
                _previewDisplayState = _shownBytes is { Length: > 0 } ? BooruPreviewState.ByteLimit : BooruPreviewState.None;
            string message = BooruText.PreviewPlaceholder(_previewDisplayState ?? row.Preview);
            OpenActions.Start(() => _viewer.SetEmpty(message, false), "booru.viewer.empty");
            return;
        }
        GalleryEntry entry = _shownEntry = CreatePreviewEntry(row);
        OpenActions.Start(() => _viewer.ShowAsync(entry, CancellationToken.None), "booru.viewer.show");
    }

    private bool ApplySample(BooruResultRowView requested, IImage image)
    {
        if (_ended || _playingEntry is not null || !IsVisible || image is not Bitmap bitmap
            || Row is not { } row || !ReferenceEquals(requested.Post, row.Post)
            || PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide) return false;
        _presentation.SetTreatment(PreviewTreatment(row.Post));
        GalleryEntry entry = _shownEntry ?? CreateDisplayEntry(row, length: 0);
        if (!_viewer.TryPresentDisplayVariant(_shownEntry, entry, bitmap))
        {
            // Rebuild the expected preview on the next refresh if the viewer's entry was replaced.
            _shownPreview = null;
            return false;
        }
        _shownEntry = entry;
        _shownBytes = null;
        return true;
    }

    private void RenderCaption(BooruResultRowView row)
    {
        BooruGalleryPicture picture = _playingEntry is not null && _viewer.IsBooruPlaybackReady ? BooruGalleryPicture.Playback
            : _sample.State == BooruGallerySampleState.Shown ? BooruGalleryPicture.Sample
            : _previewDecoded ? BooruGalleryPicture.Preview : BooruGalleryPicture.None;
        BooruGallerySampleLimits limits = _sample.Limits;
        _caption.Text = BooruGalleryStatus.Line(row, picture, _sample.State,
            limits.Bytes / (1024 * 1024), limits.MaximumPixels, limits.TimeoutSeconds, _previewDisplayState);
    }

    /// <summary>Builds the synthetic display identity without losing the provider that owns the post.</summary>
    internal static GalleryEntry CreatePreviewEntry(BooruResultRowView row)
    {
        if (row.PreviewBytes is not { Length: > 0 } bytes)
            throw new ArgumentException("A ready Booru preview must contain bytes.", nameof(row));
        return CreateDisplayEntry(row, bytes.Length);
    }

    private static GalleryEntry CreateDisplayEntry(BooruResultRowView row, int length)
    {
        string id = row.Post.PostId;
        MediaAssetReference asset = new(id, id, "preview", id + ".png", id + ".png", length, "", "", id + ".png", true);
        MediaAssetSnapshot snapshot = new("booru-preview", MediaManifestStatus.Missing, null, null, new[] { asset });
        // BooruPostId.SourceId is part of the identity contract; hard-coding Danbooru makes a
        // non-Danbooru provider's synthetic entry report the wrong source to Gallery diagnostics.
        string board = row.Post.Identity.InstanceId == BooruPostKey.DefaultInstance ? "preview" : "preview:" + row.Post.Identity.InstanceId;
        return new(new(new ResourceId(row.Post.SourceId, board, id), "booru-preview", id), snapshot, asset, null, null, false, true);
    }
}
