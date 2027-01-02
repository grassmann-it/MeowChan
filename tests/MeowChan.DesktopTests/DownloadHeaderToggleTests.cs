using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.Views.Shortcuts;
using MeowChan.Desktop.WorkViews;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using Xunit.Abstractions;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsHeaderToggleTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(800)]
    [InlineData(1414)]
    public void TheDownloadsHeaderUsesOnlyTheSelectedTabUnderline(double width) => RunWithGrid(fixture =>
    {
        fixture.Window.Width = width;
        fixture.Layout();
        Border panel = fixture.Find<Border>("DownloadsPanel");
        Border header = fixture.Find<Border>("DownloadsListHeader");
        TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");
        Assert.Equal(default, header.BorderThickness);
        Assert.True(header.Bounds.Width > tabs.Bounds.Width);
        Assert.InRange(Math.Abs(header.Bounds.Width - panel.Bounds.Width), 0, 2);
        TabItem selected = Assert.IsType<TabItem>(tabs.SelectedItem);
        Border underline = Assert.Single(selected.GetVisualDescendants().OfType<Border>(),
            border => border.Name == "PART_RootBorder");
        Assert.Equal(new Thickness(0, 0, 0, 2), underline.BorderThickness);
        Assert.Equal(fixture.Window.FindResource(fixture.Window.ActualThemeVariant, "Workspace.Accent"), underline.BorderBrush);
        Border tabDivider = Assert.Single(tabs.GetVisualDescendants().OfType<Border>(),
            border => border.Name == "PART_BorderSeparator");
        Assert.False(tabDivider.IsVisible);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(1920)]
    public void DownloadsKeepAllResultTabsAtTheStart(double width) => RunWithGrid(fixture =>
    {
        fixture.Window.SessionHost.Config.ShowBooruTools = true;
        fixture.CallWindow("RefreshWorkspace");
        BooruReviewTestPlatform.Resize(fixture.Window, width);

        Border header = fixture.Find<Border>("DownloadsListHeader");
        TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");
        TabItem[] items = tabs.Items.OfType<TabItem>().ToArray();
        Assert.Equal(3, items.Length);
        foreach (TabItem selected in items)
        {
            tabs.SelectedItem = selected;
            fixture.Layout();
            Assert.Same(selected, tabs.SelectedItem);
            foreach (TabItem tab in items)
            {
                Assert.True(tab.IsEffectivelyVisible && tab.Bounds.Width > 0);
                double x = tab.TranslatePoint(default, header)!.Value.X;
                Assert.True(x >= 0 && x < header.Bounds.Width / 3, $"{tab.Name} starts at {x} in a header {header.Bounds.Width} wide.");
            }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void SearchClickShortcutAndEscapeFoldOnlyTheEditor() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1);
        var button = ById<ToggleButton>(window, "DownloadSearchButton");
        var field = ById<TextBox>(window, "DownloadSearchInput");
        var details = ById<ToggleButton>(window, "DetailsToggleButton");
        var disclosure = Assert.IsAssignableFrom<IExpandCollapseProvider>(ControlAutomationPeer.CreatePeerForElement(button));
        Assert.True(button.Focusable);

        Click(fixture, button);
        Assert.True(field.IsVisible && field.IsKeyboardFocusWithin && button.IsChecked == true);
        Assert.Equal(ExpandCollapseState.Expanded, disclosure.ExpandCollapseState);
        Click(fixture, button);
        Assert.True(!field.IsVisible && button.IsChecked == false && fixture.Threads.IsKeyboardFocusWithin);
        Assert.Equal(ExpandCollapseState.Collapsed, disclosure.ExpandCollapseState);
        disclosure.Expand();
        disclosure.Expand();
        Assert.True(field.IsVisible && field.IsKeyboardFocusWithin);
        disclosure.Collapse();
        Assert.True(!field.IsVisible && fixture.Threads.IsKeyboardFocusWithin);

        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            KeyGesture primary = CommandBindings.Gesture("input.focus-download-search")!;
            Assert.Equal(Key.F, primary.Key);
            Press(fixture, window, primary);
            Assert.True(field.IsVisible && field.IsKeyboardFocusWithin);
            Press(fixture, window, primary);
            Assert.False(field.IsVisible);

            ShortcutService.Publish(original.Set("input.focus-download-search", [ShortcutGesture.Parse("F8")]));
            KeyGesture remapped = CommandBindings.Gesture("input.focus-download-search")!;
            Assert.Equal(Key.F8, remapped.Key);
            Press(fixture, window, remapped);
            Assert.True(field.IsVisible && field.IsKeyboardFocusWithin);
            Press(fixture, window, remapped);
            Assert.False(field.IsVisible);
        }
        finally { ShortcutService.Publish(original); }

        if (details.IsChecked != true) Click(fixture, details);
        Click(fixture, button);
        field.Text = "Thread 1";
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (window.VisibleThreads.Count != 1) await Task.Delay(10, deadline.Token);
        Press(fixture, window, new KeyGesture(Key.Escape));
        Assert.True(!field.IsVisible && button.IsChecked == false && details.IsChecked == true);
        Assert.Equal("Thread 1", field.Text);
        Assert.Equal(1, window.VisibleResultCount);
        Assert.Equal(1L, Assert.Single(fixture.Threads.SelectedItems.OfType<ThreadRow>()).WatchId);
        Assert.True(fixture.Threads.IsKeyboardFocusWithin);
        Assert.True(fixture.Find<Button>("DownloadSearchClear").IsVisible);
    });

    [Fact]
    public void DownloadsAdmissionEscapeClosesFlyoutThenStatusThenClearsDraft() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        Button menuButton = fixture.Find<Button>("DownloadsIntakeMenuButton");
        var menu = Assert.IsType<MenuFlyout>(menuButton.Flyout);
        menu.ShowAt(menuButton);
        PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, menuButton);
        MenuItem lastResults = Assert.Single(menu.Items.OfType<MenuItem>(), item =>
            AutomationProperties.GetAutomationId(item) == "DownloadsLastAdmissionResults");
        Assert.False(lastResults.IsVisible);
        Assert.Equal(2, menu.Items.OfType<Separator>().Count(separator => separator.IsVisible));
        MenuItem archiveOnce = Assert.Single(menu.Items.OfType<MenuItem>(), item =>
            AutomationProperties.GetAutomationId(item) == "DownloadsArchiveThreadOnce");
        Assert.Equal(Texts.T("downloads.archiveOnce.menu"), archiveOnce.Header);
        Assert.DoesNotContain("…", Assert.IsType<string>(archiveOnce.Header));
        menu.Hide();

        TextBox url = ById<TextBox>(window, "UrlInput");
        const string draft = "https://admission.invalid/a/thread/123";
        url.Text = draft;
        Click(fixture, ById<Button>(window, "AddUrlButton"));
        Button status = fixture.Find<Button>("AdmissionStatusButton");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (!status.IsVisible || AutomationProperties.GetLiveSetting(status) != AutomationLiveSetting.Assertive)
            await Task.Delay(10, deadline.Token);
        TextBlock live = fixture.Find<TextBlock>("AdmissionLiveStatus");
        Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(live));
        Assert.Equal(AutomationProperties.GetName(status), live.Text);
        TextBox field = ById<TextBox>(window, "DownloadSearchInput");
        window.FocusDownloadSearch();
        fixture.Layout();
        Assert.True(field.IsKeyboardFocusWithin);

        Flyout flyout = window.AdmissionFlyoutForTests;
        Assert.False(flyout.IsOpen);
        Assert.True(url.Focus());
        Press(fixture, window, new KeyGesture(Key.Tab));
        Assert.True(status.IsKeyboardFocusWithin);
        Press(fixture, window, new KeyGesture(Key.Tab));
        Assert.True(menuButton.IsFocused);
        Press(fixture, window, new KeyGesture(Key.Tab));
        Assert.True(fixture.Find<Button>("AddUrlButton").IsFocused);

        window.WindowState = WindowState.FullScreen;
        fixture.Layout();
        Assert.True(status.Focus());
        Press(fixture, window, new KeyGesture(Key.F6));
        Assert.True(flyout.IsOpen);
        Assert.Contains(draft, ById<TextBox>((Control)flyout.Content!, "admission.results").Text);
        flyout.Hide();
        window.WindowState = WindowState.Normal;
        fixture.Layout();

        Assert.True(url.Focus());
        Press(fixture, window, new KeyGesture(Key.F6));
        Assert.True(flyout.IsOpen);
        Control content = Assert.IsAssignableFrom<Control>(flyout.Content);
        PopupContentAssertions.Rendered(flyout.Popup, "Downloads admission");
        TextBox report = ById<TextBox>(content, "admission.results");
        Assert.Contains(draft, report.Text);
        Assert.True(report.Focus());
        Press(fixture, TopLevel.GetTopLevel(report)!, new KeyGesture(Key.F6));
        Assert.True(flyout.IsOpen && report.IsKeyboardFocusWithin);
        Press(fixture, TopLevel.GetTopLevel(report)!, new KeyGesture(Key.F6, KeyModifiers.Shift));
        Assert.True(flyout.IsOpen && report.IsKeyboardFocusWithin);
        Press(fixture, TopLevel.GetTopLevel(report)!, new KeyGesture(Key.Escape));
        Assert.False(flyout.IsOpen);
        Assert.True(status.IsEffectivelyVisible && status.IsKeyboardFocusWithin && field.IsEffectivelyVisible);
        Press(fixture, window, new KeyGesture(Key.Escape));
        Assert.False(status.IsEffectivelyVisible);
        Assert.Equal(draft, url.Text);
        Assert.True(url.IsKeyboardFocusWithin);
        Press(fixture, window, new KeyGesture(Key.Escape));
        Assert.True(string.IsNullOrEmpty(url.Text));
        Assert.True(field.IsEffectivelyVisible);

        menu.ShowAt(menuButton);
        Assert.True(lastResults.IsVisible && lastResults.IsEnabled);
        Assert.Equal(3, menu.Items.OfType<Separator>().Count(separator => separator.IsVisible));
        Assert.Null(ToolTip.GetTip(lastResults));
        lastResults.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        fixture.Layout();
        Assert.True(flyout.IsOpen);
        Assert.Contains(draft, ById<TextBox>((Control)flyout.Content!, "admission.results").Text);
        flyout.Hide();
    });

    [Theory]
    [InlineData(700)]
    [InlineData(350)]
    public void DownloadsIntakeFitsOnOneLineAndWarningsKeepTheirVectorChevron(double width) => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        window.Width = width;
        fixture.Layout();
        TextBox url = fixture.Find<TextBox>("UrlInput");
        Button add = fixture.Find<Button>("AddUrlButton");
        Button menu = fixture.Find<Button>("DownloadsIntakeMenuButton");
        url.Text = "not a URL";
        Click(fixture, add);
        Button status = fixture.Find<Button>("AdmissionStatusButton");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (!status.IsVisible || AutomationProperties.GetLiveSetting(status) != AutomationLiveSetting.Assertive)
            await Task.Delay(10, deadline.Token);
        fixture.Layout();

        Assert.InRange(window.Bounds.Width, width - 1, width + 1);
        Assert.All(new Control[] { url, add, menu, status }, control =>
        {
            Point origin = control.TranslatePoint(default, window)!.Value;
            Assert.InRange(origin.X, 0, width - control.Bounds.Width + 1);
            Assert.InRange(Math.Abs(CenterY(control, window) - CenterY(url, window)), 0, 1);
        });
        Assert.InRange(add.Bounds.Width, 31, 33);
        Assert.InRange(menu.Bounds.Width, 31, 33);
        Rect menuBounds = BoundsIn(menu, url);
        Assert.True(new Rect(url.Bounds.Size).Contains(menuBounds));
        Assert.True(BoundsIn(status, url).Right <= menuBounds.Left);
        Assert.True(UrlViewport(url).Right <= BoundsIn(status, url).Left);
        Assert.Null(window.FindControl<CheckBox>("SubmitUrlsOnPasteCheckBox"));
        var intakeMenu = Assert.IsType<MenuFlyout>(menu.Flyout);
        intakeMenu.ShowAt(menu);
        MenuItem pasteMode = intakeMenu.Items.OfType<MenuItem>().First();
        Assert.Equal("DownloadsSubmitOnPaste", AutomationProperties.GetAutomationId(pasteMode));
        Assert.Equal(MenuItemToggleType.CheckBox, pasteMode.ToggleType);
        Assert.False(pasteMode.IsChecked);
        Assert.True(pasteMode.Focusable && pasteMode.IsEnabled);
        Assert.Equal(Texts.T("downloads.pasteSubmits"), AutomationProperties.GetName(pasteMode));
        Assert.Equal(Texts.T("downloads.pasteSubmits.hint"), ToolTip.GetTip(pasteMode));
        intakeMenu.Hide();
        Assert.InRange(status.Bounds.Width, 1, url.Bounds.Width * 0.45 + 1);
        var chevron = Assert.Single(status.GetVisualDescendants().OfType<IconGlyph>(),
            icon => icon.Role == WorkspaceIcons.ChevronDown);
        ChevronCenteringTests.AssertCentered(window, chevron, WorkspaceMetrics.ChevronCompact);
        Assert.InRange(Math.Abs(CenterY(chevron, status) - CenterY(fixture.Find<TextBlock>("AdmissionStatusText"), status)), 0, 0.5);

        Rect table = fixture.Threads.Bounds;
        Assert.True(url.Focus());
        Press(fixture, window, new KeyGesture(Key.F6));
        Flyout flyout = window.AdmissionFlyoutForTests;
        Assert.True(flyout.IsOpen);
        Assert.InRange(((Control)flyout.Content!).Bounds.Width, 1, width - 16);
        Assert.InRange(((Control)flyout.Content!).Bounds.Height, 1, 240);
        Assert.Equal(table, fixture.Threads.Bounds);
        flyout.Hide();
    });

    [Theory]
    [InlineData(800, "en")]
    [InlineData(1280, "de")]
    [InlineData(1920, "fr")]
    [InlineData(640, "de")]
    [InlineData(640, "ru")]
    [InlineData(640, "ko")]
    public void DownloadsStartWithOneIntakeRowAndKeepTheCountInTheTab(double width, string language) => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        BooruReviewTestPlatform.Resize(fixture.Window, width);
        fixture.Window.SessionHost.Config.SubmitUrlsOnPaste = true;
        fixture.CallWindow("RefreshSubmitOnPaste");
        Grid body = fixture.Find<Grid>("WorkspaceBody");
        Grid intake = fixture.Find<Grid>("DownloadsIntake");
        Border results = fixture.Find<Border>("DownloadsPanel");
        TextBox input = fixture.Find<TextBox>("UrlInput");
        Button add = fixture.Find<Button>("AddUrlButton");
        TextBlock heading = fixture.Find<TextBlock>("DownloadsAccessibleHeading");
        Button more = fixture.Find<Button>("DownloadsIntakeMenuButton");
        string pageName = Texts.T("nav.downloads");

        foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            fixture.Window.RequestedThemeVariant = variant;
            fixture.Layout();
            Assert.Equal(variant, more.ActualThemeVariant);
            Assert.InRange(fixture.Window.Bounds.Width, width - 1, width + 1);
            Rect menuBounds = BoundsIn(more, input);
            Assert.True(new Rect(input.Bounds.Size).Contains(menuBounds));
            Assert.Equal(input.Bounds.Height, menuBounds.Height, precision: 0);
            Assert.InRange(input.Bounds.Width - menuBounds.Right, 1, 8);
            Assert.InRange(Math.Abs(CenterY(more, fixture.Window) - CenterY(input, fixture.Window)), 0, 1);
            Assert.True(input.Bounds.Right <= add.Bounds.Left);
            Assert.InRange(Math.Abs(add.Bounds.Right - intake.Bounds.Width), 0, 1);
            Rect resultsBounds = BoundsIn(results, body);
            Assert.Equal(WorkspaceMetrics.Space8, BoundsIn(input, body).Left - resultsBounds.Left, precision: 0);
            Assert.Equal(WorkspaceMetrics.Space8, resultsBounds.Right - BoundsIn(add, body).Right, precision: 0);

            var placeholder = Assert.Single(input.GetVisualDescendants().OfType<TextBlock>(),
                control => control.Name == "PART_Placeholder");
            Assert.True(placeholder.IsEffectivelyVisible);
            Assert.Equal(Texts.T("downloads.pasteSubmits.placeholder"), placeholder.Text);
            Rect viewport = UrlViewport(input);
            Assert.True(viewport.Right <= menuBounds.Left);
            Assert.True(BoundsIn(placeholder, input).Left + placeholder.TextLayout.Width <= viewport.Right);
            Assert.True(placeholder.TextLayout.Height <= viewport.Height);
        }

        Assert.Null(fixture.Window.FindControl<Control>("DownloadsPageHeader"));
        Assert.InRange(intake.TranslatePoint(default, body)!.Value.Y, 0, 1);
        Assert.Equal(input.Bounds.Height, intake.Bounds.Height, precision: 0);
        Assert.Same(more, Assert.Single(intake.Children.OfType<Button>(), button => button.Flyout is MenuFlyout));
        Assert.Equal(Texts.T("downloads.threadsCount", 1), fixture.Find<TabItem>("ThreadsTab").Header);
        Assert.Equal(Texts.T("workview.pageActions", pageName), AutomationProperties.GetName(more));
        Assert.Equal(AutomationProperties.GetName(more), ToolTip.GetTip(more));
        Assert.Equal(pageName, AutomationProperties.GetName(body));
        Assert.Equal(pageName, ControlAutomationPeer.CreatePeerForElement(heading).GetName());
        Assert.Equal(1, AutomationProperties.GetHeadingLevel(heading));
        Assert.Equal(0, heading.Opacity);
        Assert.Equal(0, heading.Bounds.Height);

        return Task.CompletedTask;
    }, language: language);

    [Fact]
    public void DownloadsMoreGroupsIntakeAndPageActionsAndRestoresFocus() => RunWithGrid(fixture =>
    {
        Button intake = fixture.Find<Button>("DownloadsIntakeMenuButton");
        Assert.True(intake.IsEffectivelyVisible && intake.Focusable);
        Assert.Null(fixture.Window.FindControl<Button>("DownloadsPageMenuButton"));
        var menu = Assert.IsType<MenuFlyout>(intake.Flyout);
        Control[] managementGroup = menu.Items.OfType<Control>().TakeLast(4).ToArray();
        Assert.True(Assert.IsType<Separator>(managementGroup[0]).IsVisible);
        Assert.Equal(new[] { "DownloadsRecheckSettings", "DownloadsManageStorage", "DownloadsConfirmStorage" },
            managementGroup.OfType<MenuItem>().Select(AutomationProperties.GetAutomationId));
        Assert.Contains(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "DownloadsCollectLinks");
        Assert.Contains(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "DownloadsLastAdmissionResults");
        Click(fixture, intake);
        Assert.True(menu.IsOpen);
        MenuItem recheck = Assert.IsType<MenuItem>(managementGroup[1]);
        Assert.True(recheck.IsEnabled && recheck.Focus(NavigationMethod.Tab));
        Press(fixture, TopLevel.GetTopLevel(recheck)!, new KeyGesture(Key.Escape));
        Assert.False(menu.IsOpen);
        Assert.True(intake.IsKeyboardFocusWithin);

        TextBox input = fixture.Find<TextBox>("UrlInput");
        Button add = fixture.Find<Button>("AddUrlButton");
        Assert.True(input.Focus(NavigationMethod.Tab));
        Press(fixture, fixture.Window, new KeyGesture(Key.Tab));
        Assert.True(intake.IsFocused);
        Press(fixture, fixture.Window, new KeyGesture(Key.Tab));
        Assert.True(add.IsFocused);
        Press(fixture, fixture.Window, new KeyGesture(Key.Tab, KeyModifiers.Shift));
        Assert.True(intake.IsFocused);
        Press(fixture, fixture.Window, new KeyGesture(Key.Enter));
        PopupContentAssertions.Opened<MenuFlyoutPresenter>(fixture.Window, intake);
        menu.Hide();

        return Task.CompletedTask;
    });

    [Fact]
    public void DownloadsStatusFilterShowsTheActiveChoiceAndReturnsFocus() => RunWithGrid(async fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        Button filter = fixture.Find<Button>("DownloadFilterButton");
        var all = fixture.Find<RadioButton>("DownloadStatusFilterAll");
        var active = fixture.Find<RadioButton>("DownloadStatusFilterActive");
        var waiting = fixture.Find<RadioButton>("DownloadStatusFilterWaiting");
        var problems = fixture.Find<RadioButton>("DownloadStatusFilterProblems");
        var badge = fixture.Find<Border>("DownloadFilterBadge");
        Assert.False(badge.IsVisible);
        Assert.True(filter.Focus(NavigationMethod.Tab));
        Press(fixture, fixture.Window, new KeyGesture(Key.Enter));
        Flyout flyout = Assert.IsType<Flyout>(filter.Flyout);
        Assert.True(flyout.IsOpen);
        PopupContentAssertions.Rendered(flyout.Popup, "Downloads status filter");
        Assert.True(all.IsFocused);
        TopLevel popupRoot = TopLevel.GetTopLevel(all)!;
        Press(fixture, popupRoot, new KeyGesture(Key.Down));
        Assert.True(active.IsFocused);
        Press(fixture, popupRoot, new KeyGesture(Key.Down));
        Press(fixture, popupRoot, new KeyGesture(Key.Down));
        Assert.True(problems.IsFocused);
        Press(fixture, popupRoot, new KeyGesture(Key.Up));
        Assert.True(waiting.IsFocused);
        Press(fixture, popupRoot, new KeyGesture(Key.Down));
        Assert.Equal(DownloadStatusFilter.All, fixture.Window.DownloadStatusFilter);
        Assert.True(all.IsChecked);
        Assert.False(problems.IsChecked);
        Press(fixture, popupRoot, new KeyGesture(Key.Enter));
        await BooruTestSupport.WaitAsync(() => fixture.Window.VisibleThreads.Count == 0, "the selected status filter");
        Assert.False(flyout.IsOpen);
        Assert.True(filter.IsKeyboardFocusWithin);
        Assert.True(badge.IsVisible);
        Assert.Equal("1", fixture.Find<TextBlock>("DownloadFilterBadgeText").Text);
        Assert.Equal(Texts.T("downloads.statusFilter.problems"), fixture.Find<TextBlock>("DownloadFilterButtonLabel").Text);
        string activeFilter = AutomationProperties.GetName(filter) ?? string.Empty;
        Assert.Contains(Texts.Count("media.filters.countName", 1), activeFilter);
        Assert.Contains(Texts.T("downloads.statusFilter.problems"), activeFilter);
        Assert.Equal(Texts.T("downloads.copyResultUrls", 0), AutomationProperties.GetName(fixture.Find<Button>("CopyListUrlsButton")));

        Press(fixture, fixture.Window, new KeyGesture(Key.Enter));
        Assert.True(flyout.IsOpen);
        Assert.True(problems.IsFocused);
        popupRoot = TopLevel.GetTopLevel(problems)!;
        Press(fixture, popupRoot, new KeyGesture(Key.Up));
        Press(fixture, popupRoot, new KeyGesture(Key.Escape));
        Assert.False(flyout.IsOpen);
        Assert.True(filter.IsKeyboardFocusWithin);
        Assert.Equal(DownloadStatusFilter.Problems, fixture.Window.DownloadStatusFilter);
    });

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void InspectorLeavesSearchAndObjectActionsReachableAcrossWidths(string mode) => RunWithGrid(fixture =>
    {
        var window = fixture.Window;
        var details = fixture.Find<ToggleButton>("DetailsToggleButton");
        var search = fixture.Find<Button>("DownloadSearchButton");
        var field = fixture.Find<TextBox>("DownloadSearchInput");
        var read = fixture.Find<Button>("InspectorReadPosts");
        var more = fixture.Find<Button>("InspectorMoreActions");
        var inspector = fixture.Find<Border>("DownloadsInspectorSurface");
        var repair = fixture.Find<Button>("InspectorMediaRetryButton");
        var check = fixture.Find<Button>("InspectorCheckButton");
        DesktopThreadEntry captured = Thread(1);
        captured = captured with { Snapshot = captured.Snapshot with
        {
            Content = new ThreadContentStatus(true, DateTimeOffset.UnixEpoch, null, null, 0)
        }};
        DesktopThreadEntry uncaptured = Thread(2, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture:known");
        uncaptured = uncaptured with { Snapshot = uncaptured.Snapshot with
        {
            Content = new ThreadContentStatus(true, null, null, null, 0)
        }};
        var rows = new[] { captured, uncaptured };
        fixture.ShowThreads(rows, 1, 2);
        fixture.Select(1);
        window.FocusDownloadSearch();

        foreach (int width in new[] { 800, 1280, 1920, 800 })
        {
            BooruReviewTestPlatform.Resize(window, width);
            fixture.Layout();
            if (details.IsChecked != true) Click(fixture, details);
            Assert.True(details.IsChecked == true);
            Assert.True(read.IsEffectivelyVisible && read.IsEnabled);
            Assert.True(check.IsEffectivelyVisible && check.IsEffectivelyEnabled);
            Assert.False(repair.IsEffectivelyVisible);
            Assert.True(more.IsEffectivelyVisible && more.Focusable);
            foreach (Control tool in new Control[] { details, search, field })
            {
                Assert.True(tool.IsEffectivelyVisible);
                var button = new Rect(tool.TranslatePoint(default, window)!.Value, tool.Bounds.Size);
                var surface = new Rect(inspector.TranslatePoint(default, window)!.Value, inspector.Bounds.Size);
                Assert.False(button.Intersects(surface));
            }

            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            Click(fixture, more);
            Assert.True(menu.IsOpen);
            fixture.Select(2);
            Assert.False(menu.IsOpen);
            Assert.True(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            fixture.SelectInspectorTab("InspectorProblemsTab");
            Assert.True(repair.IsEffectivelyVisible && repair.IsEnabled);
            Assert.False(read.IsEffectivelyEnabled);
            Assert.True(check.IsEffectivelyVisible && check.IsEffectivelyEnabled);
            Click(fixture, more);
            Assert.False(menu.Items.OfType<MenuItem>().Single(item => item.Name == "InspectorRetryMenu").IsVisible);
            menu.Hide();
            fixture.Select(1);
        }

        Assert.True(fixture.Threads.Focus());
        Press(fixture, window, new KeyGesture(Key.Enter));
        Assert.True(fixture.Find<ContentControl>("ReaderHost").IsVisible);
        return Task.CompletedTask;
    }, mode, "ru");

    [Fact]
    public void AddUrlAndStopWatchingThroughInspectorKeepsTheCapturedFile() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), DownloadsPaused = true,
                FirstRunSetupVersion = 1, WorkspaceMode = "Advanced", Language = "en"
            }.SaveConfig(profile.Path);
            await using DesktopSessionHost host = new(profile.Path, [new FourChanImageBoard()],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(host) { Width = 800, Height = 900, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            Assert.True(host.IsPaused);
            var fixture = new DownloadWindowFixture(window, host);
            const string address = "https://boards.4chan.org/g/thread/101";
            fixture.Find<TextBox>("UrlInput").Text = address;
            fixture.Layout();
            Click(fixture, fixture.Find<Button>("AddUrlButton"));
            await BooruTestSupport.WaitAsync(() => !window.SessionRowsApplying && window.UrlList.Count == 1
                && fixture.Find<Button>("AdmissionStatusButton").IsVisible, "the admitted URL and its result");
            ThreadRow thread = Assert.Single(window.UrlList);
            Assert.Equal(address, thread.Url);
            Assert.False(string.IsNullOrWhiteSpace(thread.DownloadDirectory));
            Directory.CreateDirectory(thread.DownloadDirectory);
            string path = Path.Combine(thread.DownloadDirectory, "fixture.jpg");
            await File.WriteAllTextAsync(path, "captured media fixture");

            fixture.Select(thread.WatchId);
            ToggleButton details = fixture.Find<ToggleButton>("DetailsToggleButton");
            if (details.IsChecked != true) Click(fixture, details);
            Assert.True(details.IsChecked == true);
            var more = fixture.Find<Button>("InspectorMoreActions");
            Click(fixture, more);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);
            Assert.True(menu.IsOpen);
            var stop = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRemoveButton");
            Assert.True(stop.IsEffectivelyVisible && stop.IsEnabled);
            Assert.Equal(CommandCatalog.Label("watch.remove"), AutomationProperties.GetName(stop));
            ContextGestures.Click(stop);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible
                && AutomationProperties.GetAutomationId(dialog) == "InspectorRemoveConfirm"), "the stop-watching confirmation");
            InspectorRemoveTests.ConfirmStopWatching(window);
            await BooruTestSupport.WaitAsync(() => host.GetView().Threads.Count == 0, "the stopped watch");
            Assert.Equal("captured media fixture", await File.ReadAllTextAsync(path));
        }
    });

    [Fact]
    public void DownloadsInspectorShowsSourceOnInfoAndOffersCopyFromTheOtherTabs() => RunWithGrid(async fixture =>
    {
        DesktopThreadEntry entry = Thread(1, directory: fixture.Window.SessionHost.Config.DownloadPath);
        fixture.ShowThreads([entry]);
        fixture.Select(1);
        var details = fixture.Find<ToggleButton>("DetailsToggleButton");
        if (details.IsChecked != true) Click(fixture, details);
        var source = fixture.Find<StackPanel>("InspectorSourceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.True(source.IsEffectivelyVisible);
        MenuFlyout menu = fixture.OpenInspectorMenu();
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorSourceDetailsMenu");
        foreach (string name in new[] { "InspectorCopyUrlMenu", "InspectorCopyDirectoryMenu" })
            Assert.False(Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == name).IsVisible);
        menu.Hide();

        foreach (string tab in new[] { "InspectorPostTab", "InspectorMediaTab" })
        {
            fixture.SelectInspectorTab(tab);
            Assert.False(source.IsEffectivelyVisible);
            menu = fixture.OpenInspectorMenu();
            foreach (string name in new[] { "InspectorCopyUrlMenu", "InspectorCopyDirectoryMenu" })
            {
                MenuItem copy = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == name);
                Assert.True(copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled);
            }
            menu.Hide();
        }
        fixture.SelectInspectorTab("InspectorInfoTab");
        var clipboard = fixture.Window.Clipboard!;
        foreach (var (textName, buttonName, value) in new[]
        {
            ("InspectorUrl", "InspectorCopyUrlButton", entry.Snapshot.Url),
            ("InspectorDirectory", "InspectorCopyDirectoryButton", entry.Snapshot.DownloadDirectory)
        })
        {
            var text = fixture.Find<SelectableTextBlock>(textName);
            var button = fixture.Find<Button>(buttonName);
            Assert.True(text.IsEffectivelyVisible && button.IsEffectivelyVisible);
            Assert.InRange(Math.Abs(CenterY(text, source) - CenterY(button, source)), 0, 1);
            Assert.Contains("icon-square", button.Classes);
            button.BringIntoView();
            fixture.Layout();
            Click(fixture, button);
            Assert.Equal(value, await clipboard.TryGetTextAsync());
        }
    });

    private static double CenterY(Control control, Visual relativeTo) =>
        control.TranslatePoint(new Point(0, control.Bounds.Height / 2), relativeTo)!.Value.Y;

    private static Rect BoundsIn(Control control, Visual relativeTo) =>
        new(control.TranslatePoint(default, relativeTo)!.Value, control.Bounds.Size);

    private static Rect UrlViewport(TextBox input) => BoundsIn(
        Assert.Single(input.GetVisualDescendants().OfType<ScrollViewer>(), viewer => viewer.Name == "PART_ScrollViewer"), input);

    [Fact]
    public void DownloadsSearchLeavesItsTextAndFocusWithAnActiveComposition() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.FocusDownloadSearch();
        fixture.Layout();
        TextBox field = ById<TextBox>(window, "DownloadSearchInput");
        field.Text = "fixture";
        TextPresenter presenter = Assert.Single(field.GetVisualDescendants().OfType<TextPresenter>());
        presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
        Press(fixture, window, CommandBindings.Gesture("input.focus-download-search")!);
        Press(fixture, window, new KeyGesture(Key.Escape));
        Assert.True(field.IsEffectivelyVisible && field.IsKeyboardFocusWithin);
        Assert.Equal("fixture", field.Text);
        presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
        Press(fixture, window, new KeyGesture(Key.Escape));
        Assert.False(field.IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public void SettingsSectionShortcutAlsoClosesNavigationFromTheShellFooter() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.Width = 740;
        fixture.Layout();
        Button footer = ById<Button>(window, "SettingsNavigationButton");
        Click(fixture, footer);
        Expander sections = ById<Expander>(window, "SettingsSections");
        Assert.True(sections.IsEffectivelyVisible);

        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        ShortcutService.Publish(before.Set("sections.open-navigation", [ShortcutGesture.Parse("Primary+Shift+J")]));
        try
        {
            sections.IsExpanded = false;
            KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture("sections.open-navigation"));
            Assert.True(footer.Focus());
            Press(fixture, window, gesture);
            Assert.True(sections.IsExpanded);
            Assert.True(footer.Focus());
            Press(fixture, window, gesture);
            Assert.False(sections.IsExpanded);
        }
        finally { ShortcutService.Publish(before); }
        return Task.CompletedTask;
    });

    [Fact]
    public void TheInspectionPanelFollowsBothButtonAndEffectiveShortcutAtBothWidths() => RunWithGrid(fixture =>
    {
        fixture.Window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        var button = ById<ToggleButton>(fixture.Window, "DetailsToggleButton");
        var panel = fixture.Find<Border>("WorkspaceInspector");
        var toggle = Assert.IsAssignableFrom<IToggleProvider>(ControlAutomationPeer.CreatePeerForElement(button));
        Assert.True(button.Focusable);
        Assert.DoesNotContain(button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(),
            path => Equals(path.Tag, "chevron-down"));
        foreach (double width in new[] { 1240d, 840d })
        {
            fixture.Window.Width = width;
            fixture.Layout();
            if (panel.IsVisible) Click(fixture, button);
            Click(fixture, button);
            Assert.True(panel.IsVisible && button.IsChecked == true);
            Assert.Equal(ToggleState.On, toggle.ToggleState);

            Point point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, fixture.Window)!.Value;
            IInputElement? hit = fixture.Window.InputHitTest(point);
            bool hitsToggle = hit is Visual visual && (ReferenceEquals(button, visual) || button.IsVisualAncestorOf(visual));
            StyledElement? hitElement = hit as StyledElement;
            string hitMessage = $"width={width}, hit={hit?.GetType().Name ?? "<none>"}, " +
                $"AutomationId={(hitElement == null ? null : AutomationProperties.GetAutomationId(hitElement)) ?? "<none>"}, " +
                $"Name={hitElement?.Name ?? "<none>"}, toggle.Bounds={BoundsInWindow(button)}, inspector.Bounds={BoundsInWindow(panel)}";
            output.WriteLine(hitMessage);
            Assert.True(hitsToggle, hitMessage);
            Border surface = fixture.Find<Border>("DownloadsInspectorSurface");
            Assert.Null(panel.Background);
            if (width == 840)
            {
                Control header = fixture.Find<StackPanel>("DownloadsResultsHeader");
                Assert.True(BoundsInWindow(surface).Top >= BoundsInWindow(header).Bottom - 0.5);
                Assert.Equal(new Thickness(1), surface.BorderThickness);
                Assert.NotNull(surface.Background);
            }
            Click(fixture, button);
            Assert.True(!panel.IsVisible && button.IsChecked == false,
                $"width={width}, panel.IsVisible={panel.IsVisible}, button.IsChecked={button.IsChecked}");

            if (width == 840)
            {
                Click(fixture, button);
                Button close = fixture.Find<Button>("InspectorCloseButton");
                Click(fixture, close);
                Assert.False(panel.IsVisible);
            }

            Assert.True(fixture.Threads.Focus());
            KeyGesture details = CommandBindings.Gesture("thread.details")!;
            Press(fixture, fixture.Window, details);
            Assert.True(panel.IsVisible);
            Press(fixture, fixture.Window, details);
            Assert.False(panel.IsVisible);
            Press(fixture, fixture.Window, details);
            Assert.True(panel.IsVisible);
            Press(fixture, fixture.Window, new KeyGesture(Key.Escape));
            Assert.True(!panel.IsVisible && fixture.Threads.IsKeyboardFocusWithin);
        }
        return Task.CompletedTask;

        Rect BoundsInWindow(Control control) =>
            new(control.TranslatePoint(default, fixture.Window)!.Value, control.Bounds.Size);
    });

    [Theory]
    [InlineData(true, KeyModifiers.Meta)]
    [InlineData(false, KeyModifiers.Control)]
    public void EmptySessionCopyPassesTheShortcutAndEditorsKeepNativeCopy(bool macOS, KeyModifiers primary) => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
        KeyGesture editorCopy = new(Key.C, primary);
        output.WriteLine($"Host OS={Environment.OSVersion}; window platform={window.PlatformImpl?.GetType().Name}; " +
            $"macOS model={macOS}; command modifier={hotkeys.CommandModifiers}; " +
            $"configured copy gestures={string.Join(", ", hotkeys.Copy)}; injected gesture={editorCopy}");
        Assert.Equal(editorCopy, TextBox.CopyGesture);

        fixture.ShowRows([], []);
        window.FocusDownloadSearch();
        fixture.Layout();
        Button copy = fixture.Find<Button>("CopyListUrlsButton");
        Assert.True(copy.IsVisible);
        Assert.False(copy.IsEnabled);

        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("clipboard sentinel");
        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("watch.copy-all-links", [ShortcutGesture.Parse("F8")]));
            Assert.Equal(new KeyGesture(Key.F8), CommandBindings.Gesture("watch.copy-all-links"));
            KeyEventArgs emptyCopy = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F8 };
            window.RaiseEvent(emptyCopy);
            Assert.False(emptyCopy.Handled);
            Assert.Equal("clipboard sentinel", await clipboard.TryGetTextAsync());

            TextBox editor = fixture.Find<TextBox>("DownloadSearchInput");
            const string selectedText = "native editor text";
            editor.Text = selectedText;
            Assert.True(editor.Focus());
            editor.SelectAll();
            Assert.Same(editor, window.FocusManager?.GetFocusedElement());
            Assert.Equal(selectedText, editor.SelectedText);
            Press(fixture, window, editorCopy, PhysicalKey.C);
            Assert.Equal(selectedText, await clipboard.TryGetTextAsync());
        }
        finally { ShortcutService.Publish(original); }
    }, macOS: macOS);

    [Fact]
    public void CopyListUrlsEnablesAndCopiesThreeFilteredRowsWithoutASelection() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        var copy = fixture.Find<Button>("CopyListUrlsButton");
        var status = fixture.Find<TextBlock>("CopyListUrlsStatus");
        var toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        BooruReviewTestPlatform.Resize(window, 1920);
        window.FocusDownloadSearch();
        fixture.Layout();
        Assert.True(copy.IsEffectivelyVisible);
        Assert.False(copy.IsEffectivelyEnabled);

        DesktopThreadEntry[] matches = Enumerable.Range(1, 3)
            .Select(id => Thread(id, $"https://downloads.invalid/match/thread/{id}")).ToArray();
        fixture.ShowThreads([..matches, Thread(4)]);
        Assert.True(copy.IsEffectivelyEnabled);

        fixture.Find<TextBox>("DownloadSearchInput").Text = "match";
        await BooruTestSupport.WaitAsync(() => AutomationProperties.GetName(copy) == Texts.T("downloads.copyResultUrls", 3),
            "three filtered thread URLs");
        fixture.Layout();
        Assert.Equal(3, window.VisibleThreads.Count);
        Assert.Empty(fixture.Threads.SelectedItems);
        Assert.Contains(copy, toolbar.DirectHost!.Children);
        Assert.True(copy.IsEffectivelyEnabled);

        window.SessionHost.Config.DownloadToastLevel = ToastLevel.All;
        ToastHost toasts = fixture.Find<ToastHost>("WorkspaceToasts");
        toasts.CloseAll();
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("clipboard sentinel");
        Assert.False(status.IsVisible);

        Click(fixture, copy);
        await BooruTestSupport.WaitAsync(() => status.IsEffectivelyVisible, "copy confirmation in the list header");
        Assert.Equal(string.Join(Environment.NewLine, matches.Select(entry => entry.Snapshot.Url)), await clipboard.TryGetTextAsync());
        Assert.Equal(Texts.T("downloads.listUrlsCopied", 3), status.Text);
        Assert.False(toasts.HasNotices);
    });

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void CopyListUrlsUsesOnlyTheActiveTabsFilteredResults(string mode) => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        Button copy = fixture.Find<Button>("CopyListUrlsButton");
        Assert.False(copy.IsVisible);
        Button intake = fixture.Find<Button>("DownloadsIntakeMenuButton");
        MenuFlyout menu = Assert.IsType<MenuFlyout>(intake.Flyout);
        var command = copy.Command!;
        DesktopThreadEntry[] threads = [Thread(1, "https://downloads.invalid/match/thread/1"), Thread(2)];
        const string boardMatch = "https://downloads.invalid/match/";
        DesktopBoardEntry board = new(3, new(new("offline", "match"), boardMatch, "Match", "", null, null), "Offline", "/match/");
        DesktopBoardEntry other = new(4, new(new("offline", "b"), "https://downloads.invalid/b/", "Board", "", null, null), "Offline", "/b/");
        fixture.ShowRows(threads, [board, other]);
        var tabs = fixture.Find<TabControl>("DownloadsTabs");
        window.SessionHost.Config.ShowBooruTools = true;
        fixture.CallWindow("RefreshWorkspace");
        window.FocusDownloadSearch();
        fixture.Find<TextBox>("DownloadSearchInput").Text = "match";
        string resultLabel = Texts.T("downloads.copyResultUrls", 1);
        await BooruTestSupport.WaitAsync(() => window.VisibleThreads.Count == 1 && window.VisibleBoards.Count == 1
            && AutomationProperties.GetName(copy) == resultLabel, "one filtered result in both tabs");

        var clipboard = window.Clipboard!;
        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("watch.copy-all-links", [ShortcutGesture.Parse("F8")]));
            foreach (int width in new[] { 800, 1280, 1920, 800 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Assert.Equal(width, window.ClientSize.Width);
                foreach ((string tab, string scope, string expected) in new[]
                {
                    ("ThreadsTab", "downloads.threads", threads[0].Snapshot.Url),
                    ("BoardsTab", "downloads.boards", boardMatch)
                })
                {
                    tabs.SelectedItem = fixture.Find<TabItem>(tab);
                    fixture.Layout();
                    bool overflow = toolbar.OverflowHost!.Children.Contains(copy);
                    Assert.Equal(!overflow, toolbar.DirectHost!.Children.Contains(copy));
                    Assert.Equal(overflow, toolbar.More!.IsVisible);
                    var slot = Assert.IsType<SidebarToggleGroup>(toolbar.DirectHost.Children[^1]);
                    Assert.Same(fixture.Find<Button>("DetailsToggleButton"), Assert.Single(slot.Children));
                    Assert.Same(command, copy.Command);
                    Assert.Equal(resultLabel, AutomationProperties.GetName(copy));
                    Assert.Equal("CopyListUrlsButton", AutomationProperties.GetAutomationId(copy));
                    Assert.Contains(Texts.T(scope), AutomationProperties.GetHelpText(copy));
                    Assert.Contains("F8", AutomationProperties.GetHelpText(copy));
                    Assert.Equal(AutomationProperties.GetHelpText(copy), ToolTip.GetTip(copy));

                    await clipboard.SetTextAsync("");
                    Assert.True(fixture.Find<DataGrid>(tab == "BoardsTab" ? "BoardsDataGrid" : "ThreadsDataGrid").Focus());
                    Press(fixture, window, new KeyGesture(Key.F8));
                    Assert.Equal(expected, await clipboard.TryGetTextAsync());

                    await clipboard.SetTextAsync("");
                    PressCopy();
                    Assert.Equal(expected, await clipboard.TryGetTextAsync());
                    output.WriteLine($"{mode} {tab} {window.ClientSize.Width} DIP, bar {toolbar.Bounds.Width} DIP");
                }
            }

            Click(fixture, intake);
            tabs.SelectedItem = fixture.Find<TabItem>("BooruWatchersTab");
            fixture.Layout();
            Assert.False(menu.IsOpen);
            Assert.False(copy.IsVisible);
            Assert.False(command.CanExecute(null));

            tabs.SelectedItem = fixture.Find<TabItem>("ThreadsTab");
            fixture.Layout();
            Assert.True(command.CanExecute(null));
            fixture.Find<TextBox>("DownloadSearchInput").Text = "";
            await BooruTestSupport.WaitAsync(() => window.VisibleThreads.Count == threads.Length
                && window.VisibleBoards.Count == 2 && AutomationProperties.GetName(copy) == Texts.T("downloads.copyListUrls", 2),
                "the full active thread list");
            await clipboard.SetTextAsync("");
            PressCopy();
            Assert.Equal(string.Join(Environment.NewLine, threads.Select(thread => thread.Snapshot.Url)), await clipboard.TryGetTextAsync());
        }
        finally { ShortcutService.Publish(original); }

        void PressCopy()
        {
            if (toolbar.OverflowHost!.Children.Contains(copy)) Click(fixture, toolbar.More!);
            Assert.True(copy.IsEffectivelyEnabled);
            Assert.True(copy.IsEffectivelyVisible && copy.Focus(NavigationMethod.Tab));
            Press(fixture, TopLevel.GetTopLevel(copy)!, new KeyGesture(Key.Enter));
            Assert.NotEqual(true, toolbar.More!.IsChecked);
        }
    }, mode);

    [Fact]
    public void CopyListUrlsStaysInPlaceDisabledAndNamesWhyWhenTheSearchLeavesNoUrl() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        Button copy = fixture.Find<Button>("CopyListUrlsButton");
        fixture.ShowRows([Thread(1), Thread(2)], []);
        window.FocusDownloadSearch();
        fixture.Find<TextBox>("DownloadSearchInput").Text = "no such thread";
        string label = Texts.T("downloads.copyResultUrls", 0);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (window.VisibleThreads.Count != 0 || AutomationProperties.GetName(copy) != label)
            await Task.Delay(10, deadline.Token);
        fixture.Layout();

        Assert.True(copy.IsVisible);
        Assert.False(copy.IsEffectivelyEnabled);
        Assert.False(copy.Command!.CanExecute(null));
        Assert.True(ToolTip.GetShowOnDisabled(copy));
        string tip = Assert.IsType<string>(ToolTip.GetTip(copy));
        Assert.Contains(Texts.T("downloads.threads"), tip);
        Assert.Contains(Texts.T("downloads.copyListUrlsNone"), tip);
    });

    [Theory]
    [InlineData("Barebones", "de", "Listen-URLs kopieren (2)")]
    [InlineData("Simple", "de", "Listen-URLs kopieren (2)")]
    [InlineData("Advanced", "ru", "Копировать URL списка (2)")]
    public void CopyListUrlsSitsLeftOfColumnsAndMovesAloneIntoOverflowAt800Dip(string mode, string language, string label) =>
        RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        Button copy = fixture.Find<Button>("CopyListUrlsButton");
        Button columns = fixture.Find<Button>("DownloadsColumnsButton");
        Button details = fixture.Find<Button>("DetailsToggleButton");
        var detailsSlot = Assert.IsType<SidebarToggleGroup>(details.Parent);
        Assert.Same(details, Assert.Single(detailsSlot.Children));
        DesktopThreadEntry[] threads = [Thread(1), Thread(2), Thread(5, ""), Thread(6, " ")];
        fixture.ShowThreads(threads);

        BooruReviewTestPlatform.Resize(window, 1280);
        fixture.Layout();
        AssertTrailingActions(copy, columns, detailsSlot);
        Assert.False(toolbar.More!.IsVisible);
        Assert.Equal(label, AutomationProperties.GetName(copy));
        var intake = Assert.IsType<MenuFlyout>(fixture.Find<Button>("DownloadsIntakeMenuButton").Flyout);
        Assert.DoesNotContain(intake.Items.OfType<MenuItem>(), item => CommandBindings.ActionId(item) == "watch.copy-all-links");

        // Keep enough room for the rendered permanent actions and their single-action opener.
        // A wide minimum on Copy makes the overflow transition independent of the test font.
        double copyMinWidth = copy.MinWidth;
        double requiredWidth = toolbar.MoreWidth() + toolbar.Padding.Left + toolbar.Padding.Right
            + toolbar.BorderThickness.Left + toolbar.BorderThickness.Right;
        Control? previous = null;
        foreach (Control control in toolbar.DirectHost!.Children.Where(control => control.IsVisible && control != copy))
        {
            requiredWidth += ActionToolBarPanel.LeadingGap(previous, control) + control.DesiredSize.Width;
            previous = control;
        }
        toolbar.MaxWidth = Math.Ceiling(Math.Max(requiredWidth, toolbar.MeasureMinimumInlineWidth())) + 2;
        copy.MinWidth = toolbar.MaxWidth + 1;
        BooruReviewTestPlatform.Resize(window, 800);
        fixture.Layout();
        Assert.Equal(800, window.ClientSize.Width);
        Assert.Same(copy, Assert.Single(toolbar.OverflowHost!.Children));
        Assert.DoesNotContain(copy, toolbar.DirectHost.Children);
        AssertTrailingActions(columns, detailsSlot);
        Assert.True(toolbar.More.IsEffectivelyVisible && toolbar.More.Focus(NavigationMethod.Tab));
        Assert.Equal(label, AutomationProperties.GetName(toolbar.More));
        Assert.NotEqual(WorkspaceIcons.More, WorkspaceIcons.KeyOf(toolbar.More.Content));
        Press(fixture, window, new KeyGesture(Key.Space));
        await BooruTestSupport.WaitAsync(() => copy.IsEffectivelyVisible && copy.IsKeyboardFocusWithin, "copy action in the list overflow");
        TextBlock caption = Assert.Single(copy.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == label);
        Assert.InRange(caption.TextLayout.WidthIncludingTrailingWhitespace, 1, caption.Bounds.Width + 1);
        Assert.False(Assert.Single(caption.TextLayout.TextLines).HasCollapsed);
        Press(fixture, TopLevel.GetTopLevel(copy)!, new KeyGesture(Key.Escape));
        Assert.NotEqual(true, toolbar.More.IsChecked);
        Assert.True(toolbar.More.IsKeyboardFocusWithin);

        toolbar.MaxWidth = double.PositiveInfinity;
        copy.MinWidth = copyMinWidth;
        BooruReviewTestPlatform.Resize(window, 1280);
        fixture.Layout();
        AssertTrailingActions(copy, columns, detailsSlot);
        Assert.Empty(toolbar.OverflowHost.Children);
        Assert.False(toolbar.More.IsVisible);

        ToolbarLayoutSet original = ToolbarCustomization.Current;
        try
        {
            ToolbarCustomization.Load(original.With("WorkspaceListActions", new ToolbarLayout(ToolbarLabels.Icons,
                ["downloads.toolbar.copy-urls"],
                [new ToolbarItemChoice("downloads.toolbar.copy-urls", ToolbarPlacement.Bar, true)])).Format());
            fixture.Layout();
            AssertTrailingActions(copy, columns, detailsSlot);
            Assert.Equal(label, AutomationProperties.GetName(copy));
        }
        finally { ToolbarCustomization.Load(original.Format()); }

        void AssertTrailingActions(params Control[] expected)
        {
            ActionToolBarPanel host = toolbar.DirectHost!;
            Assert.Equal(expected, host.Children.TakeLast(expected.Length));
            Assert.True(details.IsEffectivelyVisible && details.Focusable);
            foreach (var (left, right) in expected.Zip(expected.Skip(1)))
                Assert.True(left.Bounds.Right <= right.Bounds.Left);
            Assert.Equal(host.Bounds.Width, detailsSlot.Bounds.Right, precision: 1);
            Assert.Equal(detailsSlot.Bounds.Width, details.Bounds.Right, precision: 1);
        }
    }, mode, language);

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void ColumnsShortcutOpensAtTheVisibleColumnsButton(string mode) => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1);
        var columns = fixture.Find<Button>("DownloadsColumnsButton");
        fixture.Layout();
        Assert.True(columns.IsEffectivelyVisible && columns.IsAttachedToVisualTree());

        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("table.choose-columns", [ShortcutGesture.Parse("F8")]));
            var gesture = new KeyGesture(Key.F8);
            foreach (KeyGesture closing in new[] { gesture, new KeyGesture(Key.Escape) })
            {
                Assert.True(fixture.Threads.Focus());
                Press(fixture, fixture.Window, gesture);
                ViewFlyout view = fixture.Window.DownloadsView;
                Assert.Same(columns, view.Flyout.Target);
                Assert.True(view.IsOpen && columns.IsEffectivelyVisible && columns.IsAttachedToVisualTree()
                    && columns.Bounds.Width > 0 && columns.Bounds.Height > 0);
                Assert.Equal(["view.show", "view.arrange", "view.rows"], view.Model.Groups.Select(group => group.TitleKey));
                Assert.IsType<Button>(view.EditorOf(MediaLayoutMenu.ResetId));
                if (mode == "Advanced") Assert.IsType<ToggleButton>(view.EditorOf("ThreadsDataGrid.ThreadNumber"));
                Assert.True(view.Surface.IsKeyboardFocusWithin, $"{mode}: the opened View takes the keyboard, focus is on {Focused()}.");

                Press(fixture, TopLevel.GetTopLevel(view.Surface)!, closing);
                Assert.False(view.IsOpen);
                Assert.True(columns.IsKeyboardFocusWithin, $"{mode}, {closing}: focus returns to View, it is on {Focused()}.");
            }
        }
        finally { ShortcutService.Publish(original); }
        return Task.CompletedTask;

        string Focused() => Describe(fixture.Window.FocusManager?.GetFocusedElement() as Control);
        static string Describe(Control? control) => control == null ? "<none>"
            : $"{control.GetType().Name}#{AutomationProperties.GetAutomationId(control) ?? control.Name ?? "<unnamed>"}";
    }, mode);

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void ColumnsAndDetailsStayRightOfTheActionsAfterCustomization(string mode) => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        var columns = fixture.Find<Button>("DownloadsColumnsButton");
        var details = fixture.Find<ToggleButton>("DetailsToggleButton");
        var slot = Assert.IsType<SidebarToggleGroup>(details.Parent);
        ToolbarLayoutSet original = ToolbarCustomization.Current;
        try
        {
            ToolbarCustomization.Load(original.With("WorkspaceListActions", new ToolbarLayout(ToolbarLabels.Icons,
                ["downloads.toolbar.details", "downloads.toolbar.columns"],
                [new ToolbarItemChoice("downloads.toolbar.details", ToolbarPlacement.Menu, false)])).Format());
            foreach (int width in new[] { 800, 1280, 1920 })
            {
                BooruReviewTestPlatform.Resize(fixture.Window, width);
                fixture.Layout();
                Assert.Equal(toolbar.OverflowHost!.Children.Any(item => item.IsVisible), toolbar.More!.IsVisible);
                Assert.Contains(columns, toolbar.DirectHost!.Children);
                Assert.Same(slot, toolbar.DirectHost.Children[^1]);
                Assert.Same(details, Assert.Single(slot.Children));
                Assert.DoesNotContain(slot, toolbar.OverflowHost!.Children);
                Assert.True(columns.Bounds.Right <= slot.Bounds.Left);
                Assert.Equal(toolbar.DirectHost.Bounds.Width, slot.Bounds.Right, precision: 1);
            }
        }
        finally { ToolbarCustomization.Load(original.Format()); }
        return Task.CompletedTask;
    }, mode);

    [Fact]
    public void TheReadingHistoryArrowContextShortcutAndEscapeKeepTheSameOpenState() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        window.SessionHost.Config.RememberReadingPosition = true;
        await window.SessionHost.RememberReadingPositionAsync(
            new LocalReadingPosition("offline", "a", "1", "10", 0, "10", "A remembered thread"),
            window.SessionHost.ReadingPositionGeneration);
        await window.RefreshReadingHistorySnapshotAsync();
        fixture.Layout();

        var arrow = fixture.Find<ToggleButton>("ContinueReadingHistoryButton");
        var book = fixture.Find<Button>("ContinueReadingButton");
        var history = window.ReadingHistoryList!;
        foreach (var (control, command) in new (Control, string?)[]
        {
            (book, "navigation.continue-reading"),
            (arrow, null),
            (fixture.Find<Button>("PauseButton"), "session.pause"),
            (fixture.Find<Button>("FullscreenButton"), "window.fullscreen"),
            (fixture.Find<Button>("ThemeToggleButton"), null),
            (fixture.Find<MenuItem>("WorkspaceMenuItem"), "navigation.app-menu")
        })
        {
            string name = Assert.IsType<string>(AutomationProperties.GetName(control));
            Assert.False(string.IsNullOrWhiteSpace(name));
            string tip = Assert.IsType<string>(ToolTip.GetTip(control));
            Assert.StartsWith(name, tip);
            if (command != null && CommandCatalog.ShortcutTooltipDisplay(command) is { } keys)
                Assert.Contains(keys, tip);
        }
        Assert.True(arrow.Focusable);
        Click(fixture, arrow);
        Assert.True(history.IsOpen && arrow.IsChecked == true);
        Click(fixture, arrow);
        Assert.True(!history.IsOpen && arrow.IsChecked == false);

        Assert.True(book.Focus());
        var context = new KeyGesture(Key.F10, KeyModifiers.Shift);
        Press(fixture, window, context);
        Assert.True(history.IsOpen && arrow.IsChecked == true);
        Press(fixture, TopLevel.GetTopLevel(history.Panel)!, context);
        Assert.True(!history.IsOpen && arrow.IsChecked == false);
        Assert.True(book.Focus());
        Press(fixture, window, context);
        Press(fixture, TopLevel.GetTopLevel(history.Panel)!, new KeyGesture(Key.Escape));
        Assert.True(!history.IsOpen && arrow.IsChecked == false);
    });

    [Fact]
    public void TheShortcutHelpMenuAndKeyboardControlTheSameWindowAndCheckmark() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        var item = fixture.Find<MenuItem>("ShortcutHelpMenuItem");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        fixture.Layout();
        var help = Assert.IsType<ShortcutsWindow>(ShortcutsWindow.For(window));
        Assert.True(help.IsVisible && item.IsChecked);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.False(help.IsVisible || item.IsChecked);

        KeyGesture shortcut = CommandBindings.Gesture("viewer.shortcut-help")!;
        Press(fixture, window, shortcut);
        help = Assert.IsType<ShortcutsWindow>(ShortcutsWindow.For(window));
        Assert.True(help.IsVisible && item.IsChecked);
        Press(fixture, help, shortcut);
        Assert.False(help.IsVisible || item.IsChecked);
        Press(fixture, window, shortcut);
        help = Assert.IsType<ShortcutsWindow>(ShortcutsWindow.For(window));
        Press(fixture, help, new KeyGesture(Key.Escape));
        Assert.False(help.IsVisible || item.IsChecked);
        return Task.CompletedTask;
    });

    [Fact]
    public void DownloadsSearchUsesCommandFOnMac() =>
        Assert.Equal(new KeyGesture(Key.F, KeyModifiers.Meta),
            Assert.Single(EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS).For("input.focus-download-search"))
                .Resolve(ShortcutPlatform.MacOS));

    [Fact]
    public void StartupPhasesKeepTheAppMenuClearOfTheWindowButtons()
    {
        RunWithGrid(fixture =>
        {
            MainWindow window = fixture.Window;
            string original = Texts.Language;
            try
            {
                foreach (var language in Texts.Languages)
                {
                    Texts.SetLanguage(language.Code);
                    foreach (int width in new[] { 1380, 960 })
                    {
                        BooruReviewTestPlatform.Resize(window, width);
                        fixture.ShowStartupPhase(StartupVerificationIndicator.Resolve(
                            DesktopSessionState.Ready, true, true, false));
                        if (width == 1380)
                            Assert.True(fixture.Find<Grid>("TransferLayoutGrid").IsEffectivelyVisible, language.Code);

                        StartupVerificationSnapshot[] phases =
                        [
                            StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, false, false, false),
                            StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, true, false, false),
                            StartupVerificationIndicator.Resolve(DesktopSessionState.Starting, true, true, false)
                        ];
                        foreach (var phase in phases.OrderBy(phase => phase.Label.Length))
                        {
                            fixture.ShowStartupPhase(phase);
                            Assert.True(window.StartupVerificationControl!.IsEffectivelyVisible);
                            Menu menu = fixture.Find<Menu>("WorkspaceMenuBar");
                            StackPanel captions = fixture.Find<StackPanel>("WindowCaptionButtons");
                            Assert.True(menu.IsEffectivelyVisible && menu.Bounds.Width > 0);
                            bool ownButtons = WindowChrome.ShowsOwnCaptionButtons(WindowChrome.Mode);
                            Assert.Equal(ownButtons, captions.IsEffectivelyVisible);
                            double menuLeft = menu.TranslatePoint(default, window)!.Value.X;
                            double menuRight = menu.TranslatePoint(new Point(menu.Bounds.Width, 0), window)!.Value.X;
                            // Native Mac buttons occupy the leading inset. A hidden custom
                            // caption panel has no arranged position to measure against.
                            double rightLimit = ownButtons ? captions.TranslatePoint(default, window)!.Value.X : window.ClientSize.Width;
                            double leftGap = menuLeft - WindowChrome.LeadingInset(WindowChrome.Mode);
                            Assert.True(leftGap >= 8 && rightLimit - menuRight >= 8,
                                $"{language.Code}, {width}, {phase.Label}: left gap {leftGap}, right gap {rightLimit - menuRight}");
                        }
                    }
                }
            }
            finally { Texts.SetLanguage(original); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(960)]
    [InlineData(1380)]
    [InlineData(1920)]
    public void ViewButtonAlignsWithTheDownloadsDetailsToggle(int width) => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1);
        BooruReviewTestPlatform.Resize(fixture.Window, width);
        fixture.Layout();
        Button view = fixture.Find<Button>("DownloadsColumnsButton");
        Button details = fixture.Find<Button>("DetailsToggleButton");
        Assert.True(view.IsEffectivelyVisible && details.IsEffectivelyVisible);
        Assert.InRange(view.Bounds.Height, 31, 33);
        Assert.InRange(Math.Abs(view.Bounds.Height - details.Bounds.Height), 0, 1);
        Point Center(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, fixture.Window)!.Value;
        Assert.InRange(Math.Abs(Center(view).Y - Center(details).Y), 0, 1);
        return Task.CompletedTask;
    });

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise, string workspaceMode = "Advanced", string language = "en",
        bool? macOS = null) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), workspaceMode, language, macOS: macOS);

    private static T ById<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(DownloadWindowFixture fixture, Control control)
    {
        Assert.True(control.IsEffectivelyVisible);
        Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, fixture.Window)!.Value;
        fixture.Window.MouseDown(point, MouseButton.Left);
        fixture.Window.MouseUp(point, MouseButton.Left);
        fixture.Layout();
    }

    private static void Press(DownloadWindowFixture fixture, TopLevel target, KeyGesture gesture, PhysicalKey physicalKey = PhysicalKey.None)
    {
        var modifiers = (RawInputModifiers)gesture.KeyModifiers;
        target.KeyPress(gesture.Key, modifiers, physicalKey, null);
        TopLevel receiver = target.PlatformImpl != null ? target : fixture.Window;
        receiver.KeyRelease(gesture.Key, modifiers, physicalKey, null);
        fixture.Layout();
    }
}
