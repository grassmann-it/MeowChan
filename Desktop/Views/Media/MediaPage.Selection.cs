using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// The actions take a snapshot of the selected tiles in view order when invoked.
public sealed partial class MediaPage
{
    // The row trades secondary actions for overflow as the center narrows. A trailing fixed group holds the selection status and Clear.
    private readonly ReservedTextBlock _selectionText = new()
    {
        Name = "MediaSelectionStatus", Classes = { "tnum" }, Padding = new Thickness(WorkspaceMetrics.Space8, 0), IsHitTestVisible = false,
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _selectionReason = new() { Name = "MediaSelectionReason", Classes = { "muted" }, IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(WorkspaceMetrics.Space8, 0, 0, 0) };
    private readonly StackPanel _selectionActions = new() { Name = "MediaSelectionActions", Orientation = Orientation.Horizontal, Spacing = ToolbarGap };
    private readonly Grid _selectionRow = new() { Name = "MediaSelectionRow", ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = ToolbarGap, IsVisible = false };
    private readonly Grid _selectionEnd = new()
    {
        Name = "MediaSelectionEnd", ColumnDefinitions = new("Auto,1,Auto"), VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button _selTag = new() { Name = "MediaSelectionTag" };
    private readonly Button _selGallery = new() { Name = "MediaSelectionGallery" };
    private readonly Button _selSimilar = new() { Name = "MediaSelectionFindSimilar" };
    private readonly Button _selExport = new() { Name = "MediaSelectionExport" };
    private readonly Button _selContactSheet = new() { Name = "MediaSelectionContactSheet" };
    private readonly Button _selInvert = new() { Name = "MediaSelectionInvert" };
    private readonly Button _selClear = new() { Name = "MediaSelectionClear" };
    private readonly TextBlock _clearLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _selectionNote = new() { Name = "MediaSelectionNote", TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Classes = { "muted" } };
    private MediaSelectionTagDialog? _selectionTag;
    private bool _restoring;
    private bool _selectionBusy;
    private bool _selectionShown;
    private IReadOnlyList<MediaLibraryTile>? _selectionReserveTiles;
    private bool _selectionHasNotSavedTiles;
    private int _selectionReserveSample = -1;
    private string? _selectionReserveLanguage;
    private IReadOnlyList<string>? _selectionReserveTexts;

    /// <summary>Own-tag access for the "tag together" dialog; null disables that action.</summary>
    internal MediaSelectionTagServices? TagServices { get; set; }
    /// <summary>Shows the export dialog for the frozen originals, the number of tiles that had none to offer and the label of what is exported.</summary>
    internal Func<IReadOnlyList<FavoriteExportAsset>, int, string, Task>? ExportOriginals { get; set; }
    internal Window? SelectionTagWindow => _selectionTag;
    private QuickTagPopover? _selectionTagPopover;
    /// <summary>The quick tag popover of the selection while it is open ("Advanced…" in it opens <see cref="SelectionTagWindow"/>).</summary>
    internal QuickTagPopover? SelectionTagPopover => _selectionTagPopover;
    /// <summary>Hashes the unhashed folder source files among the given entries (a user action) and returns their entries with digest.</summary>
    internal Func<IReadOnlyList<MediaLibraryEntry>, CancellationToken, Task<IReadOnlyDictionary<MediaLibraryEntry, MediaLibraryEntry>>>? HashFolderFilesAsync { get; set; }

    /// <summary>The selected tiles in page order. Selected tiles are always among the shown ones.</summary>
    internal IReadOnlyList<MediaLibraryTile> SelectedTiles => MediaLibrarySelection.Pick(_tiles, _grid.Selection.SelectedIndexes);

    private StackPanel? _selectionBar;
    private DeferredLayoutUpdate? _selectionMount;

    private StackPanel BuildSelectionBar()
    {
        AutomationProperties.SetLiveSetting(_selectionText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_selectionReason, AutomationLiveSetting.Polite);
        // The action row exists only while something is selected: the counter and the actions share one line (the how-to is the tag action's tooltip).
        // It is as high as the summary line it replaces (Workspace.Size.Control, 32), so the grid does not move when the selection starts or ends.
        _selectionRow[!Layoutable.MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput);
        _selectionText.FontWeight = FontWeight.SemiBold;
        BuildSelectionEnd();
        foreach (Button button in SelectionTools().Append(_selMore))
        {
            button[!Layoutable.MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput);
            button.VerticalAlignment = VerticalAlignment.Center;
        }
        _selectionActions.Children.AddRange(SelectionTools());
        _selectionActions.Children.Add(_selMore);
        Avalonia.Controls.Grid.SetColumn(_selectionReason, 1);
        Avalonia.Controls.Grid.SetColumn(_selectionEnd, 2);
        _selectionRow.Children.AddRange([_selectionActions, _selectionReason, _selectionEnd]);
        _selectionRow.SizeChanged += (_, e) => { if (e.WidthChanged) QueueSelectionFit(); };
        _selectionEnd.SizeChanged += (_, e) => { if (e.WidthChanged) QueueSelectionFit(); };
        // The displaced command owns a return path only while focus stays on More.
        _selMore.LostFocus += (_, _) => _selectionOverflowFocus = null;
        CommandBindings.ShowIconBeforeText(_selQueue, CommandCatalog.Get("media.queue.add").Icon);
        CommandBindings.ShowIconBeforeText(_selGallery, CommandCatalog.Get("gallery.open").Icon);
        CommandBindings.ShowIconBeforeText(_selTrash, "trash-2");
        CommandBindings.EnsureIconBeforeText(_selSimilar, CommandCatalog.Get(PhotoSimilarityMenu.CommandId).Icon);
        ToolTip.SetShowOnDisabled(_selSimilar, true);
        AutomationProperties.SetAutomationId(_selSimilar, _selSimilar.Name);
        CommandBindings.ObservePresentation(_selSimilar, UpdateSelectionSimilarPresentation);
        CommandBindings.EnsureIconBeforeText(_selExport, CommandCatalog.Get("media.export-original").Icon);
        CommandBindings.EnsureIconBeforeText(_selContactSheet, "grid"); // not the icon of Export beside it
        ToolTip.SetShowOnDisabled(_selContactSheet, true);
        CommandBindings.EnsureIconBeforeText(_selAddToAlbum, "plus");
        CommandBindings.EnsureIconBeforeText(_checkCollection, "search");
        CommandBindings.EnsureIconBeforeText(_selCopyTable, "copy");
        CommandBindings.EnsureIconBeforeText(_selInvert, CommandCatalog.Get("media.select-invert").Icon);

        _selTag.Click += async (_, _) => await TagSelectionAsync();
        _selGallery.Click += (_, _) => OpenActions.Start(OpenSelectionGalleryAsync, "media.selection.gallery");
        _selSimilar.Click += (_, _) => TryFindSimilarOnSelection(explain: true, method: NavigationMethod.Pointer);
        WireSelectionCompare();
        _selCopyTable.Click += (_, _) => OpenActions.Start(CopySelectionTableAsync, "media.selection.copyTable");
        _selInvert.Click += (_, _) => InvertSelection();
        _selExport.Click += async (_, _) => await ExportSelectionAsync();
        _selContactSheet.Click += (_, _) => OpenActions.Start(ExportContactSheetAsync, "media.selection.contactSheet");
        _selClear.Click += (_, _) => ClearSelection();
        CommandBindings.ObservePresentation(_selTag, () => { if (!_lifetime.IsCancellationRequested) UpdateSelectionBar(); });
        return new StackPanel { Spacing = 2, Children = { _selectionRow, BuildQueueAsk() } };
    }

    private void BuildSelectionEnd()
    {
        AutomationProperties.SetControlTypeOverride(_selectionEnd, AutomationControlType.Group);
        _selClear.Classes.Add("bar-flat");
        _selClear.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
            Children = { WorkspaceIcons.Create(WorkspaceIcons.CloseSmall), _clearLabel }
        };
        Border divider = new()
        {
            Margin = new Thickness(0, WorkspaceMetrics.Space8), IsHitTestVisible = false,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.DividerStrong")
        };
        // The frame is drawn over both parts, so it leaves the 32 DIP button height and hit area intact.
        Border frame = new()
        {
            Name = "MediaSelectionEndFrame", BorderThickness = new Thickness(1), IsHitTestVisible = false,
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.DividerStrong"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
        };
        Avalonia.Controls.Grid.SetColumn(divider, 1);
        Avalonia.Controls.Grid.SetColumn(_selClear, 2);
        Avalonia.Controls.Grid.SetColumnSpan(frame, 3);
        _selectionEnd.Children.AddRange([_selectionText, divider, _selClear, frame]);
    }

    private void LocalizeSelection()
    {
        if (_selectionBar != null) LocalizeSelectionActions();
        LocalizeExportAll();
        UpdateSelectionBar();
    }

    private void LocalizeSelectionActions()
    {
        _selCopyTable.Content = Texts.T("media.selection.copyTable");
        AutomationProperties.SetName(_selCopyTable, (string)_selCopyTable.Content);
        _selExport.Content = Texts.T("media.selection.export");
        _selContactSheet.Content = Texts.T("media.selection.contactSheet");
        AutomationProperties.SetName(_selContactSheet, (string)_selContactSheet.Content);
        string invertLabel = CommandCatalog.Label("media.select-invert");
        _selInvert.Content = invertLabel;
        AutomationProperties.SetName(_selInvert, invertLabel);
        AutomationProperties.SetName(_selectionEnd, Texts.T("media.selection.exportScope"));
        LocalizeSelectionSimilar();
        LocalizeSelectionCompare();
        ApplyClearLabel();
        LocalizeQueue();
    }

    internal void ClearSelection()
    {
        _selectAllStamp = -1;
        _grid.Selection.Clear();
    }

    internal void InvertSelection()
    {
        int total = _tiles.Count;
        if (total == 0 || _presentPending || _lifetime.IsCancellationRequested) return;
        _selectAllStamp = -1;
        bool[] selected = new bool[total];
        foreach (int index in _grid.Selection.SelectedIndexes)
            if (index >= 0 && index < total) selected[index] = true;
        _grid.Selection.BeginBatchUpdate();
        try
        {
            _grid.Selection.Clear();
            int start = -1;
            for (int index = 0; index < total; index++)
            {
                if (!selected[index])
                {
                    if (start < 0) start = index;
                }
                else if (start >= 0)
                {
                    SelectRange(start, index - 1);
                    start = -1;
                }
            }
            if (start >= 0) SelectRange(start, total - 1);
        }
        finally
        {
            _grid.Selection.EndBatchUpdate();
        }

        void SelectRange(int first, int last)
        {
            if (first == last) _grid.Selection.Select(first);
            else _grid.Selection.SelectRange(first, last);
        }
    }

    internal void RefreshSelectionBarForSettings()
    {
        if (!_lifetime.IsCancellationRequested) UpdateSelectionBar();
    }

    // Escape (fixed) ends the focus mode, then dismisses the "export all" question, then clears (the panel's level is OnPanelEscape); media.select-all (Ctrl/Cmd+A by default) selects every shown tile; clicks and Shift/Ctrl ranges are the ListBox's own.
    private bool OnSelectionKey(KeyEventArgs e)
    {
        if (DismissStampOnEscape(e) || DismissQueueOnEscape(e)) return true;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // The levels in order (MediaFocusMode.Escape): the focus mode, a pending "export all" question, the selection (the grid has the focus, not the panel).
            int selectionCount = _selectAllStamp == _selectionStamp ? Math.Max(1, _grid.Selection.Count) : _grid.Selection.Count;
            switch (MediaFocusMode.Escape(_focusMode, panelFocused: false, _exportAllAsk.IsVisible, selectionCount))
            {
                case MediaEscapeStep.ExitFocus: SetFocusMode(false); break;
                case MediaEscapeStep.DismissExportAll: DismissExportAllAsk(); break;
                case MediaEscapeStep.ClearSelection: ClearSelection(); break;
                default: return false;
            }
            e.Handled = true;
            return true;
        }
        if (CommandBindings.Matches(e, "media.select-all") && _tiles.Count > 0)
        {
            _grid.Selection.SelectAll();
            e.Handled = true;
            return true;
        }
        if (CommandBindings.Matches(e, "media.select-invert") && _tiles.Count > 0)
        {
            InvertSelection();
            e.Handled = true;
            return true;
        }
        return false;
    }

    // The confirmation buttons and overflow anchors are outside the grid's keyboard route.
    private void OnPageEscape(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        if (DismissStampOnEscape(e) || DismissQueueOnEscape(e) || OnFocusEscape(e) || OnPanelEscape(e)) return;
        if (!_exportAllAsk.IsVisible) return;

        DismissExportAllAsk();
        e.Handled = true;
    }

    private bool DismissQueueOnEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !_queueAsk.IsVisible) return false;
        DismissQueueAsk();
        e.Handled = true;
        return true;
    }

    private void FocusBulkActionOrigin(bool fromSelection = false)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (fromSelection && ((_selQueue.IsEffectivelyVisible && _selQueue.Focus(NavigationMethod.Tab))
            || (_selMore.IsEffectivelyVisible && _selMore.Focus(NavigationMethod.Tab)))) return;
        if (_more.IsEffectivelyVisible && _more.Focus(NavigationMethod.Tab)) return;
        FocusGrid();
    }

    // Escape in the media panel goes back to the grid after the focus-mode step.
    private bool OnPanelEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !_panelShown
            || (_panel?.IsKeyboardFocusWithin != true && !_panelHandle.IsFocused)) return false;
        if (MediaFocusMode.Escape(_focusMode, panelFocused: true, _exportAllAsk.IsVisible, _grid.Selection.Count) != MediaEscapeStep.ReturnToGrid) return false;
        FocusGrid();
        e.Handled = true;
        return true;
    }

    // Ctrl+A during a presentation selects the next published list. Selecting all stale rows first
    // leaves a large selection for the grid to reconcile when its source is replaced.
    private void OnSelectAllWhilePresenting(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !_presentPending || _tiles.Count == 0 || !CommandBindings.Matches(e, "media.select-all")) return;
        _selectAllStamp = _selectionStamp;
        e.Handled = true;
    }

    private void UpdateSelectionBar()
    {
        _panel?.ColorLabelEditor?.Refresh();
        // The status line needs the selection count, unsaved count and total saved size in one pass over the selected positions
        // (no tile list is built, which for a selected library of 200,000 tiles would be copied and sorted on every update).
        int count = _grid.Selection.Count;
        UpdateMediaHeaderContext();
        if (count > 0 && _selectionBar == null)
        {
            if (_deferSetup)
            {
                (_selectionMount ??= new(() =>
                {
                    if (_lifetime.IsCancellationRequested || _grid.Selection.Count == 0) return;
                    EnsureSelectionBar();
                    // Measure and fit the actions after the hidden row has acquired its styles.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_lifetime.IsCancellationRequested) UpdateSelectionBar();
                    }, DispatcherPriority.Background);
                })).Request();
            }
            else EnsureSelectionBar();
        }
        if (_selectionBar == null)
        {
            UpdateExportAll();
            UpdateFolderVersionNote(count);
            UpdateMediaStampBar(0);
            RefreshWorkView();
            return;
        }
        (int notSaved, long savedBytes) = count == 0 ? (0, 0L) : SummarizeSelection();
        bool building = IndexActionsBlocked;
        string? reason = count == 0 ? Texts.T("media.selection.reason.none") : building ? Texts.T("media.selection.reason.building") : null;
        bool hasSelection = count > 0;
        bool rowFocused = _selectionRow.IsKeyboardFocusWithin;
        if (!hasSelection) CloseSelectionMenu();
        _selectionRow.IsVisible = hasSelection;
        if (!hasSelection && rowFocused) FocusGrid();
        if (hasSelection != _selectionShown)
        {
            // The actions take the place of the summary line (or give it back): MediaPage.Layout.cs decides which rows show.
            _selectionShown = hasSelection;
            ApplyLayoutPlan(updateBody: _panelAtBottom || _focusMode);
        }
        int sample = CounterReserveSample(_tiles.Count);
        bool hasNotSavedTiles = notSaved > 0 || HasNotSavedTilesInView();
        _selectionText.ReserveText = SelectionCounterReserveText(_tiles.Count);
        _selectionText.ReserveTexts = hasNotSavedTiles ? SelectionNotSavedReserveTextsFor(sample) : null;
        _selectionText.Text = FormatSelectionStatus(count, notSaved, savedBytes);
        ToolTip.SetTip(_selectionText, _selectionText.Text);
        string tagCommand = count == 1 ? "media.tags.edit" : "tagging.tag-together";
        string tagLabel = CommandCatalog.Label(tagCommand);
        string tagIcon = CommandCatalog.Get(tagCommand).Icon;
        if (IconButtons.KeyOf(_selTag) != tagIcon)
            CommandBindings.ShowIconBeforeText(_selTag, tagIcon, opensMenu: true);
        string galleryLabel = Texts.T(count == 1 ? "media.selection.openGallery" : "media.selection.gallery");
        _selTag.Content = tagLabel;
        _selGallery.Content = galleryLabel;
        AutomationProperties.SetName(_selTag, tagLabel);
        AutomationProperties.SetName(_selGallery, galleryLabel);
        // After the last action, never before the actions: they keep their place whether the index is being built or not. The full sentence is the
        // tooltip of the (possibly cut) reason and the accessible description of the disabled actions (SetAction).
        string? buildingReason = count > 0 && building ? Texts.T("media.selection.reason.building") : null;
        _selectionReason.Text = buildingReason;
        _selectionReason.IsVisible = buildingReason != null;
        ToolTip.SetTip(_selectionReason, buildingReason);
        reason ??= _selectionBusy ? Texts.T("media.selection.reason.busy") : null;
        bool ready = reason == null && !_lifetime.IsCancellationRequested;
        string? tagReason = reason ?? (HasField(MediaFilterField.Person) && !MatchProjectionReady
            ? Texts.T("media.selection.reason.building") : null);
        SetAction(_selTag, ready && tagReason == null && TagServices != null, tagReason, TagServices != null,
            count == 1 ? "media.selection.editTags.hint" : "media.selection.tag.hint", PlatformKeyNames.MediaSelectionHowTo(), "media.tags.edit");
        UpdateQueueActions(ready, reason);
        SetAction(_selGallery, ready && OpenGallery != null, reason, OpenGallery != null, count == 1 ? "media.selection.openGallery" : "media.selection.gallery.hint");
        string? trashReason = reason ?? (_moveTrash != null && !SelectedTiles.All(tile => LegacyTrashSelection.CanOffer(tile.Entry))
            ? Texts.T("media.selection.reason.unavailable") : null);
        SetAction(_selTrash, ready && trashReason == null && _moveTrash != null, trashReason, _moveTrash != null, "mediaTrash.moveHint");
        SetAction(_selExport, ready && ExportOriginals != null, reason, ExportOriginals != null, "media.selection.export.hint");
        UpdateSelectionSimilar(count, ready, reason);
        UpdateSelectionCompare(count, ready, reason);
        int maxTiles = ContactSheetMaxTiles;
        string? sheetReason = reason ?? (count > maxTiles
            ? Texts.T("media.selection.contactSheet.limit", maxTiles)
            : ContactSheetSaveOwner == null ? Texts.T("media.selection.contactSheet.noSavePicker") : null);
        SetAction(_selContactSheet, ready && sheetReason == null, sheetReason, true, "media.selection.contactSheet.hint");
        string? copyReason = reason ?? (!MatchProjectionReady ? Texts.T("media.selection.reason.building") : null);
        SetAction(_selCopyTable, ready && copyReason == null, copyReason, true, "media.selection.copyTable");
        SetAction(_selInvert, ready && _tiles.Count > 0, reason, true, "media.selection.invert.hint", command: "media.select-invert");
        _selClear.IsEnabled = count > 0;
        UpdateExportAll();
        UpdateFolderVersionNote(count);
        UpdateMediaStampBar(notSaved);
        RefreshWorkView();
    }

    /// <summary>Reserve room for the grouped count without shifting actions as a selection grows.</summary>
    internal static int CounterReserveSample(int shownTiles)
    {
        int sample = 8;
        for (int remaining = shownTiles; remaining >= 10; remaining /= 10)
            sample = sample > int.MaxValue / 10 ? int.MaxValue : sample * 10 + 8;
        return sample;
    }

    /// <summary>Localized unsaved-selection status variants to reserve alongside the plain count when the view can select unsaved tiles.</summary>
    internal static IReadOnlyList<string> SelectionNotSavedReserveTexts(int sample)
    {
        string digits = GroupCount(sample);
        return
        [
            Texts.T("media.selection.oneNotSaved", GroupCount(1)),
            Texts.T("media.selection.countNotSaved", digits, digits) + " · " + SizeText.Format(SelectionReserveBytes)
        ];
    }

    private IReadOnlyList<string> SelectionNotSavedReserveTextsFor(int sample)
    {
        string language = Texts.Language;
        if (_selectionReserveTexts != null && _selectionReserveSample == sample && _selectionReserveLanguage == language)
            return _selectionReserveTexts;
        _selectionReserveSample = sample;
        _selectionReserveLanguage = language;
        return _selectionReserveTexts = SelectionNotSavedReserveTexts(sample);
    }

    private bool HasNotSavedTilesInView()
    {
        if (ReferenceEquals(_selectionReserveTiles, _tiles)) return _selectionHasNotSavedTiles;
        _selectionReserveTiles = _tiles;
        if (_tiles.Count == 0) return _selectionHasNotSavedTiles = false;
        if (PresentPositions.Length > 0) return _selectionHasNotSavedTiles = PresentPositions.Length < _tiles.Count;
        if (_shownMissing > 0) return _selectionHasNotSavedTiles = true;
        for (int i = 0; i < _tiles.Count; i++)
            if (_tiles[i].Entry.Presence != MediaLibraryPresence.Present) return _selectionHasNotSavedTiles = true;
        return _selectionHasNotSavedTiles = false;
    }

    private void ApplyClearLabel()
    {
        string full = Texts.T("media.selection.clear");
        _clearLabel.Text = Texts.T("media.selection.clear.short");
        AutomationProperties.SetName(_selClear, full);
        ToolTip.SetTip(_selClear, full);
    }

    /// <summary>Reserve room for the grouped count and size without shifting actions as a selection grows.</summary>
    private const long SelectionReserveBytes = 999L * 1024 * 1024 + 900 * 1024;

    internal static string SelectionCounterReserveText(int shownTiles) =>
        MediaLibraryCatalog.SelectionCount(CounterReserveSample(shownTiles)) + " · " + SizeText.Format(SelectionReserveBytes);

    internal static string FormatSelectionStatus(int count, int notSaved, long savedBytes)
    {
        if (count <= 0) return string.Empty;
        string baseText = notSaved > 0
            ? count == 1 ? Texts.T("media.selection.oneNotSaved", GroupCount(count))
                : Texts.T("media.selection.countNotSaved", GroupCount(count), GroupCount(notSaved))
            : MediaLibraryCatalog.SelectionCount(count);
        return savedBytes > 0 ? baseText + " · " + SizeText.Format(savedBytes) : baseText;
    }

    private (int NotSaved, long SavedBytes) SummarizeSelection()
    {
        int notSaved = 0, shown = _tiles.Count;
        long savedBytes = 0;
        foreach (int index in _grid.Selection.SelectedIndexes)
        {
            if (index < 0 || index >= shown) continue;
            MediaLibraryEntry entry = _tiles[index].Entry;
            if (entry.Presence != MediaLibraryPresence.Present) notSaved++;
            else if (entry.Length is > 0 and long length) savedBytes += length;
        }
        return (notSaved, savedBytes);
    }

    /// <summary>Selects the given positions (ascending as <see cref="MediaLibrarySelection.Restore"/> gives them) as ranges, not one by one.</summary>
    private void SelectIndexes(IReadOnlyList<int> indexes)
    {
        int at = 0;
        while (at < indexes.Count)
        {
            int start = indexes[at], end = start;
            for (at++; at < indexes.Count && indexes[at] == end + 1; at++) end = indexes[at];
            if (start == end) _grid.Selection.Select(start); else _grid.Selection.SelectRange(start, end);
        }
    }

    // A disabled action says why in its tooltip and accessible description.
    // The enabled tip may carry a second line (how to select), which is never part of a reason.
    private static void SetAction(Button button, bool enabled, string? reason, bool available, string hintKey, string? moreHint = null,
        string? command = null)
    {
        button.IsEnabled = enabled;
        string hint = enabled ? Texts.T(hintKey) + (moreHint == null ? string.Empty : "\n" + moreHint)
            : reason ?? (available ? string.Empty : Texts.T("media.selection.reason.unavailable"));
        button.Tag = enabled ? null : hint;
        if (command != null && CommandCatalog.ShortcutTooltipDisplay(command, "media") is { } shortcut)
            hint = hint.Length > 0 ? hint + " · " + shortcut : shortcut;
        ToolTip.SetTip(button, hint.Length == 0 ? null : hint);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetHelpText(button, hint);
    }

    private void LocalizeSelectionSimilar()
    {
        string label = CommandCatalog.Label(PhotoSimilarityMenu.CommandId);
        _selSimilar.Content = label;
        AutomationProperties.SetName(_selSimilar, label);
    }

    private void UpdateSelectionSimilarPresentation()
    {
        LocalizeSelectionSimilar();
        int count = _grid.Selection.Count;
        string? reason = count == 0 ? Texts.T("media.selection.reason.none") : IndexActionsBlocked ? Texts.T("media.selection.reason.building") : null;
        UpdateSelectionSimilar(count, reason == null && !_selectionBusy && !_lifetime.IsCancellationRequested, reason);
    }

    private void UpdateSelectionSimilar(int count, bool ready, string? reason)
    {
        (bool available, string? similarReason) = SelectedRow is { } row
            ? PhotoSimilarityMenu.Evaluate(row.Entry, count > 1, FindSimilarPhotosRequested != null)
            : (false, MediaMenuReasons.Unavailable);
        bool enabled = ready && available;
        string? blocked = reason ?? (available ? null : similarReason);
        _selSimilar.IsEnabled = enabled;
        string tip = CommandBindings.Tooltip(PhotoSimilarityMenu.CommandId, enabled ? null : blocked, keyContext: "media");
        ToolTip.SetTip(_selSimilar, tip);
        AutomationProperties.SetHelpText(_selSimilar, tip);
    }

    internal bool CanFindSimilarByShortcut
    {
        get
        {
            if (_lifetime.IsCancellationRequested || IndexActionsBlocked || FindSimilarPhotosRequested == null) return false;
            if (_panel is { IsKeyboardFocusWithin: true } && _panelShown && _panelRow is { } panelRow)
                return PhotoSimilarityMenu.Evaluate(panelRow.Entry, several: false, wired: true).Available;
            return _grid.Selection.Count == 1 && SelectedRow is { } row
                && PhotoSimilarityMenu.Evaluate(row.Entry, several: false, wired: true).Available;
        }
    }

    internal void TryFindSimilarByShortcut()
    {
        if (_panel is { IsKeyboardFocusWithin: true } && _panelShown && _panelRow is { } panelRow)
            TryFindSimilarOnEntry(panelRow.Entry, several: false, explain: true);
        else TryFindSimilarOnSelection(explain: true);
    }

    private void TryFindSimilarOnSelection(bool explain, NavigationMethod method = NavigationMethod.Tab)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (IndexActionsBlocked) { if (explain) ShowSelectionNote(Texts.T("media.selection.reason.building")); return; }
        if (_grid.Selection.Count == 0 || SelectedRow is not { } row)
        {
            if (explain) ShowSelectionNote(MediaMenuReasons.Unavailable);
            return;
        }
        TryFindSimilarOnEntry(row.Entry, several: _grid.Selection.Count > 1, explain, method);
    }

    private void TryFindSimilarOnEntry(MediaLibraryEntry entry, bool several, bool explain, NavigationMethod method = NavigationMethod.Tab)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (IndexActionsBlocked) { if (explain) ShowSelectionNote(Texts.T("media.selection.reason.building")); return; }
        (bool available, string? reason) = PhotoSimilarityMenu.Evaluate(entry, several, FindSimilarPhotosRequested != null);
        if (available)
        {
            Action? restoreFocus = SelectedRow is { } row && row.Entry == entry
                ? CaptureFindSimilarTileFocus(row, method)
                : null;
            FindSimilarPhotosRequested?.Invoke(entry, restoreFocus);
        }
        else if (explain && !string.IsNullOrWhiteSpace(reason)) ShowSelectionNote(reason);
    }

    // KB-06: unavailable batch shortcuts must acknowledge the selection instead of consuming a key silently.
    private void ExplainSelectionUnavailable()
    {
        if (_grid.Selection.Count > 1 && !_lifetime.IsCancellationRequested)
            ShowSelectionNote(IndexActionsBlocked ? Texts.T("media.selection.reason.building") : MediaMenuReasons.Unavailable);
    }

    private void ShowSelectionNote(string? text)
    {
        _selectionNote.Text = text;
        _selectionNote.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>Opens the gallery with exactly the selected tiles in page order, one file per tile (the file the tile shows).</summary>
    internal Task OpenSelectionGalleryAsync() => OpenSelectionGalleryAtAsync(null);

    // A focused tile opens the same selection, but starts at that tile, not index zero.
    private async Task OpenSelectionGalleryAtAsync(MediaLibraryEntry? focused)
    {
        if (!_selGallery.IsEnabled || OpenGallery == null) { ExplainSelectionUnavailable(); return; }
        (IReadOnlyList<MediaLibraryEntry> entries, int notSaved) = MediaLibrarySelection.GalleryEntries(SelectedTiles);
        ShowSelectionNote(notSaved == 0 ? null : entries.Count == 0 ? Texts.T("media.selection.note.noneSaved")
            : Texts.Count("media.selection.note.galleryPartial", entries.Count, entries.Count, notSaved));
        if (entries.Count == 0) return;
        int start = focused == null ? 0 : entries.ToList().FindIndex(entry => ReferenceEquals(entry, focused));
        // Never substitute the first file for an unavailable focused medium.
        if (start < 0) { ShowSelectionNote(MediaMenuReasons.NotSaved); return; }
        _ = PausePanelVideo();
        await (OpenSelectionGallery ?? OpenGallery)(entries, start);
    }

    /// <summary>Exports the originals of the selection: one per tile, never one per duplicate.</summary>
    internal async Task ExportSelectionAsync()
    {
        if (!_selExport.IsEnabled || ExportOriginals == null) { ExplainSelectionUnavailable(); return; }
        await ExportTilesAsync(SelectedTiles, Texts.T("media.selection.exportScope"));
    }

    // The one export path of the page, for the selection and for "export all": the frozen tiles become the export plan, the plan goes to the dialog.
    private async Task ExportTilesAsync(IReadOnlyList<MediaLibraryTile> tiles, string scope, int? preparing = null)
    {
        if (ExportOriginals is not { } export) return;
        Control? origin = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        DismissExportAllAsk();
        _selectionBusy = true;
        UpdateSelectionBar();
        if (preparing is { } count) ShowSelectionNote(Texts.Count("media.exportAll.preparing", count, count.ToString("N0", Texts.Culture)));
        try
        {
            // Reading the manifests is IO and a large plan is a long loop: neither belongs on the UI thread. The plan holds no controls.
            MediaLibraryExportPlan plan = await Task.Run(() => MediaLibraryExport.BuildAsync(tiles, _openManifest, _lifetime), _lifetime);
            ShowSelectionNote(plan.Unavailable == 0 ? null : Texts.Count("viewer.favorites.unavailable", plan.Unavailable));
            await export(plan.Assets, plan.Unavailable, scope);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            ShowSelectionNote(Texts.T("media.selection.note.exportFailed"));
        }
        finally
        {
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested)
            {
                UpdateSelectionBar();
                if (origin != null && !OwnedWindowOpen()) RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen());
            }
        }
    }

    /// <summary>
    /// Opens the common tag command for one file, or the unchanged "Tag together" editor for multiple tiles.
    /// </summary>
    internal async Task TagSelectionAsync(Control? anchor = null, QuickTagInitialFocus initialFocus = QuickTagInitialFocus.TagInput)
    {
        if (!_selTag.IsEnabled || TagServices is not { } services) { ExplainSelectionUnavailable(); return; }
        if (_grid.Selection.Count == 1 && SelectedRow is { } row)
        {
            if (!row.Tile.IsGroup && _panel is { IsEffectivelyVisible: true } panel && PanelOccurrenceIsCurrent(row)
                && panel.CanExposeStageSections)
            {
                await panel.EditTagsFromShortcutAsync();
                return;
            }
            long query = _queryVersion, boundary = _stampBoundaryVersion, selection = _selectionStamp;
            bool Current() => SingleTagScopeIsCurrent(query, boundary) && selection == _selectionStamp
                && SamePanelTagTarget(row.Entry, SelectedRow?.Entry);
            await OpenRateAndTagAsync(row.Entry, row, anchor ?? (_selTag.IsEffectivelyVisible ? _selTag : _grid), Current, initialFocus);
            return;
        }
        await OpenSelectionTagPopoverAsync(SelectedTagTiles(), anchor, initialFocus, services);
    }

    // The raster keeps the complete duplicate group; a person-filtered selection edits only the matching occurrences.
    private IReadOnlyList<MediaLibraryTile> SelectedTagTiles() => HasField(MediaFilterField.Person)
        ? SelectedTiles.Select(MatchingTagTile).ToArray() : SelectedTiles;

    private MediaLibraryTile MatchingTagTile(MediaLibraryTile tile) => _passingTagOccurrences is { } passing && tile.IsGroup
        ? tile with { Occurrences = tile.Occurrences.Where(passing.Contains).ToArray() } : tile;

    private bool SingleTagScopeIsCurrent(long query, long boundary) =>
        !_lifetime.IsCancellationRequested && IsEffectivelyVisible && !IndexActionsBlocked
        && !(_presentPending && !_presentPendingKeepsView) && query == _queryVersion && boundary == _stampBoundaryVersion;

    // User selection changes advance the stamp. Replacing and restoring rows during a data refresh does not.
    internal Func<bool> CaptureMediaPersonScope(bool trackSelection = true)
    {
        long query = _queryVersion, boundary = _stampBoundaryVersion, selection = _selectionStamp;
        return () => !_lifetime.IsCancellationRequested && IsEffectivelyVisible && query == _queryVersion
            && boundary == _stampBoundaryVersion && (!trackSelection || selection == _selectionStamp);
    }

    internal Func<bool> CaptureGalleryScope(bool fromAlbum)
    {
        Func<bool> scope = CaptureMediaPersonScope(trackSelection: !fromAlbum);
        return () => scope() && !IndexActionsBlocked && (fromAlbum || !MatchProjectionPending && FilterError == null);
    }

    private static MediaSelectionTagServices GuardTagWrites(MediaSelectionTagServices services, Func<bool> current, CancellationToken scopeToken)
    {
        async Task<T> WriteAsync<T>(CancellationToken token, Func<CancellationToken, Task<T>> write)
        {
            if (!current()) throw new OperationCanceledException();
            if (!scopeToken.CanBeCanceled) return await write(token);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, scopeToken);
            return await write(linked.Token);
        }
        return services with
        {
            DefineAndSetMany = (name, subjects, revision, token) => WriteAsync(token, ct => services.DefineAndSetMany(name, subjects, revision, ct)),
            SetMany = (tag, subjects, assigned, revision, token) => WriteAsync(token, ct => services.SetMany(tag, subjects, assigned, revision, ct)),
            AddEntry = services.AddEntry is { } add
                ? (names, subjects, revision, allowed, token) => WriteAsync(token,
                    ct => add(names, subjects, revision, () => current() && allowed(), ct)) : null,
            UndoEntry = services.UndoEntry is { } undo
                ? (entry, allowed, token) => WriteAsync(token, ct => undo(entry, () => current() && allowed(), ct)) : null
        };
    }

    private static MediaSelectionTagSession NewSelectionTagSession(IReadOnlyList<MediaLibraryTile> tiles, MediaSelectionTagServices services) =>
        new(MediaLibraryTagging.Candidates(tiles), services);

    private async Task OpenSelectionTagPopoverAsync(IReadOnlyList<MediaLibraryTile> tiles, Control? anchor,
        QuickTagInitialFocus initialFocus, MediaSelectionTagServices services, string? scopeLabel = null,
        Func<bool>? singleCurrent = null, int singleIndex = -1, CancellationToken sidebarToken = default,
        CancellationToken matchQuery = default, MediaLibraryEntry? colorLabelTarget = null, Func<bool>? colorLabelCurrent = null,
        bool showColorLabelOccurrence = false)
    {
        if (tiles.Count == 0 || _selectionBusy) return;
        long boundary = _stampBoundaryVersion, selection = _selectionStamp;
        bool matches = matchQuery.CanBeCanceled;
        Func<bool> personScope = CaptureMediaPersonScope(trackSelection: !matches && !sidebarToken.CanBeCanceled);
        bool PersonCurrent() => personScope() && (!sidebarToken.CanBeCanceled || singleCurrent?.Invoke() == true);
        bool MatchQueryCurrent() => !matchQuery.IsCancellationRequested && !_lifetime.IsCancellationRequested
            && IsEffectivelyVisible && boundary == _stampBoundaryVersion;
        if (matches && !MatchQueryCurrent()) return;
        static IEnumerable<MediaTagSubject> TagSubjects(IReadOnlyList<MediaLibraryTile> scope) =>
            MediaLibraryTagging.Candidates(scope).Select(candidate => candidate.Subject).OfType<MediaTagSubject>();
        HashSet<MediaTagSubject>? subjects = matches ? TagSubjects(tiles).ToHashSet() : null;
        MediaLibraryTile[] verified = _taggableTiles;
        bool soundFilterActive = SoundFilterActive;
        bool MatchesCurrent()
        {
            // Text edits cancel matchQuery synchronously. A writer can recheck the projection without
            // reading the text box or walking the UI's mutable filter terms under the profile lease.
            if (!MatchQueryCurrent() || !MatchProjectionReadyForQuery(soundFilterActive)) return false;
            MediaLibraryTile[] projection = Volatile.Read(ref _taggableTiles);
            if (!ReferenceEquals(Volatile.Read(ref verified), projection))
            {
                if (!subjects!.SetEquals(TagSubjects(projection))) return false;
                Volatile.Write(ref verified, projection);
            }
            return MatchQueryCurrent();
        }
        bool confirmStamp = false;
        static bool Usable(Control? control) => control != null && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible;
        Control host = Usable(anchor) ? anchor! : Usable(_selTag) ? _selTag : scopeLabel == null && Usable(_selMore) ? _selMore : _grid;
        if (singleCurrent != null)
            services = GuardTagWrites(services, () => singleCurrent() && (sidebarToken.CanBeCanceled || selection == _selectionStamp), sidebarToken);
        using CancellationTokenSource writeLifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, matchQuery);
        MediaSelectionTagSession session = NewSelectionTagSession(tiles,
            matches ? GuardTagWrites(services, MatchesCurrent, writeLifetime.Token) : services);
        MediaLibraryTileRow? lead = SelectedRow;
        TagContext context = singleCurrent != null
            ? QuickTagPopoverContext.ContextOf(tiles[0].Entry, _shown, singleIndex)
            : QuickTagPopoverContext.ContextOf(lead?.Entry ?? tiles[0].Entry, _shown, lead?.Index ?? -1, selection: true);
        // The shell's saved limits, ranking and shared stamp (unbound: the defaults); the session takes the undo depth and the stamp.
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(context) ?? QuickTagPopoverOptions.Defaults(context);
        QuickTagSession? quick = options.NewSession(QuickTagTarget.For(session));
        _selectionBusy = true;
        UpdateSelectionBar();
        QuickTagPopoverCloseReason reason = QuickTagPopoverCloseReason.Stale;
        Control? origin = null;
        QuickTagPopover? shown = null;
        QuickTagPopoverDecision? decision = null;
        bool released = false;
        // The busy flag ends with the popover, not with this method's continuation: R or Ctrl+Shift+T right after Esc found the page still busy.
        void Release()
        {
            if (released) return;
            released = true;
            if (shown == null || ReferenceEquals(_selectionTagPopover, shown)) _selectionTagPopover = null;
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested) UpdateSelectionBar();
        }
        try
        {
            if (quick is not { } sessionForPopover) throw new InvalidOperationException("The quick tag session was unavailable.");
            decision = DecisionForEntries?.Invoke(tiles.Select(tile => tile.Entry).ToArray(), initialFocus, writeLifetime.Token);
            QuickTagPopover popover = QuickTagPopover.Open(host, sessionForPopover, scopeLabel ?? MediaLibraryCatalog.SelectionCount(tiles.Count), options with
            {
                ReadSourceTags = ReadBooruCatalog,
                PerformersAvailable = services.Persons != null,
                IsCurrent = colorLabelCurrent ?? singleCurrent ?? MatchQueryCurrent,
                // The keyboard goes back at once (↑/↓ and R right after Esc); the page places it again below once its tiles were rebuilt.
                RestoreFocus = true,
                FocusFallback = FocusGridNow,
                TooltipKeyContext = "media",
                DockHeader = VisiblePanelDockHeader,
                ConfirmStamp = !matches ? null : () =>
                {
                    confirmStamp = true;
                    shown?.Close();
                },
                // The rating (and favourite where the shell offers it) of every selected tile rides on top of the tag field.
                Decision = decision,
                ColorLabelEditor = colorLabelTarget != null && colorLabelCurrent != null
                    ? PopoverLabelEditor?.Invoke(colorLabelTarget, colorLabelCurrent, writeLifetime.Token, showColorLabelOccurrence) : null
            });
            // QuickTagPopover owns the session after a successful Open; retain a nullable local so an exception before transfer still disposes it.
            quick = null;
            origin = popover.Origin;
            shown = popover;
            _selectionTagPopover = popover;
            if ((singleCurrent != null || matches) && popover.Surface is { } surface)
                surface.WriteToken = writeLifetime.Token;
            popover.WhenClosed(writeLifetime.Cancel);
            popover.WhenClosed(Release);
            reason = await popover.Result;
        }
        finally
        {
            quick?.Dispose();
            Release();
            if (!_lifetime.IsCancellationRequested)
            {
                // The new tags show at once in filters and details; the tiles are rebuilt, so the focus is placed again. A popover opened again in the
                // meantime keeps its anchor: the rebuild waits until it closed.
                if (session.Changed || decision?.HasChanged?.Invoke() == true)
                {
                    if (QuickTagPopover.Current is { } next) next.WhenClosed(() => { if (!_lifetime.IsCancellationRequested) RefreshUserData(); });
                    else RefreshUserData();
                }
                UpdateSelectionBar();
                if (reason is not (QuickTagPopoverCloseReason.Advanced or QuickTagPopoverCloseReason.Performers) && QuickTagPopover.Current == null)
                    RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen() && QuickTagPopover.Current == null);
            }
        }
        bool performersOnly = reason == QuickTagPopoverCloseReason.Performers;
        if (matches && (confirmStamp || reason == QuickTagPopoverCloseReason.Advanced || performersOnly))
        {
            // User metadata can still be preparing before a new presentation reports itself pending.
            while (MatchQueryCurrent())
            {
                Task present = PresentTask;
                await present;
                if (ReferenceEquals(present, PresentTask)) break;
            }
            if (_selectionBusy || QuickTagPopover.Current != null || !MatchesCurrent()) return;
            if (confirmStamp) StartMediaStampCommand(MediaStampBar.StampAll, _more);
            else await OpenSelectionTagDialogAsync(_taggableTiles, services, MatchesCurrent, matchQuery, performersOnly, origin, PersonCurrent);
            return;
        }
        if (reason is not (QuickTagPopoverCloseReason.Advanced or QuickTagPopoverCloseReason.Performers) || _lifetime.IsCancellationRequested) return;
        if (performersOnly && !PersonCurrent()) return;
        if (singleCurrent != null) await OpenSelectionTagDialogAsync(tiles, services, singleCurrent, sidebarToken, performersOnly, origin, PersonCurrent);
        else if (performersOnly) await OpenSelectionTagDialogAsync(tiles, services, performersOnly: true, returnTo: origin, personCurrent: PersonCurrent);
        else await TagSelectionDialogAsync();
    }

    private bool OwnedWindowOpen() => (_owner ?? TopLevel.GetTopLevel(this) as Window)?.OwnedWindows.Any(window => window.IsVisible) == true;

    /// <summary>Advanced editor for "Tag together"; the dialog lists all occurrences and ticks them by default.</summary>
    internal async Task TagSelectionDialogAsync()
    {
        if (!_selTag.IsEnabled || TagServices is not { } services) { ExplainSelectionUnavailable(); return; }
        await OpenSelectionTagDialogAsync(SelectedTagTiles(), services);
    }

    private async Task OpenSelectionTagDialogAsync(IReadOnlyList<MediaLibraryTile> tiles, MediaSelectionTagServices services,
        Func<bool>? isCurrent = null, CancellationToken matchQuery = default, bool performersOnly = false, Control? returnTo = null,
        Func<bool>? personCurrent = null, TagId? droppedTag = null)
    {
        if (isCurrent?.Invoke() == false || (_owner ?? TopLevel.GetTopLevel(this) as Window) is not { } owner) return;
        Control? origin = returnTo ?? owner.FocusManager?.GetFocusedElement() as Control;
        Func<bool> editorCurrent = personCurrent ?? CaptureMediaPersonScope();
        long query = _queryVersion, boundary = _stampBoundaryVersion;
        bool Current() => !_lifetime.IsCancellationRequested && IsEffectivelyVisible && boundary == _stampBoundaryVersion
            && (isCurrent?.Invoke() ?? query == _queryVersion);
        tiles = await WithHashedFolderFilesAsync(tiles);
        if (!Current() || droppedTag != null && (_selectionBusy || OwnedWindowOpen())) return;
        using CancellationTokenSource writes = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, matchQuery);
        if (matchQuery.CanBeCanceled || droppedTag != null) services = GuardTagWrites(services, Current, writes.Token);
        MediaSelectionTagSession session = NewSelectionTagSession(tiles, services);
        DesktopSessionHost? host = services.Persons;
        Task ShowPerformers(Window parent) => MediaPersonEditor.ShowAsync(parent, host!,
            MediaPersonEditor.RowsOf(session, MediaSelectionTagDialog.Describe), editorCurrent, writes.Token);
        _selectionBusy = true;
        UpdateSelectionBar();
        try
        {
            if (performersOnly && host != null) await ShowPerformers(owner);
            else
            {
                using MediaSelectionTagDialog dialog = new(session, tiles.Count, ReadBooruCatalog, host != null ? ShowPerformers : null);
                _selectionTag = dialog;
                using CancellationTokenRegistration closeOnQueryChange = matchQuery.Register(() =>
                    Dispatcher.UIThread.Post(dialog.CloseForLifetime));
                if (droppedTag is { } tag && session.Snapshot?.Find(tag) != null)
                    dialog.Opened += (_, _) => OpenActions.Start(() => session.AddExistingAsync(tag, writes.Token), "media.tags.drop");
                await dialog.ShowDialog(owner);
            }
        }
        finally
        {
            _selectionTag = null;
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested)
            {
                RefreshUserData(); // The new tags show at once in filters and details.
                UpdateSelectionBar();
                RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen());
            }
        }
    }
}

public sealed partial class MediaPage
{
    // A folder source file can carry a tag only once its bytes are hashed: the selection's unhashed folder files are hashed
    // first (the note says so), the tiles then carry their entries with digest. Nothing else of the selection changes.
    private async Task<IReadOnlyList<MediaLibraryTile>> WithHashedFolderFilesAsync(IReadOnlyList<MediaLibraryTile> tiles)
    {
        if (HashFolderFilesAsync is not { } hash) return tiles;
        MediaLibraryEntry[] unhashed = tiles.SelectMany(tile => tile.Occurrences.Append(tile.Entry))
            .Where(entry => entry.FolderItemId != null && entry.Sha256 == null && entry.Presence == MediaLibraryPresence.Present).Distinct().ToArray();
        if (unhashed.Length == 0) return tiles;
        _selectionBusy = true;
        UpdateSelectionBar();
        ShowSelectionNote(Texts.T("folderSource.selection.hashing", unhashed.Length.ToString("N0", Texts.Culture)));
        try
        {
            IReadOnlyDictionary<MediaLibraryEntry, MediaLibraryEntry> hashed = await hash(unhashed, _lifetime);
            MediaLibraryEntry Map(MediaLibraryEntry entry) => hashed.TryGetValue(entry, out MediaLibraryEntry? updated) ? updated : entry;
            return tiles.Select(tile => tile with { Entry = Map(tile.Entry), Occurrences = tile.Occurrences.Select(Map).ToArray() }).ToArray();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return tiles; }
        finally
        {
            _selectionBusy = false;
            ShowSelectionNote(null);
            if (!_lifetime.IsCancellationRequested) UpdateSelectionBar();
        }
    }
}

/// <summary>What the page needs from the host to write own media tags and check stamp completion.</summary>
internal sealed record MediaSelectionTagServices(Func<PrivateTagLoadSnapshot> Load,
    Func<string, IReadOnlyList<MediaTagSubject>, long?, CancellationToken, Task<PrivateTagCommit>> DefineAndSetMany,
    Func<TagId, IReadOnlyList<MediaTagSubject>, bool, long?, CancellationToken, Task<PrivateTagCommit>> SetMany,
    Func<IReadOnlyList<MediaTagSubject>, bool>? AllowsWrite = null, DesktopSessionHost? Persons = null,
    Func<IReadOnlyList<string>, IReadOnlyList<MediaTagSubject>, long, Func<bool>, CancellationToken, Task<TagRuleCommit>>? AddEntry = null,
    Func<TagRuleCommit, Func<bool>, CancellationToken, Task<PrivateTagCommit>>? UndoEntry = null);
