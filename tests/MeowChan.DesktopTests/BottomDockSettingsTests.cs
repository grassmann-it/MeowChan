using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

/// <summary>
/// BD-02: the three limits of the bottom dock on the settings page (Interface). The fields show the saved values between the
/// ranges of the Config constants, a value outside its range (or a default height below the minimum) blocks the save with a
/// message at its field, a save changes the limits and leaves what a view remembers about its dock alone, and reset, the row
/// menu, the search and a language switch behave as for every other setting.
/// </summary>
[Collection("Localization")]
public sealed class BottomDockSettingsTests : IDisposable
{
    public BottomDockSettingsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly string[] Keys =
    [
        "settings.bottomDock.defaultHeight", "settings.bottomDock.defaultHeightHint",
        "settings.bottomDock.minHeight", "settings.bottomDock.minHeightHint",
        "settings.bottomDock.maxHeightPercent", "settings.bottomDock.maxHeightPercentHint",
        "settings.bottomDock.defaultBelowMinimum"
    ];

    private static readonly string[] Settings = ["BottomDockDefaultHeight", "BottomDockMinHeight", "BottomDockMaxHeightPercent"];

    private static T Find<T>(SettingsEditor editor, string name) where T : Control =>
        editor.FindControl<T>(name) ?? throw new InvalidOperationException("The settings page has no " + name + ".");

    /// <summary>The real editor in a window, as the person sees it: the Interface page, every group collapsed as the view says.</summary>
    private static (SettingsEditor Editor, Window Window) Open(Config config, Action<Config> onCandidate)
    {
        SettingsEditor editor = new(config, candidate => { onCandidate(candidate); return Task.CompletedTask; }) { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        ContextGestures.Settle(window);
        return (editor, window);
    }

    [Fact]
    public void TheFieldsShowTheSavedLimitsAndRejectValuesOutsideTheirRange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new()
        {
            WorkspaceMode = "Advanced",
            DownloadPath = profile.Path,
            BottomDockDefaultHeight = 320, BottomDockMinHeight = 140, BottomDockMaxHeightPercent = 60
        };
        Config? saved = null;
        (SettingsEditor editor, Window window) = Open(config, candidate => saved = candidate.Clone());
        try
        {
            NumericUpDown defaultHeight = Find<NumericUpDown>(editor, "BottomDockDefaultHeightInput");
            NumericUpDown minHeight = Find<NumericUpDown>(editor, "BottomDockMinHeightInput");
            NumericUpDown maxHeight = Find<NumericUpDown>(editor, "BottomDockMaxHeightPercentInput");
            TextBlock defaultError = Find<TextBlock>(editor, "BottomDockDefaultHeightInputError");
            TextBlock minError = Find<TextBlock>(editor, "BottomDockMinHeightInputError");
            TextBlock maxError = Find<TextBlock>(editor, "BottomDockMaxHeightPercentInputError");
            Button save = Find<Button>(editor, "SaveSettingsButton");

            // Default / minimum / maximum of the brief, as the Config constants hold them.
            Assert.Equal((160m, (decimal?)320m, 600m), (defaultHeight.Minimum, defaultHeight.Value, defaultHeight.Maximum));
            Assert.Equal((96m, (decimal?)140m, 240m), (minHeight.Minimum, minHeight.Value, minHeight.Maximum));
            Assert.Equal((40m, (decimal?)60m, 85m), (maxHeight.Minimum, maxHeight.Value, maxHeight.Maximum));
            foreach ((NumericUpDown input, string label, string hint) in new[]
                {
                    (defaultHeight, editor.BottomDockDefaultHeightLabel, editor.BottomDockDefaultHeightHint),
                    (minHeight, editor.BottomDockMinHeightLabel, editor.BottomDockMinHeightHint),
                    (maxHeight, editor.BottomDockMaxHeightPercentLabel, editor.BottomDockMaxHeightPercentHint)
                })
            {
                Assert.Equal(label, AutomationProperties.GetName(input));
                Assert.Equal(hint, AutomationProperties.GetHelpText(input));
                Assert.Equal(hint, Assert.IsType<TextBlock>(ToolTip.GetTip(input)).Text);
                Assert.Contains(input.Name!, editor.ResettableInputNames);
            }

            // Below the smallest height: the field says so, and nothing is saved.
            defaultHeight.Text = "100";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.HasError, "A default height below 160 must block the save.");
            Assert.True(defaultError.IsVisible);
            Assert.Equal(Texts.T("settings.fieldInteger", editor.BottomDockDefaultHeightLabel, 160, 600), defaultError.Text);
            Assert.Null(saved);

            editor.CancelChanges();
            Assert.Equal(((decimal?)320m, (decimal?)140m, (decimal?)60m), (defaultHeight.Value, minHeight.Value, maxHeight.Value));
            Assert.False(editor.HasError);
            Assert.False(defaultError.IsVisible);

            // The default height is reachable (Enter, a double-click on the grip, a new profile): below the minimum it is refused at its own field.
            defaultHeight.Value = 200;
            minHeight.Value = 240;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.HasError, editor.ErrorMessage);
            Assert.True(defaultError.IsVisible);
            Assert.False(minError.IsVisible);
            Assert.False(maxError.IsVisible);
            Assert.Equal(Texts.T("settings.bottomDock.defaultBelowMinimum", 200m, 240m), defaultError.Text);
            Assert.Equal(Texts.T("settings.bottomDock.defaultBelowMinimum", 200m, 240m), editor.BottomDockDefaultHeightHelp);
            Assert.Null(saved);

            // The limits are settings. What the view remembers about its dock is not, and the save leaves it alone.
            config.SetBottomDockState(BottomDockViewKind.Downloads, new BottomDockViewState(DockMode.Pinned, 350, "posts"));
            defaultHeight.Value = 400;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => saved != null, "valid bottom dock limits are saved");
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal((400, 240, 60), (saved!.BottomDockDefaultHeight, saved.BottomDockMinHeight, saved.BottomDockMaxHeightPercent));
            Assert.Equal((400, 240, 60), (config.BottomDockDefaultHeight, config.BottomDockMinHeight, config.BottomDockMaxHeightPercent));
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 350, "posts"), config.GetBottomDockState(BottomDockViewKind.Downloads));
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 350, "posts"), saved.GetBottomDockState(BottomDockViewKind.Downloads));
            Assert.False(defaultError.IsVisible);
            Assert.Equal(editor.BottomDockDefaultHeightHint, AutomationProperties.GetHelpText(defaultHeight));

            // The Interface reset puts the defaults into the draft; the row menu resets its own field only.
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal(((decimal?)280m, (decimal?)120m, (decimal?)70m), (defaultHeight.Value, minHeight.Value, maxHeight.Value));
            Assert.Equal(((decimal?)280m, (decimal?)120m, (decimal?)70m), (editor.BottomDockDefaultHeight, editor.BottomDockMinHeight, editor.BottomDockMaxHeightPercent));

            defaultHeight.Value = 500;
            minHeight.Value = 110;
            ContextMenuEntry reset = Assert.Single(editor.ComposeRowMenu(defaultHeight)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            Assert.True(reset.Available, reset.Reason);
            reset.Invoke!();
            Assert.Equal(((decimal?)280m, (decimal?)110m), (defaultHeight.Value, minHeight.Value));
            Assert.True(editor.HasUnsavedChanges);
            Assert.False(Assert.Single(editor.ComposeRowMenu(defaultHeight)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset).Available);
        }
        finally { window.Close(); editor.Dispose(); }
    });

    [Fact]
    public void BottomDockTextsFollowTheLanguageAndNameTheLimitsInEveryBundledLanguage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        (SettingsEditor editor, Window window) = Open(new Config { DownloadPath = profile.Path }, _ => { });
        try
        {
            Assert.True(editor.RevealSetting("BottomDockDefaultHeight"));
            ContextGestures.Settle(window);
            TextBlock heading = Find<TextBlock>(editor, "BottomDockHeading");
            TextBlock label = Find<TextBlock>(editor, "BottomDockDefaultHeightFieldLabel");
            TextBlock hint = Assert.Single(((StackPanel)label.Parent!).Children.OfType<TextBlock>(), text => text != label);
            NumericUpDown defaultHeight = Find<NumericUpDown>(editor, "BottomDockDefaultHeightInput");

            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                ContextGestures.Settle(window);
                foreach (string key in Keys)
                    Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), code + ": " + key);
                Assert.Equal(Texts.T("bottomDock.name"), heading.Text);
                Assert.Equal(Texts.T("settings.bottomDock.defaultHeight"), label.Text);
                Assert.Equal(Texts.T("settings.bottomDock.defaultHeightHint", 280, 160, 600), hint.Text);
                Assert.Equal(Texts.T("settings.bottomDock.defaultHeight"), AutomationProperties.GetName(defaultHeight));
                Assert.Equal(Texts.T("settings.bottomDock.defaultHeightHint", 280, 160, 600), AutomationProperties.GetHelpText(defaultHeight));
                // Every hint names its default and its range.
                Assert.Matches(@"\b280\b.*\b160\b.*\b600\b", Texts.T("settings.bottomDock.defaultHeightHint", 280, 160, 600));
                Assert.Matches(@"\b120\b.*\b96\b.*\b240\b", Texts.T("settings.bottomDock.minHeightHint", 120, 96, 240));
                Assert.Matches(@"\b70\b.*\b40\b.*\b85\b", Texts.T("settings.bottomDock.maxHeightPercentHint", 70, 40, 85));
            }

            // The search knows the three settings under every language and reaches them inside their group.
            Texts.SetLanguage("de");
            ContextGestures.Settle(window);
            foreach (string id in Settings)
                Assert.True(editor.HasSetting(id), id);
        }
        finally { window.Close(); editor.Dispose(); }
    });

    [Fact]
    public void TheMessageAboutADefaultBelowTheMinimumFollowsTheLanguage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config? saved = null;
        (SettingsEditor editor, Window window) = Open(new Config { WorkspaceMode = "Advanced", DownloadPath = profile.Path },
            candidate => saved = candidate.Clone());
        try
        {
            NumericUpDown defaultHeight = Find<NumericUpDown>(editor, "BottomDockDefaultHeightInput");
            Find<NumericUpDown>(editor, "BottomDockMinHeightInput").Value = 240;
            defaultHeight.Value = 200;
            Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TextBlock error = Find<TextBlock>(editor, "BottomDockDefaultHeightInputError");
            Assert.True(error.IsVisible);

            Texts.SetLanguage("de");
            ContextGestures.Settle(window);
            Assert.StartsWith("Die Standardhöhe (200)", error.Text);
            Assert.Equal(Texts.T("settings.bottomDock.defaultBelowMinimum", 200m, 240m), editor.BottomDockDefaultHeightHelp);

            Texts.SetLanguage("fr");
            ContextGestures.Settle(window);
            Assert.StartsWith("La hauteur par défaut (200)", error.Text);
            Assert.Null(saved);
        }
        finally { window.Close(); editor.Dispose(); }
    });

    [Fact]
    public void TheSearchFindsTheBottomDockLimitsAndOpensTheirGroup() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        // Barebones keeps the group of these settings collapsed until something asks for it.
        (SettingsEditor editor, Window window) = Open(new Config { WorkspaceMode = "Barebones", DownloadPath = profile.Path }, _ => { });
        try
        {
            foreach (string id in Settings)
                Assert.True(editor.HasSetting(id), id);
            SettingsEditor.GroupState group = Assert.Single(editor.GroupStates(), state => state.Id == "settings.group.interface-more");
            Assert.False(group.Expanded);

            Assert.True(editor.RevealSetting("BottomDockMinHeight"));
            Assert.True(Assert.Single(editor.GroupStates(), state => state.Id == "settings.group.interface-more").Expanded);
            ContextGestures.Settle(window);
            Assert.True(Find<NumericUpDown>(editor, "BottomDockMinHeightInput").IsEffectivelyVisible);

            // The English words for the dock lead to one of the three limits, on the Interface page.
            (string Label, string CategoryId, int Groups, bool AllOpen)? hit = editor.ProbeSearchJump("bottom dock");
            Assert.NotNull(hit);
            Assert.Equal("settings.interface", hit.Value.CategoryId);
            Assert.Contains(hit.Value.Label, new[] { Texts.T("settings.bottomDock.defaultHeight"), Texts.T("settings.bottomDock.minHeight"), Texts.T("settings.bottomDock.maxHeightPercent") });
        }
        finally { window.Close(); editor.Dispose(); }
    });
}
