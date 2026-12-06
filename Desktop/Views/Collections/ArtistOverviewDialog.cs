using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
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
            Margin = new Thickness(16, 0),
            ItemTemplate = new FuncDataTemplate<ArtistOverviewRow>((row, _) => new TextBlock
            {
                Text = row is null ? string.Empty : Texts.T("tags.artist.row", row.Name, row.MediaCount,
                    Texts.T(row.IsSource ? "tags.artist.origin.source" : "tags.artist.origin.private")),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            })
        };
        AutomationProperties.SetName(list, Title);
        Button close = new() { Name = "ArtistOverviewClose", Content = Texts.T("action.close") };
        Button open = new() { Name = "ArtistOverviewOpenFilter", Content = Texts.T("tags.artist.openFilter"), IsEnabled = false };
        TextBlock intro = new() { Text = Texts.T(rows.Count == 0 ? "tags.artist.empty" : "tags.artist.intro"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap };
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
        DialogWindow.Frame(this, DialogFrame.Build(intro, list, DialogFooter.Build(open, [close]), fillBody: true),
            modal: true, captionName: "ArtistOverviewChrome");
        DialogEscape.Attach(this);

        void OpenSelected()
        {
            if (list.SelectedItem is ArtistOverviewRow row) Close(row.Filter);
        }
    }
}
