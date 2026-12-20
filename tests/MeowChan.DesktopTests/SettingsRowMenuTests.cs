using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

/// <summary>The context menu of a settings row: reset to default and copy the id, and what each says when it cannot be done.</summary>
[Collection("Localization")]
public sealed class SettingsRowMenuTests : IDisposable
{
    public SettingsRowMenuTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static ContextMenuModel Model(SettingsRowMenu.ResetState state, string? id = "RecheckTimer", List<string>? log = null) =>
        SettingsRowMenu.Compose("Recheck timer", id, state, () => log?.Add("reset"), () => log?.Add("copy")).ToModel();

    [Fact]
    public void ADifferingValueCanBeResetAndTheIdCopied()
    {
        List<string> log = [];
        ContextMenuModel model = Model(SettingsRowMenu.ResetState.Resettable, log: log);
        Assert.Equal(new[] { "settings.reset-default", "settings.copy-id" }, model.Entries.Select(entry => entry.CommandId));
        Assert.Equal(new[] { "Reset setting", "Copy setting id" }, model.Entries.Select(entry => entry.Label));
        Assert.All(model.Entries, entry => { Assert.True(entry.Available); Assert.Null(entry.Reason); });
        Assert.All(model.Entries, entry => Assert.True(CommandCatalog.TryGet(entry.CommandId!, out _)));
        foreach (ContextMenuEntry entry in model.Entries) entry.Invoke!();
        Assert.Equal(new[] { "reset", "copy" }, log);
    }

    [Fact]
    public void AValueAtItsDefaultAndASettingWithoutOneSayWhyTheResetIsOff()
    {
        ContextMenuEntry atDefault = Model(SettingsRowMenu.ResetState.AtDefault).Entries.First();
        Assert.False(atDefault.Available);
        Assert.Equal("The setting already has its default value.", atDefault.Reason);
        ContextMenuEntry none = Model(SettingsRowMenu.ResetState.NoDefault).Entries.First();
        Assert.False(none.Available);
        Assert.Equal("No default is known for this setting.", none.Reason);
        // Copying the id does not depend on the default.
        Assert.True(Model(SettingsRowMenu.ResetState.NoDefault).Entries.Last().Available);
    }

    [Fact]
    public void ARowWithoutAnIdCannotCopyIt()
    {
        ContextMenuEntry copy = Model(SettingsRowMenu.ResetState.Resettable, id: null).Entries.Last();
        Assert.False(copy.Available);
        Assert.False(string.IsNullOrEmpty(copy.Reason));
    }

    [Fact]
    public void RowCompositionDisablesResetWhenTheEditorIsUnavailable() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using SettingsEditor editor = new(new Config { RecheckTimer = 125 }) { IsAvailable = false };
        Control input = editor.FindControl<Control>("RecheckTimerInput")!;

        ContextMenuEntry reset = ResetEntry(editor, input);
        Assert.False(reset.Available);
        Assert.Equal(Texts.T("feedback.working"), reset.Reason);
        Assert.Equal(125m, editor.RecheckTimer);
    });

    [Theory]
    [InlineData("WideSidebarAutoOpenInput")]
    [InlineData("WideSidebarThresholdInput")]
    public void ResettingWideOpeningClearsDirectChoicesOnlyOnSave(string id) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new()
        {
            DownloadPath = profile.Path, ReaderMediaSidebarClosedWide = true, TaggingPagePanelClosedWide = true,
            MediaLayout = (MediaPageLayout.Standard with { PanelClosedWide = new(true, false, false) }).Format()
        };
        Config? saved = null;
        using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        Window window = new() { Content = editor, Width = 1100, Height = 850 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            var inputs = editor.GetLogicalDescendants().OfType<Control>().ToArray();
            ToggleSwitch toggle = Assert.Single(inputs.OfType<ToggleSwitch>(), c => c.Name == "WideSidebarAutoOpenInput");
            NumericUpDown width = Assert.Single(inputs.OfType<NumericUpDown>(), c => c.Name == "WideSidebarThresholdInput");
            Assert.True(toggle.IsChecked);
            Assert.Equal(1600m, width.Value);
            Assert.Equal(1200m, width.Minimum);
            Assert.Equal(3840m, width.Maximum);
            toggle.IsChecked = false;
            toggle.IsChecked = true;
            Control input = id == toggle.Name ? toggle : width;
            ContextMenuEntry reset = ResetEntry(editor, input);
            Assert.True(reset.Available, reset.Reason);
            reset.Invoke!();
            AssertAtDefault(editor, input);
            Assert.True(editor.HasUnsavedChanges);
            Assert.True(config.HasWideSidebarChoices);
            Assert.Null(saved);
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => !editor.IsBusy, "wide sidebar settings save");
            Assert.False(editor.HasError, editor.ErrorMessage);
            Config draft = Assert.IsType<Config>(saved);
            Assert.True(draft.WideSidebarResetRequested);
            Assert.False(draft.HasWideSidebarChoices);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("HeaderTaglineInput")]
    [InlineData("WorkViewSwitchNoticeSecondsInput")]
    public void RealRowResetUsesTheSameDefaultAsItsSection(string inputName) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new() { DownloadPath = profile.Path, HeaderTagline = TaglinePicker.ModeOff, WorkViewSwitchNoticeSeconds = 20 };
        Config defaults = new();
        Config? saved = null;
        using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            var tagline = editor.FindControl<ComboBox>("HeaderTaglineInput")!;
            var notice = editor.FindControl<NumericUpDown>("WorkViewSwitchNoticeSecondsInput")!;
            bool resetsTagline = inputName == tagline.Name;
            Control input = resetsTagline ? tagline : notice;
            Assert.True(editor.RevealSetting(resetsTagline ? nameof(Config.HeaderTagline) : nameof(Config.WorkViewSwitchNoticeSeconds)));
            ContextGestures.Settle(window);
            Assert.True(input.IsEffectivelyVisible && input.IsAttachedToVisualTree());
            ContextMenuEntry reset = ResetEntry(editor, input);
            Assert.True(reset.Available, reset.Reason);
            Assert.Null(reset.Reason);
            reset.Invoke!();
            AssertAtDefault(editor, input);

            if (resetsTagline)
            {
                Assert.Equal(defaults.HeaderTagline, editor.SelectedHeaderTagline?.Value);
                Assert.Same(editor.SelectedHeaderTagline, tagline.SelectedItem);
                Assert.Equal(20m, notice.Value);
                tagline.SelectedItem = editor.HeaderTaglineChoices.Single(choice => choice.Value == TaglinePicker.ModeOff);
                editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
                Assert.Equal(defaults.HeaderTagline, editor.SelectedHeaderTagline?.Value);
            }
            else
            {
                Assert.Equal((decimal)defaults.WorkViewSwitchNoticeSeconds, notice.Value);
                Assert.Equal(TaglinePicker.ModeOff, editor.SelectedHeaderTagline?.Value);
                notice.Value = 20;
                editor.ResetDraft(SettingsEditor.SettingsResetScope.Notifications);
                Assert.Equal((decimal)defaults.WorkViewSwitchNoticeSeconds, notice.Value);
            }
            AssertAtDefault(editor, input);
            Assert.Null(saved);
            Assert.Equal(TaglinePicker.ModeOff, config.HeaderTagline);
            Assert.Equal(20, config.WorkViewSwitchNoticeSeconds);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void InvalidRecheckDraftRemainsOnCancelAndRowResetClearsItsError() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        using TempDirectory profile = new();
        Config? saved = null;
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }, candidate => { saved = candidate; return Task.CompletedTask; })
        { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            var input = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            var fieldError = editor.FindControl<TextBlock>("RecheckTimerInputError")!;
            const string group = "settings.group.downloads-more";
            Assert.True(editor.RevealSetting(nameof(Config.RecheckTimer)));
            ContextGestures.Settle(window);
            Assert.True(input.IsEffectivelyVisible && input.IsAttachedToVisualTree());
            string defaultText = Assert.IsType<string>(input.Text);
            string defaultHelp = editor.RecheckTimerHelp;
            Assert.Equal(60m, input.Value);
            AssertAtDefault(editor, input);

            input.Text = "abc";
            Assert.Equal(60m, input.Value);
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            Assert.True(fieldError.IsEffectivelyVisible);
            Assert.Equal(fieldError.Text, editor.RecheckTimerHelp);
            Assert.True(editor.GroupStates().Single(state => state.Id == group).HasError);

            Button downloadsReset = SidePanelDesignTests.ById<Button>(editor, "DownloadsSectionMenuButton");
            ContextGestures.Click(downloadsReset);
            Control sectionMenu = PopupContentAssertions.Opened<ContextMenu>(window, downloadsReset);
            MenuItem resetDownloads = SidePanelDesignTests.ById<MenuItem>(sectionMenu, "settings.reset.downloads");
            ContextGestures.ClickMenuItem(resetDownloads, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(sectionMenu)));
            Control confirmation = PopupContentAssertions.Opened<FlyoutPresenter>(window, downloadsReset);
            Button cancel = SidePanelDesignTests.ById<Button>(confirmation, "settings.reset.cancel");
            ContextGestures.Click(cancel);
            ContextGestures.Settle(window);
            Assert.DoesNotContain(window.OpenedPopups, popup => ReferenceEquals(popup.Child, confirmation));
            Assert.False(cancel.IsAttachedToVisualTree() && cancel.IsEffectivelyVisible);
            Assert.Equal("abc", input.Text);
            Assert.Equal(60m, input.Value);
            Assert.True(fieldError.IsVisible);
            Assert.Equal(fieldError.Text, editor.RecheckTimerHelp);
            Assert.Null(saved);

            ContextMenuEntry reset = ResetEntry(editor, input);
            Assert.True(reset.Available, reset.Reason);
            Assert.Null(reset.Reason);
            input.BringIntoView();
            TextBox draft = Assert.Single(input.GetVisualDescendants().OfType<TextBox>(), text => text.Name == "PART_TextBox");
            ContextGestures.ShiftF10(draft);
            var row = editor.FindSettingRow(draft)!.Value.Element;
            Control rowMenu = PopupContentAssertions.Opened<ContextMenu>(window, row);
            MenuItem resetRow = SidePanelDesignTests.ById<MenuItem>(rowMenu, SettingsRowMenu.Reset);
            ContextGestures.ClickMenuItem(resetRow, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(rowMenu)));
            ContextGestures.Settle(window);
            Assert.Equal(defaultText, input.Text);
            Assert.Equal(60m, input.Value);
            Assert.False(fieldError.IsVisible);
            Assert.Equal(defaultHelp, editor.RecheckTimerHelp);
            Assert.False(editor.GroupStates().Single(state => state.Id == group).HasError);
            AssertAtDefault(editor, input);
            TextBlock status = editor.FindControl<TextBlock>("SettingsFooterStatusText")!;
            Assert.True(status.IsVisible);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
            Assert.Equal(Texts.T("settings.reset.done"), status.Text);
            Assert.Equal(status.Text, editor.StatusMessage);
            Assert.Null(saved);
        }
        finally { window.Close(); }
    });

    private static ContextMenuEntry ResetEntry(SettingsEditor editor, Control input) =>
        Assert.Single(editor.ComposeRowMenu(input)!.ToModel().Entries, entry => entry.CommandId == SettingsRowMenu.Reset);

    private static void AssertAtDefault(SettingsEditor editor, Control input)
    {
        ContextMenuEntry reset = ResetEntry(editor, input);
        Assert.False(reset.Available);
        Assert.Equal(Texts.T("ctxmenu.setting.atDefault"), reset.Reason);
    }
}
