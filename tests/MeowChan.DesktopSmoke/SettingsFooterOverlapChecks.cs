using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

internal static class SettingsFooterOverlapChecks
{
    // Called at the existing field-error capture boundary, before CaptureWindow's
    // UpdateLayout. This observer never measures, arranges, focuses or navigates.
    internal static void AssertCurrentScene(MainWindow window, string stage = "before-layout",
        string expectedLanguage = "de", double expectedWidth = 640, double expectedHeight = 480,
        bool requireFullLabels = false, bool requireDownloadsLabel = false)
    {
        double expectedScale = double.TryParse(Environment.GetEnvironmentVariable("AVALONIA_GLOBAL_SCALE_FACTOR"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double requestedScale)
            ? requestedScale : 1;
        Border footer = window.FindControl<Border>("WorkspaceNavigation")!;
        StackPanel panel = window.FindControl<StackPanel>("WorkspaceNavigationButtons")!;
        ComboBox mode = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
        Grid layout = (Grid)panel.Parent!;
        SettingsEditor settingsEditor = window.SettingsEditor;
        Grid settingsFooter = settingsEditor.FindControl<Grid>("SettingsFooter")!;
        Button settingsCancel = settingsEditor.FindControl<Button>("CancelSettingsButton")!;
        Button settingsSave = settingsEditor.FindControl<Button>("SaveSettingsButton")!;
        Button settingsGoToField = settingsEditor.GetLogicalDescendants().OfType<Button>()
            .Single(button => button.Name == "SettingsGoToFieldButton");
        TextBlock settingsError = settingsEditor.FindControl<TextBlock>("SettingsError")!;
        Button downloadsSectionMenu = settingsEditor.GetLogicalDescendants().OfType<Button>()
            .Single(button => button.Name == "DownloadsSectionMenuButton");
        Control[] controls = panel.Children.Where(control => control.IsVisible).Append(mode).ToArray();
        var overlaps = (from first in controls.Select((control, index) => (control, index))
                        from second in controls.Skip(first.index + 1)
                        let a = Box(first.control)
                        let b = Box(second)
                        let intersection = a.HasValue && b.HasValue ? a.Value.Intersect(b.Value) : (Rect?)null
                        select new { first = first.control.Name, second = second.Name,
                            first_box = a?.ToString(), second_box = b?.ToString(),
                            intersection = intersection?.ToString(), width = intersection?.Width,
                            height = intersection?.Height,
                            disjoint = intersection.HasValue && (intersection.Value.Width <= 1 || intersection.Value.Height <= 1) }).ToArray();
        var state = new {
            diagnostic = "settings-footer-before-diagnostic-layout", stage, explicit_diagnostic_layout_calls = 0,
            expected_language = expectedLanguage, expected_width = expectedWidth, expected_height = expectedHeight,
            expected_scale = expectedScale, require_full_labels = requireFullLabels,
            language = Texts.Language, mode = window.SessionHost.Config.WorkspaceMode,
            settings_visible = window.SettingsPageVisible, field_error = window.SettingsEditor.HasError,
            window = new { window.Width, window.Height, bounds = window.Bounds.ToString(),
                client = window.ClientSize.ToString(), window.MinWidth, window.MinHeight,
                scale = window.RenderScaling, state = window.WindowState.ToString(),
                theme = window.ActualThemeVariant.ToString() },
            focus = Describe(window.FocusManager?.GetFocusedElement() as Control),
            banner = Describe(window.FindControl<Control>("ShellActionErrorBanner")),
            footer = Describe(footer), footer_padding = footer.Padding.ToString(),
            panel = Describe(panel), panel.Spacing, grid = Describe(layout), layout.ColumnSpacing,
            columns = layout.ColumnDefinitions.Select(column => new { requested = column.Width.ToString(), actual = column.ActualWidth }).ToArray(),
            calculated_available = window.ClientSize.Width - footer.Padding.Left - footer.Padding.Right - mode.Width - layout.ColumnSpacing,
            controls = controls.Select(Describe).ToArray(), overlaps,
            settings_center_hit = Hit(window.FindControl<Button>("SettingsNavigationButton")!),
            mode_center_hit = Hit(mode),
            settings_footer = Describe(settingsFooter),
            settings_go_to_field = Describe(settingsGoToField),
            settings_error_focusable = settingsError.Focusable
        };
        string json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals });
        Console.WriteLine("SMOKE settings footer pre-layout " + json);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, $"smoke-settings-footer-{stage}.json"), json);
        CaptureWithoutLayout();

        Require(window.SettingsPageVisible && window.SettingsEditor.HasError && Texts.Language == expectedLanguage
            && window.SessionHost.Config.WorkspaceMode == "Barebones", "Footer probe did not preserve the requested localized Barebones field-error scene.");
        Require(window.WindowState == WindowState.Normal && Math.Abs(window.Bounds.Width - expectedWidth) <= 1
            && Math.Abs(window.Bounds.Height - expectedHeight) <= 1
            && Math.Abs(window.ClientSize.Width - expectedWidth) <= 1 && Math.Abs(window.ClientSize.Height - expectedHeight) <= 1
            && new[] { 1d, 1.5d, 2d }.Contains(expectedScale)
            && Math.Abs(window.RenderScaling - expectedScale) < 0.025 && window.ActualThemeVariant.ToString() == "Dark",
            "Footer probe did not reach the requested actual Dark/client/scale scene.");
        Rect? footerBox = Box(footer);
        foreach (Control control in controls)
        {
            Rect? box = Box(control);
            Require(control.IsEffectivelyVisible && box is { Width: > 0, Height: > 0 }
                && ReferenceEquals(TopLevel.GetTopLevel(control), window), "A visible footer control has no actual window presentation: " + control.Name);
            Require(box!.Value.X >= -1 && box.Value.Y >= -1 && box.Value.Right <= window.Bounds.Width + 1
                && box.Value.Bottom <= window.Bounds.Height + 1 && footerBox.HasValue
                && box.Value.X >= footerBox.Value.X - 1 && box.Value.Y >= footerBox.Value.Y - 1
                && box.Value.Right <= footerBox.Value.Right + 1 && box.Value.Bottom <= footerBox.Value.Bottom + 1,
                "Footer control is clipped outside the actual footer/client: " + control.Name);
        }
        Require(overlaps.All(overlap => overlap.disjoint), "Actual footer controls overlap: "
            + string.Join("; ", overlaps.Where(overlap => !overlap.disjoint).Select(overlap => $"{overlap.first}/{overlap.second} {overlap.intersection}")));
        Require(!panel.Children.OfType<Button>().Any(button => button.Name?.Contains("ContinueReading") == true),
            "Continue reading remains duplicated in the footer.");
        if (requireDownloadsLabel)
        {
            Button downloads = window.FindControl<Button>("DownloadsNavigationButton")!;
            string expected = CommandCatalog.Label("navigation.downloads");
            Require(downloads.Content is IconLabel { Icon: Border { OpacityMask: not null } } content
                && content.Label.IsEffectivelyVisible && content.Label.Text == expected
                && AutomationProperties.GetName(downloads) == expected && CenterHits(downloads),
                "Downloads lost its label, icon, accessible name or hit target in the compact English footer.");
        }
        foreach (string name in new[] { "DownloadsNavigationButton", "SettingsNavigationButton", "ToolsNavigationButton", "WorkspaceModeComboBox" })
        {
            Control control = window.FindControl<Control>(name)!;
            Require(control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable, "An eligible footer destination cannot receive user focus: " + name);
        }
        Require(CenterHits(window.FindControl<Button>("SettingsNavigationButton")!) && CenterHits(mode),
            "Settings or view selector center is not actually hit-test reachable.");
        // A-SE passive assertions on the active field-error scene (no measure/arrange/focus/navigate).
        Require(settingsError.Focusable, "Validation error summary text is not focusable.");
        Require(settingsGoToField.IsEffectivelyVisible && settingsGoToField.IsEffectivelyEnabled && settingsGoToField.Focusable,
            "Settings Go-to-field button is not visible, enabled and focusable on a field validation error.");
        Require(AutomationProperties.GetName(settingsGoToField) == Texts.T("rules.goToField"),
            "Settings Go-to-field button does not expose the localized rules.goToField name.");
        Rect? settingsFooterBox = Box(settingsFooter);
        Require(settingsFooterBox.HasValue && footerBox.HasValue && settingsFooterBox.Value.Bottom <= footerBox.Value.Y + 1,
            "Settings draft footer overlaps the global workspace navigation footer.");
        Control[] settingsFooterControls = [settingsGoToField, settingsCancel, settingsSave];
        foreach (Control control in settingsFooterControls)
        {
            Rect? box = Box(control);
            Require(box is { Width: > 0, Height: > 0 }
                && box.Value.X >= -1 && box.Value.Y >= -1
                && box.Value.Right <= window.Bounds.Width + 1 && box.Value.Bottom <= window.Bounds.Height + 1
                && settingsFooterBox!.Value.X - 1 <= box.Value.X && settingsFooterBox.Value.Y - 1 <= box.Value.Y
                && box.Value.Right <= settingsFooterBox.Value.Right + 1 && box.Value.Bottom <= settingsFooterBox.Value.Bottom + 1,
                "Settings footer action is clipped outside the settings footer/client: " + control.Name);
        }
        for (int i = 0; i < settingsFooterControls.Length; i++)
            for (int j = i + 1; j < settingsFooterControls.Length; j++)
            {
                Rect a = Box(settingsFooterControls[i])!.Value;
                Rect b = Box(settingsFooterControls[j])!.Value;
                Rect overlap = a.Intersect(b);
                Require(overlap.Width <= 1 || overlap.Height <= 1,
                    $"Settings footer actions overlap: {settingsFooterControls[i].Name}/{settingsFooterControls[j].Name} {overlap}");
            }
        foreach (string groupResetName in SettingsEditor.GroupResetButtonNames)
        {
            Button? inlineReset = settingsEditor.FindControl<Button>(groupResetName);
            Require(inlineReset != null && !inlineReset.IsVisible,
                "Inline group reset button should be consolidated into its section menu: " + groupResetName);
        }
        Require(downloadsSectionMenu.IsVisible && downloadsSectionMenu.Focusable,
            "Downloads section menu button is not visible and focusable.");
        Require(!settingsEditor.GetLogicalDescendants().OfType<Button>().Any(button =>
            string.Equals(AutomationProperties.GetAutomationId(button), "archive.delete-permanently", StringComparison.Ordinal)),
            "Settings must never expose permanent archive deletion outside the Trash view.");
        if (requireFullLabels)
            foreach (var (name, command) in new[] {
                ("DownloadsNavigationButton", "navigation.downloads"),
                ("ToolsNavigationButton", "navigation.tools-menu"),
                ("SettingsNavigationButton", "navigation.settings") })
            {
                Button button = window.FindControl<Button>(name)!;
                Require(button.Content is Control content && content.GetVisualDescendants().OfType<TextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == CommandCatalog.Label(command)
                        && label.Bounds.Width > 0 && label.Bounds.Height > 0
                        && label.Bounds.Width + 1 >= label.DesiredSize.Width
                        && label.TranslatePoint(default, button) is { } origin
                        && origin.X >= -1 && origin.Y >= -1
                        && origin.X + label.Bounds.Width <= button.Bounds.Width + 1
                        && origin.Y + label.Bounds.Height <= button.Bounds.Height + 1),
                    "A label remained compact or clipped after return/widening: " + name);
            }
        Console.WriteLine($"SMOKE settings footer {stage}: actual {expectedLanguage}/Barebones{expectedWidth}x{expectedHeight}/scale{expectedScale} controls attached, unclipped, disjoint; full-label gate={requireFullLabels}.");

        Rect? Box(Control control) => control.TranslatePoint(default, window) is { } origin ? new Rect(origin, control.Bounds.Size) : null;
        bool CenterHits(Control control) => Box(control) is { } box && window.InputHitTest(box.Center) is Visual hit
            && hit.GetSelfAndVisualAncestors().Contains(control);
        object Hit(Control control)
        {
            Rect? box = Box(control);
            Visual? hit = box.HasValue ? window.InputHitTest(box.Value.Center) as Visual : null;
            return new { control.Name, center = box?.Center.ToString(),
                hit = hit is Control found ? found.GetType().Name + ":" + found.Name : hit?.GetType().Name,
                matches = hit?.GetSelfAndVisualAncestors().Contains(control) == true };
        }
        object? Describe(Control? control)
        {
            if (control == null) return null;
            TemplatedControl? styled = control as TemplatedControl;
            Control? content = (control as ContentControl)?.Content as Control;
            return new { type = control.GetType().Name, control.Name, control.IsVisible, control.IsEffectivelyVisible,
                control.IsEnabled, control.IsEffectivelyEnabled, control.Focusable, control.IsFocused,
                bounds = control.Bounds.ToString(), box = Box(control)?.ToString(), desired = control.DesiredSize.ToString(),
                root = TopLevel.GetTopLevel(control)?.GetType().Name, margin = control.Margin.ToString(),
                control.HorizontalAlignment, control.VerticalAlignment,
                font = new { family = styled?.FontFamily.ToString(), size = styled?.FontSize,
                    weight = styled?.FontWeight.ToString(), style = styled?.FontStyle.ToString() },
                padding = styled?.Padding.ToString(), border_thickness = styled?.BorderThickness.ToString(), content_type = (control as ContentControl)?.Content?.GetType().Name,
                content_desired = content?.DesiredSize.ToString(), content_bounds = content?.Bounds.ToString(),
                rendered_labels = control.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                    .Select(text => new { text.Text, text.FontSize, font_family = text.FontFamily.ToString(), desired = text.DesiredSize.ToString(), bounds = text.Bounds.ToString() }).ToArray(),
                content_labels = content?.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray() };
        }
        void CaptureWithoutLayout()
        {
            try
            {
                double scale = window.RenderScaling;
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(window.Bounds.Width * scale),
                    (int)Math.Ceiling(window.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
                bitmap.Render(window);
                string path = Path.Combine(AppContext.BaseDirectory, $"smoke-settings-footer-{stage}.png");
                bitmap.Save(path, PngBitmapEncoderOptions.Default);
                Console.WriteLine("SMOKE settings footer raw window render (no diagnostic UpdateLayout): " + path);
            }
            catch (Exception error) { Console.WriteLine("SMOKE settings footer diagnostic render failed: " + error); }
        }
    }

    /// <summary>
    /// A-SE acceptance suite: responsive 800/1280/1920 round-trip, Primary+F search + Enter-on-button guard in a small window,
    /// edit/row-reset/discard/save flow, section menus with explicit group names and scope-naming confirmations,
    /// focusable validation error + Go-to-field jump, saved-only export vs draft-only import, and 12-language key verification.
    /// </summary>
    internal static async Task RunAuditAcceptanceAsync(MainWindow owner)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "settings-a-se-" + Guid.NewGuid().ToString("N"));
        string originalLanguage = Texts.Language;
        Directory.CreateDirectory(profile);
        Config saved = Config.LoadConfig(profile);
        saved.DownloadPath = profile;
        saved.RecheckTimer = 75;
        int commits = 0;
        Config? committed = null;
        SettingsWindow window = new(saved, candidate =>
        {
            commits++;
            committed = candidate.Clone();
            saved.CopySettingsFieldsFrom(candidate);
            return Task.CompletedTask;
        });
        Task dialog = window.ShowDialog(owner);
        SettingsEditor editor = window.Editor;
        try
        {
            await WaitUntilAsync(() => window.IsVisible);
            window.Activate();
            await WaitUntilAsync(() => window.IsActive);
            Texts.SetLanguage("de");
            await SmokeDispatcher.SettleAsync();

            // 1. Responsive round-trip: 800 (compact) -> 1280 (sidebar) -> 1920 (readable width, when display fits) -> 800 (same compact layout).
            ScrollViewer categories = editor.FindControl<ScrollViewer>("SettingsCategories")!;
            SectionNavigationControl compactSections = editor.FindControl<SectionNavigationControl>("SettingsSections")!;
            Grid formLayout = editor.FindControl<Grid>("SettingsFormLayout")!;
            Button saveButton = editor.FindControl<Button>("SaveSettingsButton")!;
            Button cancelButton = editor.FindControl<Button>("CancelSettingsButton")!;
            Avalonia.Platform.Screen? screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            double scale = screen != null ? Math.Max(1d, screen.Scaling) : 1d;
            double maxWorkingWidth = screen != null ? screen.WorkingArea.Width / scale : 1920d;
            double maxWorkingHeight = screen != null ? screen.WorkingArea.Height / scale : 1080d;
            List<(double Width, double Height, bool ExpectSidebar)> sizes = [(800d, 600d, false), (1280d, 760d, true)];
            if (maxWorkingWidth >= 1920d && maxWorkingHeight >= 900d) sizes.Add((1920d, 900d, true));
            sizes.Add((800d, 600d, false));
            foreach ((double width, double height, bool expectSidebar) in sizes)
            {
                window.Width = width;
                window.Height = height;
                await WaitUntilAsync(() => Math.Abs(window.Bounds.Width - width) <= 2 && Math.Abs(window.Bounds.Height - height) <= 2);
                window.UpdateLayout();
                Require(categories.IsVisible == expectSidebar && compactSections.IsVisible == !expectSidebar,
                    $"Responsive layout at {width}x{height} disagreed on category presentation (sidebar={categories.IsVisible}, compact={compactSections.IsVisible}).");
                Require(formLayout.Bounds.Width <= 1089,
                    $"Settings form exceeded readable max width at {width}x{height}: {formLayout.Bounds.Width}.");
                double expectedBlock = Math.Min(1088, editor.Bounds.Width - 40);
                double expectedForm = expectedBlock - (expectSidebar ? 192 : 0) - 20;
                Grid content = editor.FindControl<Grid>("SettingsContentLayout")!;
                Require(Math.Abs(formLayout.Bounds.Width - expectedBlock) <= 1
                    && Math.Abs(content.Bounds.Width - expectedForm) <= 1,
                    $"Settings dimensions at {width}x{height}: block {formLayout.Bounds.Width}, form {content.Bounds.Width}.");
                Require(saveButton.IsEffectivelyVisible && cancelButton.IsEffectivelyVisible,
                    $"Footer Save/Discard not visible at {width}x{height}.");
            }

            // 2. Primary+F focuses search in the standalone small window, and Enter on a button row focuses without clicking it.
            SearchBox searchBox = editor.GetLogicalDescendants().OfType<SearchBox>().Single(box => box.Name == "SettingsSearchBox");
            Button themeColorsButton = editor.FindControl<Button>("ThemeColorsButton")!;
            saveButton.Focus();
            saveButton.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F,
                KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control,
                Source = saveButton
            });
            await WaitUntilAsync(() => searchBox.IsKeyboardFocusWithin);
            searchBox.Text = Texts.T("settings.themeColors.label");
            await SmokeDispatcher.SettleAsync(2);
            searchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = searchBox });
            await WaitUntilAsync(() => themeColorsButton.IsFocused);
            themeColorsButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = themeColorsButton });
            themeColorsButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter, Source = themeColorsButton });
            await SmokeDispatcher.SettleAsync();
            Require(editor.ThemeColorsWindow == null,
                "Pressing Enter in Settings search triggered the focused field button after jumping to it.");
            searchBox.Text = string.Empty;
            await SmokeDispatcher.SettleAsync();

            // 3. Edit -> unsaved status -> row menu reset -> discard -> save.
            editor.RecheckTimer = 140;
            await SmokeDispatcher.SettleAsync();
            Require(editor.BusyStatusMessage == Texts.T("settings.unsaved"),
                $"Editing a setting did not show unsaved footer status: '{editor.BusyStatusMessage}'.");
            NumericUpDown recheckInput = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            editor.SelectCategory("settings.downloads");
            editor.FindControl<Expander>("SettingsDownloadsMoreGroup")!.IsExpanded = true;
            await SmokeDispatcher.SettleAsync();
            window.UpdateLayout();
            ContextMenuModel rowModel = editor.ComposeRowMenu(recheckInput)!.ToModel();
            Require(rowModel.Entries.Select(entry => entry.CommandId).SequenceEqual([SettingsRowMenu.Reset, SettingsRowMenu.CopyId]),
                "Settings row menu lost Reset or Copy ID entries.");
            ContextMenuEntry resetRowEntry = rowModel.Entries.Single(entry => entry.CommandId == SettingsRowMenu.Reset);
            Require(resetRowEntry.Available, "Edited RecheckTimer row reset was unavailable.");
            resetRowEntry.Invoke!();
            await SmokeDispatcher.SettleAsync();
            Require(editor.RecheckTimer == 60m, $"Row reset did not restore default RecheckTimer (60): {editor.RecheckTimer}.");
            editor.CancelChanges();
            await SmokeDispatcher.SettleAsync();
            Require(editor.RecheckTimer == 75m && editor.BusyStatusMessage == null,
                "Discard did not restore saved RecheckTimer or clear unsaved status.");

            // 4. Section menus name section and every group; confirmation names scope and preserves draft on cancel.
            Button downloadsSectionMenu = editor.GetLogicalDescendants().OfType<Button>().Single(button => button.Name == "DownloadsSectionMenuButton");
            Button limitsSectionMenu = editor.GetLogicalDescendants().OfType<Button>().Single(button => button.Name == "WorkerBudgetsSectionMenuButton");
            Require(downloadsSectionMenu.IsVisible && downloadsSectionMenu.Focusable && limitsSectionMenu.IsVisible && limitsSectionMenu.Focusable,
                "Section reset menu buttons are not visible and focusable.");
            var downloadsItems = editor.SectionResetMenuItems(SettingsEditor.SettingsResetScope.Downloads);
            var limitsItems = editor.SectionResetMenuItems(SettingsEditor.SettingsResetScope.WorkerBudgets);
            Require(downloadsItems.Any(item => item.Scope == SettingsEditor.SettingsResetScope.Downloads && item.Label.Contains(editor.DownloadsTitle, StringComparison.Ordinal))
                && downloadsItems.Any(item => item.Scope == SettingsEditor.SettingsResetScope.DownloadsPerformance && item.Label.Contains(editor.DownloadsPerformanceTitle, StringComparison.Ordinal)),
                "Downloads section menu did not name both the section and its group.");
            Require(limitsItems.Any(item => item.Scope == SettingsEditor.SettingsResetScope.WorkerBudgets && item.Label.Contains(editor.StorageLimitsLabel, StringComparison.Ordinal))
                && limitsItems.Any(item => item.Scope == SettingsEditor.SettingsResetScope.LimitsCatalogs && item.Label.Contains(editor.CatalogsGroupLabel, StringComparison.Ordinal)),
                "Storage & limits section menu did not name both the section and its groups.");

            downloadsSectionMenu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => editor.OpenSectionResetMenuForTests is { IsOpen: true });
            MenuItem perfGroupItem = editor.OpenSectionResetMenuForTests!.Items.OfType<MenuItem>()
                .Single(item => AutomationProperties.GetAutomationId(item) == "settings.group-reset.downloads-performance");
            perfGroupItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            FieldInfo resetField = typeof(SettingsEditor).GetField("_resetConfirmation", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await WaitUntilAsync(() => resetField.GetValue(editor) is Flyout { IsOpen: true });
            Flyout confirmation = (Flyout)resetField.GetValue(editor)!;
            Control confirmContent = (Control)confirmation.Content!;
            string confirmTexts = string.Join(" ", confirmContent.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text));
            Require(confirmTexts.Contains(editor.DownloadsPerformanceTitle, StringComparison.Ordinal),
                "Group reset confirmation did not name the group scope: " + confirmTexts);
            Button cancelReset = confirmContent.GetLogicalDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "settings.reset.cancel");
            cancelReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => !confirmation.IsOpen);

            // 5. Validation error is focusable and Go-to-field jumps back across categories to the invalid field.
            editor.RecheckTimer = 0;
            editor.SelectCategory("settings.interface");
            await SmokeDispatcher.SettleAsync();
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => !editor.IsBusy && editor.HasError);
            TextBlock settingsError = editor.FindControl<TextBlock>("SettingsError")!;
            Button goToField = editor.GetLogicalDescendants().OfType<Button>().Single(button => button.Name == "SettingsGoToFieldButton");
            Require(settingsError.Focusable && goToField.IsEffectivelyVisible && AutomationProperties.GetName(goToField) == Texts.T("rules.goToField"),
                "Validation error is not focusable or Go-to-field button is missing.");
            editor.SelectCategory("settings.interface");
            await SmokeDispatcher.SettleAsync();
            goToField.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => editor.FindControl<Control>("SettingsDownloadsPage")!.IsVisible && recheckInput.IsKeyboardFocusWithin);
            editor.CancelChanges();
            await SmokeDispatcher.SettleAsync();

            // 6. Export reads saved settings (excluding dirty draft); Import loads into draft only until explicit Save.
            editor.RecheckTimer = 195;
            await SmokeDispatcher.SettleAsync();
            using MemorySaveStorageProvider exportProvider = new();
            await editor.ExportSavedSettingsAsync(exportProvider);
            Require(!editor.HasError && exportProvider.CapturedBytes is { Length: > 0 },
                "Export saved settings failed in A-SE acceptance.");
            JsonObject exportedJson = JsonNode.Parse(exportProvider.CapturedBytes!)!.AsObject();
            Require(exportedJson[nameof(Config.RecheckTimer)]!.GetValue<int>() == 75 && editor.RecheckTimer == 195m && saved.RecheckTimer == 75,
                "Export included uncommitted draft or mutated saved settings.");

            Config importSource = new() { DownloadPath = profile, RecheckTimer = 165 };
            byte[] importBytes = Encoding.UTF8.GetBytes(SettingsTransfer.Export(importSource, "1.2.0").ToJsonString());
            using MemoryOpenStorageProvider importProvider = new(importBytes);
            await editor.ImportSettingsIntoDraftAsync(importProvider);
            Require(!editor.HasError && editor.RecheckTimer == 165m && saved.RecheckTimer == 75 && commits == 0,
                "Import did not load strictly into the draft without mutating saved Config.");

            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => commits == 1 && dialog.IsCompleted);
            Require(committed != null && committed.RecheckTimer == 165,
                "Saving after import did not persist the imported draft.");

            // 7. All A-SE localization keys exist across EN, DE, and all 10 bundled packs.
            string[] requiredKeys =
            [
                "rules.goToField", "settings.reset", "settings.reset.section", "settings.reset.all",
                "settings.reset.question", "settings.reset.allQuestion", "settings.transfer.more",
                "settings.transfer.export", "settings.transfer.exportTitle", "settings.transfer.import",
                "settings.transfer.importTitle", "settings.unsaved"
            ];
            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                foreach (string key in requiredKeys)
                {
                    string text = Texts.T(key);
                    Require(!string.IsNullOrWhiteSpace(text) && text != key, $"Missing localization for {code}/{key}.");
                }
            }

            Console.WriteLine("SMOKE settings A-SE acceptance: responsive 800/1280/1920, Primary+F + Enter guard, section reset menus, validation Go-to-field, saved-only export, draft-only import and 12-language keys passed.");
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            if (window.IsVisible) window.CloseWithoutAsking();
            await dialog;
            if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Settings A-SE acceptance step timed out.");
            await Task.Delay(20);
        }
    }

    private sealed class MemorySaveStorageProvider : IStorageProvider, IDisposable
    {
        private readonly CapturingStorageFile _file = new();
        internal byte[]? CapturedBytes => _file.CapturedBytes;
        public bool CanOpen => false;
        public bool CanSave => true;
        public bool CanPickFolder => false;
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => Task.FromResult<IStorageFile?>(_file);
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
        public void Dispose() => _file.Dispose();
    }

    private sealed class CapturingStorageFile : IStorageFile
    {
        private CapturingMemoryStream? _stream;
        internal byte[]? CapturedBytes { get; private set; }
        public string Name => throw new NotSupportedException();
        public Uri Path => throw new NotSupportedException();
        public bool CanBookmark => false;
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync()
        {
            _stream?.Dispose();
            _stream = new CapturingMemoryStream(bytes => CapturedBytes = bytes);
            return Task.FromResult<Stream>(_stream);
        }
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }

    private sealed class CapturingMemoryStream(Action<byte[]> onCapture) : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) onCapture(ToArray());
            base.Dispose(disposing);
        }
    }

    private sealed class MemoryOpenStorageProvider(byte[] payload) : IStorageProvider, IDisposable
    {
        private readonly ReadOnlyMemoryStorageFile _file = new(payload);
        public bool CanOpen => true;
        public bool CanSave => false;
        public bool CanPickFolder => false;
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) =>
            Task.FromResult<IReadOnlyList<IStorageFile>>([_file]);
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
        public void Dispose() => _file.Dispose();
    }

    private sealed class ReadOnlyMemoryStorageFile(byte[] payload) : IStorageFile
    {
        private readonly MemoryStream _stream = new(payload, writable: false);
        public string Name => throw new NotSupportedException();
        public Uri Path => throw new NotSupportedException();
        public bool CanBookmark => false;
        public Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(_stream);
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public void Dispose() => _stream.Dispose();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
