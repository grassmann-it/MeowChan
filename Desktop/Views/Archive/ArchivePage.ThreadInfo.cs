using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;

namespace MeowChan;

// R15 (thread info): "Thread overview" is a popover with real facts about the open thread (identity, state, period, counts, own tags), the
// way to its media and external links, and the quick actions of the thread. "Jump to day" is its own, narrower page of the same popover
// (ReaderThreadDayOpen, command reader.jump-to-day): a month calendar with the days that have posts shaded by how busy they are. The numbers come from ReaderThreadOverview (pure, computed off the UI thread from
// the thread read the reader already holds); nothing here reads a file.
public partial class ArchivePage
{
    /// <summary>Which page of the popover a toolbar button opens.</summary>
    internal enum ThreadInfoPage { Overview, Days }

    private sealed record ThreadInfoItem(string Label, string PostId, string? Domain = null);

    private Flyout? _readerThreadInfo;
    private Button? _readerThreadInfoOrigin;

    private void InitializeReaderThreadInfo()
    {
        foreach (Button opener in new[] { ReaderThreadInfoOpen, ReaderThreadDayOpen })
        {
            PopupToggle.Prepare(opener);
            opener.Focusable = true;
        }
        VisibleThreadProjectionChanged += (_, _) => DismissReaderThreadInfo();
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => DismissReaderThreadInfo();
        ArchivePosts.PropertyChanged += (_, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty) DismissReaderThreadInfo();
        };
    }

    /// <summary>The popover is open (test and smoke seam).</summary>
    internal bool IsReaderThreadInfoOpen => _readerThreadInfo?.IsOpen == true;
    internal Control? ReaderThreadInfoContent => _readerThreadInfo?.Content as Control;

    private bool DismissReaderThreadInfo()
    {
        if (_readerThreadInfo is not { } flyout) return false;
        flyout.Hide();
        return true;
    }

    private HashSet<string> CaptureReaderRevealedSpoilers() => ArchivePosts.ItemsSource is ReaderPostRows rows
        ? rows.Materialized.Where(row => row.SpoilersRevealed).Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
        : new(StringComparer.Ordinal);

    private void OnReaderThreadInfoClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button origin)
            OpenReaderThreadInfo(origin, ReferenceEquals(origin, ReaderThreadDayOpen) ? ThreadInfoPage.Days : ThreadInfoPage.Overview);
    }

    /// <summary>
    /// Opens the popover at <paramref name="origin"/> (or under More when the button is folded away). The button that opened it closes it again;
    /// the other opener switches to its own page instead of just closing the one that is open.
    /// </summary>
    internal void OpenReaderThreadInfo(Button origin, ThreadInfoPage page, Control? menuAnchor = null)
    {
        if (_ended || IsReaderDialogOpen) return;
        if (_readerThreadInfo != null)
        {
            bool same = ReferenceEquals(_readerThreadInfoOrigin, origin);
            DismissReaderThreadInfo();
            if (same) return;
        }

        if (VisibleThreadProjection is not { } projection)
        {
            Message(Texts.T(IsProjectionPending ? "readerThreadInfo.loading" : "readerThreadInfo.empty"));
            return;
        }

        bool daysOnly = page == ThreadInfoPage.Days;
        string? shownPostId = (ArchivePosts.SelectedItem as ArchivePostRow)?.Id;
        Control anchor = menuAnchor ?? ToolbarPopupAnchor(origin, ReaderToolbar, ReaderThreadOpen);
        if (menuAnchor == null && InReaderThreadMenu(origin))
            anchor = ToolbarPopupAnchor(ReaderThreadOpen, ReaderToolbar, ReaderToolbar);
        if (ReferenceEquals(anchor, ReaderToolbar.More)) ReaderToolbar.More!.IsChecked = false;

        bool hideMedia = _readerView.HideMedia;
        ReaderSpoilerMode spoilerMode = ReaderSpoilerModePreference;
        HashSet<string> revealedSpoilers = CaptureReaderRevealedSpoilers();
        bool CurrentProjection() => ReferenceEquals(VisibleThreadProjection, projection)
            && hideMedia == _readerView.HideMedia && spoilerMode == ReaderSpoilerModePreference;

        ArchiveThreadSummary summary = projection.Thread.Summary;
        ThreadInfoSurface surface = new(daysOnly, Texts.T(daysOnly ? "readerThreadInfo.openDay" : "readerThreadInfo.open"),
            IdentityLine(summary.Id), summary.SourceState, ReaderDayCalendarWidthPreference);
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = surface,
            OverlayInputPassThroughElement = anchor
        };
        flyout.FlyoutPresenterClasses.Add("reader-thread-info");
        bool jumping = false;
        surface.CloseRequested += () => flyout.Hide();
        surface.JumpRequested += postId => OpenActions.Start(async () =>
        {
            if (!CurrentProjection()) return;
            jumping = true;
            flyout.Hide();
            await FocusPostAsync(postId, interactionRevision: null, stillRequested: CurrentProjection);
        }, "reader.threadInfo.jump");
        surface.DaysRequested += () =>
        {
            flyout.Hide();
            OpenReaderThreadInfo(ReaderThreadDayOpen, ThreadInfoPage.Days, menuAnchor);
        };
        if (!daysOnly) surface.SetActions(BuildThreadInfoActions(flyout, summary));

        flyout.Opened += (_, _) =>
        {
            PopupToggle.Present(origin, true);
            if (!ReferenceEquals(anchor, origin) && anchor is Button anchorButton) PopupToggle.Present(anchorButton, true);
        };
        flyout.Closed += (_, _) =>
        {
            PopupToggle.Present(origin, false);
            if (!ReferenceEquals(anchor, origin) && anchor is Button anchorButton) PopupToggle.Present(anchorButton, false);
            if (ReferenceEquals(_readerThreadInfo, flyout))
            {
                _readerThreadInfo = null;
                _readerThreadInfoOrigin = null;
            }
            if (!jumping) ReturnFocusFromToolbarPopup(anchor, ReaderToolbar, ArchiveReaderPane, () => FocusReaderThreadMenu(anchor));
        };

        _readerThreadInfo = flyout;
        _readerThreadInfoOrigin = origin;
        flyout.ShowAt(anchor);
        if (!flyout.IsOpen)
        {
            if (ReferenceEquals(_readerThreadInfo, flyout))
            {
                _readerThreadInfo = null;
                _readerThreadInfoOrigin = null;
            }
            return;
        }

        ReaderThreadStatus status = daysOnly ? ReaderThreadStatus.Unknown : CaptureReaderThreadStatus();
        ReaderThreadStoredFile[]? files = daysOnly || _mediaLoading ? null : _assets.Where(row => row.Asset.IsCurrent)
            .Select(row => new ReaderThreadStoredFile(
                SavedMediaTypes.Classify(row.Asset.OriginalFileName ?? row.Asset.Path), row.Asset.Length)).ToArray();
        OpenActions.Start(() => LoadReaderThreadInfoAsync(flyout, surface, projection, daysOnly, hideMedia, spoilerMode,
            revealedSpoilers, files, status, shownPostId, CurrentProjection), "reader.threadInfo");
    }

    private static string IdentityLine(ResourceId id) =>
        id.Source + " /" + id.Board + "/" + (id.Thread is { Length: > 0 } thread ? " · #" + thread : "");

    private ReaderThreadStatus CaptureReaderThreadStatus()
    {
        ArchiveThreadSummary? summary = _thread?.Summary;
        string[] tags = summary == null || _privateTags == null ? []
            : _privateTags.TagsOf(summary.Id).Select(tag => tag.Name.Display)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        return new ReaderThreadStatus(
            summary != null && CanRemoveWatch != null ? OpenThreadIsWatched : null,
            (ArchiveCurrentThreadFavorite.DataContext as ArchiveThreadRow)?.ThreadFavorite,
            tags);
    }

    private async Task LoadReaderThreadInfoAsync(Flyout flyout, ThreadInfoSurface surface, ReaderPostProjection projection,
        bool daysOnly, bool hideMedia, ReaderSpoilerMode spoilerMode, HashSet<string> revealedSpoilers,
        ReaderThreadStoredFile[]? files, ReaderThreadStatus status, string? shownPostId, Func<bool> current)
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = cancellation.Token;
        void CancelRead(object? sender, EventArgs args) => cancellation.Cancel();
        flyout.Closed += CancelRead;
        try
        {
            (ReaderThreadInfo info, ReaderThreadOverview? overview, DateOnly? activeDay) = await Task.Run(() =>
            {
                ReaderThreadInfo read = ReaderThreadInfo.Create(projection, hideMedia, spoilerMode, revealedSpoilers, token,
                    includeContent: !daysOnly);
                ReaderThreadOverview? summary = daysOnly ? null : ReaderThreadOverview.Create(projection, read, files, status, token);
                DateOnly? shownDay = daysOnly ? ReaderDayCalendarModel.DayOfPost(projection, shownPostId) : null;
                return (read, summary, shownDay);
            }, token);
            if (!ReferenceEquals(_readerThreadInfo, flyout) || !current()) return;
            surface.Present(info, overview, activeDay);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Could not read thread info for {Thread}", projection.Thread.Summary.Id);
            if (ReferenceEquals(_readerThreadInfo, flyout)) surface.ShowFailed();
        }
        finally
        {
            // The read can finish before the user closes the popup.
            flyout.Closed -= CancelRead;
        }
    }

    // The quick actions of the overview: the same shell callbacks the Thread menu uses, for the thread the popover shows.
    private Button[] BuildThreadInfoActions(Flyout flyout, ArchiveThreadSummary summary)
    {
        ArchiveThreadRow row = new(summary);
        bool hasFolder = !string.IsNullOrWhiteSpace(summary.MediaDirectory);
        bool hasUrl = !string.IsNullOrWhiteSpace(summary.Url);
        bool Ready() => ThreadMenuReady && _thread?.Summary.Id == summary.Id;

        Button Quick(string commandId, Action run, Func<bool> enabled, Func<string?>? why = null, string? label = null)
        {
            void Execute()
            {
                flyout.Hide();
                run();
            }
            bool CanRun() => Ready() && enabled();
            Button button = new()
            {
                Command = new DelegateCommand(Execute, CanRun),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            CommandBindings.ApplyLabeled(button, commandId, label ?? CommandCatalog.Label(commandId),
                tip => why?.Invoke() is { } reason ? tip + " · " + reason : tip, wrapLabel: true);
            button.Classes.Add("subtle");
            return button;
        }

        return
        [
            Quick("selection.copy-links", () =>
            {
                if (CopySelectedUrls is { } copy)
                    OpenActions.Start(() => copy(new[] { summary.Url }), "reader.threadInfo.copyLink");
            }, () => CopySelectedUrls != null && hasUrl, () => hasUrl ? null : Texts.T("archive.command.noSource"),
                Texts.T("reader.thread.copyLink")),
            Quick("location.open-folder", () => RunArchiveLeadAction(row, "folder"),
                () => SelectionLeadAction != null && hasFolder, () => hasFolder ? null : Texts.T("archive.command.noFolder")),
            Quick("location.open-source", () => RunArchiveLeadAction(row, "browser"),
                () => SelectionLeadAction != null && hasUrl, () => hasUrl ? null : Texts.T("archive.command.noSource")),
            Quick("thread.details", () => OpenActions.Start(() => ShowArchiveDetailsAsync(row), "reader.threadInfo.details"),
                () => true, label: Texts.T("readerThreadInfo.allDetails"))
        ];
    }

    internal int ReaderDayCalendarWidthPreference { get; set; } = Config.ReaderDayCalendarWidthDefault;

    private sealed class ThreadInfoSurface : StackPanel
    {
        private const double Inset = WorkspaceMetrics.SectionInset;
        private readonly bool _daysOnly;
        private readonly ThreeWayToggle _tabs = new(equalWidth: true) { IsEnabled = false };
        private readonly Panel _body = new();
        private readonly TextBlock _status = new() { Classes = { "workspace-meta" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        private readonly StackPanel _loaded = new() { Spacing = WorkspaceMetrics.Space12, IsVisible = false };
        private readonly Button _close = new();
        private Control[] _views = [];
        private Button[] _actions = [];

        internal ThreadInfoSurface(bool daysOnly, string title, string identity, ThreadSourceState state, int calendarWidth)
        {
            _daysOnly = daysOnly;
            MinWidth = daysOnly ? Config.ReaderDayCalendarWidthMinimum : 360;
            Width = daysOnly ? calendarWidth : 436;
            Spacing = 0;
            AutomationProperties.SetName(this, title);
            AutomationProperties.SetAutomationId(this, "ReaderThreadInfo");
            AutomationProperties.SetAutomationId(_close, "ReaderThreadInfoClose");
            _close.Click += (_, _) => CloseRequested?.Invoke();

            TextBlock titleText = new() { Text = title };
            Thickness headerMargin = new(Inset, Inset, Inset, WorkspaceMetrics.Space4);
            if (!daysOnly)
            {
                HeaderBar header = OverlayFrame.Header(titleText, _close, Texts.T("action.close"));
                header.Margin = headerMargin;
                Children.Add(header);
            }

            StackPanel meta = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
                Margin = new Thickness(Inset, 0, Inset, WorkspaceMetrics.Space8) };
            meta.Children.Add(new TextBlock { Text = identity, Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            Border badge = WorkspaceChips.MarkReadOnly(WorkspaceChips.CreateBadge("ReaderThreadInfoState", Texts.T(state switch
            {
                ThreadSourceState.Archived => "readerThreadInfo.state.archived",
                ThreadSourceState.NotFound => "readerThreadInfo.state.notFound",
                _ => "readerThreadInfo.state.active"
            }), compact: true));
            WorkspaceChips.SetTone(badge, state switch
            {
                ThreadSourceState.Archived => ChipTone.Neutral,
                ThreadSourceState.NotFound => ChipTone.Warning,
                _ => ChipTone.Success
            });
            meta.Children.Add(badge);
            if (daysOnly)
            {
                titleText.Classes.Add("section-title");
                titleText.VerticalAlignment = VerticalAlignment.Center;
                meta.Margin = default;
                Grid caption = new() { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
                Control source = meta.Children[0];
                meta.Children.Clear();
                Grid.SetColumn(source, 1);
                Grid.SetColumn(badge, 2);
                badge.VerticalAlignment = VerticalAlignment.Center;
                caption.Children.AddRange([titleText, source, badge]);
                HeaderBar compactHeader = HeaderBar.Create(null, caption, _close);
                OverlayFrame.MakeClose(_close, Texts.T("action.close"));
                compactHeader.Margin = headerMargin;
                Children.Add(compactHeader);
            }
            else Children.Add(meta);

            if (!daysOnly)
            {
                SetTabLabel(_tabs.First, Texts.T("readerThreadInfo.tab.overview"));
                SetTabLabel(_tabs.Second, Texts.T("readerThreadInfo.tile.media"));
                SetTabLabel(_tabs.Third, Texts.T("readerThreadInfo.tile.links"));
                _tabs.HorizontalAlignment = HorizontalAlignment.Stretch;
                _tabs.Margin = new Thickness(Inset, 0, Inset, WorkspaceMetrics.Space8);
                AutomationProperties.SetName(_tabs, Texts.T("readerThreadInfo.tabs"));
                AutomationProperties.SetAutomationId(_tabs, "ReaderThreadInfoTabs");
                _tabs.SelectionChanged += (_, _) => ShowTab(_tabs.SelectedIndex);
                Children.Add(_tabs);
            }

            _status.Text = Texts.T("readerThreadInfo.loading");
            _status.Margin = new Thickness(Inset, 0, Inset, Inset);
            _loaded.Margin = new Thickness(Inset, 0, Inset, Inset);
            _body.Children.Add(_loaded);
            Children.Add(_status);
            Children.Add(_body);

            // Escape closes the popover, unless a drop-down inside it takes the key first (it handles it before this bubbling handler).
            AddHandler(KeyDownEvent, (_, key) => OverlayFrame.TryHandleEscape(key, () => CloseRequested?.Invoke()), RoutingStrategies.Bubble);
        }

        internal event Action? CloseRequested;
        internal event Action<string>? JumpRequested;
        internal event Action? DaysRequested;

        internal void SetActions(Button[] actions) => _actions = actions;

        internal void ShowFailed()
        {
            _status.Text = Texts.T("readerThreadInfo.failed");
            _status.IsVisible = true;
        }

        internal void Present(ReaderThreadInfo info, ReaderThreadOverview? overview, DateOnly? activeDay = null)
        {
            _status.IsVisible = false;
            _loaded.Children.Clear();
            if (_daysOnly || overview == null)
            {
                Control days = BuildDayCalendar(info, activeDay);
                _loaded.Children.Add(days);
                _loaded.IsVisible = true;
                (days as ReaderDayCalendarView)?.FocusGrid();
                if (days is not ReaderDayCalendarView) _close.Focus();
                return;
            }

            Control overviewView = BuildOverview(overview);
            Control mediaView = BuildMediaView(info);
            Control linksView = BuildLinksView(info);
            _views = [overviewView, mediaView, linksView];
            foreach (Control view in _views) _loaded.Children.Add(view);
            SetTabLabel(_tabs.Second, Texts.T("readerThreadInfo.media", info.Media.Count));
            SetTabLabel(_tabs.Third, Texts.T("readerThreadInfo.links", info.Links.Count));
            _tabs.IsEnabled = true;
            _loaded.IsVisible = true;
            ShowTab(_tabs.SelectedIndex);
            (_tabs.SelectedIndex switch { 0 => _tabs.First, 1 => _tabs.Second, _ => _tabs.Third }).Focus();
        }

        // "Jump to day": the month calendar of the thread's days (or, for a thread without any visible post, the plain empty text).
        private Control BuildDayCalendar(ReaderThreadInfo info, DateOnly? activeDay)
        {
            ReaderDayCalendarModel model = new(info.Days, activeDay, Texts.Culture.DateTimeFormat.FirstDayOfWeek);
            if (model.TotalDays == 0 && model.Undated == null)
            {
                return new TextBlock { Text = Texts.T("readerThreadInfo.empty"), Classes = { "workspace-meta" } };
            }
            ReaderDayCalendarView calendar = new(model);
            calendar.JumpRequested += postId => JumpRequested?.Invoke(postId);
            return calendar;
        }

        private void ShowTab(int index)
        {
            for (int position = 0; position < _views.Length; position++) _views[position].IsVisible = position == index;
        }

        private static void SetTabLabel(ToggleButton tab, string label)
        {
            tab.HorizontalContentAlignment = HorizontalAlignment.Center;
            tab.Content = new TextBlock { Text = label, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                TextAlignment = Avalonia.Media.TextAlignment.Center };
            AutomationProperties.SetName(tab, label);
        }

        private ThreadInfoListPane NewList(string listId, string name, string jumpId)
        {
            ThreadInfoListPane pane = new(listId, name, jumpId);
            pane.JumpRequested += postId => JumpRequested?.Invoke(postId);
            return pane;
        }

        // ---- Overview ---------------------------------------------------------------------------------------------------------------

        private Control BuildOverview(ReaderThreadOverview overview)
        {
            StackPanel view = new() { Spacing = WorkspaceMetrics.Space12 };
            AutomationProperties.SetAutomationId(view, "ReaderThreadInfoOverview");

            Grid tiles = new()
            {
                ColumnDefinitions = new ColumnDefinitions("*,*"),
                RowDefinitions = new RowDefinitions("Auto,Auto"),
                ColumnSpacing = WorkspaceMetrics.Space8,
                RowSpacing = WorkspaceMetrics.Space8
            };
            string mediaDetail = Texts.T("readerThreadInfo.tile.mediaDetail", overview.ImageCount, overview.VideoCount)
                + (overview.MediaBytes is long bytes ? " · " + SizeText.Format(bytes) : "");
            AddTile(tiles, 0, 0, overview.TotalPosts, "readerThreadInfo.tile.posts",
                overview.ShownPosts != overview.TotalPosts ? Texts.T("readerThreadInfo.tile.postsShown", overview.ShownPosts) : null);
            AddTile(tiles, 0, 1, overview.MediaCount, "readerThreadInfo.tile.media", mediaDetail);
            AddTile(tiles, 1, 0, overview.LinkCount, "readerThreadInfo.tile.links",
                Texts.T("readerThreadInfo.tile.linksDomains", overview.DomainCount));
            AddTile(tiles, 1, 1, overview.ActiveDays, "readerThreadInfo.tile.days", null, daysButton: true);
            view.Children.Add(tiles);

            StackPanel facts = new() { Spacing = WorkspaceMetrics.Space8 };
            string Date(DateTimeOffset value) => value.ToLocalTime().ToString("d", Texts.Culture);
            if (overview.FirstPostAt is { } first && overview.LastPostAt is { } last)
                AddFact(facts, "readerThreadInfo.fact.period", Date(first) + (Date(first) == Date(last) ? "" : " – " + Date(last)));
            AddFact(facts, "readerThreadInfo.fact.fetched", overview.LastCapturedAt is { } captured
                ? captured.ToLocalTime().ToString("g", Texts.Culture) : Texts.T("readerThreadInfo.fact.never"));
            List<string> captureParts = [Texts.T(overview.CaptureEnabled ? "readerThreadInfo.capture.on" : "readerThreadInfo.capture.off")];
            if (overview.Watched is { } watched) captureParts.Add(Texts.T(watched ? "readerThreadInfo.watch.on" : "readerThreadInfo.watch.off"));
            AddFact(facts, "readerThreadInfo.fact.capture", string.Join(" · ", captureParts));
            if (overview.AuthorCount is { } authors) AddFact(facts, "readerThreadInfo.fact.authors", authors.ToString("N0", Texts.Culture));
            if (overview.HiddenPosts > 0 || overview.StubPosts > 0)
                AddFact(facts, "readerThreadInfo.fact.hidden", Texts.T("readerThreadInfo.hidden.value", overview.HiddenPosts, overview.StubPosts));
            if (overview.OwnTags.Count > 0)
            {
                WrapPanel tags = new() { ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4 };
                foreach (string name in overview.OwnTags)
                    tags.Children.Add(WorkspaceChips.MarkReadOnly(WorkspaceChips.CreateBadge("ReaderThreadInfoTag", name, compact: true)));
                AddFact(facts, "readerThreadInfo.fact.tags", tags);
            }
            view.Children.Add(facts);

            if (_actions.Length > 0)
            {
                UniformGrid actions = new() { Columns = 2,
                    ColumnSpacing = WorkspaceMetrics.Space8, RowSpacing = WorkspaceMetrics.Space4 };
                foreach (Button action in _actions) actions.Children.Add(action);
                AutomationProperties.SetAutomationId(actions, "ReaderThreadInfoActions");
                view.Children.Add(actions);
            }
            return view;
        }

        private void AddTile(Grid tiles, int column, int row, int value, string labelKey, string? detail, bool daysButton = false)
        {
            TextBlock number = new() { Text = value.ToString("N0", Texts.Culture), Classes = { "section-title", "tnum" } };
            Grid content = new() { RowDefinitions = new RowDefinitions(detail == null ? "Auto,Auto" : "Auto,Auto,Auto") };
            content[!Grid.RowSpacingProperty] = new DynamicResourceExtension("Workspace.Space.2");
            if (daysButton)
            {
                var chevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight);
                number.VerticalAlignment = VerticalAlignment.Center;
                Grid header = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.IconTextGap };
                header.Children.Add(number);
                Grid.SetColumn(chevron, 1);
                header.Children.Add(chevron);
                content.Children.Add(header);
            }
            else
            {
                content.Children.Add(number);
            }
            TextBlock label = new() { Text = Texts.T(labelKey), Classes = { "workspace-meta" }, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            Grid.SetRow(label, 1);
            content.Children.Add(label);
            if (detail != null)
            {
                TextBlock caption = new() { Text = detail, Classes = { "workspace-meta", "tnum" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                Grid.SetRow(caption, 2);
                content.Children.Add(caption);
            }
            Border card = new() { BorderThickness = new Thickness(1) };
            card[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
            card[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Card");
            card[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge");
            if (daysButton)
            {
                Button open = new()
                {
                    Content = content,
                    Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8),
                    Cursor = PointerCursors.Hand,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                open.Classes.Add("subtle");
                AutomationProperties.SetAutomationId(open, "ReaderThreadInfoDays");
                AutomationProperties.SetName(open, Texts.T("readerThreadInfo.openDay"));
                ToolTip.SetTip(open, Texts.T("readerThreadInfo.openDay"));
                open.Click += (_, _) => DaysRequested?.Invoke();
                card.Child = open;
            }
            else
            {
                content.Margin = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8);
                card.Child = content;
            }
            Grid.SetColumn(card, column);
            Grid.SetRow(card, row);
            tiles.Children.Add(card);
        }

        private static void AddFact(StackPanel facts, string labelKey, string value) =>
            AddFact(facts, labelKey, new TextBlock { Text = value, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "tnum" } });

        private static void AddFact(StackPanel facts, string labelKey, Control value)
        {
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space12 };
            row.Children.Add(new TextBlock { Text = Texts.T(labelKey), Classes = { "workspace-meta" }, MinWidth = WorkspaceMetrics.MediaFactLabelWidth,
                VerticalAlignment = VerticalAlignment.Top });
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            facts.Children.Add(row);
        }

        // ---- Media ------------------------------------------------------------------------------------------------------------------

        private Control BuildMediaView(ReaderThreadInfo info)
        {
            StackPanel view = new() { Spacing = WorkspaceMetrics.Space8 };
            int images = info.Media.Count(media => media.Kind == SavedMediaKind.Image);
            int videos = info.Media.Count(media => media.Kind == SavedMediaKind.Video);
            ThreeWayToggle filter = new() { HorizontalAlignment = HorizontalAlignment.Left };
            filter.First.Content = Texts.T("readerThreadInfo.filterAll", info.Media.Count);
            filter.Second.Content = Texts.T("readerThreadInfo.images", images);
            filter.Third.Content = Texts.T("readerThreadInfo.videos", videos);
            AutomationProperties.SetAutomationId(filter, "ReaderThreadInfoMediaFilter");
            SearchBox name = new() { PlaceholderText = Texts.T("readerThreadInfo.filterName") };
            AutomationProperties.SetName(name, Texts.T("readerThreadInfo.filterName"));
            AutomationProperties.SetAutomationId(name, "ReaderThreadInfoMediaSearch");
            ThreadInfoListPane list = NewList("ReaderThreadInfoMedia", Texts.T("readerThreadInfo.media", info.Media.Count), "ReaderThreadInfoMediaJump");

            void Refresh()
            {
                SavedMediaKind? kind = filter.SelectedIndex switch { 1 => SavedMediaKind.Image, 2 => SavedMediaKind.Video, _ => null };
                string text = name.Text?.Trim() ?? "";
                list.SetItems(info.Media.Where(media => (kind == null || media.Kind == kind)
                        && (text.Length == 0 || media.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
                    .Select(media => OriginItem(media.Name, media.PostId)).ToArray());
            }
            filter.SelectionChanged += (_, _) => Refresh();
            name.TextChanged += (_, _) => Refresh();
            view.Children.Add(filter);
            view.Children.Add(name);
            view.Children.Add(list);
            Refresh();
            return view;
        }

        // ---- Links ------------------------------------------------------------------------------------------------------------------

        private Control BuildLinksView(ReaderThreadInfo info)
        {
            StackPanel view = new() { Spacing = WorkspaceMetrics.Space8 };
            string[] domains = info.Links.Select(link => link.Address.IdnHost).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            ComboBox domain = new() { HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = domains.Length > 1,
                ItemsSource = new[] { Texts.T("readerThreadInfo.allDomains") }.Concat(domains).ToArray(), SelectedIndex = 0 };
            AutomationProperties.SetName(domain, Texts.T("readerThreadInfo.domains"));
            AutomationProperties.SetAutomationId(domain, "ReaderThreadInfoDomains");
            ThreadInfoListPane list = NewList("ReaderThreadInfoLinks", Texts.T("readerThreadInfo.links", info.Links.Count), "ReaderThreadInfoLinksJump");
            ThreadInfoItem[] items = info.Links.SelectMany(link =>
            {
                (string prefix, string host, string tail) = ReaderExternalLink.Display(link.Address);
                return link.PostIds.Select(postId => OriginItem(prefix + host + tail, postId) with { Domain = host });
            }).ToArray();

            void Refresh()
            {
                string? selected = domain.SelectedIndex > 0 && domain.SelectedIndex <= domains.Length ? domains[domain.SelectedIndex - 1] : null;
                list.SetItems(selected == null ? items
                    : items.Where(item => string.Equals(item.Domain, selected, StringComparison.OrdinalIgnoreCase)).ToArray());
            }
            domain.SelectionChanged += (_, _) => Refresh();
            view.Children.Add(domain);
            view.Children.Add(list);
            Refresh();
            return view;
        }

        private static ThreadInfoItem OriginItem(string label, string postId) =>
            new(Texts.T("readerThreadInfo.origin", label, postId), postId);
    }

    // A list with its "Go to post" footer: Enter and a double click on a row do the same as the button.
    private sealed class ThreadInfoListPane : StackPanel
    {
        private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("ThreadInfoEmpty",
            Texts.T("readerThreadInfo.empty"), iconRole: "file-text");
        private readonly Button _jump = new() { Content = Texts.T("readerThreadInfo.jump"), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Right };

        internal ThreadInfoListPane(string listId, string name, string jumpId)
        {
            Spacing = WorkspaceMetrics.Space8;
            Results = new ListBox
            {
                MaxHeight = 280,
                ItemTemplate = new FuncDataTemplate<ThreadInfoItem>((item, _) =>
                    new TextBlock { Text = item?.Label, TextWrapping = Avalonia.Media.TextWrapping.Wrap })
            };
            AutomationProperties.SetAutomationId(Results, listId);
            AutomationProperties.SetName(Results, name);
            AutomationProperties.SetAutomationId(_jump, jumpId);
            _jump.Classes.Add("primary");
            _jump.Click += (_, _) => RaiseJump();
            ListRowActions.OnActivate(Results, RaiseJump);
            Results.SelectionChanged += (_, _) => _jump.IsEnabled = Results.SelectedItem != null;
            _empty.IsVisible = false;
            Children.Add(_empty);
            Children.Add(Results);
            Children.Add(_jump);
        }

        internal ListBox Results { get; }
        internal bool HasItems => Results.IsVisible;
        internal event Action<string>? JumpRequested;

        internal void SetItems(IReadOnlyList<ThreadInfoItem> items)
        {
            Results.ItemsSource = items;
            Results.IsVisible = _jump.IsVisible = items.Count > 0;
            _empty.IsVisible = items.Count == 0;
        }

        private void RaiseJump()
        {
            if (Results.SelectedItem is ThreadInfoItem item) JumpRequested?.Invoke(item.PostId);
        }
    }
}
