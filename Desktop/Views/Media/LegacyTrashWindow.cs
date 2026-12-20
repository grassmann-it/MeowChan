using MeowChan.Gallery;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using MeowChan.Favorites;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;
using Serilog;

namespace MeowChan.Desktop;

internal sealed partial class LegacyTrashWindow : Window, IDisposable
{
    private readonly DialogContentSize _contentSize = new();
    internal sealed record Actions(
        Func<CancellationToken, Task<IReadOnlyList<LegacyTrashEntry>>> Read,
        Func<CancellationToken, Task<IReadOnlyList<LegacyTrashEntry>>> Recover,
        Func<LegacyTrashEntry, CancellationToken, Task> Restore,
        Func<LegacyTrashEntry, TrashProtection, CancellationToken, Task> Purge,
        Func<LegacyTrashEntry, string, CancellationToken, Task<LegacyTrashReturnPreview>> PrepareReturn,
        Func<LegacyTrashReturnPreview, CancellationToken, Task> Return,
        Func<LegacyTrashEntry, CancellationToken, Task<LegacyTrashReleasePreview>> PrepareReleaseOriginal,
        Func<LegacyTrashReleasePreview, CancellationToken, Task> ReleaseOriginal,
        bool CanPurge,
        Func<LegacyTrashEntry, CancellationToken, Task<LegacyTrashConflictObservation>> InspectConflict,
        Func<IReadOnlyList<LegacyTrashEntry>, CancellationToken, Task<(IReadOnlyList<LegacyTrashEntry> Visible, int Hidden)>>? FilterVisible = null,
        MigrationActions? Migration = null, Func<MediaTrashPolicy>? ReadPolicy = null, string? PosterCacheDirectory = null,
        LocalPreviewPolicy? LocalPreview = null, Func<LegacyTrashEntry, CancellationToken, bool>? AllowsPreview = null,
        Func<IReadOnlyList<LegacyTrashEntry>, CancellationToken, Task<TrashPurgeReview>>? VerifyParked = null,
        Func<MediaLibraryEntry, CancellationToken, Task<string?>>? ReadThreadTitle = null);

    private const double MaxLargeDetailCardHeight = 280;
    private const double FallbackTwoLineRowHeight = 44;
    private const double DefaultDetailCardChromeHeight = 26;
    private const double MinCompactDetailScrollHeight = 44;
    internal static string DisplayFileName(LegacyTrashEntry entry) =>
        LegacyTrashSelection.TryReadOwner(entry, out var owner) && owner!.Entry.Name is { Length: > 0 } name
            ? name : entry.Snapshot.Original.Name;

    private readonly Actions _actions;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ListBox _entries = CreateList();
    private readonly RowDefinition _detailRow = new(new GridLength(0));
    private readonly Border _detailCard = new() { IsVisible = false, Classes = { "dialog-section-card" } };
    private readonly Grid _body;
    private readonly StackPanel _summary;
    private readonly ScrollViewer _detailScroll;
    private readonly WrapPanel _entryActions;
    private Control? _observedEntryRow;
    private Control? _observedPendingRow;
    private readonly StackPanel _details = new() { Spacing = WorkspaceMetrics.Space8 };
    private readonly Expander _recoveryDetails = new()
    {
        Name = "LegacyTrashRecoveryDetails", HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private readonly WorkspaceEmptyState _emptyState = WorkspaceEmptyState.Create("LegacyTrashEmptyState", Texts.T("legacyTrash.empty"),
        sentenceName: "LegacyTrashEmpty");
    private readonly TextBlock _usage = Line("MediaTrashUsage");
    private readonly TextBlock _sizeWarning = Line("MediaTrashSizeWarning");
    private readonly TextBlock _purgeUnavailable = Line("LegacyTrashPurgeUnavailable");
    private readonly TextBlock _status = Line("LegacyTrashStatus");
    private readonly TextBlock _error = Line("LegacyTrashError");
    private readonly Button _refresh = IconButtons.WithText(Button("LegacyTrashRefresh", "legacyTrash.refresh"), "refresh-cw");
    private readonly Button _recheck = IconButtons.WithText(Button("LegacyTrashRecheck", "legacyTrash.recheck"), "refresh-cw");
    private readonly Button _return = IconButtons.WithText(Button("LegacyTrashReturn", "legacyTrash.returnChoose"), "rotate-ccw");
    private readonly Button _release = IconButtons.WithText(Button("LegacyTrashRelease", "legacyTrash.releaseCheck"), "minus");
    private readonly Button _restore = IconButtons.WithText(Button("LegacyTrashRestore", "legacyTrash.restore"), "rotate-ccw");
    private readonly Button _purgeSelected = IconButtons.WithText(Button("MediaTrashPurgeSelected", "legacyTrash.purge"), "trash-2");
    private readonly Button _emptyBin = IconButtons.WithText(Button("LegacyTrashPurge", "legacyTrash.emptyBin"), "trash-2");
    private readonly Button _cancelRestore = Button("LegacyTrashCancelRestore", "action.cancel");
    private readonly Button _close = Button("LegacyTrashClose", "action.close");
    private IReadOnlyList<LegacyTrashEntry> _shown = [];
    private long _boundaryRevision;
    private Window? _activeConfirmation;
    [SuppressMessage("Usage", "CA2213", Justification = "RunAsync owns and disposes the linked source.")]
    private CancellationTokenSource? _operation;
    private bool _loaded, _busy, _closed, _disposed, _boundaryRefreshPending;
    private Guid? _selectionBeforeRefresh;
    private bool _restoringBatch;

    internal LegacyTrashWindow(Actions actions)
    {
        _actions = actions;
        Title = Texts.T("legacyTrash.title");
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        AutomationProperties.SetAutomationId(this, "LegacyTrashWindow");
        AutomationProperties.SetAutomationId(_entries, "LegacyTrashEntries");
        _usage.Classes.Add("muted");
        AutomationProperties.SetName(_entries, Texts.T("legacyTrash.entries"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        _entries.ItemTemplate = new FuncDataTemplate<LegacyTrashEntry>((entry, _) =>
        {
            if (entry == null) return null;
            TextBlock origin = new() { Classes = { "muted" }, TextTrimming = TextTrimming.CharacterEllipsis };
            if (actions.ReadThreadTitle is { } read && LegacyTrashSelection.TryReadOwner(entry, out var owner))
            {
                var title = new ThreadTitleSlot(origin, loaded =>
                {
                    origin.Text = DescribeListEntry(entry, loaded);
                    ToolTip.SetTip(origin, origin.Text);
                });
                title.Bind(token => read(owner!.Occurrence, token));
            }
            else origin.Text = DescribeListEntry(entry);
            return new StackPanel
            {
                Children =
                {
                    Line(text: DisplayFileName(entry)),
                    origin
                }
            };
        });

        _entries.SelectionChanged += (_, _) => RenderSelection();
        _refresh.Click += (_, _) => OpenActions.Start(() => RunAsync(RefreshAsync), "legacy-trash.refresh");
        _recheck.Click += (_, _) => OpenActions.Start(() => RunAsync(RecheckAsync), "legacy-trash.recheck");
        _return.Click += (_, _) => OpenActions.Start(() => RunAsync(ReturnConflictAsync), "legacy-trash.return");
        _release.Click += (_, _) => OpenActions.Start(() => RunAsync(ReleaseOriginalAsync), "legacy-trash.release-original");
        _restore.Click += (_, _) => StartRestore();
        _cancelRestore.Click += (_, _) => CancelRestore();
        _entries.SelectionMode = SelectionMode.Multiple;
        _emptyBin.Click += (_, _) => StartPurge(all: true);
        _purgeSelected.Click += (_, _) => StartPurge(all: false);
        _close.Click += (_, _) => Close();
        _emptyBin.Classes.Add("danger");
        _purgeSelected.Classes.Add("danger");
        _return.Classes.Add("primary");
        _recoveryDetails.Header = Texts.T("mediaTrash.technicalDetails");
        AutomationProperties.SetAutomationId(_recoveryDetails, "LegacyTrashRecoveryDetails");
        _recoveryDetails.PropertyChanged += (_, e) =>
        {
            if (e.Property != Expander.IsExpandedProperty) return;
            if (_recoveryDetails.IsExpanded && !_busy && _loaded && Selected is { } entry)
                RenderTechnicalDetails(entry);
            else
                _recoveryDetails.Content = null;
        };

        _entryActions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemSpacing = WorkspaceMetrics.Space8,
            LineSpacing = WorkspaceMetrics.Space8,
            Children = { _return, _recheck, _restore, _release, _purgeSelected, _keepPending, _parkPending }
        };
        _detailScroll = new ScrollViewer
        {
            Name = "LegacyTrashDetailScroll",
            ClipToBounds = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Spacing = WorkspaceMetrics.Space8,
                Children = { _detailHeader, _pendingHint, _recoveryDetails, _purgeUnavailable }
            }
        };
        Grid.SetRow(_entryActions, 1);
        _detailCard.Child = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = WorkspaceMetrics.Space8,
            Children = { _detailScroll, _entryActions }
        };
        Grid listHost = new() { Children = { _entries, _pending, _emptyState } };
        _summary = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _usage, _sizeWarning, _switchList } };
        Grid.SetRow(listHost, 1);
        Grid.SetRow(_detailCard, 2);
        _body = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), _detailRow },
            RowSpacing = WorkspaceMetrics.Space8,
            Children = { _summary, listHost, _detailCard }
        };
        InitializePreview();
        InitializeMigrationList();
        WatchFirstRow(_entries, pending: false);
        WatchFirstRow(_pending, pending: true);
        _body.SizeChanged += (_, _) => ArrangeDetailHeader();
        _summary.SizeChanged += (_, _) => ArrangeDetailHeader();
        _entryActions.SizeChanged += (_, _) => ArrangeDetailHeader();
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(_body), DialogFooter.Build(
            _close, [_cancelRestore], status: _status, statusAbove: true, leading: [_refresh, _emptyBin]), DialogFrame.ErrorStrip(_error),
            fillBody: true), modal: true);
        DialogEscape.Attach(this, tryCancelLocal: CancelRestore, isBusy: () => _busy);
        Opened += (_, _) =>
        {
            _close.Focus();
            OpenActions.Start(() => RunAsync(RefreshAsync, focusEntriesOnLoad: true), "legacy-trash.load");
        };
        Closing += (_, e) => { if (_busy && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true; };
        Closed += (_, _) => EndLifetime();
        if (_actions.LocalPreview is { } preview) preview.Scope.Changed += RefreshPreviewPrivacy;
        RenderSelection();
        SetMessage(_status, null);
        SetMessage(_error, null);
    }

    private LegacyTrashEntry? Selected => _showPending ? null : _entries.SelectedItem as LegacyTrashEntry;

    private static ListBox CreateList()
    {
        var list = new ListBox { Focusable = true, IsTabStop = false };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) }
        });
        return list;
    }

    private void RenderSelection()
    {
        LegacyTrashEntry? entry = Selected;
        _details.Children.Clear();
        _recoveryDetails.Content = null;
        _recoveryDetails.IsExpanded = false;
        _recoveryDetails.IsVisible = false;
        _entries.IsVisible = !_showPending && _shown.Count > 0;
        _pending.IsVisible = _showPending && _pending.ItemCount > 0;
        bool empty = _loaded && (_showPending ? _pending.ItemCount == 0 : _shown.Count == 0);
        _emptyState.IsVisible = empty;
        SetMessage(_emptyState.Sentence!, empty ? Texts.T(_showPending ? "mediaTrash.pendingEmpty" : "legacyTrash.empty") : null);
        LegacyTrashEntry[] parked = _shown.Where(row => row.Phase == LegacyTrashPhase.Parked).ToArray();
        long bytes = MediaTrashPolicy.Size(parked);
        SetMessage(_usage, !_showPending && parked.Length > 0
            ? parked.Length == 1 ? Texts.T("mediaTrash.usageOne", SizeText.Format(bytes))
                : Texts.T("mediaTrash.usage", parked.Length, SizeText.Format(bytes)) : null);
        MediaTrashPolicy? policy = _actions.ReadPolicy?.Invoke();
        SetMessage(_sizeWarning, !_showPending && policy is { } value && value.WarnsAt(bytes)
            ? Texts.T("mediaTrash.warning", SizeText.Format(bytes), SizeText.Format(value.Capacity)) : null);
        SetMessage(_purgeUnavailable, !_showPending && !_actions.CanPurge ? Texts.T("legacyTrash.purgeUnavailable") : null);
        int selectedCount = _entries.SelectedItems?.Count ?? 0;
        if (!_showPending && selectedCount > 1)
            _details.Children.Add(Line(text: Texts.T("legacyTrash.restore.selection", selectedCount)));
        else if (entry != null)
        {
            _details.Children.Add(Line(text: DisplayFileName(entry)));
            if (entry.Phase == LegacyTrashPhase.Parked)
            {
                _details.Children.Add(Value("legacyTrash.parkedAt", TimestampText.Detail(entry.DeletedAt)));
                _details.Children.Add(Value("mediaTrash.size", SizeText.Format(entry.Snapshot.Evidence.Length)));
            }
            else
            {
                if (entry.RecoveryReason != LegacyTrashRecoveryReason.None)
                    _details.Children.Add(Line(text: Texts.T("legacyTrash.reason." + entry.RecoveryReason)));
                if (!entry.CanReturn && entry.RecoveryReason != LegacyTrashRecoveryReason.Returned)
                    _details.Children.Add(Line(text: Texts.T("legacyTrash.returnUnavailable")));
            }
            _recoveryDetails.IsVisible = true;
        }
        _pendingHint.IsVisible = _showPending && _pending.SelectedItem != null;
        _detailCard.IsVisible = entry != null || _purgeUnavailable.IsVisible || _pendingHint.IsVisible;
        UpdatePreviewForSelection(entry);
        UpdateActions();
        ArrangeDetailHeader();
    }

    private void WatchFirstRow(ListBox list, bool pending)
    {
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Index != 0) return;
            ref Control? slot = ref (pending ? ref _observedPendingRow : ref _observedEntryRow);
            if (ReferenceEquals(slot, e.Container)) return;
            if (slot != null) slot.SizeChanged -= OnObservedRowSizeChanged;
            slot = e.Container;
            slot.SizeChanged += OnObservedRowSizeChanged;
            if (e.Container.Bounds.Height > 0) ArrangeDetailHeader();
        };
        list.ContainerClearing += (_, e) =>
        {
            ref Control? slot = ref (pending ? ref _observedPendingRow : ref _observedEntryRow);
            if (!ReferenceEquals(slot, e.Container)) return;
            slot.SizeChanged -= OnObservedRowSizeChanged;
            slot = null;
        };
    }

    private void OnObservedRowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0) ArrangeDetailHeader();
    }

    private bool CanFitLargeDetail(out double detailCap)
    {
        if (_body.Bounds.Height <= 0)
        {
            detailCap = double.PositiveInfinity;
            return false;
        }

        double available = AvailableLargeDetailHeight();
        double cap = Math.Min(available, MaxLargeDetailCardHeight);
        double minimum = MinimumLargeDetailCardHeight();
        if (cap < minimum)
        {
            detailCap = double.PositiveInfinity;
            return false;
        }

        detailCap = cap;
        return true;
    }

    private double AvailableLargeDetailHeight()
    {
        double listReserve = Math.Ceiling(3 * MeasureListRowHeight());
        return _body.Bounds.Height - _summary.Bounds.Height - 2 * _body.RowSpacing - listReserve;
    }

    private double MeasureListRowHeight()
    {
        ListBox list = _showPending ? _pending : _entries;
        if (list.ItemCount > 0)
        {
            if (list.ContainerFromIndex(0) is Control first && first.Bounds.Height > 0)
                return first.Bounds.Height;
            foreach (ListBoxItem item in list.GetVisualDescendants().OfType<ListBoxItem>())
                if (item.Bounds.Height > 0) return item.Bounds.Height;
        }
        return _showPending ? WorkspaceMetrics.InputHeight : FallbackTwoLineRowHeight;
    }

    private double DetailCardChromeHeight()
    {
        double chrome = _detailCard.BorderThickness.Top + _detailCard.BorderThickness.Bottom
            + _detailCard.Padding.Top + _detailCard.Padding.Bottom;
        return chrome > 0 ? chrome : DefaultDetailCardChromeHeight;
    }

    private double MeasureEntryActionsHeight()
    {
        bool anyVisible = false;
        foreach (Control child in _entryActions.Children)
        {
            if (child.IsVisible) { anyVisible = true; break; }
        }
        if (!anyVisible) return 0;
        double measured = _entryActions.Bounds.Height > 0 ? _entryActions.Bounds.Height : _entryActions.DesiredSize.Height;
        return Math.Max(WorkspaceMetrics.InputHeight, Math.Ceiling(measured));
    }

    private double MinimumLargeDetailCardHeight()
    {
        double actionsHeight = MeasureEntryActionsHeight();
        double minScroll = _detailHeader.IsVisible ? LargePreviewHeightDip : MinCompactDetailScrollHeight;
        double gap = actionsHeight > 0 ? WorkspaceMetrics.Space8 : 0;
        return DetailCardChromeHeight() + minScroll + gap + actionsHeight;
    }

    private double ComputeCompactDetailMinHeight()
    {
        if (!_detailCard.IsVisible || _body.Bounds.Height <= 0) return 0;
        double actionsHeight = MeasureEntryActionsHeight();
        double gap = actionsHeight > 0 ? WorkspaceMetrics.Space8 : 0;
        double desiredMin = DetailCardChromeHeight() + MinCompactDetailScrollHeight + gap + actionsHeight;
        double available = Math.Max(0, _body.Bounds.Height - _summary.Bounds.Height - 2 * _body.RowSpacing);
        if (desiredMin <= available / 2) return 0;
        double oneRow = Math.Ceiling(MeasureListRowHeight());
        return Math.Min(desiredMin, Math.Max(0, available - oneRow));
    }

    private void UpdateDetailRow(double largeCap)
    {
        if (!_detailCard.IsVisible)
        {
            SetDetailMetrics(new GridLength(0), minHeight: 0, cardMaxHeight: double.PositiveInfinity);
            return;
        }

        if (_largePreview)
        {
            double cap = double.IsFinite(largeCap) ? Math.Max(0, Math.Floor(largeCap)) : MaxLargeDetailCardHeight;
            SetDetailMetrics(new GridLength(cap), minHeight: 0, cardMaxHeight: cap);
            return;
        }

        SetDetailMetrics(GridLength.Star, minHeight: ComputeCompactDetailMinHeight(), cardMaxHeight: double.PositiveInfinity);
    }

    private void SetDetailMetrics(GridLength rowHeight, double minHeight, double cardMaxHeight)
    {
        if (_detailRow.Height != rowHeight) _detailRow.Height = rowHeight;
        if (Math.Abs(_detailRow.MinHeight - minHeight) > 0.5) _detailRow.MinHeight = minHeight;
        if (!double.IsPositiveInfinity(_detailRow.MaxHeight)) _detailRow.MaxHeight = double.PositiveInfinity;
        if (double.IsPositiveInfinity(cardMaxHeight))
        {
            if (!double.IsPositiveInfinity(_detailCard.MaxHeight))
                _detailCard.MaxHeight = double.PositiveInfinity;
        }
        else if (double.IsPositiveInfinity(_detailCard.MaxHeight) || Math.Abs(_detailCard.MaxHeight - cardMaxHeight) > 0.5)
        {
            _detailCard.MaxHeight = cardMaxHeight;
        }
    }

    private void UpdateActions()
    {
        LegacyTrashEntry? entry = Selected;
        _entries.IsEnabled = !_busy;
        _refresh.IsEnabled = !_busy;
        _close.IsVisible = !_restoringBatch;
        _close.IsEnabled = !_busy;
        _cancelRestore.IsVisible = _restoringBatch;
        _cancelRestore.IsEnabled = _restoringBatch && _operation?.IsCancellationRequested == false;
        _recoveryDetails.IsEnabled = !_busy && _loaded;
        int selectedCount = _entries.SelectedItems?.Count ?? 0;
        int restorableCount = SelectedParkedEntries().Count();
        _restore.IsVisible = restorableCount > 0;
        _restore.IsEnabled = !_busy && _loaded && _restore.IsVisible;
        _restore.Content = restorableCount > 1 ? Texts.T("legacyTrash.restore.selected", restorableCount) : Texts.T("legacyTrash.restore");
        _recheck.IsVisible = entry is { Phase: LegacyTrashPhase.Preparing or LegacyTrashPhase.Parking
            or LegacyTrashPhase.Restoring or LegacyTrashPhase.Purging or LegacyTrashPhase.Returning }
            or { Phase: LegacyTrashPhase.RecoveryRequired,
                RecoveryReason: LegacyTrashRecoveryReason.Displacement or LegacyTrashRecoveryReason.ReturnConflict };
        _recheck.IsEnabled = selectedCount == 1 && !_busy && _loaded && _recheck.IsVisible;
        _return.IsVisible = entry is { CanReturn: true };
        _return.IsEnabled = selectedCount == 1 && !_busy && _loaded && _return.IsVisible;
        _release.IsVisible = entry is { CanReleaseOriginal: true };
        _release.IsEnabled = selectedCount == 1 && !_busy && _loaded && _release.IsVisible;
        _purgeSelected.IsVisible = _actions.CanPurge && !_showPending
            && _entries.SelectedItems?.OfType<LegacyTrashEntry>().Any(row => row.Phase == LegacyTrashPhase.Parked) == true;
        _purgeSelected.IsEnabled = !_busy && _loaded && _purgeSelected.IsVisible;
        UpdateMigrationActions();
        _emptyBin.IsVisible = !_showPending && _actions.CanPurge;
        _emptyBin.IsEnabled = !_busy && _loaded && _emptyBin.IsVisible && _shown.Any(row => row.Phase == LegacyTrashPhase.Parked);
    }

    private void RenderTechnicalDetails(LegacyTrashEntry entry)
    {
        var technical = new StackPanel { Spacing = WorkspaceMetrics.Space8 };
        technical.Children.Add(Value("legacyTrash.originalPath", entry.OriginalPath, "LegacyTrashOriginalPath"));
        if (entry is { Phase: LegacyTrashPhase.RecoveryRequired,
                RecoveryReason: LegacyTrashRecoveryReason.ReturnConflict, DisplacedFrom: { } blocked })
        {
            var locations = new StackPanel { Spacing = 8 };
            technical.Children.Add(locations);
            void ShowLocations(LegacyTrashConflictObservation observation)
            {
                locations.Children.Clear();
                locations.Children.Add(Value(observation.Occupied ? "legacyTrash.blockedFile" : "legacyTrash.recordedReturnPath",
                    Path.Combine(blocked.AbsoluteDirectory, blocked.Name), "LegacyTrashBlockedPath"));
                AddRecordedFile(locations, entry, observation.Retained);
            }
            ShowLocations(default);
            OpenActions.Start(() => InspectConflictAsync(entry, locations, ShowLocations), "legacy-trash.inspect-conflict");
        }
        else
        {
            AddRecordedFile(technical, entry, retained: false);
        }
        technical.Children.Add(Value("legacyTrash.stagePath", Path.Combine(entry.Snapshot.Root, entry.StageName, "payload"),
            "LegacyTrashStagePath"));
        technical.Children.Add(Value("legacyTrash.identity", DescribeIdentity(entry.Snapshot.Evidence.Identity),
            "LegacyTrashFileIdentity"));
        technical.Children.Add(Value("mediaTrash.sha256", entry.Snapshot.Evidence.Sha256));
        if (!entry.References.IsDefaultOrEmpty)
            technical.Children.Add(Value("mediaTrash.references", string.Join(Environment.NewLine, entry.References)));
        if (entry.Displaced is { } displaced)
        {
            technical.Children.Add(Line(text: Texts.T("legacyTrash.candidate." + displaced.Kind)));
            if (displaced.Identity is { } identity)
                technical.Children.Add(Value("legacyTrash.candidateIdentity", DescribeIdentity(identity),
                    "LegacyTrashCandidateIdentity"));
        }
        _recoveryDetails.Content = technical;
    }

    private static void AddRecordedFile(StackPanel fields, LegacyTrashEntry entry, bool retained)
    {
        if (entry.DisplacedPath is not { } path) return;
        string label = entry.RecoveryReason == LegacyTrashRecoveryReason.Returned ? "legacyTrash.returnTarget"
            : retained ? "legacyTrash.retainedFile" : "legacyTrash.candidatePath";
        string? recordedName = entry.CanReturn ? entry.DisplacedFrom?.Name : null;
        fields.Children.Add(Value(label, path, "LegacyTrashCandidatePath", recordedName));
    }

    private async Task InspectConflictAsync(LegacyTrashEntry entry, StackPanel locations,
        Action<LegacyTrashConflictObservation> showLocations)
    {
        // SetEntries can render twice as it replaces the ItemsSource and restores the selection.
        await Task.Yield();
        if (_closed || _recoveryDetails.Content is not StackPanel technical || !technical.Children.Contains(locations)) return;
        LegacyTrashConflictObservation observation;
        try { observation = await _actions.InspectConflict(entry, _lifetime.Token); }
        catch (OperationCanceledException) when (_closed) { return; }
        catch (Exception error) when (IsOperationError(error)) { return; }
        if (!_closed && ReferenceEquals(_recoveryDetails.Content, technical) && observation != default)
            showLocations(observation);
    }

    private static string DescribeListEntry(LegacyTrashEntry entry, string? loadedTitle = null)
    {
        string origin = LegacyTrashSelection.TryReadOwner(entry, out var owner)
            ? ThreadTitlePresentation.ForEntry(owner!.Occurrence, loadedTitle) : string.Empty;
        return string.Join(" · ", origin, SizeText.Format(entry.Snapshot.Evidence.Length),
            TimestampText.Detail(entry.DeletedAt), DescribePhase(entry)).TrimStart(' ', '·');
    }

    private static string DescribePhase(LegacyTrashEntry entry) => Texts.T(entry.Phase switch
    {
        LegacyTrashPhase.Parked => "legacyTrash.parked",
        _ when entry.RecoveryReason == LegacyTrashRecoveryReason.Returned => "legacyTrash.reason.Returned",
        _ when entry.RecoveryReason == LegacyTrashRecoveryReason.ReturnConflict => "legacyTrash.reason.ReturnConflict",
        _ => "legacyTrash.interrupted"
    });

    private static string DescribeIdentity(LegacyTrashObjectId identity) => string.Join(" / ",
        new[] { identity.VolumeId, identity.FileId, identity.BirthId }.Where(value => !string.IsNullOrEmpty(value)));

    internal void RefreshContentBoundary()
    {
        if (_closed || _actions.FilterVisible == null) return;
        ++_boundaryRevision;
        _operation?.Cancel();
        if (_activeConfirmation?.IsVisible == true) _activeConfirmation.Close();
        _selectionBeforeRefresh = null;
        ClearPreview();
        SetMessage(_error, null);
        SetMessage(_status, null);
        _loaded = false;
        _shown = [];
        _entries.ItemsSource = _shown;
        SetPending([]);
        RenderSelection();
        if (_busy) { _boundaryRefreshPending = true; return; }
        OpenActions.Start(() => RunAsync(RefreshAsync), "legacy-trash.content-boundary");
    }

    private Task RefreshAsync(CancellationToken token) => ApplyEntriesAsync(_actions.Read, "mediaTrash.loading", token);

    private Task RecheckAsync(CancellationToken token) => ApplyEntriesAsync(_actions.Recover, "mediaTrash.checkingEntry", token);

    private async Task ApplyEntriesAsync(Func<CancellationToken, Task<IReadOnlyList<LegacyTrashEntry>>> read, string status, CancellationToken token)
    {
        long revision = _boundaryRevision;
        _loaded = false;
        UpdateActions();
        var visible = await ReadWithStatusAsync(status, async ct =>
        {
            var entries = await read(ct);
            return _actions.FilterVisible is { } filter ? (await filter(entries, ct)).Visible : entries;
        }, token);
        IReadOnlyList<FavoriteAssetKey> pending = [];
        if (_actions.Migration is { } migration)
        {
            try { pending = await ReadWithStatusAsync("mediaTrash.loadingPending", migration.Read, token); }
            catch (Exception error) when (IsOperationError(error))
            {
                if (revision == _boundaryRevision) ReportError(error, "mediaTrash.migrationReadFailed");
            }
        }
        if (_closed || revision != _boundaryRevision) return;
        SetPending(pending);
        Guid? previous = (_entries.SelectedItem as LegacyTrashEntry)?.Id ?? _selectionBeforeRefresh;
        _shown = visible.Where(row => row.Phase != LegacyTrashPhase.Purged).OrderByDescending(row => row.DeletedAt).ToArray();
        _loaded = true;
        _contentSize.Empty(this, _shown.Count == 0 && _pending.ItemCount == 0);
        InvalidatePreview();
        _entries.ItemsSource = _shown;
        _entries.SelectedItem = _shown.FirstOrDefault(entry => entry.Id == previous) ?? _shown.FirstOrDefault();
        _selectionBeforeRefresh = null;
        RenderSelection();
    }

    private async Task<T> ReadWithStatusAsync<T>(string message, Func<CancellationToken, Task<T>> read, CancellationToken token)
    {
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_closed && !token.IsCancellationRequested) SetMessage(_status, Texts.T(message));
        };
        timer.Start();
        try { return await read(token); }
        finally
        {
            timer.Stop();
            if (!_closed) SetMessage(_status, null);
        }
    }

    private async Task<bool> IsAllowedForActionAsync(LegacyTrashEntry entry, CancellationToken token)
    {
        if (_actions.FilterVisible is not { } filter) return true;
        long revision = _boundaryRevision;
        if ((await filter([entry], token)).Visible.Count == 1 && revision == _boundaryRevision) return true;
        await RefreshAsync(token);
        return false;
    }

    private IEnumerable<LegacyTrashEntry> SelectedParkedEntries() => _showPending
        ? []
        : (_entries.SelectedItems?.OfType<LegacyTrashEntry>() ?? []).Where(row => row.Phase == LegacyTrashPhase.Parked);

    private void StartRestore()
    {
        if (_busy || !_loaded) return;
        var entries = SelectedParkedEntries().ToArray();
        if (entries.Length == 0) return;
        long revision = _boundaryRevision;
        OpenActions.Start(() => RunAsync(token => RestoreAsync(entries, revision, token)), "legacy-trash.restore");
    }

    private bool CancelRestore()
    {
        if (!_restoringBatch || _operation == null) return false;
        _operation.Cancel();
        SetMessage(_status, Texts.T("archive.cleanup.status.canceling"));
        UpdateActions();
        return true;
    }

    private async Task RestoreAsync(LegacyTrashEntry[] entries, long revision, CancellationToken token)
    {
        if (entries.Length == 1)
        {
            var entry = entries[0];
            if (revision == _boundaryRevision && await IsAllowedForActionAsync(entry, token) && revision == _boundaryRevision)
                await MutateAndRefreshAsync(ct => _actions.Restore(entry, ct), token);
            return;
        }

        int restored = 0, failed = 0, conflicts = 0;
        Exception? firstFailure = null;
        _restoringBatch = true;
        UpdateActions();
        _cancelRestore.Focus();
        try
        {
            for (int i = 0; i < entries.Length; i++)
            {
                if (revision != _boundaryRevision) break;
                token.ThrowIfCancellationRequested();
                SetMessage(_status, Texts.T("legacyTrash.restore.progress", i + 1, entries.Length));
                var entry = entries[i];
                if (!await IsAllowedForActionAsync(entry, token) || revision != _boundaryRevision) break;
                try
                {
                    await _actions.Restore(entry, token);
                    restored++;
                }
                catch (Exception error) when (error is TimeoutException || IsOperationError(error))
                {
                    failed++;
                    if (error is LegacyTrashNameConflictException) conflicts++;
                    else firstFailure ??= error;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _restoringBatch = false;
            if (!_closed)
            {
                // Reload actual journal state even after cancellation. A rename may have committed.
                try { await MutateAndRefreshAsync(_ => Task.CompletedTask, _lifetime.Token); }
                catch (Exception error) when (error is TimeoutException || IsOperationError(error)) { firstFailure ??= error; }
                if (!_closed)
                {
                    SetMessage(_status, Texts.T(token.IsCancellationRequested ? "legacyTrash.restore.canceled" : "legacyTrash.restore.result",
                        restored, failed, entries.Length - restored - failed));
                    if (firstFailure != null) ReportError(firstFailure);
                    if (conflicts > 0)
                    {
                        string message = Texts.T("legacyTrash.restore.conflicts", conflicts);
                        SetMessage(_error, _error.IsVisible ? _error.Text + Environment.NewLine + message : message);
                    }
                }
            }
        }
    }

    private async Task ReturnConflictAsync(CancellationToken token)
    {
        long revision = _boundaryRevision;
        if (Selected is not { CanReturn: true } entry || !await IsAllowedForActionAsync(entry, token)
            || revision != _boundaryRevision) return;
        string? name = await PromptForReturnNameAsync(entry);
        if (name == null) return;
        LegacyTrashReturnPreview preview = await _actions.PrepareReturn(entry, name, token);
        if (_closed || revision != _boundaryRevision || !await ConfirmReturnAsync(preview) || revision != _boundaryRevision) return;
        await MutateAndRefreshAsync(ct => _actions.Return(preview, ct), token);
    }

    private Task<string?> PromptForReturnNameAsync(LegacyTrashEntry entry)
    {
        Window chooser = DialogWindow.Create(Texts.T("legacyTrash.returnTitle"), DialogSize.M, modal: true, heightToContent: true);
        AutomationProperties.SetAutomationId(chooser, "LegacyTrashReturnNameDialog");
        var name = new TextBox { Name = "LegacyTrashReturnName", Watermark = Texts.T("legacyTrash.returnName") };
        AutomationProperties.SetName(name, Texts.T("legacyTrash.returnName"));
        AutomationProperties.SetAutomationId(name, "LegacyTrashReturnName");
        Button cancel = Button("LegacyTrashReturnNameCancel", "action.cancel");
        Button review = Button("LegacyTrashReturnReview", "legacyTrash.returnReview");
        review.Classes.Add("primary");
        review.IsDefault = true;
        review.IsEnabled = false;
        name.TextChanged += (_, _) => review.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        var fields = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Line(text: Texts.T("legacyTrash.returnHint")),
                Value("legacyTrash.returnFolder", entry.Snapshot.Original.AbsoluteDirectory, "LegacyTrashReturnFolder"),
                name
            }
        };
        DialogWindow.Frame(chooser, DialogFrame.Build(null, DialogFrame.Body(fields), DialogFooter.Build(review, [cancel])), modal: true);
        review.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(name.Text)) chooser.Close(name.Text); };
        cancel.Click += (_, _) => chooser.Close();
        chooser.Opened += (_, _) => name.Focus();
        DialogEscape.Attach(chooser);
        return ShowConfirmationAsync<string?>(chooser);
    }

    private Task<bool> ConfirmReturnAsync(LegacyTrashReturnPreview preview)
    {
        var fields = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Value("legacyTrash.returnSource", preview.SourcePath, "LegacyTrashReturnSource"),
                Value("legacyTrash.returnTarget", preview.TargetPath, "LegacyTrashReturnTarget"),
                new Expander
                {
                    Name = "LegacyTrashReturnDetails",
                    Header = Texts.T("workview.switch.details"),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = Value("legacyTrash.returnIdentity", DescribeIdentity(preview.Evidence.Identity), "LegacyTrashReturnIdentity")
                }
            }
        };
        return ConfirmAsync("LegacyTrashReturn", "legacyTrash.returnTitle", "legacyTrash.returnTitle", fields, danger: false);
    }

    private async Task ReleaseOriginalAsync(CancellationToken token)
    {
        long revision = _boundaryRevision;
        if (Selected is not { CanReleaseOriginal: true } entry || !await IsAllowedForActionAsync(entry, token)
            || revision != _boundaryRevision) return;
        string errorKey = entry.CanReleasePreparingOriginal ? "legacyTrash.recoveryRequired" : "legacyTrash.releaseUnverified";
        LegacyTrashReleasePreview preview;
        try { preview = await _actions.PrepareReleaseOriginal(entry, token); }
        catch (LegacyTrashRecoveryRequiredException error)
        {
            ReportError(error, errorKey);
            return;
        }
        if (_closed) return;

        var fields = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Line(text: Texts.T("legacyTrash.releaseExplain")),
                Value("legacyTrash.originalPath", preview.OriginalPath, "LegacyTrashReleasePath"),
                Value("legacyTrash.returnIdentity", DescribeIdentity(preview.Evidence.Identity), "LegacyTrashReleaseIdentity")
            }
        };
        if (revision != _boundaryRevision
            || !await ConfirmAsync("LegacyTrashRelease", "legacyTrash.releaseOriginal", "legacyTrash.releaseOriginal", fields, danger: false)
            || revision != _boundaryRevision) return;
        await MutateAndRefreshAsync(ct => _actions.ReleaseOriginal(preview, ct), token, errorKey);
    }

    private void StartPurge(bool all)
    {
        if (!_loaded || _busy || _showPending || !_actions.CanPurge) return;
        var selection = all ? _shown : _entries.SelectedItems?.OfType<LegacyTrashEntry>() ?? [];
        LegacyTrashEntry[] approved = selection.Where(entry => entry.Phase == LegacyTrashPhase.Parked).ToArray();
        if (approved.Length > 0)
            OpenActions.Start(() => RunAsync(ct => PurgeAsync(all, approved, ct)), all ? "legacy-trash.empty" : "legacy-trash.purge");
    }

    private async Task PurgeAsync(bool all, LegacyTrashEntry[] approved, CancellationToken token)
    {
        long revision = _boundaryRevision;
        if (_actions.FilterVisible is { } filter)
        {
            var visible = (await filter(approved, token)).Visible.Select(row => row.Id).ToHashSet();
            approved = approved.Where(row => visible.Contains(row.Id)).ToArray();
        }
        if (revision != _boundaryRevision || approved.Length == 0) return;

        TrashPurgeReview review = _actions.VerifyParked is { } verify
            ? await ReadWithStatusAsync("mediaTrash.checkingEntry", ct => verify(approved, ct), token)
            : new(approved.Select(entry => new TrashPurgeCandidate(entry, TrashProtection.None)).ToArray());
        if (revision != _boundaryRevision) return;
        if (review.Failure != null) ReportError(review.Failure);
        if (review.Candidates.Count == 0)
        {
            await RefreshAsync(token);
            return;
        }

        var prompt = MediaTrashPrompt.Build("LegacyTrashPurgeConfirm",
            all ? Texts.T("legacyTrash.emptyBin").TrimEnd('…') : Texts.T("legacyTrash.purge"),
            !all && review.Candidates.Count == 1 ? DisplayFileName(review.Candidates[0].Entry) : null,
            review.Candidates.Select(candidate => (candidate.Entry.Snapshot.Evidence.Length, candidate.Protection, candidate.ProfileWarnings)).ToArray(),
            emptyBin: all);
        if (!await ShowConfirmationAsync<bool>(prompt.Window) || revision != _boundaryRevision) return;
        bool includeProtected = !all || prompt.Remember?.IsChecked == true;
        var targets = review.Candidates.Where(candidate => includeProtected || candidate.Protection == TrashProtection.None).ToArray();

        int purged = 0;
        Exception? failure = review.Failure;
        await MutateAndRefreshAsync(async ct =>
        {
            foreach (var candidate in targets)
            {
                ct.ThrowIfCancellationRequested();
                if (revision != _boundaryRevision) break;
                if (_actions.FilterVisible is { } recheck
                    && (await recheck([candidate.Entry], ct)).Visible.All(row => row.Id != candidate.Entry.Id))
                    continue;
                if (revision != _boundaryRevision) break;
                try
                {
                    await _actions.Purge(candidate.Entry, candidate.Protection, ct);
                    purged++;
                }
                catch (Exception error) when (IsOperationError(error))
                {
                    if (failure == null || error is LegacyTrashRefusal && failure is not LegacyTrashRefusal)
                        failure = error;
                    break;
                }
            }
        }, token);
        if (revision != _boundaryRevision) return;
        if (failure != null) ReportError(failure);
        if (purged != targets.Length || review.Candidates.Count != approved.Length)
            SetMessage(_status, Texts.T("mediaTrash.purgePartial", purged, targets.Length + approved.Length - review.Candidates.Count));
        else if (purged > 0)
            SetMessage(_status, Texts.T("mediaTrash.purged", purged));
    }

    private Task<bool> ConfirmAsync(string id, string titleKey, string actionKey, Control body, bool danger)
    {
        Window prompt = DialogWindow.Create(Texts.T(titleKey), DialogSize.M, modal: true, heightToContent: !danger);
        AutomationProperties.SetAutomationId(prompt, id + "Confirm");
        Button cancel = Button(id + "Cancel", "action.cancel");
        Button confirm = Button(id + "Accept", actionKey);
        confirm.Classes.Add(danger ? "danger" : "primary");
        DialogWindow.Frame(prompt, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(confirm, [cancel])), modal: true);
        confirm.Click += (_, _) => prompt.Close(true);
        cancel.Click += (_, _) => prompt.Close(false);
        prompt.Opened += (_, _) => cancel.Focus();
        DialogEscape.Attach(prompt, close: () => prompt.Close(false));
        return ShowConfirmationAsync<bool>(prompt);
    }

    private async Task<T> ShowConfirmationAsync<T>(Window prompt)
    {
        _activeConfirmation = prompt;
        try { return await prompt.ShowDialog<T>(this); }
        finally { _activeConfirmation = null; }
    }

    private async Task MutateAndRefreshAsync(Func<CancellationToken, Task> execute, CancellationToken token, string? recoveryErrorKey = null)
    {
        try { await execute(token); }
        catch (Exception error) when (IsOperationError(error))
        {
            ReportError(error, recoveryErrorKey);
        }

        // Even a refused operation can have advanced the journal to an interrupted state.
        // Disable stale actions until the new records have actually been read.
        _loaded = false;
        _selectionBeforeRefresh = (_entries.SelectedItem as LegacyTrashEntry)?.Id;
        _shown = [];
        _entries.ItemsSource = _shown;
        RenderSelection();
        await RefreshAsync(token);
    }

    private async Task RunAsync(Func<CancellationToken, Task> execute, bool focusEntriesOnLoad = false)
    {
        if (_busy || _closed) return;
        var previousFocus = FocusManager?.GetFocusedElement() as Control;
        bool listHadFocus = previousFocus == _entries || previousFocus == _pending
            || previousFocus?.FindAncestorOfType<ListBox>() is { } list && (list == _entries || list == _pending);
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        _busy = true;
        SetMessage(_error, null);
        SetMessage(_status, null);
        UpdateActions();
        CancellationToken token = operation.Token;
        try
        {
            await DrainPreviewReadAsync(token);
            await execute(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is TimeoutException || IsOperationError(error)) { ReportError(error); }
        finally
        {
            _operation = null;
            bool refreshPending = _boundaryRefreshPending;
            _boundaryRefreshPending = false;
            _busy = false;
            if (!_closed)
            {
                UpdateActions();
                ResumePreviewIfNeeded();
                if (focusEntriesOnLoad || listHadFocus)
                    FocusEntries();
                if (FocusManager?.GetFocusedElement() == null)
                {
                    if (previousFocus is not { IsVisible: true, IsEffectivelyEnabled: true } || !previousFocus.Focus())
                        _close.Focus();
                }
                if (refreshPending && _actions.FilterVisible != null)
                    OpenActions.Start(() => RunAsync(RefreshAsync), "legacy-trash.content-boundary");
            }
        }
    }

    private void FocusEntries()
    {
        ListBox list = _showPending ? _pending : _entries;
        if (list is not { IsVisible: true, IsEffectivelyEnabled: true } || list.SelectedItem is not { } selected) return;
        list.ScrollIntoView(selected);
        if (list.ContainerFromItem(selected) is Control container && container.Focus()) return;
        if (list.Focus())
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && !_busy && list.IsFocused
                    && list.SelectedItem is { } current && list.ContainerFromItem(current) is Control row)
                    row.Focus();
            }, DispatcherPriority.Loaded);
    }

    private static bool IsOperationError(Exception error) =>
        DesktopSessionHost.IsMediaTrashError(error) || error is ArgumentException;

    private void ReportError(Exception error, string? recoveryErrorKey = null)
    {
        if (_closed) return;
        Log.Warning("Legacy recycle bin command failed ({FailureType})", error.GetType().Name);
        SetMessage(_error, error is LegacyTrashRefusal refusal ? refusal.LocalizedMessage : Texts.T(error switch
        {
            LegacyTrashReturnNameException => "legacyTrash.returnInvalidName",
            LegacyTrashNameConflictException => "legacyTrash.nameConflict",
            LegacyTrashRecoveryRequiredException => recoveryErrorKey ?? "legacyTrash.recoveryRequired",
            MediaTrashCapacityException => "mediaTrash.capacity",
            LegacyTrashVolumeException => "mediaTrash.differentVolume",
            _ when DesktopSessionHost.IsMediaTrashFileBusy(error) => "mediaTrash.fileBusy",
            _ => recoveryErrorKey ?? "legacyTrash.failed"
        }));
    }

    private static Button Button(string id, string key)
    {
        var button = new Button { Name = id, Content = Texts.T(key) };
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    private static TextBlock Line(string? name = null, string? text = null) =>
        new() { Name = name, Text = text, TextWrapping = TextWrapping.Wrap };

    private static void SetMessage(TextBlock block, string? text)
    {
        block.Text = text;
        block.IsVisible = !string.IsNullOrEmpty(text);
    }

    private static Control Value(string labelKey, string text, string? name = null, string? fileName = null)
    {
        var value = new SelectableTextBlock { Name = name, Text = text, TextWrapping = TextWrapping.Wrap, Focusable = true };
        AutomationProperties.SetName(value, Texts.T(labelKey));
        if (name != null) AutomationProperties.SetAutomationId(value, name);
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(Line(text: Texts.T(labelKey)));
        if (fileName != null)
            field.Children.Add(new TextBlock { Name = "LegacyTrashRetainedName", Text = fileName,
                TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
        field.Children.Add(value);
        return field;
    }

    private void EndLifetime()
    {
        if (_closed) return;
        _closed = true;
        if (_observedEntryRow != null) { _observedEntryRow.SizeChanged -= OnObservedRowSizeChanged; _observedEntryRow = null; }
        if (_observedPendingRow != null) { _observedPendingRow.SizeChanged -= OnObservedRowSizeChanged; _observedPendingRow = null; }
        if (_actions.LocalPreview is { } preview) preview.Scope.Changed -= RefreshPreviewPrivacy;
        DisposePreview();
        _lifetime.Cancel();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EndLifetime();
        _lifetime.Dispose();
    }
}
