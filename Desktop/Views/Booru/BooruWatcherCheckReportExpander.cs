using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruWatcherCheckReportExpander : Expander
{
    private const string TextPrefix = "booru.ui.watcher.checkReport.";
    private BooruWatcherCheckReportView? _report;
    private string? _language;
    private string? _query;

    protected override Type StyleKeyOverride => typeof(Expander);

    internal BooruWatcherCheckReportExpander()
    {
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsExpandedProperty) RefreshDetails();
        };
    }

    internal void Update(BooruWatcherView watcher, BooruWatcherListModel list, BooruWorkspaceContent? content)
    {
        if (content?.Snapshot is not { State: BooruContentProfileState.Ready, Settings.MaximumRating: not null } snapshot
            || watcher.FindingsRevision != list.FindingsRevision
            || !ReferenceEquals(watcher.FindingsFilter, snapshot.Filter))
        {
            Clear();
            return;
        }

        BooruWatcherCheckReportView? report = watcher.LastCheckReport;
        string language = Texts.Language;
        bool languageChanged = _language != language;
        bool refreshDetails = IsExpanded && (Content is null || languageChanged || !SameReport(_report, report));
        _report = report;
        if (languageChanged)
        {
            _language = language;
            string title = Texts.T(TextPrefix + "title");
            Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(this, title);
        }
        if (!string.Equals(_query, watcher.Query, StringComparison.Ordinal))
        {
            _query = watcher.Query;
            AutomationProperties.SetHelpText(this, watcher.Query);
        }
        IsVisible = true;
        if (refreshDetails) RefreshDetails();
    }

    private static bool SameReport(BooruWatcherCheckReportView? previous, BooruWatcherCheckReportView? current) =>
        ReferenceEquals(previous, current)
        || (previous is not null && current is not null && previous.FinishedAtUtc == current.FinishedAtUtc
            && previous.Kind == current.Kind && previous.Rows.SequenceEqual(current.Rows));

    private void RefreshDetails()
    {
        if (!IsExpanded || !IsVisible)
        {
            Content = null;
            return;
        }

        StackPanel details = new() { Spacing = 4 };
        if (_report is not { } report)
            details.Children.Add(ReportLine(Texts.T(TextPrefix + "missing")));
        else
        {
            details.Children.Add(ReportLine(Texts.T(TextPrefix + "finished", DisplayTime.Exact(report.FinishedAtUtc),
                Texts.T(TextPrefix + "kind" + report.Kind))));
            if (report.Kind == DanbooruWatcherCheckKind.Completed && report.Rows.Count == 0)
                details.Children.Add(ReportLine(Texts.T(TextPrefix + "empty")));
            foreach (BooruWatcherCheckRowView row in report.Rows)
                details.Children.Add(ReportLine(Texts.T(TextPrefix + "row", row.PostId,
                    Texts.T(TextPrefix + "state" + row.State))));
        }
        Content = details;
    }

    internal void Clear()
    {
        IsVisible = false;
        IsExpanded = false;
        Content = null;
        _query = null;
        _report = null;
    }

    private static TextBlock ReportLine(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Classes = { "workspace-meta" }
    };
}
