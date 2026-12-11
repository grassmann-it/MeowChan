using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// The thread list as a strip above or below the reader (Archive and large reader). The same list control, rows, selection,
// commands, virtualization and preview privacy as the side list: only its panel, card template and the surrounding tracks change.
// A strip is one row of cards; search and "Filters and sorting" stand in a column at its start, the pager at its end.
public partial class ArchivePage
{
    internal const double ThreadStripHeightMinimum = Config.ArchiveThreadStripHeightMinimum;
    internal const double ThreadStripHeightMaximum = Config.ArchiveThreadStripHeightMaximum;
    internal const double ThreadStripMinimumPageWidth = 720;
    private const double ThreadStripToolsWidth = 8 * WorkspaceMetrics.InputHeight;
    private const double ThreadStripTextWidth = 200, ThreadStripReaderMinimum = 240, ThreadStripFilterWidth = 560;
    // One target at each display scale for every strip height. A 2:1 original can still fill the tallest slot.
    private const int ThreadStripThumbnail = (int)(2 * (ThreadStripHeightMaximum - 2 * WorkspaceMetrics.Space8));
    private const double ThreadStripWheelStep = 64;

    private ThreadListEdge? _threadListStrip;
    private bool _threadStripApplied;
    private Grid? _threadStripHost;
    private PanelResizeGrip? _threadStripGrip;
    private ITemplate<Panel?>? _threadListPanel;
    private IDataTemplate? _threadListTemplate;
    private IDataTemplate? _threadStripTemplate;
    private double _threadListRowSpacing;

    /// <summary>A strip shows cards, so it is offered for the card list (not the table).</summary>
    private bool ThreadStripOffered => _archiveLayout == "List";
    private bool ThreadStripWanted => _threadListStrip != null && ThreadStripOffered;
    internal bool IsThreadListStrip => _threadStripApplied;
    internal bool IsThreadListStripAtTop => _threadStripApplied && _threadListStrip == ThreadListEdge.Top;
    internal double ArchiveThreadStripHeightPreference { get; set; } = Config.ArchiveThreadStripHeightDefault;

    private void InitializeThreadStrip()
    {
        // Two columns and the results bar's column exist from the start: the strip only changes widths, never the definitions.
        ArchiveListPane.ColumnDefinitions = new ColumnDefinitions("*,0");
        if (ArchiveResultsSurface.Child is Grid results) results.ColumnDefinitions = new ColumnDefinitions("*,0");
        ArchiveThreads.Styles.Add(new Style(s => s.OfType<ListBox>().Class("thread-strip").Descendant().OfType<ListBoxItem>())
        {
            Setters = { new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Stretch) }
        });
        _threadListRowSpacing = ArchiveListPane.RowSpacing;
        PanelResizeGrip grip = _threadStripGrip = new PanelResizeGrip
        {
            Name = "ArchiveThreadStripGrip", Orientation = Orientation.Horizontal, ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, DrawHandleOnly = true, Background = Brushes.Transparent,
            KeyboardIncrement = PanelResizeGrip.KeyboardStep, IsVisible = false
        };
        grip.SetText(Texts.T("archive.threadList.resize"), Texts.T("archive.threadList.resize"));
        grip.DragCompleted += (_, _) => CommitThreadStripHeight();
        // Loading swaps the list's template (index preview, live rows). In the strip the cards stay; the wished list template
        // is kept for the way back to the side.
        ArchiveThreads.PropertyChanged += (_, change) =>
        {
            if (change.Property != ItemsControl.ItemTemplateProperty || !_threadStripApplied
                || ReferenceEquals(change.NewValue, _threadStripTemplate)) return;
            _threadListTemplate = change.NewValue as IDataTemplate;
            ArchiveThreads.ItemTemplate = _threadStripTemplate;
        };
        grip.KeyUp += (_, _) => CommitThreadStripHeight();
        // Mouse wheel and trackpad move the strip sideways; a horizontal trackpad swipe keeps its own direction.
        ArchiveThreads.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!_threadStripApplied || ArchiveThreads.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
            double delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
            if (delta == 0) return;
            double maximum = Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width);
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - delta * ThreadStripWheelStep, 0, maximum), scroll.Offset.Y);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void CommitThreadStripHeight()
    {
        if (!_threadStripApplied || _threadStripHost is not { } host || ArchiveListPane.Parent != host) return;
        int row = Grid.GetRow(ArchiveListPane);
        if (row < 0 || row >= host.RowDefinitions.Count) return;
        double height = host.RowDefinitions[row].ActualHeight;
        if (!double.IsFinite(height) || height <= 0) return;
        height = Config.NormalizeArchiveThreadStripHeight(Math.Round(height));
        if (height == ArchiveThreadStripHeightPreference) return;
        ArchiveThreadStripHeightPreference = height;
        UpdateLayoutMode();
        if (SaveReaderMediaSwitches is { } save)
            OpenActions.Start(() => SaveMediaSwitchAsync(save(config => config.ArchiveThreadStripHeight = height, [])),
                "archive.threadList.resize");
    }

    // Lays the list out as a strip in host (true) or takes a strip back to the side layout (false).
    private bool ApplyThreadStrip(Grid host, bool on)
    {
        if (_threadStripApplied && _threadStripHost != null && (!on || !ReferenceEquals(_threadStripHost, host)))
            LeaveThreadStrip(_threadStripHost);
        if (!on || _threadStripGrip is not { } grip) return false;

        bool atTop = _threadListStrip == ThreadListEdge.Top;
        foreach (ColumnDefinition column in host.ColumnDefinitions) { column.MinWidth = 0; column.MaxWidth = double.PositiveInfinity; }
        host.ColumnDefinitions[0].Width = GridLength.Star;
        host.ColumnDefinitions[1].Width = host.ColumnDefinitions[2].Width = new GridLength(0);
        host.ColumnSpacing = 0;
        Grid.SetIsSharedSizeScope(host, false);
        double height = Config.NormalizeArchiveThreadStripHeight(ArchiveThreadStripHeightPreference);
        double reader = host.Bounds.Height > 0
            ? Math.Min(ThreadStripReaderMinimum, Math.Max(0, host.Bounds.Height - height - AdaptiveMediaDockRules.GripHeight))
            : ThreadStripReaderMinimum;
        // The strip's limits move with it when it changes edge.
        foreach (RowDefinition track in host.RowDefinitions) track.MaxHeight = double.PositiveInfinity;
        HorizontalDockRows tracks = HorizontalDockRows.Apply(host.RowDefinitions, 0, atTop, height, reader);
        host.RowDefinitions[tracks.Dock].MinHeight = ThreadStripHeightMinimum;
        host.RowDefinitions[tracks.Dock].MaxHeight = ThreadStripHeightMaximum;
        if (!ReferenceEquals(grip.Parent, host))
        {
            (grip.Parent as Panel)?.Children.Remove(grip);
            host.Children.Add(grip);
        }
        foreach (Control child in host.Children)
        {
            if (child is PanelDragZones) continue;
            Grid.SetRow(child, ReferenceEquals(child, ArchiveListPane) ? tracks.Dock
                : ReferenceEquals(child, grip) ? tracks.Grip : tracks.Content);
            Grid.SetColumn(child, 0);
            Grid.SetColumnSpan(child, 3);
        }
        grip.IsVisible = !ReaderMedia.SidebarLayoutLocked;
        grip.IsEnabled = !ReaderMedia.SidebarLayoutLocked;
        ArchiveSplitter.IsVisible = false;
        ArchiveListPane.IsVisible = true;
        if (!_threadStripApplied) EnterThreadStripLayout();
        _threadStripApplied = true;
        _threadStripHost = host;
        // The chosen card stays in view when the strip appears or the window changes width.
        if (ArchiveThreads.SelectedItem is { } chosen)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_ended && _threadStripApplied && ReferenceEquals(ArchiveThreads.SelectedItem, chosen)) ArchiveThreads.ScrollIntoView(chosen);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        ArchiveFilterLayout.FloatUp = !atTop;
        ArchiveFilterLayout.FloatingHeight = Math.Max(ThreadStripHeightMinimum,
            Math.Min(FilterSurfaceMaxHeight, (host.Bounds.Height > 0 ? host.Bounds.Height : 800) - 32));
        return true;
    }

    private void LeaveThreadStrip(Grid host)
    {
        // The pane may already have moved to the reader frame: it leaves the strip's span behind as well.
        Grid.SetColumnSpan(ArchiveReaderPane, 1);
        if (host.RowDefinitions.Count > 0) host.RowDefinitions.Clear();
        foreach (Control child in host.Children)
        {
            if (child is PanelDragZones) continue;
            Grid.SetRow(child, 0);
            Grid.SetColumnSpan(child, 1);
        }
        if (_threadStripGrip is { } grip) grip.IsVisible = false;
        ExitThreadStripLayout();
        _threadStripApplied = false;
        _threadStripHost = null;
    }

    // Search column at the start, cards in one row, the pager at the end.
    private void EnterThreadStripLayout()
    {
        ArchiveListPane.RowSpacing = 0;
        ArchiveListPane.ColumnSpacing = WorkspaceMetrics.Space8;
        ArchiveListPane.RowDefinitions[0].Height = GridLength.Star;
        ArchiveListPane.RowDefinitions[1].Height = new GridLength(0);
        ArchiveListPane.ColumnDefinitions[0].Width = new GridLength(ThreadStripToolsWidth);
        ArchiveListPane.ColumnDefinitions[1].Width = GridLength.Star;
        ArchiveListPane.ZIndex = 5;
        ArchiveSearchPanelScroll.VerticalAlignment = VerticalAlignment.Center;
        UpdateThreadStripSearchPlaceholders(inStrip: true);
        Grid.SetRow(ArchiveFilterLayout, 0);
        Grid.SetColumn(ArchiveFilterLayout, 1);
        ArchiveFilterLayout.ClipToBounds = false;
        ArchiveFilterSurface.HorizontalAlignment = HorizontalAlignment.Left;
        ArchiveFilterSurface.MaxWidth = ThreadStripFilterWidth;
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.ColumnDefinitions[1].Width = GridLength.Auto;
            Grid.SetRow(ArchiveResultsBar, 0);
            Grid.SetColumn(ArchiveResultsBar, 1);
            ArchiveResultsBar.BorderThickness = new Thickness(1, 0, 0, 0);
            ArchiveResultsBar.MaxWidth = 280;
            ArchiveResultsFooter.VerticalAlignment = VerticalAlignment.Center;
        }
        _threadListPanel ??= ArchiveThreads.ItemsPanel;
        if (!ReferenceEquals(ArchiveThreads.ItemTemplate, _threadStripTemplate)) _threadListTemplate = ArchiveThreads.ItemTemplate;
        _threadStripTemplate ??= new FuncDataTemplate<ArchiveThreadRow>((_, _) => CreateThreadStripCard(), supportsRecycling: true);
        ArchiveThreads.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        _threadStripApplied = true;
        ArchiveThreads.ItemTemplate = _threadStripTemplate;
        ScrollViewer.SetHorizontalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Disabled);
        ArchiveThreads.Classes.Add("thread-strip");
    }

    private void ExitThreadStripLayout()
    {
        ArchiveListPane.RowSpacing = _threadListRowSpacing;
        ArchiveListPane.ColumnSpacing = 0;
        ArchiveListPane.RowDefinitions[0].Height = GridLength.Auto;
        ArchiveListPane.RowDefinitions[1].Height = GridLength.Star;
        ArchiveListPane.ColumnDefinitions[0].Width = GridLength.Star;
        ArchiveListPane.ColumnDefinitions[1].Width = new GridLength(0);
        ArchiveListPane.ClearValue(ZIndexProperty);
        ArchiveSearchPanelScroll.ClearValue(VerticalAlignmentProperty);
        UpdateThreadStripSearchPlaceholders(inStrip: false);
        Grid.SetRow(ArchiveFilterLayout, 1);
        Grid.SetColumn(ArchiveFilterLayout, 0);
        ArchiveFilterLayout.ClipToBounds = true;
        ArchiveFilterLayout.FloatingHeight = 0;
        ArchiveFilterSurface.ClearValue(HorizontalAlignmentProperty);
        ArchiveFilterSurface.ClearValue(MaxWidthProperty);
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.ColumnDefinitions[1].Width = new GridLength(0);
            Grid.SetRow(ArchiveResultsBar, 1);
            Grid.SetColumn(ArchiveResultsBar, 0);
            ArchiveResultsBar.BorderThickness = new Thickness(0, 1, 0, 0);
            ArchiveResultsBar.ClearValue(MaxWidthProperty);
            ArchiveResultsFooter.ClearValue(VerticalAlignmentProperty);
        }
        if (_threadListPanel != null) ArchiveThreads.ItemsPanel = _threadListPanel;
        _threadStripApplied = false;
        if (_threadListTemplate != null) ArchiveThreads.ItemTemplate = _threadListTemplate;
        ScrollViewer.SetHorizontalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Auto);
        ArchiveThreads.Classes.Remove("thread-strip");
    }

    private void UpdateThreadStripSearchPlaceholders(bool inStrip)
    {
        string search = Texts.T("archive.search");
        ArchiveSearchText.PlaceholderText = inStrip ? search : Texts.T("archive.searchHint");
        ArchiveFilenameQuery.PlaceholderText = inStrip ? search : Texts.T("search.scope.filename.placeholder");
        ArchiveHashQuery.PlaceholderText = inStrip ? search : Texts.T("search.scope.hash.placeholder");
    }

    // One card: preview (blurred like the list's when privacy asks for it), title in at most two lines, source and board, posts, ♡.
    private static Control CreateThreadStripCard()
    {
        Border placeholder = new()
        {
            [!IsVisibleProperty] = new Binding("!" + nameof(ArchiveThreadRow.HasPreviewAttachment)),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
            BorderThickness = new Thickness(1), IsHitTestVisible = false
        };
        Panel preview = new()
        {
            [!IsVisibleProperty] = new Binding(nameof(ArchiveThreadRow.HasPreviewAttachment)),
            Children =
            {
                new ArchiveAttachmentView(threadStripPreview: true)
                {
                    [!DataContextProperty] = new Binding(nameof(ArchiveThreadRow.PreviewAttachment)),
                    [ArchiveAttachmentView.ThreadListPreviewSizeProperty] = ThreadStripThumbnail
                }
            }
        };
        TextBlock title = new()
        {
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.TitleOrId)),
            [!ToolTip.TipProperty] = new Binding(nameof(ArchiveThreadRow.TitleOrId)),
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold
        };
        TextBlock identity = new()
        {
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.Identity)),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Classes = { "workspace-meta" }
        };
        TrimTipTextBlock status = new() { [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.Status)), Classes = { "workspace-meta", "tnum" } };
        StackPanel text = new()
        {
            Spacing = WorkspaceMetrics.Space2, VerticalAlignment = VerticalAlignment.Center, Children = { title, identity, status }
        };
        ArchiveThreadFavoriteButton favorite = new() { VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(favorite, 1);
        Grid details = new()
        {
            Width = ThreadStripTextWidth, ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4,
            Children = { text, favorite }
        };
        Grid.SetColumn(details, 1);
        return new ThreadStripCard
        {
            Name = "ArchiveThreadStripCard", ClipToBounds = true,
            ColumnDefinitions = new ColumnDefinitions("0,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(WorkspaceMetrics.Space8),
            Children = { placeholder, preview, details }
        };
    }

    private sealed class ThreadStripCard : Grid
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            double height = double.IsFinite(availableSize.Height)
                ? availableSize.Height : Config.ArchiveThreadStripHeightDefault - 2 * WorkspaceMetrics.Space8;
            ColumnDefinitions[0].Width = new GridLength(height * ArchiveAttachmentView.ThreadStripPreviewAspect);
            return base.MeasureOverride(availableSize);
        }
    }
}
