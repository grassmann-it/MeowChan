using System;
using System.Collections.Generic;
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
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;
using Serilog;

namespace MeowChan.Desktop;

internal sealed partial class LegacyTrashWindow : Window, IDisposable
{
    internal sealed record Actions(
        Func<CancellationToken, Task<IReadOnlyList<LegacyTrashEntry>>> Read,
        Func<CancellationToken, Task<IReadOnlyList<LegacyTrashEntry>>> Recover,
        Func<LegacyTrashEntry, CancellationToken, Task> Restore,
        Func<LegacyTrashEntry, CancellationToken, Task> Purge,
        Func<LegacyTrashEntry, string, CancellationToken, Task<LegacyTrashReturnPreview>> PrepareReturn,
        Func<LegacyTrashReturnPreview, CancellationToken, Task> Return,
        Func<LegacyTrashEntry, CancellationToken, Task<LegacyTrashReleasePreview>> PrepareReleaseOriginal,
        Func<LegacyTrashReleasePreview, CancellationToken, Task> ReleaseOriginal,
        bool CanPurge,
        Func<LegacyTrashEntry, CancellationToken, Task<LegacyTrashConflictObservation>> InspectConflict,
        Func<IReadOnlyList<LegacyTrashEntry>, CancellationToken, Task<(IReadOnlyList<LegacyTrashEntry> Visible, int Hidden)>>? FilterVisible = null,
        MigrationActions? Migration = null, Func<MediaTrashPolicy>? ReadPolicy = null, string? PosterCacheDirectory = null,
        LocalPreviewPolicy? LocalPreview = null, Func<LegacyTrashEntry, CancellationToken, bool>? AllowsPreview = null);

    private readonly Actions _actions;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ListBox _entries = new() { MinHeight = 96, Focusable = true, IsTabStop = false };
    private readonly Border _detailCard = new() { IsVisible = false, Classes = { "dialog-section-card" } };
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
    private readonly Button _return = Button("LegacyTrashReturn", "legacyTrash.returnChoose");
    private readonly Button _release = IconButtons.WithText(Button("LegacyTrashRelease", "legacyTrash.releaseCheck"), "minus");
    private readonly Button _restore = IconButtons.WithText(Button("LegacyTrashRestore", "legacyTrash.restore"), "rotate-ccw");
    private readonly Button _purgeSelected = Button("MediaTrashPurgeSelected", "legacyTrash.purge");
    private readonly Button _emptyBin = Button("LegacyTrashPurge", "legacyTrash.emptyBin");
    private readonly Button _close = Button("LegacyTrashClose", "action.close");
    private IReadOnlyList<LegacyTrashEntry> _shown = [];
    private long _boundaryRevision;
    private Window? _activeConfirmation;
    private bool _loaded, _busy, _closed, _disposed, _boundaryRefreshPending;
    private Guid? _selectionBeforeRefresh;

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
        ScrollViewer.SetHorizontalScrollBarVisibility(_entries, ScrollBarVisibility.Disabled);
        _entries.ItemTemplate = new FuncDataTemplate<LegacyTrashEntry>((entry, _) =>
        {
            if (entry == null) return null;
            TextBlock name = new() { Text = entry.Snapshot.Original.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(name, entry.Snapshot.Original.Name);
            return new StackPanel
            {
                Children =
                {
                    name,
                    new TextBlock { Text = DescribeListEntry(entry), Classes = { "muted" }, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            };
        });

        _entries.SelectionChanged += (_, _) => RenderSelection();
        _refresh.Click += (_, _) => OpenActions.Start(() => RunAsync(RefreshAsync), "legacy-trash.refresh");
        _recheck.Click += (_, _) => OpenActions.Start(() => RunAsync(RecheckAsync), "legacy-trash.recheck");
        _return.Click += (_, _) => OpenActions.Start(() => RunAsync(ReturnConflictAsync), "legacy-trash.return");
        _release.Click += (_, _) => OpenActions.Start(() => RunAsync(ReleaseOriginalAsync), "legacy-trash.release-original");
        _restore.Click += (_, _) => OpenActions.Start(() => RunAsync(RestoreAsync), "legacy-trash.restore");
        _emptyBin.Click += (_, _) => OpenActions.Start(() => RunAsync(ct => PurgeAsync(all: true, ct)), "legacy-trash.empty");
        _purgeSelected.Click += (_, _) => OpenActions.Start(() => RunAsync(ct => PurgeAsync(all: false, ct)), "legacy-trash.purge");
        _close.Click += (_, _) => Close();
        _emptyBin.Classes.Add("danger");
        _purgeSelected.Classes.Add("danger");
        _return.Classes.Add("primary");
        _recoveryDetails.Header = Texts.T("workview.switch.details");
        AutomationProperties.SetAutomationId(_recoveryDetails, "LegacyTrashRecoveryDetails");

        var entryActions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = WorkspaceMetrics.Space8,
            LineSpacing = WorkspaceMetrics.Space8,
            Children = { _return, _recheck, _restore, _release, _purgeSelected }
        };
        // The entry list takes all the room that is left and grows with the window; the details and the actions of the
        // selected entry stand below it on one quiet card (no list that shrinks when an entry is selected).
        InitializePreview();
        _detailCard.Child = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space12,
            Children = { _detailHeader, entryActions, _recoveryDetails, _purgeUnavailable }
        };
        Grid listHost = new() { Children = { _entries, _emptyState } };
        Grid.SetRow(listHost, 1);
        Grid.SetRow(_detailCard, 2);
        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space12,
            Children = { new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { _usage, _sizeWarning, BuildMigrationPanel() } }, listHost, _detailCard }
        };
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(
            _close, status: _status, statusAbove: true, leading: [_refresh, _emptyBin]), DialogFrame.ErrorStrip(_error),
            fillBody: true), modal: true);
        DialogEscape.Attach(this, isBusy: () => _busy);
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

    private LegacyTrashEntry? Selected => _entries.SelectedItem as LegacyTrashEntry;

    private void RenderSelection()
    {
        LegacyTrashEntry? entry = Selected;
        _details.Children.Clear();
        _recoveryDetails.Content = null;
        _recoveryDetails.IsExpanded = false;
        _recoveryDetails.IsVisible = false;
        _entries.IsVisible = _shown.Count > 0;
        bool empty = _loaded && _shown.Count == 0 && _pending.ItemCount == 0;
        _emptyState.IsVisible = empty;
        SetMessage(_emptyState.Sentence!, empty ? Texts.T("legacyTrash.empty") : null);
        long bytes = MediaTrashPolicy.Size(_shown);
        SetMessage(_usage, _loaded && _shown.Count > 0
            ? Texts.T("mediaTrash.usage", _shown.Count, SizeText.Format(bytes)) : null);
        MediaTrashPolicy? policy = _actions.ReadPolicy?.Invoke();
        SetMessage(_sizeWarning, _loaded && policy is { } value && value.WarnsAt(bytes)
            ? Texts.T("mediaTrash.warning", SizeText.Format(bytes), SizeText.Format(value.Capacity)) : null);
        SetMessage(_purgeUnavailable, !_actions.CanPurge && _shown.Count > 0 ? Texts.T("legacyTrash.purgeUnavailable") : null);
        if (entry != null)
        {
            if (entry.Phase == LegacyTrashPhase.Parked)
            {
                _details.Children.Add(Value("legacyTrash.originalPath", entry.OriginalPath, "LegacyTrashOriginalPath"));
                _details.Children.Add(Value("legacyTrash.parkedAt", TimestampText.Detail(entry.DeletedAt)));
                _details.Children.Add(Value("mediaTrash.size", SizeText.Format(entry.Snapshot.Evidence.Length)));
            }
            else
                RenderRecoveryDetails(entry);
        }
        _detailCard.IsVisible = entry != null || _purgeUnavailable.IsVisible;
        UpdatePreviewForSelection(entry);
        UpdateActions();
    }

    private void UpdateActions()
    {
        LegacyTrashEntry? entry = Selected;
        _entries.IsEnabled = !_busy;
        _refresh.IsEnabled = !_busy;
        _close.IsEnabled = !_busy;
        _restore.IsVisible = entry?.Phase == LegacyTrashPhase.Parked;
        _restore.IsEnabled = !_busy && entry?.Phase == LegacyTrashPhase.Parked;
        _recheck.IsVisible = entry is { Phase: LegacyTrashPhase.Preparing or LegacyTrashPhase.Parking
            or LegacyTrashPhase.Restoring or LegacyTrashPhase.Purging or LegacyTrashPhase.Returning }
            or { Phase: LegacyTrashPhase.RecoveryRequired,
                RecoveryReason: LegacyTrashRecoveryReason.Displacement or LegacyTrashRecoveryReason.ReturnConflict };
        _recheck.IsEnabled = !_busy && _recheck.IsVisible;
        _return.IsVisible = entry is { CanReturn: true };
        _return.IsEnabled = !_busy;
        _release.IsVisible = entry is { CanReleaseOriginal: true };
        _release.IsEnabled = !_busy && _release.IsVisible;
        _purgeSelected.IsVisible = _actions.CanPurge && entry?.Phase == LegacyTrashPhase.Parked;
        _purgeSelected.IsEnabled = !_busy && _purgeSelected.IsVisible;
        UpdateMigrationActions();
        _emptyBin.IsVisible = _actions.CanPurge;
        _emptyBin.IsEnabled = !_busy && _shown.Any(row => row.Phase == LegacyTrashPhase.Parked);
    }

    private void RenderRecoveryDetails(LegacyTrashEntry entry)
    {
        if (entry.RecoveryReason != LegacyTrashRecoveryReason.None)
            _details.Children.Add(Line(text: Texts.T("legacyTrash.reason." + entry.RecoveryReason)));

        bool hasConflictLocation = entry is { Phase: LegacyTrashPhase.RecoveryRequired,
            RecoveryReason: LegacyTrashRecoveryReason.ReturnConflict, DisplacedFrom: not null };
        if (hasConflictLocation && entry.DisplacedFrom is { } blocked)
        {
            var locations = new StackPanel { Spacing = 8 };
            _details.Children.Add(locations);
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
            _details.Children.Add(Value("legacyTrash.originalPath", entry.OriginalPath, "LegacyTrashOriginalPath"));
            AddRecordedFile(_details, entry, retained: false);
        }
        if (!entry.CanReturn && entry.RecoveryReason != LegacyTrashRecoveryReason.Returned)
            _details.Children.Add(Line(text: Texts.T("legacyTrash.returnUnavailable")));

        var technical = new StackPanel { Spacing = 8 };
        technical.Children.Add(Value("legacyTrash.parkedAt", TimestampText.Detail(entry.DeletedAt)));
        if (hasConflictLocation)
            technical.Children.Add(Value("legacyTrash.originalPath", entry.OriginalPath, "LegacyTrashOriginalPath"));
        technical.Children.Add(Value("legacyTrash.stagePath", Path.Combine(entry.Snapshot.Root, entry.StageName, "payload"),
            "LegacyTrashStagePath"));
        technical.Children.Add(Value("legacyTrash.identity", DescribeIdentity(entry.Snapshot.Evidence.Identity),
            "LegacyTrashFileIdentity"));
        if (entry.Displaced is { } displaced)
        {
            technical.Children.Add(Line(text: Texts.T("legacyTrash.candidate." + displaced.Kind)));
            if (displaced.Identity is { } identity)
                technical.Children.Add(Value("legacyTrash.candidateIdentity", DescribeIdentity(identity),
                    "LegacyTrashCandidateIdentity"));
        }
        _recoveryDetails.Content = technical;
        _recoveryDetails.IsVisible = true;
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
        if (_closed || !_details.Children.Contains(locations)) return;
        LegacyTrashConflictObservation observation;
        try { observation = await _actions.InspectConflict(entry, _lifetime.Token); }
        catch (OperationCanceledException) when (_closed) { return; }
        catch (Exception error) when (IsOperationError(error)) { return; }
        if (!_closed && _details.Children.Contains(locations) && observation != default)
            showLocations(observation);
    }

    private static string DescribeListEntry(LegacyTrashEntry entry)
    {
        string origin = LegacyTrashSelection.TryReadOwner(entry, out var owner)
            ? owner!.Occurrence.ThreadTitle : string.Empty;
        if (string.IsNullOrWhiteSpace(origin)) origin = entry.Snapshot.Original.AbsoluteDirectory;
        return string.Join(" · ", origin, SizeText.Format(entry.Snapshot.Evidence.Length),
            TimestampText.Detail(entry.DeletedAt), DescribePhase(entry));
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
        _activeConfirmation?.Close();
        _loaded = false;
        _shown = [];
        _entries.ItemsSource = _shown;
        SetPending([]);
        RenderSelection();
        if (_busy) { _boundaryRefreshPending = true; return; }
        OpenActions.Start(() => RunAsync(RefreshAsync), "legacy-trash.content-boundary");
    }

    private Task RefreshAsync(CancellationToken token) => ApplyEntriesAsync(_actions.Read, token);

    private Task RecheckAsync(CancellationToken token) => ApplyEntriesAsync(_actions.Recover, token);

    private async Task ApplyEntriesAsync(Func<CancellationToken, Task<IReadOnlyList<LegacyTrashEntry>>> read, CancellationToken token)
    {
        long revision = _boundaryRevision;
        var entries = await read(token);
        var visible = _actions.FilterVisible is { } filter ? (await filter(entries, token)).Visible : entries;
        IReadOnlyList<FavoriteAssetKey> pending = [];
        if (_actions.Migration is { } migration)
        {
            try { pending = await migration.Read(token); }
            catch (Exception error) when (IsOperationError(error))
            {
                if (revision == _boundaryRevision) ReportError(error, "mediaTrash.migrationReadFailed");
            }
        }
        if (_closed || revision != _boundaryRevision) return;
        SetPending(pending);
        Guid? previous = Selected?.Id ?? _selectionBeforeRefresh;
        _shown = visible.OrderByDescending(row => row.DeletedAt).ToArray();
        _loaded = true;
        InvalidatePreview();
        _entries.ItemsSource = _shown;
        _entries.SelectedItem = _shown.FirstOrDefault(entry => entry.Id == previous) ?? _shown.FirstOrDefault();
        _selectionBeforeRefresh = null;
        RenderSelection();
    }

    private async Task<bool> IsAllowedForActionAsync(LegacyTrashEntry entry, CancellationToken token)
    {
        if (_actions.FilterVisible is not { } filter) return true;
        long revision = _boundaryRevision;
        if ((await filter([entry], token)).Visible.Count == 1 && revision == _boundaryRevision) return true;
        await RefreshAsync(token);
        return false;
    }

    private async Task RestoreAsync(CancellationToken token)
    {
        long revision = _boundaryRevision;
        if (Selected is not { Phase: LegacyTrashPhase.Parked } entry || !await IsAllowedForActionAsync(entry, token)
            || revision != _boundaryRevision) return;
        var prompt = DialogPrompt.Build(Texts.T("legacyTrash.restore"), Texts.T("legacyTrash.restoreConfirm", entry.OriginalPath),
            Texts.T("legacyTrash.restore"), Texts.T("action.cancel"), danger: false, automationId: "LegacyTrashRestoreConfirm");
        if (!await ShowConfirmationAsync<bool>(prompt.Window) || revision != _boundaryRevision) return;
        await MutateAndRefreshAsync(ct => _actions.Restore(entry, ct), token);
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
            Margin = new Thickness(16, 0, 16, 16),
            Children =
            {
                Line(text: Texts.T("legacyTrash.returnHint")),
                Value("legacyTrash.returnFolder", entry.Snapshot.Original.AbsoluteDirectory, "LegacyTrashReturnFolder"),
                name
            }
        };
        DialogWindow.Frame(chooser, DialogFrame.Build(null, fields, DialogFooter.Build(review, [cancel])), modal: true);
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
            Margin = new Thickness(16, 0, 16, 16),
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
        LegacyTrashReleasePreview preview;
        try { preview = await _actions.PrepareReleaseOriginal(entry, token); }
        catch (LegacyTrashRecoveryRequiredException error)
        {
            ReportError(error, "legacyTrash.releaseUnverified");
            return;
        }
        if (_closed) return;

        var fields = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(16, 0, 16, 16),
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
        await MutateAndRefreshAsync(ct => _actions.ReleaseOriginal(preview, ct), token, "legacyTrash.releaseUnverified");
    }

    private async Task PurgeAsync(bool all, CancellationToken token)
    {
        if (!_actions.CanPurge) return;
        long revision = _boundaryRevision;
        LegacyTrashEntry[] approved = all ? _shown.Where(entry => entry.Phase == LegacyTrashPhase.Parked).ToArray()
            : Selected is { Phase: LegacyTrashPhase.Parked } selected ? [selected] : [];
        if (_actions.FilterVisible is { } filter && approved.Length > 0)
        {
            var allowed = (await filter(approved, token)).Visible;
            if (allowed.Count != approved.Length) await RefreshAsync(token);
            approved = allowed.ToArray();
        }
        if (approved.Length == 0 || revision != _boundaryRevision) return;
        string title = all ? "legacyTrash.emptyBin" : "legacyTrash.purge";
        if (!await ConfirmPurgeAsync("LegacyTrashPurge", title, approved, final: false) || revision != _boundaryRevision) return;
        if (_actions.FilterVisible is { } recheckPreview
            && (await recheckPreview(approved, token)).Hidden > 0)
        {
            await RefreshAsync(token);
            return;
        }
        if (revision != _boundaryRevision ||
            !await ConfirmPurgeAsync("MediaTrashFinal", title, approved, final: true) || revision != _boundaryRevision) return;
        await MutateAndRefreshAsync(async ct =>
        {
            LegacyTrashEntry[] allowed = approved;
            if (_actions.FilterVisible is { } recheck && allowed.Length > 0)
                allowed = (await recheck(allowed, ct)).Visible.ToArray();
            Exception? firstFailure = null;
            foreach (LegacyTrashEntry entry in allowed)
            {
                if (revision != _boundaryRevision) break;
                try { await _actions.Purge(entry, ct); }
                catch (Exception error) when (IsOperationError(error)) { firstFailure ??= error; }
            }
            if (firstFailure != null) ReportError(firstFailure);
        }, token);
    }

    private Task<bool> ConfirmPurgeAsync(string id, string title, IReadOnlyList<LegacyTrashEntry> approved, bool final)
    {
        var review = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space12,
            Children =
            {
                Line(text: Texts.T("mediaTrash.purgeReview", approved.Count, SizeText.Format(MediaTrashPolicy.Size(approved))))
            }
        };
        var paths = new SelectableTextBlock
        {
            Name = "LegacyTrashPurgePaths", Focusable = true, TextWrapping = TextWrapping.Wrap,
            Text = string.Join(Environment.NewLine, approved.Select(entry => entry.OriginalPath))
        };
        review.Children.Add(new ScrollViewer { MaxHeight = 220, Content = paths });
        CheckBox? consent = final ? new CheckBox { Name = "MediaTrashPurgeConsent", Content = Texts.T("mediaTrash.purgeConsent") } : null;
        if (consent != null) review.Children.Add(consent);
        return ConfirmAsync(id, title, final ? "legacyTrash.purge" : "mediaTrash.continue", review, danger: final, consent: consent);
    }

    private Task<bool> ConfirmAsync(string id, string titleKey, string actionKey, Control body, bool danger, CheckBox? consent = null)
    {
        Window prompt = DialogWindow.Create(Texts.T(titleKey), DialogSize.M, modal: true, heightToContent: !danger);
        AutomationProperties.SetAutomationId(prompt, id + "Confirm");
        Button cancel = Button(id + "Cancel", "action.cancel");
        Button confirm = Button(id + "Accept", actionKey);
        confirm.Classes.Add(danger ? "danger" : "primary");
        DialogWindow.Frame(prompt, DialogFrame.Build(null, body, DialogFooter.Build(confirm, [cancel])), modal: true);
        if (consent != null)
        {
            confirm.IsEnabled = false;
            consent.IsCheckedChanged += (_, _) => confirm.IsEnabled = consent.IsChecked == true;
        }
        confirm.Click += (_, _) => { if (confirm.IsEnabled) prompt.Close(true); };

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
        _selectionBeforeRefresh = Selected?.Id;
        _shown = [];
        _entries.ItemsSource = _shown;
        RenderSelection();
        await RefreshAsync(token);
    }

    private async Task RunAsync(Func<CancellationToken, Task> execute, bool focusEntriesOnLoad = false)
    {
        if (_busy || _closed) return;
        var previousFocus = FocusManager?.GetFocusedElement() as Control;
        _busy = true;
        SetMessage(_error, null);
        SetMessage(_status, Texts.T("legacyTrash.working"));
        UpdateActions();
        CancellationToken token = _lifetime.Token;
        try
        {
            await DrainPreviewReadAsync(token);
            await execute(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is TimeoutException || IsOperationError(error)) { ReportError(error); }
        finally
        {
            bool refreshPending = _boundaryRefreshPending;
            _boundaryRefreshPending = false;
            _busy = false;
            if (!_closed)
            {
                SetMessage(_status, null);
                UpdateActions();
                ResumePreviewIfNeeded();
                if (focusEntriesOnLoad)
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
        if (_shown.Count == 0 || _entries is not { IsVisible: true, IsEffectivelyEnabled: true }) return;
        if (Selected is { } selected && _entries.ContainerFromItem(selected) is Control container && container.Focus()) return;
        if (_entries.Focus())
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && !_busy && _entries.IsFocused
                    && Selected is { } current && _entries.ContainerFromItem(current) is Control row)
                    row.Focus();
            }, DispatcherPriority.Loaded);
    }

    private static bool IsOperationError(Exception error) =>
        DesktopSessionHost.IsMediaTrashError(error) || error is ArgumentException;

    private void ReportError(Exception error, string? recoveryErrorKey = null)
    {
        if (_closed) return;
        Log.Warning("Legacy recycle bin command failed ({FailureType})", error.GetType().Name);
        SetMessage(_error, Texts.T(error switch
        {
            LegacyTrashReturnNameException => "legacyTrash.returnInvalidName",
            LegacyTrashNameConflictException => "legacyTrash.nameConflict",
            LegacyTrashRecoveryRequiredException => recoveryErrorKey ?? "legacyTrash.recoveryRequired",
            MediaTrashCapacityException => "mediaTrash.capacity",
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
