using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsBrowserLinkTests
{
    [Fact]
    public void AddValidateSaveAndRemoveInTheProfileDraft() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using TempDirectory folder = new();
        Config live = new() { DownloadPath = folder.Path, CustomSchemeCount = 1 };
        Config? saved = null;
        using SettingsEditor editor = new(live, candidate =>
        {
            saved = candidate;
            return Task.CompletedTask;
        }) { IsAvailable = true };
        editor.SelectCategory("settings.behavior");
        var add = editor.FindControl<Button>("AddBrowserScheme")!;
        var rows = editor.FindControl<StackPanel>("BrowserSchemeRows")!;
        var example = editor.FindControl<SelectableTextBlock>("BrowserSchemeExample")!;
        Assert.Equal("meowchan://example.org/b/", example.Text);
        foreach (string input in new[] { "MeowChanInput", "MeowOpenInput", "MeowAddInput" })
        {
            var toggle = editor.FindControl<ToggleSwitch>(input)!;
            Assert.True(toggle.IsChecked);
            toggle.IsChecked = false;
        }
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(editor.FindControl<TextBlock>("BrowserSchemeMacHint")!.IsVisible);
            Assert.False(editor.FindControl<StackPanel>("BrowserSchemeEditor")!.IsVisible);
            return;
        }
        Click(add);
        Assert.Single(rows.Children);
        Assert.False(add.IsEnabled);
        var name = rows.GetLogicalDescendants().OfType<TextBox>().Single();
        var action = rows.GetLogicalDescendants().OfType<ComboBox>().Single();
        var error = rows.GetLogicalDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("workspace-error"));
        name.Text = "4c";
        Assert.Equal(Texts.T("settings.browserLinks.syntax"), error.Text);
        name.Text = "HTTP";
        Assert.Equal(Texts.T("settings.browserLinks.reserved"), error.Text);
        Click(editor.FindControl<Button>("SaveSettingsButton")!);
        Assert.Null(saved);
        name.Text = "ChAn";
        action.SelectedIndex = 1;
        Assert.Equal("", error.Text);
        Assert.Equal("chan://example.org/b/", example.Text);
        Assert.True(editor.HasUnsavedChanges);
        Assert.Empty(live.CustomBrowserSchemes);
        Click(editor.FindControl<Button>("SaveSettingsButton")!);
        BooruComponentDispatcher.WaitUntil(() => saved != null && !editor.IsBusy, "browser link settings saved");
        Assert.Equal(["chan"], saved!.ActiveBrowserSchemes());
        Assert.Equal(new BrowserLinkScheme("chan", "add"), Assert.Single(saved.CustomBrowserSchemes));
        Click(rows.GetLogicalDescendants().OfType<Button>().Single());
        Assert.Empty(rows.Children);
        Assert.True(add.IsEnabled);
        editor.CancelChanges();
        Assert.Single(rows.Children);
        Assert.False(add.IsEnabled);
    });

    [Fact]
    public void ImportedNamesValidateAsADraftWithoutMutatingSavedSettings() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        if (OperatingSystem.IsMacOS()) return;
        Config live = new();
        using SettingsEditor editor = new(live) { IsAvailable = true };
        editor.SelectCategory("settings.behavior");
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport("""
            {"EnableMeowChan":false,"CustomSchemeCount":2,"CustomSchemeLength":4,
             "CustomBrowserSchemes":[{"Name":"chan","Action":"add"}]}
            """).Settings);
        editor.LoadPortableSettingsIntoDraft(imported);
        Assert.Equal("meow-open://example.org/b/", editor.FindControl<SelectableTextBlock>("BrowserSchemeExample")!.Text);
        var add = editor.FindControl<Button>("AddBrowserScheme")!;
        var rows = editor.FindControl<StackPanel>("BrowserSchemeRows")!;
        Click(add);
        Assert.False(add.IsEnabled);
        var name = rows.GetLogicalDescendants().OfType<TextBox>().Last();
        var error = rows.GetLogicalDescendants().OfType<TextBlock>().Last(block => block.Classes.Contains("workspace-error"));
        name.Text = "CHAN";
        Assert.Equal(Texts.T("settings.browserLinks.duplicate"), error.Text);
        name.Text = "chans";
        Assert.Equal(Texts.T("settings.browserLinks.length", 4), error.Text);
        name.Text = "arch";
        Assert.Equal("", error.Text);
        editor.FindControl<NumericUpDown>("CustomSchemeCountInput")!.Value = 1;
        Assert.Equal(Texts.T("settings.browserLinks.limit", 1), error.Text);
        editor.CancelChanges();
        Assert.Empty(rows.Children);
        Assert.True(live.EnableMeowChan);
        Assert.Empty(live.CustomBrowserSchemes);
    });

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
