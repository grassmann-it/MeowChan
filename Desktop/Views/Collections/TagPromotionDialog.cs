using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal static class TagPromotionDialog
{
    internal static async Task<bool> ConfirmAsync(Window owner, TagRulePreview preview, PrivateTagStoreSnapshot snapshot,
        Func<TagRuleProjection, (string Origin, string Proposal)> describe, CancellationToken token)
    {
        if (token.IsCancellationRequested || preview.Targets.Count != preview.Projections.Count) return false;
        Window dialog = DialogWindow.Create(Texts.T("tags.promotion.preview"), DialogSize.M, modal: true);
        bool valid = preview.Projections.Count > 0 && preview.Targets.All(target => target is not null);
        Button confirm = new() { Name = "ConfirmTagPromotion", Content = Texts.T("tags.promotion.add"), IsEnabled = valid };
        Button cancel = new() { Content = Texts.T("action.cancel") };
        confirm.Classes.Add("primary");
        cancel.Classes.Add("subtle");
        confirm.Click += (_, _) => dialog.Close(!token.IsCancellationRequested);
        cancel.Click += (_, _) => dialog.Close(false);

        Control body;
        if (preview.Projections.Count == 0)
        {
            body = DialogFrame.Body(WorkspaceEmptyState.Create("TagPromotionEmpty", Texts.T("tags.promotion.empty")));
        }
        else
        {
            Grid headerRow = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = WorkspaceMetrics.Space12 };
            TextBlock originHead = new() { Text = Texts.T("tags.promotion.origin"), Classes = { "workspace-field-label" } };
            TextBlock proposalHead = new() { Text = Texts.T("tags.promotion.proposal"), Classes = { "workspace-field-label" } };
            TextBlock targetHead = new() { Text = Texts.T("tags.promotion.target"), Classes = { "workspace-field-label" } };
            Grid.SetColumn(originHead, 0);
            Grid.SetColumn(proposalHead, 1);
            Grid.SetColumn(targetHead, 2);
            headerRow.Children.Add(originHead);
            headerRow.Children.Add(proposalHead);
            headerRow.Children.Add(targetHead);

            StackPanel rowStack = new() { Spacing = 0 };
            for (int i = 0; i < preview.Projections.Count; i++)
            {
                if (i > 0)
                {
                    Border sep = new() { Height = 1 };
                    sep.Bind(Border.BackgroundProperty, sep.GetResourceObservable("Workspace.Divider"));
                    rowStack.Children.Add(sep);
                }
                TagRuleProjection row = preview.Projections[i];
                var (origin, proposal) = describe(row);
                TagPromotionTarget? target = preview.Targets[i];

                StackPanel targetCell = new() { Spacing = WorkspaceMetrics.Space4 };
                if (target is null)
                {
                    targetCell.Children.Add(new TextBlock { Text = Texts.T("tags.promotion.noTarget"), Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap });
                }
                else
                {
                    string mainTarget = (target.Existing is null ? Texts.T("tags.entry.new", target.Name.Display) : target.Name.Display)
                        + " · " + PrivateTagKindCatalog.Present(target.Kind, snapshot).Label;
                    TextBlock main = new() { Text = mainTarget, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
                    targetCell.Children.Add(main);

                    if (target is { Existing: not null } && (target.Kind != PrivateTagStore.ProposedKind(row)
                        || target.Name.Display != row.Input.OriginalName))
                    {
                        targetCell.Children.Add(new TextBlock { Text = Texts.T("tags.promotion.keep"), Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap });
                    }
                }

                TextBlock originBlock = new() { Text = origin, TextWrapping = TextWrapping.Wrap };
                TextBlock proposalBlock = new() { Text = proposal, TextWrapping = TextWrapping.Wrap };
                rowStack.Children.Add(Columns(originBlock, proposalBlock, targetCell));
            }

            ScrollViewer scroll = new() { Content = rowStack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

            Border headerRule = new() { Height = 1, Margin = new Thickness(0, WorkspaceMetrics.Space8) };
            headerRule.Bind(Border.BackgroundProperty, headerRule.GetResourceObservable("Workspace.DividerStrong"));

            Grid tableContent = new() { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
            Grid.SetRow(headerRule, 1);
            Grid.SetRow(scroll, 2);
            tableContent.Children.Add(headerRow);
            tableContent.Children.Add(headerRule);
            tableContent.Children.Add(scroll);

            body = DialogFrame.Body(new Border { Classes = { "dialog-section-card" }, Child = tableContent });
        }

        DialogWindow.Frame(dialog, DialogFrame.Build(null, body, DialogFooter.Build(confirm, [cancel]), fillBody: true), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(false));
        using var stop = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) { dialog.Content = null; dialog.Close(false); }
        }));
        return await dialog.ShowDialog<bool>(owner) && !token.IsCancellationRequested;
    }

    private static Grid Columns(params Control?[] values)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = WorkspaceMetrics.Space12 };
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] is not Control cell) continue;
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }
        return row;
    }

    internal static string Error(Exception error) => error switch
    {
        PrivateTagStoreException store when store.Error == PrivateTagStoreError.TargetUnavailable => "tags.promotion.unavailable",
        PrivateTagStoreException store => MediaTagSession.MessageFor(store.Error),
        TagSuggestionStoreException suggestion when suggestion.Error == TagSuggestionStoreError.LimitReached => "tags.promotion.reviewLimit",
        _ => "tags.promotion.unavailable"
    };
}
