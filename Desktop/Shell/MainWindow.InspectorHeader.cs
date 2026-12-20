using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _inspectorSingleLineHead;
    private double _inspectorHeaderStageSpace;
    private double InspectorHeadWidth => Math.Max(0, InspectorLayout.Bounds.Width - _inspectorHeaderStageSpace);
    private bool InspectorHeadBesideStage => _inspectorHeaderStageSpace > 0;
    private double InspectorListHeight => InspectorHeadBesideStage
        ? InspectorLayout.RowDefinitions[3].ActualHeight : InspectorPreviewSlot.Bounds.Height;

    // Span the existing preview slot so the player, its flyouts and its focus stay mounted.
    // Only the list needs to start below the title and tabs. Both tabs use the same split.
    private void FitInspectorHeadBesideStage(double stageWidth)
    {
        double space = stageWidth > 0 ? stageWidth + DetailsDockRules.Grip : 0;
        if (space > 0 && InspectorLayout.Bounds.Width - space < ThreadPreviewRules.SplitPostsMinimum - 1) space = 0;
        if (_inspectorHeaderStageSpace != space)
        {
            _inspectorHeaderStageSpace = space;
            bool beside = InspectorHeadBesideStage;
            Grid.SetRow(InspectorPreviewSlot, beside ? 0 : 3);
            Grid.SetRowSpan(InspectorPreviewSlot, beside ? 4 : 1);
            InspectorHeader.ZIndex = InspectorPreviewHeader.ZIndex = InspectorMediaSection.ZIndex = beside ? 1 : 0;
            InspectorHeader.Margin = new Thickness(12, 4, 12 + space, 0);
            InspectorMediaSection.Margin = new Thickness(12, 0, 12 + space, 0);
            InspectorPreviewHeader.Margin = new Thickness(4, 0, 4 + space, 0);
            ArrangeInspectorHeader();
        }
        double top = InspectorHeadBesideStage ? Math.Max(0, InspectorLayout.Bounds.Height - InspectorListHeight) : 0;
        InspectorPostListHost.Margin = new Thickness(0, top, 0, 0);
        InspectorMediaGrid.Margin = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4 + top,
            WorkspaceMetrics.Space8, WorkspaceMetrics.Space4);
    }
    private DeferredLayoutUpdate? _inspectorHeaderLayoutUpdate;
    private Button? _inspectorHeaderInMedia;
    private string? PresentedInspectorTitle => InspectorThreadTitleLink.Text ?? InspectorTitle.Text;

    private void PresentDownloadsHeaderLinks(ThreadRow? row, string? title = null)
    {
        InspectorTitle.IsVisible = row == null;
        InspectorThreadTitleLink.IsVisible = row != null && AllowsInspectorThread(row.Snapshot.Id);
        InspectorSource.IsVisible = row == null;
        if (row == null || !InspectorThreadTitleLink.IsVisible)
        {
            InspectorOriginLinks.Present(null, null);
            ToolTip.SetTip(InspectorOriginLinks, null);
            InspectorThreadTitleLink.Present(null);
            SetInspectorText(InspectorTitle, row == null ? title : null);
            SetInspectorTip(InspectorTitle, null);
            return;
        }

        SetInspectorText(InspectorTitle, null);
        SetInspectorTip(InspectorTitle, null);
        ResourceId thread = row.Snapshot.Id;
        bool Current() => !_isClosing && _restoreCompleted && !_sessionRowsApplying && !WorkspaceCommandBusy
            && _selectedPage == WorkspacePage.Downloads && !_largeReaderOpen && !_galleryCoversWorkspace
            && DownloadsDetailsVisible && SingleSelectedThread() is { } selected && selected.WatchId == row.WatchId
            && selected.Snapshot.Id == thread && AllowsInspectorThread(thread);
        void Read(Control origin) => OpenActions.Start(() => OpenDownloadReaderAsync(thread, origin), "thread.read");
        Action filter = OriginLinkMenus.Guard(Current, () => ShowThreadInMedia(thread, title));
        InspectorThreadTitleLink.Present(new(title ?? DownloadThreadTitle(row.Snapshot), Texts.T("media.link.downloadThread"), (row.WatchId, thread),
            (origin, alternate) => { if (!Current()) return; if (alternate) filter(); else Read(origin); },
            origin => Current() ? ComposeDownloadHeaderMenu(row, title ?? string.Empty, origin, Current) : null));
        InlineLinkTarget board = OriginLinkMenus.Board(thread, Current, () => ShowBoardInMedia(thread),
            (origin, current) => BuildBoardMediaMenu(thread, origin, current));
        InlineLinkTarget? post = thread.Thread is { } number
            ? OriginLinkMenus.PostNumber(number, (row.WatchId, thread), Texts.T("media.link.post"), Current,
                origin => OpenActions.Start(async () =>
                {
                    if (!await OpenInspectorPostAsync(number, origin) && Current()) await OpenDownloadReaderAsync(thread, origin);
                }, "inspector.read-post"),
                () => PostMenuText.Link(thread, row.Url, number))
            : null;
        InspectorOriginLinks.Present(board, post);
    }

    private ContextMenuBuilder? ComposeDownloadHeaderMenu(ThreadRow row, string title, Control origin, Func<bool> current)
    {
        DownloadMenuTarget? target = CaptureDownloadMenu(false);
        if (target == null || target.LeadWatch != row.WatchId || target.Threads.Length != 1) return null;
        var menu = new ContextMenuBuilder().Named(Texts.T("nav.downloads"));
        void Add(string id, Action action, bool available = true) =>
            menu.Command(id, OriginLinkMenus.Guard(current, action), available, keyContext: "downloads");

        Add("thread.read", () => OpenActions.Start(() => OpenFrozenReaderAsync(target, origin), "thread.read"), !NothingCaptured(row));
        Add("gallery.open", () => OpenActions.Start(() => OpenGalleryAsync(target.Lead, origin: origin), "gallery.open"));
        Add("thread.show-in-media", () => ShowThreadInMedia(target.Lead, title));
        menu.Section();
        menu.Item("media.link.copyTitle", Texts.T("media.link.copyTitle"),
            OriginLinkMenus.Guard(current, () => OriginLinkMenus.Copy(origin, title)), icon: "copy");
        Add("selection.copy-links", () => OpenActions.Start(() => CopyUrlsAsync(target.Urls), "selection.copy-links"), target.Urls.Length > 0);
        Add("location.open-folder", () => OpenWatchFolders(target.Lead, target.Folder), !string.IsNullOrEmpty(target.Folder));
        Add("location.open-source", () => OpenTarget(target.Url), OriginLinkMenus.WebAddress(target.Url) != null);
        ThirdPartyThreadArchiveMenu.Add(menu, target.Lead, address => { if (current()) OpenThirdPartyArchive(address); }, current);
        return menu;
    }

    private void PresentDownloadsHeaderActions(double width)
    {
        if (_inspectorHeaderInMedia == null)
        {
            _inspectorHeaderInMedia = MediaCompactHeader.CreateStageCommand("DownloadsHeaderInMedia", "grid", () =>
            {
                if (SingleSelectedThread() is { } thread && !WorkspaceCommandBusy)
                    ShowThreadInMedia(thread.Snapshot.Id, DownloadThreadTitle(thread.Snapshot));
            });
            InspectorHeaderButtons.Children.Insert(InspectorHeaderButtons.Children.IndexOf(InspectorReadPosts), _inspectorHeaderInMedia);
            DockStageMetrics.SizeAction(InspectorReadPosts, DockStageMetrics.CompactControl);
        }

        // The title menu carries the same command when the header needs the space for its origin links.
        _inspectorHeaderInMedia.IsVisible = width >= InspectorInfoNarrowWidth
            && (!InspectorHeadBesideStage || width >= _config.DownloadsInfoLayout.HeaderWidth)
            && InspectorSelection.IsVisible && SingleSelectedThread() != null;
        _inspectorHeaderInMedia.IsEnabled = _restoreCompleted && !WorkspaceCommandBusy;
        bool wide = width >= _config.DownloadsInfoLayout.HeaderLabelsWidth;
        MediaCompactHeader.PresentStageCommand(_inspectorHeaderInMedia, "media.stage.inMedia", "thread.show-in-media", "downloads", wide);
        if (InspectorReadPosts.Content is IconLabel read)
        {
            read.Label.IsVisible = wide;
            read.ShowLabel = wide;
            InspectorReadPosts.Width = wide
                ? Math.Ceiling(read.WidthForLabel(true)) + 2 * WorkspaceMetrics.Space8 : DockStageMetrics.CompactControl;
        }
        bool transferLayoutFocus = DownloadsDockLayoutButton.IsFocused && UseDownloadsDockSubmenu;
        DownloadsDockLayoutButton.IsVisible = !UseDownloadsDockSubmenu;
        if (transferLayoutFocus) InspectorMoreActions.Focus();
        string layoutLabel = Texts.T("media.layout.name");
        AutomationProperties.SetName(DownloadsDockLayoutButton, layoutLabel);
        ToolTip.SetTip(DownloadsDockLayoutButton, layoutLabel);
    }

    private void OnInspectorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) QueueInspectorHeaderLayout();
    }

    private void QueueInspectorHeaderLayout() => (_inspectorHeaderLayoutUpdate ??= new(() =>
    {
        if (_workspaceInitialized && !_isClosing) ArrangeInspectorHeader();
    })).Request();

    private void ArrangeInspectorHeader()
    {
        if (InspectorMoreActions.Flyout?.IsOpen == true) return;
        double width = InspectorHeadWidth;
        PresentDownloadsHeaderActions(width);
        bool compactSplit = InspectorHeadBesideStage && width < _config.DownloadsInfoLayout.HeaderWidth;
        bool singleLine = compactSplit || _downloadsDetailsBar || (_downloadsDetailsAtBottom && width >= _config.DownloadsInfoLayout.HeaderWidth);
        _inspectorSingleLineHead = singleLine;
        InspectorHeader.Height = singleLine ? 40 : double.NaN;
        // The 32 DIP buttons share the 48 DIP title axis inside the 40 DIP single-line header.
        InspectorHeaderButtons.VerticalAlignment = singleLine ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        // Keep the title single-line across Info, Posts and Media so the tab strip stays vertically aligned.
        InspectorTitle.TextWrapping = InspectorThreadTitleLink.TextWrapping = TextWrapping.NoWrap;
        InspectorTitle.TextTrimming = InspectorThreadTitleLink.TextTrimming = TextTrimming.CharacterEllipsis;
        InspectorTitle.MaxLines = InspectorThreadTitleLink.MaxLines = 1;
        Size buttons = InspectorHeaderButtons.Bounds.Size;
        double buttonsWidth = buttons.Width > 0 ? buttons.Width : WorkspaceMetrics.InputHeight;
        Grid.SetColumnSpan(InspectorSelection, singleLine ? 1 : 2);
        InspectorSelection.Margin = singleLine ? default : new Thickness(0, 0, InspectorHeadEndInset, WorkspaceMetrics.Space4);
        InspectorTitleRow.Margin = singleLine ? new Thickness(0, 0, WorkspaceMetrics.Space4, 0) : default;
        InspectorTitleLine.Margin = singleLine ? default : new Thickness(0, 0, buttonsWidth, 0);
        InspectorTitleLine.MinHeight = singleLine ? 0 : Math.Max(buttons.Height, WorkspaceMetrics.InputHeight);
        InspectorTitleRow.Height = singleLine ? DockStageMetrics.HeaderHeight : double.NaN;
        Grid.SetColumnSpan(InspectorTitleRow, singleLine ? 1 : 3);
        Grid.SetRow(InspectorActionRow, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorActionRow, singleLine ? 2 : 0);
        Grid.SetColumnSpan(InspectorActionRow, singleLine ? 1 : 2);
        InspectorSelectionHeader.RowSpacing = 0;
        double actionTop = singleLine ? 0 : WorkspaceMetrics.Space4;
        InspectorActionRow.Margin = new Thickness(0, actionTop, 0, 0);
        InspectorBarStatistics.Margin = new Thickness(WorkspaceMetrics.Space4, actionTop, 0, 0);
        Grid.SetRow(InspectorBarStatistics, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorBarStatistics, singleLine ? 1 : 2);
        double chrome = Math.Max(buttonsWidth, _downloadsDetailsAtBottom ? (_downloadsDetailsFullHeight ? 170 : 96) : 32);
        double barSummary = _downloadsDetailsBar && InspectorSelection.IsVisible ? 106 : 0;
        double favoriteWidth = InspectorFavoriteWidth();
        double actionBudget = Math.Max(170, width - chrome - barSummary - 20 - DownloadsTitleLine.MinimumTitleWidth
            - favoriteWidth - 24);
        if (_downloadsDetailsAtBottom && width < 850) actionBudget = Math.Min(actionBudget, 310);
        if (compactSplit)
            actionBudget = Math.Max(WorkspaceMetrics.InputHeight, width - chrome - favoriteWidth
                - DownloadsTitleLine.MinimumTitleWidth - 2 * WorkspaceMetrics.Space12 - WorkspaceMetrics.Space4);
        bool coreActionsOptional = compactSplit || !singleLine || _downloadsDetailsBar;
        InspectorActionRow.PreferOptionalLabels = !coreActionsOptional;
        if (ActionLabelRow.GetOptional(InspectorReadPosts) != coreActionsOptional)
        {
            foreach (Button action in new[] { InspectorReadPosts, InspectorCheckButton })
            {
                ActionLabelRow.SetOptional(action, coreActionsOptional);
                action.IsVisible = ActionLabelRow.GetOffered(action);
            }
        }

        // The expanded one-line head leaves the numbers to the tab row.
        MoveInspectorControl(InspectorCondensedStatistics, singleLine && !_downloadsDetailsBar ? InspectorTabStatistics : InspectorBarStatistics);
        ArrangeInspectorTabs();
        RefreshInspectorCondensedStatistics();
        if (_downloadsDetailsBar && InspectorCondensedStatistics.IsVisible)
        {
            double progressWidth = MeasureInspectorHeaderText(InspectorCondensedStatistics.Text!, InspectorCondensedStatistics);
            double room = InspectorLayout.Bounds.Width - InspectorHeader.Margin.Left - InspectorHeader.Margin.Right - buttonsWidth
                - progressWidth - InspectorBarStatistics.Margin.Left - InspectorTitleRow.Margin.Right - favoriteWidth;
            actionBudget = Math.Clamp(room, WorkspaceMetrics.InputHeight, actionBudget);
        }
        InspectorActionRow.MaxWidth = singleLine ? actionBudget : double.PositiveInfinity;
    }

    private const double InspectorHeadEndInset = 4, InspectorTabSegmentWidth = 112;
    private double InspectorFavoriteWidth() => InspectorThreadFavorite.IsVisible
        ? InspectorThreadFavorite.Width + InspectorThreadFavorite.Margin.Right : 0;

    /// <summary>
    /// Gives every visible detail tab the same width: the whole row beside the settings button under the stacked head, a fixed
    /// segment width beside the statistics under the one-line head.
    /// </summary>
    private void ArrangeInspectorTabs()
    {
        double width = InspectorHeadWidth;
        bool statistics = _inspectorSingleLineHead && !_downloadsDetailsBar
            && (!InspectorHeadBesideStage || width >= _config.DownloadsInfoLayout.HeaderWidth);
        InspectorTabStatistics.IsVisible = statistics;
        int tabs = Math.Max(1, VisibleInspectorTabs().Length);
        GridLength segments = GridLength.Star;
        if (statistics)
        {
            double statsWidth = InspectorCondensedStatistics.IsVisible ? InspectorCondensedStatistics.MinWidth
                + InspectorTabStatistics.Margin.Left + InspectorTabStatistics.Margin.Right : 0;
            double retryWidth = InspectorTabProblemActions.IsVisible ? InspectorTabProblemActions.Bounds.Width : 0;
            double settingsWidth = InspectorMediaSettings.Bounds.Width + InspectorMediaSettings.Margin.Left + InspectorMediaSettings.Margin.Right;
            double room = InspectorLayout.Bounds.Width - InspectorPreviewHeader.Margin.Left - InspectorPreviewHeader.Margin.Right
                - statsWidth - retryWidth - settingsWidth;
            segments = new GridLength(Math.Min(Math.Min(tabs * InspectorTabSegmentWidth, Math.Max(80, width / 2)), Math.Max(0, room)));
        }
        if (InspectorTabsLayout.ColumnDefinitions[0].Width != segments) InspectorTabsLayout.ColumnDefinitions[0].Width = segments;
        GridLength rest = statistics ? GridLength.Star : new GridLength(0);
        if (InspectorTabsLayout.ColumnDefinitions[1].Width != rest) InspectorTabsLayout.ColumnDefinitions[1].Width = rest;
    }

    private static void MoveInspectorControl(Control control, Panel host)
    {
        if (ReferenceEquals(control.Parent, host)) return;
        (control.Parent as Panel)?.Children.Remove(control);
        host.Children.Add(control);
    }

    private string[] _inspectorStatsParts = [];
    private string? _inspectorStatsShort;
    private string? _inspectorStatsDetails;

    private static string FormatInspectorCount(long count) => count.ToString("N0", Texts.Culture);

    private static double MeasureInspectorHeaderText(string text, TextBlock block)
    {
        if (text.Length == 0) return 0;
        var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        using TextLayout layout = new(text, typeface, block.FontSize, foreground: null, textWrapping: TextWrapping.NoWrap,
            flowDirection: block.FlowDirection, letterSpacing: block.LetterSpacing, fontFeatures: block.FontFeatures);
        return Math.Ceiling(layout.Width);
    }

    private void RefreshInspectorCondensedStatistics()
    {
        TextBlock block = InspectorCondensedStatistics;
        bool watcher = IsDownloadsWatcherTab;
        bool hasStatistics = watcher ? SelectedDownloadsWatcher is not null : GetWorkspaceSelection() is ThreadRow;
        bool wasVisible = block.IsVisible;
        block.IsVisible = hasStatistics && _inspectorStatsParts.Length > 0;
        bool inTabRow = _inspectorSingleLineHead && !_downloadsDetailsBar;
        InspectorBarStatistics.IsVisible = block.IsVisible && !inTabRow;
        if (!block.IsVisible || _inspectorStatsShort is not { } brief)
        {
            if (inTabRow && wasVisible) ArrangeInspectorTabs();
            return;
        }

        List<string> parts = new(_inspectorStatsParts);
        if (GetWorkspaceSelection() is ThreadRow row && SelectedThreads().Length == 1)
        {
            if (_inspectorThreadInfoKey?.Thread.Watch == row.WatchId && _inspectorThreadInfoKey?.Thread.Thread == row.Snapshot.Id)
            {
                if (_inspectorThreadFacts?.PostCount is int count)
                    parts.Add(Texts.T("detail.dock.posts", FormatInspectorCount(count)));
                if (!string.IsNullOrWhiteSpace(InspectorInfoStorage.Text) && InspectorInfoStorage.Text != "—")
                    parts.Add(InspectorInfoStorage.Text);
            }
            if (row.NextCheckText.Length > 0 && TimestampText.Detail(row.Snapshot.NextCheckAtUtc) is { } nextCheck)
                parts.Add(Texts.T("detail.infoNextCheck") + " " + nextCheck);
        }

        SetInspectorTip(block, watcher ? _inspectorStatsDetails : string.Join(" · ", parts) + Environment.NewLine + _inspectorStatsDetails);
        double minimum = MeasureInspectorHeaderText(brief, block);
        double budget = Math.Min(InspectorHeadWidth - 420, _downloadsDetailsBar ? 100 : 320);
        if (inTabRow) budget = Math.Min(budget, InspectorTabStatistics.Bounds.Width);
        double available = Math.Max(minimum, budget);
        bool minimumChanged = block.MinWidth != minimum;
        block.MinWidth = minimum;
        block.MaxWidth = available;
        if (inTabRow && (minimumChanged || !wasVisible)) ArrangeInspectorTabs();

        string visible = brief;
        for (int count = 1; count <= parts.Count; count++)
        {
            string candidate = string.Join(" · ", parts.Take(count));
            if (MeasureInspectorHeaderText(candidate, block) > available) break;
            visible = candidate;
        }
        SetInspectorText(block, visible);
    }
}
