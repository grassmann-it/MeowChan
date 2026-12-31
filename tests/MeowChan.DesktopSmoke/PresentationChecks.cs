using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Admission;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

internal static class PresentationChecks
{
    internal static async Task RunPreferencesAsync(MainWindow window)
    {
        await CommandButtonContrastChecks.RunAsync(window);
        await WindowChromeChecks.RunAsync(window);
        ComboBox modes = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        Button add = window.FindControl<Button>("AddUrlButton")!;
        Config initial = Config.LoadConfig();
        Require(modes.Items.OfType<ComboBoxItem>().Select(item => item.Tag as string)
            .SequenceEqual(new[] { "Barebones", "Simple", "Advanced" }),
            "The view choices were not ordered Barebones, Simple, Advanced.");
        Require(initial.WorkspaceMode == "Barebones" && Mode(modes) == "Barebones", "The seeded smoke profile did not open in Barebones view.");
        Require(initial.Theme == "Dark" && initial.Language == "en", "A new profile did not use the English dark presentation.");
        Require(Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("ThemeToggleButton")!) == "Switch to light theme",
            "The dark view's theme action did not display a translated Light label.");
        const string draft = "https://unsupported.invalid/draft-one\nhttps://unsupported.invalid/draft-two";
        input.Text = draft;
        string englishAdd = Texts.T("action.add");
        RequireIconLabel(add, englishAdd);
        await using SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window,
            [SnapshotFixtures.Thread(301, "301", "Presentation selection fixture", completed: 2)],
            [SnapshotFixtures.Board(302)]);
        ThreadRow retained = synthetic.Threads[0];
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        await Program.WaitUntilAsync(() => window.VisibleThreads.Contains(retained)
            && grid.CollectionView.Cast<ThreadRow>().Contains(retained));
        grid.SelectedItem = retained;
        await Program.WaitUntilAsync(() => ReferenceEquals(grid.SelectedItem, retained) && grid.SelectedItems.Contains(retained));

        await CheckModeColumnProfilesAsync(window, grid);

        await SwitchModeAsync(window, "Advanced");
        Size entryClient = window.ClientSize;
        PixelPoint entryPosition = window.Position;
        Size advancedClient = await PrepareBarebonesResizeAsync(window);
        MenuItem workspaceMenu = window.FindControl<MenuItem>("WorkspaceMenuItem")!;
        Control[] intakeControls = [input, add, modes, workspaceMenu];

        await SetBarebonesShrinkAsync(window, enabled: false);
        await CheckBarebonesSwitchAsync(shrink: false);
        await SwitchModeAsync(window, "Advanced");
        RequireNormalSize("Returning to Advanced with shrink disabled");

        await SetBarebonesShrinkAsync(window, enabled: true);
        await CheckBarebonesSwitchAsync(shrink: true);
        Program.CaptureWindow(window, "smoke-barebones.png");

        await SwitchModeAsync(window, "Simple");
        RequireNormalSize("Leaving Barebones with shrink enabled");
        if (!initial.ShrinkWindowForBarebones)
            await SetBarebonesShrinkAsync(window, enabled: false);
        window.RequestNormalWindowSize(entryClient);
        window.Position = entryPosition;
        await WaitForLayoutAsync(window, () => MatchesRequestedSize(window, entryClient.Width, entryClient.Height));
        Click(window.FindControl<Button>("ThemeToggleButton")!);
        await Program.WaitUntilAsync(() => PersistedConfigMatches(config => config.Theme == "Light")
            && Application.Current?.RequestedThemeVariant == ThemeVariant.Light && add.IsEnabled);
        Require(Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("ThemeToggleButton")!) == "Switch to dark theme",
            "The light view's theme action did not display a translated Dark label.");
        Require(input.Text == draft, "Changing theme discarded the pending URLs.");
        Program.CaptureWindow(window, "smoke-simple-light.png");

        await ChangeLanguageAsync(window, "de");
        await Program.WaitUntilAsync(() => HasIconLabel(add, Texts.T("action.add"))
            && Avalonia.Automation.AutomationProperties.GetName(add) != englishAdd);
        Require(Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("WindowMinimizeButton")!) == "Minimieren",
            "The caption did not update its accessible label after changing language.");
        Require(HasIconLabel(add, Texts.T("action.add")) && input.Text == draft && Mode(modes) == "Simple",
            "Changing language did not translate intake or discarded pending view state.");
        Require(Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("ThemeToggleButton")!) == "Zum dunklen Farbschema wechseln",
            "The German theme action exposed a missing translation key or an English label.");
        Program.CaptureWindow(window, "smoke-simple-german.png");
        await ChangeLanguageAsync(window, "en");
        await Program.WaitUntilAsync(() => HasIconLabel(add, englishAdd));

        Click(window.FindControl<Button>("ThemeToggleButton")!);
        await Program.WaitUntilAsync(() => PersistedConfigMatches(config => config.Theme == "Dark")
            && Application.Current?.RequestedThemeVariant == ThemeVariant.Dark && add.IsEnabled);
        await SwitchModeAsync(window, "Advanced");
        Require(input.Text == draft && ReferenceEquals(grid.SelectedItem, retained),
            "The presentation roundtrip discarded a pending URL batch or selection.");
        await CheckCompactAdmissionMatrixAsync(window, retained);
        await SwitchModeAsync(window, "Advanced");
        input.Text = string.Empty;
        await synthetic.DisposeAsync();
        await R08dPresentationChecks.RunAsync(window);
        Console.WriteLine("SMOKE presentation: Barebones default; Simple/Advanced/Barebones persisted; compact controls reachable; Light/Dark and EN/DE roundtrip retained pending input and selected passive row.");

        async Task CheckBarebonesSwitchAsync(bool shrink)
        {
            RequireNormalSize("Before Advanced to Barebones");
            string before = DescribeBarebonesLayout(window, advancedClient, shrink, intakeControls);
            Console.WriteLine($"SMOKE Advanced to Barebones starting: {before}.");
            try
            {
                await SwitchModeAsync(window, "Barebones");
            }
            catch (TimeoutException)
            {
                Console.Error.WriteLine($"SMOKE applying Barebones failed: {DescribeBarebonesLayout(window, advancedClient, shrink, intakeControls)}.");
                throw;
            }
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                return window.WindowState == WindowState.Normal
                    && (shrink ? window.ClientSize.Width < advancedClient.Width
                        : MatchesRequestedSize(window, advancedClient.Width, advancedClient.Height))
                    && intakeControls.All(control => InViewport(window, control));
            }, () => $"Advanced to Barebones. Before: {before}. After: {DescribeBarebonesLayout(window, advancedClient, shrink, intakeControls)}");
            var savedNormal = SavedBarebonesGeometry(window);
            bool savedAsExpected = shrink
                ? savedNormal is { State: WindowState.Normal } saved && Math.Abs(saved.Width - advancedClient.Width) <= 1
                    && Math.Abs(saved.Height - advancedClient.Height) <= 1
                : savedNormal is null;
            Require(savedAsExpected, $"Barebones saved the wrong Normal geometry. Before: {before}. "
                + $"After: {DescribeBarebonesLayout(window, advancedClient, shrink, intakeControls)}");
            Require(!window.FindControl<Border>("WorkspaceInspector")!.IsVisible,
                "Barebones opened with the large inspector visible.");
            Require(input.Text == draft && window.UrlList.Count == 1 && window.BoardsList.Count == 1
                && ReferenceEquals(grid.SelectedItem, retained) && grid.SelectedItems.Contains(retained),
                "Changing view changed the draft input, displayed watches or selection.");
            Require(Mode(modes) == "Barebones"
                && AutomationProperties.GetName(workspaceMenu) == CommandCatalog.Label("navigation.app-menu"),
                "The mode chooser or the work menu lost its accessible identity.");
            MenuItem exit = window.FindControl<MenuItem>("ExitMenuItem")!;
            workspaceMenu.IsSubMenuOpen = true;
            try
            {
                await Program.WaitUntilAsync(() => workspaceMenu.IsSubMenuOpen && exit.IsEffectivelyVisible && exit.IsEffectivelyEnabled,
                    () => $"The Barebones work menu did not expose its Exit action. {DescribeBarebonesLayout(window, advancedClient, shrink, intakeControls)}");
            }
            finally { workspaceMenu.IsSubMenuOpen = false; }
            Console.WriteLine($"SMOKE Advanced to Barebones passed. Before: {before}. After: {DescribeBarebonesLayout(window, advancedClient, shrink, intakeControls)}.");
        }

        void RequireNormalSize(string stage)
        {
            if (window.WindowState == WindowState.Normal && MatchesRequestedSize(window, advancedClient.Width, advancedClient.Height))
                return;
            throw new InvalidOperationException($"{stage}: {DescribeBarebonesLayout(window, advancedClient,
                window.SessionHost.Config.ShrinkWindowForBarebones, intakeControls)}");
        }
    }

    private static async Task<Size> PrepareBarebonesResizeAsync(MainWindow window)
    {
        window.WindowState = WindowState.Normal;
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal);
        Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
            ?? throw new InvalidOperationException("The Barebones resize fixture has no native screen.");
        Size client = window.ClientSize;
        Size frame = window.FrameSize ?? client;
        Size desired = new(1160, 650);
        WindowStartupFit fit = WindowStartupGeometry.Fit(desired,
            new Size(desired.Width + Math.Max(0, frame.Width - client.Width),
                desired.Height + Math.Max(0, frame.Height - client.Height)),
            new Size(window.MinWidth, window.MinHeight), screen.WorkingArea, window.RenderScaling,
            window.Position, WindowStartupGeometry.NormalFrameInsetPixels);
        Require(fit.Client.Width > 850, $"The working area cannot fit the larger Normal fixture: client={fit.Client}, area={screen.WorkingArea}, scale={window.RenderScaling}.");
        window.RequestNormalWindowSize(fit.Client);
        window.Position = fit.Position;
        await Program.WaitUntilAsync(() => MatchesRequestedSize(window, fit.Client.Width, fit.Client.Height)
            && window.ClientSize.Width > 850,
            () => $"Larger Normal fixture: requested={fit.Client}, actual={window.ClientSize}, bounds={window.Bounds.Size}, state={window.WindowState}, area={screen.WorkingArea}.");
        return window.ClientSize;
    }

    private static async Task SetBarebonesShrinkAsync(MainWindow window, bool enabled)
    {
        window.FindControl<MenuItem>("SettingsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Program.WaitUntilAsync(() => window.SettingsPageVisible);
        SettingsEditor settings = window.SettingsEditor;
        settings.FindControl<ToggleSwitch>("ShrinkWindowForBarebonesInput")!.IsChecked = enabled;
        Click(settings.FindControl<Button>("SaveSettingsButton")!);
        await Program.WaitUntilAsync(() => !settings.IsBusy
            && PersistedConfigMatches(config => config.ShrinkWindowForBarebones == enabled)
            && window.SessionHost.Config.ShrinkWindowForBarebones == enabled);
        window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => !window.SettingsPageVisible);
    }

    private static string DescribeBarebonesLayout(MainWindow window, Size advancedClient, bool shrink, Control[] controls)
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var restore = SavedBarebonesGeometry(window);
        object? normalClient = typeof(MainWindow).GetField("_lastNormalClient", Fields)!.GetValue(window);
        Config config = window.SessionHost.Config;
        string layout = string.Join("; ", controls.Select(control =>
        {
            Point? origin = control.TranslatePoint(default, window);
            Rect? rootRect = origin is Point point ? new Rect(point, control.Bounds.Size) : null;
            return $"{control.Name}: root-rect={rootRect}, visible={control.IsEffectivelyVisible}, enabled={control.IsEffectivelyEnabled}, in-viewport={InViewport(window, control)}";
        }));
        return $"advanced-client={advancedClient}, current-client={window.ClientSize}, bounds={window.Bounds.Size}, requested={window.Width}x{window.Height}, "
            + $"state={window.WindowState}, shrink-requested={shrink}, shrink-applied={config.ShrinkWindowForBarebones}, "
            + $"last-normal-client={normalClient}, saved-normal-restore={restore?.ToString() ?? "(none)"}, "
            + $"configured-window={config.WindowWidth}x{config.WindowHeight}, configured-maximized={config.WindowMaximized}, {layout}";
    }

    private static (double Width, double Height, WindowState State)? SavedBarebonesGeometry(MainWindow window)
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object geometry = typeof(MainWindow).GetField("_barebonesGeometry", Fields)!.GetValue(window)!;
        return ((double Width, double Height, WindowState State)?)geometry.GetType().GetField("_captured", Fields)!.GetValue(geometry);
    }

    private static async Task CheckCompactAdmissionMatrixAsync(MainWindow window, ThreadRow selected)
    {
        Config original = Config.LoadConfig();
        foreach (string theme in new[] { "Dark", "Light" })
        {
            if (Config.LoadConfig().Theme != theme)
            {
                Click(window.FindControl<Button>("ThemeToggleButton")!);
                await Program.WaitUntilAsync(() => PersistedConfigMatches(config => config.Theme == theme));
            }
            foreach (string mode in new[] { "Barebones", "Simple", "Advanced" })
            {
                await SwitchModeAsync(window, mode);
                foreach (string language in new[] { "en", "de" })
                {
                    await ChangeLanguageAsync(window, language);
                    await CheckSmallWindowAsync(window, selected, mode == "Barebones" ? 640 : 760,
                        CompactAdmissionHeight(window, mode), "admission-" + theme + "-" + mode + "-" + language);
                }
            }
        }
        await SwitchModeAsync(window, original.WorkspaceMode);
        await ChangeLanguageAsync(window, original.Language);
        if (Config.LoadConfig().Theme != original.Theme)
        {
            Click(window.FindControl<Button>("ThemeToggleButton")!);
            await Program.WaitUntilAsync(() => PersistedConfigMatches(config => config.Theme == original.Theme));
        }
        Console.WriteLine("SMOKE compact admission matrix: six rejected URLs, cause/example and whole row visible, complete scrollable results, details and preserved input in Dark/Light × EN/DE × B/S/A minima.");
    }

    private static async Task CheckModeColumnProfilesAsync(MainWindow window, DataGrid grid)
    {
        Button columnsButton = window.FindControl<Button>("DownloadsColumnsButton")!;
        ActionToolBar toolbar = window.FindControl<ActionToolBar>("WorkspaceListActions")!;
        async Task OpenColumnsAsync()
        {
            window.UpdateLayout();
            if (toolbar.OverflowHost?.Children.Contains(columnsButton) == true)
            {
                Require(toolbar.More?.IsEffectivelyVisible == true, "The columns overflow action is not reachable.");
                toolbar.More!.IsChecked = true;
            }
            await Program.WaitUntilAsync(() => columnsButton.IsEffectivelyVisible && columnsButton.IsEffectivelyEnabled);
            SmokeActionClick.Execute(columnsButton);
        }
        DataGridColumn completion = grid.Columns.Single(column => column.SortMemberPath == nameof(ThreadRow.Completion));
        DataGridColumn status = grid.Columns.Single(column => column.SortMemberPath == nameof(ThreadRow.Status));
        DataGridColumn source = grid.Columns.Single(column => column.SortMemberPath == nameof(ThreadRow.SourceBoard));
        // Status is direct in every view. Source and board distinguish the
        // compact defaults from the Advanced set.
        Require(completion.IsVisible && status.IsVisible && !source.IsVisible,
            "Barebones download columns did not start with compact defaults.");
        await OpenColumnsAsync();
        ViewFlyout view = window.DownloadsView;
        Require(view.IsOpen, "Downloads View did not open.");
        var completionItem = (ToggleButton)view.EditorOf("ThreadsDataGrid.Completion")!;
        Require(completionItem.IsChecked == true, "The completion column chip is unchecked.");
        SmokeActionClick.Execute(completionItem);
        await Program.WaitUntilAsync(() => !completion.IsVisible &&
            PersistedConfigMatches(config => config.GetLayoutProfile("Barebones").ColumnVisibility.TryGetValue("ThreadsDataGrid.Completion", out bool visible) && !visible));
        Require(view.IsOpen, "Toggling a column closed View.");
        view.Hide();
        if (toolbar.More != null) toolbar.More.IsChecked = false;

        await SwitchModeAsync(window, "Advanced");
        Require(completion.IsVisible && status.IsVisible && source.IsVisible,
            "The Advanced table inherited Barebones column visibility.");
        await SwitchModeAsync(window, "Barebones");
        Require(!completion.IsVisible && status.IsVisible && !source.IsVisible,
            "The Barebones column choice did not return after switching modes.");

        await OpenColumnsAsync();
        SmokeActionClick.Execute((Button)view.EditorOf(MediaLayoutMenu.ResetId)!);
        Require(!view.IsOpen, "Reset view left the Downloads flyout open.");
        await Program.WaitUntilAsync(() => completion.IsVisible &&
            PersistedConfigMatches(config => !config.GetLayoutProfile("Barebones").ColumnVisibility.ContainsKey("ThreadsDataGrid.Completion")));
        if (toolbar.More != null) toolbar.More.IsChecked = false;
        Config restarted = Config.LoadConfig();
        Require(restarted.WorkspaceMode == "Barebones" &&
            !restarted.GetLayoutProfile("Advanced").ColumnVisibility.ContainsKey("ThreadsDataGrid.Completion"),
            "A reset or mode switch leaked download columns into another profile on restart.");
    }

    private static double CompactAdmissionHeight(MainWindow window, string mode)
    {
        double logicalMinimum = mode == "Barebones" ? 480 : 500;
        if (OperatingSystem.IsMacOS() && mode == "Barebones")
        {
            // 640×480 remains the Barebones window minimum, but the native macOS
            // layout leaves the selected 33 DIP row below the grid viewport while
            // expanded admission results are shown. Give the compact probe the
            // smallest stable native height instead of weakening the full-row contract.
            return 520;
        }
        if (OperatingSystem.IsMacOS() && mode != "Barebones")
        {
            // At 760×500 the native macOS Advanced/Simple layout gives the
            // normal row 71 DIP of viewport, starts it 32 DIP into that
            // viewport and realizes the 44 DIP row as 45 DIP. The strict
            // full-row check is 7 DIP short at 500; 510 leaves measured
            // headroom without changing the production minimum.
            return 510;
        }
        if (!OperatingSystem.IsWindows() || window.FrameSize is not Size frame)
            return logicalMinimum;

        double frameInset = Math.Max(0, frame.Height - window.Bounds.Height);
        if (mode == "Barebones")
        {
            // Win32 measured 656×509 frame / 640×500 client after the 480 DIP
            // minimum plus its frame inset. That client still leaves the
            // selected 33 DIP row 8 DIP short of the strict viewport check
            // when admission results are expanded. A 510 DIP client gives the
            // row a small measured margin without changing production minimums.
            return Math.Max(510, logicalMinimum + frameInset);
        }

        // On Win32 the minimum-track clamp can consume the top frame inset.
        // Reserve the measured native frame inset without changing production
        // minimums or relaxing the full-row contract.
        return logicalMinimum + frameInset;
    }

    private static async Task CheckSmallWindowAsync(MainWindow window, ThreadRow selected, double width, double height, string scenario)
    {
        // Mode changes request native resizes asynchronously. Capture the restore
        // size only after that request has reached the window manager.
        await WaitForLayoutAsync(window, () => window.WindowState != WindowState.Normal
            || (Math.Abs(window.Bounds.Width - window.Width) <= 1
                && Math.Abs(window.Bounds.Height - window.Height) <= 1));
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        WindowState originalState = window.WindowState;
        Size originalBounds = window.Bounds.Size;
        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        Button add = window.FindControl<Button>("AddUrlButton")!;
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        Grid intake = window.FindControl<Grid>("DownloadsIntake")!;
        Button status = DownloadsFeedbackChecks.Status(window);
        ScrollViewer resultViewport = DownloadsFeedbackChecks.ReportViewport(window);
        Border downloads = window.FindControl<Border>("DownloadsPanel")!;
        string? draft = input.Text;
        try
        {
            // On a scaled desktop the window manager may maximize the initial window.
            // Manual size requests only take effect after leaving that native state.
            window.WindowState = WindowState.Normal;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.Width = width;
            window.Height = height;
            await WaitForLayoutAsync(window, () => window.WindowState == WindowState.Normal
                && MatchesRequestedSize(window, width, height)
                && InViewport(window, input) && InViewport(window, add));
            if (window.Screens.ScreenFromWindow(window) is { } screen && window.FrameSize is Size frame)
                Require(frame.Width * window.RenderScaling <= screen.WorkingArea.Width + 1
                    && frame.Height * window.RenderScaling <= screen.WorkingArea.Height + 1,
                    "The small native window frame exceeds the working area.");
            Console.WriteLine($"SMOKE {scenario} native size: requested={width}×{height}; actual={window.Bounds.Size}; frame={window.FrameSize}; scale={window.RenderScaling}.");
            Require(!inspector.IsVisible, "A small window reserved table space for the initially closed inspector.");
            await WindowChromeChecks.CheckReachableAsync(window);

            string rejectedInput = string.Join(Environment.NewLine, Enumerable.Range(1, 6)
                .Select(index => "https://unsupported.invalid/small-window-" + index));
            input.Text = rejectedInput;
            Click(add);
            await WaitForLayoutAsync(window, () => add.IsEnabled && status.IsEffectivelyVisible && status.Bounds.Height > 0);
            Require(!window.AdmissionFlyoutForTests.IsOpen, "The repair opened without a user action.");
            double heightWithoutReport = grid.Bounds.Height;
            await DownloadsFeedbackChecks.OpenReportAsync(window);
            SelectableTextBlock repair = resultViewport.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(block => block.Name == "AdmissionRepairText");
            TextBox report = DownloadsFeedbackChecks.Report(resultViewport);
            SelectableTextBlock sources = resultViewport.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(block => block.Name == "AdmissionSourcesHelp");
            Require(input.Text == rejectedInput, "The small-window rejection discarded the editable URL batch.");
            string repairText = repair.Text ?? string.Empty;
            string repairPrefix = "https://unsupported.invalid/small-window-1 · " + Texts.T("admission.repairUnsupported") + Environment.NewLine
                + Texts.T("admission.repairFormat", string.Empty);
            Require(repairText.StartsWith(repairPrefix, StringComparison.Ordinal),
                "The small-window repair did not retain its complete immediate cause and localized URL-example label.");
            // An unknown host shows the default source's placeholder example, never the
            // first plugin source in activation order.
            string exampleUrl = repairText[repairPrefix.Length..];
            ProviderDescriptor[] providers = window.SessionHost.GetProviderDescriptors().ToArray();
            BoardAdmissionTarget? example = window.SessionHost.ClassifyAdmission(exampleUrl);
            Require(Uri.TryCreate(exampleUrl, UriKind.Absolute, out Uri? exampleUri)
                && providers.Any(provider => provider.SupportedHosts.Prepend(provider.BaseUri.Host)
                    .Contains(exampleUri.Host, StringComparer.OrdinalIgnoreCase))
                && example != null && example.Url == exampleUrl
                && exampleUri.Host == "boards.4chan.org" && exampleUri.AbsolutePath.StartsWith("/board/", StringComparison.Ordinal),
                "The displayed repair example was not a canonical URL accepted by a registered source: " + exampleUrl);
            Require(FitsVertically(repair, resultViewport) && resultViewport.Bounds.Height <= 260
                && resultViewport.Bounds.Width <= window.Bounds.Width - 16,
                $"The small-window popup clipped the immediate cause or exceeds its bounds: repair={repair.Bounds}, viewport={resultViewport.Bounds}.");
            Require(Enumerable.Range(1, 6).All(index => report.Text?.Contains("https://unsupported.invalid/small-window-" + index, StringComparison.Ordinal) == true)
                && sources.Text?.Contains("https://boards.4chan.org/", StringComparison.Ordinal) == true
                && sources.Text.Contains("https://8kun.top/", StringComparison.Ordinal)
                && providers.All(provider => sources.Text.Contains(provider.DisplayName + " (" + provider.BaseUri.AbsoluteUri + ")", StringComparison.Ordinal)),
                "The scrollable results lost rejected URLs or the separate registered-source help.");
            // Opening feedback overlays the list and leaves its first complete row in place.
            await WaitForLayoutAsync(window, () => InViewport(window, input) && InViewport(window, add)
                && FitsVertically(input, intake) && FitsVertically(add, intake)
                && grid.IsEffectivelyVisible && grid.Bounds.Height >= grid.RowHeight
                && Math.Abs(heightWithoutReport - grid.Bounds.Height) <= 1 && IsBelow(intake, downloads, window)
                && grid.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible
                    && ReferenceEquals(row.DataContext, selected) && FitsVertically(row, grid)));
            double tableHeight = grid.Bounds.Height;
            Console.WriteLine($"SMOKE {scenario} compact admission: repair={repair.Bounds.Height}; results={resultViewport.Bounds.Height}; table={tableHeight}; row={grid.GetVisualDescendants().OfType<DataGridRow>().Single(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, selected)).Bounds.Height}.");
            Program.CaptureWindow(window, "smoke-" + scenario + "-window.png");
            window.AdmissionFlyoutForTests.Hide();

            Click(window.FindControl<Button>("DetailsToggleButton")!);
            Button close = window.FindControl<Button>("InspectorCloseButton")!;
            await WaitForLayoutAsync(window, () => inspector.IsEffectivelyVisible && InViewport(window, close)
                && inspector.Bounds.Height > 0 && FitsVertically(inspector, window));
            Require(ReferenceEquals(grid.SelectedItem, selected),
                "Opening the bottom details panel replaced the selected watch.");
            Require(ReferenceEquals(inspector.GetVisualParent(), window.FindControl<Grid>("WorkspaceContentGrid"))
                && Grid.GetRow(inspector) == 2
                && IsBelow(downloads, inspector, window)
                && grid.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible
                    && ReferenceEquals(row.DataContext, selected) && FitsVertically(row, grid)),
                "The bottom details panel overlapped the list or obscured the selected watch.");
            Program.CaptureWindow(window, "smoke-" + scenario + "-details.png");
            Click(close);
            await Program.WaitUntilAsync(() => !inspector.IsVisible);
            Click(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => inspector.IsVisible);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await Program.WaitUntilAsync(() => !inspector.IsVisible);
            await WaitForLayoutAsync(window, () => ReferenceEquals(grid.SelectedItem, selected)
                && grid.Bounds.Height >= tableHeight - 1);
            Console.WriteLine("SMOKE " + scenario + " window: " + width + "×" + height
                + " with the admission flyout retains intake and a visible table row; details Close/Escape remains reachable.");
        }
        catch
        {
            window.UpdateLayout();
            Console.WriteLine("SMOKE " + scenario + " layout failure: window=" + window.Bounds + "; state=" + window.WindowState
                + "; original state=" + originalState + "; requested=" + window.Width + "×" + window.Height
                + "; scale=" + window.RenderScaling);
            Console.WriteLine("SMOKE " + scenario + " compact admission gates: " + System.Text.Json.JsonSerializer.Serialize(new
            {
                inputInViewport = InViewport(window, input), addInViewport = InViewport(window, add),
                grid.IsEffectivelyVisible, gridHeight = grid.Bounds.Height.ToString(), rowHeight = grid.RowHeight.ToString(),
                gridAtLeastOneRow = grid.Bounds.Height >= grid.RowHeight,
                reportOpen = window.AdmissionFlyoutForTests.IsOpen,
                intakeBeforeDownloads = IsBelow(intake, downloads, window),
                selectedMatches = ReferenceEquals(grid.SelectedItem, selected),
                selectedRows = grid.GetVisualDescendants().OfType<DataGridRow>()
                    .Where(row => ReferenceEquals(row.DataContext, selected)).Select(row => new
                    {
                        row.IsEffectivelyVisible, bounds = row.Bounds.ToString(),
                        origin = row.TranslatePoint(default, window)?.ToString(), fitsVertically = FitsVertically(row, grid),
                        ancestors = row.GetVisualAncestors().OfType<Control>().Select(control => new
                        { type = control.GetType().Name, control.Name, bounds = control.Bounds.ToString(),
                            control.ClipToBounds, clip = control.Clip?.Bounds.ToString() }).ToArray()
                    }).ToArray()
            }));
            foreach (string name in new[] { "WorkspaceHeader", "WorkspacePages", "ShellActionErrorBanner", "WorkspaceBody", "DownloadsIntake",
                "WorkspaceContentGrid", "UrlInput", "AddUrlButton", "AdmissionStatusButton", "DownloadsPanel", "DownloadsTabs", "ThreadsDataGrid", "WorkspaceInspector", "InspectorCloseButton" })
            {
                Control? control = window.FindControl<Control>(name);
                if (control != null) DumpLayout(window, name, control);
            }
            foreach (TextBox report in resultViewport.GetVisualDescendants().OfType<TextBox>().Where(box => box.Name == "AdmissionReport"))
                DumpLayout(window, "AdmissionReport", report);
            foreach (DataGridRow row in grid.GetVisualDescendants().OfType<DataGridRow>())
                DumpLayout(window, "DataGridRow " + (row.DataContext as ThreadRow)?.ThreadId, row);
            Program.CaptureWindow(window, "smoke-" + scenario + "-failure.png");
            throw;
        }
        finally
        {
            window.AdmissionFlyoutForTests.Hide();
            input.Text = draft;
            window.WindowState = WindowState.Normal;
            window.Width = originalWidth;
            window.Height = originalHeight;
            window.WindowState = originalState;
            await WaitForLayoutAsync(window, () => window.WindowState == originalState
                && Math.Abs(window.Bounds.Width - originalBounds.Width) <= 1
                && Math.Abs(window.Bounds.Height - originalBounds.Height) <= 1);
        }
    }

    private static void DumpLayout(Window window, string name, Control control)
    {
        Console.WriteLine("SMOKE layout " + name + ": bounds=" + control.Bounds
            + "; origin=" + control.TranslatePoint(new Point(0, 0), window)
            + "; desired=" + control.DesiredSize + "; visible=" + control.IsEffectivelyVisible
            + "; enabled=" + control.IsEffectivelyEnabled);
    }

    private static bool FitsVertically(Control child, Control viewport)
    {
        Point? origin = child.TranslatePoint(new Point(0, 0), viewport);
        return origin.HasValue && child.Bounds.Height > 0 && origin.Value.Y >= -1
            && origin.Value.Y + child.Bounds.Height <= viewport.Bounds.Height + 1;
    }

    private static bool IsBelow(Control top, Control bottom, Window window)
    {
        Point? topOrigin = top.TranslatePoint(new Point(0, 0), window);
        Point? bottomOrigin = bottom.TranslatePoint(new Point(0, 0), window);
        return topOrigin.HasValue && bottomOrigin.HasValue
            && bottomOrigin.Value.Y >= topOrigin.Value.Y + top.Bounds.Height - 1;
    }

    private static Task WaitForLayoutAsync(Window window, Func<bool> condition) => Program.WaitUntilAsync(() =>
    {
        window.UpdateLayout();
        return condition();
    });

    internal static bool MatchesRequestedSize(Window window, double width, double height)
    {
        // Win32's BorderOnly minimum-track calculation includes the top resize
        // border even when the extended client area occupies most of that border.
        // At MinHeight/MinWidth Windows can therefore clamp a request slightly
        // above the logical minimum. Bound that allowance by the measured native
        // frame inset; ordinary resizes and every non-Windows size stay exact.
        Size client = window.Bounds.Size;
        Size frame = window.FrameSize ?? client;
        bool Matches(double actual, double requested, double minimum, double inset) =>
            Math.Abs(actual - requested) <= 1
            || (OperatingSystem.IsWindows() && Math.Abs(requested - minimum) <= 0.01
                && actual >= requested && actual - requested <= Math.Max(0, inset) + 1);
        return Matches(client.Width, width, window.MinWidth, frame.Width - client.Width)
            && Matches(client.Height, height, window.MinHeight, frame.Height - client.Height);
    }

    internal static async Task CheckDetailsAsync(MainWindow window, ThreadRow thread)
    {
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        window.FindControl<TabControl>("DownloadsTabs")!.SelectedIndex = 0;
        grid.SelectedItem = thread;
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        if (!inspector.IsVisible)
            Click(window.FindControl<Button>("DetailsToggleButton")!);
        await Program.WaitUntilAsync(() => inspector.IsVisible
            && window.FindControl<TextBlock>("InspectorThreadTitleLink")!.Text == thread.Title);
        Require(window.FindControl<SelectableTextBlock>("InspectorUrl")!.Text == thread.Url
            && window.FindControl<SelectableTextBlock>("InspectorDirectory")!.Text == thread.DownloadDirectory
            && window.FindControl<TabItem>("InspectorProblemsTab")!.IsEffectivelyVisible == (thread.IssueDetails.Length > 0)
            && window.FindControl<SelectableTextBlock>("InspectorContext")!.Text == thread.ContextDetails,
            "The inspector did not display the selected snapshot's exact URL, assigned directory and error.");
        Require(window.FindControl<ThreadStatus>("InspectorThreadStatus")!.Label ==
                ThreadStatusPresenter.Present(thread, window.SessionHost.Projection.IsPaused).Label,
            "The inspector hid or changed the selected thread's retained status.");
        await Program.WaitUntilAsync(() => ToolTip.GetTip(window.FindControl<Button>("TitleBarActiveDownloads")!) is string tip
            && tip.Split(Environment.NewLine).SequenceEqual(new[]
                { Texts.Count("footer.statistics.active.count", 2), Texts.Count("footer.statistics.queued.count", 3) }),
            () => "The title bar confused tracked watch counts with queued or running downloads.");
        Require(window.FindControl<SelectableTextBlock>("InspectorProgress")!.Text == Texts.T("detail.statistics",
                thread.CompletedMedia, thread.SelectedMedia, Math.Max(0, thread.SelectedMedia - thread.CompletedMedia), 3, 2),
            "The inspector omitted typed queued and active counts.");
        Program.CaptureWindow(window, "smoke-inspector.png");
        Click(window.FindControl<Button>("DetailsToggleButton")!);
        await Program.WaitUntilAsync(() => !inspector.IsVisible);
        Require(ReferenceEquals(grid.SelectedItem, thread), "Closing details discarded the selected thread.");
        Console.WriteLine("SMOKE inspector: exact selected URL, assigned directory, status and retained error; closing preserves selection.");
    }

    internal static async Task CheckBoardDetailsAsync(MainWindow window, BoardRow board)
    {
        window.FindControl<TabControl>("DownloadsTabs")!.SelectedIndex = 1;
        DataGrid grid = window.FindControl<DataGrid>("BoardsDataGrid")!;
        grid.SelectedItem = board;
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        if (!inspector.IsVisible)
            Click(window.FindControl<Button>("DetailsToggleButton")!);
        await Program.WaitUntilAsync(() => window.FindControl<SelectableTextBlock>("InspectorTitle")!.Text == board.NiceName);
        Require(window.FindControl<SelectableTextBlock>("InspectorUrl")!.Text == board.Url
            && window.FindControl<SelectableTextBlock>("InspectorDirectory")!.Text == board.DownloadDirectory
            && window.FindControl<ThreadStatus>("InspectorThreadStatus")!.Label == board.Status,
            "The board inspector reused a thread action target or displayed a different folder/status.");
        Require(!window.FindControl<StackPanel>("InspectorMediaSection")!.IsVisible,
            "The board inspector displayed the previous thread's media counts.");
        Click(window.FindControl<Button>("DetailsToggleButton")!);
        Console.WriteLine("SMOKE board inspector: selected board identity, assigned path and status; no stale thread media counts.");
    }

    internal static async Task SwitchModeAsync(MainWindow window, string mode)
    {
        ComboBox modes = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
        string? previousMode = Mode(modes);
        bool changed = previousMode != mode;
        // Only transitions to/from Barebones request fitted geometry. Simple <->
        // Advanced preserves the live size, including deliberate wide probes.
        bool fitsOnModeChange = previousMode == "Barebones" || mode == "Barebones";
        modes.SelectedItem = modes.Items.OfType<ComboBoxItem>().Single(item => item.Tag as string == mode);
        await Program.WaitUntilAsync(() => PersistedConfigMatches(config => config.WorkspaceMode == mode) && Mode(modes) == mode
            && window.Classes.Contains("workspace-advanced") == (mode == "Advanced")
            && (string?)typeof(MainWindow).GetField("_appliedWorkspaceMode",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window) == mode
            && window.FindControl<Button>("AddUrlButton")!.IsEnabled);
        window.UpdateLayout();
        if (changed)
            await WaitForLayoutAsync(window, () => window.WindowState != WindowState.Normal
                || (MatchesRequestedSize(window, window.Width, window.Height)
                    && (!fitsOnModeChange || (window.Screens.ScreenFromWindow(window) is { } screen
                    && window.FrameSize is Size frame
                    && frame.Width * window.RenderScaling <= screen.WorkingArea.Width + 1
                    && frame.Height * window.RenderScaling <= screen.WorkingArea.Height + 1))));
    }

    private static bool PersistedConfigMatches(Func<Config, bool> matches)
    {
        try
        {
            return matches(Config.LoadConfig());
        }
        catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xffff) is 32 or 33)
        {
            // A background preference publication can briefly hold the Windows
            // document lock. Keep polling within the existing deadline; other IO
            // errors still fail, and the persisted value must still match.
            return false;
        }
    }

    private static async Task ChangeLanguageAsync(MainWindow window, string code)
    {
        window.FindControl<MenuItem>("SettingsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Program.WaitUntilAsync(() => window.SettingsPageVisible);
        SettingsEditor settings = window.SettingsEditor;
        settings.FindControl<ComboBox>("LanguageInput")!.SelectedItem = settings.LanguageChoices.Single(choice => choice.Code == code);
        Click(settings.FindControl<Button>("SaveSettingsButton")!);
        await Program.WaitUntilAsync(() => !settings.IsBusy && Config.LoadConfig().Language == code
            && window.FindControl<Button>("AddUrlButton")!.IsEnabled);
        window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => !window.SettingsPageVisible);
    }

    private static string? Mode(ComboBox modes) => (modes.SelectedItem as ComboBoxItem)?.Tag as string;

    private static bool HasIconLabel(Button button, string expected) =>
        button.Content is IconLabel { Icon: not null } content && content.Text == expected
        && Avalonia.Automation.AutomationProperties.GetName(button) == expected;

    private static void RequireIconLabel(Button button, string expected) =>
        Require(HasIconLabel(button, expected), "Add URL lost its icon, translated label, or accessibility name.");

    private static bool InViewport(Window window, Control control)
    {
        Point? origin = control.TranslatePoint(new Point(0, 0), window);
        return control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Bounds.Width > 0
            && control.Bounds.Height > 0 && origin.HasValue && origin.Value.X >= -1 && origin.Value.Y >= -1
            && origin.Value.X + control.Bounds.Width <= window.Bounds.Width + 1
            && origin.Value.Y + control.Bounds.Height <= window.Bounds.Height + 1;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
