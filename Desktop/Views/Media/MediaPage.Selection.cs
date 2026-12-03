using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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

// Multi-select on the grid (the ListBox's own Ctrl/Cmd+click, Shift+click and Ctrl/Cmd+A) with three actions: tag together,
// the selection as a gallery, export the originals. Actions always work on the tiles frozen at the moment of the click,
// and only on tiles that are still shown: when filters, order or the index change, selected tiles that are still shown stay
// selected (identified by their bytes) and the others drop out, so nothing hidden is ever acted on.
public sealed partial class MediaPage
{
    // UX review 17.11.2026: the line reads "N selected", the actions, then (only while the index is being built) the muted reason after the last
    // action. The counter keeps room for as many digits as the shown tile count has (tabular figures), so actions keep their x
    // whether the reason shows or the count grows. The line never wraps (a second line at the first selection moved the grid): where the actions do
    // not fit with "Clear selection", that button says "Clear" (full text as tooltip and accessible name), then actions move under its More
    // (FitSelectionLine).
    private readonly ReservedTextBlock _selectionText = new() { Name = "MediaSelectionStatus", Classes = { "tnum" }, TextWrapping = Avalonia.Media.TextWrapping.NoWrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly TextBlock _selectionReason = new() { Name = "MediaSelectionReason", Classes = { "muted" }, IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    // A horizontal stack cannot wrap, including the first layout pass before overflow has been measured.
    private readonly StackPanel _selectionActions = new() { Name = "MediaSelectionActions", Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
    private readonly DockPanel _selectionRow = new() { Name = "MediaSelectionRow", LastChildFill = true };
    private readonly Button _selTag = new() { Name = "MediaSelectionTag" };
    private readonly Button _selGallery = new() { Name = "MediaSelectionGallery" };
    private readonly Button _selExport = new() { Name = "MediaSelectionExport" };
    private readonly Button _selClear = new() { Name = "MediaSelectionClear" };
    private readonly TextBlock _selectionNote = new() { Name = "MediaSelectionNote", TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Classes = { "muted" } };
    private MediaSelectionTagDialog? _selectionTag;
    private bool _restoring;
    private bool _selectionBusy;
    private bool _selectionShown;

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

    private Control BuildSelectionBar()
    {
        AutomationProperties.SetLiveSetting(_selectionText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_selectionReason, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_selectionNote, AutomationLiveSetting.Polite);
        // The action row exists only while something is selected: the counter and the actions share one line (the how-to is the tag action's tooltip).
        // It is as high as the summary line it replaces (Workspace.Size.Control, 32), so the grid does not move when the selection starts or ends.
        _selectionRow.IsVisible = false;
        _selectionRow[!Avalonia.Layout.Layoutable.MinHeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Size.Control");
        _selectionText.FontWeight = Avalonia.Media.FontWeight.SemiBold; // the anchor of the line
        _selClear.Classes.Add("subtle"); // the way out weighs less than the actions (last in the row, as before)
        // MP2: "Add to tagging queue" comes before "Tag together": choosing and queueing is the way into the Tagging page.
        foreach (Control control in new Control[] { _selectionText, _selQueue, _selTag, _selGallery, _selStamp, _selExport, _selAddToAlbum, _selMore, _selClear })
        { control.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center; _selectionActions.Children.Add(control); }
        DockPanel.SetDock(_selectionActions, Dock.Left);
        _selectionRow.Children.Add(_selectionActions);
        _selectionRow.Children.Add(_selectionReason);
        _selectionRow.SizeChanged += (_, e) => { if (e.WidthChanged) FitSelectionLine(); };
        _selectionActions.SizeChanged += (_, _) => FitSelectionLine();
        CommandBindings.EnsureIconBeforeText(_selQueue, CommandCatalog.Get("media.queue.add").Icon);
        CommandBindings.EnsureIconBeforeText(_selTag, CommandCatalog.Get("tagging.tag-together").Icon);
        CommandBindings.EnsureIconBeforeText(_selGallery, CommandCatalog.Get("gallery.open").Icon);
        CommandBindings.EnsureIconBeforeText(_selExport, CommandCatalog.Get("media.export-original").Icon);
        CommandBindings.EnsureIconBeforeText(_selClear, "x");
        _selTag.Click += async (_, _) => await TagSelectionAsync();
        _selGallery.Click += (_, _) => OpenActions.Start(OpenSelectionGalleryAsync, "media.selection.gallery");
        _selCopyTable.Click += (_, _) => OpenActions.Start(CopySelectionTableAsync, "media.selection.copyTable");
        _selExport.Click += async (_, _) => await ExportSelectionAsync();
        _selClear.Click += (_, _) => ClearSelection();
        // Escape that left the media panel unhandled: its level of the page's ladder (after the focus mode, which MediaPage.Focus.cs ends here first).
        AddHandler(KeyDownEvent, (_, e) => { if (!e.Handled && !DismissStampOnEscape(e)) OnPanelEscape(e); }, Avalonia.Interactivity.RoutingStrategies.Bubble);
        _selectionContext = new MatchContextLine(_selectionRow, () => _selectionLevel == 0 && !_selectionReason.IsVisible)
        {
            IsVisible = false
        };
        return new StackPanel { Spacing = 2, Children = { _selectionContext, _selectionNote, BuildQueueAsk() } };
    }

    private void LocalizeSelection()
    {
        _selCopyTable.Content = Texts.T("media.selection.copyTable");
        _selExport.Content = Texts.T("media.selection.export");
        ApplyClearLabel();
        ResetSelectionFit();
        LocalizeQueue();
        LocalizeExportAll();
        UpdateSelectionBar();
    }

    internal void ClearSelection() => _grid.Selection.Clear();

    // Escape (fixed) ends the focus mode, then dismisses the "export all" question, then clears (the panel's level is OnPanelEscape); media.select-all (Ctrl/Cmd+A by default) selects every shown tile; clicks and Shift/Ctrl ranges are the ListBox's own.
    private bool OnSelectionKey(KeyEventArgs e)
    {
        if (DismissStampOnEscape(e)) return true;
        // PT1: a pending "add to tagging queue" question is dismissed before the levels below.
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _queueAsk.IsVisible)
        {
            DismissQueueAsk();
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // The levels in order (MediaFocusMode.Escape): the focus mode, a pending "export all" question, the selection (the grid has the focus, not the panel).
            switch (MediaFocusMode.Escape(_focusMode, panelFocused: false, _exportAllAsk.IsVisible, _grid.Selection.Count))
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
        return false;
    }

    // Escape in the media panel: the focus mode ends first (its own page handler), then the keyboard goes back to the grid, whose handler takes the next
    // levels (the question, the selection) with the following Escape. Anywhere else on the page this handler leaves Escape alone.
    private bool OnPanelEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !_panelShown || _panel?.IsKeyboardFocusWithin != true) return false;
        if (MediaFocusMode.Escape(_focusMode, panelFocused: true, _exportAllAsk.IsVisible, _grid.Selection.Count) != MediaEscapeStep.ReturnToGrid) return false;
        FocusGrid();
        e.Handled = true;
        return true;
    }

    // While rows are being replaced (a presentation runs in the background), Ctrl+A means every tile of the new rows: the grid
    // selects the old ones now, and ApplyPresent carries "everything" over, not only the old tiles that remain. Without a running
    // presentation the grid's own Ctrl+A applies.
    private void OnSelectAllWhilePresenting(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !_presentPending || _tiles.Count == 0 || !CommandBindings.Matches(e, "media.select-all")) return;
        _grid.Selection.SelectAll();
        _selectAllStamp = _selectionStamp;
        e.Handled = true;
    }

    private void UpdateSelectionBar()
    {
        _panel?.ColorLabelEditor?.Refresh();
        // The status line only needs two numbers: the grid knows the count, and the unsaved ones are one pass over the positions
        // (no tile list is built, which for a selected library of 200,000 tiles would be copied and sorted on every update).
        int count = _grid.Selection.Count, notSaved = count == 0 ? 0 : NotSavedSelected();
        bool building = _building != null;
        string? reason = count == 0 ? Texts.T("media.selection.reason.none") : building ? Texts.T("media.selection.reason.building") : null;
        bool hasSelection = count > 0;
        bool rowFocused = _selectionRow.IsKeyboardFocusWithin;
        if (!hasSelection) _selMore.Flyout?.Hide();
        _selectionContext.IsVisible = _selectionRow.IsVisible = hasSelection;
        if (!hasSelection && rowFocused) FocusGrid();
        if (hasSelection != _selectionShown)
        {
            // The actions take the place of the summary line (or give it back): MediaPage.Layout.cs decides which rows show.
            _selectionShown = hasSelection;
            PlaceMatchScope();
            ApplyLayoutPlan();
        }
        _selectionText.ReserveText = MediaLibraryCatalog.SelectionCount(CounterReserveSample(_tiles.Count));
        _selectionText.Text = count == 0 ? string.Empty
            : notSaved > 0 ? count == 1 ? Texts.T("media.selection.oneNotSaved", GroupCount(count))
                : Texts.T("media.selection.countNotSaved", GroupCount(count), GroupCount(notSaved))
            : MediaLibraryCatalog.SelectionCount(count);
        string tagLabel = CommandCatalog.Label(count == 1 ? "media.tags.edit" : "tagging.tag-together");
        string galleryLabel = Texts.T(count == 1 ? "media.selection.openGallery" : "media.selection.gallery");
        bool labelsChanged = !Equals(_selTag.Content, tagLabel) || !Equals(_selGallery.Content, galleryLabel);
        _selTag.Content = tagLabel;
        _selGallery.Content = galleryLabel;
        AutomationProperties.SetName(_selTag, tagLabel);
        AutomationProperties.SetName(_selGallery, galleryLabel);
        if (labelsChanged) ResetSelectionFit();
        // After the last action, never before the actions: they keep their place whether the index is being built or not. The full sentence is the
        // tooltip of the (possibly cut) reason and the accessible description of the disabled actions (SetAction).
        string? buildingReason = count > 0 && building ? Texts.T("media.selection.reason.building") : null;
        _selectionReason.Text = buildingReason;
        _selectionReason.IsVisible = buildingReason != null;
        ToolTip.SetTip(_selectionReason, buildingReason);
        bool ready = reason == null && !_selectionBusy && !_lifetime.IsCancellationRequested;
        SetAction(_selTag, ready && TagServices != null, reason, TagServices != null, count == 1 ? "media.selection.editTags.hint" : "media.selection.tag.hint", Texts.T("media.selection.howTo"));
        UpdateQueueActions(ready, reason);
        SetAction(_selGallery, ready && OpenGallery != null, reason, OpenGallery != null, count == 1 ? "media.selection.openGallery" : "media.selection.gallery.hint");
        SetAction(_selExport, ready && ExportOriginals != null, reason, ExportOriginals != null, "media.selection.export.hint");
        _selClear.IsEnabled = count > 0;
        UpdateExportAll();
        if (count == 0 && !_selectionBusy) { _folderNoteShown = false; ShowSelectionNote(null); }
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

    // Shrink Clear first, then move stamp, gallery, tag and queue into More as needed.
    private int _selectionLevel;
    private readonly Dictionary<Control, double> _selectionWidths = new();

    /// <summary>Whether "Clear selection" says "Clear" now because the line has no room for the full label (tests and smokes).</summary>
    internal bool ClearLabelShortened => _selectionLevel >= 1;

    /// <summary>The actions the line's width moved under its More (⋯), in the order they leave (tests and smokes).</summary>
    internal IReadOnlyList<Control> SelectionActionsMovedByWidth => SelectionMovedByWidth(_selectionLevel);

    private List<Control> SelectionMovedByWidth(int level)
    {
        List<Control> moved = new();
        if (level >= 2) moved.Add(_selStamp);
        if (level >= 3) moved.Add(_selGallery);
        if (level >= 4) moved.Add(_selTag);
        if (level >= 5) moved.Add(_selQueue);
        return moved;
    }

    private void ApplyClearLabel()
    {
        string full = Texts.T("media.selection.clear");
        _selClear.Content = _selectionLevel >= 1 ? Texts.T("media.selection.clear.short") : full;
        AutomationProperties.SetName(_selClear, full);
        ToolTip.SetTip(_selClear, full);
    }

    // After the work view decided (RefreshWorkView): what the line's width moves under More is hidden like what the view moves; More lists both.
    private void ApplySelectionLevel()
    {
        foreach (Control moved in SelectionMovedByWidth(_selectionLevel)) moved.IsVisible = false;
    }

    // A new language: every label has another width; measure the line again from the full layout.
    private void ResetSelectionFit()
    {
        _selectionWidths.Clear();
        if (_selectionLevel == 0) return;
        _selectionLevel = 0;
        ApplyClearLabel();
        RefreshWorkView();
    }

    // The selection line stays one line (a second line at the first selection moved the grid): the counter and the actions must fit the line's width.
    // Where they do not, the line gives way in steps. Every step is computed from the full widths (remembered while each part showed),
    // whichever step shows now, so it cannot switch back and forth.
    private void FitSelectionLine()
    {
        if (_lifetime.IsCancellationRequested || !_selectionRow.IsVisible || TopLevel.GetTopLevel(_selectionRow) == null) return;
        double available = _selectionRow.Bounds.Width;
        if (available <= 0) return;
        foreach (Control child in _selectionActions.Children)
            if (child.IsVisible && child.IsMeasureValid && child.DesiredSize.Width > 0 && !(ReferenceEquals(child, _selClear) && _selectionLevel >= 1))
                _selectionWidths[child] = child.DesiredSize.Width;
        if (!_selectionWidths.TryGetValue(_selClear, out double clearFull)) return; // not laid out with its full label yet
        double clearShort = clearFull - Math.Max(0, LabelWidth(Texts.T("media.selection.clear")) - LabelWidth(Texts.T("media.selection.clear.short")));
        bool viewOverflow = _selectionViewOverflow.Count > 0;
        double Width(Control control) => _selectionWidths.TryGetValue(control, out double width) ? width : control.DesiredSize.Width;
        double Needed(int level)
        {
            List<Control> moved = SelectionMovedByWidth(level);
            List<double> parts = new() { Width(_selectionText) };
            foreach (Control action in new Control[] { _selQueue, _selTag, _selGallery, _selStamp })
                if (WorkViewElement.GetStateVisible(action) && !_selectionViewOverflow.Contains(action) && !moved.Contains(action)) parts.Add(Width(action));
            if (viewOverflow || moved.Count > 0) parts.Add(_selectionWidths.TryGetValue(_selMore, out double more) ? more : 32);
            parts.Add(level >= 1 ? clearShort : clearFull);
            return parts.Sum() + _selectionActions.Spacing * (parts.Count - 1);
        }
        int level = 0;
        while (level < 5 && Needed(level) > available + 0.5) level++;
        if (level == _selectionLevel) return;
        _selectionLevel = level;
        ApplyClearLabel();
        RefreshWorkView();
    }

    // The width of a label in the clear button's font (the button is in a window: text shaping is there).
    private double LabelWidth(string text)
    {
        TextBlock measure = new() { Text = text, FontFamily = _selClear.FontFamily, FontSize = _selClear.FontSize, FontWeight = _selClear.FontWeight, FontStyle = _selClear.FontStyle };
        measure.Measure(Size.Infinity);
        return measure.DesiredSize.Width;
    }

    private int NotSavedSelected()
    {
        int notSaved = 0, shown = _tiles.Count;
        foreach (int index in _grid.Selection.SelectedIndexes)
            if (index >= 0 && index < shown && _tiles[index].Entry.Presence != MediaLibraryPresence.Present) notSaved++;
        return notSaved;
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
    private static void SetAction(Button button, bool enabled, string? reason, bool available, string hintKey, string? moreHint = null)
    {
        button.IsEnabled = enabled;
        string hint = enabled ? Texts.T(hintKey) + (moreHint == null ? string.Empty : "\n" + moreHint)
            : reason ?? (available ? string.Empty : Texts.T("media.selection.reason.unavailable"));
        ToolTip.SetTip(button, hint.Length == 0 ? null : hint);
        AutomationProperties.SetHelpText(button, hint);
    }

    // KB-06: unavailable batch shortcuts must acknowledge the selection instead of consuming a key silently.
    private void ExplainSelectionUnavailable()
    {
        if (_grid.Selection.Count > 1 && !_lifetime.IsCancellationRequested)
            ShowSelectionNote(_building != null ? Texts.T("media.selection.reason.building") : MediaMenuReasons.Unavailable);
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
            bool Current() => !_lifetime.IsCancellationRequested && _building == null && IsEffectivelyVisible;
            await OpenRateAndTagAsync(row.Entry, row, anchor ?? (_selTag.IsEffectivelyVisible ? _selTag : _grid), Current, initialFocus);
            return;
        }
        await OpenSelectionTagPopoverAsync(SelectedTiles, anchor, initialFocus, services);
    }

    private MediaLibraryTile MatchingTagTile(MediaLibraryTile tile) => _passingTagOccurrences is { } passing && tile.IsGroup
        ? tile with { Occurrences = tile.Occurrences.Where(passing.Contains).ToArray() } : tile;

    private bool SingleTagScopeIsCurrent(long query, long boundary) =>
        !_lifetime.IsCancellationRequested && IsEffectivelyVisible && _building == null
        && !(_presentPending && !_presentPendingKeepsView) && query == _queryVersion && boundary == _stampBoundaryVersion;

    private static MediaSelectionTagServices GuardTagWrites(MediaSelectionTagServices services, Func<bool> current, CancellationToken scopeToken)
    {
        async Task<PrivateTagCommit> WriteAsync(CancellationToken token, Func<CancellationToken, Task<PrivateTagCommit>> write)
        {
            if (!current()) throw new OperationCanceledException();
            if (!scopeToken.CanBeCanceled) return await write(token);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, scopeToken);
            return await write(linked.Token);
        }
        return services with
        {
            DefineAndSetMany = (name, subjects, revision, token) => WriteAsync(token, ct => services.DefineAndSetMany(name, subjects, revision, ct)),
            SetMany = (tag, subjects, assigned, revision, token) => WriteAsync(token, ct => services.SetMany(tag, subjects, assigned, revision, ct))
        };
    }

    private static MediaSelectionTagSession NewSelectionTagSession(IReadOnlyList<MediaLibraryTile> tiles, MediaSelectionTagServices services) =>
        new(MediaLibraryTagging.Candidates(tiles), services.Load, services.DefineAndSetMany, services.SetMany);

    private async Task OpenSelectionTagPopoverAsync(IReadOnlyList<MediaLibraryTile> tiles, Control? anchor,
        QuickTagInitialFocus initialFocus, MediaSelectionTagServices services, string? scopeLabel = null,
        Func<bool>? singleCurrent = null, int singleIndex = -1, CancellationToken sidebarToken = default,
        CancellationToken matchQuery = default, MediaLibraryEntry? colorLabelTarget = null, Func<bool>? colorLabelCurrent = null,
        bool showColorLabelOccurrence = false)
    {
        if (tiles.Count == 0 || _selectionBusy) return;
        long boundary = _stampBoundaryVersion;
        bool matches = matchQuery.CanBeCanceled;
        bool MatchQueryCurrent() => !matchQuery.IsCancellationRequested && !_lifetime.IsCancellationRequested
            && IsEffectivelyVisible && boundary == _stampBoundaryVersion;
        if (matches && !MatchQueryCurrent()) return;
        static IEnumerable<MediaTagSubject> TagSubjects(IReadOnlyList<MediaLibraryTile> scope) =>
            MediaLibraryTagging.Candidates(scope).Select(candidate => candidate.Subject).OfType<MediaTagSubject>();
        HashSet<MediaTagSubject>? subjects = matches ? TagSubjects(tiles).ToHashSet() : null;
        MediaLibraryTile[] verified = _taggableTiles;
        bool MatchesCurrent()
        {
            if (!MatchQueryCurrent() || !MatchProjectionReady) return false;
            if (ReferenceEquals(verified, _taggableTiles)) return true;
            if (!subjects!.SetEquals(TagSubjects(_taggableTiles))) return false;
            verified = _taggableTiles;
            return true;
        }
        bool confirmStamp = false;
        static bool Usable(Control? control) => control != null && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible;
        Control host = Usable(anchor) ? anchor! : Usable(_selTag) ? _selTag : scopeLabel == null && Usable(_selMore) ? _selMore : _grid;
        if (singleCurrent != null) services = GuardTagWrites(services, singleCurrent, sidebarToken);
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
                IsCurrent = colorLabelCurrent ?? singleCurrent ?? MatchQueryCurrent,
                // The keyboard goes back at once (↑/↓ and R right after Esc); the page places it again below once its tiles were rebuilt.
                RestoreFocus = true,
                FocusFallback = () => FocusGridNow(),
                TooltipKeyContext = "media",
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
                if (reason != QuickTagPopoverCloseReason.Advanced && QuickTagPopover.Current == null)
                    RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen() && QuickTagPopover.Current == null);
            }
        }
        if (matches && (confirmStamp || reason == QuickTagPopoverCloseReason.Advanced))
        {
            while (_presentPending && MatchQueryCurrent()) await PresentTask;
            if (!MatchesCurrent()) return;
            if (confirmStamp) StartMediaStampCommand(MediaStampBar.StampAll, _more);
            else await OpenSelectionTagDialogAsync(_taggableTiles, services, MatchesCurrent, matchQuery);
            return;
        }
        if (reason != QuickTagPopoverCloseReason.Advanced || _lifetime.IsCancellationRequested) return;
        if (singleCurrent != null) await OpenSelectionTagDialogAsync(tiles, services, singleCurrent);
        else await TagSelectionDialogAsync();
    }

    private bool OwnedWindowOpen() => (_owner ?? TopLevel.GetTopLevel(this) as Window)?.OwnedWindows.Any(window => window.IsVisible) == true;

    /// <summary>Advanced editor for "Tag together"; the dialog lists all occurrences and ticks them by default.</summary>
    internal async Task TagSelectionDialogAsync()
    {
        if (!_selTag.IsEnabled || TagServices is not { } services) { ExplainSelectionUnavailable(); return; }
        await OpenSelectionTagDialogAsync(SelectedTiles, services);
    }

    private async Task OpenSelectionTagDialogAsync(IReadOnlyList<MediaLibraryTile> tiles, MediaSelectionTagServices services,
        Func<bool>? isCurrent = null, CancellationToken matchQuery = default)
    {
        if (isCurrent?.Invoke() == false || (_owner ?? TopLevel.GetTopLevel(this) as Window) is not { } owner) return;
        Control? origin = owner.FocusManager?.GetFocusedElement() as Control;
        tiles = await WithHashedFolderFilesAsync(tiles);
        if (_lifetime.IsCancellationRequested || isCurrent?.Invoke() == false) return;
        using CancellationTokenSource? writes = matchQuery.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(matchQuery) : null;
        if (writes != null) services = GuardTagWrites(services, isCurrent!, writes.Token);
        MediaSelectionTagSession session = NewSelectionTagSession(tiles, services);
        MediaSelectionTagDialog dialog = new(session, tiles.Count, ReadBooruCatalog);
        using CancellationTokenRegistration closeOnQueryChange = matchQuery.Register(dialog.CloseForLifetime);
        if (writes != null) dialog.Closed += (_, _) => writes.Cancel();
        _selectionTag = dialog;
        _selectionBusy = true;
        UpdateSelectionBar();
        try { await dialog.ShowDialog(owner); }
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
    Func<IReadOnlyList<MediaTagSubject>, bool>? AllowsWrite = null);
