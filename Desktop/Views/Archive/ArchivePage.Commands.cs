using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly Dictionary<ContextMenu, DispatcherTimer> _archiveMenuRefreshTimers = new();
    private int _threadMediaMenuRevision;
    internal Action<Uri>? OpenThirdPartyArchive { get; set; }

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
        return ShowArchiveMetadataAsync(Texts.T("archive.command.detailsTitle"), ThreadDetailsGroups(row));
    }

    internal static IReadOnlyList<DialogSections.FactGroup> ThreadDetailsGroups(ArchiveThreadRow row) =>
    [
        new(Texts.T("gallery.thread"),
        [
            (Texts.T("archive.textScope.title"), row.Title),
            (Texts.T("gallery.thread"), row.Identity)
        ]),
        new(Texts.T("detail.status"),
        [
            (Texts.T("detail.status"), row.Status),
            (Texts.T("archive.filter.state"), row.SourceStatus),
            (Texts.T("archive.columns.lastCapture"), row.LastCapture)
        ]),
        new(Texts.T("archive.details.group.storage"),
        [
            (Texts.T("detail.url"), row.Summary.Url),
            (Texts.T("detail.folder"), row.Summary.MediaDirectory)
        ])
    ];

    internal static IReadOnlyList<DialogSections.FactGroup> MediaDetailsGroups(
        ResourceId threadId,
        MediaAssetReference? asset,
        MediaAttachmentBinding? binding,
        string? postId,
        IReadOnlyList<string>? postIds = null,
        string? attachmentLabel = null,
        bool includePath = false)
    {
        if (asset == null)
        {
            return
            [
                new(Texts.T("media.fact.file"),
                [
                    (Texts.T("media.fact.file"), attachmentLabel ?? string.Empty),
                    (Texts.T("detail.status"), MediaMenuReasons.NotSaved)
                ])
            ];
        }

        List<(string Label, string Value)> fileFacts =
        [
            (Texts.T("media.fact.file"), asset.OriginalFileName ?? asset.Path)
        ];
        if (includePath && !string.IsNullOrWhiteSpace(asset.Path))
            fileFacts.Add((Texts.T("archive.details.path"), asset.Path));
        fileFacts.Add((Texts.T("media.fact.saved"), SizeText.Format(asset.Length)));
        string statusSummary = MediaProvenanceText.Summary(asset.PreviewOnly ? null : binding, asset.PreviewOnly);
        if (statusSummary.Length > 0)
            fileFacts.Add((Texts.T("detail.status"), statusSummary));
        if (!asset.PreviewOnly && binding != null)
        {
            if (binding.Provider.ExpectedSize is long expectedSize)
                fileFacts.Add((Texts.T("media.fact.source"), SizeText.Format(expectedSize)));
            if (binding.Provider.ProviderSizeHint is MediaProviderSizeHint hint)
                fileFacts.Add((Texts.T("media.fact.sourceHint"), Texts.T("media.fact.sizeHint", hint.RawValue, hint.UnitLabel, hint.Precision)));
        }

        List<(string Label, string Value)> checksumFacts =
        [
            (Texts.T("media.fact.sha256"), asset.Sha256)
        ];
        if (!asset.PreviewOnly && binding != null)
        {
            checksumFacts.Add((Texts.T("postFilter.field.md5"), binding.Actual.Md5));
            if (binding.Provider.ExpectedMd5 != null)
                checksumFacts.Add((Texts.T("archive.details.sourceMd5"), binding.Provider.ExpectedMd5));
            if (binding.Actual.Sha1 != null)
                checksumFacts.Add((Texts.T("archive.details.sha1"), binding.Actual.Sha1));
            if (binding.Provider.ExpectedSha1 != null)
                checksumFacts.Add((Texts.T("archive.details.sourceSha1"), binding.Provider.ExpectedSha1));
            if (binding.Provider.ExpectedSha256 != null)
                checksumFacts.Add((Texts.T("archive.details.sourceSha256"), binding.Provider.ExpectedSha256));
        }

        List<(string Label, string Value)> contextFacts =
        [
            (Texts.T("gallery.thread"), threadId.Source + " /" + threadId.Board + "/ " + threadId.Thread)
        ];
        if (postIds is { Count: > 1 })
            contextFacts.Add((Texts.T("archive.posts"), string.Join(", ", postIds)));
        else
            contextFacts.Add((Texts.T("media.fact.post"), postId ?? Texts.T("gallery.noPost")));
        if (!asset.PreviewOnly && binding?.Provider.Url != null)
            contextFacts.Add((Texts.T("archive.details.sourceUrl"), binding.Provider.Url));

        return
        [
            new(Texts.T("media.fact.file"), fileFacts),
            new(Texts.T("archive.details.group.checksums"), checksumFacts),
            new(Texts.T("gallery.thread"), contextFacts)
        ];
    }

    /// <summary>
    /// The read-only details of a dialog as grouped two-column label/value cards with selectable, copyable values and tabular
    /// figures. Shared by the archive and gallery details dialogs.
    /// </summary>
    internal static Control DetailsCard(IReadOnlyList<DialogSections.FactGroup> groups) =>
        DialogSections.FactGroups(groups);

    private static string FormatMetadataText(IReadOnlyList<DialogSections.FactGroup> groups) =>
        string.Join(Environment.NewLine, groups.SelectMany(group => group.Facts)
            .Where(fact => !string.IsNullOrWhiteSpace(fact.Value))
            .Select(fact => fact.Label + ": " + fact.Value));

    private async Task ShowArchiveMetadataAsync(string title, IReadOnlyList<DialogSections.FactGroup> groups)
    {
        if (IsFilenameSearchOpen) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) { Message(FormatMetadataText(groups)); return; }
        // Modals plan MD2: a read-only modal details dialog on the prompt step. The title stands in the title bar only,
        // and a lone Close button is left out: × at the top right and Escape close it.
        Window dialog = MeowChan.Desktop.Controls.DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true);
        // Read-only metadata has no failure path of its own, so the frame carries no error strip.
        Grid layout = MeowChan.Desktop.Controls.DialogFrame.Build(header: null, MeowChan.Desktop.Controls.DialogFrame.Body(DetailsCard(groups)), footer: null);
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
        ContextMenu? menu = owner is ListBoxItem ? new ContextMenu() : owner.ContextMenu;
        if (menu is null) return;
        // Explicit Open(control) bypasses Opening in Avalonia 12. Populate before
        // the native popup measures, including on the first pointer/key request.
        BuildArchiveSelectionMenu(menu);
        if (menu.ItemCount == 0) { owner.ContextMenu?.Close(); return; }
        if (owner is ListBoxItem row)
        {
            row.ContextMenu?.Close();
            row.ContextMenu = menu;
            row.DetachedFromVisualTree += CloseOnDetach;
            menu.Closed += (_, _) =>
            {
                row.DetachedFromVisualTree -= CloseOnDetach;
                if (ReferenceEquals(row.ContextMenu, menu)) row.ContextMenu = null;
            };

            void CloseOnDetach(object? sender, VisualTreeAttachmentEventArgs args) => menu.Close();
        }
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
        using var measurement = PerformanceDiagnostics.Measure("archive.thread-media.menu");
        StopArchiveMenuRefresh(menu);
        DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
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
        ++_threadMediaMenuRevision;
        StartArchiveMenuRefresh(menu, refresh);
        Control origin = ArchiveSelectionList;
        ResourceId[] ids = targets.Select(row => row.Summary.Id).ToArray();
        string[] urls = targets.Select(row => row.Summary.Url).ToArray();
        List<Func<string?>> disabledReasons = new();
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("nav.archive"));
        bool Ready() => _available && !_ended && !_busy && !IsReaderDialogOpen;
        void Add(string id, Action execute, Func<bool>? eligible = null, string? reason = null,
            Func<int>? count = null, Func<string>? actionLabel = null, ContextMenuBuilder? group = null)
        {
            string Label() => ArchiveMenuLabels.Action(actionLabel?.Invoke() ?? CommandCatalog.Label(id), ids.Length, count?.Invoke());
            bool Enabled() => Ready() && (eligible?.Invoke() ?? true);
            string? Reason() => !Ready() ? Texts.T("archive.command.busy") : !Enabled() ? reason : null;
            (group ?? builder).Command(id, execute, Enabled(), Reason(), Label(), availableWhen: Enabled, reasonWhen: Reason, labelWhen: Label,
                dangerous: id == "watch.remove", keyContext: "archive");
            disabledReasons.Add(() => !Enabled() && Reason() is string why ? CommandCatalog.Label(id) + ": " + why : null);
        }
        bool watched = ids.Any(id => CanRemoveWatch?.Invoke(id) == true);
        if (ids.Length > 1)
            builder.Note(Texts.Count("archive.command.selectionCount", ids.Length));
        else
            Add("thread.read", () => OpenActions.Start(() => OpenReaderOnThreadAsync(lead.Summary.Id, () => OpenReaderRequested?.Invoke(origin)), "archive.menu.read"));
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
        Add("thread.favorite-toggle", async () => await ToggleThreadFavoriteAsync(lead.Summary.Id),
            () => CanToggleThreadFavorite(lead.Summary.Id), _threadFavoriteLoadError ?? Texts.T("archive.command.busy"),
            actionLabel: () => ThreadFavoriteText.Action(_threadFavoriteIds.Contains(lead.Summary.Id)));
        Add("thread.details", async () => await ShowArchiveDetailsAsync(lead));
        // QW-A #7: from a thread to its media (the thread: chip of the Media page); several selected threads open as one thread set.
        if (ids.Length == 1)
            Add("thread.show-in-media", () => ShowThreadInMediaRequested?.Invoke(lead.Summary.Id, lead.TitleOrId),
                () => ShowThreadInMediaRequested != null, null);
        else
            Add("thread.show-in-media", () => ShowArchiveSelectionInMedia(ids, lead),
                () => ShowThreadsInMediaRequested != null, null, count: () => ids.Length);
        if (ids.Length == 1)
        {
            ContextMenuBuilder tagsMenu = new();
            tagsMenu.Command("thread.tags", () => OpenActions.Start(() => OpenThreadTagsAsync(lead.Summary.Id), "thread.tags"),
                Ready(), Texts.T("archive.command.busy"), availableWhen: Ready, keyContext: "archive");
            AddThreadMediaCommands(tagsMenu, lead.Summary.Id, origin, () => IsArchiveMenuOpening(menu, refresh), disabledReasons);
            AddThreadTagFilterItems(tagsMenu, lead.Summary.Id);
            builder.Section().Submenu("media.sections.tags", Texts.T("media.sections.tags"), tagsMenu.ToModel(), icon: "tag");
        }
        ContextMenuBuilder export = new();
        Add("export.open-html-dialog", async () => await OpenExportForThreadsAsync(ids, origin, offerResults: true), count: () => ids.Length, group: export);
        if (ids.Length == 1)
            Add("export.open-urltext-dialog", async () => await OpenExportForThreadsAsync(new[] { ids[0] }, origin, offerResults: true, format: ExportFormat.LinkList),
                () => CanOpenUrlTextExport, Texts.T("urltext.export.error.busy"), group: export);
        Add("selection.copy-links", async () => { if (CopySelectedUrls != null) await CopySelectedUrls(urls); }, count: () => urls.Length, group: export);
        builder.Section().Submenu("archive.menu.export", Texts.T("archive.exportStart"), export.ToModel(),
            icon: CommandCatalog.Get("export.open-html-dialog").Icon);
        ContextMenuBuilder locations = new();
        Add("location.open-folder", () => RunArchiveLeadAction(lead, "folder"),
            () => !string.IsNullOrWhiteSpace(lead.Summary.MediaDirectory), Texts.T("archive.command.noFolder"), group: locations);
        Add("location.open-source", () => RunArchiveLeadAction(lead, "browser"),
            () => !string.IsNullOrWhiteSpace(lead.Summary.Url), Texts.T("archive.command.noSource"), group: locations);
        Uri? thirdPartyArchive = OpenThirdPartyArchive is { } openArchive
            ? ThirdPartyThreadArchiveMenu.Add(locations, lead.Summary.Id, openArchive, Ready)
            : null;
        builder.Submenu("archive.menu.open", Texts.T("reader.link.open"), locations.ToModel(), icon: "folder");
        ContextMenuBuilder watch = new();
        if (watched)
        {
            Add("watch.check", async () => await CheckArchiveTargetsAsync(ids, false),
                () => CheckSelectedWatches != null && EligibleArchiveWatches(ids, false).Length > 0, Texts.T("archive.command.noCheck"), count: () => EligibleArchiveWatches(ids, false).Length, group: watch);
            Add("watch.retry-media", async () => await CheckArchiveTargetsAsync(ids, true),
                () => CheckSelectedWatches != null && EligibleArchiveWatches(ids, true).Length > 0, Texts.T("archive.command.noRetry"), count: () => EligibleArchiveWatches(ids, true).Length, group: watch);
        }
        Add("rules.edit-scope", () => RunArchiveLeadAction(lead, "rules"),
            () => CanRemoveWatch?.Invoke(lead.Summary.Id) == true && SelectionLeadAction != null, Texts.T("archive.command.noWatch"),
            group: watched ? watch : builder);
        if (watched) builder.Submenu("archive.menu.watch", Texts.T("detail.infoWatch"), watch.ToModel(),
            icon: CommandCatalog.Get("watch.check").Icon);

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
        unavailable.Tag = "archive.command.unavailable";
        AutomationProperties.SetAutomationId(unavailable, "archive.command.unavailable");
        unavailable.Click += (_, _) => Message(explanation);
        UpdateExplanation();
        List<Control> items = [.. builder.ComposeItems(), unavailable];
        if (watched)
        {
            builder = new ContextMenuBuilder();
            Add("watch.remove", async () =>
            {
                ResourceId[] eligible = ids.Where(id => CanRemoveWatch?.Invoke(id) == true).ToArray();
                if (eligible.Length > 0 && RemoveSelectedWatches != null) await RemoveSelectedWatches(eligible);
            }, () => RemoveSelectedWatches != null && ids.Any(id => CanRemoveWatch?.Invoke(id) == true), Texts.T("archive.command.noWatch"),
                count: () => ids.Count(id => CanRemoveWatch?.Invoke(id) == true));
            items.Add(new Separator());
            items.AddRange(builder.ComposeItems());
        }
        ContextMenuBuilder.Clear(menu);
        menu.ItemsSource = items;
        AutomationProperties.SetName(menu, Texts.T("nav.archive"));
        ThirdPartyThreadArchiveMenu.Present(menu, thirdPartyArchive);
        foreach (var submenu in menu.Items.OfType<MenuItem>())
        {
            string? key = submenu.Tag switch
            {
                "archive.menu.export" => "archive.exportStart",
                "archive.menu.open" => "reader.link.open",
                "archive.menu.watch" => "detail.infoWatch",
                "media.sections.tags" => "media.sections.tags",
                _ => null
            };
            if (key == null) continue;
            CommandBindings.ObservePresentation(submenu, () =>
            {
                string label = Texts.T(key);
                if (AutomationProperties.GetName(submenu) == label) return;
                submenu.Header = CommandBindings.LiteralMenuHeader(label);
                AutomationProperties.SetName(submenu, label);
            });
        }
        MenuItem? tags = MediaMenuBuilder.MenuItems(menu).FirstOrDefault(item => Equals(item.Tag, "thread.tags"));
        if (tags != null)
        {
            tags.Classes.Add("menu-choice-icon");
            tags.ToggleType = MenuItemToggleType.CheckBox;
            tags.IsChecked = ShowsThreadTags(lead.Summary.Id);
        }
        // The place of the thread is the continue entry's tooltip and help text (the builder gives enabled entries none).
        if (continueTip != null && menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "navigation.continue-reading")) is { } continueItem)
        {
            ToolTip.SetTip(continueItem, continueTip);
            AutomationProperties.SetHelpText(continueItem, continueTip);
        }
        refresh.Tick += (_, _) =>
        {
            foreach (MenuItem item in MediaMenuBuilder.MenuItems(menu)) CommandBindings.Refresh(item);
            if (tags != null) tags.IsChecked = ShowsThreadTags(lead.Summary.Id);
            UpdateExplanation();
        };
    }

    private void StartArchiveMenuRefresh(ContextMenu menu, DispatcherTimer refresh)
    {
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

    private bool ThreadMediaListIsCurrent(ResourceId? id, Control origin) => id != null
        && ReferenceEquals(origin, ArchiveSelectionList) && _archiveSelectionIds.Count == 1 && _archiveSelectionIds.Contains(id);

    private bool IsArchiveMenuOpening(ContextMenu menu, DispatcherTimer refresh) =>
        _archiveMenuRefreshTimers.TryGetValue(menu, out DispatcherTimer? active) && ReferenceEquals(active, refresh);

    private void AddThreadMediaCommands(ContextMenuBuilder builder, ResourceId id, Control origin, Func<bool> isOpen,
        List<Func<string?>>? disabledReasons = null)
    {
        int opening = _threadMediaMenuRevision;
        bool firstLabel = true;
        bool IsCurrentOpening() => opening == _threadMediaMenuRevision && isOpen();
        bool IsCurrentSurface() => origin.IsEffectivelyVisible && (disabledReasons == null
            ? ArchiveMediaTab.IsSelected : ThreadMediaListIsCurrent(id, origin));
        string? TagReason() => IsCurrentOpening() && IsCurrentSurface()
            ? ThreadMediaBlocked(id) : Texts.T("tags.quick.archive.threadNotLoaded");
        string? StampReason() => TagReason() ?? StampBlocked();
        string TagLabel() => MediaLabel("thread.tag-media", "tags.quick.archive.tagAll", false);
        string StampLabel() => MediaLabel("thread.stamp-media", "tags.quick.archive.stampAll", true);

        string MediaLabel(string command, string key, bool stamp)
        {
            if (_ended || !_available || _readerProjectionParked || !IsCurrentOpening() || !IsCurrentSurface()
                || _thread is not { } thread || thread.Summary.Id != id || _selectedThread != id
                || _shownMedia.Count == 0 || _mediaLoading || _mediaProjectionPending)
                return CommandCatalog.Label(command);
            MediaSelectionProjection projection = GetMediaSelectionProjection(thread, retryFailure: firstLabel);
            firstLabel = false;
            Task<ArchiveMediaSelection.MediaCount> pending = GetThreadMediaCount(projection, _shownMedia);
            if (!pending.IsCompletedSuccessfully) return CommandCatalog.Label(command);
            string count = pending.Result.Text;
            return stamp ? Texts.T(key, Texts.Count("tags.quick.archive.stampTags", ArchiveStampTagCount()), count) : Texts.T(key, count);
        }

        void Add(string command, Func<string?> reason, Func<string> label)
        {
            bool Ready() => reason() == null;
            builder.Command(command, Execute, Ready(), reason(), label(),
                availableWhen: Ready, reasonWhen: reason, labelWhen: label,
                keyContext: disabledReasons == null ? "reader" : "archive");
            disabledReasons?.Add(() => reason() is { } why ? CommandCatalog.Label(command) + ": " + why : null);

            void Execute()
            {
                // This invocation survives the popup's normal dismissal, but a new opening supersedes it.
                if (IsCurrentOpening()) StartThreadMediaCommand(command, id, origin,
                    () => opening == _threadMediaMenuRevision && IsCurrentSurface());
            }
        }
        Add("thread.tag-media", TagReason, TagLabel);
        Add("thread.stamp-media", StampReason, StampLabel);
    }

    private void InitializeThreadMediaSubmenu()
    {
        DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
        bool sideOpen = false;
        CascadingMenu submenu = ReaderMediaTools.UseOverflowSubmenu(ArchiveThreadMediaMenuButton, () => Texts.T("tags.quick.archive.menu"), () =>
        {
            ++_threadMediaMenuRevision;
            ContextMenuBuilder builder = new();
            if (_selectedThread is { } id && ReaderMediaTools.More is { } more)
                AddThreadMediaCommands(builder, id, more, () => sideOpen && more.IsChecked == true);
            else
                builder.Note(Texts.T("tags.quick.archive.threadNotLoaded"));
            return builder.ComposeItems();
        }, CommandCatalog.Get("thread.tag-media").Icon);
        submenu.SubmenuStateChanged += open =>
        {
            sideOpen = open;
            if (open) { Refresh(); refresh.Start(); }
            else refresh.Stop();
        };
        refresh.Tick += (_, _) => Refresh();
        void Refresh()
        {
            if (_ended) { refresh.Stop(); return; }
            foreach (MenuItem item in submenu.Row.Items.OfType<MenuItem>()) CommandBindings.Refresh(item);
        }
    }

    private void OnThreadMediaMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || sender is not Button button || PopupToggle.ConsumeActivation(button) || _selectedThread is not { } id) return;
        using var measurement = PerformanceDiagnostics.Measure("archive.thread-media.toolbar-menu");
        Control anchor = ToolbarPopupAnchor(button, ReaderMediaTools, VisibleMediaList);
        if (anchor is Avalonia.Controls.Primitives.ToggleButton more) more.IsChecked = false;
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("tags.quick.archive.menu"));
        ContextMenu menu = new();
        DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
        ++_threadMediaMenuRevision;
        StartArchiveMenuRefresh(menu, refresh);
        AddThreadMediaCommands(builder, id, anchor, () => IsArchiveMenuOpening(menu, refresh));
        builder.Populate(menu);
        refresh.Tick += (_, _) =>
        {
            foreach (MenuItem item in MediaMenuBuilder.MenuItems(menu)) CommandBindings.Refresh(item);
        };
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
        StartThreadMediaCommand(command, id, origin, keyContext == "archive"
            ? () => ThreadMediaListIsCurrent(id, origin)
            : () => ArchiveMediaTab.IsSelected && ReferenceEquals(origin, VisibleMediaList));
        return true;
    }

    private void StartThreadMediaCommand(string command, ResourceId? id, Control origin, Func<bool> surfaceCurrent)
    {
        bool stamp = command == "thread.stamp-media";
        if ((ThreadMediaBlocked(id) ?? (stamp ? StampBlocked() : null)) is { } reason)
        {
            Message(reason);
            return;
        }
        ArchivedThreadView thread = _thread!;
        IReadOnlyList<ArchiveAssetRow> rows = _shownMedia;
        Func<bool> viewCurrent = CaptureMediaSelectionAction();
        TopLevel? root = TopLevel.GetTopLevel(origin);
        bool Current() => viewCurrent() && surfaceCurrent() && origin.IsEffectivelyVisible && TopLevel.GetTopLevel(origin) == root;
        // Wait for the menu to return focus before the popover records its origin.
        Dispatcher.UIThread.Post(() => OpenActions.Start(RunAsync, command), DispatcherPriority.Input);

        async Task RunAsync()
        {
            if (!Current() || ThreadMediaBlocked(id) != null) return;
            MediaSelectionProjection projection = GetMediaSelectionProjection(thread, retryFailure: true);
            CancellationToken token = projection.Cancellation.Token;
            ArchiveMediaSelection.MediaCount count = await GetThreadMediaCount(projection, rows);
            if (!Current() || token.IsCancellationRequested || ThreadMediaBlocked(id) != null) return;
            IReadOnlyList<GalleryEntry> entries = await projection.Entries;
            if (stamp) await ApplyArchiveStampAsync(thread, rows, entries, count, Current, token);
            else await TagMediaSelectionAsync(thread, rows, entries, origin, threadCount: count, current: Current, token: token);
        }
    }
}
