using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using static MeowChan.Desktop.Controls.GalleryFilmstripPlan;

namespace MeowChan.Desktop.Booru;

/// <summary>A virtualized navigator for the current page. The stage still owns the current post.</summary>
internal sealed class BooruGalleryHitsDock : Grid, IDisposable
{
    internal const string TilesText = "booru.gallery.dock.tiles";
    internal const string ListText = "tagging.page.view.list";
    private const double HairlineBorder = 1;

    private readonly DisclosureButton _disclosure = new()
    {
        Name = "BooruGalleryHitsDisclosure", Classes = { "disclosure" },
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
        MinWidth = 0, MinHeight = 0,
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
    };
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly TextBlock _heading = new() { Classes = { "section-title", "tnum" } };
    private readonly ToggleButton _tiles = ViewButton("BooruGalleryHitsTiles", "grid");
    private readonly ToggleButton _list = ViewButton("BooruGalleryHitsList", "list");
    private readonly ScrollViewer _scroll = new()
    {
        Name = "BooruGalleryHitsScroll", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, IsTabStop = false,
        BringIntoViewOnFocusChange = false, IsVisible = false
    };
    private readonly HitsPanel _panel;
    private readonly Dictionary<int, HitCell> _realized = new();
    private readonly Stack<HitCell> _pool = new();
    private readonly List<int> _retired = new();
    private readonly ThumbnailDecodeGate _gate = new(2);
    private readonly BooruPreviewDecoder _decoder = new();
    private readonly FilmstripThumbnailWindow<Bitmap> _thumbnails;
    private ImmutableArray<BooruResultRowView> _rows = [];
    private BooruResultRevision? _revision;
    private BooruGalleryDockView _view;
    private int _current = -1;
    private string? _focusedPost;
    private (HitCell Cell, Key Key)? _heldReveal;
    private bool _expanded;
    private bool _disposed;
    private int _pendingReveal = -1, _decodeEdge;
    private TileRange _visibleItems = TileRange.Empty;
    private bool _revealQueued;
    private string? _language;
    private TopLevel? _scaleOwner;
    private int _arrowDebounceMs = Config.GridArrowDebounceMillisecondsDefault;
    private QueryDebounce? _arrowDebounce;
    private string? _pendingArrowPost;

    internal TimeProvider? ArrowDebounceClock { get; set; }
    internal Action<Action>? ArrowDebouncePost { get; set; }
    internal int ArrowDebounceMilliseconds => _arrowDebounceMs;

    internal Func<BooruPostView, BooruPreviewTreatment>? Treatment { get; set; }
    internal Func<BooruPostView, bool>? AllowsMedia { get; set; }
    internal BooruPreviewRevealScope? RevealScope { get; set; }
    internal Func<string, bool>? IsSelected { get; set; }
    internal Action<string>? ActivatePost { get; set; }
    internal Action<string>? ToggleSelection { get; set; }
    internal Func<Control, string, ContextMenu?>? PostMenu { get; set; }
    internal Action? FocusStage { get; set; }
    internal Action<bool>? OpenChanged { get; set; }
    internal Action<BooruGalleryDockView>? ViewChanged { get; set; }

    internal BooruGalleryDockView View => _view;
    internal MediaTileSize TileSize { get; private set; } = MediaTileSize.Medium;
    internal BooruTileFit TileFit { get; private set; } = BooruTileFit.Crop;
    internal BooruTileInfo TileInfo { get; private set; } = BooruTileInfo.Hover;

    internal void ConfigureTiles(MediaTileSize size, BooruTileFit fit, BooruTileInfo info)
    {
        if ((size, fit, info) == (TileSize, TileFit, TileInfo)) return;
        TileSize = size;
        TileFit = fit;
        TileInfo = info;
        foreach (HitCell cell in _realized.Values) cell.ConfigureTiles(fit, info);
        _panel.InvalidateMeasure();
    }

    internal void ConfigureArrowDebounce(int delayMilliseconds)
    {
        int clamped = Math.Clamp(delayMilliseconds, Config.GridArrowDebounceMillisecondsMinimum, Config.GridArrowDebounceMillisecondsMaximum);
        if (_arrowDebounceMs == clamped) return;
        _arrowDebounceMs = clamped;
        if (clamped == 0 && _pendingArrowPost is { } pending)
        {
            CancelArrowDebounce();
            if (IndexOf(pending) >= 0) ActivatePost?.Invoke(pending);
        }
    }

    private QueryDebounce EnsureArrowDebounce() => _arrowDebounce ??= new QueryDebounce(() =>
    {
        if (_disposed || !_expanded || _pendingArrowPost is not { } postId) return;
        _pendingArrowPost = null;
        if (IndexOf(postId) >= 0) ActivatePost?.Invoke(postId);
    }, ArrowDebounceClock, ArrowDebouncePost);

    private void CancelArrowDebounce()
    {
        _pendingArrowPost = null;
        _arrowDebounce?.Cancel();
    }

    internal int RealizedCount => _realized.Count;
    internal int BitmapCount => _thumbnails.HeldCount;
    internal bool IsBound(Control cell, string postId) => cell is HitCell hit && hit.PostId == postId;

    internal BooruGalleryHitsDock()
    {
        Name = "BooruGalleryHitsDock";
        ClipToBounds = true;
        RowDefinitions =
        [
            new RowDefinition(BooruGalleryHitsDockPlan.HeaderHeight, GridUnitType.Pixel),
            new RowDefinition(GridLength.Star)
        ];
        Styles.Add(new Style(selector => selector.OfType<HitCell>())
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, Brushes.Transparent),
                new Setter(Border.BorderBrushProperty, Brushes.Transparent),
                new Setter(Border.BorderThicknessProperty, new Thickness(0)),
                new Setter(Border.CornerRadiusProperty, new DynamicResourceExtension("Workspace.Shape.Radius.Micro"))
            }
        });
        Styles.Add(new Style(selector => selector.OfType<HitCell>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Workspace.Hover"))
            }
        });
        Styles.Add(new Style(selector => selector.Is<TopLevel>().Class("high-contrast").Descendant().OfType<HitCell>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Workspace.ControlBorder")),
                new Setter(Border.BorderThicknessProperty, new Thickness(HairlineBorder))
            }
        });
        _panel = new HitsPanel(this);
        _thumbnails = new FilmstripThumbnailWindow<Bitmap>(DecodeAsync, bitmap => bitmap.Dispose());
        _thumbnails.Loaded += ThumbnailLoaded;
        _scroll.Content = _panel;
        Grid.SetRow(_scroll, 1);

        _disclosure.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.IconTextGap,
            Children = { _chevron, _heading }
        };
        AutomationProperties.SetAccessibilityView(_chevron, AccessibilityView.Raw);
        Grid header = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Margin = new Thickness(BooruGalleryHitsDockPlan.Inset, 0), ColumnSpacing = WorkspaceMetrics.Space4,
            Background = Brushes.Transparent, Children = { _disclosure, _tiles, _list }
        };
        Grid.SetColumn(_tiles, 1);
        Grid.SetColumn(_list, 2);
        Children.Add(header);
        Children.Add(_scroll);

        _disclosure.Click += (_, _) => OpenChanged?.Invoke(_disclosure.IsChecked == true);
        _tiles.Click += (_, _) => ChooseView(BooruGalleryDockView.Tiles);
        _list.Click += (_, _) => ChooseView(BooruGalleryDockView.List);
        _panel.KeyDown += OnHitsKeyDown;
        _panel.KeyUp += (_, e) =>
        {
            if (_heldReveal is not { } held || held.Key != e.Key) return;
            EndKeyboardReveal();
            e.Handled = true;
        };
        _panel.GotFocus += (_, _) => UpdateHighlights();
        _panel.LostFocus += (_, _) =>
        {
            EndKeyboardReveal();
            UpdateHighlights();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || ShortcutService.IsCapturing) return;
            CancelArrowDebounce();
            e.Handled = true;
            FocusStage?.Invoke();
        };

        // Pointer menus are attached to a recycled cell only for the lifetime of that binding.
        // The list itself handles the keyboard context gesture.
        ContextMenuHost.InstallForMedia(_panel,
            () => FocusedCell() is { PostId: { } id } cell ? PostMenu?.Invoke(cell, id) : null,
            () => _panel.Focus(NavigationMethod.Tab), resolveOrigin: () => (Control?)FocusedCell() ?? _panel,
            acceptSource: source => ReferenceEquals(source, _panel));

        AttachedToVisualTree += (_, _) =>
        {
            _scaleOwner = TopLevel.GetTopLevel(this);
            if (_scaleOwner != null) _scaleOwner.ScalingChanged += OnScalingChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_scaleOwner != null) _scaleOwner.ScalingChanged -= OnScalingChanged;
            _scaleOwner = null;
            Clear();
        };
        ThumbnailViewport.TrackWindow(this, visible =>
        {
            if (_disposed) return;
            if (!visible) ClearCells();
            _panel.InvalidateMeasure();
        });
    }

    private bool SurfaceAvailable => !_disposed && IsEffectivelyVisible
        && _scaleOwner is not Window { WindowState: WindowState.Minimized };

    private static ToggleButton ViewButton(string name, string icon)
    {
        ToggleButton button = new()
        {
            Name = name, MinWidth = 0, MinHeight = 0,
            [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            Classes = { "icon-only", "toolbar-toggle" }, Padding = default,
            Content = CommandBindings.IconFromKey(icon, 16, deferMask: true)
        };
        IconButtons.Record(button, icon);
        return button;
    }

    private void ChooseView(BooruGalleryDockView view)
    {
        bool changed = view != _view;
        SetView(view);
        if (changed) ViewChanged?.Invoke(view);
    }

    private void SetView(BooruGalleryDockView view)
    {
        if (_view != view)
        {
            ClearCells();
            _pool.Clear();
            _view = view;
            _panel.InvalidateMeasure();
        }
        _tiles.IsChecked = view == BooruGalleryDockView.Tiles;
        _list.IsChecked = view == BooruGalleryDockView.List;
    }

    internal void Configure(bool expanded, bool canExpand, BooruGalleryDockView view)
    {
        SetView(view);
        _disclosure.IsChecked = expanded;
        _disclosure.IsEnabled = canExpand;
        _chevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        if (_expanded == expanded) return;
        _expanded = expanded;
        if (!expanded)
        {
            CancelArrowDebounce();
            if (_panel.IsFocused && !_disclosure.Focus(NavigationMethod.Tab)) FocusStage?.Invoke();
            _pendingReveal = -1;
            ClearCells();
        }
        _scroll.IsVisible = expanded;
        _panel.InvalidateMeasure();
    }

    internal void Present(BooruSearchView view, string? currentPost)
    {
        bool pageChanged = _revision != view.ResultRevision;
        var previous = _rows;
        _rows = view.Rows;
        _revision = view.ResultRevision;
        int previousCurrent = _current;
        _current = IndexOf(currentPost);
        if (pageChanged)
        {
            CancelArrowDebounce();
            ClearCells();
            _pendingReveal = -1;
            _focusedPost = currentPost;
        }
        else if (previousCurrent != _current || IndexOf(_focusedPost) < 0)
        {
            CancelArrowDebounce();
            _focusedPost = currentPost;
        }
        UpdateText();

        if (!_expanded) return;
        if (!pageChanged)
        {
            // Detach image sources before the window disposes their bitmaps. A tightening of
            // policy retires the whole window, including any decodes already in flight.
            bool revoked = false, changedPreview = false;
            foreach (var (index, cell) in _realized)
            {
                if (index >= _rows.Length) { changedPreview = true; continue; }
                bool samePost = cell.PostId == _rows[index].Post.PostId;
                BooruPreviewTreatment treatment = PreviewTreatment(_rows[index].Post);
                revoked |= samePost && treatment > cell.Treatment;
                if (!samePost || !ReferenceEquals(previous[index].PreviewBytes, _rows[index].PreviewBytes)
                    || treatment != cell.Treatment)
                    changedPreview = true;
            }
            if (revoked) DropBitmaps();
            else if (changedPreview)
            {
                bool Changed(int index) => index >= _rows.Length || index >= previous.Length
                    || previous[index].Post.Identity != _rows[index].Post.Identity
                    || !ReferenceEquals(previous[index].PreviewBytes, _rows[index].PreviewBytes)
                    || _realized.TryGetValue(index, out HitCell? cell) && PreviewTreatment(_rows[index].Post) != cell.Treatment;
                foreach (var (index, cell) in _realized)
                    if (Changed(index)) cell.ClearImage();
                _thumbnails.DropRestricted(Changed);
            }
            foreach (var (index, cell) in _realized)
            {
                if (index >= _rows.Length || cell.PostId != _rows[index].Post.PostId) continue;
                Bind(cell, index, view.ResultRevision);
            }
            UpdateHighlights();
            if (changedPreview) _panel.InvalidateMeasure();
        }
        if (previous.Length != _rows.Length || pageChanged) _panel.InvalidateMeasure();
    }

    internal void FollowCurrent()
    {
        if (IsVisible) Reveal(_current);
    }

    private void UpdateText()
    {
        _heading.Text = Texts.T("booru.gallery.dock.heading", _rows.Length);
        AutomationProperties.SetName(_disclosure, _heading.Text);
        if (_language == Texts.Language) return;
        _language = Texts.Language;
        string tip = Texts.T("booru.gallery.dock.tooltip");
        ToolTip.SetTip(_disclosure, tip);
        AutomationProperties.SetName(_panel, tip);
        Describe(_tiles, TilesText);
        Describe(_list, ListText);

        static void Describe(ToggleButton button, string key)
        {
            string label = Texts.T(key);
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
        }
    }

    internal void Clear()
    {
        if (_disposed) return;
        CancelArrowDebounce();
        _rows = [];
        _revision = null;
        _current = _pendingReveal = -1;
        _focusedPost = null;
        ClearCells();
        _panel.InvalidateMeasure();
    }

    internal void ResetPreviewReveal()
    {
        foreach (HitCell cell in _realized.Values)
            cell.Preview.SetTreatment(cell.Preview.Treatment, resetReveal: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Clear();
        _disposed = true;
        _arrowDebounce?.Dispose();
        _thumbnails.Loaded -= ThumbnailLoaded;
        _thumbnails.Dispose();
        _pool.Clear();
    }

    private void ClearCells()
    {
        DropBitmaps();
        foreach (HitCell cell in _realized.Values) Recycle(cell);
        _realized.Clear();
    }

    private void DropBitmaps()
    {
        foreach (HitCell cell in _realized.Values) cell.ClearImage();
        _thumbnails.Reset();
    }

    private void OnScalingChanged(object? sender, EventArgs e) => _panel.InvalidateMeasure();

    private int IndexOf(string? postId)
    {
        if (postId != null)
            for (int i = 0; i < _rows.Length; i++)
                if (_rows[i].Post.PostId == postId) return i;
        return -1;
    }

    private HitCell? FocusedCell() => _realized.GetValueOrDefault(Math.Max(0, IndexOf(_focusedPost)));

    private void EndKeyboardReveal()
    {
        _heldReveal?.Cell.Preview.EndKeyboardReveal();
        _heldReveal = null;
    }

    private void OnHitsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || _rows.IsEmpty || !ReferenceEquals(e.Source, _panel)) return;
        if (_heldReveal?.Key == e.Key)
        {
            e.Handled = true;
            return;
        }
        if (_heldReveal is null && FocusedCell() is { } cell && cell.Preview.TryRevealKeyDown(e))
        {
            _heldReveal = (cell, e.Key);
            return;
        }
        int index = Math.Max(0, IndexOf(_focusedPost));
        if (ShortcutService.Current.Matches(e, CommandCatalog.BooruSelectResult, "booru"))
        {
            ToggleSelection?.Invoke(_rows[index].Post.PostId);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (ItemActivation.IsPrimaryKey(e))
        {
            CancelArrowDebounce();
            ActivatePost?.Invoke(_rows[index].Post.PostId);
            e.Handled = true;
            return;
        }

        int? delta = e.Key switch
        {
            Key.Left => -1, Key.Right => 1,
            Key.Up => -_panel.Plan.Columns, Key.Down => _panel.Plan.Columns,
            _ => null
        };
        if (delta is not { } step) return;
        int next = Math.Clamp(index + step, 0, _rows.Length - 1);
        string nextPostId = _rows[next].Post.PostId;
        bool focusChanged = _focusedPost != nextPostId;
        _focusedPost = nextPostId;
        UpdateHighlights();
        Reveal(next);
        if (focusChanged && (_current < 0 || _rows[_current].Post.PostId != nextPostId))
        {
            if (_arrowDebounceMs <= 0)
            {
                CancelArrowDebounce();
                ActivatePost?.Invoke(nextPostId);
            }
            else
            {
                _pendingArrowPost = nextPostId;
                EnsureArrowDebounce().Request(TimeSpan.FromMilliseconds(_arrowDebounceMs));
            }
        }
        else if (_current >= 0 && _rows[_current].Post.PostId == nextPostId)
        {
            CancelArrowDebounce();
        }
        e.Handled = true;
    }

    private void Activate(HitCell cell)
    {
        if (cell.PostId is not { } id) return;
        CancelArrowDebounce();
        _focusedPost = id;
        _panel.Focus(NavigationMethod.Pointer);
        UpdateHighlights();
        ActivatePost?.Invoke(id);
    }

    private void UpdateHighlights()
    {
        if (_heldReveal is { } held && held.Cell != FocusedCell()) held.Cell.Preview.EndKeyboardReveal();
        foreach (var (index, cell) in _realized)
            cell.Highlight(index == _current, _panel.IsFocused && cell.PostId == _focusedPost);
    }

    private void Reveal(int index)
    {
        if (!_expanded || index < 0) return;
        _pendingReveal = index;
        QueueReveal();
    }

    private void QueueReveal()
    {
        if (_revealQueued || _pendingReveal < 0) return;
        _revealQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _revealQueued = false;
            if (!_expanded || _pendingReveal < 0 || _pendingReveal >= _rows.Length || _panel.Viewport.Height <= 0) return;
            int index = _pendingReveal;
            _pendingReveal = -1;
            _scroll.Offset = new Vector(0, _panel.Plan.RevealOffset(index, _panel.VisibleOffset, _panel.Viewport.Height, _rows.Length));
        }, DispatcherPriority.Loaded);
    }

    private BooruPreviewTreatment PreviewTreatment(BooruPostView post) =>
        AllowsMedia?.Invoke(post) == false ? BooruPreviewTreatment.Hide : Treatment?.Invoke(post) ?? BooruPreviewTreatment.Show;

    private void Realize(BooruGalleryHitsDockPlan plan, double offset, double viewport)
    {
        if (!_expanded || !SurfaceAvailable || _scaleOwner == null || _revision is not { } revision) return;
        double scale = _scaleOwner?.RenderScaling ?? 1;
        double picture = _view == BooruGalleryDockView.List ? BooruGalleryHitsDockPlan.ListPicture : plan.CellWidth;
        int edge = Math.Clamp((int)Math.Ceiling(picture * scale), 1, BooruGalleryHitsDockPlan.MaximumDecodeEdge);
        if (edge != _decodeEdge)
        {
            DropBitmaps();
            _decodeEdge = edge;
        }
        TileRange rows = plan.VisibleRows(offset, viewport, _rows.Length);
        TileRange visible = plan.Items(rows, _rows.Length);
        TileRange realized = plan.Items(rows, _rows.Length, BooruGalleryHitsDockPlan.OverscanRows);
        long budget = Config.MediaDecoderOptions.Current.ActivePreviewMiB * 1048576L;
        TileRange decode = BooruGalleryHitsDockPlan.DecodeWindow(realized, visible, edge, budget);

        _retired.Clear();
        foreach (var (index, cell) in _realized)
        {
            if (!decode.Contains(index)) cell.ClearImage();
            if (!realized.Contains(index) || cell.PostId != _rows[index].Post.PostId) _retired.Add(index);
        }
        foreach (int index in _retired)
        {
            Recycle(_realized[index]);
            _realized.Remove(index);
        }
        for (int index = realized.First; index <= realized.Last; index++)
        {
            if (!_realized.TryGetValue(index, out HitCell? cell))
            {
                cell = _pool.TryPop(out HitCell? reused) ? reused : new HitCell(this, _view);
                Bind(cell, index, revision);
                _realized.Add(index, cell);
                _panel.Children.Add(cell);
            }
            cell.ConfigureTiles(TileFit, TileInfo);
            cell.Measure(new Size(plan.CellWidth, plan.CellHeight));
        }
        _visibleItems = visible;
        _thumbnails.SetWindow(decode, (visible.First + visible.Last) / 2, visible);
        QueueReveal();
    }

    private void Bind(HitCell cell, int index, BooruResultRevision revision)
    {
        BooruPostView post = _rows[index].Post;
        BooruPreviewTreatment treatment = PreviewTreatment(post);
        cell.Bind(revision, post, treatment, IsSelected?.Invoke(post.PostId) == true);
        AutomationProperties.SetPositionInSet(cell, index + 1);
        AutomationProperties.SetSizeOfSet(cell, _rows.Length);
        cell.Highlight(index == _current, _panel.IsFocused && post.PostId == _focusedPost);
        cell.SetImage(treatment == BooruPreviewTreatment.Hide ? null : _thumbnails.TryGet(index));
    }

    private void Recycle(HitCell cell)
    {
        cell.ClearImage();
        _panel.Children.Remove(cell);
        _pool.Push(cell);
    }

    private async Task<Bitmap?> DecodeAsync(int index, CancellationToken token)
    {
        BooruResultRowView row = _rows[index];
        if (row.PreviewBytes is not { Length: > 0 } bytes || PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide) return null;
        int edge = _decodeEdge;
        ThumbnailDecodePriority priority = _visibleItems.Contains(index) ? ThumbnailDecodePriority.Image : ThumbnailDecodePriority.Prefetch;
        var result = await _gate.RunAsync(priority,
            () => _decoder.DecodeAsync(bytes, new GalleryDecodeRequest.Fit(edge, edge), token), token);
        return result.Bitmap;
    }

    private void ThumbnailLoaded(int index)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ThumbnailLoaded(index), DispatcherPriority.Background);
            return;
        }
        if (_expanded && SurfaceAvailable && _realized.TryGetValue(index, out HitCell? cell) && index < _rows.Length
            && cell.PostId == _rows[index].Post.PostId && PreviewTreatment(_rows[index].Post) == cell.Treatment
            && cell.Treatment != BooruPreviewTreatment.Hide)
            cell.SetImage(_thumbnails.TryGet(index));
    }

    private sealed class HitsPanel : Panel, ILogicalScrollable
    {
        private readonly BooruGalleryHitsDock _owner;
        private Vector _offset;

        internal HitsPanel(BooruGalleryHitsDock owner)
        {
            _owner = owner;
            Name = "BooruGalleryHits";
            Background = Brushes.Transparent;
            ClipToBounds = true;
            Focusable = IsTabStop = true;
            AutomationProperties.SetControlTypeOverride(this, AutomationControlType.List);
        }

        internal BooruGalleryHitsDockPlan Plan { get; private set; }
        public bool CanHorizontallyScroll { get; set; }
        public bool CanVerticallyScroll { get; set; }
        public bool IsLogicalScrollEnabled => true;
        public Size ScrollSize => new(0, Plan.RowStride > 0 ? Plan.RowStride : DetailsDockRules.KeyStep);
        public Size PageScrollSize => Viewport;
        public Size Extent { get; private set; }
        public Size Viewport { get; private set; }
        // Keep the continuous offset for touch and scrollbar dragging. Realize and
        // draw the same whole rows so a fractional offset cannot leave a sliver on top.
        internal double VisibleOffset => Plan.RowStride > 0 && Plan.CellHeight <= Viewport.Height
            ? Math.Min(Math.Round(_offset.Y / Plan.RowStride) * Plan.RowStride, Plan.MaximumWholeRowOffset(_owner._rows.Length, Viewport.Height))
            : _offset.Y;
        public Vector Offset
        {
            get => _offset;
            set
            {
                Vector next = new(0, Math.Clamp(value.Y, 0, Math.Max(0, Extent.Height - Viewport.Height)));
                if (_offset == next) return;
                _offset = next;
                InvalidateMeasure();
                RaiseScrollInvalidated(EventArgs.Empty);
            }
        }

        public event EventHandler? ScrollInvalidated;
        public void RaiseScrollInvalidated(EventArgs e) => ScrollInvalidated?.Invoke(this, e);
        public bool BringIntoView(Control target, Rect targetRect) => false;
        public Control? GetControlInDirection(NavigationDirection direction, Control? from) => null;

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Bounds.Width;
            double height = double.IsFinite(availableSize.Height) ? availableSize.Height : Bounds.Height;
            Plan = BooruGalleryHitsDockPlan.ForWidth(width, _owner._view, _owner.TileSize);
            Size viewport = new(width, height);
            Size extent = new(width, Plan.ScrollExtent(_owner._rows.Length, height));
            Vector offset = new(0, Math.Clamp(_offset.Y, 0, Math.Max(0, extent.Height - viewport.Height)));
            bool changed = Viewport != viewport || Extent != extent || _offset != offset;
            Viewport = viewport;
            Extent = extent;
            _offset = offset;
            _owner.Realize(Plan, VisibleOffset, viewport.Height);
            if (changed) RaiseScrollInvalidated(EventArgs.Empty);
            return viewport;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double offset = VisibleOffset;
            foreach (var (index, cell) in _owner._realized)
                cell.Arrange(new Rect(Plan.Left(index), Plan.Top(index) - offset, Plan.CellWidth, Plan.CellHeight));
            return finalSize;
        }
    }

    private sealed class HitCell : Border
    {
        private const double RatingDotSize = 7;

        private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
        private readonly BooruPreviewPresentation _preview;
        private readonly Border _current, _focus, _selected;
        private readonly TextBlock? _id, _rating, _facts;
        private readonly Border? _tileInfo;
        private BooruTileInfo _tileInfoMode;
        private readonly Border? _ratingDot;
        private string? _pressedPost;

        internal HitCell(BooruGalleryHitsDock owner, BooruGalleryDockView view)
        {
            ClipToBounds = true;
            Classes.Add("booru-hit-cell");
            AutomationProperties.SetControlTypeOverride(this, AutomationControlType.ListItem);
            Border picture = new()
            {
                ClipToBounds = true,
                [!BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder")
            };
            _preview = new(_image, () => _post is { } post && owner.PreviewTreatment(post) != BooruPreviewTreatment.Hide,
                shortcutContext: CommandCatalog.BooruInlineGallery, hint: BooruPreviewHint.Badge, pointerHost: picture)
            {
                IsHitTestVisible = false, RevealScope = owner.RevealScope
            };
            picture.Child = new Panel
            {
                Children =
                {
                    new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.EmptyStateIcon"),
                        Child = CommandBindings.IconFromKey("image", 18, deferMask: true)
                    },
                    _preview
                }
            };
            _current = new() { IsHitTestVisible = false, Opacity = 0 };
            _focus = new()
            {
                IsHitTestVisible = false, Opacity = 0, BorderThickness = new Thickness(2),
                Margin = new Thickness(WorkspaceMetrics.Space2),
                [!BorderBrushProperty] = new DynamicResourceExtension("Workspace.FocusRing")
            };
            _selected = WorkspaceChips.CreateCornerMark("BooruGalleryHitSelected", HorizontalAlignment.Right, VerticalAlignment.Top);
            _selected.IsHitTestVisible = false;
            WorkspaceChips.SetCornerMark(_selected, BooruTileMetrics.LocalMark, Texts.T("media.tile.selected"));

            if (view == BooruGalleryDockView.Tiles)
            {
                _selected.Margin = new Thickness(4);
                _current.BorderThickness = new Thickness(2);
                _current[!BorderBrushProperty] = new DynamicResourceExtension("Workspace.SelectionBorder");
                _tileInfo = new Border
                {
                    IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(4, 2),
                    [!BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel"),
                    Child = new TextBlock { Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap }
                };
                Child = new Panel { Children = { picture, _tileInfo, _selected, _current, _focus } };
            }
            else
            {
                _current[!BackgroundProperty] = new DynamicResourceExtension("Workspace.SelectionSurface");
                Border stripe = new() { Width = 3, HorizontalAlignment = HorizontalAlignment.Left };
                stripe[!BackgroundProperty] = new DynamicResourceExtension("Workspace.SelectionBorder");
                _current.Child = stripe;
                picture.Width = picture.Height = BooruGalleryHitsDockPlan.ListPicture;
                picture.VerticalAlignment = VerticalAlignment.Center;
                _id = new TextBlock { Classes = { "tnum" }, VerticalAlignment = VerticalAlignment.Center };
                _rating = new TextBlock
                {
                    Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
                };
                _facts = new TextBlock { Classes = { "workspace-meta", "tnum" } };
                _ratingDot = new Border
                {
                    Width = RatingDotSize, Height = RatingDotSize,
                    CornerRadius = new CornerRadius(RatingDotSize / 2), VerticalAlignment = VerticalAlignment.Center
                };
                Grid title = new()
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), ColumnSpacing = 4,
                    Children = { _id, _selected, _ratingDot, _rating }
                };
                Grid.SetColumn(_selected, 1);
                Grid.SetColumn(_ratingDot, 2);
                Grid.SetColumn(_rating, 3);
                StackPanel metadata = new()
                {
                    VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { title, _facts }
                };
                Grid content = new()
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8, Margin = new Thickness(4, 0),
                    Children = { picture, metadata }
                };
                Grid.SetColumn(metadata, 1);
                Child = new Panel { Children = { _current, content, _focus } };
            }

            PointerPressed += (_, e) =>
            {
                _pressedPost = e.ClickCount == 1 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? PostId : null;
            };
            PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left && _pressedPost is { } id && id == PostId
                    && new Rect(Bounds.Size).Contains(e.GetPosition(this)))
                    owner.Activate(this);
                _pressedPost = null;
            };
            PointerEntered += (_, _) => UpdateTileInfo();
            PointerExited += (_, _) =>
            {
                _pressedPost = null;
                UpdateTileInfo();
            };
            PointerCaptureLost += (_, _) => _pressedPost = null;
            DetachedFromVisualTree += (_, _) => _pressedPost = null;
            ContextMenuHost.InstallForMedia(this, () => PostId is { } id ? owner.PostMenu?.Invoke(this, id) : null,
                () => owner._panel.Focus(NavigationMethod.Tab));
        }

        internal string? PostId { get; private set; }
        private BooruPostView? _post;
        private string? _language, _title;
        private bool _isCurrent, _isFocused;
        internal BooruPreviewTreatment Treatment => _preview.Treatment;
        internal BooruPreviewPresentation Preview => _preview;

        internal void Bind(BooruResultRevision revision, BooruPostView post, BooruPreviewTreatment treatment, bool selected)
        {
            bool postChanged = !ReferenceEquals(post, _post);
            _post = post;
            _preview.SetResultTreatment(revision, post.Identity, treatment, resetReveal: postChanged);
            _selected.Opacity = selected ? 1 : 0;
            AutomationProperties.SetHelpText(this, selected ? Texts.T("media.tile.selected") : _preview.HintText);
            if (!postChanged && _language == Texts.Language) return;
            _language = Texts.Language;
            PostId = post.PostId;
            AutomationProperties.SetAutomationId(this, "BooruGalleryHit:" + PostId);
            if (_id != null)
            {
                _id.Text = "#" + PostId;
                _rating!.Text = BooruText.Rating(post.Rating);
                _ratingDot![!BackgroundProperty] = new DynamicResourceExtension(BooruText.RatingBrush(post.Rating));
                int? width = post.Original?.Width;
                int? height = post.Original?.Height;
                string? dims = width is > 0 && height is > 0 ? MediaFactGrid.FormatDimensions(width.Value, height.Value) : null;
                long? bytes = post.Original?.ExpectedSize;
                string? size = bytes is > 0 ? SizeText.Format(bytes.Value, Texts.Culture) : null;
                _facts!.Text = dims == null ? size : size == null ? dims : dims + " · " + size;
            }
            if (_tileInfo?.Child is TextBlock tileText)
                tileText.Text = "#" + PostId + " · " + BooruText.Rating(post.Rating);
            _title = Texts.T("booru.ui.post.title", PostId);
            ToolTip.SetTip(this, _title);
            ApplyName();
        }

        internal void Highlight(bool current, bool focused)
        {
            if (_isCurrent != current)
            {
                _isCurrent = current;
                _current.Opacity = current ? 1 : 0;
                ApplyName();
            }
            if (_isFocused != focused)
            {
                _isFocused = focused;
                _focus.Opacity = focused ? 1 : 0;
                UpdateTileInfo();
            }
        }

        internal void ConfigureTiles(BooruTileFit fit, BooruTileInfo info)
        {
            if (_tileInfo == null) return;
            _image.Stretch = fit == BooruTileFit.Crop ? Stretch.UniformToFill : Stretch.Uniform;
            _tileInfoMode = info;
            UpdateTileInfo();
        }

        private void UpdateTileInfo()
        {
            if (_tileInfo != null)
                _tileInfo.IsVisible = Treatment == BooruPreviewTreatment.Show && (_tileInfoMode == BooruTileInfo.Always
                    || _tileInfoMode == BooruTileInfo.Hover && (IsPointerOver || _isFocused));
        }

        private void ApplyName() => AutomationProperties.SetName(this,
            _isCurrent ? Texts.T("booru.gallery.dock.current", _title) : _title);

        internal void SetImage(Bitmap? bitmap) => _image.Source = bitmap;
        internal void ClearImage() => _image.Source = null;
    }
}
