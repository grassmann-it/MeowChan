using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed class ArtistOverviewDialog : Window
{
    internal ArtistOverviewDialog(IReadOnlyList<ArtistOverviewRow> rows)
    {
        Name = "ArtistOverviewDialog";
        Title = Texts.T("tags.artist.title");
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        ListBox list = new()
        {
            Name = "ArtistOverviewList",
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<ArtistOverviewRow>((row, _) =>
            {
                if (row is null) return new TextBlock();

                Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space12 };
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

                TextBlock name = new()
                {
                    Text = row.Name,
                    FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.Wrap
                };
                ToolTip.SetTip(name, row.Name);
                AutomationProperties.SetName(name, row.Name);
                Grid.SetColumn(name, 0);
                grid.Children.Add(name);

                StackPanel right = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8, VerticalAlignment = VerticalAlignment.Center };
                TextBlock count = new()
                {
                    Text = row.MediaCount.ToString(),
                    Classes = { "workspace-meta", "tnum" }
                };
                right.Children.Add(count);
                string originText = Texts.T(row.IsSource ? "tags.artist.origin.source" : "tags.artist.origin.private");
                Border badge = WorkspaceChips.MarkReadOnly(WorkspaceChips.CreateBadge("ArtistOriginBadge", originText, compact: true));
                right.Children.Add(badge);
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);

                return grid;
            })
        };
        AutomationProperties.SetName(list, Title);
        Button close = new() { Name = "ArtistOverviewClose", Content = Texts.T("action.close") };
        Button open = new() { Name = "ArtistOverviewOpenFilter", Content = Texts.T("tags.artist.openFilter"), IsEnabled = false };
        close.Classes.Add("subtle");
        open.Classes.Add("primary");
        close.Click += (_, _) => Close();
        open.Click += (_, _) => OpenSelected();
        list.SelectionChanged += (_, _) => open.IsEnabled = list.SelectedItem is ArtistOverviewRow;
        list.DoubleTapped += (_, _) => OpenSelected();
        list.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            OpenSelected();
        };
        Control? header = rows.Count > 0 ? DialogSections.Subtitle(Texts.T("tags.artist.intro")) : null;
        Control body = rows.Count == 0
            ? DialogFrame.Body(WorkspaceEmptyState.Create("ArtistOverviewEmpty", Texts.T("tags.artist.empty")))
            : DialogFrame.Body(list);
        DialogWindow.Frame(this, DialogFrame.Build(header, body, DialogFooter.Build(open, [close]), fillBody: true),
            modal: true, captionName: "ArtistOverviewChrome");
        DialogEscape.Attach(this);

        void OpenSelected()
        {
            if (list.SelectedItem is ArtistOverviewRow row) Close(row.Filter);
        }
    }
}
