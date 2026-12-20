using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private ViewFlyout? _readerQuickSettings;
    private readonly TextBlock _readerViewLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private QuickSettingsApplier? _readerViewApplier;
    private long _readerEditRevision;
    private readonly Dictionary<string, string> _readerViewEdits = new(StringComparer.Ordinal);

    internal QuickSettingsHost? QuickSettingsHost { get; set; }
    internal bool IsQuickSettingsOpen => _readerQuickSettings?.IsOpen == true;
    internal ViewFlyout? ReaderQuickSettings => _readerQuickSettings;
    internal bool IsReaderSettingsMarked => !_readerView.IsDefault;

    internal void OpenReaderQuickSettings()
    {
        if (_ended || IsReaderDialogOpen || IsFilenameSearchOpen || QuickSettingsHost is not { } host) return;
        if (DismissReaderQuickSettings()) return;
        _readerQuickSettings ??= CreateReaderView(host);
        Control anchor = ToolbarPopupAnchor(ReaderSettingsOpen, ReaderToolbar, ReaderToolbar);
        if (ReferenceEquals(anchor, ReaderToolbar.More)) ReaderToolbar.More!.IsChecked = false;
        _readerQuickSettings.Show(anchor);
    }

    private ViewFlyout CreateReaderView(QuickSettingsHost host)
    {
        _readerViewApplier = new(host.SaveAsync, host.Debounce);
        _readerViewApplier.Applied += ids => host.Applied?.Invoke(ids);
        _readerViewApplier.Failed += (_, error) =>
        {
            if (!_ended) Message(Texts.T("quicksettings.failed", UserFacingError.Report(error, "Applying the reader view")), true);
        };
        ViewFlyout view = new("ReaderViewFlyout", () => ReadReaderView(host.CurrentConfig()), ApplyReaderView,
            "quicksettings.reader.all", () => host.ShowAllSettings?.Invoke(SettingsFieldId.ReaderColorScheme));
        view.Flyout.Opened += (_, _) => Present(true);
        view.Flyout.Closed += (_, _) =>
        {
            Present(false);
            if (_readerViewApplier is { } applier) OpenActions.Start(applier.FlushAsync, "reader.view.flush");
        };
        view.Surface.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && !ShortcutService.IsCapturing && !ReaderInputIsComposing(e.Source)
                && (CommandBindings.IsTextSafeChord(e) || !CommandRouter.IsNativeInput(e.Source, e.Key))
                && MatchesReaderQuickSettings(e))
                e.Handled = DismissReaderQuickSettings();
        }, RoutingStrategies.Bubble);
        return view;

        void Present(bool open)
        {
            PopupToggle.Present(ReaderSettingsOpen, open);
            if (ReferenceEquals(view.Flyout.Target, ReaderToolbar.More) && ReaderToolbar.More is { } more)
                PopupToggle.Present(more, open);
        }
    }

    private bool MatchesReaderQuickSettings(KeyEventArgs e)
    {
        var shortcuts = ShortcutService.Current;
        // Reader-wide bindings also run in the detached reader. Find is only available there.
        return shortcuts.Matches(e, "reader.quick-settings", "reader")
            && (!_largeReader || shortcuts.Matches(e, "reader.quick-settings", "large-reader"));
    }

    private const string ThreadListViewId = "archive.thread-list.toggle";
    private const string MediaSidebarViewId = "reader.sidebar.toggle";
    private const string FollowLiveViewId = "watch.follow-live";
    private const string ReaderViewResetId = "reader.view.reset";
    private const string ThreadLeftViewId = "archive.threadList.left", ThreadRightViewId = "archive.threadList.right";

    internal static readonly string[] ReaderViewFieldIds =
    [
        SettingsFieldId.ReaderPostWidth, SettingsFieldId.ReadingFontSize, SettingsFieldId.ReaderSpoilers,
        SettingsFieldId.ReaderExpandReplies, SettingsFieldId.ReaderColorScheme,
        SettingsFieldId.ReaderInlineVideoAutoplayMuted, SettingsFieldId.GalleryVideoRepeat, SettingsFieldId.VideoStartMuted
    ];

    internal ViewFlyoutModel ReadReaderView(Config config)
    {
        bool panelOn = MediaSidebarEnabled;
        bool locked = ReaderMedia.SidebarLayoutLocked;
        string? lockedReason = locked ? Texts.T("media.layout.lockedReason") : null;
        string? threadReason = !CanToggleThreadList ? Texts.T("view.threadsUnavailable") : null;
        string? threadPositionReason = lockedReason ?? threadReason
            ?? (ThreadListHiddenNow ? Texts.T("view.showThreadsFirst") : null);
        string? mediaPositionReason = lockedReason ?? (!panelOn ? Texts.T("media.layout.panelPlacement.needsPanel") : null);
        var room = MediaSidebarPlacementRoom();
        LayoutMenuRow[] placements = MediaLayoutMenu.PlacementRows(ReaderMedia.SidebarPlacement,
            ReaderMedia.SidebarRight ? MediaPanelSide.Right : MediaPanelSide.Left,
            id => mediaPositionReason ?? MediaLayoutMenu.PlacementRoomDisabledReason(id, room)).ToArray();
        List<LayoutMenuRow> threadPositions = [];
        void AddPosition(string id, ThreadListEdge edge, PanelDragEdge icon) =>
            threadPositions.Add(new(LayoutMenuRowKind.Choice, id, Texts.T(id))
            {
                IconKey = PanelDragZones.Icon(icon), Checked = ArchiveThreadListEdgePreference == edge,
                DisabledReason = threadPositionReason
            });
        AddPosition(ThreadLeftViewId, ThreadListEdge.Left, PanelDragEdge.Left);
        AddPosition(ThreadRightViewId, ThreadListEdge.Right, PanelDragEdge.Right);
        if (ThreadStripOffered)
        {
            AddPosition("archive.threadList.top", ThreadListEdge.Top, PanelDragEdge.Top);
            AddPosition("archive.threadList.bottom", ThreadListEdge.Bottom, PanelDragEdge.Bottom);
        }
        ReaderViewOption? live = _viewOptions.Find(option => option.CommandId == FollowLiveViewId);
        List<ViewRow> shows =
        [
            Toggle(ThreadListViewId, Texts.T("archive.threadList.compact"), !ThreadListHiddenNow, threadReason),
            Toggle(MediaInfoSections.InfoKey, Texts.T(MediaInfoSections.InfoKey),
                _mediaSidebar is { } sidebar ? sidebar.InfoVisible
                    : ReaderMedia.SidebarPlacement is not (MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom)
                        && ((_largeReader ? ReaderSectionPreferences : ArchiveSectionPreferences) ?? new()).ShowsInfo(false), null),
            Toggle(MediaSidebarViewId, Texts.T("media.layout.panel"), panelOn,
                CanToggleMediaSidebar ? null : Texts.T("archive.command.busy"))
        ];
        if (_mediaSidebar?.CanConfigureAutomaticSections == true || _mediaSidebar == null
            && ReaderMedia.SidebarPlacement is not (MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom))
            shows.Insert(2, ViewRow.Switch(MediaInfoSections.AutomaticRow(_mediaSidebar?.AutomaticSections
                ?? ((_largeReader ? ReaderSectionPreferences : ArchiveSectionPreferences) ?? new()).UsesAutomaticSections)));
        if (live != null)
            shows.Add(Toggle(FollowLiveViewId, CommandCatalog.Label(FollowLiveViewId), live.IsChecked?.Invoke() == true,
                live.IsEnabled?.Invoke() == false ? LiveDisabledReason() : null));

        return new(
        [
            new("view.show", shows),
            new("view.arrange",
            [
                new(Texts.T("archive.threadList.compact"), ViewRowKind.Segment, threadPositions.ToArray()),
                new(Texts.T("media.layout.panel"), ViewRowKind.Segment, placements),
                ViewRow.Switch(MediaLayoutMenu.LockRow(locked))
            ]),
            new("view.posts",
            [
                Field(SettingsFieldId.ReaderPostWidth, ["view.fit", "view.full", "view.column"]),
                Field(SettingsFieldId.ReadingFontSize, ["view.size.small", "view.size.normal", "view.size.large"]),
                Field(SettingsFieldId.ReaderSpoilers, ["view.hide", "view.hover", "view.reveal"]),
                Field(SettingsFieldId.ReaderExpandReplies),
                Field(SettingsFieldId.ReaderColorScheme)
            ]),
            new("view.playback",
            [
                Field(SettingsFieldId.ReaderInlineVideoAutoplayMuted),
                Field(SettingsFieldId.GalleryVideoRepeat),
                Field(SettingsFieldId.VideoStartMuted)
            ])
        ], new(LayoutMenuRowKind.Action, ReaderViewResetId, Texts.T("view.reset"))
        { DisabledReason = locked ? Texts.T("media.layout.reset.locked") : null });

        string LiveDisabledReason()
        {
            ArchiveThreadSummary? summary = _latestReaderSummary;
            return FollowLiveReason(summary, summary != null && CanFollowLive?.Invoke(summary.Id) == true)
                ?? Texts.T(summary == null ? "reader.thread.openFirst" : "archive.command.busy");
        }

        static ViewRow Toggle(string id, string label, bool on, string? reason) =>
            ViewRow.Switch(new(LayoutMenuRowKind.Toggle, id, label) { Checked = on, DisabledReason = reason });

        ViewRow Field(string id, string[]? compactKeys = null)
        {
            QuickSettingField field = MeowChan.Desktop.ReaderQuickSettings.Setting(id);
            string label = Texts.T(field.LabelKey);
            string value = _readerViewEdits.GetValueOrDefault(id) ?? field.Read(config);
            if (field is not QuickChoiceField choices)
                return Toggle(id, label, value == bool.TrueString, null);
            ViewRowKind kind = choices.Choices.Count > 5 ? ViewRowKind.Combo : ViewRowKind.Segment;
            return new(label, kind, choices.Choices.Select((choice, index) =>
                new LayoutMenuRow(LayoutMenuRowKind.Choice, id + ":" + choice.Value,
                    compactKeys == null ? choice.Label : Texts.T(compactKeys[index]))
                { Checked = choice.Value == value, Group = choice.Value, Hint = choice.Label,
                  AccessibleName = compactKeys == null ? null : choice.Label }).ToArray());
        }
    }

    private void ApplyReaderView(LayoutMenuRow row)
    {
        switch (row.Id)
        {
            case ReaderViewResetId: OpenActions.Start(ResetReaderViewAsync, "reader.view.reset"); return;
            case ThreadListViewId: ToggleThreadList(); return;
            case MediaSidebarViewId: ToggleMediaSidebar(); return;
            case FollowLiveViewId: ToggleReaderViewOption(FollowLiveViewId); return;
            case "archive.threadList.top" when ThreadStripOffered: MoveThreadList(ThreadListEdge.Top); return;
            case "archive.threadList.bottom" when ThreadStripOffered: MoveThreadList(ThreadListEdge.Bottom); return;
            case ThreadLeftViewId: MoveThreadList(ThreadListEdge.Left); return;
            case ThreadRightViewId: MoveThreadList(ThreadListEdge.Right); return;
            case MediaInfoSections.InfoKey: EnsureMediaSidebar().ToggleInfoPanel(); return;
            case MediaInfoSections.AutomaticKey: EnsureMediaSidebar().SetAutomaticSections(!row.Checked); return;
            case MediaLayoutMenu.LockId: SetMediaSidebarLayoutLock(!ReaderMedia.SidebarLayoutLocked); return;
        }
        if (MediaLayoutMenu.PanelPlacementRowIds.Contains(row.Id))
        {
            // A saved fixed edge can leave a cold sidebar collapsed until the user picks a fitting edge.
            if (_sidebarDock == null) EnsureMediaSidebar();
            _sidebarDock?.Apply(row);
            return;
        }

        string fieldId = row.Id.Split(':', 2)[0];
        QuickSettingField field = MeowChan.Desktop.ReaderQuickSettings.Setting(fieldId);
        string value = row.Group ?? (!row.Checked).ToString();
        if (row.Kind == LayoutMenuRowKind.Choice && row.Checked) return;
        if (_readerViewApplier?.Set(field, value) != true) return;
        _readerViewEdits[fieldId] = value;
        long revision = ++_readerEditRevision;
        OpenActions.Start(() => ClearConfirmedReaderEditsAsync(revision), "reader.view.apply");
    }

    private async Task ClearConfirmedReaderEditsAsync(long revision)
    {
        // Wait for the complete batch so a slower save never replaces a newer value in the controls.
        if (_readerViewApplier is not { } applier) return;
        await applier.FlushAsync();
        if (revision != _readerEditRevision) return;
        _readerViewEdits.Clear();
        RefreshReaderViewFlyout();
    }

    private async Task ResetReaderViewAsync()
    {
        if (QuickSettingsHost is not { } host || ReaderMedia.SidebarLayoutLocked) return;
        bool largeReader = _largeReader;
        await FlushQuickSettingsAsync();
        Config defaults = new();
        await host.SaveAsync(config =>
        {
            foreach (string id in ReaderViewFieldIds)
            {
                QuickSettingField field = MeowChan.Desktop.ReaderQuickSettings.Setting(id);
                if (field.TryCreateChange(field.Read(defaults), out Action<Config> change)) change(config);
            }
            config.ReaderMediaSidebarClosedWide = false;
            config.ReaderMediaSidebar = defaults.ReaderMediaSidebar;
            config.ReaderMediaSidebarScope = defaults.ReaderMediaSidebarScope;
            config.ReaderMediaSidebarPlacement = defaults.ReaderMediaSidebarPlacement;
            config.ReaderMediaSidebarSide = defaults.ReaderMediaSidebarSide;
            if (largeReader)
            {
                config.ReaderLargeThreadListShown = defaults.ReaderLargeThreadListShown;
                config.ReaderSections = config.ReaderSections.RestoreAutomatic();
            }
            else
            {
                config.ArchiveThreadListHidden = defaults.ArchiveThreadListHidden;
                config.ArchiveSections = config.ArchiveSections.RestoreAutomatic();
            }
            config.ArchiveThreadListRight = defaults.ArchiveThreadListRight;
        });
        if (_ended) return;
        if (largeReader) ReaderSectionPreferences = (ReaderSectionPreferences ?? new()).RestoreAutomatic();
        else ArchiveSectionPreferences = (ArchiveSectionPreferences ?? new()).RestoreAutomatic();
        if (_largeReader == largeReader)
            _mediaSidebar?.ConfigureStageSections(largeReader ? ReaderSectionPreferences : ArchiveSectionPreferences);
        if (largeReader) ReaderLargeThreadListShownPreference = defaults.ReaderLargeThreadListShown;
        else ArchiveThreadListHiddenPreference = defaults.ArchiveThreadListHidden;
        ArchiveThreadListRightPreference = defaults.ArchiveThreadListRight;
        if (FollowLive) await SetFollowLiveAsync(false);
        host.Applied?.Invoke([.. ReaderViewFieldIds, SettingsFieldId.ReaderMediaSidebar,
            SettingsFieldId.ReaderMediaSidebarScope, SettingsFieldId.ReaderMediaSidebarPlacement, SettingsFieldId.ReaderMediaSidebarSide]);
    }

    internal Action CaptureReaderSettingsReturn(Func<bool> isShown)
    {
        ReaderAnchor? anchor = CaptureReaderAnchor();
        int contentRequest = _contentRequest;
        bool Current() => !_ended && contentRequest == _contentRequest && isShown();
        return () => OpenActions.Start(async () =>
        {
            if (!Current()) return;
            if (anchor != null) await RestoreReaderAnchorAsync(anchor, restoreFocus: false, stillRequested: Current, preserveTab: true);
            if (!Current()) return;
            if (ArchiveReferencesTab.IsSelected) ArchiveReferences.Focus();
            else FocusSelectedPostOrList();
            EnsureLargeReaderFocus();
        }, "reader.settings.return");
    }

    private bool DismissReaderQuickSettings()
    {
        if (_readerQuickSettings is not { IsOpen: true } view) return false;
        view.Hide();
        return true;
    }

    private void OnReaderSettingsClick(object? sender, RoutedEventArgs e) => OpenReaderQuickSettings();

    internal Task FlushQuickSettingsAsync() => Task.WhenAll(_readerViewApplier?.FlushAsync() ?? Task.CompletedTask,
        _readerFontApplier?.FlushAsync() ?? Task.CompletedTask);

    private void CloseQuickSettings()
    {
        _readerQuickSettings?.Dispose();
        _readerQuickSettings = null;
    }

    internal void RefreshReaderViewFlyout() => _readerQuickSettings?.Refresh();

    private void RefreshReaderSettings()
    {
        if (_ended) return;
        UpdateReaderSettingsButton();
        PostFilterWindow?.RefreshSessionOptions();
        RefreshReaderViewFlyout();
    }

    private void UpdateReaderSettingsButton()
    {
        const string command = "reader.quick-settings";
        string context = _largeReader && CommandCatalog.ShortcutTooltipDisplay(command, "reader") != null
            ? "large-reader" : "reader";
        ViewFlyout.LocalizeTrigger(ReaderSettingsOpen, _readerViewLabel, command, context);
        PopupToggle.Present(ReaderSettingsOpen, IsQuickSettingsOpen);
        LocalizePostFilterButton();
    }

    private void InitializeReaderSettingsButton()
    {
        PopupToggle.Prepare(ReaderSettingsOpen);
        ViewFlyout.SetTrigger(ReaderSettingsOpen, _readerViewLabel);
        CommandBindings.ShowIconBeforeText(ReaderPostFiltersOpen, "filter");
    }
}
