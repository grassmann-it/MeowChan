using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        CopyAllUrlsButton.Command = new DelegateCommand(async () => await CopyListUrlsAsync(), () => CanCopyListUrls);
        // With nothing to copy the action stays in place, disabled, and its tooltip names the reason.
        ToolTip.SetShowOnDisabled(CopyAllUrlsButton, true);
        AutomationProperties.SetName(WorkspaceListActions, Texts.T("toolbar.name.WorkspaceListActions"));
        BindShellPopup(DownloadFilterButton, DownloadFilterButton.Flyout);
        RestoreDownloadsMenuFocus(DownloadFilterButton);
        RestoreDownloadsMenuFocus(InspectorMoreActions);
        DownloadFilterButtonContent.Children.Insert(0, CommandBindings.ButtonIcon("filter", 16, DownloadFilterButtonLabel, byKey: true));
        DownloadFilterButton.Flyout!.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            // Avalonia applies its standard flyout focus after raising Opened.
            if (DownloadFilterButton.Flyout?.IsOpen != true) return;
            DownloadStatusFilterBar.Children.OfType<RadioButton>()
                .FirstOrDefault(row => row.IsChecked == true)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        DownloadStatusFilterBar.AddHandler(KeyDownEvent, OnDownloadStatusFilterKeyDown, RoutingStrategies.Tunnel);
        DownloadsTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, DownloadsTabs)) return;
            if (WorkspaceListActions.More is { } more) more.IsChecked = false;
            DownloadFilterButton.Flyout?.Hide();
            InspectorMoreActions.Flyout?.Hide();
            ArrangeDownloadsInspectorInset();
        };
        DownloadsListHeader.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) ArrangeDownloadsTabsHeader(e.NewSize.Width);
        };
        DownloadsResultsHeader.SizeChanged += (_, _) => ArrangeDownloadsInspectorInset();
        WorkspaceInspector.PropertyChanged += (_, e) =>
        {
            if (e.Property == Grid.ColumnProperty) ArrangeDownloadsInspectorInset();
        };
        ComboBox modes = WorkspaceModeComboBox;
        RefreshWorkspaceModeSelectionPresentation(modes);
        modes.DropDownOpened += (_, _) => RefreshWorkspaceModeDescriptions();
        modes.DropDownClosed += (_, _) => RefreshWorkspaceModeDescriptions();
    }

    private void OnDownloadStatusFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            DownloadFilterButton.Flyout?.Hide();
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down) || e.Source is not RadioButton row) return;

        // Move focus independently from the applied radio selection. Enter or Space invokes the row's click.
        var choices = DownloadStatusFilterBar.Children;
        int next = Math.Clamp(choices.IndexOf(row) + (e.Key == Key.Down ? 1 : -1), 0, choices.Count - 1);
        choices[next].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private void RestoreDownloadsMenuFocus(Button owner)
    {
        if (owner.Flyout is not { } flyout) return;
        flyout.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen || _galleryCoversWorkspace
                || flyout.IsOpen || !owner.IsEffectivelyVisible) return;
            if (FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true } focused
                || !focused.IsAttachedToVisualTree())
                owner.Focus();
        }, DispatcherPriority.Input);
    }

    private bool DownloadSearchFiltersList => HasActiveDownloadFilter;

    private bool CanCopyListUrls => CanCopyDownloadResults && ListUrlCandidates().Any(url => !string.IsNullOrWhiteSpace(url));

    private bool CanCopyDownloadResults => _selectedPage == WorkspacePage.Downloads && !_largeReaderOpen && !_galleryCoversWorkspace
        && !IsDownloadsWatcherTab && DownloadResultsCurrent;

    private string DownloadsResultScope() => Texts.T(DownloadsTabs.SelectedIndex == 1 ? "downloads.boards" : "downloads.threads");

    // Both tables bind to their filtered collections even with the search editor folded.
    private IEnumerable<string> ListUrlCandidates() => DownloadsTabs.SelectedIndex == 1
        ? VisibleBoards.Select(row => row.Url)
        : VisibleThreads.Select(row => row.Url);

    private string[] GetListUrls() => CanCopyDownloadResults
        ? ListUrlCandidates().Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal).ToArray()
        : [];

    private void RefreshCopyListUrlsButton()
    {
        bool filtered = DownloadSearchFiltersList;
        int count = GetListUrls().Length;
        CopyAllUrlsButton.IsEnabled = !_isClosing && count > 0;
        // A disabled action says why: the startup preview has no live rows yet, otherwise the list (or the search) shows no URL.
        string? reason = count > 0 ? null : CanCopyDownloadResults
            ? Texts.T("downloads.copyListUrlsNone") : DownloadResultsPendingText;
        string scope = DownloadsResultScope();
        CommandBindings.ApplyLabeled(CopyAllUrlsButton, "watch.copy-all-links",
            Texts.T(filtered ? "downloads.copyResultUrls" : "downloads.copyListUrls", count),
            tip => tip + "\n" + scope + (reason is null ? string.Empty : "\n" + reason));
    }

    private async Task CopyListUrlsAsync()
    {
        bool filtered = DownloadSearchFiltersList;
        string scope = DownloadsResultScope();
        string[] urls = GetListUrls();
        if (urls.Length == 0) return;
        int copied = await CopyUrlsAsync(urls, null);
        if (copied > 0 && !_isClosing)
            ShowNotification(scope,
                Texts.T(filtered ? "downloads.resultUrlsCopied" : "downloads.listUrlsCopied", copied),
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

    private static readonly string[] DownloadsHeaderCommandButtons = ["DownloadSearchButton", "DownloadsColumnsButton", "CopyAllUrlsButton"];
    private (WorkView View, object? Languages, object Shortcuts)? _downloadsHeaderLayoutKey;
    private bool _downloadsToolbarCustomizable;

    /// <summary>Toolbar measure passes that were requested (diagnostics and tests).</summary>
    internal int DownloadsHeaderLayoutInvalidations { get; private set; }

    /// <summary>
    /// P-008: a session frame refreshes the workspace many times a second; the toolbar only needs a new measure pass
    /// when its geometry, its view, its language or its shortcuts changed. Size and language changes pass
    /// <paramref name="geometryChanged"/>; every other caller is skipped while those inputs are unchanged.
    /// </summary>
    private void UpdateDownloadsHeaderLayout(bool geometryChanged = false)
    {
        if (!_workspaceInitialized) return;
        if (WorkspaceListActions.More is { } more)
        {
            string scope = IsDownloadsWatcherTab ? Texts.T("downloads.watcher.tab") : DownloadsResultScope();
            AutomationProperties.SetHelpText(more, Texts.T("toolbar.name.WorkspaceListActions") + " · " + scope);
        }
        if (!_downloadsToolbarCustomizable)
        {
            _downloadsToolbarCustomizable = true;
            ToolbarCustomizer.Attach(WorkspaceListActions, () => ConfiguredWorkView); // R15
        }
        // Availability follows the rows (Copy URLs needs a URL) and stays live on every refresh.
        foreach (string name in DownloadsHeaderCommandButtons)
            CommandBindings.Refresh(WorkspaceControl<Button>(name));
        var key = (ConfiguredWorkView, (object?)Texts.Languages, (object)ShortcutService.CurrentSection);
        if (!geometryChanged && _downloadsHeaderLayoutKey == key) return;
        _downloadsHeaderLayoutKey = key;
        DownloadsHeaderLayoutInvalidations++;
        // Default menu placements stay in the results menu. Explicit toolbar preferences still take precedence.
        ActionToolBar toolbar = WorkspaceListActions;
        WorkViewPresenter.ApplyToolBar(toolbar, ConfiguredWorkView, menuOnly: true);
        AutomationProperties.SetName(toolbar, Texts.T("toolbar.name.WorkspaceListActions"));
        toolbar.RefreshOverflowLabel();
        toolbar.InvalidateMeasure();
    }

    private void RefreshDownloadsFilterButton()
    {
        bool active = _downloadStatusFilter != DownloadStatusFilter.All;
        string label = active ? DownloadStatusFilterLabel(_downloadStatusFilter) : Texts.T("media.filters");
        string name = active ? Texts.Count("media.filters.countName", 1) + " · " + label : label;
        if (AutomationProperties.GetName(DownloadFilterButton) == name) return;
        DownloadFilterButtonLabel.Text = label;
        DownloadFilterBadgeText.Text = 1.ToString(Texts.Culture);
        DownloadFilterBadge.IsVisible = active;
        AutomationProperties.SetName(DownloadFilterButton, name);
        ToolTip.SetTip(DownloadFilterButton, name);
    }

    private void ArrangeDownloadsInspectorInset()
    {
        // The narrow inspector overlays the table. Leave its toolbar and the open search and filter controls exposed.
        double top = Grid.GetColumn(WorkspaceInspector) == 0 && !IsDownloadsWatcherTab
            ? DownloadsResultsHeader.Bounds.Height : 0;
        DownloadsInspectorSurface.Margin = new Thickness(0, top, 0, 0);
    }

    private static bool IsAdvancedWorkColumn(DataGridColumn column) => column.SortMemberPath is nameof(ThreadRow.MissingMedia) or nameof(ThreadRow.EarliestRetry);
}
