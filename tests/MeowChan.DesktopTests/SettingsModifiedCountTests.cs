using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsModifiedCountTests
{
    [Fact]
    public void CountFollowsCategoryAndConditionalRowsBeforeAndDuringFiltering() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
        {
            using SettingsEditor editor = new(new Config
            {
                AdaptiveRecheckEnabled = false,
                AdaptiveRecheckMinimumSeconds = 30, AdaptiveRecheckStartSeconds = 240, AdaptiveRecheckMaximumSeconds = 600,
                ClipboardUrlLimit = 50
            });
            ToggleButton toggle = editor.GetLogicalDescendants().OfType<ToggleButton>()
                .Single(control => control.Name == "SettingsModifiedOnlyToggle");
            Border start = editor.FindControl<NumericUpDown>("AdaptiveRecheckStartSecondsInput")!
                .FindLogicalAncestorOfType<Border>()!;
            string label = Texts.T("settings.modified.only");

            // The non-default switch counts once. Its three dependent intervals count only while shown.
            editor.SelectCategory("settings.downloads");
            Assert.Equal(label + " (1)", toggle.Content);
            toggle.IsChecked = true;
            Assert.False(start.IsVisible);
            editor.AdaptiveRecheckEnabled = true;
            Assert.True(start.IsVisible);
            Assert.Equal(label + " (3)", toggle.Content);
            editor.AdaptiveRecheckEnabled = false;
            Assert.False(start.IsVisible);
            Assert.Equal(label + " (1)", toggle.Content);

            editor.SelectCategory("settings.interface");
            Assert.Equal(label, toggle.Content);
            editor.SelectCategory("settings.workviews");
            Assert.False(toggle.IsVisible);
            editor.SelectCategory("settings.worker-budgets");
            Assert.True(toggle.IsVisible);
            Assert.Equal(label + " (1)", toggle.Content);
            toggle.IsChecked = false;
            editor.ClipboardUrlLimit = new Config().ClipboardUrlLimit;
            Assert.Equal(label, toggle.Content);
        });
}
