using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SourcesPage
{
    private const int SourceOverviewPreviewCount = 3;
    private sealed record SourceOverviewAction(string Id, string Name, string Status);
    private SourceOverviewAction[] _overviewActions = Array.Empty<SourceOverviewAction>();

    private void RenderSourceOverview()
    {
        var panel = this.FindControl<Border>("SourceOverviewPanel")!;
        var noMatches = this.FindControl<TextBlock>("SourcesListNoMatches")!;
        var matches = SourceList.Matches;
        bool showingDetails = this.FindControl<Border>("SourceDetailsPanel")!.IsVisible;
        bool showOverview = !_narrow && !showingDetails && _rows.Count > 0;
        bool overviewHadFocus = panel.IsKeyboardFocusWithin;
        panel.IsVisible = showOverview;

        string noMatchesText = Texts.T("sources.overview.noMatches");
        noMatches.Text = noMatchesText;
        noMatches.IsVisible = !showOverview && _rows.Count > 0 && matches.Count == 0;
        if (!showOverview)
        {
            if (overviewHadFocus && !showingDetails) SourcePluginManagement.FocusListOrFilter();
            return;
        }

        var attention = matches.Where(row => row.Problem || row.Repair)
            .OrderByDescending(row => row.Repair).ThenByDescending(row => row.Enabled == true).ToArray();
        this.FindControl<TextBlock>("SourceOverviewTitle")!.Text = Texts.T("sources.overview.title");
        this.FindControl<TextBlock>("SourceOverviewStatus")!.Text = matches.Count == 0 ? noMatchesText
            : Texts.T("sources.countActive", matches.Count, matches.Count(row => row.Active));
        var attentionText = this.FindControl<TextBlock>("SourceOverviewAttention")!;
        attentionText.IsVisible = matches.Count > 0;
        attentionText.Text = attention.Length == 0 ? Texts.T("sources.overview.noAttention")
            : Texts.T("sources.overview.attention", attention.Length);

        var actions = this.FindControl<StackPanel>("SourceOverviewActions")!;
        actions.IsEnabled = !IsBusy && !SourcePluginManagement.IsDiscardConfirmationOpen;
        var preview = attention.Take(SourceOverviewPreviewCount).Select(row => new SourceOverviewAction(row.Id, row.Name, row.Status)).ToArray();
        if (_overviewActions.SequenceEqual(preview)) return; // A live refresh should keep the existing buttons and their focus.
        _overviewActions = preview;
        string? focusedId = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button)?.Tag as string;
        actions.Children.Clear();
        foreach (SourceOverviewAction action in preview)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = action.Name, TextWrapping = TextWrapping.Wrap },
                Tag = action.Id
            };
            AutomationProperties.SetName(button, action.Name);
            AutomationProperties.SetHelpText(button, action.Status);
            ToolTip.SetTip(button, action.Status);
            button.Click += (_, _) =>
            {
                if (SourceList.Matches.Any(row => row.Id == action.Id)) SelectSource(action.Id);
            };
            actions.Children.Add(button);
            if (overviewHadFocus && action.Id == focusedId) FocusSourceControlAfterLayout(button);
        }
        if (overviewHadFocus && !preview.Any(action => action.Id == focusedId)) SourcePluginManagement.FocusListOrFilter();
    }
}
