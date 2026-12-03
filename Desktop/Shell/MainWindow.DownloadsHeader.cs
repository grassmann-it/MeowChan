using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Commands;

namespace MeowChan;

public partial class MainWindow
{

    private void InitializeDownloadsHeader()
    {
        DownloadsColumnsButton.Command = new DelegateCommand(ToggleDownloadColumnsFromShortcut, () => !_isClosing);
        CopyAllUrlsButton.Command = new DelegateCommand(
            async () => await CopySessionUrlsAsync(),
            () => !_isClosing && !IsDownloadsWatcherTab && SessionUrlCandidates().Any(url => !string.IsNullOrWhiteSpace(url)));
        ComboBox modes = WorkspaceModeComboBox;
        RefreshWorkspaceModeSelectionPresentation(modes);
        modes.DropDownOpened += (_, _) => RefreshWorkspaceModeDescriptions();
        modes.DropDownClosed += (_, _) => RefreshWorkspaceModeDescriptions();
    }

    private IEnumerable<string> SessionUrlCandidates() =>
        UrlList.Select(row => row.Url).Concat(BoardsList.Select(row => row.Url));

    private string[] GetSessionUrls() => SessionUrlCandidates().Where(url => !string.IsNullOrWhiteSpace(url))
        .Distinct(StringComparer.Ordinal).ToArray();

    private void RefreshCopySessionUrlsButton()
    {
        int count = GetSessionUrls().Length;
        CopyAllUrlsButton.IsEnabled = !_isClosing && count > 0;
        CommandBindings.ApplyLabeled(CopyAllUrlsButton, "watch.copy-all-links", Texts.T("downloads.copySessionUrls", count),
            tip => tip + "\n" + Texts.T("downloads.copySessionUrlsHint"));
    }

    private async Task CopySessionUrlsAsync()
    {
        string[] urls = GetSessionUrls();
        bool includesFilteredRows = !string.IsNullOrWhiteSpace(DownloadSearchText)
            && urls.Except(VisibleThreads.Select(row => row.Url).Concat(VisibleBoards.Select(row => row.Url)),
                StringComparer.Ordinal).Any();
        int copied = await CopyUrlsAsync(urls, null);
        if (copied > 0 && !_isClosing)
            ShowNotification(Texts.T("downloads.title"), Texts.T(includesFilteredRows
                ? "downloads.sessionUrlsCopiedWithFilter" : "downloads.sessionUrlsCopied", copied),
                NotificationType.Success, operation: "watch.copy-all-links");
    }

    internal static void RefreshWorkspaceModeSelectionPresentation(ComboBox modes) =>
        // The selector has a fixed width in the footer: a long view name ("Zaawansowany", "Расширенный") ends in an ellipsis instead of
        // running under the drop-down arrow (narrow-window sweep, 16.11.2026); the full name is the item's own text in the open list.
        modes.SelectionBoxItemTemplate = new FuncDataTemplate<object>((value, _) => new TextBlock
        {
            Text = WorkspaceModeSelectionText(value), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
        });

    private static string? WorkspaceModeSelectionText(object? value) => value switch
    {
        StackPanel panel => panel.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
        ComboBoxItem { Tag: string mode } => Texts.T("mode." + mode.ToLowerInvariant()),
        _ => value?.ToString()
    };

    private void RefreshWorkspaceModeDescriptions()
    {
        ComboBox modes = WorkspaceModeComboBox;
        bool open = modes.IsDropDownOpen;
        foreach ((string name, string mode) in new[] { ("BarebonesModeItem", "barebones"), ("SimpleModeItem", "simple"), ("AdvancedModeItem", "advanced") })
        {
            ComboBoxItem item = WorkspaceControl<ComboBoxItem>(name);
            string title = Texts.T("mode." + mode);
            if (open)
            {
                item.Content = new StackPanel { Spacing = 4, MaxWidth = 320, Children =
                {
                    new TextBlock { Text = title },
                    new TextBlock { Text = Texts.T("workview.description." + mode), TextWrapping = Avalonia.Media.TextWrapping.Wrap }.MetaText(),
                    new TextBlock { Text = Texts.T("mode.sameSession"), TextWrapping = Avalonia.Media.TextWrapping.Wrap }.CaptionText()
                }};
            }
            else item.Content = title;
            AutomationProperties.SetName(item, open ? title + ". " + Texts.T("workview.description." + mode) + ". " + Texts.T("mode.sameSession") : title);
        }
        // The selected item object stays the same when its label is localized. Avalonia
        // can keep the TextBlock built by SelectionBoxItemTemplate, so replace that
        // template for both the open detail presentation and the closed title.
        RefreshWorkspaceModeSelectionPresentation(modes);
    }

    private void UpdateDownloadsHeaderLayout()
    {
        if (!_workspaceInitialized) return;
        // Search, Columns…, Copy URLs and Details follow the view (WorkViewPolicy.Downloads); under "More" their shortcuts keep working.
        ActionToolBar toolbar = WorkspaceListActions;
        WorkViewPresenter.ApplyToolBar(toolbar, ConfiguredWorkView);
        foreach (string name in new[] { "DownloadSearchButton", "DownloadsColumnsButton", "CopyAllUrlsButton" })
            CommandBindings.Refresh(WorkspaceControl<Button>(name));
        AutomationProperties.SetName(toolbar, Texts.T("downloads.title"));
        toolbar.RefreshOverflowLabel();
        toolbar.InvalidateMeasure();
    }

    private static bool IsAdvancedWorkColumn(DataGridColumn column) => column.SortMemberPath is nameof(ThreadRow.MissingMedia) or nameof(ThreadRow.EarliestRetry);
}
