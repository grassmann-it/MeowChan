using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

// UX flows AP1: after the very first successful Add of a profile, one dismissible line says where reading happens.
// Downloads shows what is saved; the posts are read in the Archive. Shown once per profile: the dismissal (or using the
// action, or visiting the Archive by any route) is stored as a profile preference, so it never returns.
public partial class MainWindow
{
    private Border? _archiveBridgeHint;
    private TextBlock? _archiveBridgeHintText;
    private Button? _archiveBridgeHintOpen, _archiveBridgeHintDismiss;
    // The list was empty when the current Add started: only then is this the profile's first download.
    private bool _admissionStartedEmpty;
    private bool _archiveBridgeHintVisible;

    internal Border? ArchiveBridgeHintForTests => _archiveBridgeHint;

    private void InitializeArchiveBridgeHint()
    {
        _archiveBridgeHintText = new TextBlock { Name = "ArchiveBridgeHintText", TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(_archiveBridgeHintText, AutomationLiveSetting.Polite);
        _archiveBridgeHintOpen = new Button { Name = "ArchiveBridgeHintOpen", VerticalAlignment = VerticalAlignment.Center };
        _archiveBridgeHintOpen.Classes.Add("primary");
        _archiveBridgeHintOpen.Click += (_, _) => { MarkArchiveBridgeHintSeen(); _admissionFlyout.Hide(); NavigateWorkspace(WorkspacePage.Archive); };
        _archiveBridgeHintDismiss = new Button { Name = "ArchiveBridgeHintDismiss", VerticalAlignment = VerticalAlignment.Center };
        _archiveBridgeHintDismiss.Click += (_, _) => MarkArchiveBridgeHintSeen();
        var actions = new WrapPanel { ItemSpacing = 8, Children = { _archiveBridgeHintOpen, _archiveBridgeHintDismiss } };
        var layout = new StackPanel { Spacing = 8, Children = { _archiveBridgeHintText, actions } };
        _archiveBridgeHint = new Border { Name = "ArchiveBridgeHint", IsVisible = false, Child = layout };
        _archiveBridgeHint.Classes.Add("workspace-section");
        _archiveBridgeHint[!Border.PaddingProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Inset.Message");
        RefreshArchiveBridgeHint();
    }

    // The Undo of a watch removal re-adds addresses the user had already: it is no first download, so it never offers the hint.
    private bool _admissionIsUndo;

    /// <summary>Called when an Add starts: remembers whether the profile had any download before it.</summary>
    private void NoteAdmissionStart() => _admissionStartedEmpty = !_admissionIsUndo && UrlList.Count == 0 && BoardsList.Count == 0;

    /// <summary>Offers the Archive shortcut in the first successful Add report of the profile.</summary>
    private void OfferArchiveBridgeHint(int added)
    {
        if (added <= 0 || !_admissionStartedEmpty || _config.ArchiveBridgeHintSeen || _isClosing) return;
        _archiveBridgeHintVisible = true;
        RefreshArchiveBridgeHint();
    }

    private void RefreshArchiveBridgeHint()
    {
        if (_archiveBridgeHint == null || _archiveBridgeHintText == null || _archiveBridgeHintOpen == null || _archiveBridgeHintDismiss == null) return;
        if (_config.ArchiveBridgeHintSeen) _archiveBridgeHintVisible = false;
        _archiveBridgeHint.IsVisible = _archiveBridgeHintVisible;
        string archive = CommandCatalog.Label("navigation.archive")
            + (CommandCatalog.ShortcutDisplay("navigation.archive") is { } shortcut ? " (" + shortcut + ")" : string.Empty);
        _archiveBridgeHintText.Text = Texts.T("downloads.archiveHint", archive);
        _archiveBridgeHintOpen.Content = Texts.T("downloads.archiveHint.open");
        _archiveBridgeHintDismiss.Content = Texts.T("downloads.archiveHint.dismiss");
        CommandBindings.EnsureIconBeforeText(_archiveBridgeHintOpen, "arrow-right");
        CommandBindings.EnsureIconBeforeText(_archiveBridgeHintDismiss, "check");
        AutomationProperties.SetName(_archiveBridgeHint, _archiveBridgeHintText.Text);
    }

    /// <summary>The hint is answered: hidden now, and never shown again for this profile.</summary>
    private void MarkArchiveBridgeHintSeen()
    {
        if (_archiveBridgeHintVisible) { _archiveBridgeHintVisible = false; RefreshArchiveBridgeHint(); }
        if (_config.ArchiveBridgeHintSeen || _isClosing) return;
        _config.ArchiveBridgeHintSeen = true; // the live copy at once; the write follows through the profile's preference path
        _ = SaveArchiveBridgeHintSeenAsync();
    }

    private async System.Threading.Tasks.Task SaveArchiveBridgeHintSeenAsync()
    {
        try { await _session.SaveViewPreferencesAsync(config => config.ArchiveBridgeHintSeen = true); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Log.Warning(error, "The Archive hint answer could not be stored; it may show once more."); }
    }

    /// <summary>
    /// With no thread and no board in the list, Search, Columns, Copy URLs and Details have nothing to act on: the toolbar
    /// shrinks to the empty-state guide. A running search keeps its tools, so a filter that hides everything stays usable.
    /// </summary>
    private void RefreshDownloadsToolbarEmptiness(bool searchActive)
    {
        bool hasRows = UrlList.Count > 0 || BoardsList.Count > 0 || _startupPreviewShown;
        bool watchers = IsDownloadsWatcherTab;
        bool tools = !watchers && (hasRows || searchActive || _downloadSearchOpen);
        foreach (string name in new[] { "DownloadSearchButton", "DownloadsColumnsButton" })
            WorkspaceControl<Button>(name).IsVisible = tools;
        CopyListUrlsMenuItem.IsVisible = tools;
        // The inspector's own close button remains when it is already open.
        DetailsToggleButton.IsVisible = tools || (watchers && SelectedDownloadsWatcher is not null) || WorkspaceInspector.IsVisible;
        WorkspaceListActions.IsVisible = tools || DetailsToggleButton.IsVisible;
    }
}
