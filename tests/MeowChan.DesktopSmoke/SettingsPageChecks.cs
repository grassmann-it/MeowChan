using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Desktop.Controls;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

internal static class SettingsPageChecks
{
    internal static async Task RunAsync(MainWindow owner)
    {
        await SettingsAccessibilityChecks.RunAsync(owner);
        await CheckSmallLayoutAsync(owner);
        await CheckDraftAndFooterAsync(owner);
        await CheckUiH5LayoutAsync(owner);
        await CheckPendingSaveAsync(owner);
        await CheckPickerCloseAsync(owner);
        Console.WriteLine("SMOKE settings page: retained invalid draft, navigation/focus, field-specific footer commits and failures, Save/Cancel, pending save/picker gates and shutdown passed.");
    }

    private static async Task CheckDraftAndFooterAsync(MainWindow window)
    {
        Config initial = Config.LoadConfig();
        SettingsEditor editor = window.SettingsEditor;
        TextBox urls = window.FindControl<TextBox>("UrlInput")!;
        string? initialUrls = urls.Text;
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        string file = Path.Combine(Config.GetConfigDirectory(), "settings.json");
        string draftPath = Path.Combine(Config.GetConfigDirectory(), "draft-downloads");
        const string urlDraft = "https://unsupported.invalid/retained-page-input";
        const long watchId = 306;
        await using SyntheticShellRows rows = await SyntheticShellRows.CreateAsync(window,
            [SnapshotFixtures.Thread(watchId, "306", "Settings selection fixture", completed: 0)]);
        Exception? failureBeforeCleanup = null;
        try
        {
            // Always cover the wrapped->flat Downloads transition, even if another scene
            // left the shell in Advanced (where the old regression never reparented it).
            await PresentationChecks.SwitchModeAsync(window, "Barebones");
            Navigate(window, false);
            ThreadRow selected = rows.Threads[0];
            await Program.WaitUntilAsync(() => grid.CollectionView.Cast<ThreadRow>().Contains(selected));
            grid.SelectedItem = selected;
            await Program.WaitUntilAsync(() => (grid.SelectedItem as ThreadRow)?.WatchId == watchId);
            await FlushShellPreferencesAsync(window);
            string downloadsBaseline = File.ReadAllText(file);
            urls.Text = urlDraft;
            Navigate(window, true);
            await Program.WaitUntilAsync(() => editor.IsEffectivelyVisible && editor.Bounds.Width > 0);
            editor.FindControl<ScrollViewer>("SettingsScrollViewer")!.Offset = new Vector(0, 0);
            window.UpdateLayout();
            Program.CaptureWindow(window, "smoke-settings-page-top-dark.png");
            Require(!window.OwnedWindows.OfType<SettingsWindow>().Any(), "Settings navigation opened a modal window.");
            await SettingsSectionChecks.OpenAsync(editor, "settings.downloads");
            NumericUpDown timer = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            TextBox nativeTimer = SettingsSectionChecks.NumericEditingSurface(editor, timer);
            Require(nativeTimer.Focus(), "Could not focus the native numeric editor.");
            const string raw = "invalid draft";
            nativeTimer.Text = raw;
            editor.DownloadPath = draftPath;
            editor.SelectedWorkspaceMode = editor.WorkspaceChoices.Single(choice => choice.Value == "Barebones");
            RequireRetainedDraft("Before navigation");
            // Navigation records LastWorkspacePage. Assert that specific preference change and compare
            // every other field against the fixture baseline captured after the geometry write.
            await window.SessionHost.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string settingsBaseline = File.ReadAllText(file);
            RequireSettingsFields(downloadsBaseline, settingsBaseline, "Opening Settings", Config.LastWorkspacePageSettings);

            Navigate(window, false);
            Require(!window.SettingsPageVisible, "The Downloads button did not leave Settings.");
            RequireDownloadState("After returning to Downloads");
            await window.SessionHost.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string returnedDownloads = File.ReadAllText(file);
            RequireSettingsFields(settingsBaseline, returnedDownloads, "Returning to Downloads", Config.LastWorkspacePageDownloads);
            Navigate(window, true);
            Require(window.SettingsPageVisible && ReferenceEquals(window.SettingsEditor, editor), "Navigation did not return to the same Settings editor.");
            RequireRetainedDraft("After returning to Settings");
            await window.SessionHost.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string beforeRejectedSave = File.ReadAllText(file);
            RequireSettingsFields(returnedDownloads, beforeRejectedSave, "Returning to Settings", Config.LastWorkspacePageSettings);
            Click(editor.FindControl<Button>("SaveSettingsButton")!);
            await Program.WaitUntilAsync(() => !editor.IsBusy && editor.HasError);
            RequireRetainedDraft("After rejected save");
            await RequireErrorVisibleAsync(editor, "RecheckTimerInput");
            RequireRetainedDraft("After revealing the field error");
            await window.SessionHost.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(15));
            RequireSettingsFields(beforeRejectedSave, File.ReadAllText(file), "Rejected save");
            Program.CaptureWindow(window, "smoke-settings-page-dark.png");
            Texts.SetLanguage("de");
            window.UpdateLayout();
            Require(timer.Text == raw, $"Language refresh changed invalid numeric draft: expected '{raw}', actual '{timer.Text}'.");
            Require(editor.DownloadPath == draftPath, "Language refresh changed the download-path draft.");
            Require(editor.HasError && !editor.HasErrorDetails, "Language refresh lost field validation or replaced it with a storage error.");
            Require(editor.SelectedWorkspaceMode?.Value == "Barebones", "Language refresh changed the workspace-mode draft.");
            await RequireErrorVisibleAsync(editor, "RecheckTimerInput");
            TextBlock timerError = editor.FindControl<TextBlock>("RecheckTimerInputError")!;
            Require(timerError.Text?.Contains(editor.RecheckLabel) == true, "The numeric field error was not translated with its field label.");
            Texts.SetLanguage(initial.Language);
            Require(timer.Text == raw && editor.DownloadPath == draftPath, "Restoring the UI language changed an invalid draft.");
            await RequireErrorVisibleAsync(editor, "RecheckTimerInput");

            editor.SelectedTheme = editor.ThemeChoices.Single(choice => choice.Value == initial.Theme);
            Click(window.FindControl<Button>("ThemeToggleButton")!);
            string nextTheme = initial.Theme == "Dark" ? "Light" : "Dark";
            // The file write precedes the editor's UI-thread projection of the committed theme, so wait for
            // the field being synchronized too; only then does an unrelated field mismatch mean a lost draft.
            await Program.WaitUntilAsync(() => Config.LoadConfig().Theme == nextTheme && !editor.IsBusy && editor.IsAvailable
                && editor.SelectedTheme?.Value == nextTheme);
            Require(editor.SelectedTheme?.Value == nextTheme && editor.SelectedWorkspaceMode?.Value == "Barebones"
                && timer.Text == raw && editor.DownloadPath == draftPath && editor.HasError,
                "A footer theme commit overwrote unrelated draft fields or invalid text: "
                + $"theme={editor.SelectedTheme?.Value} (want {nextTheme}), mode={editor.SelectedWorkspaceMode?.Value}, "
                + $"timer='{timer.Text}' (want '{raw}'), path='{editor.DownloadPath}', hasError={editor.HasError}.");
            string nextMode = "Simple";
            await PresentationChecks.SwitchModeAsync(window, nextMode);
            Require(editor.SelectedWorkspaceMode?.Value == nextMode && editor.SelectedTheme?.Value == nextTheme
                && timer.Text == raw && editor.DownloadPath == draftPath,
                "A footer view commit failed to synchronize only its field: "
                + $"mode={editor.SelectedWorkspaceMode?.Value}, theme={editor.SelectedTheme?.Value}, timer='{timer.Text}' (want '{raw}').");
            await CheckRawDraftTransitionsAsync(window, editor, timer, raw, draftPath, nextTheme, initial.RecheckTimer);
            Program.CaptureWindow(window, "smoke-settings-page-light.png");

            string backup = file + ".page-fixture";
            File.Move(file, backup);
            Directory.CreateDirectory(file);
            try
            {
                SessionFeedbackStore feedback = (SessionFeedbackStore)typeof(MainWindow).GetField("_feedback",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                int failuresBefore = feedback.Entries.Where(entry => entry.Operation == "preferences.appearance").Sum(entry => entry.Count);
                Click(window.FindControl<Button>("ThemeToggleButton")!);
                // Preference admission leaves navigation usable. Keep the failing filesystem fixture
                // until the actual write failed and its UI observer published the visible error.
                await Program.WaitUntilAsync(() => window.SessionHost.PreferenceWriteCounts.Failed > 0
                    && feedback.Entries.Where(entry => entry.Operation == "preferences.appearance").Sum(entry => entry.Count) > failuresBefore
                    && editor.IsAvailable && window.FindControl<Button>("ThemeToggleButton")!.IsEnabled);
                Require(Application.Current?.RequestedThemeVariant == (nextTheme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark)
                    && editor.SelectedTheme?.Value == nextTheme && editor.DownloadPath == draftPath && timer.Text == raw,
                    "A failed footer commit changed appearance or the draft.");
            }
            finally
            {
                Directory.Delete(file);
                File.Move(backup, file);
            }
            string beforeCancel = File.ReadAllText(file);
            Click(editor.FindControl<Button>("CancelSettingsButton")!);
            Require(window.SettingsPageVisible && !editor.HasError && editor.DownloadPath == initial.DownloadPath
                && editor.SelectedTheme?.Value == nextTheme && editor.SelectedWorkspaceMode?.Value == nextMode,
                "Cancel closed the page or rolled back a confirmed footer action.");
            Require(timer.Value == initial.RecheckTimer && editor.RecheckTimer == initial.RecheckTimer && timer.Text != raw,
                "Cancel did not restore the validated numeric value.");
            RequireSettingsFields(beforeCancel, File.ReadAllText(file), "Discarding the draft");
            editor.FindControl<ScrollViewer>("SettingsScrollViewer")!.Offset = new Vector(0, 0);
            window.UpdateLayout();
            Program.CaptureWindow(window, "smoke-settings-page-top-light.png");
            // Save drains pending preference writes before merging the form. Now that the path is writable,
            // the failed toggle is retried and an unedited Theme field must retain that newly confirmed choice.
            string retriedTheme = nextTheme == "Dark" ? "Light" : "Dark";
            bool saved = false;
            void OnSaved(object? sender, EventArgs args) => saved = true;
            editor.Saved += OnSaved;
            try
            {
                timer.Text = "120";
                Click(editor.FindControl<Button>("SaveSettingsButton")!);
                await Program.WaitUntilAsync(() => editor.IsAvailable && !editor.IsBusy && (saved || editor.HasError));
                Require(saved && window.SettingsPageVisible && !editor.HasError, $"Save did not complete on the Settings page. Error: {editor.ErrorMessage}");
            }
            finally { editor.Saved -= OnSaved; }
            Config persisted = Config.LoadConfig();
            Require(persisted.RecheckTimer == 120 && persisted.Theme == retriedTheme && editor.SelectedTheme?.Value == retriedTheme
                && Application.Current?.RequestedThemeVariant == (retriedTheme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark)
                && persisted.WorkspaceMode == nextMode && editor.SelectedWorkspaceMode?.Value == nextMode
                && persisted.Language == initial.Language && editor.SelectedLanguage?.Code == initial.Language && Texts.Language == initial.Language,
                $"Save changed the wrong settings. Interval={persisted.RecheckTimer}, theme={persisted.Theme} (expected {retriedTheme}), "
                + $"theme field={editor.SelectedTheme?.Value}, live theme={Application.Current?.RequestedThemeVariant}, "
                + $"mode={persisted.WorkspaceMode}/{editor.SelectedWorkspaceMode?.Value} (expected {nextMode}), "
                + $"language={persisted.Language}/{editor.SelectedLanguage?.Code}/{Texts.Language} (expected {initial.Language}).");
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.L,
                KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control });
            Require(!window.SettingsPageVisible && urls.IsFocused && urls.Text == urlDraft,
                "The URL shortcut failed to navigate and retain the pending input.");

            void RequireRetainedDraft(string checkpoint)
            {
                RequireDownloadState(checkpoint);
                Require(timer.Text == raw, $"{checkpoint}: numeric text was '{timer.Text}', expected '{raw}'.");
                TextBox currentInput = timer.GetVisualDescendants().OfType<TextBox>().Single(input => input.Name == "PART_TextBox");
                Require(currentInput.Text == raw, $"{checkpoint}: native numeric text was '{currentInput.Text}', expected '{raw}'.");
                Require(editor.RecheckTimer == initial.RecheckTimer && timer.Value == initial.RecheckTimer,
                    $"{checkpoint}: validated interval was {editor.RecheckTimer}, control value was {timer.Value}, expected {initial.RecheckTimer}.");
                Require(editor.DownloadPath == draftPath, $"{checkpoint}: download path draft was '{editor.DownloadPath}', expected '{draftPath}'.");
            }

            void RequireDownloadState(string checkpoint)
            {
                Require(urls.Text == urlDraft, $"{checkpoint}: Downloads URL draft was '{urls.Text}', expected '{urlDraft}'.");
                long? actualWatchId = (grid.SelectedItem as ThreadRow)?.WatchId;
                Require(actualWatchId == watchId, $"{checkpoint}: selected watch was {actualWatchId}, expected {watchId}.");
            }
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                Navigate(window, true);
                editor.CancelChanges();
                editor.RecheckTimer = initial.RecheckTimer;
                editor.SelectedTheme = editor.ThemeChoices.Single(choice => choice.Value == initial.Theme);
                editor.SelectedWorkspaceMode = editor.WorkspaceChoices.Single(choice => choice.Value == initial.WorkspaceMode);
                Click(editor.FindControl<Button>("SaveSettingsButton")!);
                await Program.WaitUntilAsync(() => !editor.IsBusy && editor.IsAvailable);
                Require(!editor.HasError, "Restoring the page fixture failed.");
                Navigate(window, false);
                urls.Text = initialUrls;
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsPageChecks: " + exception));
        }
    }

    private static void RequireSettingsFields(string baseline, string persisted, string checkpoint, string? expectedPage = null)
    {
        if (expectedPage == null && string.Equals(baseline, persisted, StringComparison.Ordinal)) return;
        JsonObject expected = JsonNode.Parse(baseline)!.AsObject();
        JsonObject actual = JsonNode.Parse(persisted)!.AsObject();
        if (expectedPage != null) expected[nameof(Config.LastWorkspacePage)] = expectedPage;
        string[] changed = expected.Select(field => field.Key).Union(actual.Select(field => field.Key), StringComparer.Ordinal)
            .Where(name => expected.ContainsKey(name) != actual.ContainsKey(name) || !JsonNode.DeepEquals(expected[name], actual[name]))
            .Order(StringComparer.Ordinal).ToArray();
        Require(changed.Length == 0, $"{checkpoint}: unexpected settings fields: {string.Join(", ", changed)}.");
        if (expectedPage == null)
            throw new InvalidOperationException($"{checkpoint}: settings.json changed without a field value changing.");
    }

    // UI-H5: uniform 280 dip control column, no wrap on theme action buttons, first footer up button disabled for pinned Downloads.
    private static async Task CheckUiH5LayoutAsync(MainWindow window)
    {
        SettingsEditor editor = window.SettingsEditor;
        Navigate(window, true);
        await Program.WaitUntilAsync(() => editor.IsEffectivelyVisible);
        window.Width = 1100;
        window.Height = 800;
        await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 1100, 800));
        await SettingsSectionChecks.OpenAsync(editor, "settings.interface");
        window.UpdateLayout();

        // Both library actions fill the colour editor's column and keep the import label on one line.
        Button create = editor.FindControl<Button>("CreateThemeButton")!;
        Button import = editor.FindControl<Button>("ImportThemeButton")!;
        ScrollContentPresenter viewport = create.FindAncestorOfType<ScrollContentPresenter>()!;
        editor.FindControl<Border>("UserThemes")!.BringIntoView();
        await Program.WaitUntilAsync(() => FitsViewport(create) && FitsViewport(import),
            () => $"section={editor.SelectedSectionId}, viewport={viewport.Viewport}, "
                + $"create={create.TranslatePoint(default, viewport)}/{create.Bounds.Size}, "
                + $"import={import.TranslatePoint(default, viewport)}/{import.Bounds.Size}");
        Rect createBox = Box(create, window), importBox = Box(import, window);
        Rect colorBox = Box(editor.FindControl<Button>("ThemeColorsButton")!, window);
        Require(Math.Abs(colorBox.Width - 280) <= 1
            && new[] { createBox, importBox }.All(action => Math.Abs(action.Left - colorBox.Left) <= 1
                && Math.Abs(action.Right - colorBox.Right) <= 1) && Math.Abs(importBox.Top - createBox.Bottom - 8) <= 1,
            "Theme action buttons do not fill the shared column on separate rows.");

        // Import label is fully inside the button (no wrap).
        TextBlock importLabel = import.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.IsEffectivelyVisible && text.Text == editor.ImportThemeLabel);
        Point importOrigin = importLabel.TranslatePoint(default, import)!.Value;
        Require(importLabel.TextLayout.TextLines is [{ HasCollapsed: false }]
            && importOrigin.X + importLabel.TextLayout.Width <= import.Bounds.Width + 1,
            "The import theme label wraps or is truncated.");

        // Footer: the first up button (Downloads, pinned) is disabled.
        FooterLayoutEditor footer = editor.FooterEditor;
        string firstPage = footer.ShownNumbering[0];
        Button firstUp = footer.MoveButtonOf(firstPage, up: true)!;
        Require(!firstUp.IsEnabled, "The first footer up button must be disabled for the pinned Downloads page.");

        bool FitsViewport(Button button) => button.IsEffectivelyVisible && button.Bounds.Width > 0 && button.Bounds.Height > 0
            && button.TranslatePoint(default, viewport) is Point point && point.X >= -1 && point.Y >= -1
            && point.X + button.Bounds.Width <= viewport.Viewport.Width + 1
            && point.Y + button.Bounds.Height <= viewport.Viewport.Height + 1;
    }

    private static Rect Box(Control control, Window window)
    {
        Point origin = control.TranslatePoint(default, window)!.Value;
        return new Rect(origin, control.Bounds.Size);
    }

    private static async Task CheckRawDraftTransitionsAsync(MainWindow window, SettingsEditor editor,
        NumericUpDown timer, string raw, string draftPath, string theme, int initialTimer)
    {
        int saves = 0;
        void OnSaved(object? sender, EventArgs args) => saves++;
        editor.Saved += OnSaved;
        try
        {
            // Reverse the move, repeat it, and include the Advanced path. The retained
            // control and its actual template TextBox must agree after native layout/focus.
            foreach (string mode in new[] { "Barebones", "Advanced", "Barebones", "Simple" })
            {
                await PresentationChecks.SwitchModeAsync(window, mode);
                Require(ReferenceEquals(editor.FindControl<NumericUpDown>("RecheckTimerInput"), timer)
                    && timer.Text == raw && editor.RecheckTimer == initialTimer && timer.Value == initialTimer
                    && editor.DownloadPath == draftPath && editor.HasError
                    && editor.SelectedWorkspaceMode?.Value == mode && editor.SelectedTheme?.Value == theme,
                    $"Work-view {mode} lost the raw draft, bound value or validation: '{timer.Text}'.");
                await SettingsSectionChecks.OpenAsync(editor, "settings.downloads");
                timer.ApplyTemplate();
                TextBox native = timer.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PART_TextBox");
                Require(native.Text == raw && native.Focus(), $"Work-view {mode} lost native editor text/focus.");
                Require(editor.FindControl<Button>("SaveSettingsButton")!.Focus(), "Could not blur the numeric editor.");
                Require(native.Text == raw && timer.Text == raw, "Native blur replaced rejected numeric text.");
                string file = Path.Combine(Config.GetConfigDirectory(), "settings.json");
                // A work-view change can fit the window and arm a separate geometry save.
                // Capture the baseline after that independent write has finished.
                await FlushShellPreferencesAsync(window);
                string before = File.ReadAllText(file);
                Click(editor.FindControl<Button>("SaveSettingsButton")!);
                await Program.WaitUntilAsync(() => !editor.IsBusy && editor.HasError);
                await RequireErrorVisibleAsync(editor, "RecheckTimerInput");
                string after = File.ReadAllText(file);
                Require(timer.Text == raw && native.Text == raw && after == before && saves == 0,
                    $"Work-view {mode} accepted/reset an invalid draft or caused a settings save: " +
                    $"timer='{timer.Text}', native='{native.Text}', raw='{raw}', fileUnchanged={after == before}, saves={saves}, hasError={editor.HasError}.");
                Config persisted = Config.LoadConfig();
                Require(persisted.RecheckTimer == initialTimer && persisted.DownloadPath != draftPath,
                    "A footer view commit persisted unrelated draft fields.");
            }
        }
        finally { editor.Saved -= OnSaved; }
    }

    private static async Task FlushShellPreferencesAsync(MainWindow window)
    {
        Task shellWrite = (Task)typeof(MainWindow).GetMethod("FlushWindowPreferencesAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null)!;
        await shellWrite.WaitAsync(TimeSpan.FromSeconds(15));
        await window.SessionHost.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }

    internal static Task RunFooterOverlapDiagnosticAsync(MainWindow window) => CheckSmallLayoutAsync(window, footerOnly: true);

    private static async Task CheckSmallLayoutAsync(MainWindow window, bool footerOnly = false)
    {
        Config initial = Config.LoadConfig();
        double width = window.Width;
        double height = window.Height;
        WindowState state = window.WindowState;
        SettingsEditor editor = window.SettingsEditor;
        Exception? failureBeforeCleanup = null;
        try
        {
            Navigate(window, true);
            window.WindowState = WindowState.Normal;
            // Preserve the prior Simple→Barebones mode transition, without replaying the full matrix.
            if (footerOnly) await PresentationChecks.SwitchModeAsync(window, "Simple");
            foreach (string mode in footerOnly ? new[] { "Barebones" } : new[] { "Simple", "Barebones" })
            {
                await PresentationChecks.SwitchModeAsync(window, mode);
                double targetWidth = mode == "Barebones" ? 640 : 760;
                double targetHeight = mode == "Barebones" ? 480 : 500;
                window.Width = targetWidth;
                window.Height = targetHeight;
                try
                {
                    await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal
                        && PresentationChecks.MatchesRequestedSize(window, targetWidth, targetHeight));
                }
                finally
                {
                    Console.WriteLine($"SMOKE settings minimum geometry: mode={mode}, target={targetWidth}x{targetHeight}, client={window.Bounds.Size}, frame={window.FrameSize}, minimum={window.MinWidth}x{window.MinHeight}, scale={window.RenderScaling}.");
                }
                foreach (string language in new[] { "en", "de" })
                {
                    Texts.SetLanguage(language);
                    await SettingsSectionChecks.OpenAsync(editor, "settings.interface");
                    editor.FindControl<ScrollViewer>("SettingsScrollViewer")!.Offset = new Vector(0, 0);
                    await Program.WaitUntilAsync(() => InViewport(window, editor.FindControl<Button>("SaveSettingsButton")!)
                        && InViewport(window, editor.FindControl<Button>("CancelSettingsButton")!)
                        && InViewport(window, window.FindControl<Button>("DownloadsNavigationButton")!)
                        && InViewport(window, window.FindControl<Button>("SettingsNavigationButton")!)
                        && InViewport(window, window.FindControl<ComboBox>("WorkspaceModeComboBox")!)
                        && InViewport(window, editor.FindControl<ComboBox>("WorkspaceModeInput")!));
                    RequireIconLabel(editor.FindControl<Button>("BrowseButton")!, editor.BrowseLabel);
                    RequireIconLabel(editor.FindControl<Button>("AboutSettingsButton")!, editor.AboutLabel);
                    RequireIconLabel(editor.FindControl<Button>("CancelSettingsButton")!, editor.CancelLabel);
                    RequireIconLabel(editor.FindControl<Button>("SaveSettingsButton")!, editor.SaveLabel);
                    Program.CaptureWindow(window, $"smoke-settings-page-{mode.ToLowerInvariant()}-small-{language}.png");
                    editor.RecheckTimer = 0;
                    Click(editor.FindControl<Button>("SaveSettingsButton")!);
                    await Program.WaitUntilAsync(() => !editor.IsBusy && editor.HasError);
                    await RequireErrorVisibleAsync(editor, "RecheckTimerInput");
                    if (footerOnly && language == "de")
                        SettingsFooterOverlapChecks.AssertCurrentScene(window);
                    Program.CaptureWindow(window, $"smoke-settings-page-{mode.ToLowerInvariant()}-field-error-{language}.png");
                    Require(InViewport(window, editor.FindControl<Button>("SaveSettingsButton")!),
                        "Revealing an error hid the fixed Save action.");
                    if (footerOnly && language == "de")
                        await CheckFooterReturnAndWideAsync(window);
                    Click(editor.FindControl<Button>("CancelSettingsButton")!);
                }
            }
            if (footerOnly) await CheckAdvancedMinimumWithBannerAsync(window, editor);
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                Texts.SetLanguage(initial.Language);
                await PresentationChecks.SwitchModeAsync(window, initial.WorkspaceMode);
                window.Width = width;
                window.Height = height;
                window.WindowState = state;
                editor.CancelChanges();
                Navigate(window, false);
                // The next capture must not show a layout taken while the restored size is still in flight
                // (UX round 2 #1: the old "top" capture showed the page overflowing mid-resize).
                if (state == WindowState.Normal)
                    await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsPageChecks: " + exception));
        }
    }

    // UX round 2 #1: Advanced at 760 x 500 with a retained shell error banner and the long Downloads
    // section. The page body scrolls; the Save/Discard footer stays above the status bar.
    private static async Task CheckAdvancedMinimumWithBannerAsync(MainWindow window, SettingsEditor editor)
    {
        MeowChan.Desktop.Controls.WorkspaceBanner banner = window.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("ShellActionErrorBanner")!;
        TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
        bool bannerVisible = banner.IsVisible;
        string? bannerMessage = bannerText.Text;
        try
        {
            // The sequence of the full settings smoke: leave the page at the Barebones minimum and switch
            // to Advanced (a larger minimum) while the page is hidden, then come back.
            Navigate(window, false);
            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            window.Width = 760;
            window.Height = 500;
            Navigate(window, true);
            await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal
                && PresentationChecks.MatchesRequestedSize(window, 760, 500));
            banner.IsVisible = true;
            bannerText.Text = "Retained error for the settings minimum-size layout";
            foreach (string language in new[] { "en", "de" })
            {
                Texts.SetLanguage(language);
                await SettingsSectionChecks.OpenAsync(editor, "settings.downloads");
                ScrollViewer body = editor.FindControl<ScrollViewer>("SettingsScrollViewer")!;
                body.Offset = new Vector(0, 0);
                Border footer = editor.FindControl<Grid>("SettingsFooter")!.Parent as Border
                    ?? throw new InvalidOperationException("The settings footer lost its border.");
                Border navigation = window.FindControl<Border>("WorkspaceNavigation")!;
                await Program.WaitUntilAsync(() => InViewport(window, editor.FindControl<Button>("SaveSettingsButton")!)
                    && InViewport(window, editor.FindControl<Button>("CancelSettingsButton")!));
                window.UpdateLayout();
                double Bottom(Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height), window)!.Value.Y;
                double Top(Control control) => control.TranslatePoint(default, window)!.Value.Y;
                Program.CaptureWindow(window, $"smoke-settings-page-advanced-minimum-banner-{language}.png");
                Require(Bottom(body) <= Top(footer) + 1 && Bottom(footer) <= Top(navigation) + 1 && Bottom(editor) <= Top(navigation) + 1,
                    $"Settings page overflowed at 760x500: body bottom {Bottom(body)}, footer {Top(footer)}-{Bottom(footer)}, "
                    + $"editor bottom {Bottom(editor)}, navigation top {Top(navigation)}.");
                Require(body.Extent.Height > body.Viewport.Height, "The minimum-size Downloads section did not need the body to scroll.");
            }
        }
        finally
        {
            bannerText.Text = bannerMessage;
            banner.IsVisible = bannerVisible;
        }
    }

    private static async Task CheckFooterReturnAndWideAsync(MainWindow window)
    {
        foreach (var scene in new[] {
            (Language: "en", Width: 640d, Height: 480d, Stage: "en-after-de", FullLabels: false),
            (Language: "de", Width: 640d, Height: 480d, Stage: "de-return", FullLabels: false),
            (Language: "en", Width: 640d, Height: 480d, Stage: "en-return", FullLabels: false),
            (Language: "en", Width: 1400d, Height: 600d, Stage: "en-wide", FullLabels: true) })
        {
            Texts.SetLanguage(scene.Language);
            window.Width = scene.Width; window.Height = scene.Height;
            Border footer = window.FindControl<Border>("WorkspaceNavigation")!;
            await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - scene.Width) <= 1
                && Math.Abs(window.Bounds.Height - scene.Height) <= 1
                && footer.IsMeasureValid && footer.IsArrangeValid
                && footer.GetVisualDescendants().OfType<Avalonia.Layout.Layoutable>()
                    .Where(control => control.IsEffectivelyVisible)
                    .All(control => control.IsMeasureValid && control.IsArrangeValid));
            // Passive oracle after natural layout: no test repair or UpdateLayout.
            // In the integrated status/navigation band the narrow English fixture needs an icon-only Downloads.
            SettingsFooterOverlapChecks.AssertCurrentScene(window, scene.Stage, scene.Language,
                scene.Width, scene.Height, scene.FullLabels, requireDownloadsLabel: !scene.FullLabels && scene.Language == "en");
        }
    }

    private static void RequireIconLabel(Button button, string expected)
    {
        Require(button.Content is IconLabel { Icon: Border { OpacityMask: not null } } content && content.Text == expected,
            $"{button.Name} lost its icon or translated action label.");
    }

    private static bool InViewport(Window window, Control control)
    {
        Point? origin = control.TranslatePoint(new Point(0, 0), window);
        return control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Bounds.Width > 0
            && control.Bounds.Height > 0 && origin.HasValue && origin.Value.X >= -1 && origin.Value.Y >= -1
            && origin.Value.X + control.Bounds.Width <= window.Bounds.Width + 1
            && origin.Value.Y + control.Bounds.Height <= window.Bounds.Height + 1;
    }

    internal static async Task RunLateSaveFailureAsync(MainWindow owner)
    {
        await CheckPendingSaveAsync(owner);
        await CheckPendingSaveAsync(owner, failShutdownSave: true);
        Console.WriteLine("SMOKE settings late save failure: shutdown released the profile, retained the last committed settings and emitted no ended-editor events.");
    }

    private static async Task CheckPendingSaveAsync(MainWindow owner, bool failShutdownSave = false)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-page-save-" + Guid.NewGuid().ToString("N"));
        SeedProfile(profile);
        GateStore? store = null;
        await using DesktopSessionHost host = new DesktopSessionHost(profile, Array.Empty<IImageBoard>(), (directory, lease) =>
            store = new GateStore(new SessionStore(directory, lease)));
        await using MainWindow window = new MainWindow(host);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show(owner);
        TaskCompletionSource? pending = null;
        Exception? failureBeforeCleanup = null;
        try
        {
            await Program.WaitUntilAsync(() => window.FindControl<Button>("AddUrlButton")!.IsEnabled);
            Navigate(window, true);
            SettingsEditor editor = window.SettingsEditor;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            editor.RecheckTimer = 120;
            pending = store!.Arm();
            int before = store.Calls;
            Click(save);
            await Program.WaitUntilAsync(() => store.Calls == before + 1 && editor.IsBusy);
            Click(save);
            Click(editor.FindControl<Button>("CancelSettingsButton")!);
            Navigate(window, false);
            Click(window.FindControl<Button>("ThemeToggleButton")!);
            Require(window.SettingsPageVisible && store.Calls == before + 1 && editor.IsBusy
                && !window.FindControl<Button>("DownloadsNavigationButton")!.IsEnabled
                && !window.FindControl<ComboBox>("WorkspaceModeComboBox")!.IsEnabled,
                "Pending save allowed duplicate work, navigation or footer changes.");
            pending.SetException(new IOException("Synthetic pending page save failure."));
            await Program.WaitUntilAsync(() => !editor.IsBusy && editor.HasError);
            Require(host.Config.RecheckTimer == 60 && editor.RecheckTimer == 120 && window.SettingsPageVisible,
                "Pending failure lost the draft or updated active settings.");
            await RequireErrorVisibleAsync(editor);
            Click(save);
            await Program.WaitUntilAsync(() => !editor.IsBusy && !editor.HasError && host.Config.RecheckTimer == 120);
            Require(store.Calls == before + 2 && window.SettingsPageVisible, "Corrected save did not commit exactly once.");

            editor.RecheckTimer = 121;
            pending = store.Arm();
            Click(save);
            await Program.WaitUntilAsync(() => editor.IsBusy && store.Calls == before + 3);
            bool lateUpdate = false;
            List<object> shutdownChanges = new();
            bool previousBusy = editor.IsBusy, previousAvailable = editor.IsAvailable;
            decimal? previousTimer = editor.RecheckTimer;
            bool lateBusyChanged = false, lateSaved = false;
            editor.BusyChanged += (_, _) => lateBusyChanged = true;
            editor.Saved += (_, _) => lateSaved = true;
            editor.PropertyChanged += (_, args) =>
            {
                lateUpdate = true;
                shutdownChanges.Add(new
                {
                    property = args.PropertyName,
                    beforeBusy = previousBusy, afterBusy = editor.IsBusy,
                    beforeAvailable = previousAvailable, afterAvailable = editor.IsAvailable,
                    beforeRecheckTimer = previousTimer, afterRecheckTimer = editor.RecheckTimer
                });
                previousBusy = editor.IsBusy; previousAvailable = editor.IsAvailable; previousTimer = editor.RecheckTimer;
            };
            window.Close();
            // Bounded shutdown hides immediately, but must not close or release the owner of the accepted write.
            Require(!window.IsVisible && !closed && host.State == DesktopSessionState.Stopping
                && !host.IsProfileReleased && !pending.Task.IsCompleted,
                "Shutdown did not retain the owner of the accepted settings commit.");
            RequireLeaseHeld(profile);
            if (failShutdownSave)
                pending.SetException(new IOException("Synthetic accepted settings save failure after shutdown began."));
            else
                pending.SetResult();
            await Program.WaitUntilAsync(() => closed && !editor.IsBusy);
            int expectedRecheckTimer = failShutdownSave ? 120 : 121;
            Console.WriteLine("SMOKE pending settings shutdown: " + System.Text.Json.JsonSerializer.Serialize(new
            {
                failShutdownSave, lateUpdate, lateBusyChanged, lateSaved,
                persistedRecheckTimer = Config.LoadConfig(profile).RecheckTimer,
                expectedRecheckTimer, editor.RecheckTimer, editor.IsBusy, editor.IsAvailable, window.IsVisible,
                changes = shutdownChanges
            }));
            Require(!lateUpdate && !lateBusyChanged && !lateSaved
                && Config.LoadConfig(profile).RecheckTimer == expectedRecheckTimer
                && host.Config.RecheckTimer == expectedRecheckTimer && editor.RecheckTimer == 121,
                "Shutdown changed the ended editor or did not preserve the accepted save outcome.");
            using ProfileLease lease = ProfileLease.Acquire(profile);
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                pending?.TrySetResult();
                if (!closed) { window.Close(); await Program.WaitUntilAsync(() => closed); }
                Directory.Delete(profile, true);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsPageChecks: " + exception));
        }
    }

    private static void RequireLeaseHeld(string profile)
    {
        try { using ProfileLease unexpected = ProfileLease.Acquire(profile); }
        catch (IOException) { return; }
        throw new InvalidOperationException("Shutdown released the profile while an accepted settings commit was held.");
    }

    private static async Task CheckPickerCloseAsync(MainWindow owner)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-page-picker-" + Guid.NewGuid().ToString("N"));
        SeedProfile(profile);
        using IDisposable scope = AvaloniaLocator.EnterScope();
        SettingsChecks.FixtureStorageProvider provider = new SettingsChecks.FixtureStorageProvider();
        AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new SettingsChecks.FixtureStorageProviderFactory(provider));
        TaskCompletionSource<IReadOnlyList<Avalonia.Platform.Storage.IStorageFolder>> pending = new TaskCompletionSource<IReadOnlyList<Avalonia.Platform.Storage.IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Result = pending.Task;
        await using DesktopSessionHost host = new DesktopSessionHost(profile, Array.Empty<IImageBoard>());
        await using MainWindow window = new MainWindow(host);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show(owner);
        Exception? failureBeforeCleanup = null;
        try
        {
            await Program.WaitUntilAsync(() => window.FindControl<Button>("AddUrlButton")!.IsEnabled);
            Navigate(window, true);
            SettingsEditor editor = window.SettingsEditor;
            await Program.WaitUntilAsync(() => editor.IsAttachedToVisualTree() && editor.IsEffectivelyVisible && editor.Bounds.Width > 0);
            string path = editor.DownloadPath;
            await SettingsSectionChecks.OpenAsync(editor, "settings.downloads");
            Button browse = editor.FindControl<Button>("BrowseButton")!;
            Click(browse);
            Require(editor.IsBusy, "Picker did not enter pending state.");
            Click(browse);
            Navigate(window, false);
            // The picker first resolves its start folder on the thread pool, then opens. Busy locks at once.
            await Program.WaitUntilAsync(() => provider.PickerCalls >= 1);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(provider.PickerCalls == 1 && editor.IsBusy && window.SettingsPageVisible
                && !window.FindControl<Button>("ThemeToggleButton")!.IsEnabled, "Picker allowed duplicate work or navigation.");
            window.Close();
            await Program.WaitUntilAsync(() => closed);
            bool lateUpdate = false;
            editor.PropertyChanged += (_, _) => lateUpdate = true;
            using SettingsChecks.FixtureStorageFolder selected = new SettingsChecks.FixtureStorageFolder(new Uri(Path.Combine(profile, "late-picker")));
            pending.SetResult(new Avalonia.Platform.Storage.IStorageFolder[] { selected });
            await Program.WaitUntilAsync(() => !editor.IsBusy && selected.Disposed);
            Require(!lateUpdate && editor.DownloadPath == path, "A late picker result modified the ended editor.");
            using ProfileLease lease = ProfileLease.Acquire(profile);
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                pending.TrySetResult(Array.Empty<Avalonia.Platform.Storage.IStorageFolder>());
                if (!closed) { window.Close(); await Program.WaitUntilAsync(() => closed); }
                Directory.Delete(profile, true);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SettingsPageChecks: " + exception));
        }
    }

    private static void SeedProfile(string profile)
    {
        Config config = Config.LoadConfig(profile);
        config.DownloadPath = Path.Combine(profile, "downloads");
        config.SaveConfig();
    }

    private static async Task RequireErrorVisibleAsync(SettingsEditor editor, string? fieldName = null)
    {
        // Validation reveals the offending field; storage failures reveal the summary.
        // Do not scroll the page in the assertion: this verifies the product's reveal.
        TextBlock error = editor.FindControl<TextBlock>(fieldName == null ? "SettingsError" : fieldName + "Error")!;
        NumericUpDown? field = fieldName == null ? null : editor.FindControl<NumericUpDown>(fieldName)!;
        ScrollViewer scroll = editor.FindControl<ScrollViewer>("SettingsScrollViewer")!;
        await Program.WaitUntilAsync(() =>
        {
            Point? origin = error.TranslatePoint(new Point(0, 0), scroll);
            return error.IsEffectivelyVisible && error.Bounds.Height > 0 && origin.HasValue
                && (field == null || ((field.IsFocused || field.IsKeyboardFocusWithin)
                    && Avalonia.Automation.AutomationProperties.GetHelpText(field) == error.Text))
                && origin.Value.Y >= -1 && origin.Value.Y + error.Bounds.Height <= scroll.Bounds.Height + 1;
        });
    }

    private static void Navigate(MainWindow window, bool settings) => Click(window.FindControl<Button>(settings ? "SettingsNavigationButton" : "DownloadsNavigationButton")!);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class GateStore : IAdmittedSessionStore
    {
        private readonly SessionStore _inner;
        private TaskCompletionSource? _pending;
        public int Calls { get; private set; }
        internal GateStore(SessionStore inner) => _inner = inner;
        internal TaskCompletionSource Arm() => _pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SessionLoadResult> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);
        public async Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            Calls++;
            TaskCompletionSource? pending = _pending;
            _pending = null;
            if (pending != null) await pending.Task.WaitAsync(cancellationToken);
            await _inner.SaveAsync(snapshot, cancellationToken);
        }
        // Production saves under the command's admission; forward it so shutdown can finish an accepted commit.
        public async Task SaveAdmittedAsync(SessionSnapshot snapshot, ProfileAdmissionToken admission, CancellationToken cancellationToken = default)
        {
            Calls++;
            TaskCompletionSource? pending = _pending;
            _pending = null;
            if (pending != null) await pending.Task.WaitAsync(cancellationToken);
            await _inner.SaveAdmittedAsync(snapshot, admission, cancellationToken);
        }
    }
}
