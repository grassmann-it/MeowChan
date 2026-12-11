using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private string? _presentedThreadTitle;
    private IDataTemplate? _liveArchiveThreadTemplate;
    private static readonly IDataTemplate CachedArchiveThreadTemplate = new FuncDataTemplate<ArchiveThreadRow>((_, _) =>
    {
        TextBlock title = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock identity = new() { Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock status = new() { Classes = { "workspace-meta", "tnum" }, TextTrimming = TextTrimming.CharacterEllipsis };
        StackPanel card = new()
        {
            Name = "ArchiveThreadCard",
            Spacing = WorkspaceMetrics.Space2,
            Children = { title, identity, status }
        };
        card.DataContextChanged += (_, _) =>
        {
            ArchiveThreadRow? row = card.DataContext as ArchiveThreadRow;
            title.Text = row?.TitleOrId;
            identity.Text = row?.Identity;
            status.Text = row?.Status;
        };
        return new Border { Padding = new Thickness(WorkspaceMetrics.Space8), Child = card };
    });

    internal string ArchivePageName => Texts.T("nav.archive");
    internal Control ThreadListFocusTarget => ArchiveSelectionList;
    internal Control ThreadListFocusScope => ArchiveListPane;
    internal Control ReaderPane => ArchiveReaderPane;
    internal TabItem? ReaderTabFocusTarget => ArchiveContentTabs.SelectedItem as TabItem;
    internal string? ReaderWindowThreadTitle => ArchiveReaderPane.IsVisible && _thread != null ? ArchiveReaderTitle.Text : null;
    internal event Action? ReaderWindowThreadTitleChanged;

    private void RefreshReaderWindowThreadTitle()
    {
        string? title = ReaderWindowThreadTitle;
        if (string.Equals(_presentedThreadTitle, title, StringComparison.Ordinal)) return;
        _presentedThreadTitle = title;
        ReaderWindowThreadTitleChanged?.Invoke();
    }

    private void InitializeArchivePresentation()
    {
        SearchStateChanged += RefreshArchiveSearchContext;
        AppliedSearchChanged += RefreshArchiveSearchContext;
        _liveArchiveThreadTemplate = ArchiveThreads.ItemTemplate;
        ArchiveThreads.PropertyChanged += (_, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty && change.NewValue == null)
                ArchiveThreads.ItemTemplate = _liveArchiveThreadTemplate;
        };
    }

    private void RefreshArchiveSearchContext() => UpdateArchiveFilterToggle();

    // S2: the toggle's text, its count badge (one per applied filter chip, as on Media) and the unapplied-draft marker.
    // Use the existing side-effect-free draft comparison. Pending/invalid raw fields remain drafts; this projection never
    // validates or applies them.
    private void UpdateArchiveFilterToggle()
    {
        bool draft = _appliedSearch != null && HasUnappliedSearchDraft;
        int count = _appliedFilterCount;
        string label = Texts.T("archive.filters") + (draft ? " · " + Texts.T("archive.unappliedShort") : string.Empty);
        string name = count > 0 ? Texts.Count("archive.filters.countName", count) : Texts.T("archive.filters");
        ArchiveFilterDraftNote.IsVisible = draft;
        ArchiveFilterDraftNote.Text = draft ? Texts.T("archive.filterDraftNote") : string.Empty;
        ArchiveFilters.Show(label, count, draft ? name + ", " + Texts.T("archive.unappliedShort") : name, draft ? Texts.T("archive.unappliedHint") : null);
    }

    private void RefreshArchiveSelectionContext()
    {
        TextBlock summary = ArchiveSelectionSummary;
        int count = FrozenArchiveSelection().Length;
        ArchiveThreadRow? lead = ArchiveLead;
        summary.IsVisible = count > 1;
        summary.Text = count > 1 ? Texts.T("archive.selectionCount", count) : string.Empty;
        string? detail = count > 1 && lead != null ? Texts.T("archive.selectionPage", count, lead.Summary.Id.Thread)
            + " · " + lead.TitleOrId : null;
        ToolTip.SetTip(summary, detail);
        AutomationProperties.SetHelpText(summary, detail ?? string.Empty);
        UpdateArchiveResultsBar();
    }
}
