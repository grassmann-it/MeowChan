using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DiagnosticsPageTests
{
    [Fact]
    public void EmptyProblemsShowsLoadingUntilDownloadsAreRestored() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        DiagnosticsPage page = new();
        try
        {
            page.FindControl<CheckBox>("DiagnosticProblemsOnly")!.IsChecked = true;
            DesktopSessionView starting = new([], [], [], DesktopSessionState.Starting, null);
            page.Refresh(starting, available: false);
            WorkspaceEmptyState empty = page.FindControl<WorkspaceEmptyState>("DiagnosticsEmptyState")!;
            Assert.True(empty.IsVisible);
            Assert.Equal(Texts.T("reader.sidebar.loading"), empty.TitleText?.Text);
            page.Refresh(starting with { State = DesktopSessionState.Ready }, available: true);
            Assert.True(empty.IsVisible);
            Assert.Equal(Texts.T("emptyState.diagnostics.title"), empty.TitleText?.Text);
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void ActionTooltipsExplainDisabledStatesAndRetainShortcutsWhenEnabledOrRebound() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        ShortcutBindingsSection previousShortcuts = ShortcutService.CurrentSection;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Window? window = null;
        DiagnosticsPage? page = null;
        try
        {
            Texts.SetLanguage("en");
            ShortcutService.Publish(new ShortcutBindingsSection());

            DiagnosticTarget target = new(DiagnosticTargetKind.Thread, 42);
            DiagnosticEntry problem = new("check:42", "Check", "/g/42", "Rate limited", "HTTP 429 details", target)
            {
                Kind = DiagnosticKind.Check,
                ResourceId = new ResourceId("4chan", "g", "42")
            };
            CheckRequestStatus retryResult = CheckRequestStatus.Stale;
            page = new DiagnosticsPage(_ => true, _ => Task.CompletedTask,
                _ => Task.FromResult(retryResult), _ => true);
            window = new Window { Width = 1100, Height = 800, Content = page };
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            DiagnosticsSnapshot snapshot = new(0, 0, 0, 1, [problem]);
            page.Refresh(view, available: true, snapshot: snapshot);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button copy = page.FindControl<Button>("CopyDiagnosticButton")!;
            Button open = page.FindControl<Button>("OpenDiagnosticWatchButton")!;
            Button retry = page.FindControl<Button>("RetryDiagnosticButton")!;

            // Without a selection, disabled toolbar buttons still show tooltips explaining why.
            Assert.False(copy.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(copy));
            Assert.Equal(Texts.T("diagnostics.copyPrivacy"), ToolTip.GetTip(copy));

            Assert.False(open.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(open));
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", Texts.T("diagnostics.choose"), Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));

            Assert.False(retry.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(retry));
            string retryShortcut = Assert.IsType<string>(CommandCatalog.ShortcutTooltipDisplay("watch.check", "diagnostics"));
            string expectedNoSelectionRetry = CommandBindings.Tooltip("watch.check", Texts.T("diagnostics.choose"), Texts.T("check.action"), "diagnostics");
            Assert.Equal(expectedNoSelectionRetry, ToolTip.GetTip(retry));
            Assert.Contains(retryShortcut, expectedNoSelectionRetry, StringComparison.Ordinal);
            Assert.Contains(Texts.T("diagnostics.choose"), expectedNoSelectionRetry, StringComparison.Ordinal);

            // Selecting an actionable row enables both actions and retains the command shortcut in the tooltip.
            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.SelectedItem = problem;
            Assert.Same(problem, grid.SelectedItem);
            page.Refresh(view, available: true, snapshot: snapshot);

            Assert.True(copy.IsEnabled);
            Assert.True(open.IsEnabled);
            Assert.True(retry.IsEnabled);
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", null, Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));
            string activeRetryTip = Assert.IsType<string>(ToolTip.GetTip(retry));
            Assert.Equal(CommandBindings.Tooltip("watch.check", null, Texts.T("check.action"), "diagnostics"), activeRetryTip);
            Assert.Contains(retryShortcut, activeRetryTip, StringComparison.Ordinal);

            // Rebinding updates the active tooltip without losing the diagnostics context or privacy tooltip.
            ShortcutService.Publish(new ShortcutBindingsSection().Set("watch.check", [ShortcutGesture.Parse("F8")]));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(CommandBindings.Tooltip("watch.check", null, Texts.T("check.action"), "diagnostics"), ToolTip.GetTip(retry));
            Assert.Contains("F8", Assert.IsType<string>(ToolTip.GetTip(retry)), StringComparison.Ordinal);
            Assert.Equal(Texts.T("diagnostics.copyPrivacy"), ToolTip.GetTip(copy));

            // A stale retry result marks the watch removed and keeps both shortcut and removed reason in the tooltip.
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(retry.IsEnabled);
            Assert.False(open.IsEnabled);
            Assert.Equal(
                CommandBindings.Tooltip("watch.check", Texts.T("diagnostics.removed"), Texts.T("check.action"), "diagnostics"),
                ToolTip.GetTip(retry));
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", Texts.T("diagnostics.removed"), Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));

            // Selecting a platform row explains that watch actions are unavailable for that target.
            page.FindControl<Expander>("DiagnosticPlatformSection")!.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DataGrid platformGrid = page.FindControl<DataGrid>("PlatformGrid")!;
            platformGrid.SelectedItem = platformGrid.ItemsSource!.Cast<DiagnosticEntry>().First();
            Dispatcher.UIThread.RunJobs();
            Assert.False(retry.IsEnabled);
            Assert.False(open.IsEnabled);
            Assert.Equal(
                CommandBindings.Tooltip("watch.check", Texts.T("menu.unavailable.target"), Texts.T("check.action"), "diagnostics"),
                ToolTip.GetTip(retry));
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", Texts.T("menu.unavailable.target"), Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));
        }
        finally
        {
            window?.Close();
            page?.Dispose();
            ShortcutService.Publish(previousShortcuts);
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void CopyActionsReportPoliteConfirmationOnSuccessAndCopyFailedOnError() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");

        bool failCopy = false;
        List<string> copied = [];
        DiagnosticTarget target = new(DiagnosticTargetKind.Thread, 77);
        DiagnosticEntry problem = new("check:77", "Check", "/g/77", "Timeout", "Full timeout details", target)
        {
            Kind = DiagnosticKind.Check,
            ResourceId = new ResourceId("4chan", "g", "77")
        };
        SessionFeedbackStore store = new();
        SessionFeedback feedbackEntry = store.Record(FeedbackCategory.Error, "fixture.copy", "ctx-77", "Fixture failure", "Failure detail text")!;

        using DiagnosticsPage page = new(_ => true, text =>
        {
            if (failCopy) return Task.FromException(new IOException("Clipboard blocked"));
            copied.Add(text);
            return Task.CompletedTask;
        });
        page.AttachFeedback(store);
        Window window = new() { Width = 1100, Height = 800, Content = page };
        try
        {
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            DiagnosticsSnapshot snapshot = new(0, 0, 0, 1, [problem]);
            page.Refresh(view, available: true, snapshot: snapshot);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.SelectedItem = problem;
            page.Refresh(view, available: true, snapshot: snapshot);

            Button copyDiagnostic = page.FindControl<Button>("CopyDiagnosticButton")!;
            TextBlock status = page.FindControl<TextBlock>("DiagnosticsActionError")!;

            // Successful diagnostic copy shows polite localized confirmation without error styling.
            copyDiagnostic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Full timeout details", Assert.Single(copied));
            Assert.Equal(Texts.T("startup.messageCopied"), status.Text);
            Assert.Contains("workspace-meta", status.Classes);
            Assert.DoesNotContain("workspace-error", status.Classes);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));

            // Language switch re-translates the retained copy confirmation via its message key.
            Texts.SetLanguage("de");
            page.Refresh(view, available: true, snapshot: snapshot);
            Assert.Equal(Texts.T("startup.messageCopied"), status.Text);
            Texts.SetLanguage("en");
            page.Refresh(view, available: true, snapshot: snapshot);

            // Failed diagnostic copy reports ctxmenu.copyFailed (not the URL-specific clipboard.writeFailed).
            failCopy = true;
            copyDiagnostic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("ctxmenu.copyFailed"), status.Text);
            Assert.Contains("workspace-error", status.Classes);
            Assert.DoesNotContain("workspace-meta", status.Classes);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(status));

            // Session feedback copy follows the exact same polite-success and ctxmenu.copyFailed contract.
            page.FindControl<Expander>("SessionFeedbackSection")!.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DataGrid feedbackGrid = page.FindControl<DataGrid>("SessionFeedbackGrid")!;
            feedbackGrid.SelectedItem = feedbackGrid.ItemsSource!.Cast<SessionFeedback>().Single(entry => entry.Id == feedbackEntry.Id);
            Dispatcher.UIThread.RunJobs();
            Button copyFeedback = page.FindControl<Button>("CopySessionFeedbackButton")!;

            failCopy = false;
            copyFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, copied.Count);
            Assert.Equal(Texts.T("startup.messageCopied"), status.Text);
            Assert.Contains("workspace-meta", status.Classes);
            Assert.DoesNotContain("workspace-error", status.Classes);

            failCopy = true;
            copyFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("ctxmenu.copyFailed"), status.Text);
            Assert.Contains("workspace-error", status.Classes);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void DiagnosticGridWrapsSummariesAndTrimsSingleLineCells() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");

        DiagnosticEntry problem = new("check:99", "Check", "/very/long/path/" + new string('a', 120),
            "Long summary " + new string('b', 120), "Details", new DiagnosticTarget(DiagnosticTargetKind.Thread, 99))
        {
            Kind = DiagnosticKind.Check,
            ResourceId = new ResourceId("4chan", "g", "99")
        };
        using DiagnosticsPage page = new();
        Window window = new() { Width = 760, Height = 560, Content = page };
        try
        {
            page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null),
                available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 1, [problem]));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.ScrollIntoView(problem, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DataGridCell[] cells = grid.GetVisualDescendants().OfType<DataGridCell>().ToArray();
            Assert.NotEmpty(cells);
            TextBlock[] texts = cells.SelectMany(cell => cell.GetVisualDescendants().OfType<TextBlock>()).ToArray();
            TextBlock summary = Assert.Single(texts, text => text.Text == problem.Summary);
            Assert.Equal(TextWrapping.Wrap, summary.TextWrapping);
            Assert.Equal(0, summary.MaxLines);
            TextBlock[] otherCells = texts.Where(text => text != summary).ToArray();
            Assert.NotEmpty(otherCells);
            Assert.All(otherCells, text =>
            {
                Assert.Equal(TextWrapping.NoWrap, text.TextWrapping);
                Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
            });
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void NarrowDiagnosticsCollapsesDefaultFiltersKeepsEmptyStateVisibleAndSuppressesEmptyHeaderFocusAdorner(string language) => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage(language);

        using DiagnosticsPage page = new();
        page.ApplyWorkView(WorkView.Simple);
        Window window = new() { Width = 1380, Height = 730, Content = page };
        try
        {
            page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null),
                available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 0, []));
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();

            void ResizeTo(double width, double height)
            {
                window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                for (int pass = 0; pass < 3; pass++)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }

            Expander filters = page.FindControl<Expander>("DiagnosticFiltersSection")!;
            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            ScrollViewer scroll = page.FindControl<ScrollViewer>("DiagnosticsContentScroll")!;
            WorkspaceEmptyState empty = page.FindControl<WorkspaceEmptyState>("DiagnosticsEmptyState")!;

            // Wide Simple view keeps the filter section expanded by default.
            ResizeTo(1380, 730);
            Assert.True(filters.IsExpanded);

            // Narrow viewport (760×368 segment inside a 760×500 MainWindow) collapses default filters so the empty state fits unclipped.
            ResizeTo(760, 368);
            Assert.False(filters.IsExpanded);
            Assert.True(empty.IsVisible);
            Assert.NotNull(empty.TitleText);
            Assert.NotNull(empty.Sentence);
            Point titleOrigin = empty.TitleText!.TranslatePoint(default, scroll)!.Value;
            Point sentenceOrigin = empty.Sentence!.TranslatePoint(default, scroll)!.Value;
            Assert.True(titleOrigin.Y >= 0 && titleOrigin.Y + empty.TitleText.Bounds.Height <= scroll.Bounds.Height + 1,
                $"Empty state title clipped at 760×368 ({language}): origin={titleOrigin}, size={empty.TitleText.Bounds.Size}, viewport={scroll.Bounds.Size}");
            Assert.True(sentenceOrigin.Y >= 0 && sentenceOrigin.Y + empty.Sentence.Bounds.Height <= scroll.Bounds.Height + 1,
                $"Empty state sentence clipped at 760×368 ({language}): origin={sentenceOrigin}, size={empty.Sentence.Bounds.Size}, viewport={scroll.Bounds.Size}");

            // Empty diagnostics header suppresses the focus adorner ring while keeping the grid keyboard-focusable.
            Assert.Contains("diagnostics-empty", grid.Classes);
            Assert.True(grid.Focusable);
            Assert.True(grid.Focus(NavigationMethod.Tab));
            Assert.True(grid.IsKeyboardFocusWithin);
            Assert.Null(grid.FocusAdorner);

            // Widening back to 1380 restores the Simple default when the user has not overridden it.
            ResizeTo(1380, 730);
            Assert.True(filters.IsExpanded);

            // An active filter still expands the section even when narrow (R6).
            ResizeTo(760, 368);
            Assert.False(filters.IsExpanded);
            page.SetProblemsOnly(true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(filters.IsExpanded);
            page.SetProblemsOnly(false);
            page.ApplyWorkView(WorkView.Advanced);
            page.ApplyWorkView(WorkView.Simple);
            Assert.False(filters.IsExpanded);

            // A manual user toggle at narrow width is respected across narrow resizes, and Escape from the search box still closes filters.
            filters.IsExpanded = true;
            ResizeTo(700, 368);
            Assert.True(filters.IsExpanded);
            TextBox textFilter = page.FindControl<TextBox>("DiagnosticTextFilter")!;
            Assert.True(textFilter.Focus(NavigationMethod.Tab));
            KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = textFilter };
            textFilter.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.False(filters.IsExpanded);
            Assert.True(grid.IsKeyboardFocusWithin);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Theory]
    [InlineData(WorkView.Simple)]
    [InlineData(WorkView.Advanced)]
    public void UnselectedDiagnosticsUsesFullWidthCentersEmptyStateGrowsFilterSearchAndOpensDetailsOnSelection(WorkView workView) => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");

        using DiagnosticsPage page = new();
        page.ApplyWorkView(workView);
        Window window = new() { Width = 1280, Height = 800, Content = page };
        try
        {
            DesktopSessionView session = new([], [], [], DesktopSessionState.Ready, null);
            page.Refresh(session, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 0, []));
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();

            void Settle()
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }

            void ResizeTo(double width, double height)
            {
                window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                Settle();
            }

            static Rect BoundsIn(Control control, Control ancestor) =>
                new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

            Settle();

            Grid split = page.FindControl<Grid>("DiagnosticSplit")!;
            Border listPane = page.FindControl<Border>("DiagnosticListPane")!;
            Border detailPane = page.FindControl<Border>("DiagnosticDetailPane")!;
            PanelResizeGrip grip = page.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
            WorkspaceEmptyState empty = page.FindControl<WorkspaceEmptyState>("DiagnosticsEmptyState")!;
            MinLineWrapPanel filterBar = page.FindControl<MinLineWrapPanel>("DiagnosticFiltersBar")!;
            SearchBox textFilter = page.FindControl<SearchBox>("DiagnosticTextFilter")!;
            CheckBox problemsOnly = page.FindControl<CheckBox>("DiagnosticProblemsOnly")!;
            Control helpButton = page.FindControl<Control>("DiagnosticCountsHelpButton")!;
            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            TextBox details = page.FindControl<TextBox>("DiagnosticDetails")!;

            // Empty diagnostics: full width table header, centered empty state across the whole area, no reserved detail column.
            Assert.False(detailPane.IsVisible);
            Assert.False(grip.IsVisible);
            Assert.Equal(0, split.ColumnDefinitions[1].Width.Value, 1);
            Assert.Equal(0, split.ColumnSpacing, 1);
            Assert.InRange(Math.Abs(BoundsIn(listPane, split).Width - split.Bounds.Width), 0, 1);
            Assert.True(empty.IsEffectivelyVisible);
            Assert.InRange(Math.Abs(BoundsIn(empty, split).Center.X - split.Bounds.Width / 2), 0, 1);

            // Filter row: search box grows up to the trailing switches and stays on one line even with long text.
            Rect searchRect = BoundsIn(textFilter, filterBar);
            Rect problemsRect = BoundsIn(problemsOnly, filterBar);
            Rect helpRect = BoundsIn(helpButton, filterBar);
            Assert.True(searchRect.Width > 340, $"Expected growing search filter, measured {searchRect.Width} DIP.");
            Assert.InRange(problemsRect.Left - searchRect.Right, 7, 9);
            Assert.InRange(Math.Abs(filterBar.Bounds.Width - helpRect.Right), 0, 1);
            Assert.InRange(Math.Abs(searchRect.Center.Y - problemsRect.Center.Y), 0, 1);

            textFilter.Text = new string('x', 120);
            Settle();
            Assert.InRange(Math.Abs(BoundsIn(textFilter, filterBar).Width - searchRect.Width), 0, 1);
            Assert.InRange(Math.Abs(BoundsIn(problemsOnly, filterBar).Center.Y - BoundsIn(textFilter, filterBar).Center.Y), 0, 1);
            textFilter.Text = string.Empty;
            Settle();

            // Narrow width with open filters wraps cleanly inside the bar without clipping, then recovers at 1280.
            page.FindControl<Expander>("DiagnosticFiltersSection")!.IsExpanded = true;
            ResizeTo(640, 520);
            foreach (Control child in filterBar.Children.OfType<Control>())
                Assert.True(BoundsIn(child, filterBar).Right <= filterBar.Bounds.Width + 1,
                    $"{child.Name} overflowed {filterBar.Bounds.Width} DIP at 640: {BoundsIn(child, filterBar)}");
            ResizeTo(1280, 800);
            Assert.InRange(Math.Abs(filterBar.Bounds.Width - BoundsIn(helpButton, filterBar).Right), 0, 1);

            // Populated table without selection keeps full width until an entry is selected.
            DiagnosticEntry problem = new("check:55", "Check", "/g/55", "Timeout", "HTTP 504 details",
                new DiagnosticTarget(DiagnosticTargetKind.Thread, 55))
            {
                Kind = DiagnosticKind.Check,
                ResourceId = new ResourceId("4chan", "g", "55")
            };
            page.Refresh(session, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 1, [problem]));
            Settle();
            Assert.False(detailPane.IsVisible);
            Assert.False(grip.IsVisible);
            Assert.InRange(Math.Abs(BoundsIn(listPane, split).Width - split.Bounds.Width), 0, 1);

            Assert.Equal("4chan /g/", problem.SourceBoard);
            Assert.Equal(Texts.T("column.sourceBoard"), grid.Columns[1].Header);
            Assert.True(grid.Columns[1].IsVisible);
            Assert.Equal(new[] { 2d, 4d, 5d }, grid.Columns.Skip(1).Select(column => column.Width.Value));
            var overview = page.FindControl<Expander>("DiagnosticOverviewSection")!;
            Assert.True(overview.IsEffectivelyVisible);
            var root = page.FindControl<Grid>("DiagnosticsContentRoot")!;
            Assert.InRange(BoundsIn(overview, root).Top - BoundsIn(listPane, root).Bottom, 0, root.RowSpacing + 1);
            Assert.All(page.FindControl<WrapPanel>("DiagnosticsActionToolbar")!.Children.OfType<Button>(),
                button => Assert.Contains("bar-flat", button.Classes));

            // Selection opens the detail pane on the right; Escape from details closes it and returns focus to the grid.
            grid.SelectedItem = problem;
            Settle();
            Assert.True(detailPane.IsVisible);
            Assert.True(grip.IsVisible);
            Assert.False(overview.IsVisible);
            Assert.True(root.RowDefinitions[2].Height.IsStar);
            Assert.Equal(360, detailPane.Bounds.Width, 1);
            Assert.InRange(Math.Abs(BoundsIn(listPane, split).Width - (split.Bounds.Width - 360 - split.ColumnSpacing)), 0, 1);
            Assert.True(details.Focus(NavigationMethod.Tab));
            Assert.True(details.IsKeyboardFocusWithin);
            KeyEventArgs closeDetail = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = details };
            details.RaiseEvent(closeDetail);
            Settle();
            Assert.True(closeDetail.Handled);
            Assert.False(detailPane.IsVisible);
            Assert.False(grip.IsVisible);
            Assert.True(grid.IsKeyboardFocusWithin);
            Assert.InRange(Math.Abs(BoundsIn(listPane, split).Width - split.Bounds.Width), 0, 1);

            // Platform selection on an empty table also opens the right detail pane and closes cleanly on Escape.
            page.Refresh(session, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 0, []));
            Expander platformSection = page.FindControl<Expander>("DiagnosticPlatformSection")!;
            platformSection.IsExpanded = true;
            Settle();
            DataGrid platformGrid = page.FindControl<DataGrid>("PlatformGrid")!;
            platformGrid.SelectedItem = platformGrid.ItemsSource!.Cast<DiagnosticEntry>().First();
            Settle();
            Assert.True(detailPane.IsVisible);
            Assert.Equal(360, detailPane.Bounds.Width, 1);
            Assert.True(details.Focus(NavigationMethod.Tab));
            KeyEventArgs closePlatform = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = details };
            details.RaiseEvent(closePlatform);
            Settle();
            Assert.True(closePlatform.Handled);
            Assert.False(detailPane.IsVisible);
            Assert.True(platformGrid.IsKeyboardFocusWithin);
            Assert.InRange(Math.Abs(BoundsIn(empty, split).Center.X - split.Bounds.Width / 2), 0, 1);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });
}
