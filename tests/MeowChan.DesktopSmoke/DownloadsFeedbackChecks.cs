using MeowChan.Desktop.Feedback;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// Rendered undo toast (action button beside the close X), the pause entry of the tray when this run has a
/// tray, the "show in list" link of an already watched address and the plain-language retry reason.
/// Fake action only: nothing is removed, admitted or downloaded.
/// </summary>
internal static class DownloadsFeedbackChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static async Task RunAsync(MainWindow window)
    {
        Config config = window.SessionHost.Config;
        bool information = config.ShowInformationNotifications;
        string language = Texts.Language;
        try
        {
            config.ShowInformationNotifications = true;
            foreach (string current in new[] { "en", "de" })
            {
                Texts.SetLanguage(current);
                await CheckActionToastAsync(window, current);
            }
            await CheckUpdateToastAsync(window);
            CheckTrayPauseEntry(window);
            await CheckDuplicateLinkAsync(window);
            await CheckAdmissionDismissAsync(window);
            await CheckUndoToastSurvivesToastOverflowAsync(window);
            await CheckArchiveBridgeHintAsync(window);
            await CheckAdmissionProblemToolsAsync(window);
            await CheckRecheckSettingsAsync(window);
        }
        finally
        {
            config.ShowInformationNotifications = information;
            Texts.SetLanguage(language);
        }
        Console.WriteLine("SMOKE downloads feedback: undo toast with action, tray pause entry, show-in-list link, one-time Archive hint, empty toolbar and the problems-only filter with put-back passed.");
    }

    private static async Task CheckRecheckSettingsAsync(MainWindow window)
    {
        if (window.SelectedPage != MainWindow.WorkspacePage.Downloads)
            SmokeActionClick.Execute(window.FindControl<Button>("DownloadsNavigationButton")!);
        Button anchor = window.FindControl<Button>("DownloadsIntakeMenuButton")!;
        TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
        DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        int tab = tabs.SelectedIndex;
        object[] selection = threads.SelectedItems.Cast<object>().ToArray();
        int interval = window.SessionHost.Config.RecheckTimer;

        MenuFlyout menu = (MenuFlyout)anchor.Flyout!;
        menu.ShowAt(anchor);
        MenuItem recheck = menu.Items.OfType<MenuItem>().Single(item =>
            AutomationProperties.GetAutomationId(item) == "DownloadsRecheckSettings");
        Require(recheck.IsEnabled && recheck.Header as string == Texts.T("settings.recheckLabel"),
            "The Downloads menu lacks the enabled, localized recheck settings entry.");
        SmokeActionClick.Execute(recheck);
        menu.Hide();

        SettingsEditor editor = window.SettingsEditor;
        NumericUpDown input = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
        Expander more = editor.FindControl<Expander>("SettingsDownloadsMoreGroup")!;
        Button back = editor.FindControl<Button>("SettingsReaderReturn")!;
        await Program.WaitUntilAsync(() => window.SettingsPageVisible && more.IsExpanded
            && input.IsEffectivelyVisible && (input.IsFocused || input.IsKeyboardFocusWithin));
        Require(input.Value == interval && back.IsEffectivelyVisible && back.Content as string == Texts.T("command.reader.close.toDownloads"),
            "The Downloads settings entry did not reveal the existing timer with a return action.");

        SmokeActionClick.Execute(back);
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads && anchor.IsFocused);
        Require(!back.IsVisible && tabs.SelectedIndex == tab && threads.SelectedItems.Cast<object>().SequenceEqual(selection)
            && window.SessionHost.Config.RecheckTimer == interval,
            "The settings visit changed Downloads selection or timer without an edit, or kept its return action.");
    }

    internal static Button Status(MainWindow window) => window.FindControl<Button>("AdmissionStatusButton")!;

    internal static async Task<ScrollViewer> OpenReportAsync(MainWindow window)
    {
        if (!window.AdmissionFlyoutForTests.IsOpen)
        {
            if (Status(window).IsEffectivelyVisible)
                Press(window.FindControl<TextBox>("UrlInput")!, Key.F6);
            else
            {
                Button anchor = window.FindControl<Button>("DownloadsIntakeMenuButton")!;
                var menu = (MenuFlyout)anchor.Flyout!;
                menu.ShowAt(anchor);
                MenuItem lastResults = menu.Items.OfType<MenuItem>().Single(item =>
                    AutomationProperties.GetAutomationId(item) == "DownloadsLastAdmissionResults");
                Require(lastResults.IsEnabled, "The last import results command is disabled.");
                SmokeActionClick.Execute(lastResults);
                menu.Hide();
            }
        }
        ScrollViewer scroll = ReportViewport(window);
        await Program.WaitUntilAsync(() => window.AdmissionFlyoutForTests.IsOpen && scroll.IsEffectivelyVisible && scroll.Bounds.Height > 0);
        return scroll;
    }

    internal static ScrollViewer ReportViewport(MainWindow window) => ((Control)window.AdmissionFlyoutForTests.Content!)
        .GetLogicalDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == "AdmissionResultsScroll");

    internal static TextBox Report(ScrollViewer scroll) => scroll.GetVisualDescendants().OfType<TextBox>()
        .Single(box => AutomationProperties.GetAutomationId(box) == "admission.results");

    internal static void Press(Control source, Key key) =>
        source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

    private static NotificationCard[] Cards(MainWindow window) => window.GetVisualDescendants().OfType<NotificationCard>().ToArray();

    private static async Task CheckActionToastAsync(MainWindow window, string language)
    {
        int runs = 0;
        MethodInfo show = typeof(MainWindow).GetMethod("ShowActionNotification", Instance)!;
        string label = Texts.T("watch.undo");
        show.Invoke(window, new object?[] { Texts.T("notification.session"), Texts.T("watch.removed", 2), NotificationType.Information,
            new[] { new FeedbackToastAction(label, () => { runs++; return Task.CompletedTask; }) }, null, "smoke.watch-removed-" + language });
        FeedbackToastContent? toast = null;
        await Program.WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            toast = Cards(window).Select(card => card.Content).OfType<FeedbackToastContent>().FirstOrDefault(content => content.ActionButton != null);
            return toast?.ActionButton is { IsEffectivelyVisible: true, Bounds.Width: > 0 } && toast.DismissButton.IsEffectivelyVisible;
        });
        Button action = toast!.ActionButton!;
        Require(action.Bounds.Height >= 28 && (string)action.Content! == label && AutomationProperties.GetName(action) == label,
            "The undo toast action has no visible, named button in " + language + ".");
        Require(AutomationProperties.GetName(toast) == FeedbackToastContent.AccessibleName(toast.Title, toast.Message),
            "The toast with an action lost its accessible name.");
        Require(toast.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
            AutomationProperties.GetLiveSetting(text) == AutomationLiveSetting.Polite), "The toast message lost its live region.");
        Program.CaptureWindow(window, "smoke-downloads-undo-toast-" + language + ".png");
        SmokeActionClick.Execute(action);
        await Program.WaitUntilAsync(() => !Cards(window).Any(card => ReferenceEquals(card.Content, toast)));
        Require(runs == 1, "The toast action ran " + runs + " times.");
    }

    // Fake release only. "Release notes" is not clicked: it would start the real browser.
    private static async Task CheckUpdateToastAsync(MainWindow window)
    {
        MeowChan.Desktop.Updates.UpdateInfo update = new(MeowChan.Desktop.Updates.SemanticVersion.Parse("99.0.0"),
            new Uri("https://fixture.invalid/releases/v99.0.0"), new Uri("https://fixture.invalid/releases/v99.0.0"));
        foreach (string current in new[] { "en", "de" })
        {
            Texts.SetLanguage(current);
            typeof(MainWindow).GetMethod("ShowUpdateAvailableToast", Instance)!.Invoke(window, new object?[] { update });
            FeedbackToastContent? toast = null;
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                toast = Cards(window).Select(card => card.Content).OfType<FeedbackToastContent>().FirstOrDefault(content => content.MoreActionsButton is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
                return toast != null && toast.ActionButtons.All(button => button.IsEffectivelyVisible && button.Bounds.Width > 0);
            });
            Require(toast!.Title == Texts.T("updates.toastTitle", update.Version)
                && toast.ActionButtons.Select(button => (string)button.Content!).SequenceEqual(
                    new[] { Texts.T("updates.toastNotes"), Texts.T("updates.toastLater") })
                && toast.MoreActionsButton?.Flyout is MenuFlyout overflow
                && overflow.Items.OfType<MenuItem>().Single().Header as string == Texts.T("updates.skip"),
                "The update toast lost its title or actions in " + current + ".");
            Program.CaptureWindow(window, "smoke-update-toast-" + current + ".png");
            SmokeActionClick.Execute(toast.ActionButtons[1]);
            await Program.WaitUntilAsync(() => !Cards(window).Any(card => ReferenceEquals(card.Content, toast)));
        }
        Avalonia.Controls.NativeMenuItem? item = (Avalonia.Controls.NativeMenuItem?)typeof(MainWindow).GetField("_trayUpdateItem", Instance)!.GetValue(window);
        if (typeof(MainWindow).GetField("_trayIcon", Instance)!.GetValue(window) != null)
            Require(item is { IsVisible: false } || window.SessionHost.Updates.View.Update != null, "The tray update entry shows without an update.");
    }

    private static void CheckTrayPauseEntry(MainWindow window)
    {
        // A run without a native tray (no host, no-tray mode) has no entry to inspect.
        if (typeof(MainWindow).GetField("_trayIcon", Instance)!.GetValue(window) == null) return;
        Avalonia.Controls.NativeMenuItem? pause = (Avalonia.Controls.NativeMenuItem?)typeof(MainWindow).GetField("_trayPauseItem", Instance)!.GetValue(window);
        Require(pause != null, "The tray menu has no pause entry.");
        bool paused = window.SessionHost.Projection.IsPaused;
        Require(pause!.Header is string header && header.StartsWith(Texts.T(paused ? "action.resume" : "action.pause"), StringComparison.Ordinal),
            "The tray pause entry does not name the action it will perform.");
    }

    private static async Task CheckDuplicateLinkAsync(MainWindow window)
    {
        Type feedbackType = typeof(MainWindow).GetNestedType("AdmissionFeedback", BindingFlags.NonPublic)!;
        System.Collections.IList results = (System.Collections.IList)typeof(MainWindow).GetField("_admissionResults", Instance)!.GetValue(window)!;
        MethodInfo refresh = typeof(MainWindow).GetMethod("RefreshAdmissionResults", Instance)!;
        DesktopThreadEntry entry = SnapshotFixtures.Thread(98951, "98951", "Duplicate fixture");
        await using SyntheticShellRows rows = await SyntheticShellRows.CreateAsync(window, new[] { entry });
        results.Clear();
        results.Add(Activator.CreateInstance(feedbackType, entry.Snapshot.Url, MeowChan.AdmissionStatus.AlreadyPresent, null, false, (long?)entry.WatchId, false));
        try
        {
            refresh.Invoke(window, null);
            Require(Status(window).IsEffectivelyVisible && !window.AdmissionFlyoutForTests.IsOpen,
                "The duplicate status did not stay inline.");
            await OpenReportAsync(window);
            StackPanel strip = window.AdmissionLinkStripForTests ?? throw new InvalidOperationException("The show-in-list strip was not built.");
            Button link = strip.Children.OfType<Button>().Single(button => button.Name == "AdmissionShowInListButton");
            Require(link.IsEffectivelyVisible, "The show-in-list link is missing from the report.");
            Require(AutomationProperties.GetName(link) == Texts.T("admission.showInList") + ": " + entry.Snapshot.Url,
                "The show-in-list link has no accessible name with its address.");
            SmokeActionClick.Execute(link);
            DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
            // Either the row was selected, or the link said why not; it never does nothing.
            await Program.WaitUntilAsync(() => ReferenceEquals(grid.SelectedItem, rows.Threads[0])
                || Cards(window).Any(card => card.Content is FeedbackToastContent toast
                    && (toast.Message == Texts.T("diagnostics.removed") || toast.Message == Texts.T("admission.showInListHidden"))));
        }
        finally
        {
            results.Clear();
            refresh.Invoke(window, null);
        }
    }

    private static async Task CheckAdmissionDismissAsync(MainWindow window)
    {
        Type feedbackType = typeof(MainWindow).GetNestedType("AdmissionFeedback", BindingFlags.NonPublic)!;
        System.Collections.IList results = (System.Collections.IList)typeof(MainWindow).GetField("_admissionResults", Instance)!.GetValue(window)!;
        MethodInfo refresh = typeof(MainWindow).GetMethod("RefreshAdmissionResults", Instance)!;
        Button status = Status(window);
        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        string? draft = input.Text;
        string language = Texts.Language;
        try
        {
            input.Text = "not a url";
            results.Clear();
            results.Add(Activator.CreateInstance(feedbackType, "https://boards.4chan.org/g/thread/1", MeowChan.AdmissionStatus.Added, null, false, (long?)null, false));
            results.Add(Activator.CreateInstance(feedbackType, input.Text, MeowChan.AdmissionStatus.Invalid, null, false, (long?)null, false));
            refresh.Invoke(window, null);
            Require(status.IsEffectivelyVisible && AutomationProperties.GetLiveSetting(status) == AutomationLiveSetting.Assertive
                && !window.AdmissionFlyoutForTests.IsOpen, "The inline rejection does not announce itself or opens the report by itself.");
            Texts.SetLanguage(language == "en" ? "de" : "en");
            await Task.Delay(3500);
            Require(status.IsEffectivelyVisible, "The standing rejection disappeared after the language refresh.");
            ScrollViewer scroll = await OpenReportAsync(window);
            TextBox report = Report(scroll);
            Require(report.Text?.Contains("not a url", StringComparison.Ordinal) == true, "The rejected URL could not be retrieved.");
            Press(report, Key.Escape);
            Require(status.IsEffectivelyVisible && !window.AdmissionFlyoutForTests.IsOpen && status.IsKeyboardFocusWithin,
                "Escape did not close only the flyout and return focus to the standing warning.");
            Press(status, Key.Escape);
            Require(!status.IsEffectivelyVisible && input.Text == "not a url", "Escape did not dismiss the inline status alone.");
            Press(input, Key.Escape);
            Require(string.IsNullOrEmpty(input.Text), "The last Escape did not clear the draft.");
            Require(Report(await OpenReportAsync(window)).Text?.Contains("not a url", StringComparison.Ordinal) == true,
                "The rejected URL disappeared from the last-results menu after dismissing its status.");
        }
        finally
        {
            window.AdmissionFlyoutForTests.Hide();
            input.Text = draft;
            results.Clear();
            refresh.Invoke(window, null);
            Texts.SetLanguage(language);
        }
    }

    /// <summary>
    /// Exercise the real watch-removal toast with a fake readmission, without changing any watches.
    /// </summary>
    private static async Task CheckUndoToastSurvivesToastOverflowAsync(MainWindow window)
    {
        Config config = window.SessionHost.Config;
        bool information = config.ShowInformationNotifications;
        ToastLevel applicationLevel = config.ApplicationToastLevel;
        int visibleCount = config.ToastVisibleCount;
        const string prefix = "Watch Undo overflow fixture ";
        string[] urls = Enumerable.Range(1, 3).Select(i => $"https://fixture.invalid/a/thread/{i}").ToArray();
        List<string> readmissions = new();
        WatchRemovalUndo undo = new(urls, text =>
        {
            readmissions.Add(text);
            return Task.FromResult<int?>(urls.Length);
        });
        MethodInfo show = typeof(MainWindow).GetMethod("ShowWatchRemovedToast", Instance)!;
        MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", Instance)!;
        try
        {
            window.CloseAllNotifications();
            config.ShowInformationNotifications = false;
            show.Invoke(window, new object?[] { undo });
            NotificationCard? undoCard = null;
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                undoCard = Cards(window).SingleOrDefault(card => card.Content is FeedbackToastContent content
                    && content.ActionButton != null && content.Message == Texts.T("watch.removed", urls.Length));
                return (undoCard?.Content as FeedbackToastContent)?.ActionButton is { IsEffectivelyVisible: true, Bounds.Width: > 0 };
            });
            config.ShowInformationNotifications = true;
            config.ApplicationToastLevel = ToastLevel.All;
            config.ToastVisibleCount = 3;
            for (int i = 1; i <= 5; i++)
                publish.Invoke(window, new object?[] { prefix + i, "Ordinary toast", NotificationType.Information, null, "fixture.undo-overflow" });
            string[] ActiveFixtureTitles() => Cards(window).Where(card => !card.IsClosing && !card.IsClosed)
                .Select(card => (card.Content as FeedbackToastContent)?.Title)
                .OfType<string>().Where(title => title.StartsWith(prefix, StringComparison.Ordinal)).Order().ToArray();
            await Program.WaitUntilAsync(() => ActiveFixtureTitles().SequenceEqual(Enumerable.Range(4, 2).Select(i => prefix + i)));
            Require(window.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "ToastOverflow"
                && Equals(button.Content, Texts.T("toast.overflow", 3))), "The three older toasts were not grouped.");

            var toast = (FeedbackToastContent)undoCard!.Content!;
            Require(!undoCard.IsClosing && !undoCard.IsClosed && toast.ActionButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "The ordinary three-card limit displaced the only Watch Undo.");
            config.ShowInformationNotifications = false;
            SmokeActionClick.Execute(toast.ActionButton!);
            await Program.WaitUntilAsync(() => !Cards(window).Any(card => ReferenceEquals(card, undoCard)));
            Require(readmissions.Count == 1 && readmissions[0] == string.Join(Environment.NewLine, urls),
                "The surviving Watch Undo did not readmit the original batch exactly once.");
        }
        finally
        {
            window.CloseAllNotifications();
            config.ShowInformationNotifications = information;
            config.ApplicationToastLevel = applicationLevel;
            config.ToastVisibleCount = visibleCount;
        }
    }

    /// <summary>
    /// UX flows AP16: a large Add with rejected URLs offers the counters, a "Problems only" filter for the report and an
    /// action that puts the rejected URLs back into the Add field. Fake admission results only: nothing is admitted.
    /// </summary>
    private static async Task CheckAdmissionProblemToolsAsync(MainWindow window)
    {
        Type feedbackType = typeof(MainWindow).GetNestedType("AdmissionFeedback", BindingFlags.NonPublic)!;
        System.Collections.IList results = (System.Collections.IList)typeof(MainWindow).GetField("_admissionResults", Instance)!.GetValue(window)!;
        MethodInfo refresh = typeof(MainWindow).GetMethod("RefreshAdmissionResults", Instance)!;
        StackPanel tools = window.AdmissionProblemToolsForTests ?? throw new InvalidOperationException("The problem tools were not built.");
        TextBox field = window.FindControl<TextBox>("UrlInput")!;
        string fieldText = field.Text ?? string.Empty;
        string language = Texts.Language;
        void Add(string url, MeowChan.AdmissionStatus status) =>
            results.Add(Activator.CreateInstance(feedbackType, url, status, null, false, (long?)null, false));
        try
        {
            foreach (string current in new[] { "en", "de" })
            {
                Texts.SetLanguage(current);
                results.Clear();
                field.Text = string.Empty;
                for (int index = 1; index <= 6; index++) Add("https://boards.4chan.org/g/thread/" + index, MeowChan.AdmissionStatus.Added);
                Add("not a url", MeowChan.AdmissionStatus.Invalid);
                Add("https://example.invalid/x", MeowChan.AdmissionStatus.Unsupported);
                refresh.Invoke(window, null);
                ScrollViewer scroll = await OpenReportAsync(window);
                TextBox report = Report(scroll);
                CheckBox problemsOnly = tools.Children.OfType<CheckBox>().Single();
                EqualWidthWrapPanel actions = tools.Children.OfType<EqualWidthWrapPanel>().Single();
                Button putBack = actions.Children.OfType<Button>().Single(button => button.Name == "AdmissionPutBack");
                Button copy = actions.Children.OfType<Button>().Single(button => button.Name == "AdmissionCopyReport");
                Require(putBack.IsEffectivelyVisible && problemsOnly.IsEffectivelyVisible, "The problem tools are hidden although URLs were rejected.");
                Require(Equals(problemsOnly.Content, Texts.T("admission.problemsOnly", 2)) && Equals(AutomationProperties.GetName(putBack), Texts.T("admission.putBack")),
                    "The problem tools do not show their " + current + " labels.");
                Require(AutomationProperties.GetName(copy) == Texts.T("admission.details.copy"), "Copy needs its localized accessible name.");
                await CheckAdmissionActionLayoutAsync(scroll, actions, putBack, copy);
                Require(copy.Focus(NavigationMethod.Tab), "Copy report is missing from keyboard navigation.");
                Press(copy, Key.Escape);
                Require(!window.AdmissionFlyoutForTests.IsOpen && Status(window).IsKeyboardFocusWithin,
                    "Escape on a report action did not return focus to the report opener.");
                await OpenReportAsync(window);
                Require(AutomationProperties.GetName(Status(window)) == PlatformKeyNames.AdmissionDetailsOpen(CountPhrases.AdmissionSummary(6, 0, 2)), "The result counters changed.");
                Require(report.Text!.Split('\n').Length == 8, "The unfiltered report does not list all eight results.");
                problemsOnly.IsChecked = true;
                Require(report.Text!.Split('\n').Length == 2 && window.AdmissionFlyoutForTests.IsOpen,
                    "The filter does not reduce the visible report to the two rejected URLs.");
                SmokeActionClick.Execute(putBack);
                Require(field.Text == "not a url" + Environment.NewLine + "https://example.invalid/x", "The rejected URLs were not put back into the Add field.");
                // Nothing rejected: Copy still occupies the row and both rejection tools disappear.
                results.Clear();
                for (int index = 1; index <= 3; index++) Add("https://boards.4chan.org/g/thread/" + index, MeowChan.AdmissionStatus.Added);
                refresh.Invoke(window, null);
                await OpenReportAsync(window);
                await Program.WaitUntilAsync(() => actions.Columns == 1 && Math.Abs(copy.Bounds.Width - actions.Bounds.Width) <= 1);
                Require(!putBack.IsEffectivelyVisible && !problemsOnly.IsEffectivelyVisible && copy.IsEffectivelyVisible,
                    "Only Copy should be visible without a rejected URL.");
                window.AdmissionFlyoutForTests.Hide();
            }
            await Task.CompletedTask;
        }
        finally
        {
            results.Clear();
            window.AdmissionFlyoutForTests.Hide();
            field.Text = fieldText;
            refresh.Invoke(window, null);
            Texts.SetLanguage(language);
        }
    }

    private static async Task CheckAdmissionActionLayoutAsync(ScrollViewer scroll, EqualWidthWrapPanel actions, Button putBack, Button copy)
    {
        await Program.WaitUntilAsync(() => actions.Columns == 2 && copy.Bounds.Width > 0,
            () => $"Report actions ({Texts.Language}): columns={actions.Columns}, panel={actions.Bounds}, scroll={scroll.Bounds}, "
                + $"putBack={putBack.DesiredSize}, copy={copy.DesiredSize}, visible={putBack.IsEffectivelyVisible}/{copy.IsEffectivelyVisible}");
        Require(Math.Abs(putBack.Bounds.Width - copy.Bounds.Width) <= 1
            && putBack.Bounds.Top == copy.Bounds.Top && putBack.Bounds.Height == copy.Bounds.Height
            && putBack.Bounds.Left <= 1 && Math.Abs(copy.Bounds.Right - actions.Bounds.Width) <= 1,
            "The two report actions must split the full row equally.");
        double width = scroll.Width;
        try
        {
            scroll.Width = 128;
            await Program.WaitUntilAsync(() => actions.Columns == 1 && copy.Bounds.Top > putBack.Bounds.Bottom);
            Require(putBack.Bounds.Left <= 1 && copy.Bounds.Left <= 1
                && Math.Abs(putBack.Bounds.Width - actions.Bounds.Width) <= 1
                && Math.Abs(copy.Bounds.Width - actions.Bounds.Width) <= 1
                && putBack.Bounds.Height == copy.Bounds.Height,
                "Both report actions must fill the row when stacked.");
        }
        finally { scroll.Width = width; }
        await Program.WaitUntilAsync(() => actions.Columns == 2 && Math.Abs(copy.Bounds.Right - actions.Bounds.Width) <= 1);
    }

    /// <summary>
    /// UX flows AP1: an empty Downloads page offers no list tools; the first successful Add shows one line that names the
    /// Archive (with its shortcut) and offers "Open in Archive"; answering it (or using the action) stores that for good.
    /// Fake admission results only: nothing is admitted or downloaded.
    /// </summary>
    private static async Task CheckArchiveBridgeHintAsync(MainWindow window)
    {
        Type feedbackType = typeof(MainWindow).GetNestedType("AdmissionFeedback", BindingFlags.NonPublic)!;
        System.Collections.IList results = (System.Collections.IList)typeof(MainWindow).GetField("_admissionResults", Instance)!.GetValue(window)!;
        MethodInfo refresh = typeof(MainWindow).GetMethod("RefreshAdmissionResults", Instance)!;
        MethodInfo refreshSearch = typeof(MainWindow).GetMethod("RefreshDownloadSearchPresentation", Instance)!;
        MethodInfo noteStart = typeof(MainWindow).GetMethod("NoteAdmissionStart", Instance)!;
        Config config = window.SessionHost.Config;
        bool seen = config.ArchiveBridgeHintSeen;
        string language = Texts.Language;
        Border hint = window.ArchiveBridgeHintForTests ?? throw new InvalidOperationException("The Archive hint was not built.");
        // The hint is composed in code and its names are not in the window's name scope: reach its parts through the hint.
        T Part<T>(string name) where T : Control => hint.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        try
        {
            Texts.SetLanguage("en");
            config.ArchiveBridgeHintSeen = false;
            // Without a thread or board the list tools have nothing to act on; they are hidden, not just disabled.
            refreshSearch.Invoke(window, null);
            if (window.FindControl<DataGrid>("ThreadsDataGrid")!.ItemsSource is System.Collections.ICollection { Count: 0 })
            {
                Require(!window.FindControl<Button>("CopyListUrlsButton")!.IsVisible && window.FindControl<Button>("DownloadsColumnsButton")!.IsVisible,
                    "The empty Downloads page should keep View and hide Copy list URLs.");
                Require(window.FindControl<TextBlock>("ThreadsEmptyState")!.Text == Texts.T("emptyState.downloads.description"), "The empty guide changed text.");
            }
            noteStart.Invoke(window, null);
            DesktopThreadEntry entry = SnapshotFixtures.Thread(98961, "98961", "Hint fixture");
            results.Clear();
            results.Add(Activator.CreateInstance(feedbackType, entry.Snapshot.Url, MeowChan.AdmissionStatus.Added, null, false, (long?)null, false));
            refresh.Invoke(window, null);
            bool startedEmpty = (bool)typeof(MainWindow).GetField("_admissionStartedEmpty", Instance)!.GetValue(window)!;
            if (startedEmpty)
            {
                await OpenReportAsync(window);
                Require(hint.IsEffectivelyVisible, "The first successful Add did not offer the Archive hint in its report.");
                string text = Part<TextBlock>("ArchiveBridgeHintText").Text ?? string.Empty;
                Require(text.Contains(CommandCatalog.Label("navigation.archive"), StringComparison.Ordinal), "The hint does not name the Archive: " + text);
                Require(Part<Button>("ArchiveBridgeHintOpen").GetVisualDescendants().OfType<TextBlock>().Single().Text == Texts.T("downloads.archiveHint.open"), "The hint action is not 'Open in Archive'.");
                Texts.SetLanguage("de");
                await Task.Yield();
                Require((Part<TextBlock>("ArchiveBridgeHintText").Text ?? string.Empty).Contains("Archiv", StringComparison.Ordinal),
                    "The hint did not follow the language switch.");
                Texts.SetLanguage("en");
                SmokeActionClick.Execute(Part<Button>("ArchiveBridgeHintOpen"));
                await SmokeNavigation.WaitForPageAsync(window, MainWindow.WorkspacePage.Archive);
                Require(!hint.IsVisible && config.ArchiveBridgeHintSeen, "The hint stays after its action was used.");
                await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Downloads);
                // Once answered it never returns, whatever the next Add reports.
                noteStart.Invoke(window, null);
                refresh.Invoke(window, null);
                Require(!hint.IsVisible, "The hint came back after it was answered.");
            }
        }
        finally
        {
            results.Clear();
            refresh.Invoke(window, null);
            Texts.SetLanguage(language);
            config.ArchiveBridgeHintSeen = seen;
            refreshSearch.Invoke(window, null);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
