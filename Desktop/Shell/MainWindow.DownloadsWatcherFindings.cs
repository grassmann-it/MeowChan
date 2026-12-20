using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    internal enum FindingFilter { All, Saved, Pending, Other, Found, Cancelled, Unavailable }
    private sealed class FindingSegments() : WorkspaceSegments(4)
    {
        private readonly TrimTipTextBlock _menuLabel = new();

        internal ToggleButton Fourth => SegmentAt(3);

        internal void Present(int index, string label, bool enabled)
        {
            var button = SegmentAt(index);
            if (index == (int)FindingFilter.Other)
            {
                if (_menuLabel.Text != label)
                {
                    _menuLabel.Text = label;
                    button.Content ??= WorkspaceIcons.WithFlyoutChevron(_menuLabel, compact: true);
                    DescribeAccessibility(button, label, label);
                }
            }
            else if (!Equals(button.Content, label)) Describe(button, label, label);
            button.IsEnabled = enabled || index == SelectedIndex;
        }
    }

    private readonly CountedPopupOption[] _findingFilterOptions =
        Enum.GetValues<FindingFilter>().Select(_ => new CountedPopupOption()).ToArray();
    private readonly FindingSegments _findingSegments = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
    private bool _hasWatcherFindingChoices;
    private ContextMenuHost? _findingOtherMenu;
    private readonly HashSet<BooruPostKey> _withdrawnWatcherFindings = [];
    private readonly Dictionary<BooruPostKey, (string? Asset, string? Path, GalleryEntry? Entry, BooruPreviewTreatment Treatment)> _watcherPreviews = new();
    private FindingFilter _findingFilter;
    private HashSet<string>? _watcherReportPosts;
    private long _watcherInvalidationsThrough;
    private CancellationTokenSource? _watcherPreviewRead;
    private bool _watcherViewportQueued, _presentingWatcherGrid, _switchingFindingFilter;
    private DownloadsWatcherFinding[] _shownWatcherFindings = [];
    private int _watcherNewArrivals;

    private void InitializeDownloadsWatcherGrid()
    {
        DownloadsWatcherFindingGrid.EnableKeyedItems();
        DownloadsWatcherFindingGrid.FitSquareCellsToViewport();
        DownloadsWatcherFindingGrid.UseDecodeGate(_archivePage?.ListThumbnailGate ?? new ThumbnailDecodeGate(ThumbnailDecodeGate.ArchiveSlots));
        DownloadsWatcherFindingGrid.EnableLargePreview(() => CanUseDownloadsWatchers && DownloadsWatcherResultsBody.IsEffectivelyVisible
            && !InspectorHidesMedia, () => _config.TileHoverPreview);
        DownloadsWatcherFindingGrid.PreviewAllowed = entry => DownloadsWatcherResultsBody.IsEffectivelyVisible
            && !InspectorHidesMedia && BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out var key)
            && WatcherFindingEvidenceAllows(key) && SelectedDownloadsWatcher is { } selected && HasDownloadsWatcherDetailsScope(selected);
        DownloadsWatcherFindingGrid.KeyedOpenRequested += OpenWatcherTile;
        DownloadsWatcherFindingGrid.KeyedMenu = ComposeWatcherTileMenu;
        DownloadsWatcherFindingGrid.KeyedViewportChanged += (_, _) => QueueWatcherPreviewRead();
        DownloadsWatcherFindingGrid.SelectionChanged += (_, _) =>
        {
            if (!_presentingWatcherGrid) ++_downloadsWatcherNavigationRevision;
        };
        DeferredLayoutUpdate resizeFindings = new(() =>
        {
            if (!_isClosing) LayoutWatcherFindingGrid();
        });
        DownloadsWatcherTileViewport.SizeChanged += (_, _) => resizeFindings.Request();
        DownloadsWatcherStateFilterHost.SizeChanged += (_, _) => resizeFindings.Request();
        DownloadsWatcherResultsBody.SizeChanged += (_, _) => resizeFindings.Request();
        DownloadsWatcherNewArrivals.Click += (_, _) =>
        {
            DownloadsWatcherFindingGrid.ScrollKeyedToStart();
            _watcherNewArrivals = 0;
            UpdateWatcherArrivalPill();
            DownloadsWatcherFindingGrid.Focus();
        };
        DownloadsWatcherReportFilter.Click += (_, _) =>
        {
            _watcherReportPosts = null;
            ChangeWatcherFindingFilter(_findingFilter);
        };
        DownloadsWatcherStateFilter[!ItemsControl.ItemTemplateProperty] = new DynamicResourceExtension("Workspace.CountedPopupOption");
        DownloadsWatcherStateFilter.SelectionBoxItemTemplate = new FuncDataTemplate<CountedPopupOption>((_, _) => new TrimTipTextBlock
        {
            Classes = { "tnum" }, [!TextBlock.TextProperty] = new Binding(nameof(CountedPopupOption.Summary))
        });
        DownloadsWatcherStateFilter.ItemsSource = _findingFilterOptions;
        DownloadsWatcherStateFilter.SelectedIndex = 0;
        DownloadsWatcherStateFilter.SelectionChanged += (_, _) =>
        {
            if (!_switchingFindingFilter && DownloadsWatcherStateFilter.SelectedIndex is int index && index >= 0)
                ChangeWatcherFindingFilter((FindingFilter)index);
        };
        _findingSegments.IsVisible = false;
        DownloadsWatcherStateFilterHost.Children.Add(_findingSegments);
        _findingSegments.SelectionChanged += (_, _) =>
        {
            if (_switchingFindingFilter) return;
            if (_findingSegments.SelectedIndex == (int)FindingFilter.Other)
            {
                ChangeWatcherFindingFilter(FindingFilter.Other);
                return;
            }
            ChangeWatcherFindingFilter((FindingFilter)_findingSegments.SelectedIndex);
        };
        _findingOtherMenu = new ContextMenuHost(_findingSegments.Fourth, () =>
        {
            var menu = new ContextMenuBuilder().Named(FindingFilterText(FindingFilter.Other));
            foreach (FindingFilter filter in new[] { FindingFilter.Other, FindingFilter.Found, FindingFilter.Cancelled, FindingFilter.Unavailable })
            {
                var choice = filter;
                var option = _findingFilterOptions[(int)choice];
                menu.Item("watcher.filter." + choice, option.Summary, () => ChangeWatcherFindingFilter(choice),
                    available: option.Count != "0", icon: choice switch
                    {
                        FindingFilter.Found => "search",
                        FindingFilter.Cancelled => "x",
                        FindingFilter.Unavailable => "help-circle",
                        _ => "filter"
                    });
            }
            return menu;
        }, toggle: true);
        _findingSegments.Fourth.Click += (_, _) => _findingOtherMenu.Activate();
    }

    private void LayoutWatcherFindingGrid()
    {
        if (!DownloadsWatcherResultsBody.IsVisible) return;
        bool compact = _downloadsDetailsAtBottom && DetailsDockRules.Density(DownloadsWatcherResultsBody.Bounds.Height) == DetailsDockDensity.Line;
        bool wide = _hasWatcherFindingChoices && InspectorLayout.Bounds.Width >= 560 && !compact;
        if (wide)
        {
            double required = 0;
            foreach (Control segment in _findingSegments.Children)
            {
                segment.Measure(Size.Infinity);
                required += segment.DesiredSize.Width;
            }
            wide = required <= DownloadsWatcherStateFilterHost.Bounds.Width;
        }
        bool transferFocus = wide ? DownloadsWatcherStateFilter.IsKeyboardFocusWithin : _findingSegments.IsKeyboardFocusWithin;
        _findingSegments.IsVisible = wide;
        DownloadsWatcherStateFilter.IsVisible = !wide;
        if (transferFocus)
        {
            if (wide) _findingSegments.Children[_findingSegments.SelectedIndex].Focus();
            else DownloadsWatcherStateFilter.Focus();
        }
        var grid = DownloadsWatcherResultsBody;
        var firstWidth = compact ? GridLength.Auto : new GridLength(0);
        if (grid.ColumnDefinitions[0].Width != firstWidth) grid.ColumnDefinitions[0].Width = firstWidth;
        Grid.SetColumn(DownloadsWatcherFindingFilters, compact ? 0 : 1);
        Grid.SetRowSpan(DownloadsWatcherFindingFilters, compact ? 2 : 1);
        Grid.SetColumn(DownloadsWatcherTileViewport, 1);
        Grid.SetRow(DownloadsWatcherTileViewport, compact ? 0 : 1);
        Grid.SetRowSpan(DownloadsWatcherTileViewport, compact ? 2 : 1);
        grid.ColumnSpacing = compact ? 8 : 0;
        double height = DownloadsWatcherTileViewport.Bounds.Height;
        DownloadsWatcherFindingGrid.SetTileSize(_config.InspectorTileSize);
        DownloadsWatcherFindingGrid.SetFilmstrip(compact, height);
    }

    private void OnDownloadsWatcherFindingInvalidated(WatcherSource source, WatcherFindingInvalidation change)
    {
        // Keep a bounded ledger. A revision gap fails closed, including ports without detailed notifications.
        if (source.Invalidations.Count >= 512) source.Invalidations.Clear();
        source.Invalidations[change.Revision] = change;
        Dispatcher.UIThread.Post(() =>
        {
            if (!DownloadsWatcherTabShowing || SelectedDownloadsWatcher is not { } target || !ReferenceEquals(target.Owner, source)) return;
            if (change.ContentChanged && (_downloadsWatcherDetails?.FindingsRevision ?? -1) < change.Revision)
                RenderDownloadsWatcherInspector();
            OnDownloadsWatcherChanged();
        }, change.ContentChanged ? DispatcherPriority.Send : DispatcherPriority.Background);
    }

    private void OnDownloadsWatcherUnspecifiedInvalidation(WatcherSource source)
    {
        long revision = source.Model.FindingsRevision;
        if (source.Invalidations.ContainsKey(revision)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (DownloadsWatcherTabShowing && ReferenceEquals(SelectedDownloadsWatcher?.Owner, source)
                && _downloadsWatcherDetails is { } details && details.FindingsRevision < revision)
                RenderDownloadsWatcherInspector();
        }, DispatcherPriority.Send);
    }

    private void OnDownloadsWatcherRulesChanged()
    {
        void Invalidate()
        {
            ++_downloadsWatcherNavigationRevision;
            _downloadsWatcherDetails = null;
            _pendingWatcherDetails = null;
            _downloadsWatcherReport.Clear();
            ResetDownloadsWatcherGrid();
            RenderDownloadsWatcherInspector();
            OnDownloadsWatcherChanged();
        }
        if (Dispatcher.UIThread.CheckAccess()) Invalidate();
        else Dispatcher.UIThread.Post(Invalidate, DispatcherPriority.Send);
    }

    private void PublishDownloadsWatcherDetails()
    {
        if (_pendingWatcherDetails is not { } pending) return;
        _pendingWatcherDetails = null;
        var details = pending.Details;
        if (pending.ReadRevision != _downloadsWatcherDetailsRevision || SelectedDownloadsWatcher is not { } selected
            || selected.Key != details.Key || !ReferenceEquals(selected.Owner, details.Owner)
            || !ReferenceEquals(details.Filter, _downloadsWatcherContent?.Snapshot.Filter)
            || details.FindingsRevision != selected.Owner.Model.FindingsRevision || !IsDownloadsWatcherCurrent(selected)) return;
        _downloadsWatcherDetails = details;
        _watcherInvalidationsThrough = details.FindingsRevision;
        _withdrawnWatcherFindings.Clear();
        foreach (long revision in details.Owner.Invalidations.Keys)
            if (revision <= details.FindingsRevision) details.Owner.Invalidations.TryRemove(revision, out _);
        foreach (var (key, preview) in _watcherPreviews.ToArray())
        {
            var post = details.Catalog?.TryGetPost(key);
            if (post is null || post.LocalAssetId != preview.Asset || post.LocalPath != preview.Path)
                _watcherPreviews.Remove(key);
        }
    }

    private void SynchronizeDownloadsWatcherInvalidations(WatcherRow target)
    {
        if (_downloadsWatcherDetails is not { } details) return;
        if (!HasDownloadsWatcherDetailsScope(target) || !IsDownloadsWatcherCurrent(target))
        {
            _downloadsWatcherDetails = null;
            ResetDownloadsWatcherGrid();
            return;
        }

        long current = target.Owner.Model.FindingsRevision;
        for (long revision = _watcherInvalidationsThrough + 1; revision <= current; revision++)
        {
            if (!target.Owner.Invalidations.TryGetValue(revision, out var change))
            {
                _downloadsWatcherDetails = null;
                ResetDownloadsWatcherGrid();
                OnDownloadsWatcherChanged();
                return;
            }
            if (!change.ContentChanged) continue;
            _withdrawnWatcherFindings.Add(change.Post);
            _watcherPreviews.Remove(change.Post);
        }
        _watcherInvalidationsThrough = current;
    }

    private void ResetDownloadsWatcherGrid()
    {
        CancelWatcherPreviewRead();
        _watcherPreviews.Clear();
        _withdrawnWatcherFindings.Clear();
        _shownWatcherFindings = [];
        _watcherReportPosts = null;
        _findingFilter = FindingFilter.All;
        _watcherNewArrivals = 0;
        DownloadsWatcherFindingGrid.ClearEntries();
        UpdateWatcherArrivalPill();
    }

    private void CancelWatcherPreviewRead()
    {
        var read = _watcherPreviewRead;
        _watcherPreviewRead = null;
        read?.Cancel();
        read?.Dispose();
    }

    private static FindingFilter FindingCategory(DownloadsWatcherFindingState state) => state switch
    {
        DownloadsWatcherFindingState.Local => FindingFilter.Saved,
        DownloadsWatcherFindingState.Pending => FindingFilter.Pending,
        DownloadsWatcherFindingState.Found => FindingFilter.Found,
        DownloadsWatcherFindingState.Cancelled => FindingFilter.Cancelled,
        DownloadsWatcherFindingState.LocalUnavailable => FindingFilter.Unavailable,
        _ => FindingFilter.Other
    };

    private static bool MatchesFindingFilter(DownloadsWatcherFinding finding, FindingFilter filter) => filter switch
    {
        FindingFilter.Other => FindingCategory(finding.State) >= FindingFilter.Other,
        FindingFilter.Saved or FindingFilter.Pending or FindingFilter.Found or FindingFilter.Cancelled or FindingFilter.Unavailable =>
            FindingCategory(finding.State) == filter,
        _ => true
    };

    internal static int? CountWatcherFindings(IReadOnlyList<DownloadsWatcherFinding>? rows,
        IReadOnlySet<BooruPostKey> withdrawn, FindingFilter selected, Span<int> counts)
    {
        counts.Clear();
        if (rows is null) return null;

        int selectedRaw = 0;
        foreach (var row in rows)
        {
            FindingFilter category = FindingCategory(row.State);
            if (selected > FindingFilter.Other && category == selected) selectedRaw++;
            if (withdrawn.Contains(row.Post)) continue;
            counts[(int)FindingFilter.All]++;
            counts[(int)category]++;
            if (category > FindingFilter.Other) counts[(int)FindingFilter.Other]++;
        }
        return selectedRaw;
    }

    private static string FindingFilterText(FindingFilter filter) => Texts.T(filter switch
    {
        FindingFilter.Saved => "downloads.watcher.finding.Local",
        FindingFilter.Pending => "downloads.watcher.finding.Pending",
        FindingFilter.Found => "downloads.watcher.finding.Found",
        FindingFilter.Cancelled => "downloads.watcher.finding.Cancelled",
        FindingFilter.Unavailable => "downloads.watcher.finding.LocalUnavailable",
        FindingFilter.Other => "downloads.watcher.details.other",
        _ => "downloads.watcher.state.All"
    });

    private void ChangeWatcherFindingFilter(FindingFilter filter)
    {
        _findingFilter = filter;
        ++_downloadsWatcherNavigationRevision;
        _watcherNewArrivals = 0;
        _watcherFilterChanged = true;
        RenderDownloadsWatcherInspector();
        DownloadsWatcherFindingGrid.ScrollKeyedToStart();
    }

    private bool _watcherFilterChanged;

    private void RenderDownloadsWatcherFindings(WatcherRow target, BooruWatcherView watcher, DownloadsWatcherFindings? findings)
    {
        _downloadsWatcherFindingCount = findings?.Hits;
        RefreshInspectorPreviewHeading();
        bool showing = DownloadsWatcherResultsBody.IsVisible;
        DownloadsWatcherFindingGrid.SetDecodePaused(!showing || !_inspectorPreviewVisible || InspectorHidesMedia || _downloadsWatcherContent?.HasChoice != true);
        if (!showing)
        {
            CancelWatcherPreviewRead();
            return;
        }

        var rows = RenderDownloadsWatcherVisit(target, findings, watcher);
        var visible = rows.Where(row => !_withdrawnWatcherFindings.Contains(row.Post) && MatchesFindingFilter(row, _findingFilter)
            && (_watcherReportPosts is null || _watcherReportPosts.Contains(row.Post.PostId))).ToArray();
        Span<int> counts = stackalloc int[(int)FindingFilter.Unavailable + 1];
        int? selectedRawCount = CountWatcherFindings(findings?.Rows, _withdrawnWatcherFindings, _findingFilter, counts);
        // Keep the compact selector while loading or when even All is empty.
        // An empty filtered subset must still allow switching to another category.
        _hasWatcherFindingChoices = selectedRawCount.HasValue && counts[(int)FindingFilter.All] > 0;
        _switchingFindingFilter = true;
        try
        {
            foreach (FindingFilter filter in Enum.GetValues<FindingFilter>())
            {
                int? count = selectedRawCount.HasValue ? counts[(int)filter] : null;
                string label = FindingFilterText(filter);
                string counted = label + " " + (count?.ToString("N0", Texts.Culture) ?? "…");
                _findingFilterOptions[(int)filter].Update(label, count);
                if (filter < FindingFilter.Other) _findingSegments.Present((int)filter, counted, count != 0);
                if (filter == FindingFilter.Other)
                {
                    var current = _findingFilter > FindingFilter.Other ? _findingFilter : filter;
                    var stateCount = current == filter ? count : selectedRawCount;
                    _findingSegments.Present((int)filter, FindingFilterText(current) + " "
                        + (stateCount?.ToString("N0", Texts.Culture) ?? "…"), count != 0);
                }
            }
            _findingSegments.SelectedIndex = Math.Min((int)_findingFilter, (int)FindingFilter.Other);
            DownloadsWatcherStateFilter.SelectedIndex = (int)_findingFilter;
        }
        finally { _switchingFindingFilter = false; }
        LayoutWatcherFindingGrid();
        DownloadsWatcherReportFilter.IsVisible = _watcherReportPosts is not null;
        DownloadsWatcherReportFilter.Content = Texts.T("downloads.watcher.details.fromCheck") + " ×";
        AutomationProperties.SetName(DownloadsWatcherStateFilter, Texts.T("downloads.watcher.filter"));
        AutomationProperties.SetName(DownloadsWatcherFindingGrid, Texts.T("downloads.watcher.findings"));

        _shownWatcherFindings = visible;
        ApplyWatcherTiles(keepAnchor: !_watcherFilterChanged);
        _watcherFilterChanged = false;
        bool loading = findings is null && !HasDownloadsWatcherDetails(target);
        DownloadsWatcherFindingSkeleton.IsVisible = loading;
        if (loading && DownloadsWatcherFindingSkeleton.ItemsSource is null)
            DownloadsWatcherFindingSkeleton.ItemsSource = Enumerable.Repeat(_config.InspectorTileSize,
                ComputeInspectorMediaSkeletonCount(_config.InspectorTileSize, _config.InspectorTileCount, DownloadsWatcherResultsBody.Bounds.Width)).ToArray();
        else if (!loading) DownloadsWatcherFindingSkeleton.ItemsSource = null;
        DownloadsWatcherFindingsEmpty.IsVisible = visible.Length == 0;
        if (visible.Length == 0)
        {
            string message = Texts.T(findings is null
                ? HasDownloadsWatcherDetails(target) ? "downloads.watcher.detailsUnavailable" : "downloads.watcher.detailsLoading"
                : _downloadsWatcherNoNewFindings ? "downloads.watcher.visit.empty"
                : findings.Hits == 0 ? "downloads.watcher.noFindings" : "downloads.watcher.details.filterEmpty");
            if (findings is { Hits: 0 } && target.Next is { } next && !HasWatcherRetry(target, watcher))
                message += " · " + next;
            DownloadsWatcherFindingsEmpty.IsError = findings is null && !loading;
            DownloadsWatcherFindingsEmpty.IconRole = loading ? "clock" : "search";
            DownloadsWatcherFindingsEmpty.Show(message);
        }
        QueueDownloadsWatcherArrivalFocus(target);
        QueueWatcherPreviewRead();
    }

    private bool WatcherFindingEvidenceAllows(BooruPostKey key)
    {
        if (_withdrawnWatcherFindings.Contains(key)) return false;
        if (_session.LocalMediaCatalog?.ObservationsInProgress(key) is not { IsEmpty: false } evidence) return true;
        return _downloadsWatcherDetails?.Catalog?.TryGetPost(key)?.Post is { } claim
            && BooruContentFilter.Check(claim, _downloadsWatcherContent?.Snapshot.Filter, inProgress: evidence).IsAllowed;
    }

    private BooruPreviewTreatment WatcherPreviewTreatment(BooruPostKey key, BooruPreviewTreatment fallback) =>
        _downloadsWatcherContent is { } content && _downloadsWatcherDetails?.Catalog?.TryGetPost(key)?.Post is { } post
            ? content.PreviewTreatmentForAllowed(post.Rating != BooruPostClaimRating.General) : fallback;

    private void ApplyWatcherTiles(bool keepAnchor)
    {
        _presentingWatcherGrid = true;
        try
        {
            _watcherNewArrivals += DownloadsWatcherFindingGrid.ApplyKeyed(_shownWatcherFindings.Select(row =>
            {
                bool fresh = _downloadsWatcherFindingsVisit?.IsNew(row) == true;
                string status = Texts.T("downloads.watcher.finding." + row.State);
                string name = status + " · #" + row.Post.PostId + " · " + DisplayTime.Exact(row.FoundAtUtc);
                if (fresh) name = Texts.T("downloads.watcher.visit.newRow", name);
                bool resolved = _watcherPreviews.TryGetValue(row.Post, out var preview);
                bool local = row.State == DownloadsWatcherFindingState.Local;
                string icon = row.State switch
                {
                    DownloadsWatcherFindingState.Local => resolved && preview.Entry is null ? MediaBadgeIcons.Missing : "check",
                    DownloadsWatcherFindingState.Pending => "refresh-cw",
                    DownloadsWatcherFindingState.Cancelled => "x",
                    DownloadsWatcherFindingState.LocalUnavailable => MediaBadgeIcons.Missing,
                    _ => "circle"
                };
                if (local && resolved && preview.Entry is null)
                    name += " · " + Texts.T("downloads.watcher.finding.LocalUnavailable");
                return new InspectorKeyedMediaItem(row, new(name, icon, local ? string.Empty : status, fresh,
                    icon == MediaBadgeIcons.Missing, local ? preview.Entry : null, local && !resolved, WatcherPreviewTreatment(row.Post, preview.Treatment)));
            }).ToArray(), keepAnchor);
        }
        finally { _presentingWatcherGrid = false; }
        UpdateWatcherArrivalPill();
    }

    private void UpdateWatcherArrivalPill()
    {
        if (DownloadsWatcherFindingGrid.FirstKeyedIndex == 0) _watcherNewArrivals = 0;
        DownloadsWatcherNewArrivals.IsVisible = _watcherNewArrivals > 0;
        if (_watcherNewArrivals > 0) DownloadsWatcherNewArrivals.Content = "↑ " + Texts.T("downloads.watcher.visit.onlyNew", _watcherNewArrivals);
    }

    private void QueueWatcherPreviewRead()
    {
        if (_watcherViewportQueued) return;
        _watcherViewportQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _watcherViewportQueued = false;
            UpdateWatcherArrivalPill();
            ReadVisibleWatcherPreviews();
        }, DispatcherPriority.Background);
    }

    private void ReadVisibleWatcherPreviews()
    {
        if (_watcherPreviewRead is not null || !DownloadsWatcherResultsBody.IsEffectivelyVisible || !_inspectorPreviewVisible
            || InspectorHidesMedia || _downloadsWatcherVisit is not { } visit || _downloadsWatcherDetails is not { Catalog: not null } details
            || SelectedDownloadsWatcher is not { } selected || !HasDownloadsWatcherDetails(selected)) return;
        var realized = DownloadsWatcherFindingGrid.RealizedPosts.ToHashSet();
        int first = Array.FindIndex(_shownWatcherFindings, row => realized.Contains(row.Post));
        if (first < 0) return;
        var pending = _shownWatcherFindings.Skip(first).Take(Math.Max(Config.InspectorTileCountDefault, realized.Count))
            .Where(row => row.State == DownloadsWatcherFindingState.Local && !_watcherPreviews.ContainsKey(row.Post)).ToArray();
        if (pending.Length == 0) return;

        var read = CancellationTokenSource.CreateLinkedTokenSource(visit.Token);
        _watcherPreviewRead = read;
        CancellationToken token = read.Token;
        DesktopSessionHost session = _session;
        var policy = session.CreateLocalBooruPreviewPolicy();
        OpenActions.Start(async () =>
        {
            try
            {
                var entries = await Task.Run(() => ResolveWatcherOriginalsAsync(session, details.Catalog!, pending, policy, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(_downloadsWatcherDetails?.Catalog, details.Catalog)
                    || _downloadsWatcherDetails?.Key != details.Key || !HasDownloadsWatcherDetails(selected) || !DownloadsWatcherResultsBody.IsEffectivelyVisible) return;
                foreach (var (key, preview) in entries) _watcherPreviews[key] = preview;
                ApplyWatcherTiles(keepAnchor: true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_watcherPreviewRead, read))
                {
                    CancelWatcherPreviewRead();
                    QueueWatcherPreviewRead();
                }
            }
        }, "inspector.thumbnail");
    }

    private static async Task<Dictionary<BooruPostKey, (string? Asset, string? Path, GalleryEntry? Entry, BooruPreviewTreatment Treatment)>>
        ResolveWatcherOriginalsAsync(DesktopSessionHost session, BooruCatalogSnapshot catalog, DownloadsWatcherFinding[] rows,
            LocalBooruPreviewPolicy policy, CancellationToken token)
    {
        Dictionary<BooruPostKey, (string?, string?, GalleryEntry?, BooruPreviewTreatment)> result = new();
        Dictionary<string, Task<MediaAssetSnapshot>> manifests = new(StringComparer.Ordinal);
        Task<MediaAssetSnapshot> Manifest(string directory, CancellationToken ct)
        {
            if (!manifests.TryGetValue(directory, out var task))
                manifests.Add(directory, task = session.OpenMediaManifestAsync(directory, ct));
            return task;
        }
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var post = catalog.TryGetPost(row.Post);
            if (post is null)
            {
                result[row.Post] = (null, null, null, BooruPreviewTreatment.Hide);
                continue;
            }
            var treatment = policy.For(row.Post);
            GalleryEntry? entry = treatment != BooruPreviewTreatment.Hide && catalog.VisiblePost(row.Post) != null
                ? await ResolveBooruMenuOriginalAsync(catalog, post, row.Post, Manifest, token).ConfigureAwait(false)
                : null;
            result[row.Post] = (post.LocalAssetId, post.LocalPath, entry, treatment);
        }
        return result;
    }

    private static async Task<GalleryEntry?> ResolveBooruMenuOriginalAsync(BooruCatalogSnapshot catalog, BooruPostRecord post,
        BooruPostKey key, Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest, CancellationToken token)
    {
        if (BooruMediaProjection.DirectoryOf(post) is not { } directory || post.LocalAssetId is not { } id) return null;
        try
        {
            var manifest = await openManifest(directory, token).ConfigureAwait(false);
            if (manifest.FindById(id) is not { } asset || !BooruMediaProjection.IsTheOriginalOf(asset, key)) return null;
            var indexed = BooruMediaProjection.EntryOf(post, directory, asset);
            var entry = await BooruMediaGallery.ResolveAsync(indexed, catalog, openManifest, token).ConfigureAwait(false);
            if (entry == null) return null;
            await using var verified = await GallerySidebarOriginal.OpenAsync(entry, token).ConfigureAwait(false);
            return entry;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal Task<GalleryEntry?> ResolveBooruMenuOriginalAsync(BooruPostKey key, CancellationToken token) => Task.Run(async () =>
    {
        var session = _session;
        try
        {
            if (session.CreateLocalBooruPreviewPolicy().For(key) == BooruPreviewTreatment.Hide
                || session.ReadBooruCatalog() is not { } catalog || catalog.VisiblePost(key) is not { } post) return null;
            return await ResolveBooruMenuOriginalAsync(catalog, post, key, session.OpenMediaManifestAsync, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return null;
        }
    }, token);

    private DownloadsWatcherFinding? WatcherTileFinding(BooruPostKey key) =>
        Array.Find(_shownWatcherFindings, row => row.Post == key);

    private DownloadsWatcherFinding? SelectedDownloadsWatcherFinding(WatcherRow target) =>
        DownloadsWatcherFindingGrid.SelectedPost is { } key && WatcherTileFinding(key) is { } finding
        && CurrentDownloadsWatcherFinding(target, finding) ? finding : null;

    private void OpenWatcherTile(BooruPostKey key, ListBoxItem origin)
    {
        if (SelectedDownloadsWatcher is not { } target || WatcherTileFinding(key) is not { } finding
            || !CurrentDownloadsWatcherFinding(target, finding)) return;
        if (finding.State == DownloadsWatcherFindingState.Local)
            OpenActions.Start(() => OpenWatcherGalleryAsync(target, finding, origin), "inspector.gallery");
        else if (CanOpenBooru && finding.State != DownloadsWatcherFindingState.LocalUnavailable)
            OpenActions.Start(() => OpenDownloadsWatcherInBooruAsync(target, finding, openGallery: true), "downloads.watcher.gallery");
    }

    private async Task OpenWatcherGalleryAsync(WatcherRow target, DownloadsWatcherFinding finding, ListBoxItem origin)
    {
        if (_downloadsWatcherVisit is not { } visit || _downloadsWatcherDetails is not { Catalog: { } catalog } details
            || !CanUseDownloadsWatchers || InspectorHidesMedia) return;
        var session = _session;
        long navigation = ++_downloadsWatcherNavigationRevision;
        var sequence = _shownWatcherFindings.Where(row => row.State == DownloadsWatcherFindingState.Local).ToArray();
        bool Current() => ReferenceEquals(session, _session) && navigation == _downloadsWatcherNavigationRevision
            && DownloadsWatcherResultsBody.IsEffectivelyVisible && HasDownloadsWatcherDetails(target)
            && ReferenceEquals(details.Filter, _downloadsWatcherContent?.Snapshot.Filter) && !InspectorHidesMedia;
        if (!await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, finding.Post) || !Current()) return;
        var policy = session.CreateLocalBooruPreviewPolicy();
        CancellationToken token = visit.Token;
        try
        {
            var resolved = await Task.Run(() => ResolveWatcherOriginalsAsync(session, catalog, sequence, policy, token), token);
            if (!Current()) return;
            if (resolved.TryGetValue(finding.Post, out var start) && start.Entry is { } first)
            {
                var entries = sequence.Select(row => resolved.GetValueOrDefault(row.Post).Entry).OfType<GalleryEntry>().ToArray();
                await OpenMediaGalleryAsync(entries, first.EntryKey, origin, stillRequested: Current, protectWatcherPreviews: true);
            }
            else ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"),
                Avalonia.Controls.Notifications.NotificationType.Warning, operation: "inspector.gallery");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private ContextMenu? ComposeWatcherTileMenu(BooruPostKey key, ListBoxItem origin, Func<bool> mounted)
    {
        if (SelectedDownloadsWatcher is not { } target || WatcherTileFinding(key) is not { } finding) return null;
        bool Current() => mounted() && CanUseDownloadsWatchers && SelectedDownloadsWatcher is { } selected
            && selected.Key == target.Key && ReferenceEquals(selected.Owner, target.Owner) && CurrentDownloadsWatcherFinding(target, finding);
        var catalog = _downloadsWatcherDetails?.Catalog;
        bool local = finding.State == DownloadsWatcherFindingState.Local;
        bool canPreviewRemote = !local && finding.State != DownloadsWatcherFindingState.LocalUnavailable && CanOpenBooru;
        GalleryEntry? cached = local ? _watcherPreviews.GetValueOrDefault(key).Entry : null;
        bool pending = local && cached == null && catalog != null && !InspectorHidesMedia
            && !_watcherPreviews.ContainsKey(key);
        bool MenuCurrent() => Current() && ReferenceEquals(catalog, _downloadsWatcherDetails?.Catalog);
        Uri? PostUrl(BooruPostRecord? post) => post == null ? null : BooruMediaIdentity.PostUrl(key, post.Post.PostUrl);

        ContextMenu Build(GalleryEntry? entry, bool resolving, ContextMenu? existing = null)
        {
            var extras = new ContextMenuBuilder().Named("#" + key.PostId);
            Dictionary<MediaMenuAction, Func<Task>> handlers = new();
            if (local || canPreviewRemote)
                handlers[MediaMenuAction.Open] = MediaSurfaceMenu.Action(() => OpenWatcherTile(key, origin));
            if (local)
            {
                extras.Item("watcher.show-media", Texts.T("booru.ui.result.showInMedia"),
                    () => { if (MenuCurrent()) RunDownloadsWatcherAction(target, WatcherAction.OpenOriginal, finding); },
                    availableWhen: MenuCurrent, icon: "image");
                extras.Section();
            }
            extras.Item("watcher.open-post", Texts.T("downloads.watcher.fetchPost"),
                () => { if (MenuCurrent()) RunDownloadsWatcherAction(target, WatcherAction.OpenPost, finding); },
                availableWhen: () => MenuCurrent() && CanOpenBooru, icon: "external-link");
            if (finding.State is DownloadsWatcherFindingState.Found or DownloadsWatcherFindingState.Cancelled or DownloadsWatcherFindingState.LocalUnavailable)
            {
                string label = Texts.T(finding.State == DownloadsWatcherFindingState.Found ? "downloads.watcher.details.requestOriginal" : "detail.infoRetry");
                extras.Section().Command("watch.retry-media", () => OpenActions.Start(async () =>
                {
                    if (_downloadsWatcherVisit is not { } visit || !MenuCurrent()
                        || !await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, key) || !MenuCurrent()) return;
                    var result = await target.Owner.Services.Queue.RetryOriginalAsync(key.PostId, visit.Token);
                    ShowNotification(Texts.T("notification.session"), result.Code is { } code ? BooruText.CodeText(code) : Texts.T("booru.ui.load." + result.Status),
                        result.Status == BooruLoadStatus.Queued ? Avalonia.Controls.Notifications.NotificationType.Success
                            : Avalonia.Controls.Notifications.NotificationType.Warning, operation: "media.retry");
                    OnDownloadsWatcherChanged();
                }, "media.retry"), availableWhen: MenuCurrent, label: label);
            }
            bool FileCurrent() => MenuCurrent() && !InspectorHidesMedia && WatcherFindingEvidenceAllows(key)
                && _session.AllowsLocalMediaThread(BooruMediaIdentity.Thread(key));
            if (entry != null) AddResolvedMediaActions(handlers, entry, origin, FileCurrent);
            handlers[MediaMenuAction.OpenProviderPost] = () => WithCurrentPostAsync(post =>
                PostUrl(post) is { } uri ? ExternalLauncher.OpenAsync(uri.AbsoluteUri) : Task.CompletedTask);
            handlers[MediaMenuAction.CopyProviderPost] = () => WithCurrentPostAsync(post =>
                PostUrl(post) is { } uri ? MenuClipboard.CopyAsync(this, uri.AbsoluteUri) : Task.CompletedTask);
            var media = entry != null ? MediaMenuTarget.Of(entry)
                : new MediaMenuTarget(BooruMediaIdentity.Thread(key), null, null, key.PostId, null, null, null, null);
            return MediaSurfaceMenu.Build(MediaMenuSurface.Watcher, media, MenuCurrent, handlers,
                present: entry != null && FileCurrent() && MediaFileActions.IsPresent(entry),
                hasProviderPost: PostUrl(catalog?.VisiblePost(key)) != null, extraItems: extras.ComposeItems(),
                configure: facts => (entry != null ? ResolvedMediaMenuFacts(facts, entry) : facts) with
                {
                    GalleryUsesRemotePreview = canPreviewRemote,
                    FileUnavailableReason = resolving ? Texts.T("reader.sidebar.loading") : null
                }, existingMenu: existing, showLocalRows: local);
        }

        ContextMenu menu = Build(cached, pending);
        if (pending)
        {
            var session = _session;
            MediaSurfaceMenu.ResolveWhenOpened(menu, MenuCurrent, async token =>
            {
                if (!await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, key) || !MenuCurrent()) return null;
                var policy = session.CreateLocalBooruPreviewPolicy();
                var entries = await Task.Run(() => ResolveWatcherOriginalsAsync(session, catalog!, [finding], policy, token), token);
                return entries.GetValueOrDefault(key).Entry;
            }, entry => Build(entry, resolving: false, existing: menu));
        }
        return menu;

        async Task WithCurrentPostAsync(Func<BooruPostRecord, Task> action)
        {
            if (!MenuCurrent() || !await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, key) || !MenuCurrent()
                || _downloadsWatcherDetails?.Catalog?.VisiblePost(key) is not { } post) return;
            await action(post);
        }
    }
}
