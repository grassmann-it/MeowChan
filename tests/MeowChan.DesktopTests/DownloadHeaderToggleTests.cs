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
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;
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
    public void TheDownloadsDividerSpansTheTabsAndTheirActions(double width) => RunWithGrid(fixture =>
    {
        fixture.Window.Width = width;
        fixture.Layout();
        Border panel = fixture.Find<Border>("DownloadsPanel");
        Border header = fixture.Find<Border>("DownloadsListHeader");
        TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");
        Assert.Equal(1d, header.BorderThickness.Bottom);
        Assert.NotNull(header.BorderBrush);
        Assert.True(header.Bounds.Width > tabs.Bounds.Width);
        Assert.InRange(Math.Abs(header.Bounds.Width - panel.Bounds.Width), 0, 2);
        Border tabDivider = Assert.Single(tabs.GetVisualDescendants().OfType<Border>(),
            border => border.Name == "PART_BorderSeparator");
        Assert.False(tabDivider.IsVisible);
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
        MenuItem lastResults = Assert.Single(menu.Items.OfType<MenuItem>(), item =>
            AutomationProperties.GetAutomationId(item) == "DownloadsLastAdmissionResults");
        Assert.False(lastResults.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(lastResults));
        Assert.Equal(Texts.T("downloads.noSessionResults"), ToolTip.GetTip(lastResults));
        Assert.Equal(ToolTip.GetTip(lastResults), AutomationProperties.GetHelpText(lastResults));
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
        Assert.True(fixture.Find<Button>("AddUrlButton").IsKeyboardFocusWithin);
        Press(fixture, window, new KeyGesture(Key.Tab));
        Assert.True(fixture.Find<Button>("DownloadsIntakeMenuButton").IsKeyboardFocusWithin);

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
        TextBox report = ById<TextBox>(content, "admission.results");
        Assert.Contains(draft, report.Text);
        Assert.True(report.Focus());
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
        Assert.True(lastResults.IsEnabled);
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
        var chevron = Assert.Single(status.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(),
            path => Equals(path.Tag, "chevron-down"));
        // The vector fills only half the height of its square layout slot.
        var geometry = Assert.IsAssignableFrom<Avalonia.Media.Geometry>(chevron.RenderedGeometry);
        double chevronY = chevron.TranslatePoint(geometry.Bounds.Center, status)!.Value.Y;
        Assert.InRange(Math.Abs(chevronY - CenterY(fixture.Find<TextBlock>("AdmissionStatusText"), status)), 0, 1);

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

    [Fact]
    public void DownloadsInspectorSourceIsBehindTheMoreMenuAndShowsBothCopyActionsOnDemand() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        var details = fixture.Find<ToggleButton>("DetailsToggleButton");
        if (details.IsChecked != true) Click(fixture, details);
        var source = fixture.Find<StackPanel>("InspectorSourceDetails");
        fixture.Layout();
        // MR-01: URL and folder no longer take header room; the "..." menu offers them and shows this block on demand.
        Assert.False(source.IsEffectivelyVisible);
        fixture.CallWindow("OpenInspectorSourceDetails");
        fixture.Layout();
        Assert.True(source.IsEffectivelyVisible);
        foreach (var (textName, buttonName) in new[]
        {
            ("InspectorUrl", "InspectorCopyUrlButton"),
            ("InspectorDirectory", "InspectorCopyDirectoryButton")
        })
        {
            var text = fixture.Find<SelectableTextBlock>(textName);
            var button = fixture.Find<Button>(buttonName);
            Assert.True(text.IsEffectivelyVisible && button.IsEffectivelyVisible);
            Assert.InRange(Math.Abs(CenterY(text, source) - CenterY(button, source)), 0, 1);
            Assert.Contains("icon-square", button.Classes);
        }
        return Task.CompletedTask;
    });

    private static double CenterY(Control control, Visual relativeTo) =>
        control.TranslatePoint(new Point(0, control.Bounds.Height / 2), relativeTo)!.Value.Y;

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
            if (width == 1240)
            {
                Assert.True(hitsToggle, hitMessage);
                Click(fixture, button);
            }
            else
            {
                Assert.False(hitsToggle, hitMessage);
                Button close = Assert.Single(fixture.Window.GetVisualDescendants().OfType<Button>(), candidate =>
                    ControlAutomationPeer.CreatePeerForElement(candidate)?.GetAutomationId() == "InspectorCloseButton");
                Click(fixture, close);
            }
            Assert.True(!panel.IsVisible && button.IsChecked == false,
                $"width={width}, panel.IsVisible={panel.IsVisible}, button.IsChecked={button.IsChecked}");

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

    [Fact]
    public void EmptySessionCopyPassesTheShortcutAndEditorsKeepNativeCopy() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        fixture.ShowRows([], []);
        window.FocusDownloadSearch();
        fixture.Layout();
        Button copy = fixture.Find<Button>("CopyAllUrlsButton");
        Assert.True(copy.IsEffectivelyVisible);
        Assert.False(copy.IsEnabled);

        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("clipboard sentinel");
        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("watch.copy-all-links", [ShortcutGesture.Parse("F8")]));
            KeyEventArgs emptyCopy = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F8 };
            window.RaiseEvent(emptyCopy);
            Assert.False(emptyCopy.Handled);
            Assert.Equal("clipboard sentinel", await clipboard.TryGetTextAsync());

            TextBox editor = fixture.Find<TextBox>("DownloadSearchInput");
            editor.Text = "native editor text";
            Assert.True(editor.Focus());
            editor.SelectAll();
            KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            Press(fixture, window, new KeyGesture(Key.C, primary));
            Assert.Equal("native editor text", await clipboard.TryGetTextAsync());
        }
        finally { ShortcutService.Publish(original); }
    });

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void CopyListUrlsFollowsAvailableWidthAndCopiesExactlyTheSearchResults(string mode) => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        Button copy = fixture.Find<Button>("CopyAllUrlsButton");
        Assert.False(copy.IsVisible);
        var command = copy.Command!;
        const string boardUrl = "https://downloads.invalid/a/";
        DesktopThreadEntry[] threads = [Thread(1), Thread(2), Thread(4, boardUrl), Thread(5, ""), Thread(6, " ")];
        DesktopBoardEntry board = new(3, new(new("offline", "a"), boardUrl, "Board", "", null, null), "Offline", "/a/");
        fixture.ShowRows(threads, [board]);
        string all = string.Join(Environment.NewLine, new[] { threads[0].Snapshot.Url, threads[1].Snapshot.Url, boardUrl });
        // With a search the action copies exactly the rows the search leaves in either tab and says so.
        string expected = threads[0].Snapshot.Url;
        string resultLabel = Texts.T("downloads.copyResultUrls", 1);
        var tabs = fixture.Find<TabControl>("DownloadsTabs");
        window.SessionHost.Config.ShowBooruTools = true;
        fixture.CallWindow("RefreshWorkspace");
        window.FocusDownloadSearch();
        fixture.Find<TextBox>("DownloadSearchInput").Text = "Thread 1";
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        // Downloads applies the thread and board search plans in separate dispatcher slices; the label follows the finished search.
        while (window.VisibleThreads.Count != 1 || window.VisibleBoards.Count != 0 || AutomationProperties.GetName(copy) != resultLabel)
            await Task.Delay(10, deadline.Token);

        foreach (int width in new[] { 760, 1440, 1920, 760 })
        {
            BooruReviewTestPlatform.Resize(window, width);
            Assert.Equal(width, window.ClientSize.Width);
            foreach (string tab in new[] { "ThreadsTab", "BoardsTab" })
            {
                tabs.SelectedItem = fixture.Find<TabItem>(tab);
                fixture.Layout();
                bool direct = toolbar.DirectHost!.Children.Contains(copy);
                Assert.NotEqual(direct, toolbar.OverflowHost!.Children.Contains(copy));
                Assert.True(direct, $"The English result label fits the {toolbar.Bounds.Width} DIP toolbar.");
                if (width >= 1440)
                {
                    Assert.Contains(fixture.Find<Button>("DownloadsColumnsButton"), toolbar.DirectHost.Children);
                    Assert.False(toolbar.More!.IsVisible);
                    Assert.Empty(toolbar.OverflowHost.Children);
                }
                Assert.Same(command, copy.Command);
                Assert.Equal(resultLabel, AutomationProperties.GetName(copy));
                Assert.Equal("CopyAllUrlsButton", AutomationProperties.GetAutomationId(copy));
                Assert.Contains(Texts.T("downloads.copyListUrlsHint"), AutomationProperties.GetHelpText(copy));
                Assert.InRange(copy.TranslatePoint(new Point(copy.Bounds.Width, 0), toolbar)!.Value.X, copy.Bounds.Width, toolbar.Bounds.Width + 1);
                output.WriteLine($"{mode} {tab} {window.ClientSize.Width} DIP, bar {toolbar.Bounds.Width} DIP, direct={direct}");
            }
        }
        toolbar.MaxWidth = 160;
        fixture.Layout();
        Assert.Contains(copy, toolbar.OverflowHost!.Children);
        Assert.Contains(fixture.Find<Button>("DetailsToggleButton"), toolbar.DirectHost!.Children);
        var clipboard = window.Clipboard!;
        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("watch.copy-all-links", [ShortcutGesture.Parse("F8")]));
            string expectedHelp = resultLabel + " · F8\n" + Texts.T("downloads.copyListUrlsHint");
            AssertCopyHelp();
            fixture.CallWindow("RefreshWorkspace");
            AssertCopyHelp();
            fixture.CallWindow("LocalizeWorkspace");
            AssertCopyHelp();

            void AssertCopyHelp()
            {
                Assert.Equal(expectedHelp, ToolTip.GetTip(copy));
                Assert.Equal(expectedHelp, AutomationProperties.GetHelpText(copy));
            }

            Assert.True(fixture.Find<DataGrid>("BoardsDataGrid").Focus());
            Press(fixture, window, new KeyGesture(Key.F8));
            Assert.Equal(expected, await clipboard.TryGetTextAsync());
        }
        finally { ShortcutService.Publish(original); }
        await clipboard.SetTextAsync("");
        Click(fixture, toolbar.More!);
        Assert.True(copy.IsKeyboardFocusWithin);
        Press(fixture, TopLevel.GetTopLevel(copy)!, new KeyGesture(Key.Space));
        Assert.Equal(expected, await clipboard.TryGetTextAsync());
        toolbar.MaxWidth = double.PositiveInfinity;
        BooruReviewTestPlatform.Resize(window, 1440);
        tabs.SelectedItem = fixture.Find<TabItem>("BooruWatchersTab");
        fixture.Layout();
        Assert.False(copy.IsVisible);
        Assert.False(command.CanExecute(null));
        tabs.SelectedItem = fixture.Find<TabItem>("ThreadsTab");
        fixture.Layout();
        Assert.True(copy.IsEffectivelyVisible && command.CanExecute(null));
        await clipboard.SetTextAsync("");
        Click(fixture, copy);
        Assert.Equal(expected, await clipboard.TryGetTextAsync());

        // Without the search the same action copies every list URL once and its label names the list again.
        fixture.Find<TextBox>("DownloadSearchInput").Text = "";
        using CancellationTokenSource cleared = new(TimeSpan.FromSeconds(5));
        string listLabel = Texts.T("downloads.copyListUrls", 3);
        while (window.VisibleThreads.Count != threads.Length || window.VisibleBoards.Count != 1 || AutomationProperties.GetName(copy) != listLabel)
            await Task.Delay(10, cleared.Token);
        fixture.Layout();
        Assert.Contains(Texts.T("downloads.copyListUrlsHint"), AutomationProperties.GetHelpText(copy));
        await clipboard.SetTextAsync("");
        Click(fixture, copy);
        Assert.Equal(all, await clipboard.TryGetTextAsync());
    }, mode);

    [Fact]
    public void CopyListUrlsStaysInPlaceDisabledAndNamesWhyWhenTheSearchLeavesNoUrl() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        Button copy = fixture.Find<Button>("CopyAllUrlsButton");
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
        Assert.Contains(Texts.T("downloads.copyListUrlsHint"), tip);
        Assert.Contains(Texts.T("downloads.copyListUrlsNone"), tip);
    });

    [Theory]
    [InlineData("Barebones", "de", "Listen-URLs kopieren (3)", false)]
    [InlineData("Simple", "de", "Listen-URLs kopieren (3)", false)]
    [InlineData("Advanced", "de", "Listen-URLs kopieren (3)", false)]
    [InlineData("Barebones", "ru", "Копировать URL списка (3)", false)]
    [InlineData("Simple", "ru", "Копировать URL списка (3)", false)]
    [InlineData("Advanced", "ru", "Копировать URL списка (3)", false)]
    public void LocalizedCopyListUrlsFitsOrRemainsReachableUnderMore(string mode, string language, string label, bool directAt760) => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        Button copy = fixture.Find<Button>("CopyAllUrlsButton");
        const string boardUrl = "https://downloads.invalid/a/";
        DesktopThreadEntry[] threads = [Thread(1), Thread(2)];
        DesktopBoardEntry board = new(3, new(new("offline", "a"), boardUrl, "Board", "", null, null), "Offline", "/a/");
        fixture.ShowRows(threads, [board]);
        string expected = string.Join(Environment.NewLine, threads.Select(thread => thread.Snapshot.Url).Append(boardUrl));
        window.SessionHost.Config.ShowBooruTools = true;
        fixture.CallWindow("RefreshWorkspace");
        TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");
        ToggleButton more = toolbar.More!;
        var clipboard = window.Clipboard!;

        foreach (int width in new[] { 760, 1440, 760 })
        {
            BooruReviewTestPlatform.Resize(window, width);
            Assert.Equal(width, window.ClientSize.Width);
            foreach (string tab in new[] { "ThreadsTab", "BoardsTab" })
            {
                tabs.SelectedItem = fixture.Find<TabItem>(tab);
                fixture.Layout();
                bool direct = toolbar.DirectHost!.Children.Contains(copy);
                string state = $"{language}/{mode}/{tab} at {width} DIP, bar {toolbar.Bounds.Width} DIP, direct={direct}";
                Assert.True(direct == (width > 760 || directAt760), state);
                Assert.Equal(!direct, toolbar.OverflowHost!.Children.Contains(copy));

                if (!direct)
                {
                    Assert.False(copy.IsAttachedToVisualTree() && copy.IsEffectivelyVisible);
                    AssertFits(more, toolbar);
                    Assert.True(more.Focus(NavigationMethod.Tab), state);
                    Press(fixture, window, new KeyGesture(Key.Space));
                    Assert.True(more.IsChecked, state);
                    await BooruTestSupport.WaitAsync(() => copy.IsEffectivelyVisible && copy.IsKeyboardFocusWithin, state + ": focus on the copy action under More");
                }
                else AssertFits(copy, toolbar);

                Assert.Equal(label, AutomationProperties.GetName(copy));
                TextBlock caption = Assert.Single(copy.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == label);
                Assert.InRange(caption.TextLayout.WidthIncludingTrailingWhitespace, 1, caption.Bounds.Width + 1);
                Assert.False(Assert.Single(caption.TextLayout.TextLines).HasCollapsed);
                AssertFits(caption, copy);

                await clipboard.SetTextAsync("");
                if (direct) Click(fixture, copy);
                else Press(fixture, TopLevel.GetTopLevel(copy)!, new KeyGesture(Key.Space));
                Assert.Equal(expected, await clipboard.TryGetTextAsync());
                Assert.False(more.IsChecked);
                output.WriteLine(state);
            }
        }

        static void AssertFits(Visual child, Visual host)
        {
            Assert.True(child.IsEffectivelyVisible);
            Point origin = child.TranslatePoint(default, host)!.Value;
            Assert.InRange(origin.X, 0, host.Bounds.Width - child.Bounds.Width + 1);
        }
    }, mode, language);

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void ColumnsShortcutOpensAtAVisibleAnchorWhileColumnsSitsUnderTheClosedMore(string mode) => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1);
        var columns = fixture.Find<ToggleButton>("DownloadsColumnsButton");
        KeepOnlyColumnsUnderMore(fixture);
        Assert.True(columns.IsVisible && !columns.IsAttachedToVisualTree(),
            $"{mode}: Columns is expected under the closed More (IsVisible={columns.IsVisible}, attached={columns.IsAttachedToVisualTree()}).");

        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("table.choose-columns", [ShortcutGesture.Parse("F8")]));
            var gesture = new KeyGesture(Key.F8);
            foreach (KeyGesture closing in new[] { gesture, new KeyGesture(Key.Escape) })
            {
                Assert.True(fixture.Threads.Focus());
                Press(fixture, fixture.Window, gesture);
                var menu = Assert.IsType<ContextMenu>(columns.ContextMenu);
                Control? anchor = menu.PlacementTarget;
                Assert.True(menu.IsOpen && anchor is { IsEffectivelyVisible: true } && anchor.IsAttachedToVisualTree()
                    && anchor.Bounds.Width > 0 && anchor.Bounds.Height > 0,
                    $"{mode}: menu.IsOpen={menu.IsOpen}, anchor={Describe(anchor)}, attached={anchor?.IsAttachedToVisualTree()}, " +
                    $"visible={anchor?.IsEffectivelyVisible}, bounds={anchor?.Bounds}");
                Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "archive.columnsReset"));
                if (mode == "Advanced") Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "ThreadsDataGrid.ThreadNumber"));
                Assert.True(menu.IsKeyboardFocusWithin, $"{mode}: the opened menu takes the keyboard, focus is on {Focused()}.");

                Press(fixture, TopLevel.GetTopLevel(menu)!, closing);
                Assert.True(!menu.IsOpen && columns.IsChecked == false && columns.ContextMenu == null,
                    $"{mode}, {closing}: menu.IsOpen={menu.IsOpen}, columns.IsChecked={columns.IsChecked}");
                Assert.True(fixture.Threads.IsKeyboardFocusWithin, $"{mode}, {closing}: focus returns to the table, it is on {Focused()}.");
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
    public void ColumnsShortcutWorksFromTheOpenDownloadsOverflow(string mode) => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        ActionToolBar toolbar = KeepOnlyColumnsUnderMore(fixture);
        var more = Assert.IsAssignableFrom<ToggleButton>(toolbar.More);
        Click(fixture, more);
        Assert.True(more.IsChecked);
        var overflow = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(toolbar.OverflowHost));
        var columns = ById<ToggleButton>(overflow, "DownloadsColumnsButton");
        Assert.True(columns.IsKeyboardFocusWithin, "The sole More action must receive keyboard focus.");

        ShortcutBindingsSection original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(original.Set("table.choose-columns", [ShortcutGesture.Parse("F8")]));
            var gesture = new KeyGesture(Key.F8);
            Press(fixture, overflow, gesture);
            var menu = Assert.IsType<ContextMenu>(columns.ContextMenu);
            Assert.True(menu.IsOpen, "The shortcut opens the columns menu.");
            Assert.False(more.IsChecked);
            // The shortcut closes More and anchors the column picker at the visible toggle.
            Assert.Same(more, menu.PlacementTarget);
            Assert.True(menu.IsKeyboardFocusWithin,
                $"The columns menu receives focus. Focused: {fixture.Window.FocusManager?.GetFocusedElement()}");
            Press(fixture, TopLevel.GetTopLevel(menu)!, gesture);
            Assert.False(menu.IsOpen);
        }
        finally { ShortcutService.Publish(original); }
        return Task.CompletedTask;
    }, mode);

    private static ActionToolBar KeepOnlyColumnsUnderMore(DownloadWindowFixture fixture)
    {
        ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        BooruReviewTestPlatform.Resize(fixture.Window, 1440);
        fixture.Layout();
        Assert.False(toolbar.More!.IsVisible);
        toolbar.MaxWidth = toolbar.DirectHost!.DesiredSize.Width - 1;
        fixture.Layout();
        Assert.Same(fixture.Find<ToggleButton>("DownloadsColumnsButton"), Assert.Single(toolbar.OverflowHost!.Children));
        return toolbar;
    }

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

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise, string workspaceMode = "Advanced", string language = "en") =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), workspaceMode, language);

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

    private static void Press(DownloadWindowFixture fixture, TopLevel target, KeyGesture gesture)
    {
        var modifiers = (RawInputModifiers)gesture.KeyModifiers;
        target.KeyPress(gesture.Key, modifiers, PhysicalKey.None, null);
        TopLevel receiver = target.PlatformImpl != null ? target : fixture.Window;
        receiver.KeyRelease(gesture.Key, modifiers, PhysicalKey.None, null);
        fixture.Layout();
    }
}
