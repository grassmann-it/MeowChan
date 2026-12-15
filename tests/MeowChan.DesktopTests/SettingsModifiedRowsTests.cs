using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsModifiedRowsTests : IDisposable
{
    public SettingsModifiedRowsTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void ModifiedRowShowsIndicatorAndInlineResetRestoresDefault() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new() { RecheckTimer = 180 };
        Config defaults = new();
        using SettingsEditor editor = new(config) { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            editor.SelectCategory("settings.downloads");
            ContextGestures.Settle(window);

            Assert.Equal(1, editor.ModifiedSettingsCount);

            NumericUpDown recheckInput = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            NumericUpDown parallelInput = editor.FindControl<NumericUpDown>("ParallelDownloadsInput")!;
            Border recheckRow = EnclosingRow(recheckInput);
            Border parallelRow = EnclosingRow(parallelInput);

            Border recheckDot = FindDot(recheckRow);
            Assert.True(recheckDot.IsVisible);
            Assert.False(FindDot(parallelRow).IsVisible);
            Assert.False(FindReset(parallelInput).IsVisible);
            Assert.DoesNotContain(recheckRow.GetLogicalDescendants().OfType<TextBlock>(),
                text => text.Text == Texts.T("settings.modified.badge"));

            Button resetButton = FindReset(recheckInput);
            Assert.Equal("rotate-ccw", IconButtons.KeyOf(resetButton));
            Assert.Equal(Texts.T("settings.reset.section", editor.RecheckLabel), AutomationProperties.GetName(resetButton));
            Assert.Equal(Texts.T("settings.modified.resetTip", defaults.RecheckTimer), ToolTip.GetTip(resetButton));
            Assert.True(resetButton.IsEnabled);
            Assert.True(resetButton.IsVisible);
            Point resetStart = resetButton.TranslatePoint(default, recheckRow)!.Value;
            Point inputStart = recheckInput.TranslatePoint(default, recheckRow)!.Value;
            Assert.InRange(inputStart.X - resetStart.X - resetButton.Bounds.Width, 0, 8);
            Assert.InRange(resetStart.Y + resetButton.Bounds.Height / 2 - inputStart.Y - recheckInput.Bounds.Height / 2, -1, 1);

            // The marker and reset follow a live draft edit.
            ToggleSwitch autoplayInput = Assert.Single(editor.SettingsFormControls().OfType<ToggleSwitch>(),
                input => input.Name == "VideoAutoplayInput");
            Border autoplayDot = FindDot(EnclosingRow(autoplayInput));
            Assert.False(autoplayDot.IsVisible);
            editor.VideoAutoplay = !defaults.VideoAutoplay;
            Assert.True(autoplayDot.IsVisible);
            Assert.True(FindReset(autoplayInput).IsVisible);
            Assert.Equal(2, editor.ModifiedSettingsCount);
            editor.VideoAutoplay = defaults.VideoAutoplay;
            Assert.False(autoplayDot.IsVisible);
            Assert.False(FindReset(autoplayInput).IsVisible);
            Assert.Equal(1, editor.ModifiedSettingsCount);

            resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);

            Assert.Equal((decimal)defaults.RecheckTimer, editor.RecheckTimer);
            Assert.Equal((decimal)defaults.RecheckTimer, recheckInput.Value);
            Assert.False(recheckDot.IsVisible);
            Assert.False(resetButton.IsVisible);
            Assert.Equal(0, editor.ModifiedSettingsCount);
            Assert.Equal(180, config.RecheckTimer);
            TextBlock resetStatus = editor.FindControl<TextBlock>("SettingsFooterStatusText")!;
            Assert.True(resetStatus.IsVisible);
            Assert.Equal(Texts.T("settings.reset.done"), resetStatus.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ModifiedOnlyFilterHidesDefaultRowsRevealsCollapsedModifiedRowsAndRestoresOnTurnOff() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new() { ClipboardUrlLimit = 50 };
        Config defaults = new();
        using SettingsEditor editor = new(config) { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            editor.SelectCategory("settings.worker-budgets");
            ContextGestures.Settle(window);

            // Verify header alignment contract with SettingsModifiedOnlyToggle in column 1.
            Control searchHost = editor.FindControl<Control>("SettingsSearchHost")!;
            Control moreButton = editor.FindControl<Control>("SettingsMoreButton")!;
            Control settingsContent = editor.FindControl<Control>("SettingsContent")!;
            Point searchLeft = searchHost.TranslatePoint(new Point(0, 0), editor)!.Value;
            Point moreRight = moreButton.TranslatePoint(new Point(moreButton.Bounds.Width, 0), editor)!.Value;
            Point contentLeft = settingsContent.TranslatePoint(new Point(0, 0), editor)!.Value;
            Point contentRight = settingsContent.TranslatePoint(new Point(settingsContent.Bounds.Width, 0), editor)!.Value;
            Assert.True(searchHost.Bounds.Width > 0 && searchHost.Bounds.Left < moreButton.Bounds.Left);
            Assert.InRange(Math.Abs(searchLeft.X - contentLeft.X), 0, 1.5);
            Assert.InRange(Math.Abs(moreRight.X - contentRight.X), 0, 1.5);

            ToggleButton toggle = editor.GetLogicalDescendants().OfType<ToggleButton>()
                .Single(control => control.Name == "SettingsModifiedOnlyToggle");
            WorkspaceEmptyState emptyState = editor.GetLogicalDescendants().OfType<WorkspaceEmptyState>()
                .Single(control => control.Name == "SettingsModifiedEmpty");
            Expander limitsExpander = editor.FindControl<Expander>("SettingsLimitsGroup")!;
            NumericUpDown clipboardInput = editor.FindControl<NumericUpDown>("ClipboardUrlLimitInput")!;
            NumericUpDown reserveInput = editor.FindControl<NumericUpDown>("ReserveInput")!;
            NumericUpDown catalogInput = editor.FindControl<NumericUpDown>("BooruCatalogMiBInput")!;
            Border clipboardRow = EnclosingRow(clipboardInput);
            Border reserveRow = EnclosingRow(reserveInput);
            Border catalogRow = EnclosingRow(catalogInput);
            Grid catalogsHeader = editor.FindControl<TextBlock>("LimitsCatalogsHeading")!.FindLogicalAncestorOfType<Grid>()!;
            Grid listsHeader = editor.FindControl<TextBlock>("LimitsListsHeading")!.FindLogicalAncestorOfType<Grid>()!;

            Assert.False(limitsExpander.IsExpanded);
            Assert.True(reserveRow.IsVisible);
            Assert.False(emptyState.IsVisible);

            // Turn filter on: collapsed expander opens, modified row stays visible, default rows and empty group headings hide.
            limitsExpander.IsExpanded = false;
            Assert.False(limitsExpander.IsExpanded);
            toggle.IsChecked = true;
            ContextGestures.Settle(window);

            Assert.True(editor.IsModifiedFilterActive);
            Assert.True(limitsExpander.IsExpanded);
            Assert.True(limitsExpander.IsVisible);
            Assert.True(clipboardRow.IsVisible);
            Assert.True(clipboardInput.IsEffectivelyVisible);
            Assert.True(catalogsHeader.IsEffectivelyVisible);
            Assert.False(reserveRow.IsVisible);
            Assert.False(catalogRow.IsVisible);
            Assert.False(listsHeader.IsEffectivelyVisible);
            Assert.False(emptyState.IsVisible);

            // The filter alone opens a collapsed group for the saved, non-default value.
            toggle.IsChecked = false;
            ContextGestures.Settle(window);
            Assert.False(limitsExpander.IsExpanded);
            Assert.True(catalogRow.IsVisible);
            Assert.True(listsHeader.IsVisible);

            toggle.IsChecked = true;
            ContextGestures.Settle(window);
            Assert.True(limitsExpander.IsExpanded);

            // Reset the last modified setting in this view: quiet empty state appears.
            Button resetButton = FindReset(clipboardInput);
            resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);

            Assert.Equal((decimal)defaults.ClipboardUrlLimit, editor.ClipboardUrlLimit);
            Assert.Equal(0, editor.ModifiedSettingsCount);
            Assert.True(emptyState.IsVisible);
            Assert.Equal(Texts.T("settings.modified.empty"), emptyState.Sentence!.Text);
            Assert.False(limitsExpander.IsVisible);

            // The reset is now an unsaved edit relative to the loaded value, so the group stays open.
            toggle.IsChecked = false;
            ContextGestures.Settle(window);

            Assert.False(editor.IsModifiedFilterActive);
            Assert.False(emptyState.IsVisible);
            Assert.True(reserveRow.IsVisible);
            Assert.True(catalogRow.IsVisible);
            Assert.True(listsHeader.IsVisible);
            Assert.True(limitsExpander.IsVisible);
            Assert.True(limitsExpander.IsExpanded);
            Assert.Equal(50, config.ClipboardUrlLimit);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ModifiedOnlyFilterPreservesConditionalRowsAndRefreshesOnLanguageChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new() { RecheckTimer = 180, AdaptiveRecheckEnabled = false };
        using SettingsEditor editor = new(config) { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            editor.SelectCategory("settings.downloads");
            ContextGestures.Settle(window);

            ToggleButton toggle = editor.GetLogicalDescendants().OfType<ToggleButton>()
                .Single(control => control.Name == "SettingsModifiedOnlyToggle");
            WorkspaceEmptyState emptyState = editor.GetLogicalDescendants().OfType<WorkspaceEmptyState>()
                .Single(control => control.Name == "SettingsModifiedEmpty");
            Border recheckRow = EnclosingRow(editor.FindControl<NumericUpDown>("RecheckTimerInput")!);
            Border parallelRow = EnclosingRow(editor.FindControl<NumericUpDown>("ParallelDownloadsInput")!);
            Border conditionalRow = EnclosingRow(editor.FindControl<NumericUpDown>("AdaptiveRecheckStartSecondsInput")!);

            Assert.False(editor.AdaptiveRecheckEnabled);
            Assert.False(conditionalRow.IsVisible);

            toggle.IsChecked = true;
            ContextGestures.Settle(window);
            Assert.True(recheckRow.IsVisible);
            Assert.False(parallelRow.IsVisible);
            Assert.False(conditionalRow.IsVisible);

            // Switching language updates badge, reset button, toggle label, and empty-state copy.
            Texts.SetLanguage("de");
            ContextGestures.Settle(window);

            Assert.True(FindDot(recheckRow).IsVisible);
            Button resetButton = FindReset(editor.FindControl<NumericUpDown>("RecheckTimerInput")!);
            Assert.Equal("rotate-ccw", IconButtons.KeyOf(resetButton));
            Assert.Equal(Texts.T("settings.modified.resetTip", new Config().RecheckTimer), ToolTip.GetTip(resetButton));
            Assert.Equal(Texts.T("settings.reset.section", editor.RecheckLabel), AutomationProperties.GetName(resetButton));
            Assert.StartsWith(Texts.T("settings.modified.only"), toggle.Content as string, StringComparison.Ordinal);
            Assert.Equal(Texts.T("settings.modified.empty"), emptyState.Sentence!.Text);

            toggle.IsChecked = false;
            ContextGestures.Settle(window);
            Assert.True(parallelRow.IsVisible);
            Assert.False(conditionalRow.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AllModifiedKeysTranslatedAcrossTwelveLanguages()
    {
        string[] keys =
        [
            "settings.disclosure.more",
            "settings.disclosure.less",
            "settings.topic.mascotMode",
            "settings.modified.resetTip",
            "settings.modified.emptyValue",
            "settings.modified.on",
            "settings.modified.off",
            "settings.modified.only",
            "settings.modified.empty"
        ];

        List<string> checkedLanguages = ["en", "de"];
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english), "Missing EN key: " + key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german), "Missing DE key: " + key);
            Assert.False(string.IsNullOrWhiteSpace(english), key);
            Assert.False(string.IsNullOrWhiteSpace(german), key);
            Assert.NotEqual(english, german);
        }

        foreach (string code in Texts.BundledPackCodes())
        {
            checkedLanguages.Add(code);
            Texts.SetLanguage(code);
            Assert.Empty(Texts.Warnings);
            foreach (string key in keys)
            {
                string translated = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(translated), code + "/" + key);
                Assert.NotEqual(key, translated);
                Assert.NotEqual(BuiltInCatalog.English[key], translated);
            }
        }

        Assert.Equal(12, checkedLanguages.Count);
    }

    private static Border EnclosingRow(Control input) =>
        input.GetLogicalAncestors().OfType<Border>()
            .First(border => border.Classes.Contains(SettingsRowFactory.DividerClass));

    private static Border FindDot(Border row) =>
        Assert.Single(row.GetLogicalDescendants().OfType<Border>(), dot => dot.Name == "SettingModifiedDot");

    private static Button FindReset(Control input) =>
        Assert.Single(Assert.IsType<DockPanel>(input.Parent).Children.OfType<Border>().Select(border => border.Child).OfType<Button>(),
            button => button.Name == "SettingModifiedResetButton");
}
