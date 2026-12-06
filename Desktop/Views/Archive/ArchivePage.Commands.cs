using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly Dictionary<ContextMenu, DispatcherTimer> _archiveMenuRefreshTimers = new();
    internal Action<Uri>? OpenThirdPartyArchive { get; set; }
    internal Func<ResourceId, Control, Task>? CheckLocalFiles { get; set; }

    private static bool MatchesArchiveCommand(KeyEventArgs e, string id) => CommandBindings.Matches(e, id);

    private ResourceId[] EligibleArchiveWatches(IEnumerable<ResourceId> ids, bool retry) =>
        ids.Where(id => (retry ? CanRetryWatch : CanCheckWatch)?.Invoke(id) == true).ToArray();

    private Task CheckArchiveSelectionAsync(bool retry) => CheckArchiveTargetsAsync(FrozenArchiveSelection(), retry);

    private Task CheckArchiveTargetsAsync(IEnumerable<ResourceId> targets, bool retry)
    {
        ResourceId[] eligible = EligibleArchiveWatches(targets, retry);
        if (eligible.Length > 0 && CheckSelectedWatches != null) return CheckSelectedWatches(eligible, retry);
        Message(Texts.T(retry ? "archive.command.noRetry" : "archive.command.noCheck"));
        return Task.CompletedTask;
    }

    private void RunArchiveLeadAction(ArchiveThreadRow row, string action)
    {
        // Shell callbacks resolve locations synchronously. Retain the menu's row even
        // if the current page has been replaced while this menu was open.
        _archiveCommandLead = row;
        try { SelectionLeadAction?.Invoke(row.Summary.Id, action); }
        finally { _archiveCommandLead = null; }
    }

    private Task ShowArchiveDetailsAsync(ArchiveThreadRow row)
    {
        if (CanRemoveWatch?.Invoke(row.Summary.Id) == true && SelectionDetailsRequested != null)
        { SelectionDetailsRequested(row.Summary.Id); return Task.CompletedTask; }
        string content = row.Title + Environment.NewLine + row.Identity + Environment.NewLine +
            row.Status + Environment.NewLine + row.SourceStatus + Environment.NewLine + row.LastCapture +
            Environment.NewLine + row.Summary.Url + Environment.NewLine + row.Summary.MediaDirectory;
        return ShowArchiveMetadataAsync(Texts.T("archive.command.detailsTitle"), content);
    }

    /// <summary>
    /// The read-only details of a dialog as one quiet section card: every non-empty line is a wrapped, selectable value with tabular figures
    /// (copyable), 8 dip apart, instead of a raw text box. Shared by the archive and gallery details dialogs.
    /// </summary>
    internal static Control DetailsCard(string content)
    {
        StackPanel lines = new() { Spacing = WorkspaceMetrics.Space8 };
        foreach (string line in content.Split('\n'))
        {
            string text = line.TrimEnd('\r');
            if (text.Length == 0) continue;
            SelectableTextBlock value = new() { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Focusable = true };
            value.Classes.Add("tnum");
            lines.Children.Add(value);
        }
        return MeowChan.Desktop.Controls.DialogSections.Section(null, lines);
    }

    private async Task ShowArchiveMetadataAsync(string title, string content)
    {
        if (IsFilenameSearchOpen) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) { Message(content); return; }
        // Modals plan MD2: a read-only modal details dialog on the prompt step. The title stands in the title bar only,
        // and a lone Close button is left out: × at the top right and Escape close it.
        Window dialog = MeowChan.Desktop.Controls.DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true);
        // Read-only metadata has no failure path of its own, so the frame carries no error strip.
        Grid layout = MeowChan.Desktop.Controls.DialogFrame.Build(header: null, MeowChan.Desktop.Controls.DialogFrame.Body(DetailsCard(content)), footer: null);
        MeowChan.Desktop.Controls.DialogWindow.Frame(dialog, layout, modal: true);
        MeowChan.Desktop.Controls.DialogEscape.Attach(dialog);
        await dialog.ShowDialog(owner);
    }

    private void OnArchiveSelectionMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        BuildArchiveSelectionMenu(menu);
        e.Cancel = menu.ItemCount == 0;
    }

    private void OpenArchiveSelectionMenu(Control owner, Point anchor)
    {
        if (owner.ContextMenu is not ContextMenu menu) return;
        // Explicit Open(control) bypasses Opening in Avalonia 12. Populate before
        // the native popup measures, including on the first pointer/key request.
        BuildArchiveSelectionMenu(menu);
        if (menu.ItemCount == 0) { menu.Close(); return; }
        // Avalonia 12 freezes both position and native size for Pointer popups.
        // Retain this opening point while allowing live labels to resize in place.
        menu.Placement = PlacementMode.AnchorAndGravity;
        menu.PlacementTarget = owner;
        menu.PlacementRect = new Rect(anchor, new Size(1, 1));
        menu.PlacementAnchor = PopupAnchor.TopLeft;
        menu.PlacementGravity = PopupGravity.BottomRight;
        menu.Open(owner);
    }

    private void BuildArchiveSelectionMenu(ContextMenu menu)
    {
        StopArchiveMenuRefresh(menu);
        // The table's current selection is authoritative when its menu opens.
        // Freeze these IDs before building commands, including an empty selection.
        DataGrid table = ArchiveThreadTable;
        if (ReferenceEquals(menu, table.ContextMenu))
        {
            ArchiveThreadRow[] selected = table.SelectedItems.OfType<ArchiveThreadRow>().ToArray();
            _archiveSelectionIds.Clear();
            foreach (ArchiveThreadRow row in selected) _archiveSelectionIds.Add(row.Summary.Id);
            if (_archiveLeadId == null || !_archiveSelectionIds.Contains(_archiveLeadId))
                _archiveLeadId = selected.FirstOrDefault()?.Summary.Id;
        }
        ArchiveThreadRow[] targets = ArchiveVisibleRows.Where(row => _archiveSelectionIds.Contains(row.Summary.Id)).ToArray();
        ArchiveThreadRow? lead = ArchiveLead;
        if (targets.Length == 0 || lead == null) { ContextMenuBuilder.Clear(menu); return; }
        Control origin = ArchiveSelectionList;
        ResourceId[] ids = targets.Select(row => row.Summary.Id).ToArray();
        string[] urls = targets.Select(row => row.Summary.Url).ToArray();
        List<Func<string?>> disabledReasons = new();
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("nav.archive"));
        bool Ready() => _available && !_ended && !_busy && !IsReaderDialogOpen;
        void Add(string id, Action execute, Func<bool>? eligible = null, string? reason = null,
            Func<int>? count = null, Func<string>? actionLabel = null)
        {
            string Label() => ArchiveMenuLabels.Action(actionLabel?.Invoke() ?? CommandCatalog.Label(id), ids.Length, count?.Invoke());
            bool Enabled() => Ready() && (eligible?.Invoke() ?? true);
            string? Reason() => !Ready() ? Texts.T("archive.command.busy") : !Enabled() ? reason : null;
            builder.Command(id, execute, Enabled(), Reason(), Label(), availableWhen: Enabled, reasonWhen: Reason, labelWhen: Label);
            disabledReasons.Add(() => !Enabled() && Reason() is string why ? CommandCatalog.Label(id) + ": " + why : null);
        }
        Add("thread.favorite-toggle", async () => await ToggleThreadFavoriteAsync(lead.Summary.Id),
            () => CanToggleThreadFavorite(lead.Summary.Id), _threadFavoriteLoadError ?? Texts.T("archive.command.busy"),
            actionLabel: () => ThreadFavoriteText.Action(_threadFavoriteIds.Contains(lead.Summary.Id)));
        Add("thread.read", () => OpenActions.Start(() => OpenReaderOnThreadAsync(lead.Summary.Id, () => OpenReaderRequested?.Invoke(origin)), "archive.menu.read"),
            () => ids.Length == 1, Texts.T("archive.command.singleRead"));
        // RH1: the one "continue reading" command with the place of this thread; its shortcut opens the newest place, so none is shown here.
        string? continueTip = null;
        if (ids.Length == 1 && ReadingPlaceFor?.Invoke(lead.Summary.Id) is { } readingPlace && ResumeReadingPlace is { } resumeReading)
        {
            string? ContinueReason() => Ready() ? null : Texts.T("archive.command.busy");
            string ContinueLabel() => Texts.T("resume.thread.action", readingPlace.PostId);
            builder.Command("navigation.continue-reading", () => _ = resumeReading(readingPlace), Ready(), ContinueReason(), ContinueLabel(),
                showShortcut: false, availableWhen: Ready, reasonWhen: ContinueReason, labelWhen: ContinueLabel);
            continueTip = ReadingHistoryMenu.EntryTip(readingPlace);
        }
        Add("gallery.open", () => { if (OpenGallery is { } open) OpenActions.Start(() => open(lead.Summary.Id, null, origin), "archive.menu.gallery"); });
        Add("thread.details", async () => await ShowArchiveDetailsAsync(lead));
        // QW-A #7: from a thread to its media (the thread: chip of the Media page); several selected threads open as one thread set.
        if (ids.Length == 1)
            Add("thread.show-in-media", () => ShowThreadInMediaRequested?.Invoke(lead.Summary.Id, lead.Summary.Title),
                () => ShowThreadInMediaRequested != null, null);
        else
            Add("thread.show-in-media", () => ShowArchiveSelectionInMedia(ids, lead),
                () => ShowThreadsInMediaRequested != null, null, count: () => ids.Length);
        if (ids.Length == 1)
        {
            Add("thread.tags", async () => await OpenThreadTagsAsync(lead.Summary.Id));
            builder.Section();
            AddThreadMediaCommands(builder, lead.Summary.Id, origin, disabledReasons);
            builder.Section();
        }
        // Post bookmarks are scoped to individual posts, but the manager is still useful from a
        // thread selection: it is the only place to review bookmarks when no post row is open.
        Add("post-bookmarks.open-manager", () => OpenPostBookmarks?.Invoke(),
            () => OpenPostBookmarks != null, Texts.T("reader.thread.bookmarksUnavailable"));
        if (ids.Length == 1) AddThreadTagFilterSubmenu(builder, lead.Summary.Id);
        builder.Section();
        Add("export.open-html-dialog", async () => await OpenExportForThreadsAsync(ids, origin, offerResults: true), count: () => ids.Length);
        if (ids.Length == 1)
            Add("export.open-urltext-dialog", async () => await OpenExportForThreadsAsync(new[] { ids[0] }, origin, offerResults: true, format: ExportFormat.LinkList),
                () => CanOpenUrlTextExport, Texts.T("urltext.export.error.busy"));
        Add("selection.copy-links", async () => { if (CopySelectedUrls != null) await CopySelectedUrls(urls); }, count: () => urls.Length);
        Add("location.open-folder", () => RunArchiveLeadAction(lead, "folder"),
            () => !string.IsNullOrWhiteSpace(lead.Summary.MediaDirectory), Texts.T("archive.command.noFolder"));
        if (ids.Length == 1 && CheckLocalFiles is { } checkLocal)
            Add("archive.check-local-files", () => OpenActions.Start(() => checkLocal(lead.Summary.Id, origin),
                "archive.check-local-files"), () => ArchiveLead?.Summary.Id == lead.Summary.Id);
        Add("location.open-source", () => RunArchiveLeadAction(lead, "browser"),
            () => !string.IsNullOrWhiteSpace(lead.Summary.Url), Texts.T("archive.command.noSource"));
        Uri? thirdPartyArchive = OpenThirdPartyArchive is { } openArchive
            ? ThirdPartyThreadArchiveMenu.Add(builder, lead.Summary.Id, openArchive, Ready)
            : null;
        builder.Section();
        Add("watch.check", async () => await CheckArchiveTargetsAsync(ids, false),
            () => CheckSelectedWatches != null && EligibleArchiveWatches(ids, false).Length > 0, Texts.T("archive.command.noCheck"), count: () => EligibleArchiveWatches(ids, false).Length);
        Add("watch.retry-media", async () => await CheckArchiveTargetsAsync(ids, true),
            () => CheckSelectedWatches != null && EligibleArchiveWatches(ids, true).Length > 0, Texts.T("archive.command.noRetry"), count: () => EligibleArchiveWatches(ids, true).Length);
        Add("rules.edit-scope", () => RunArchiveLeadAction(lead, "rules"),
            () => CanRemoveWatch?.Invoke(lead.Summary.Id) == true && SelectionLeadAction != null, Texts.T("archive.command.noWatch"));
        builder.Section();
        Add("watch.remove", async () =>
        {
            ResourceId[] eligible = ids.Where(id => CanRemoveWatch?.Invoke(id) == true).ToArray();
            if (eligible.Length > 0 && RemoveSelectedWatches != null) await RemoveSelectedWatches(eligible);
        }, () => RemoveSelectedWatches != null && ids.Any(id => CanRemoveWatch?.Invoke(id) == true), Texts.T("archive.command.noWatch"),
            count: () => ids.Count(id => CanRemoveWatch?.Invoke(id) == true));
        Add("archive.delete-permanently", async () =>
        {
            if (DeletePermanentlyRequested != null) await DeletePermanentlyRequested(ids, origin);
        }, () => DeletePermanentlyRequested != null, count: () => ids.Length);

        if (ids.Length > 1)
        {
            string count = Texts.Count("archive.command.selectionCount", ids.Length);
            MenuItem info = new() { Header = new TextBlock { Text = count, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 }, Icon = CommandBindings.Icon("thread.details") };
            info.Click += (_, _) => Message(count);
            AutomationProperties.SetName(info, count);
            // Appended through the builder: Populate makes the menu one ItemsSource, so Items.Add afterwards would throw.
            builder.Append(new Separator(), info);
        }
        string explanation = string.Empty;
        MenuItem unavailable = new() { Header = Texts.T("archive.command.unavailable"), Icon = CommandBindings.Icon("thread.details") };
        void UpdateExplanation()
        {
            explanation = string.Join(Environment.NewLine, disabledReasons.Select(reason => reason()).Where(reason => reason != null));
            unavailable.Header = Texts.T("archive.command.unavailable");
            unavailable.IsVisible = explanation.Length > 0;
            ToolTip.SetTip(unavailable, explanation);
            AutomationProperties.SetHelpText(unavailable, explanation);
        }
        unavailable.Click += (_, _) => Message(explanation);
        builder.Append(unavailable);
        UpdateExplanation();
        builder.Populate(menu);
        ThirdPartyThreadArchiveMenu.Present(menu, thirdPartyArchive);
        MenuItem? tags = menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "thread.tags"));
        if (tags != null)
        {
            tags.ToggleType = MenuItemToggleType.CheckBox;
            tags.IsChecked = ShowsThreadTags(lead.Summary.Id);
        }
        // The place of the thread is the continue entry's tooltip and help text (the builder gives enabled entries none).
        if (continueTip != null && menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "navigation.continue-reading")) is { } continueItem)
        {
            ToolTip.SetTip(continueItem, continueTip);
            AutomationProperties.SetHelpText(continueItem, continueTip);
        }
        DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
        refresh.Tick += (_, _) =>
        {
            foreach (MenuItem item in menu.Items.OfType<MenuItem>()) CommandBindings.Refresh(item);
            if (tags != null) tags.IsChecked = ShowsThreadTags(lead.Summary.Id);
            UpdateExplanation();
        };
        _archiveMenuRefreshTimers.Add(menu, refresh);
        menu.Closed += OnArchiveSelectionMenuClosed;
        refresh.Start();
    }

    private void OnArchiveSelectionMenuClosed(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu) StopArchiveMenuRefresh(menu);
    }

    private void StopArchiveMenuRefresh(ContextMenu menu)
    {
        if (_archiveMenuRefreshTimers.Remove(menu, out DispatcherTimer? refresh)) refresh.Stop();
        menu.Closed -= OnArchiveSelectionMenuClosed;
    }

    private void AddThreadMediaCommands(ContextMenuBuilder builder, ResourceId? id, Control origin,
        List<Func<string?>>? disabledReasons = null)
    {
        string? TagReason() => ThreadMediaBlocked(id);
        string? StampReason() => TagReason() ?? StampBlocked();
        string TagLabel() => MediaLabel("thread.tag-media", "tags.quick.archive.tagAll", false);
        string StampLabel() => MediaLabel("thread.stamp-media", "tags.quick.archive.stampAll", true);

        string MediaLabel(string command, string key, bool stamp)
        {
            if (_thread is not { } thread || thread.Summary.Id != id || _selectedThread != id || _shownMedia.Count == 0
                || _mediaLoading || _mediaProjectionPending) return CommandCatalog.Label(command);
            string count = FreezeThreadMedia(thread).Count.Text;
            return stamp ? Texts.T(key, Texts.Count("tags.quick.archive.stampTags", ArchiveStampTagCount()), count) : Texts.T(key, count);
        }

        void Add(string command, Func<string?> reason, Func<string> label)
        {
            bool Ready() => reason() == null;
            builder.Command(command, () => StartThreadMediaCommand(command, id, origin), Ready(), reason(), label(),
                availableWhen: Ready, reasonWhen: reason, labelWhen: label,
                keyContext: disabledReasons == null ? "reader" : "archive");
            disabledReasons?.Add(() => reason() is { } why ? CommandCatalog.Label(command) + ": " + why : null);
        }
        Add("thread.tag-media", TagReason, TagLabel);
        Add("thread.stamp-media", StampReason, StampLabel);
    }

    private void OnThreadMediaMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || sender is not Button button || PopupToggle.ConsumeActivation(button)) return;
        Control anchor = ToolbarPopupAnchor(button, ReaderMediaTools, VisibleMediaList);
        if (anchor is Avalonia.Controls.Primitives.ToggleButton more) more.IsChecked = false;
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("tags.quick.archive.menu"));
        AddThreadMediaCommands(builder, _selectedThread, anchor);
        ContextMenu menu = builder.Build()!;
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        if (anchor is Button opener) PopupToggle.Track(opener, menu);
        button.ContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null;
            ReturnFocusFromToolbarPopup(anchor, ReaderMediaTools, VisibleMediaList, () => FocusSelectedMedia());
        };
        menu.Open(anchor);
    }

    private void OnThreadMediaCommandKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || sender is not Control list || !ReferenceEquals(list, ArchiveSelectionList)
            || !MainWindow.IsListCommandSource(e.Source, list) || _archiveSelectionIds.Count != 1) return;
        RunThreadMediaShortcut(e, ArchiveLead?.Summary.Id, list, "archive");
    }

    private bool RunThreadMediaShortcut(KeyEventArgs e, ResourceId? id, Control origin, string keyContext)
    {
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        string? command = bindings.Matches(e, "thread.tag-media", keyContext) ? "thread.tag-media"
            : bindings.Matches(e, "thread.stamp-media", keyContext) ? "thread.stamp-media" : null;
        if (command == null) return false;
        e.Handled = true;
        StartThreadMediaCommand(command, id, origin);
        return true;
    }

    private void StartThreadMediaCommand(string command, ResourceId? id, Control origin)
    {
        bool stamp = command == "thread.stamp-media";
        if ((ThreadMediaBlocked(id) ?? (stamp ? StampBlocked() : null)) is { } reason)
        {
            Message(reason);
            return;
        }
        ThreadMediaTarget target = FreezeThreadMedia(_thread!);
        // Wait for the menu to return focus before the popover records its origin.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_thread, target.Thread) || ThreadMediaBlocked(id) != null) return;
            OpenActions.Start(() => stamp
                ? ApplyArchiveStampAsync(target.Thread, target.Rows, target.Entries, target.Count)
                : TagMediaSelectionAsync(target.Thread, target.Rows, target.Entries, origin, threadCount: target.Count), command);
        }, DispatcherPriority.Input);
    }
}
