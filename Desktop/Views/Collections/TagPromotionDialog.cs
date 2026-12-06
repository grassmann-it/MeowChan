using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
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
        StackPanel rows = new() { Spacing = 8, Margin = new Thickness(WorkspaceMetrics.SectionInset) };
        rows.Children.Add(Columns(Texts.T("tags.promotion.origin"), Texts.T("tags.promotion.proposal"), Texts.T("tags.promotion.target")));
        bool valid = preview.Projections.Count > 0 && preview.Targets.All(target => target is not null);
        for (int i = 0; i < preview.Projections.Count; i++)
        {
            TagRuleProjection row = preview.Projections[i];
            var (origin, proposal) = describe(row);
            TagPromotionTarget? target = preview.Targets[i];
            string destination = target is null ? Texts.T("tags.promotion.noTarget")
                : (target.Existing is null ? Texts.T("tags.entry.new", target.Name.Display) : target.Name.Display)
                    + " · " + PrivateTagKindCatalog.Present(target.Kind, snapshot).Label;
            if (target is { Existing: not null } && (target.Kind != PrivateTagStore.ProposedKind(row)
                || target.Name.Display != row.Input.OriginalName)) destination += "\n" + Texts.T("tags.promotion.keep");
            rows.Children.Add(Columns(origin, proposal, destination));
        }
        Button confirm = new() { Name = "ConfirmTagPromotion", Content = Texts.T("tags.promotion.add"), IsEnabled = valid };
        Button cancel = new() { Content = Texts.T("action.cancel") };
        confirm.Click += (_, _) => dialog.Close(!token.IsCancellationRequested);
        cancel.Click += (_, _) => dialog.Close(false);
        DialogWindow.Frame(dialog, DialogFrame.Build(null, new ScrollViewer { Content = rows }, DialogFooter.Build(confirm, [cancel]),
            fillBody: true), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(false));
        using var stop = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) { dialog.Content = null; dialog.Close(false); }
        }));
        return await dialog.ShowDialog<bool>(owner) && !token.IsCancellationRequested;
    }

    private static Grid Columns(params string[] values)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        for (int i = 0; i < values.Length; i++)
        {
            TextBlock cell = new() { Text = values[i], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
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
