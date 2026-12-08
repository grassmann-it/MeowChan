using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private bool _renamingSearchTab;

    internal void RefreshTabTitles()
    {
        if (_closed) return;
        if (_resultView == BooruResultView.Gallery && _gallery.CurrentPost is not null)
            ShowInGallery(_model.Search.View);
        RefreshResultViewerSampleSettings();
        OnModelChanged();
    }

    private string SearchTabTitle(int id) =>
        SearchTabs.Title(id, _listProfile, Texts.T("booru.tabs.blank"), postId => Texts.T("booru.tabs.post", postId));

    internal static bool IsSearchTabRenameGesture(KeyEventArgs e) =>
        !e.Handled && e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None;

    private void RequestSearchTabRename(int id) => OpenActions.Start(() => RenameSearchTabAsync(id), "booru.tabs.rename");

    private async Task RenameSearchTabAsync(int id)
    {
        if (_closed || _renamingSearchTab || !_searchItems.ContainsKey(id)
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        _renamingSearchTab = true;
        try
        {
            Window dialog = DialogWindow.Create(Texts.T("booru.tabs.rename"), DialogSize.S, modal: true, heightToContent: true);
            string hint = Texts.T("booru.tabs.rename.hint");
            TextBox input = new()
            {
                Text = SearchTabs.CustomTitleOf(id), PlaceholderText = SearchTabTitle(id),
                MaxLength = Config.BooruTabNameMaximum
            };
            AutomationProperties.SetName(input, Texts.T("booru.tabs.rename.name"));
            AutomationProperties.SetHelpText(input, hint);
            AutomationProperties.SetAutomationId(input, "BooruSearchTabTitleInput");
            TextBlock help = new() { Text = hint, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
            StackPanel body = new() { Spacing = 8, Children = { DialogSections.Field(Texts.T("booru.tabs.rename.name"), input), help } };
            Button accept = new() { Content = Texts.T("settings.save"), IsDefault = true, Classes = { "primary" } };
            Button cancel = new() { Content = Texts.T("action.cancel"), Classes = { "subtle" } };
            accept.Click += (_, _) => dialog.Close(input.Text ?? string.Empty);
            cancel.Click += (_, _) => dialog.Close();
            DialogEscape.Attach(dialog);
            DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(accept, [cancel])), modal: true);
            dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
            string? name = await dialog.ShowDialog<string?>(owner);
            if (!_closed && name is not null) SearchTabs.Rename(id, name);
        }
        finally { _renamingSearchTab = false; }
    }
}
