using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class TaggingResponsiveSelectionBarTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void CountAndTwoDirectActionsKeepTheirOrderInEveryWorkView(string language) => TaggingPageSelectionTests.WithPage((page, window, host) =>
    {
        Texts.SetLanguage(language);
        Dispatcher.UIThread.RunJobs();
        TaggingControlRow row = Assert.IsType<TaggingControlRow>(page.SelectionBar.Child);
        Assert.Equal(2, row.Children.Count);
        StackPanel actions = Assert.IsType<StackPanel>(row.Children[0]);
        StackPanel selectionEnd = Assert.IsType<StackPanel>(row.Children[1]);
        Assert.Same(selectionEnd, row.TrailingChild);
        Assert.Equal(AutomationControlType.Group, AutomationProperties.GetControlTypeOverride(selectionEnd));
        Assert.Equal(Texts.T("media.selection.exportScope"), AutomationProperties.GetName(selectionEnd));
        Assert.Equal(new Control[] { page.SelectionText, page.SelectionClearButton }, selectionEnd.Children);
        Button suggestions = Assert.Single(actions.Children.OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "tagging.selection.suggestions");
        Assert.Equal(new[] { page.SelectionTagButton, page.SelectionDoneButton, suggestions, page.SelectionMoreButton }, actions.Children);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(page.SelectionText));
        Assert.False(page.SelectionBar.IsVisible);
        Assert.Null(page.SelectionMenuModel());
        page.ShownList.Selection.Select(0);
        Assert.Equal(CommandLabel("media.tags.edit"), page.SelectionTagButton.Content);
        Assert.False(suggestions.IsEffectivelyVisible);

        TagQueueItem first = page.Rows[0].Item;
        TagSuggestionStore store = new(host.ProfileLeaseForTests);
        store.CommitRuns([new(first.Sha256, first.Length, new("test-adapter", "test-tagger", "1.2", "test-model", "r1"),
            TagSuggestionStore.TaggedOutcome, [new("river", "General", 0.9)])]);
        Dispatcher.UIThread.RunJobs();
        Assert.True(suggestions.IsEffectivelyVisible);
        Assert.Equal(Texts.T("tagging.page.suggestions.open"), AutomationProperties.GetName(suggestions));
        page.ShownList.Selection.Select(1);
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            Assert.Equal(Texts.T("media.selection.count", 2), page.SelectionText.Text);
            Assert.Equal(CommandLabel("tagging.tag-together"), page.SelectionTagButton.Content);
            Assert.Equal(CommandLabel("tagging.mark-done"), page.SelectionDoneButton.Content);
            Assert.True(page.SelectionTagButton.IsEffectivelyVisible);
            Assert.True(page.SelectionDoneButton.IsEffectivelyVisible);
            Assert.False(suggestions.IsEffectivelyVisible);
            Assert.True(page.SelectionMoreButton.IsEffectivelyVisible);
            window.UpdateLayout();
            Assert.True(actions.Bounds.Right <= selectionEnd.Bounds.Left);
            Assert.Equal(row.Bounds.Width, selectionEnd.Bounds.Right, precision: 1);
            Assert.True(page.SelectionText.Bounds.Right <= page.SelectionClearButton.Bounds.Left);
            Assert.Equal(selectionEnd.Bounds.Width, page.SelectionClearButton.Bounds.Right, precision: 1);
        }
        page.SelectionClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(page.SelectionBar.IsVisible);
        Assert.Equal(0, page.SelectedCount);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void NarrowWidthWrapsSelectionGroupToSecondRowAndKeepsItRightAligned(string language) => TaggingPageSelectionTests.WithPage((page, window, _) =>
    {
        Texts.SetLanguage(language);
        Dispatcher.UIThread.RunJobs();
        page.ShownList.Selection.Select(0);
        page.ShownList.Selection.Select(1);
        TaggingControlRow row = Assert.IsType<TaggingControlRow>(page.SelectionBar.Child);
        StackPanel actions = Assert.IsType<StackPanel>(row.Children[0]);
        StackPanel selectionEnd = Assert.IsType<StackPanel>(row.Children[1]);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(page.SelectionBar.IsVisible);
        Assert.True(selectionEnd.Bounds.Top >= actions.Bounds.Bottom,
            $"Expected selection end group to wrap below actions at narrow width (actions={actions.Bounds}, end={selectionEnd.Bounds}).");
        Assert.Equal(row.Bounds.Width, selectionEnd.Bounds.Right, precision: 1);
        Assert.True(page.SelectionText.Bounds.Right <= page.SelectionClearButton.Bounds.Left);
        Assert.Equal(selectionEnd.Bounds.Width, page.SelectionClearButton.Bounds.Right, precision: 1);

        page.SelectionClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(page.SelectionBar.IsVisible);
        Assert.Equal(0, page.SelectedCount);
    }, width: 220);

    private static string CommandLabel(string id) => MeowChan.Desktop.Commands.CommandCatalog.Label(id);
}
