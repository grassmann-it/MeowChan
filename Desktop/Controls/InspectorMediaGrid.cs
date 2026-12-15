using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Booru;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>One dialog result, with a verified local preview source when one is known.</summary>
internal sealed record InspectorDialogMediaItem(object Value, string FileName, string? Caption = null,
    string? Status = null, Func<GalleryEntry?>? CreatePreview = null)
{
    internal GalleryEntry? Preview { get; set; }
    internal Func<CancellationToken, Task<string?>>? ReadThreadCaption { get; init; }
    internal GalleryEntry? PreviewSource => Preview ??= CreatePreview?.Invoke();
    internal string Label => LabelWithCaption();
    internal string LabelWithCaption(string? caption = null) =>
        string.Join(" · ", new[] { FileName, caption ?? Caption, Status }.OfType<string>());
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The menu host closes on visual detach and lives with this grid's input handlers.")]
internal sealed partial class InspectorMediaGrid : MountedListBox
{
    private readonly AvaloniaList<object> _entries = new();
    private readonly HashSet<Tile> _realized = new();
    private readonly MediaTilePanel _panel = new() { AppendWithoutReset = true, NavigateAcrossRowEdges = true };
    private readonly TileHoverPreview _largePreview = new();
    private readonly ContextMenuTarget _menuTarget;
    private readonly ContextMenuHost _tileMenu;
    private int _tileMenuRefreshGeneration;
    private Func<bool>? _allowsLargePreview;
    private Func<bool>? _allowsHover;
    private ThumbnailDecodeGate? _gate;
    private bool _paused = true;
    private object? _pendingFocus;
    private int _cursorIndex;
    private IPointer? _pressedPointer;
    private GalleryEntry? _pressedTileEntry;
    private GalleryEntry? _deselectOnTapEntry;
    private readonly MiddleClickTracker _middleClick = new();
    private GalleryEntryKey? _previewEntryKey;
    private bool _preservePreviewSelection;
    private bool _singleRow;
    private double _stripCellSize;
    private double _stripMaximumCellSize = Config.InspectorTileSizeDefault + WorkspaceMetrics.Space4;
    private TopLevel? _scaleOwner;
    private bool _opening;
    private bool _dialogItems;
    private bool _dialogList;
    private int _arrowDebounceMs = Config.GridArrowDebounceMillisecondsDefault;
    private QueryDebounce? _arrowDebounce;
    private int _pendingArrowPreviewIndex = -1;
    private bool _suppressArrowPreviewSync;
    internal TimeProvider? ArrowDebounceClock { get; set; }
    internal Action<Action>? ArrowDebouncePost { get; set; }
    internal int ArrowDebounceMilliseconds => _arrowDebounceMs;
    internal Action? DialogActivate { get; set; }
    internal Action? DialogToggleStage { get; set; }

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal Func<GalleryEntry, ListBoxItem, Task>? OpenRequested { get; set; }
    internal event Action<InspectorPreviewAction, GalleryEntry, Control>? ActionRequested;
    internal event Action? PreviewSelectionChanged;
    internal InspectorMediaMenuFactory? MediaMenuFactory { get; set; }
    internal Func<KeyEventArgs, GalleryEntry, Control, Func<bool>, bool>? RouteMediaShortcut { get; set; }
    internal Func<GalleryEntry, bool>? InspectPostRequested { get; set; }
    internal Action<Panel, GalleryEntry>? VideoHovered { get; set; }
    internal Action<Panel>? VideoHoverEnded { get; set; }

    public InspectorMediaGrid()
    {
        AutoScrollToSelectedItem = false;
        ItemsSource = _entries;
        ItemsPanel = new FuncTemplate<Panel?>(() => _panel);
        ItemTemplate = new FuncDataTemplate<object>((_, _) => new Tile(this), supportsRecycling: true);
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (_singleRow && !e.Handled && e.KeyModifiers == KeyModifiers.None
                && this.FindDescendantOfType<ScrollViewer>() is { } viewer
                && StripWheel.TryScroll(viewer, e.Delta, _stripCellSize)) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => _panel.SetFitViewportHeight(e.NewSize.Height);
        ContainerPrepared += (_, e) =>
        {
            SetTileName(e.Container, e.Index);
            SizeStripCell(e.Container);
            if (_pendingFocus is { } key && (uint)e.Index < (uint)_entries.Count && Equals(EntryKey(_entries[e.Index]), key))
                Dispatcher.UIThread.Post(() => FinishTileFocus(e.Index, key), DispatcherPriority.Loaded);
        };
        _menuTarget = new ContextMenuTarget(this, preferRequestSource: true);
        _tileMenu = ContextMenuHost.ForMedia(this, BuildTileMenu, resolveOrigin: () => (Control?)_menuTarget.Find<ListBoxItem>() ?? this,
            acceptSource: source => !ItemActivation.IsOwnedByInteractivePart(source, this),
            allowItemControls: true, openOnPress: source => !UseKeyedItems && ItemActivation.ContainerAt(source, this) is ListBoxItem);
        ContainerClearing += (_, e) =>
        {
            e.Container.ClearValue(AutomationProperties.NameProperty);
            e.Container.ClearValue(AutomationProperties.HelpTextProperty);
            e.Container.ClearValue(ToolTip.TipProperty);
            if (_tileMenu.OpenMenu is { } menu && ReferenceEquals(e.Container.ContextMenu, menu)) _tileMenu.Close();
        };
        AddHandler(KeyDownEvent, OnTileKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnTilePointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnTilePointerReleased, RoutingStrategies.Tunnel);
        AddHandler(TappedEvent, OnTileTapped, RoutingStrategies.Bubble);
        AddHandler(DoubleTappedEvent, OnTileDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        SelectionChanged += (_, _) =>
        {
            if (SelectedIndex >= 0) _cursorIndex = SelectedIndex;
            _largePreview.Clear();
            if (!_preservePreviewSelection && !_suppressArrowPreviewSync)
            {
                CancelArrowDebounce();
                UpdatePreviewSelection();
            }
        };
        LostFocus += (_, _) =>
        {
            if (_largePreview.IsKeyboardPreview) _largePreview.Clear();
        };
        GotFocus += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, this)) return;
            if (UseKeyedItems || SelectedIndex >= 0) FocusItem(Math.Max(0, SelectedIndex));
            else FocusCursorContainer();
        };
    }

    internal void ConfigureDialogItems(ThumbnailDecodeGate gate, bool list = false)
    {
        _dialogItems = true;
        _dialogList = list;
        Classes.Set("inspector-media-rows", list);
        Classes.Add("inspector-media-grid");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        UseDecodeGate(gate);
        SetTileSize(112);
        if (!list) _panel.SetTileEdgeRange(96, 144);
        if (list)
        {
            // Keep the shared virtualizer and keyboard navigation for full-width filename rows.
            _panel.ColumnWidth = double.MaxValue;
            _panel.ItemHeight = 72;
        }
    }

    internal void SetDialogItems(IReadOnlyList<InspectorDialogMediaItem> items, int selection = -1)
    {
        bool hadFocus = IsKeyboardFocusWithin;
        ClearEntries();
        _entries.AddRange(items);
        if (selection < 0) return;
        SelectAndReveal(selection);
        if (hadFocus) FocusCursorContainer(NavigationMethod.Tab);
    }

    internal void RefreshDialogPreviews(bool preservePreview = true)
    {
        foreach (Tile tile in _realized) tile.Refresh(preservePreview);
    }

    internal void EnableLargePreview(Func<bool> allowsPreview, Func<bool> allowsHover)
    {
        _allowsLargePreview = allowsPreview;
        _allowsHover = allowsHover;
        _largePreview.Configure(true);
    }

    /// <summary>The shell applies the profile's hover limits here (f-H3), including after a settings save.</summary>
    internal void ConfigureLargePreview(int delayMilliseconds, int maximumEdgePixels)
        => _largePreview.Configure(true, delayMilliseconds, maximumEdgePixels);

    internal void ConfigureArrowDebounce(int delayMilliseconds)
    {
        int clamped = Math.Clamp(delayMilliseconds, Config.GridArrowDebounceMillisecondsMinimum, Config.GridArrowDebounceMillisecondsMaximum);
        if (_arrowDebounceMs == clamped) return;
        _arrowDebounceMs = clamped;
        if (clamped == 0 && _pendingArrowPreviewIndex >= 0)
        {
            CancelArrowDebounce();
            UpdatePreviewSelection();
        }
    }

    private QueryDebounce EnsureArrowDebounce() => _arrowDebounce ??= new QueryDebounce(() =>
    {
        if (_pendingArrowPreviewIndex < 0) return;
        _pendingArrowPreviewIndex = -1;
        UpdatePreviewSelection();
    }, ArrowDebounceClock, ArrowDebouncePost);

    private void CancelArrowDebounce()
    {
        _pendingArrowPreviewIndex = -1;
        _arrowDebounce?.Cancel();
    }

    internal void DismissLargePreview() => _largePreview.Clear();

    internal Func<GalleryEntry, bool>? PreviewAllowed { get; set; }
    internal Func<GalleryEntry, bool>? IsFavorite { get; set; }
    internal Func<GalleryEntry, MediaBadgeState>? ReadTileBadges { get; set; }

    internal bool AllowsLargePreview => _allowsLargePreview?.Invoke() == true;

    internal bool TryDismissKeyboardPreview(object? source)
    {
        if (!_largePreview.IsKeyboardPreview || source is not ListBoxItem { IsFocused: true } item
            || IndexFromContainer(item) < 0) return false;
        if (SelectedIndex >= 0 && !ReferenceEquals(item, ContainerFromIndex(SelectedIndex))) return false;
        _largePreview.Clear();
        return true;
    }

    internal void UseDecodeGate(ThumbnailDecodeGate gate) => _gate = gate;

    internal double MinimumRowSpace(double width, double height, int minimum, int maximum)
    {
        double inner = Math.Max(1, width - 2 * WorkspaceMetrics.Space8);
        var (_, cell) = MediaTilePanel.FitMediaGridColumns(inner, _panel.ColumnWidth, WorkspaceMetrics.Space8, minimum, maximum);
        return Math.Min(Math.Max(0, height - DetailsDockRules.Grip - Config.InspectorStageMinimumPaneHeight),
            Math.Ceiling(MediaTileMetrics.ImageHeight(cell - WorkspaceMetrics.Space8)) + 2 * WorkspaceMetrics.Space8);
    }

    internal void FitSquareCellsToViewport() => _panel.FitSquareCells = true;

    internal void FitCellsToViewport(int minimum = Config.InspectorTileMinimumEdgeDefault, int maximum = Config.InspectorTileMaximumEdgeDefault)
    {
        Classes.Add("inspector-media-tiles");
        _panel.SetTileEdgeRange(minimum, maximum);
        _panel.SetMediaGridGeometry(WorkspaceMetrics.Space8, 0);
        _panel.ColumnWidth = (minimum + maximum) / 2.0;
        _panel.SetFitViewportHeight(Bounds.Height);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShortcutService.Changed += RefreshPreviewHints;
        _scaleOwner = TopLevel.GetTopLevel(this);
        if (_scaleOwner != null) _scaleOwner.ScalingChanged += OnScalingChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _tileMenuRefreshGeneration++;
        CancelArrowDebounce();
        _arrowDebounce?.Dispose();
        _arrowDebounce = null;
        if (_scaleOwner != null) _scaleOwner.ScalingChanged -= OnScalingChanged;
        ShortcutService.Changed -= RefreshPreviewHints;
        _scaleOwner = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        if (!UseKeyedItems)
            foreach (Tile tile in _realized) tile.RefreshPreviewSize();
    }

    internal void SetFilmstrip(bool singleRow, double contentHeight)
    {
        double cellSize = Math.Clamp(contentHeight - 8, 32, _stripMaximumCellSize);
        if (_singleRow == singleRow && (!singleRow || _stripCellSize == cellSize)) return;
        bool switchPanel = _singleRow != singleRow;
        bool hadFocus = IsKeyboardFocusWithin;
        int previous = SelectedIndex;
        _stripCellSize = cellSize;
        _singleRow = singleRow;
        if (switchPanel)
        {
            ItemsPanel = singleRow
                ? new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal })
                : new FuncTemplate<Panel?>(() => _panel);
            ScrollViewer.SetHorizontalScrollBarVisibility(this, singleRow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(this, singleRow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Visible);
            ScrollViewer.SetAllowAutoHide(this, singleRow);
        }
        foreach (Control container in GetRealizedContainers()) SizeStripCell(container);
        if (switchPanel && previous >= 0)
            Dispatcher.UIThread.Post(() =>
            {
                if (_singleRow != singleRow || SelectedIndex != previous || !IsEffectivelyVisible) return;
                ScrollIntoView(previous);
                if (hadFocus && (IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null))
                    FocusItem(previous);
            }, DispatcherPriority.Loaded);
    }

    private void SizeStripCell(Control container)
    {
        container.Width = _singleRow ? _stripCellSize : double.NaN;
        container.Height = _singleRow ? _stripCellSize : double.NaN;
    }

    internal void SetTileSize(int size)
    {
        _stripMaximumCellSize = size + WorkspaceMetrics.Space4;
        _panel.ColumnWidth = size + 4;
        if (!_panel.FitSquareCells) _panel.ItemHeight = size + 4;
    }

    internal bool SelectAndReveal(int index)
    {
        if ((uint)index >= (uint)_entries.Count) return false;
        bool changed = SelectedIndex != index;
        SelectPreviewIndex(index);
        if (_singleRow) ScrollIntoView(index);
        else _panel.RequestCellInView(index);
        return changed;
    }

    internal (int Index, double Offset)? CaptureScrollAnchor() => _panel.CaptureAnchor();

    internal void RestoreScrollAnchor((int Index, double Offset) anchor) =>
        _panel.RestoreAnchor(anchor.Index, anchor.Offset);

    // A context press selects its tile for the menu without changing the open preview.
    internal int PreviewIndex
    {
        get
        {
            if (_previewEntryKey == null) return -1;
            if (SelectedItem is GalleryEntry selected && selected.EntryKey == _previewEntryKey) return SelectedIndex;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i] is GalleryEntry entry && entry.EntryKey == _previewEntryKey) return i;
            return -1;
        }
    }

    internal GalleryEntry? PreviewSelection => RowAt(PreviewIndex) as GalleryEntry;

    internal void SelectPreviewIndex(int index)
    {
        CancelArrowDebounce();
        SelectedIndex = index;
        UpdatePreviewSelection();
    }

    private void UpdatePreviewSelection()
    {
        GalleryEntryKey? key = (SelectedItem as GalleryEntry)?.EntryKey;
        if (key == _previewEntryKey) return;
        _previewEntryKey = key;
        PreviewSelectionChanged?.Invoke();
    }

    internal void RevealPreviewCell()
    {
        if (!_singleRow && PreviewIndex is >= 0 and int index) _panel.RequestCellInView(index);
    }

    internal bool FocusCursorContainer(NavigationMethod method = NavigationMethod.Directional)
    {
        if (_entries.Count == 0) return false;
        int index = Math.Clamp(_cursorIndex, 0, _entries.Count - 1);
        ScrollIntoView(index);
        if (ContainerFromIndex(index) is { } known)
        {
            _pendingFocus = null;
            return known.Focus(method);
        }
        _pendingFocus = EntryKey(_entries[index]);
        return Focus(method);
    }

    internal void SetEntries(IReadOnlyList<GalleryEntry> entries, int count)
    {
        int prefix = 0;
        while (prefix < count && prefix < _entries.Count
            && _entries[prefix] is GalleryEntry previous && SamePresentation(previous, entries[prefix])) prefix++;
        if (prefix < _entries.Count)
        {
            // Preserve the keyboard cursor when a changed capture actually replaces the preview sequence.
            GalleryEntryKey? selected = (SelectedItem as GalleryEntry)?.EntryKey;
            GalleryEntryKey? openMenu = OpenTileMenuTargetKey();
            _preservePreviewSelection = true;
            try
            {
                ClearEntries();
                _entries.AddRange(entries.Take(count));
                if (selected != null)
                    for (int i = 0; i < count; i++)
                        if (Equals(EntryKey(_entries[i]), selected)) { SelectedIndex = i; break; }
                if (PreviewIndex < 0) _previewEntryKey = null;
            }
            finally { _preservePreviewSelection = false; }
            PreviewSelectionChanged?.Invoke();
            if (openMenu is { } key) ReopenTileMenuAfterRefresh(key);
        }
        else if (prefix < count)
            _entries.AddRange(entries.Skip(prefix).Take(count - prefix));
        RefreshTileNames();
    }

    private static bool SamePresentation(GalleryEntry previous, GalleryEntry next) =>
        previous.EntryKey == next.EntryKey && previous.Asset == next.Asset && previous.Attachment == next.Attachment
        && previous.SourceTitle == next.SourceTitle && previous.ThreadUrl == next.ThreadUrl
        && previous.Post?.Html == next.Post?.Html && previous.Post?.Author == next.Post?.Author
        && previous.Post?.Subject == next.Post?.Subject && previous.Post?.PostedAt == next.Post?.PostedAt
        && previous.Post?.IsDeleted == next.Post?.IsDeleted;

    internal void ClearEntries()
    {
        _tileMenuRefreshGeneration++;
        CancelArrowDebounce();
        _tileMenu.Close();
        _largePreview.Clear();
        _pendingFocus = null;
        _cursorIndex = 0;
        _pressedPointer = null;
        _pressedTileEntry = null;
        _deselectOnTapEntry = null;
        _middleClick.Cancel();
        _entries.Clear();
        if (!_preservePreviewSelection) UpdatePreviewSelection();
    }

    private GalleryEntryKey? OpenTileMenuTargetKey() => _tileMenu.OpenMenu is { IsOpen: true }
        && !_paused && IsEffectivelyVisible
        && _menuTarget.Find<ListBoxItem>()?.DataContext is GalleryEntry entry ? entry.EntryKey : null;

    // A rebuilt ItemsSource recycles the container that owned the open tile menu. The menu stays as long as its
    // target entry still exists (by EntryKey, not by reference), so reopen it once the new container is realized.
    private void ReopenTileMenuAfterRefresh(GalleryEntryKey key)
    {
        int generation = ++_tileMenuRefreshGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _tileMenuRefreshGeneration || _paused || !IsEffectivelyVisible || _tileMenu.OpenMenu != null) return;
            int index = -1;
            for (int i = 0; i < _entries.Count; i++)
                if (Equals(EntryKey(_entries[i]), key)) { index = i; break; }
            if (index < 0 || ContainerFromIndex(index) is not { } container) return;
            _menuTarget.SetPointerTarget(container);
            _tileMenu.Show();
        }, DispatcherPriority.Loaded);
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (paused)
        {
            _tileMenuRefreshGeneration++;
            CancelArrowDebounce();
            _tileMenu.Close();
            _largePreview.Clear();
        }
        foreach (Tile tile in _realized) tile.Refresh();
    }

    private void RefreshPreviewHints()
    {
        if (_allowsLargePreview != null && !UseKeyedItems && !_dialogItems) RefreshTileNames();
    }

    internal void RefreshTileNames()
    {
        foreach (Control container in GetRealizedContainers())
            SetTileName(container, IndexFromContainer(container));
        foreach (Tile tile in _realized) tile.Localize();
    }

    internal void RefreshDialogTitles()
    {
        foreach (Tile tile in _realized) tile.RefreshDialogTitle();
    }

    internal void RefreshFavoriteBadges()
    {
        foreach (Tile tile in _realized) tile.RefreshFavoriteBadge();
    }

    private void SetTileName(Control container, int index, Tile? tile = null)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        if (_entries[index] is InspectorKeyedMediaItem item)
        {
            AutomationProperties.SetName(container, item.Presentation.Label);
            ToolTip.SetTip(container, item.Presentation.Label);
            return;
        }
        if (_entries[index] is InspectorDialogMediaItem dialogItem)
        {
            AutomationProperties.SetName(container, dialogItem.Label);
            ToolTip.SetTip(container, dialogItem.Label);
            return;
        }
        GalleryEntry entry = (GalleryEntry)_entries[index];
        bool privacy = LocalPreviewPolicy.Get(container)?.IsActive == true || LocalPreviewPolicy.Get(this)?.IsActive == true;
        if (privacy) tile ??= container.GetVisualDescendants().OfType<Tile>().FirstOrDefault();
        bool exposed = !privacy || tile?.LocalPictureExposed == true;
        string fileName = exposed ? entry.Asset.OriginalFileName ?? System.IO.Path.GetFileName(entry.Asset.Path)
            : TaggingQueueView.KindText(entry.Kind);
        string label = Texts.T(entry.Kind == SavedMediaKind.Video ? "detail.videoTile" : "detail.imageTile", index + 1, _entries.Count, fileName);
        AutomationProperties.SetName(container, label);
        string? previewHint = exposed && ShortcutService.Current.SingleKeyShortcuts && _allowsLargePreview != null && entry.Kind == SavedMediaKind.Image
            ? Texts.T("detail.imagePreviewKeys") : null;
        AutomationProperties.SetHelpText(container, previewHint);
        ToolTip.SetTip(container, previewHint == null ? fileName : fileName + Environment.NewLine + previewHint);
    }

    private void FocusItem(int index)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        SelectPreviewIndex(index);
        RevealAndFocusItem(index);
    }

    private void FocusItemWithDebouncedPreview(int index)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        _suppressArrowPreviewSync = true;
        try { SelectedIndex = index; }
        finally { _suppressArrowPreviewSync = false; }
        RevealAndFocusItem(index);
        GalleryEntryKey? targetKey = (SelectedItem as GalleryEntry)?.EntryKey;
        if (targetKey == _previewEntryKey)
        {
            CancelArrowDebounce();
        }
        else
        {
            _pendingArrowPreviewIndex = index;
            EnsureArrowDebounce().Request(TimeSpan.FromMilliseconds(_arrowDebounceMs));
        }
    }

    private void RevealAndFocusItem(int index)
    {
        ScrollIntoView(index);
        if (ContainerFromIndex(index) is { } known)
        {
            _pendingFocus = null;
            known.Focus(NavigationMethod.Directional);
        }
        else
        {
            _pendingFocus = EntryKey(_entries[index]);
            if (!IsKeyboardFocusWithin) Focus(NavigationMethod.Directional);
        }
    }

    private void FinishTileFocus(int index, object key)
    {
        bool matchesSelection = SelectedIndex == index && Equals(EntryKey(SelectedItem), key);
        bool matchesUnselectedCursor = !UseKeyedItems && SelectedIndex < 0 && _cursorIndex == index
            && (uint)index < (uint)_entries.Count && Equals(EntryKey(_entries[index]), key);
        if (!Equals(_pendingFocus, key) || (!matchesSelection && !matchesUnselectedCursor))
            return;
        _pendingFocus = null;
        if (IsEffectivelyVisible && IsKeyboardFocusWithin)
            ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
    }

    private int FocusedOrCursorIndex(object? source)
    {
        if (ItemActivation.ContainerAt(source, this) is ListBoxItem container && IndexFromContainer(container) is >= 0 and int at)
            return at;
        return Math.Clamp(_cursorIndex, 0, Math.Max(0, _entries.Count - 1));
    }

    private void OnTileKey(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && !UseKeyedItems && RouteMediaShortcut is { } route
            && ItemActivation.ContainerAt(e.Source, this) is ListBoxItem { DataContext: GalleryEntry shortcutEntry } shortcutOrigin)
        {
            bool Current() => TileIsCurrent(shortcutEntry, shortcutOrigin) && PreviewAllowed?.Invoke(shortcutEntry) != false;
            if (Current() && route(e, shortcutEntry, shortcutOrigin, Current)) return;
        }

        if ((e.Key == Key.P && ShortcutService.Current.SingleKeyShortcuts || UseKeyedItems && e.Key == Key.Space) && e.KeyModifiers == KeyModifiers.None &&
            e.Source is ListBoxItem { IsFocused: true } focused &&
            (SelectedIndex >= 0 ? ReferenceEquals(focused, ContainerFromIndex(SelectedIndex)) : IndexFromContainer(focused) >= 0) &&
            _realized.FirstOrDefault(tile => focused.IsVisualAncestorOf(tile)) is { } previewTile &&
            previewTile.ShowKeyboardPreview(focused))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && TryDismissKeyboardPreview(e.Source))
            e.Handled = true;
        _largePreview.Clear();
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        NavigationDirection? direction = e.Key switch
        {
            Key.Home => NavigationDirection.First,
            Key.End => NavigationDirection.Last,
            Key.Left => NavigationDirection.Left,
            Key.Right => NavigationDirection.Right,
            Key.Up => NavigationDirection.Up,
            Key.Down => NavigationDirection.Down,
            Key.PageUp => NavigationDirection.PageUp,
            Key.PageDown => NavigationDirection.PageDown,
            _ => null
        };
        if (direction is { } target)
        {
            int index;
            if (_singleRow)
            {
                index = FilmstripIndex(target);
            }
            else if (target is NavigationDirection.Left or NavigationDirection.Right)
            {
                // Ctrl+arrow can move focus without changing selection. Keep the pending
                // selection as the origin while a virtualized destination is being realized.
                int current = _pendingFocus is { } pending && Equals(EntryKey(SelectedItem), pending)
                    ? SelectedIndex : FocusedOrCursorIndex(e.Source);
                index = _panel.NavigationIndex(target, current);
            }
            else if (!UseKeyedItems && SelectedIndex < 0)
            {
                int current = FocusedOrCursorIndex(e.Source);
                index = target switch
                {
                    NavigationDirection.First => _entries.Count > 0 ? 0 : -1,
                    NavigationDirection.Last => _entries.Count - 1,
                    _ => _panel.NavigationIndex(target, current) is >= 0 and int next ? next
                        : (uint)current < (uint)_entries.Count ? current : -1
                };
            }
            else
            {
                index = _panel.NavigationIndex(target, Math.Max(0, SelectedIndex));
            }
            if (index >= 0)
            {
                bool debounceArrow = !UseKeyedItems && !_dialogItems && _arrowDebounceMs > 0
                    && e.Key is Key.Left or Key.Right or Key.Up or Key.Down;
                if (debounceArrow) FocusItemWithDebouncedPreview(index);
                else FocusItem(index);
            }
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space
            && ((_pendingFocus is { } pending && SelectedIndex >= 0 && Equals(EntryKey(SelectedItem), pending)
                    ? ContainerFromIndex(SelectedIndex)
                    : ItemActivation.ContainerAt(e.Source, this))
                ?? ContainerFromIndex(SelectedIndex >= 0 ? SelectedIndex : Math.Clamp(_cursorIndex, 0, Math.Max(0, _entries.Count - 1)))) is ListBoxItem origin
            && !ItemActivation.IsOwnedByInteractivePart(e.Source, origin))
        {
            int itemIndex = IndexFromContainer(origin);
            switch (RowAt(itemIndex))
            {
                case InspectorKeyedMediaItem item:
                    e.Handled = true;
                    SelectedItem = item;
                    if (e.Key == Key.Enter) KeyedOpenRequested?.Invoke(item.Key, origin);
                    break;
                case InspectorDialogMediaItem:
                    e.Handled = true;
                    bool alreadySelected = SelectedIndex == itemIndex;
                    SelectPreviewIndex(itemIndex);
                    if (e.Key == Key.Enter) DialogActivate?.Invoke();
                    else if (alreadySelected) DialogToggleStage?.Invoke();
                    break;
                case GalleryEntry entry:
                    e.Handled = true;
                    _cursorIndex = itemIndex;
                    if (e.Key == Key.Space)
                    {
                        SelectPreviewIndex(ReferenceEquals(PreviewSelection, entry) ? -1 : itemIndex);
                    }
                    else
                    {
                        SelectPreviewIndex(itemIndex);
                        OpenTile(entry, origin);
                    }
                    break;
            }
        }
    }

    private int FilmstripIndex(NavigationDirection direction)
    {
        if (_entries.Count == 0) return -1;
        int current = Math.Max(0, SelectedIndex);
        int page = Math.Max(1, (int)(Bounds.Width / _stripCellSize));
        return Math.Clamp(direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => _entries.Count - 1,
            NavigationDirection.Left => current - 1,
            NavigationDirection.Right => current + 1,
            NavigationDirection.PageUp => current - page,
            NavigationDirection.PageDown => current + page,
            _ => current
        }, 0, _entries.Count - 1);
    }

    private void OnTilePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedPointer = null;
        _pressedTileEntry = null;
        _deselectOnTapEntry = null;
        if (!UseKeyedItems)
            _middleClick.Pressed(!e.Handled && MiddleClickTracker.IsPress(e, this)
                ? MiddleClickTracker.RowAt<GalleryEntry>(e.Source, this) : null);
        if (UseKeyedItems || e.Handled || e.KeyModifiers != KeyModifiers.None
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || ItemActivation.IsOwnedByInteractivePart(e.Source, this)
            || ItemActivation.ContainerAt(e.Source, this) is not ListBoxItem origin) return;
        int index = IndexFromContainer(origin);
        if (RowAt(index) is not GalleryEntry entry) return;
        _cursorIndex = index;
        _pressedPointer = e.Pointer;
        _pressedTileEntry = entry;
        if (e.ClickCount == 1 && ReferenceEquals(PreviewSelection, entry))
            _deselectOnTapEntry = entry;
    }

    private void OnTilePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (UseKeyedItems || e.Handled || !MiddleClickTracker.IsRelease(e)) return;
        var source = MiddleClickTracker.HitAt(e, this);
        GalleryEntry? entry = MiddleClickTracker.RowAt<GalleryEntry>(source, this);
        if (!_middleClick.Released(entry) || entry == null
            || ItemActivation.ContainerAt(source, this) is not ListBoxItem origin
            || !TileIsCurrent(entry, origin) || PreviewAllowed?.Invoke(entry) == false) return;
        e.Handled = true;
        ActionRequested?.Invoke(InspectorPreviewAction.OpenExternal, entry, origin);
    }

    private void OnTileTapped(object? sender, TappedEventArgs e)
    {
        IPointer? pressedPointer = _pressedPointer;
        GalleryEntry? pressed = _pressedTileEntry;
        GalleryEntry? deselect = _deselectOnTapEntry;
        _pressedPointer = null;
        _pressedTileEntry = null;
        _deselectOnTapEntry = null;
        if (UseKeyedItems || e.Handled || ItemActivation.IsOwnedByInteractivePart(e.Source, this)
            || ItemActivation.ContainerAt(e.Source, this) is not ListBoxItem origin) return;
        int index = IndexFromContainer(origin);
        if (RowAt(index) is not GalleryEntry entry) return;
        e.Handled = true;
        _cursorIndex = index;
        bool toggleOff = ReferenceEquals(pressedPointer, e.Pointer) && ReferenceEquals(pressed, entry)
            ? ReferenceEquals(deselect, entry)
            : ReferenceEquals(PreviewSelection, entry);
        SelectPreviewIndex(toggleOff ? -1 : index);
    }

    private void OnTileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!ItemActivation.IsItemDoubleClick(e, this) || ItemActivation.ContainerAt(e.Source, this) is not ListBoxItem origin) return;
        int index = IndexFromContainer(origin);
        switch (RowAt(index))
        {
            case InspectorKeyedMediaItem item:
                e.Handled = true;
                KeyedOpenRequested?.Invoke(item.Key, origin);
                break;
            case InspectorDialogMediaItem:
                e.Handled = true;
                SelectPreviewIndex(index);
                DialogActivate?.Invoke();
                break;
            case GalleryEntry entry:
                e.Handled = true;
                _cursorIndex = index;
                SelectPreviewIndex(index);
                OpenTile(entry, origin);
                break;
        }
    }

    private bool TileIsCurrent(GalleryEntry entry, ListBoxItem origin) =>
        !_paused && IsEffectivelyVisible && ReferenceEquals(origin.DataContext, entry)
        && origin.IsAttachedToVisualTree() && this.IsVisualAncestorOf(origin);

    private void OpenTile(GalleryEntry entry, ListBoxItem origin)
    {
        if (_opening || OpenRequested is not { } open
            || !TileIsCurrent(entry, origin) || PreviewAllowed?.Invoke(entry) == false) return;
        _opening = true;
        OpenActions.Start(async () =>
        {
            try { await open(entry, origin); }
            finally { _opening = false; }
        }, "inspector.preview-gallery");
    }

    private ContextMenu? BuildTileMenu()
    {
        if (_menuTarget.Find<ListBoxItem>() is not { } origin) return null;
        _largePreview.Clear();
        if (RowAt(IndexFromContainer(origin)) is InspectorKeyedMediaItem item)
        {
            bool CurrentItem() => !_paused && IsEffectivelyVisible && origin.IsAttachedToVisualTree()
                && this.IsVisualAncestorOf(origin) && ReferenceEquals(RowAt(IndexFromContainer(origin)), item);
            return KeyedMenu?.Invoke(item.Key, origin, CurrentItem);
        }
        if (origin.DataContext is not GalleryEntry entry) return null;
        bool Current() => TileIsCurrent(entry, origin) && PreviewAllowed?.Invoke(entry) != false;
        if (_menuTarget.IsPointer && Current())
        {
            _preservePreviewSelection = true;
            try
            {
                SelectedIndex = IndexFromContainer(origin);
                origin.Focus(NavigationMethod.Pointer);
            }
            finally { _preservePreviewSelection = false; }
        }
        return BuildMediaMenu(entry, origin, Current, () => OpenTile(entry, origin));
    }

    internal ContextMenu BuildMediaMenu(GalleryEntry entry, Control origin, Func<bool> current, Action openGallery)
    {
        void Invoke(InspectorPreviewAction action)
        {
            if (action != InspectorPreviewAction.Reader || InspectPostRequested?.Invoke(entry) != true)
                ActionRequested?.Invoke(action, entry, origin);
        }

        return MediaMenuFactory?.Invoke(entry, origin, current, openGallery, () => Invoke(InspectorPreviewAction.Reader))
            ?? InspectorPreviewActions.MediaMenu(entry, origin, current, openGallery, Invoke);
    }

    private sealed class Tile : Border, IDisposable
    {
        private readonly InspectorMediaGrid _owner;
        private readonly TileLoadingSkeleton _loadingSkeleton = new();
        private readonly Image _image = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        private readonly Control _placeholder = CommandBindings.NamedIcon("image", 20);
        private readonly Control? _fileIcon;
        private readonly Grid _frame;
        private readonly TextBlock? _dialogTitle;
        private readonly TextBlock? _dialogCaption;
        private readonly ThreadTitleSlot? _dialogThreadTitle;
        private InspectorDialogMediaItem? _titleItem;
        private readonly TextBlock? _dialogStatus;
        private readonly Border? _dialogBadge;
        private readonly BooruPreviewPresentation? _protectedPreview;
        private LocalPreviewPresentation? _localPreview;
        private readonly TextBlock _postNumber = new()
        {
            Classes = { "workspace-meta", "tnum" }, TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        private readonly MediaBadgeView? _findingBadge;
        private readonly MediaBadgeView? _favoriteBadge;
        private readonly Ellipse _newBadge = new()
        {
            Name = "InspectorMediaTileNew", Classes = { "tile-new-dot" },
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            IsVisible = false
        };
        private GalleryEntry? _previewEntry;
        private VideoPlayMarkView? _playMark;
        private readonly ReaderMediaSidebar.VideoFrame? _findingFrame;
        private readonly Button _more = new()
        {
            Name = "InspectorMediaTileMore", Classes = { "media-info-action" }, Focusable = false, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(WorkspaceMetrics.Space4)
        };
        private PixelSize? _decodeTarget;
        private CancellationTokenSource? _pending;
        private Bitmap? _lease;
        private Rect _viewport;

        internal Tile(InspectorMediaGrid owner)
        {
            _owner = owner;
            Classes.Add("inspector-preview-tile");
            this[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E1");
            this[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro");
            _placeholder[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.EmptyStateIcon");
            ClipToBounds = true;
            if (owner.UseKeyedItems)
            {
                _protectedPreview = new(_image, hint: BooruPreviewHint.Badge) { IsHitTestVisible = false };
                _findingBadge = new() { FixedSlot = true, Name = "InspectorMediaFindingBadge" };
            }
            AutomationProperties.SetAccessibilityView(_newBadge, AccessibilityView.Raw);
            if (owner.Classes.Contains("inspector-media-tiles"))
            {
                BorderThickness = new Thickness(0);
                CornerRadius = new CornerRadius(0);
                this[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
                _image.Stretch = owner.GetValue(SlotImage.CropProperty) ? Stretch.UniformToFill : Stretch.Uniform;
            }
            _frame = new Grid { ClipToBounds = true, Children = { _loadingSkeleton, _placeholder, _postNumber, (Control?)_protectedPreview ?? _image } };
            if (!owner.UseKeyedItems) _frame.Background = Brushes.Transparent;
            if (!owner.UseKeyedItems)
                _frame.SizeChanged += (_, e) =>
                {
                    if (_playMark != null) _playMark.Diameter = VideoPlayMark.Diameter(e.NewSize);
                    RefreshPreviewSize();
                };
            if (owner.UseKeyedItems) _findingFrame = new ReaderMediaSidebar.VideoFrame { Child = _frame };
            var tile = new Panel { Children = { (Control?)_findingFrame ?? _frame } };
            if (_findingBadge is not null)
            {
                tile.Children.Add(_findingBadge);
                tile.Children.Add(_newBadge);
                SizeChanged += (_, _) => RefreshBadge();
            }
            if (owner.IsFavorite != null || owner.ReadTileBadges != null)
            {
                _favoriteBadge = new() { Name = "InspectorMediaTileFavorite" };
                tile.Children.Add(_favoriteBadge);
                SizeChanged += (_, _) => RefreshFavoriteBadge();
            }
            if (owner._dialogItems)
            {
                _fileIcon = CommandBindings.NamedIcon("file-text", 20);
                _fileIcon.HorizontalAlignment = HorizontalAlignment.Center;
                _fileIcon.VerticalAlignment = VerticalAlignment.Center;
                _fileIcon[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.EmptyStateIcon");
                _frame.Children.Insert(2, _fileIcon);
                AutomationProperties.SetAccessibilityView(_fileIcon, AccessibilityView.Raw);
                if (owner._dialogList)
                {
                    tile.Width = 72;
                    _image.Stretch = Stretch.Uniform;
                    _dialogTitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
                    _dialogCaption = new()
                    {
                        Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    _dialogThreadTitle = new(this, PresentDialogCaption);
                    StackPanel text = new()
                    {
                        Spacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Center,
                        Children = { _dialogTitle, _dialogCaption }
                    };
                    Grid.SetColumn(text, 1);
                    Child = new Grid
                    {
                        ColumnDefinitions = new("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space12,
                        Children = { tile, text }
                    };
                }
                else
                {
                    _dialogStatus = new() { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "workspace-meta" } };
                    _dialogBadge = new()
                    {
                        Child = _dialogStatus, Padding = new Thickness(WorkspaceMetrics.Space4, 2),
                        Margin = new Thickness(WorkspaceMetrics.Space4), VerticalAlignment = VerticalAlignment.Bottom,
                        HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false
                    };
                    _dialogBadge[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.SelectionSurface");
                    _dialogBadge[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro");
                    tile.Children.Add(_dialogBadge);
                    Child = tile;
                }
            }
            else
            {
                tile.Children.Add(_more);
                Child = tile;
            }
            if (!owner._dialogList)
            {
                Border selectionFrame = WorkspaceChips.CreateTileFrame();
                selectionFrame.Classes.Add("tile-container-selection");
                if (owner.Classes.Contains("inspector-media-tiles")) selectionFrame.Classes.Add("tile-grid-outline");
                tile.Children.Add(WorkspaceChips.CreateTileHover());
                tile.Children.Add(selectionFrame);
            }
            _more.Click += (_, e) =>
            {
                e.Handled = true;
                _owner._menuTarget.SetPointerTarget(this);
                _owner._tileMenu.Show();
            };
            _more.PointerEntered += (_, _) =>
            {
                _owner._largePreview.Clear(this);
                _owner.VideoHoverEnded?.Invoke(_frame);
            };
            PointerEntered += (_, _) => _more.IsVisible = true;
            PointerExited += (_, _) => _more.IsVisible = false;
            _placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            _placeholder.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
            EffectiveViewportChanged += (_, e) =>
            {
                _viewport = e.EffectiveViewport;
                if (!InViewport) _owner._largePreview.Clear(this);
                if (!VideoInViewport) _owner.VideoHoverEnded?.Invoke(_frame);
            };
        }

        private bool InViewport => new Rect(Bounds.Size).Intersects(_viewport);
        private bool VideoInViewport => InViewport && (!ReaderInlineVideoRules.NativeSurface || _viewport.Contains(new Rect(Bounds.Size)));

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SlotImage.CropProperty && !_owner._dialogList)
            {
                _image.Stretch = GetValue(SlotImage.CropProperty) ? Stretch.UniformToFill : Stretch.Uniform;
                RefreshBadge();
                RefreshFavoriteBadge();
            }
            if (change.Property == LocalPreviewPolicy.ActiveProperty && !_owner.UseKeyedItems)
                RefreshLocalPreview();
        }

        private void RefreshLocalPreview()
        {
            if (_localPreview is not null) _localPreview.PictureExposureChanged -= OnLocalExposureChanged;
            LocalPreviewPolicy? privacy = LocalPreviewPolicy.Get(this);
            LocalPreviewBinding? binding = privacy != null && _lease is not null && _previewEntry is { } entry
                ? new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show,
                    () => ReferenceEquals(_previewEntry, entry) && !_owner._paused && InViewport
                        && _owner.PreviewAllowed?.Invoke(entry) != false)
                : null;
            _localPreview = LocalPreviewPresentation.Bind(_localPreview, privacy, binding,
                _frame, _image, this, this.FindAncestorOfType<ListBoxItem>() ?? (Control)this, BooruPreviewHint.Badge);
            if (_localPreview != null) _localPreview.PictureExposureChanged += OnLocalExposureChanged;
            OnLocalExposureChanged();
        }

        internal bool LocalPictureExposed => _localPreview?.IsPictureExposed == true;

        private void OnLocalExposureChanged()
        {
            if (this.FindAncestorOfType<ListBoxItem>() is { } container)
                _owner.SetTileName(container, _owner.IndexFromContainer(container), this);
            if (_localPreview?.IsPictureExposed != false) return;
            _owner._largePreview.Clear(this);
            _owner.VideoHoverEnded?.Invoke(_frame);
        }

        private bool CanPreview() => !_owner._paused && _lease != null && InViewport && IsEffectivelyVisible
            && _previewEntry is { Kind: SavedMediaKind.Image }
            && (_owner.UseKeyedItems || LocalPreviewPolicy.Get(this)?.IsActive != true)
            && (_protectedPreview?.Treatment ?? BooruPreviewTreatment.Show) == BooruPreviewTreatment.Show && _owner.AllowsLargePreview;

        private bool CanHover() => !_more.IsPointerOver && _owner._tileMenu.OpenMenu == null
            && _owner._allowsHover?.Invoke() == true && CanPreview();

        internal void Localize() => IconButtons.Apply(_more, "more-horizontal", Texts.T("detail.moreActions"));

        internal bool ShowKeyboardPreview(ListBoxItem origin)
        {
            if (DataContext is not { } row || _lease == null) return false;
            // A re-realized tile can finish decoding before its first effective viewport arrives.
            if (!InViewport) UpdateLayout();
            if (!_owner._largePreview.ShowKeyboard(this, () => _lease, () =>
                origin.IsFocused && origin.IsVisualAncestorOf(this)
                && (_owner.SelectedIndex < 0 || ReferenceEquals(_owner.SelectedItem, row))
                && ReferenceEquals(DataContext, row) && CanPreview())) return false;

            // P borrows the tile bitmap and keeps the tile as the input surface.
            Canvas? overlay = OverlayLayer.GetOverlayLayer(this)?.Children.OfType<Canvas>().LastOrDefault(canvas =>
                canvas.Name == "TileHoverPreviewOverlay" && canvas.GetVisualDescendants().OfType<Image>()
                    .Any(image => ReferenceEquals(image.Source, _lease)));
            if (overlay is { IsHitTestVisible: true })
            {
                overlay.IsHitTestVisible = false;
                overlay.DetachedFromVisualTree += RestorePointerPreviewHitTesting;
            }
            return true;
        }

        private static void RestorePointerPreviewHitTesting(object? sender, VisualTreeAttachmentEventArgs e)
        {
            if (sender is not Canvas overlay) return;
            overlay.DetachedFromVisualTree -= RestorePointerPreviewHitTesting;
            overlay.IsHitTestVisible = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (e.Pointer.Type != PointerType.Mouse) return;
            if (CanHover()) _owner._largePreview.Track(this, e, () => _lease, CanHover);
            if (!_owner._paused && _owner.VideoHovered != null && VideoInViewport && _frame.IsPointerOver && !_more.IsPointerOver
                && _owner._tileMenu.OpenMenu == null
                && (_owner.UseKeyedItems || LocalPreviewPolicy.Get(this) is null || _localPreview?.IsPictureExposed == true)
                && _previewEntry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false } entry
                && _owner.PreviewAllowed?.Invoke(entry) != false)
                _owner.VideoHovered?.Invoke(_frame, entry);
            else _owner.VideoHoverEnded?.Invoke(_frame);
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _owner.VideoHoverEnded?.Invoke(_frame);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _owner._realized.Add(this);
            Localize();
            Refresh();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _owner._realized.Remove(this);
            _more.IsVisible = false;
            _viewport = default;
            Release();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_owner._realized.Contains(this)) Refresh();
        }

        internal void RefreshBadge()
        {
            var item = DataContext as InspectorKeyedMediaItem;
            if (_fileIcon is not null)
            {
                _fileIcon.IsVisible = _previewEntry is null;
                _placeholder.IsVisible = _previewEntry is not null && _image.Source is null;
                return;
            }
            bool isNew = item?.Presentation.IsNew == true;
            _newBadge.IsVisible = isNew;
            if (item is not null)
            {
                var state = item.Presentation;
                var badge = new MediaBadge(state.Warning ? MediaBadgeId.Missing : MediaBadgeId.Finding, MediaBadgeCorner.BottomLeft,
                    1, state.StatusIcon, Bounds.Width >= 96 && state.StatusText.Length != 0 ? state.StatusText : null);
                _findingBadge?.Apply(new MediaBadgeState(Finding: badge), PictureSize, Bounds.Size, MediaBadgeOptions.ArchiveTile);
            }
            else _findingBadge?.Clear();
            _postNumber.Text = item is null ? null : "#" + item.Key.PostId;
            _postNumber.IsVisible = item is not null && _image.Source is null;
            _placeholder.IsVisible = item is null && _image.Source is null;
        }

        private Size PictureSize => _lease == null || _image.Stretch != Stretch.Uniform
            ? Bounds.Size : MediaSlotGeometry.Letterbox(Bounds.Size, MediaSlotGeometry.AspectOf(_lease)).Size;

        internal void RefreshFavoriteBadge()
        {
            if (_favoriteBadge == null) return;
            MediaBadgeState state = default;
            if (_previewEntry is { } entry && _owner.PreviewAllowed?.Invoke(entry) != false
                && _localPreview?.IsPictureExposed != false)
                state = _owner.ReadTileBadges?.Invoke(entry) ?? new MediaBadgeState(Favorite: _owner.IsFavorite?.Invoke(entry) == true);
            _favoriteBadge.Apply(state, PictureSize, Bounds.Size, MediaBadgeOptions.ArchiveTile);
        }

        internal void Refresh(bool preservePreview = false)
        {
            var item = DataContext as InspectorKeyedMediaItem;
            var dialogItem = DataContext as InspectorDialogMediaItem;
            GalleryEntry? entry = item?.Presentation.Preview ?? DataContext as GalleryEntry ?? dialogItem?.PreviewSource;
            if (_dialogTitle != null) _dialogTitle.Text = dialogItem?.FileName;
            if (!ReferenceEquals(_titleItem, dialogItem))
            {
                _titleItem = dialogItem;
                _dialogThreadTitle?.Bind(dialogItem?.ReadThreadCaption);
            }
            if (_dialogStatus != null) _dialogStatus.Text = dialogItem?.Status;
            if (_dialogBadge != null) _dialogBadge.IsVisible = !string.IsNullOrEmpty(dialogItem?.Status);
            var treatment = item?.Presentation.Treatment ?? BooruPreviewTreatment.Show;
            if (preservePreview && ReferenceEquals(_previewEntry, entry) && (_protectedPreview?.Treatment ?? BooruPreviewTreatment.Show) == treatment)
            {
                _loadingSkeleton.IsLoading = !_owner._paused && (item?.Presentation.Loading == true || _pending is not null);
                RefreshBadge();
                return;
            }
            Release();
            _previewEntry = entry;
            _protectedPreview?.SetTreatment(treatment);
            RefreshBadge();
            RefreshFavoriteBadge();
            if (entry is null)
            {
                _loadingSkeleton.IsLoading = !_owner._paused && item?.Presentation.Loading == true;
                return;
            }
            if (_findingFrame != null)
            {
                double? aspect = entry.Kind == SavedMediaKind.Video
                    ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
                    : null;
                if (_findingFrame.Aspect != aspect)
                {
                    _findingFrame.Aspect = aspect;
                    _findingFrame.InvalidateMeasure();
                }
            }
            if (item == null && !_owner._paused && entry.Kind == SavedMediaKind.Video
                && _owner.PreviewAllowed?.Invoke(entry) != false)
            {
                if (_playMark == null)
                {
                    _playMark = new VideoPlayMarkView { Diameter = VideoPlayMark.Diameter(_frame.Bounds.Size) };
                    AutomationProperties.SetAccessibilityView(_playMark, AccessibilityView.Raw);
                    _frame.Children.Add(_playMark);
                }
                _playMark.IsVisible = true;
            }
            RequestPreview(entry, resized: false);
        }

        internal void RefreshDialogTitle() => _dialogThreadTitle?.Restart();

        private void PresentDialogCaption(string? caption)
        {
            if (_dialogCaption == null) return;
            _dialogCaption.Text = caption ?? _titleItem?.Caption;
            ToolTip.SetTip(_dialogCaption, _dialogCaption.Text);
            if (_titleItem != null && this.FindAncestorOfType<ListBoxItem>() is { } item)
            {
                string text = _titleItem.LabelWithCaption(caption);
                AutomationProperties.SetName(item, text);
                ToolTip.SetTip(item, text);
            }
        }

        internal void RefreshPreviewSize()
        {
            if (_previewEntry is { } entry) RequestPreview(entry, resized: true);
        }

        private void RequestPreview(GalleryEntry entry, bool resized)
        {
            if (_owner._paused || _owner._gate is not { } gate || _owner.PreviewAllowed?.Invoke(entry) == false) return;
            if (entry.Kind is not (SavedMediaKind.Image or SavedMediaKind.Video)
                || _protectedPreview?.Treatment == BooruPreviewTreatment.Hide) return;
            PixelSize? target = null;
            if (!_owner.UseKeyedItems)
            {
                Size field = _frame.Bounds.Size;
                if (field.Width <= 0 || field.Height <= 0) return;
                GalleryDecodeRequest.Fit fit = InspectorPostMedia.Request(field, _owner._scaleOwner?.RenderScaling ?? 1);
                // Quantize target sizes so dragging the dock does not make a cache key for every pixel.
                const int step = 32;
                target = new PixelSize(
                    (int)Math.Min(Math.Ceiling(fit.PhysicalWidth / step) * step, VideoPosterDecoder.PosterMaximumWidth),
                    (int)Math.Min(Math.Ceiling(fit.PhysicalHeight / step) * step, VideoPosterDecoder.PosterMaximumHeight));
                if (_decodeTarget == target) return;
            }
            bool debounce = resized && _decodeTarget != null;
            _decodeTarget = target;
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            ArchiveAssetRow row = new(entry.Manifest, entry.Asset);
            if (!_owner._dialogItems && ArchiveListThumbnails.TryGetCachedImage(row, target) is { } cached)
            {
                _loadingSkeleton.IsLoading = false;
                PresentPreview(entry, cached, CancellationToken.None);
                return;
            }
            _pending = new CancellationTokenSource();
            CancellationToken token = _pending.Token;
            _loadingSkeleton.IsLoading = _lease == null;
            OpenActions.Start(() => LoadAsync(entry, row, gate, target, debounce, token), "inspector.thumbnail");
        }

        private async Task LoadAsync(GalleryEntry entry, ArchiveAssetRow row, ThumbnailDecodeGate gate, PixelSize? target,
            bool debounce, CancellationToken token)
        {
            try
            {
                if (debounce) await Task.Delay(InspectorVideoPosters.ResizeDelayMilliseconds, token);
                Bitmap? bitmap = await ArchiveListThumbnails.LoadAsync(row, posterCacheDirectory: null, token,
                    gate, target: target, verifyOccurrence: _owner._dialogItems);
                if (bitmap != null) PresentPreview(entry, bitmap, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load an inspector thumbnail ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (_pending?.Token == token)
                {
                    _pending.Dispose();
                    _pending = null;
                    _loadingSkeleton.IsLoading = false;
                }
            }
        }

        private void PresentPreview(GalleryEntry entry, Bitmap bitmap, CancellationToken token)
        {
            if (token.IsCancellationRequested || _owner._paused || !ReferenceEquals(_previewEntry, entry)
                || _owner.PreviewAllowed?.Invoke(entry) == false
                || !PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.InspectorGrid,
                    direct: MediaTileThumbnails.Cache.LeasesOf(bitmap) == 0))
            {
                MediaTileThumbnails.Release(bitmap);
                return;
            }
            Bitmap? previous = _lease;
            if (previous != null && !ReferenceEquals(previous, bitmap)) _owner._largePreview.Clear(this);
            _lease = bitmap;
            if (!_owner.UseKeyedItems && previous == null && LocalPreviewPolicy.Get(this) != null) RefreshLocalPreview();
            _image.Source = bitmap;
            RefreshFavoriteBadge();
            ReleaseBitmap(previous);
            RefreshBadge();
            _loadingSkeleton.IsLoading = false;
        }

        public void Dispose() => Release();

        private void Release()
        {
            _owner.VideoHoverEnded?.Invoke(_frame);
            _owner._largePreview.Clear(this);
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _loadingSkeleton.IsLoading = false;
            _image.Source = null;
            if (_localPreview != null) _localPreview.PictureExposureChanged -= OnLocalExposureChanged;
            _localPreview?.Dispose();
            _localPreview = null;
            _previewEntry = null;
            _decodeTarget = null;
            if (_playMark != null) _playMark.IsVisible = false;
            _placeholder.IsVisible = true;
            ReleaseBitmap(_lease);
            _lease = null;
        }

        private static void ReleaseBitmap(Bitmap? bitmap)
        {
            if (bitmap == null) return;
            PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.InspectorGrid);
            MediaTileThumbnails.Release(bitmap);
        }
    }
}
