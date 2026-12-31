using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

/// <summary>Consistent visual-review scenes using passive public snapshots, without provider watches or HTTP.</summary>
internal static class ComparisonCaptures
{
    internal static async Task RunAsync(MainWindow window, bool visualReview = false)
    {
        Config initial = Config.LoadConfig(window.SessionHost.ProfileDirectory);
        ComboBox modes = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
        if (initial.WorkspaceMode != "Barebones" || (modes.SelectedItem as ComboBoxItem)?.Tag as string != "Barebones"
            || initial.Theme != "Dark" || Application.Current?.RequestedThemeVariant != ThemeVariant.Dark)
            throw new InvalidOperationException("The comparison scene did not start in the seeded profile's Barebones/Dark view.");
        if (window.UrlList.Count != 0 || window.BoardsList.Count != 0)
            throw new InvalidOperationException("The comparison scene requires an empty isolated session.");

        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        ToggleButton toggle = window.FindControl<ToggleButton>("DetailsToggleButton")!;
        bool inspectorInitiallyVisible = toggle.IsChecked == true;
        DesktopThreadEntry[] entries = CreateEntries();
        SyntheticShellRows? synthetic = null;
        Exception? failure = null;
        try
        {
            if (visualReview) await ResizeAsync(window, 1440, 920);
            // Empty lists show the empty-state guide instead of the list tools, which populated scenes cannot review.
            await PresentationChecks.SwitchModeAsync(window, "Barebones");
            await CaptureEmptyAsync(window, "smoke-comparison-empty-dark.png");
            await SetThemeAsync(window, "Light");
            await CaptureEmptyAsync(window, "smoke-comparison-empty-light.png");
            await SetThemeAsync(window, "Dark");
            await PresentationChecks.SwitchModeAsync(window, "Simple");
            synthetic = await SyntheticShellRows.CreateAsync(window, entries);
            ThreadRow[] rows = synthetic.Threads;
            window.FindControl<TabControl>("DownloadsTabs")!.SelectedIndex = 0;
            // Downloads reconcile their filtered ItemsSource in a coalesced UI update.
            // Select only after these passive snapshots are actually present in the grid.
            await Program.WaitUntilAsync(() => window.VisibleThreads.SequenceEqual(rows)
                && grid.CollectionView.Cast<ThreadRow>().SequenceEqual(rows));
            grid.SelectedItem = rows[0];
            await Program.WaitUntilAsync(() => grid.SelectedItems.Count == 1
                && ReferenceEquals(grid.SelectedItems[0], rows[0]));

            await SetInspectorAsync(window, false);
            await CaptureAsync(window, rows, "smoke-comparison-simple-dark.png");
            await CaptureHoveredProgressAsync(window, rows, "smoke-downloads-progress-hover-dark.png");
            await CaptureStateFixtureAsync(window, "smoke-states-fixture-dark.png");
            await CheckButtonContrastAsync(window);
            if (visualReview) await CaptureKeyboardFocusAsync(window, "smoke-comparison-focus-dark.png");
            await CaptureContextMenuAsync(window, rows[0], "smoke-context-dark.png");

            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            await SetInspectorAsync(window, true);
            await CaptureAsync(window, rows, "smoke-comparison-advanced-dark.png");

            await PresentationChecks.SwitchModeAsync(window, "Barebones");
            if (visualReview) await ResizeAsync(window, 880, 680);
            await SetInspectorAsync(window, false);
            await CaptureAsync(window, rows, "smoke-comparison-barebones-dark.png");
            if (visualReview)
            {
                // GitHub social preview: retain the entire real header and footer at 2:1.
                await ResizeAsync(window, 1280, 640);
                await CaptureAsync(window, rows, "v0.9.0-social-preview.png");
                await ResizeAsync(window, 880, 680);
            }

            await PresentationChecks.SwitchModeAsync(window, "Simple");
            await SetInspectorAsync(window, false);
            if (visualReview) await CaptureSettingsAsync(window, "smoke-comparison-settings-dark.png");
            await SetThemeAsync(window, "Light");
            await CaptureAsync(window, rows, "smoke-comparison-simple-light.png");
            await CaptureHoveredProgressAsync(window, rows, "smoke-downloads-progress-hover-light.png");
            await CaptureStateFixtureAsync(window, "smoke-states-fixture-light.png");
            await CaptureContextMenuAsync(window, rows[0], "smoke-context-light.png");
            await CheckButtonContrastAsync(window);
            await CheckContextMenuSubsetAsync(window, grid, rows[0], rows[1]);
            if (visualReview)
            {
                await CaptureKeyboardFocusAsync(window, "smoke-comparison-focus-light.png");
                await CaptureSettingsAsync(window, "smoke-comparison-settings-light.png");
            }
            if (visualReview) await ThemeMigrationChecks.RunAsync(window);
            Console.WriteLine("SMOKE comparison scenes: six passive thread snapshots across Simple/Dark, Advanced/Dark, Barebones/Dark and Simple/Light; no watches admitted or network requests made.");
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            try
            {
                try
                {
                    await SetThemeAsync(window, initial.Theme);
                    await PresentationChecks.SwitchModeAsync(window, initial.WorkspaceMode);
                    await SetInspectorAsync(window, inspectorInitiallyVisible);
                }
                finally
                {
                    try { grid.SelectedItem = null; }
                    finally { if (synthetic != null) await synthetic.DisposeAsync(); }
                }
            }
            catch (Exception cleanupFailure)
            {
                SmokeCleanup.Diagnose(() => Console.Error.WriteLine("SMOKE comparison cleanup failed: " + cleanupFailure));
                if (failure == null) throw;
            }
        }
    }

    /// <summary>
    /// UX review 2026-11-13 (progress variant A): row 1 (selected, 96/148) stays selected while row 2 (72/86, partial progress) is hovered
    /// by a real pointer move. The transfer band below the count must be 3 dip high, its fill the theme's Workspace.Progress and its empty part the
    /// theme's Workspace.ProgressTrack; the fill reads on the hovered row at 4.5:1 or more and the track stays visible against it
    /// (Light 2.4:1, Dark 1.3:1, the pinned minimums of PaletteContrastTests).
    /// </summary>
    private static async Task CaptureHoveredProgressAsync(MainWindow window, ThreadRow[] rows, string fileName)
    {
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        using MouseDevice mouse = new();
        DataGridRow row = grid.GetVisualDescendants().OfType<DataGridRow>()
            .First(candidate => candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, rows[1]));
        Point center = row.TranslatePoint(new Point(row.Bounds.Width * 0.6, row.Bounds.Height / 2), window)!.Value;
        Exception? failureBeforeCleanup = null;
        try
        {
            Pointer(window, mouse, new Point(1, window.Bounds.Height - 2));
            Pointer(window, mouse, center);
            await Program.WaitUntilAsync(() => { window.UpdateLayout(); return row.IsPointerOver; });
            await Task.Delay(160);
            DownloadTransferBar bar = row.GetVisualDescendants().OfType<DownloadTransferBar>().Single();
            if (!bar.IsEffectivelyVisible || Math.Abs(bar.Bounds.Height - 3) > 0.01 || bar.Bounds.Width <= 0
                || bar.Done != rows[1].CompletedMedia || bar.Total != rows[1].SelectedMedia || bar.Done <= 0 || bar.Done >= bar.Total)
                throw new InvalidOperationException($"Expected a visible 3 DIP transfer band with the row's partial count, got {bar.Bounds} and {bar.Done}/{bar.Total}.");
            Program.CaptureWindow(window, fileName);
            using SKBitmap bitmap = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, fileName));
            double scale = window.RenderScaling;
            Point origin = bar.TranslatePoint(default, window)!.Value;
            double middle = origin.Y + bar.Bounds.Height / 2;
            Color Sample(double x, double y)
            {
                SKColor pixel = bitmap.GetPixel((int)Math.Round(x * scale), (int)Math.Round(y * scale));
                return Color.FromArgb(pixel.Alpha, pixel.Red, pixel.Green, pixel.Blue);
            }
            double completion = rows[1].Completion / 100d;
            Color fill = Sample(origin.X + bar.Bounds.Width * Math.Min(completion, 0.9) / 2, middle);
            Color track = Sample(origin.X + bar.Bounds.Width * (completion + 1) / 2, middle);
            Color hovered = Sample(origin.X + 2, origin.Y + bar.Bounds.Height + 4);
            bool dark = window.ActualThemeVariant == ThemeVariant.Dark;
            Color expectedFill = SmokeThemeResources.Color(window, "Workspace.Progress"), expectedTrack = SmokeThemeResources.Color(window, "Workspace.ProgressTrack");
            double fillOnRow = ContrastOf(fill, hovered), trackOnRow = ContrastOf(track, hovered), fillOnTrack = ContrastOf(fill, track);
            Console.WriteLine("SMOKE downloads progress hover: " + JsonSerializer.Serialize(new
            {
                theme = window.ActualThemeVariant.ToString(), image = fileName, barDip = bar.Bounds.Height, completion = rows[1].Completion,
                fill = fill.ToString(), track = track.ToString(), hoveredRow = hovered.ToString(), fillOnRow, trackOnRow, fillOnTrack, row.IsPointerOver
            }));
            // MEOWCHAN_SMOKE_BEFORE_BASELINE=1 only records the numbers (before/after evidence runs against the previous palette).
            bool baseline = Environment.GetEnvironmentVariable("MEOWCHAN_SMOKE_BEFORE_BASELINE") == "1";
            if (fill != expectedFill || track != expectedTrack)
                throw new InvalidOperationException($"The hovered row's bar was drawn with fill {fill} and track {track}, expected {expectedFill} and {expectedTrack}.");
            if (!baseline && (fillOnRow < 4.5 || fillOnTrack < (dark ? 3.5 : 3.4) || trackOnRow < (dark ? 1.3 : 2.4)))
                throw new InvalidOperationException($"The hovered row's progress bar is not readable: fill on row {fillOnRow:0.00}, fill on track {fillOnTrack:0.00}, track on row {trackOnRow:0.00}.");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                Pointer(window, mouse, new Point(1, window.Bounds.Height - 2));
                await Program.WaitUntilAsync(() => { window.UpdateLayout(); return !row.IsPointerOver; });
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ComparisonCaptures: " + exception));
        }
    }

    /// <summary>
    /// Evidence fixture for the Light-mode review: the status chips, disabled controls (button, field, check box, radio button, chip,
    /// field label), radio buttons, an expander, a slider and a progress bar on one Panel, rendered under the real Semi templates.
    /// A capture only; the colour values themselves are pinned by PaletteContrastTests.
    /// </summary>
    private static async Task CaptureStateFixtureAsync(MainWindow window, string fileName)
    {
        static Border Chip(string text, string state)
        {
            Border chip = new() { Child = new TextBlock { Text = text } };
            chip.Classes.Add("workspace-status");
            if (state.Length > 0) chip.Classes.Add("workspace-status-" + state);
            return chip;
        }
        static T Disabled<T>(T control) where T : Control { control.IsEnabled = false; return control; }
        TextBlock label = new() { Text = "Disabled field label", Classes = { "workspace-field-label" }, IsEnabled = false };
        Button chipEnabled = new() { Content = "Chip enabled", Classes = { "chip" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        Button chipDisabled = Disabled(new Button { Content = "Chip disabled", Classes = { "chip" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left });
        StackPanel contents = new()
        {
            Spacing = 10, Margin = new Thickness(16),
            Children =
            {
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children =
                    { Chip("Downloading", "active"), Chip("Cooldown", "warning"), Chip("Error", "error"), Chip("Saved", "success"), Chip("Plain", "") } },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children =
                    { new Button { Content = "Enabled" }, Disabled(new Button { Content = "Disabled" }), Disabled(new Button { Content = "Primary", Classes = { "primary" } }), chipEnabled, chipDisabled } },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 16, Children =
                    { new CheckBox { Content = "Checked", IsChecked = true }, Disabled(new CheckBox { Content = "Disabled check", IsChecked = true }),
                      new RadioButton { Content = "Radio checked", GroupName = "fixtureA", IsChecked = true }, new RadioButton { Content = "Radio unchecked", GroupName = "fixtureA" },
                      Disabled(new RadioButton { Content = "Radio disabled", GroupName = "fixtureB" }) } },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children =
                    { new TextBox { Text = "Enabled field", Width = 200 }, Disabled(new TextBox { Text = "Disabled field", Width = 200 }), label } },
                new Expander { Header = "Expander header", Content = new TextBlock { Text = "Expander content" }, IsExpanded = true },
                new Slider { Minimum = 0, Maximum = 100, Value = 40, Width = 280, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left },
                new ProgressBar { Minimum = 0, Maximum = 100, Value = 60, Height = 4, MinHeight = 0, MaxHeight = 4, Width = 280, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }
            }
        };
        Border fixture = new() { Child = contents, BorderThickness = new Thickness(1), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, ZIndex = 1000 };
        fixture.Bind(Border.BackgroundProperty, fixture.GetResourceObservable("Workspace.Panel"));
        fixture.Bind(Border.BorderBrushProperty, fixture.GetResourceObservable("Workspace.Border"));
        Grid root = window.FindControl<Grid>("WorkspaceRoot")!;
        Grid.SetRow(fixture, 1);
        root.Children.Add(fixture);
        try
        {
            await Program.WaitUntilAsync(() => fixture.IsEffectivelyVisible && fixture.Bounds.Width > 0);
            await Task.Delay(220);
            Program.CaptureWindow(window, fileName);
        }
        finally { root.Children.Remove(fixture); }
    }

    private static double ContrastOf(Color first, Color second)
    {
        static double Linear(byte channel) { double value = channel / 255d; return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4); }
        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static void Pointer(Window window, MouseDevice mouse, Point point)
        => AvaloniaLocator.Current.GetRequiredService<IInputManager>().ProcessInput(
            new RawPointerEventArgs(mouse, (ulong)Environment.TickCount64,
                typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) as IInputRoot
                    ?? throw new InvalidOperationException("No input root for the rendered window."),
                RawPointerEventType.Move, point, RawInputModifiers.None));

    private static async Task CaptureEmptyAsync(MainWindow window, string fileName)
    {
        Button copy = window.FindControl<Button>("CopyListUrlsButton")!;
        WriteEmptyDiagnostics(window, fileName, "before-wait");
        try
        {
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                Control action = EmptyAction(window);
                Point? origin = action.TranslatePoint(new Point(0, 0), window);
                return !copy.IsEnabled && ListToolsHidden(window) && action.IsEffectivelyVisible && action.Bounds.Width > 0
                    && Math.Abs(window.Bounds.Width - window.Width) <= 1 && Math.Abs(window.Bounds.Height - window.Height) <= 1
                    && origin.HasValue && origin.Value.X >= 0 && origin.Value.Y >= 0
                    && origin.Value.X + action.Bounds.Width <= window.Bounds.Width + 1
                    && window.FindControl<TextBlock>("ThreadsEmptyState")!.IsEffectivelyVisible;
            });
        }
        catch (TimeoutException)
        {
            // Record before RunAsync's finally restores mode/theme or removes fixtures.
            WriteEmptyDiagnostics(window, fileName, "timeout");
            try { Program.CaptureWindow(window, Path.GetFileNameWithoutExtension(fileName) + "-timeout.png"); }
            catch (Exception captureError) { Console.WriteLine("SMOKE comparison-empty diagnostic capture failed: " + captureError); }
            throw;
        }
        WriteEmptyDiagnostics(window, fileName, "ready");
        Program.CaptureWindow(window, fileName);
    }

    private static Control EmptyAction(MainWindow window) => window.FindControl<Button>("ThreadsEmptyImportButton")!;

    // View remains available for column and dock preferences on the empty table.
    private static bool ListToolsHidden(MainWindow window) =>
        !window.FindControl<Button>("DownloadSearchButton")!.IsVisible &&
        !window.FindControl<Button>("CopyListUrlsButton")!.IsVisible &&
        window.FindControl<Button>("DownloadsColumnsButton")!.IsVisible;

    // Passive diagnostics only: do not focus, navigate, open popups or alter the scene.
    private static void WriteEmptyDiagnostics(MainWindow window, string fileName, string stage)
    {
        try
        {
            Button copy = window.FindControl<Button>("CopyListUrlsButton")!;
            ActionToolBar toolbar = window.FindControl<ActionToolBar>("WorkspaceListActions")!;
            TextBlock empty = window.FindControl<TextBlock>("ThreadsEmptyState")!;
            Control? action = EmptyAction(window);
            Point? origin = action?.TranslatePoint(default, window);
            Control[] named = window.GetVisualDescendants().OfType<Control>().Where(control => control.Name != null).ToArray();
            var state = new {
                stage, fileName, utc = DateTimeOffset.UtcNow,
                source_digest = Environment.GetEnvironmentVariable("MEOWCHAN_SMOKE_SOURCE_DIGEST"),
                window = new { requested_width = window.Width, requested_height = window.Height,
                    bounds = window.Bounds.ToString(), client = window.ClientSize.ToString(),
                    minimum = new { window.MinWidth, window.MinHeight }, frame = window.FrameSize?.ToString(),
                    work_area = window.Screens.ScreenFromWindow(window)?.WorkingArea.ToString(),
                    state = window.WindowState.ToString(), window.IsVisible, window.IsActive, window.IsEnabled,
                    scale = window.RenderScaling, theme = window.ActualThemeVariant.ToString() },
                mode = window.SessionHost.Config.WorkspaceMode, language = Texts.Language,
                tabs_selected_index = window.FindControl<TabControl>("DownloadsTabs")!.SelectedIndex,
                settings_page_visible = window.SettingsPageVisible,
                session = new { threads = window.UrlList.Count, boards = window.BoardsList.Count,
                    visible_threads = window.VisibleThreads.Count, visible_boards = window.VisibleBoards.Count },
                focus = Describe(window.FocusManager?.GetFocusedElement() as Control),
                predicate = new {
                    copy_disabled = !copy.IsEnabled, list_tools_hidden = ListToolsHidden(window), chosen_action = action?.Name,
                    action_effectively_visible = action?.IsEffectivelyVisible == true,
                    action_positive_width = action?.Bounds.Width > 0,
                    width_matches = Math.Abs(window.Bounds.Width - window.Width) <= 1,
                    height_matches = Math.Abs(window.Bounds.Height - window.Height) <= 1,
                    origin_exists = origin.HasValue, origin = origin?.ToString(),
                    origin_x_nonnegative = origin.HasValue && origin.Value.X >= 0,
                    origin_y_nonnegative = origin.HasValue && origin.Value.Y >= 0,
                    action_right_within_window = action != null && origin.HasValue
                        && origin.Value.X + action.Bounds.Width <= window.Bounds.Width + 1,
                    threads_empty_effectively_visible = empty.IsEffectivelyVisible },
                copy = Describe(copy), empty = Describe(empty), toolbar = Describe(toolbar), more = Describe(toolbar.More),
                more_checked = toolbar.More?.IsChecked,
                overflow_root = toolbar.OverflowHost == null ? null : Describe(TopLevel.GetTopLevel(toolbar.OverflowHost) as Control),
                toolbar_items = toolbar.Items.OfType<Control>().Select(control => new {
                    control = Describe(control), overflow_mode = Ursa.Controls.ToolBar.GetOverflowMode(control).ToString(),
                    in_overflow = toolbar.OverflowHost?.Children.Contains(control) == true,
                    direct_ancestor = control.GetVisualAncestors().Contains(toolbar) }).ToArray(),
                overflow_children = toolbar.OverflowHost?.Children.Select(Describe).ToArray(),
                // Named controls include inactive page hosts and their actual visual ancestry.
                page_tree = named.Select(Describe).ToArray()
            };
            string json = JsonSerializer.Serialize(state, new JsonSerializerOptions {
                WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals });
            string path = Path.Combine(AppContext.BaseDirectory,
                Path.GetFileNameWithoutExtension(fileName) + "-" + stage + "-state.json");
            File.WriteAllText(path, json);
            Console.WriteLine("SMOKE comparison-empty state file: " + path);

            object? Describe(Control? control) => control == null ? null : new {
                type = control.GetType().FullName, control.Name, control.IsVisible, control.IsEffectivelyVisible,
                control.IsEnabled, control.IsEffectivelyEnabled, control.IsFocused, control.IsKeyboardFocusWithin,
                bounds = control.Bounds.ToString(), desired = control.DesiredSize.ToString(),
                origin_in_window = control.TranslatePoint(default, window)?.ToString(),
                root = TopLevel.GetTopLevel(control)?.GetType().FullName,
                ancestors = control.GetVisualAncestors().OfType<Control>().Select(parent => new {
                    type = parent.GetType().Name, parent.Name, parent.IsVisible, parent.IsEffectivelyVisible,
                    bounds = parent.Bounds.ToString() }).ToArray() };
        }
        catch (Exception diagnosticError)
        {
            // Diagnostic/render errors must not hide the original readiness timeout.
            Console.WriteLine("SMOKE comparison-empty diagnostic state failed: " + diagnosticError);
        }
    }

    private static async Task ResizeAsync(MainWindow window, double width, double height)
    {
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
    }

    private static async Task CaptureSettingsAsync(MainWindow window, string fileName)
    {
        window.FindControl<Button>("SettingsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => window.SettingsPageVisible && window.SettingsEditor.Bounds.Height > 0);
        window.SettingsEditor.FindControl<ScrollViewer>("SettingsScrollViewer")!.Offset = default;
        Program.CaptureWindow(window, fileName);
        string original = window.SettingsEditor.DownloadPath;
        window.SettingsEditor.DownloadPath = Path.Combine(original, "pending-edit");
        window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.FindControl<Button>("SettingsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (window.SettingsEditor.DownloadPath != Path.Combine(original, "pending-edit"))
            throw new InvalidOperationException("Visual page navigation lost the pending settings edit.");
        window.SettingsEditor.DownloadPath = original;
        window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => !window.SettingsPageVisible);
    }

    private static async Task CaptureKeyboardFocusAsync(MainWindow window, string fileName)
    {
        Button add = window.FindControl<Button>("AddUrlButton")!;
        add.Focus(NavigationMethod.Tab);
        await Program.WaitUntilAsync(() => add.IsFocused);
        // The adorner is added on focus and arranged on the next layout pass; a capture taken before that drew the ring
        // at its unarranged size (shifted up-left, right and bottom missing). Wait for the arranged ring, then check it.
        Avalonia.Controls.Primitives.AdornerLayer layer = Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(add)
            ?? throw new InvalidOperationException("No adorner layer for the Add button.");
        await Program.WaitUntilAsync(() => layer.Children.OfType<Control>().Any(item => ReferenceEquals(Avalonia.Controls.Primitives.AdornerLayer.GetAdornedElement(item), add)));
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), Avalonia.Threading.DispatcherPriority.Render);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Render);
        Control ring = layer.Children.OfType<Control>().First(item => ReferenceEquals(Avalonia.Controls.Primitives.AdornerLayer.GetAdornedElement(item), add));
        Point? ringOrigin = ring.TranslatePoint(new Point(0, 0), window), addOrigin = add.TranslatePoint(new Point(0, 0), window);
        if (ring is not MeowChan.Desktop.Controls.WorkspaceFocusRing { BorderThickness: var stroke, BorderBrush: ISolidColorBrush ink }
            || stroke != new Thickness(1) || ink.Color != SmokeThemeResources.Color(window, "Workspace.Accent")
            || ring.Clip != null || ringOrigin is not { } ro || addOrigin is not { } ao
            || Math.Abs(ro.X - (ao.X - 1)) > 0.6 || Math.Abs(ro.Y - (ao.Y - 1)) > 0.6
            || Math.Abs(ring.Bounds.Width - (add.Bounds.Width + 2)) > 0.6 || Math.Abs(ring.Bounds.Height - (add.Bounds.Height + 2)) > 0.6)
            throw new InvalidOperationException($"The Add button must have an unclipped 1 dip accent focus ring: ring {ringOrigin} {ring.Bounds}, button {addOrigin} {add.Bounds}.");
        Program.CaptureWindow(window, fileName);
        window.FindControl<TextBox>("UrlInput")!.Focus();
    }

    private static async Task CheckButtonContrastAsync(MainWindow window)
    {
        Button add = window.FindControl<Button>("AddUrlButton")!;
        TextBlock? label = null;
        await Program.WaitUntilAsync(() =>
        {
            label = add.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
                text.Text == Avalonia.Automation.AutomationProperties.GetName(add));
            return label?.IsEffectivelyVisible == true;
        });
        // Check the rendered label: a global TextBlock style can override Button.Foreground.
        if (label!.Foreground is not ISolidColorBrush text || add.Background is not ISolidColorBrush fill)
            throw new InvalidOperationException("The primary action did not resolve solid foreground/background brushes.");
        double first = Luminance(text.Color);
        double second = Luminance(fill.Color);
        double contrast = (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        if (contrast < 4.5)
            throw new InvalidOperationException("Primary action text contrast is below 4.5:1: " + contrast);
        Console.WriteLine("SMOKE primary action rendered text contrast: " + contrast.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value)
        {
            double component = value / 255d;
            return component <= 0.04045 ? component / 12.92 : Math.Pow((component + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static async Task CaptureContextMenuAsync(MainWindow window, ThreadRow row, string fileName)
    {
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        ContextMenu menu = grid.ContextMenu!;
        try
        {
            await GridChecks.OpenContextForAsync(window, grid, row);
            if (grid.SelectedItems.Count != 1)
                throw new InvalidOperationException("The comparison context menu must start with exactly one selected watch.");
            string[] requiredActions = { "thread.read", "gallery.open", "thread.details", "export.open-html-dialog",
                "selection.copy-links", "location.open-folder", "location.open-source", "watch.check",
                "watch.retry-media", "rules.edit-scope", "watch.remove" };
            MenuItem[] items = menu.Items.OfType<MenuItem>().ToArray();
            foreach (string action in requiredActions)
                CheckContextAction(items, action, selectionCount: 1);
            MenuItem[] iconItems = items.Where(item => item.ToggleType == MenuItemToggleType.None).ToArray();
            if (iconItems.Any(item => item.Icon is not Border))
                throw new InvalidOperationException("A context action or availability explanation is missing its shared icon.");
            Border[] icons = iconItems.Select(item => (Border)item.Icon!).ToArray();
            MenuItem details = items.Single(item => AutomationProperties.GetAutomationId(item) == "thread.details");
            if (details.ToggleType != MenuItemToggleType.CheckBox || details.IsChecked)
                throw new InvalidOperationException("Show details must show an unchecked menu state while the inspector is closed.");
            // The popup can have a nonzero one-row bounds during its first layout.
            // Wait for every item to fit before recording a full menu as evidence.
            string menuGeometry = "";
            try
            {
            await Program.WaitUntilAsync(() =>
            {
                menu.UpdateLayout();
                menuGeometry = $"menu={menu.Bounds}; " + string.Join("; ", items.Select(item => $"{item.Header}: bounds={item.Bounds}, point={item.TranslatePoint(default, menu)}, visible={item.IsEffectivelyVisible}"));
                return menu.IsEffectivelyVisible && menu.Bounds.Width > 0 && menu.Bounds.Height > 0
                    && icons.All(icon => icon.IsEffectivelyVisible && icon.Bounds.Width > 0)
                    && items.All(item =>
                    {
                        Point? origin = item.TranslatePoint(default, menu);
                        return item.Bounds.Height > 0 && origin.HasValue && origin.Value.Y >= 0
                            && origin.Value.Y + item.Bounds.Height <= menu.Bounds.Height + 1;
                    });
            });
            }
            catch (TimeoutException exception)
            {
                throw new InvalidOperationException("Full context menu was not laid out: " + menuGeometry, exception);
            }
            foreach (MenuItem item in items.Where(item => item.ToggleType != MenuItemToggleType.None))
            {
                var state = item.GetVisualDescendants().OfType<MeowChan.Desktop.Controls.MenuStateChip>()
                    .Single(chip => ReferenceEquals(chip.TemplatedParent, item));
                bool expectIcon = ReferenceEquals(item, details) && !item.IsChecked;
                bool iconVisible = state.GetVisualDescendants().OfType<Viewbox>()
                    .Single(part => part.Name == "PART_ChoiceIcon").IsEffectivelyVisible;
                bool checkVisible = state.GetVisualDescendants().OfType<Border>()
                    .Single(part => part.Name == "PART_CheckBar").IsEffectivelyVisible;
                if (!state.IsEffectivelyVisible || state.Bounds.Width <= 0 || state.ShowIcon != expectIcon
                    || iconVisible != expectIcon || state.ShowCheck != item.IsChecked || checkVisible != item.IsChecked)
                    throw new InvalidOperationException($"Context action '{item.Header}' did not render its check state in the leading cell.");
            }
            bool dark = window.ActualThemeVariant == ThemeVariant.Dark;
            if (menu.Background is not ISolidColorBrush surface)
                throw new InvalidOperationException("The downloads menu needs an opaque surface for icon contrast.");
            foreach (MenuItem item in iconItems)
            {
                bool dangerous = Equals(item.Tag, "watch.remove");
                if (item.Classes.Contains("danger") != dangerous)
                    throw new InvalidOperationException("Unexpected destructive action styling: " + item.Header);
                string token = !item.IsEffectivelyEnabled ? "Workspace.Muted" : dangerous ? "Workspace.Error" : "Workspace.Text";
                Color expected = SmokeThemeResources.Color(window, token);
                IBrush? background = ((Border)item.Icon!).Background;
                if (background is not ISolidColorBrush ink || ink.Color != expected)
                    throw new InvalidOperationException($"Context icon for '{item.Header}' in {window.ActualThemeVariant}: expected {token} ({expected}), got {background}.");
                if (item.IsEffectivelyEnabled && (ContrastOf(ink.Color, surface.Color) < 4.5
                    || !dangerous && (dark ? Luminance(ink.Color) < 0.5 : Luminance(ink.Color) > 0.2)))
                    throw new InvalidOperationException("Enabled context icon did not resolve readable ink for the active theme: " + item.Header);
            }
            string colors = string.Join(",", icons.Select(icon => ((ISolidColorBrush)icon.Background!).Color).Distinct());
            double scale = TopLevel.GetTopLevel(menu)?.RenderScaling ?? window.RenderScaling;
            using RenderTargetBitmap screenshot = new RenderTargetBitmap(
                new PixelSize((int)Math.Ceiling(menu.Bounds.Width * scale), (int)Math.Ceiling(menu.Bounds.Height * scale)),
                new Vector(96 * scale, 96 * scale));
            screenshot.Render(menu);
            screenshot.Save(Path.Combine(AppContext.BaseDirectory, fileName), PngBitmapEncoderOptions.Default);
            Console.WriteLine("SMOKE context menu render: " + fileName + "; icons=" + icons.Length + "; icon inks=" + colors + "; scale=" + scale);
        }
        finally
        {
            menu.Close();
        }
    }

    private static async Task CheckContextMenuSubsetAsync(MainWindow window, DataGrid grid, ThreadRow first, ThreadRow second)
    {
        ContextMenu menu = grid.ContextMenu!;
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage("de");
            grid.SelectedItem = first;
            grid.SelectedItems.Add(second);
            await GridChecks.OpenContextForAsync(window, grid, first);
            if (grid.SelectedItems.Count != 2 || !grid.SelectedItems.Contains(second))
                throw new InvalidOperationException("The comparison context menu did not retain both selected watches.");

            MenuItem[] items = menu.Items.OfType<MenuItem>().ToArray();
            CheckContextAction(items, "watch.check", selectionCount: 2);
            CheckContextAction(items, "watch.retry-media", selectionCount: 2);
            Console.WriteLine("SMOKE Downloads context menu: single-watch labels and reasons, and German subset labels for two selected passive watches.");
        }
        finally
        {
            menu.Close();
            grid.SelectedItems.Remove(second);
            grid.SelectedItem = first;
            Texts.SetLanguage(language);
        }
    }

    private static void CheckContextAction(MenuItem[] items, string action, int selectionCount)
    {
        MenuItem[] matches = items.Where(item => AutomationProperties.GetAutomationId(item) == action).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException("Context menu did not expose exactly one required action: " + action);
        string? reasonKey = action switch
        {
            "watch.check" => "menu.unavailable.nothingToCheck",
            "watch.retry-media" => "menu.unavailable.nothingToRetry",
            _ => null
        };
        // Passive rows have zero targets, but aa06f87be shows the subset only for multiple selected watches.
        string label = CommandCatalog.Label(action);
        if (reasonKey != null && selectionCount > 1)
            label = Texts.T("selection.actionSubset", label, 0, selectionCount);
        MenuItem item = matches[0];
        if (item.Header as string != label || AutomationProperties.GetName(item) != label)
            throw new InvalidOperationException($"Context action {action} for {selectionCount} selected watches: expected '{label}', got '{item.Header}'.");
        if (reasonKey == null) return;

        string reason = Texts.T(reasonKey);
        if (item.IsEnabled || item.Command?.CanExecute(item.CommandParameter) == true)
            throw new InvalidOperationException("Context action without fixture targets was enabled: " + action);
        if (!ToolTip.GetShowOnDisabled(item) || ToolTip.GetTip(item) is not string tip || !tip.Contains(reason, StringComparison.Ordinal)
            || AutomationProperties.GetHelpText(item)?.Contains(reason, StringComparison.Ordinal) != true)
            throw new InvalidOperationException($"Disabled context action {action} did not expose its reason '{reason}'.");
    }

    private static async Task CaptureAsync(MainWindow window, ThreadRow[] rows, string fileName)
    {
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        grid.ScrollIntoView(rows[0], null);
        await Program.WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            if (window.WindowState == WindowState.Normal && double.IsFinite(window.Width)
                && Math.Abs(window.Bounds.Width - window.Width) > 1)
                return false;
            DataGridRow? first = grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, rows[0]));
            Point? position = first?.TranslatePoint(new Point(20, first.Bounds.Height / 2), window);
            Visual? hit = position.HasValue ? window.InputHitTest(position.Value) as Visual : null;
            DataGridRow? hitRow = hit as DataGridRow ?? hit?.FindAncestorOfType<DataGridRow>();
            long active = rows.Sum(row => (long)row.Active), queued = rows.Sum(row => (long)row.Queued);
            return first?.Bounds.Height > 0 && ReferenceEquals(hitRow?.DataContext, rows[0])
                && ToolTip.GetTip(window.FindControl<Button>("TitleBarActiveDownloads")!) is string tip
                && tip.Split(Environment.NewLine).Contains(Texts.Count("footer.statistics.active.count", active))
                && (queued == 0 || tip.Split(Environment.NewLine).Contains(Texts.Count("footer.statistics.queued.count", queued)));
        });
        if (!window.UrlList.SequenceEqual(rows) || !ReferenceEquals(grid.SelectedItem, rows[0]))
            throw new InvalidOperationException("Changing the comparison view replaced its passive rows or selection.");
        DataGridRow selected = grid.GetVisualDescendants().OfType<DataGridRow>().First(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, rows[0]));
        if (!selected.IsSelected || grid.SelectedItems.Count != 1 || !ReferenceEquals(grid.SelectedItems[0], rows[0]))
            throw new InvalidOperationException($"The comparison row is not selected: rowSelected={selected.IsSelected}; selectedItems={grid.SelectedItems.Count}; selectedIndex={grid.SelectedIndex}.");
        Border background = selected.GetVisualDescendants().OfType<Border>()
            .First(border => border.Name == "BackgroundBorder" && ReferenceEquals(border.TemplatedParent, selected));
        Color expectedSelection = SmokeThemeResources.Color(window, "Workspace.AccentSurface");
        if (background.Background is not ISolidColorBrush selection || selection.Color != expectedSelection)
            throw new InvalidOperationException($"The row template overrode the workspace's selection color: expected={expectedSelection}; actual={background.Background}; theme={selected.ActualThemeVariant}.");
        Console.WriteLine("SMOKE comparison capture: " + fileName + "; bounds=" + window.Bounds
            + "; rows=" + rows.Length + "; scale=" + window.RenderScaling + "; rowSelected=" + selected.IsSelected
            + "; selectionColor=" + selection.Color + ";");
        Program.CaptureWindow(window, fileName);
    }

    private static async Task SetInspectorAsync(MainWindow window, bool visible)
    {
        ToggleButton toggle = window.FindControl<ToggleButton>("DetailsToggleButton")!;
        Control details = window.FindControl<Control>("InspectorLayout")!;
        if ((toggle.IsChecked == true) != visible)
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            return (toggle.IsChecked == true) == visible && details.IsEffectivelyVisible == visible
                && (!visible || details.Bounds.Width > 0 && details.Bounds.Height > 0);
        }, state: () => $"details={details.IsEffectivelyVisible}, checked={toggle.IsChecked}, size={details.Bounds}");
    }

    private static async Task SetThemeAsync(MainWindow window, string theme)
    {
        Button toggle = window.FindControl<Button>("ThemeToggleButton")!;
        Button add = window.FindControl<Button>("AddUrlButton")!;
        DesktopSessionHost host = window.SessionHost;
        Config ReadPersisted() => Config.LoadConfig(host.ProfileDirectory);
        string Describe() => $"target={theme}, persisted={ReadPersisted().Theme}, live={host.Config.Theme}, "
            + $"requested={Application.Current?.RequestedThemeVariant}, actual={window.ActualThemeVariant}, "
            + $"toggleEnabled={toggle.IsEffectivelyEnabled}, addEnabled={add.IsEnabled}";
        ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        if (host.Config.Theme != theme)
        {
            // The click inverts the window's effective theme and the handler can refuse
            // input while a workspace command is active. Wait for a usable transition.
            ThemeVariant previous = variant == ThemeVariant.Light ? ThemeVariant.Dark : ThemeVariant.Light;
            await Program.WaitUntilAsync(() => toggle.IsEffectivelyEnabled && window.ActualThemeVariant == previous,
                state: Describe);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        await Program.WaitUntilAsync(() => host.Config.Theme == theme
            && Application.Current?.RequestedThemeVariant == variant
            && window.ActualThemeVariant == variant && add.IsEnabled,
            state: Describe);
        await Program.WaitUntilAsync(() => ReadPersisted().Theme == theme, state: Describe);
    }

    private static DesktopThreadEntry[] CreateEntries()
    {
        DesktopThreadEntry downloading = Entry(700001, "wg", "Desktop setups & workspaces", 96, 148,
            ThreadActivity.Downloading, queued: 49, active: 3);
        DesktopThreadEntry cooldown = Entry(700002, "g", "Linux desktops and window managers", 72, 86,
            ThreadActivity.Downloading, queued: 14);
        cooldown = cooldown with
        {
            Snapshot = cooldown.Snapshot with
            {
                RequestProgress = new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(30), 1)
            }
        };
        DesktopThreadEntry archived = Entry(700003, "po", "Papercraft collection", 32, 32, ThreadActivity.Finished);
        archived = archived with { Snapshot = archived.Snapshot with { SourceState = ThreadSourceState.Archived } };
        DesktopThreadEntry failed = Entry(700004, "g", "Self-hosted services", 42, 55, ThreadActivity.Error);
        failed = failed with
        {
            Snapshot = failed.Snapshot with
            {
                LastCheckFailure = new FailureInfo(FailureKind.Timeout, "The latest thread check timed out."),
                MediaFailures = new Dictionary<string, FailureInfo>
                {
                    ["fixture-image.jpg"] = new FailureInfo(FailureKind.Network, "The media connection was interrupted.")
                }
            }
        };
        DesktopThreadEntry saved = Entry(700005, "wg", "Landscape photography", 64, 64, ThreadActivity.Finished);
        DesktopThreadEntry pending = Entry(700006, "ck", "Weekend recipes", 0, 0, ThreadActivity.Pending);
        return new[] { downloading, cooldown, archived, failed, saved, pending };
    }

    private static DesktopThreadEntry Entry(long watchId, string board, string title, int completed, int known,
        ThreadActivity activity, int queued = 0, int active = 0)
    {
        string id = watchId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string directory = Path.Combine(Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE")!, "Downloads", "4chan", board, id);
        ThreadSnapshot snapshot = new ThreadSnapshot(new ResourceId("4chan", board, id),
            "https://boards.4chan.org/" + board + "/thread/" + id, title, directory,
            activity, ThreadSourceState.Active, null, known, completed,
            new Dictionary<string, FailureInfo>(), null, new DownloadCounts(queued, active));
        return new DesktopThreadEntry(watchId, snapshot, "4chan", "/" + board + "/");
    }
}
