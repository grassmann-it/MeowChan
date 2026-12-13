using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// INT-R10 native acceptance for the grouped Settings UX:
/// 1) Progressive disclosure for technical Expanders (collapsed in Barebones/Simple, open in Advanced);
/// 2) All 11 per-group draft reset buttons exist, carry accessible names and tooltips;
/// 3) Per-group draft resets (Downloads performance and Storage &amp; limits › Background, tray &amp; pacing)
///    restore only their own group without clobbering sibling drafts or writing settings.json;
/// 4) Editing a technical field keeps its expander open (R6) and Settings search expands collapsed technical groups (EN/DE).
/// </summary>
internal static class SettingsGroupsResetChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        Config initial = Config.LoadConfig();
        string originalMode = initial.WorkspaceMode;
        string originalLanguage = Texts.Language;
        string settingsFile = Path.Combine(Config.GetConfigDirectory(), "settings.json");
        SettingsEditor editor = window.SettingsEditor;

        try
        {
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Settings);
            await Program.WaitUntilAsync(() => editor.IsEffectivelyVisible && editor.Bounds.Width > 0);
            Texts.SetLanguage("en");
            await SmokeDispatcher.SettleAsync();

            // 1. Every registered per-group reset button exists and has a non-empty accessible name and tooltip.
            Require(SettingsEditor.GroupResetButtonNames.Length == 12,
                $"Expected 12 per-group reset buttons, found {SettingsEditor.GroupResetButtonNames.Length}.");
            foreach (string buttonName in SettingsEditor.GroupResetButtonNames)
            {
                Button button = editor.FindControl<Button>(buttonName)
                    ?? throw new InvalidOperationException("Missing settings group reset button: " + buttonName);
                Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)),
                    "Group reset button lost its accessible name: " + buttonName);
                Require(!string.IsNullOrWhiteSpace(ToolTip.GetTip(button)?.ToString()),
                    "Group reset button lost its tooltip: " + buttonName);
            }

            Expander downloadsPerf = editor.FindControl<Expander>("SettingsDownloadsPerformanceGroup")!;
            Expander backgroundPolicy = editor.FindControl<Expander>("SettingsBackgroundPolicyGroup")!;

            // 2. Progressive disclosure across Barebones / Simple / Advanced.
            await PresentationChecks.SwitchModeAsync(window, "Barebones");
            await SmokeDispatcher.SettleAsync();
            Require(!downloadsPerf.IsExpanded && !backgroundPolicy.IsExpanded,
                "Technical settings groups did not start collapsed in Barebones.");

            await PresentationChecks.SwitchModeAsync(window, "Simple");
            await SmokeDispatcher.SettleAsync();
            Require(!downloadsPerf.IsExpanded && !backgroundPolicy.IsExpanded,
                "Technical settings groups did not stay collapsed in Simple.");

            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            await SmokeDispatcher.SettleAsync();
            Require(downloadsPerf.IsExpanded && backgroundPolicy.IsExpanded,
                "Technical settings groups did not open automatically in Advanced.");

            await PresentationChecks.SwitchModeAsync(window, "Simple");
            await SmokeDispatcher.SettleAsync();
            Require(!downloadsPerf.IsExpanded && !backgroundPolicy.IsExpanded,
                "Returning from Advanced to Simple left clean technical groups open.");

            // 3. Per-group reset in Downloads › Advanced: storage & performance (draft-only, sibling fields untouched).
            await SettingsSectionChecks.OpenAsync(editor, "settings.downloads");
            string fileBeforeResets = File.ReadAllText(settingsFile);
            string untouchedPath = Path.Combine(Config.GetConfigDirectory(), "untouched-group-reset-path");
            editor.DownloadPath = untouchedPath;

            downloadsPerf.IsExpanded = true;
            window.UpdateLayout();
            NumericUpDown hoursInput = editor.FindControl<NumericUpDown>("CompletedMediaVerificationHoursInput")!;
            NumericUpDown rateInput = editor.FindControl<NumericUpDown>("CompletedMediaVerificationsPerMinuteInput")!;
            hoursInput.Value = 24;
            rateInput.Value = 120;
            await SmokeDispatcher.SettleAsync(2);

            // R6: a modified technical group remains open even when Simple is reapplied.
            editor.ApplyWorkView(MeowChan.Desktop.WorkViews.WorkView.Simple, viewChanged: true);
            await SmokeDispatcher.SettleAsync();
            Require(downloadsPerf.IsExpanded,
                "Modified Downloads performance group collapsed instead of staying open under R6.");

            Button downloadsPerfReset = editor.FindControl<Button>("DownloadsPerformanceGroupResetButton")!;
            await ConfirmGroupResetAsync(editor, downloadsPerfReset);
            await SmokeDispatcher.SettleAsync();

            Require(hoursInput.Value == 72m && rateInput.Value == 60m,
                $"Downloads performance group reset did not restore defaults (72h, 60/min): hours={hoursInput.Value}, rate={rateInput.Value}.");
            Require(editor.DownloadPath == untouchedPath,
                $"Downloads performance group reset clobbered DownloadPath: '{editor.DownloadPath}'.");
            Require(editor.FindControl<TextBlock>("SettingsFooterStatusText")!.Text == Texts.T("settings.reset.done"),
                "Downloads performance group reset did not display the confirmation by Save.");
            Require(File.ReadAllText(settingsFile) == fileBeforeResets,
                "Downloads performance group reset wrote settings.json instead of remaining draft-only.");
            Program.CaptureWindow(window, "smoke-settings-downloads-group-reset.png");

            // 4. Per-group reset in Storage & limits › Advanced: background, tray & pacing.
            await SettingsSectionChecks.OpenAsync(editor, "settings.worker-budgets");
            backgroundPolicy.IsExpanded = true;
            window.UpdateLayout();

            NumericUpDown untouchedCache = editor.FindControl<NumericUpDown>("MediaIndexCacheMiBInput")!;
            decimal untouchedCacheValue = untouchedCache.Value == 128m ? 192m : 128m;
            untouchedCache.Value = untouchedCacheValue;

            ToggleSwitch quietTray = editor.GetLogicalDescendants().OfType<ToggleSwitch>()
                .Single(control => control.Name == "BackgroundProfileEnabledInput");
            NumericUpDown readBudget = editor.GetLogicalDescendants().OfType<NumericUpDown>()
                .Single(control => control.Name == "CompletedMediaVerificationReadMiBPerMinuteInput");
            quietTray.IsChecked = true;
            readBudget.Value = 128;
            await SmokeDispatcher.SettleAsync(2);

            Button bgReset = editor.FindControl<Button>("LimitsBackgroundPolicyGroupResetButton")!;
            await ConfirmGroupResetAsync(editor, bgReset);
            await SmokeDispatcher.SettleAsync();

            Require(quietTray.IsChecked == false && readBudget.Value == Config.CompletedMediaVerificationReadMiBPerMinuteDefault,
                $"Background policy group reset did not restore defaults: quietTray={quietTray.IsChecked}, readBudget={readBudget.Value}.");
            Require(untouchedCache.Value == untouchedCacheValue,
                $"Background policy group reset clobbered unrelated MediaIndexCacheMiBInput: actual={untouchedCache.Value}, expected={untouchedCacheValue}.");
            Require(File.ReadAllText(settingsFile) == fileBeforeResets,
                "Background policy group reset wrote settings.json instead of remaining draft-only.");

            // 5. Discard draft cleanly, then verify Settings search opens collapsed technical groups in EN and DE.
            SmokeActionClick.Execute(editor.FindControl<Button>("CancelSettingsButton")!);
            await SmokeDispatcher.SettleAsync(2);
            editor.ApplyWorkView(MeowChan.Desktop.WorkViews.WorkView.Simple, viewChanged: true);
            await SmokeDispatcher.SettleAsync();
            Require(!downloadsPerf.IsExpanded && !backgroundPolicy.IsExpanded,
                "Discarding drafts did not let technical groups collapse in Simple.");

            foreach ((string language, string query) in new[] { ("en", "Verification receipt validity"), ("de", "Gültigkeit von Prüfquittungen") })
            {
                Texts.SetLanguage(language);
                editor.ApplyWorkView(MeowChan.Desktop.WorkViews.WorkView.Simple, viewChanged: true);
                editor.InvalidateSearchIndex();
                await SmokeDispatcher.SettleAsync();
                Require(!downloadsPerf.IsExpanded, $"Downloads performance group was already open before {language} search.");

                var jump = editor.ProbeSearchJump(query);
                Require(jump is { CategoryId: "settings.downloads", AllOpen: true } && downloadsPerf.IsExpanded,
                    $"Settings search '{query}' ({language}) did not jump into Downloads and open its collapsed performance group: {jump}.");
                await Program.WaitUntilAsync(() => hoursInput.IsKeyboardFocusWithin,
                    () => $"Search '{query}' opened Downloads without focusing the verification field.");
                Require(hoursInput.IsEffectivelyVisible, $"Search '{query}' focused a hidden field.");
                editor.EndSearchVisit();
            }

            Console.WriteLine("SMOKE settings groups reset: progressive disclosure (B/S/A), 12 group reset buttons, isolated draft resets and search into collapsed technical groups passed.");
        }
        finally
        {
            editor.EndSearchVisit();
            SmokeActionClick.Execute(editor.FindControl<Button>("CancelSettingsButton")!);
            Texts.SetLanguage(originalLanguage);
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
            await PresentationChecks.SwitchModeAsync(window, originalMode);
        }
    }

    private static async Task ConfirmGroupResetAsync(SettingsEditor editor, Button resetButton)
    {
        resetButton.BringIntoView();
        await SmokeDispatcher.SettleAsync();
        resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FieldInfo field = typeof(SettingsEditor).GetField("_resetConfirmation", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SettingsEditor._resetConfirmation field not found.");
        await Program.WaitUntilAsync(() => field.GetValue(editor) is Flyout { IsOpen: true });
        Flyout flyout = (Flyout)field.GetValue(editor)!;
        Control content = flyout.Content as Control
            ?? throw new InvalidOperationException("Reset confirmation flyout has no Control content.");
        Button confirm = content.GetLogicalDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == "settings.reset.confirm");
        confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => !flyout.IsOpen);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
